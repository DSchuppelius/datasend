using System.Text;
using System.Text.RegularExpressions;
using DataSend.Models;
using DataSend.Services;
using DataSend.Services.Transfers;
using Org.BouncyCastle.Bcpg;
using Org.BouncyCastle.Bcpg.OpenPgp;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Security;

namespace DataSend.Tests {
    /// <summary>Mehrere Ziele, Namensmuster, Verschlüsselung, Befehle, Inhaltserkennung und Upload-Prüfung.</summary>
    [TestClass]
    public class FeatureTests : TestEnvironment {
        private static readonly DateTime Now = new DateTime(2026, 11, 29, 12, 0, 0);
        private FakeTransport mail = new FakeTransport();
        private AppSettings settings = new AppSettings();

        [TestInitialize]
        public void SetUp() {
            mail = new FakeTransport();
            settings = new AppSettings { SmtpHost = "smtp.example.org", FromAddress = "versand@example.org" };
        }

        private string Target(string name) {
            return Path.Combine(Root, name);
        }

        private SendJob FolderJob(string targetName = "ziel") {
            return new SendJob {
                Name = "Bericht",
                Sources = new List<string> { Files },
                RetryCount = 0,
                RetryDelaySeconds = 0,
                Target = new TransferTarget { Kind = TransferKind.Folder, Path = Target(targetName) }
            };
        }

        private Task<RunHistoryEntry> Run(SendJob job, bool dryRun = false) {
            var runner = new JobRunner(mail, settings) { Clock = () => Now, Delay = (delay, token) => Task.CompletedTask };
            return runner.RunAsync(job, new RunOptions { DryRun = dryRun }, null, CancellationToken.None);
        }

        private string CreateText(string name, string content) {
            string path = Path.Combine(Files, name);
            File.WriteAllText(path, content);
            return path;
        }

        // --- Mehrere Ziele ---

        [TestMethod]
        public async Task TwoTargets_BothReceiveFilesAndStateIsRecordedOnce() {
            CreateFile("a.pdf", 100);
            CreateFile("b.pdf", 50);
            SendJob job = FolderJob();
            job.ExtraTargets.Add(new TransferTarget { Kind = TransferKind.Folder, Path = Target("zweites") });

            RunHistoryEntry result = await Run(job);

            Assert.AreEqual(RunStatus.Success, result.Status, result.Message);
            Assert.AreEqual("2 Datei(en) an 2 Ziele übertragen, 150 B.", result.Message);
            Assert.IsTrue(File.Exists(Path.Combine(Target("ziel"), "a.pdf")));
            Assert.IsTrue(File.Exists(Path.Combine(Target("zweites"), "b.pdf")));
            Assert.AreEqual(2, JobStateStore.Get(job.Id).SentFiles.Count);
            StringAssert.Contains(result.Recipients, " + ");
        }

        [TestMethod]
        public async Task TwoTargets_FailureOfOneMeansNothingCountsAsSent() {
            string source = CreateFile("a.pdf", 100);
            SendJob job = FolderJob();
            job.AfterSend = AfterSendAction.Delete;
            // Eine Datei an der Stelle des Zielordners: Das Anlegen des Ordners scheitert.
            File.WriteAllText(Target("kaputt"), "x");
            job.ExtraTargets.Add(new TransferTarget { Kind = TransferKind.Folder, Path = Target("kaputt") });

            RunHistoryEntry result = await Run(job);

            Assert.AreEqual(RunStatus.Error, result.Status);
            StringAssert.StartsWith(result.Message, "Ziel 2 (Ordner):");
            Assert.AreEqual(0, JobStateStore.Get(job.Id).SentFiles.Count);
            Assert.IsTrue(File.Exists(source), "Die Quelle darf nicht gelöscht werden, solange ein Ziel fehlt.");
            Assert.AreEqual(0, result.Files.Count);
        }

        [TestMethod]
        public async Task FolderAndMail_MailGoesLastAndOnlyIfTransferWorked() {
            CreateFile("a.pdf", 100);
            SendJob job = FolderJob();
            job.To = "a@example.org";
            // Die E-Mail steht vorn, wird aber nach der Übertragung gesendet.
            job.ExtraTargets.Add(job.Target);
            job.Target = new TransferTarget { Kind = TransferKind.Mail };

            RunHistoryEntry result = await Run(job);
            Assert.AreEqual(RunStatus.Success, result.Status, result.Message);
            Assert.AreEqual(1, result.MailCount);
            CollectionAssert.AreEqual(new[] { "a.pdf" }, mail.AttachmentNames.Single());
            Assert.IsTrue(File.Exists(Path.Combine(Target("ziel"), "a.pdf")));

            // Zweiter Auftrag, dessen Übertragung scheitert: keine E-Mail.
            CreateFile("b.pdf", 100);
            File.WriteAllText(Target("kaputt"), "x");
            job.ExtraTargets[0] = new TransferTarget { Kind = TransferKind.Folder, Path = Target("kaputt") };
            result = await Run(job);
            Assert.AreEqual(RunStatus.Error, result.Status);
            Assert.AreEqual(1, mail.Sent.Count, "Nach der gescheiterten Übertragung darf keine weitere E-Mail rausgehen.");
        }

        [TestMethod]
        public async Task TwoMailTargets_AreRejected() {
            CreateFile("a.pdf");
            SendJob job = FolderJob();
            job.To = "a@example.org";
            job.Target = new TransferTarget { Kind = TransferKind.Mail };
            job.ExtraTargets.Add(new TransferTarget { Kind = TransferKind.Mail });
            RunHistoryEntry result = await Run(job);
            Assert.AreEqual(RunStatus.Error, result.Status);
            StringAssert.Contains(result.Message, "nur ein E-Mail-Ziel");
        }

        [TestMethod]
        public async Task TwoTargets_DryRunListsBothAndChangesNothing() {
            CreateFile("a.pdf", 100);
            SendJob job = FolderJob();
            job.ExtraTargets.Add(new TransferTarget { Kind = TransferKind.Folder, Path = Target("zweites") });
            RunHistoryEntry result = await Run(job, dryRun: true);
            Assert.AreEqual(RunStatus.Success, result.Status);
            StringAssert.Contains(result.Message, "an 2 Ziele");
            Assert.IsFalse(Directory.Exists(Target("ziel")));
            Assert.AreEqual(2, result.Warnings.Count(w => w.StartsWith("Ziel (Ordner)", StringComparison.Ordinal)));
        }

        // --- Namensmuster ---

        [TestMethod]
        public async Task NamePattern_RenamesAtTargetAndInMail() {
            CreateFile("Bericht.pdf", 10, new DateTime(2026, 3, 4, 10, 0, 0, DateTimeKind.Utc));
            SendJob job = FolderJob();
            job.NamePattern = "{date:yyyyMMdd}_{name}_{filedate:yyyy}{ext}";
            job.To = "a@example.org";
            job.ExtraTargets.Add(new TransferTarget { Kind = TransferKind.Mail });

            RunHistoryEntry result = await Run(job);

            Assert.AreEqual(RunStatus.Success, result.Status, result.Message);
            Assert.IsTrue(File.Exists(Path.Combine(Target("ziel"), "20261129_Bericht_2026.pdf")));
            CollectionAssert.AreEqual(new[] { "20261129_Bericht_2026.pdf" }, mail.AttachmentNames.Single());
        }

        [TestMethod]
        public async Task NamePattern_KeepsSubfolderAndAvoidsCollisions() {
            CreateFile(@"x\a.pdf");
            CreateFile(@"x\b.pdf");
            SendJob job = FolderJob();
            job.IncludeSubfolders = true;
            job.Target.KeepFolderStructure = true;
            // Ein Muster ohne {name} gäbe beiden Dateien denselben Namen.
            job.NamePattern = "fest{ext}";
            RunHistoryEntry result = await Run(job);
            Assert.AreEqual(RunStatus.Success, result.Status, result.Message);
            Assert.IsTrue(File.Exists(Path.Combine(Target("ziel"), "x", "fest.pdf")));
            Assert.IsTrue(File.Exists(Path.Combine(Target("ziel"), "x", "fest (2).pdf")));
        }

        // --- ZIP mit Passwort ---

        [TestMethod]
        public async Task ZipPassword_ArchiveIsAesEncryptedAndOpensWithPassword() {
            CreateText("geheim.txt", "Inhalt äöü");
            SendJob job = FolderJob();
            job.ZipAttachments = true;
            job.ZipName = "paket";
            job.ZipPasswordEncrypted = SecureSettings.Encrypt("Pass wort!");

            RunHistoryEntry result = await Run(job);
            Assert.AreEqual(RunStatus.Success, result.Status, result.Message);
            string zipPath = Path.Combine(Target("ziel"), "paket.zip");

            using (var zip = new ICSharpCode.SharpZipLib.Zip.ZipFile(zipPath)) {
                ICSharpCode.SharpZipLib.Zip.ZipEntry entry = zip.GetEntry("geheim.txt");
                Assert.IsTrue(entry.IsCrypted);
                Assert.AreEqual(256, entry.AESKeySize);
                zip.Password = "Pass wort!";
                using (var reader = new StreamReader(zip.GetInputStream(entry), Encoding.UTF8)) {
                    Assert.AreEqual("Inhalt äöü", reader.ReadToEnd());
                }
            }
            // Der Klartext darf nirgends in der Datei stehen.
            Assert.IsFalse(Encoding.UTF8.GetString(File.ReadAllBytes(zipPath)).Contains("Inhalt", StringComparison.Ordinal));
        }

        // --- PGP ---

        private (string PublicKeyFile, PgpSecretKey Secret) CreatePgpKey() {
            var generator = new RsaKeyPairGenerator();
            generator.Init(new RsaKeyGenerationParameters(BigInteger.ValueOf(0x10001), new SecureRandom(), 2048, 12));
            var pair = new PgpKeyPair(PublicKeyAlgorithmTag.RsaGeneral, generator.GenerateKeyPair(), DateTime.UtcNow);
            var secret = new PgpSecretKey(PgpSignature.DefaultCertification, pair, "Test <test@example.org>", SymmetricKeyAlgorithmTag.Aes256,
                "pw".ToCharArray(), true, null, null, new SecureRandom());
            string file = Path.Combine(Root, "empfaenger.asc");
            // Die Hülle schließt die Datei darunter nicht mit.
            using (FileStream output = File.Create(file))
            using (var armored = new ArmoredOutputStream(output)) {
                secret.PublicKey.Encode(armored);
            }
            return (file, secret);
        }

        private static (string Name, byte[] Data) Decrypt(string path, PgpSecretKey secret) {
            using (Stream input = PgpUtilities.GetDecoderStream(File.OpenRead(path))) {
                PgpObject first = new PgpObjectFactory(input).NextPgpObject();
                var list = (PgpEncryptedDataList)first;
                PgpPublicKeyEncryptedData encrypted = list.GetEncryptedDataObjects().Cast<PgpPublicKeyEncryptedData>().First();
                using (Stream clear = encrypted.GetDataStream(secret.ExtractPrivateKey("pw".ToCharArray()))) {
                    var compressed = (PgpCompressedData)new PgpObjectFactory(clear).NextPgpObject();
                    var literal = (PgpLiteralData)new PgpObjectFactory(compressed.GetDataStream()).NextPgpObject();
                    using (var buffer = new MemoryStream()) {
                        literal.GetInputStream().CopyTo(buffer);
                        Assert.IsTrue(encrypted.Verify(), "Integritätsschutz");
                        return (literal.FileName, buffer.ToArray());
                    }
                }
            }
        }

        [TestMethod]
        public async Task Pgp_FilesAreEncryptedForRecipientAndOriginalsStay() {
            (string keyFile, PgpSecretKey secret) = CreatePgpKey();
            string source = CreateText("vertraulich.txt", "streng geheim");
            SendJob job = FolderJob();
            job.PgpPublicKeyFile = keyFile;
            job.To = "a@example.org";
            job.ExtraTargets.Add(new TransferTarget { Kind = TransferKind.Mail });

            RunHistoryEntry result = await Run(job);

            Assert.AreEqual(RunStatus.Success, result.Status, result.Message);
            string encrypted = Path.Combine(Target("ziel"), "vertraulich.txt.pgp");
            Assert.IsTrue(File.Exists(encrypted));
            Assert.IsFalse(File.Exists(Path.Combine(Target("ziel"), "vertraulich.txt")));
            (string name, byte[] data) = Decrypt(encrypted, secret);
            Assert.AreEqual("vertraulich.txt", name);
            Assert.AreEqual("streng geheim", Encoding.UTF8.GetString(data));
            CollectionAssert.AreEqual(new[] { "vertraulich.txt.pgp" }, mail.AttachmentNames.Single());
            Assert.AreEqual("streng geheim", File.ReadAllText(source));
            // Gemerkt wird die Quelldatei, nicht die verschlüsselte Kopie.
            Assert.IsTrue(JobStateStore.Get(job.Id).SentFiles.ContainsKey(source));
        }

        [TestMethod]
        public async Task Pgp_ZipIsEncryptedAsOneFile() {
            (string keyFile, PgpSecretKey secret) = CreatePgpKey();
            CreateText("a.txt", "A");
            CreateText("b.txt", "B");
            SendJob job = FolderJob();
            job.ZipAttachments = true;
            job.ZipName = "paket";
            job.PgpPublicKeyFile = keyFile;

            RunHistoryEntry result = await Run(job);
            Assert.AreEqual(RunStatus.Success, result.Status, result.Message);
            (string name, byte[] data) = Decrypt(Path.Combine(Target("ziel"), "paket.zip.pgp"), secret);
            Assert.AreEqual("paket.zip", name);
            using (var archive = new System.IO.Compression.ZipArchive(new MemoryStream(data))) {
                Assert.AreEqual(2, archive.Entries.Count);
            }
        }

        [TestMethod]
        public async Task Pgp_UnusableKeyFileStopsBeforeAnythingIsSent() {
            CreateFile("a.pdf");
            SendJob job = FolderJob();
            job.PgpPublicKeyFile = CreateText("kein-schluessel.asc", "das ist kein Schlüssel");
            RunHistoryEntry result = await Run(job);
            Assert.AreEqual(RunStatus.Error, result.Status);
            StringAssert.Contains(result.Message, "PGP-Schlüsseldatei");
            Assert.IsFalse(Directory.Exists(Target("ziel")));
        }

        // --- Befehle ---

        [TestMethod]
        public async Task PreCommand_FailureStopsTheRun() {
            CreateFile("a.pdf");
            SendJob job = FolderJob();
            job.PreCommand = "echo Export kaputt& exit 3";
            RunHistoryEntry result = await Run(job);
            Assert.AreEqual(RunStatus.Error, result.Status);
            StringAssert.Contains(result.Message, "Exitcode 3: Export kaputt");
            Assert.IsFalse(Directory.Exists(Target("ziel")));
        }

        [TestMethod]
        public async Task PreCommand_CanProduceTheFilesAndPostCommandSeesTheResult() {
            SendJob job = FolderJob();
            string marker = Path.Combine(Root, "nachher.txt");
            job.PreCommand = $"echo erzeugt> \"{Path.Combine(Files, "export.txt")}\"";
            // Die Zahl nicht ans Ende: "1>" wäre für cmd eine Umleitung.
            job.PostCommand = $"echo %DATASEND_FILE_COUNT% %DATASEND_JOB% %DATASEND_STATUS%> \"{marker}\"";

            RunHistoryEntry result = await Run(job);

            Assert.AreEqual(RunStatus.Success, result.Status, result.Message);
            Assert.IsTrue(File.Exists(Path.Combine(Target("ziel"), "export.txt")));
            Assert.AreEqual("1 Bericht Success", File.ReadAllText(marker).Trim());
        }

        [TestMethod]
        public async Task PostCommand_FailureIsWarningBecauseFilesAreOut() {
            CreateFile("a.pdf");
            SendJob job = FolderJob();
            job.PostCommand = "exit 1";
            RunHistoryEntry result = await Run(job);
            Assert.AreEqual(RunStatus.Warning, result.Status);
            Assert.IsTrue(result.Warnings.Any(w => w.Contains("Befehl nach dem Lauf", StringComparison.Ordinal)));
            Assert.IsTrue(File.Exists(Path.Combine(Target("ziel"), "a.pdf")));
        }

        [TestMethod]
        public async Task Commands_TimeoutAndDryRun() {
            CreateFile("a.pdf");
            SendJob job = FolderJob();
            job.PreCommand = "exit 9";
            // Die Vorschau führt keine Befehle aus.
            Assert.AreEqual(RunStatus.Success, (await Run(job, dryRun: true)).Status);

            var slow = new SendJob { Name = "x", CommandTimeoutSeconds = 5 };
            DateTime begin = DateTime.UtcNow;
            CommandResult result = await CommandRunner.RunAsync("ping -n 30 127.0.0.1 > nul", slow, null, CancellationToken.None);
            Assert.IsTrue(result.TimedOut);
            Assert.IsTrue(DateTime.UtcNow - begin < TimeSpan.FromSeconds(20));
        }

        // --- Erkennung am Inhalt ---

        [TestMethod]
        public async Task DetectByContent_RenamedFileIsNotSentAgain() {
            string first = CreateText("a.txt", "immer derselbe Inhalt");
            SendJob job = FolderJob();
            job.Selection = FileSelection.NotYetSent;
            job.DetectByContent = true;
            Assert.AreEqual(RunStatus.Success, (await Run(job)).Status);

            File.Move(first, Path.Combine(Files, "umbenannt.txt"));
            CreateText("neu.txt", "anderer Inhalt");
            RunHistoryEntry second = await Run(job);

            Assert.AreEqual(RunStatus.Success, second.Status, second.Message);
            CollectionAssert.AreEqual(new[] { "neu.txt" }, second.Files.Select(Path.GetFileName).ToList());

            // Ohne die Option gilt die umbenannte Datei als neu.
            job.DetectByContent = false;
            CreateText("drittes.txt", "noch etwas");
            RunHistoryEntry third = await Run(job);
            CollectionAssert.AreEquivalent(new[] { "drittes.txt", "umbenannt.txt" }, third.Files.Select(Path.GetFileName).ToList());
        }

        // --- Prüfung nach dem Upload ---

        private sealed class LossySession : FolderSessionBase {
            private readonly long reportedSize;
            public int Puts;

            public LossySession(TransferTarget target, long reportedSize) : base(target) {
                this.reportedSize = reportedSize;
            }

            protected override Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) => Task.FromResult(false);
            protected override Task EnsureDirectoryAsync(string directory, CancellationToken cancellationToken) => Task.CompletedTask;
            protected override Task MoveAsync(string from, string to, CancellationToken cancellationToken) => Task.CompletedTask;
            protected override Task<long?> GetSizeAsync(string path, CancellationToken cancellationToken) => Task.FromResult<long?>(reportedSize);
            public override ValueTask DisposeAsync() => ValueTask.CompletedTask;

            protected override Task PutAsync(string localPath, string path, CancellationToken cancellationToken) {
                Puts++;
                return Task.CompletedTask;
            }
        }

        [TestMethod]
        public async Task Verify_SizeMismatchFailsTheUpload() {
            string local = CreateFile("a.pdf", 100);
            var session = new LossySession(new TransferTarget(), reportedSize: 60);
            IOException ex = await Assert.ThrowsAsync<IOException>(() => session.UploadAsync(local, "a.pdf", CancellationToken.None));
            StringAssert.Contains(ex.Message, "60 von 100 Bytes");

            // Abgeschaltet oder passend: kein Fehler.
            await new LossySession(new TransferTarget { VerifyUpload = false }, 60).UploadAsync(local, "a.pdf", CancellationToken.None);
            await new LossySession(new TransferTarget(), 100).UploadAsync(local, "a.pdf", CancellationToken.None);
        }

        [TestMethod]
        public void Describe_AzureHidesSasToken() {
            var job = new SendJob {
                Target = new TransferTarget {
                    Kind = TransferKind.AzureBlob, Host = "https://konto.blob.core.windows.net/berichte?sv=2021&sig=GEHEIM", Path = "2026"
                }
            };
            Assert.AreEqual("https://konto.blob.core.windows.net/berichte/2026", FileTransports.Describe(job));
        }
    }

    [TestClass]
    public class AzureBlobTests : CloudTestBase {
        private LocalHttpServer server = null!;
        private readonly Dictionary<string, byte[]> blobs = new Dictionary<string, byte[]>();
        private readonly Dictionary<string, byte[]> blocks = new Dictionary<string, byte[]>();
        private bool listAllowed = true;

        [TestInitialize]
        public void StartServer() {
            blobs.Clear();
            blocks.Clear();
            listAllowed = true;
            server = new LocalHttpServer(Handle);
        }

        [TestCleanup]
        public void StopServer() {
            server.Dispose();
        }

        private LocalHttpServer.Reply Handle(LocalHttpServer.Call call) {
            var query = System.Web.HttpUtility.ParseQueryString(call.Query);
            if (query["sig"] != "abc") {
                var denied = LocalHttpServer.Reply.Error(403);
                denied.Headers["x-ms-error-code"] = "AuthenticationFailed";
                return denied;
            }
            Assert.AreEqual("2021-08-06", call.Headers["x-ms-version"]);
            Assert.IsTrue(call.Path.StartsWith("container", StringComparison.Ordinal), call.Path);
            string blob = call.Path.Length > 9 ? call.Path.Substring(10) : string.Empty;

            if (blob.Length == 0) {
                Assert.AreEqual("container", query["restype"]);
                if (!listAllowed) {
                    var mismatch = LocalHttpServer.Reply.Error(403);
                    mismatch.Headers["x-ms-error-code"] = "AuthorizationPermissionMismatch";
                    return mismatch;
                }
                return LocalHttpServer.Reply.Ok("<EnumerationResults/>");
            }

            if (call.Method == "HEAD") {
                return blobs.TryGetValue(blob, out byte[]? existing)
                    ? new LocalHttpServer.Reply { ContentLength = existing.Length }
                    : new LocalHttpServer.Reply { Status = 404, ContentLength = 0 };
            }

            Assert.AreEqual("PUT", call.Method);
            switch (query["comp"]) {
                case "block":
                    blocks[query["blockid"]!] = call.Body;
                    return LocalHttpServer.Reply.Error(201);
                case "blocklist": {
                    using (var whole = new MemoryStream()) {
                        string? length = null;
                        foreach (Match match in Regex.Matches(call.Text, "<Latest>([^<]+)</Latest>")) {
                            string id = match.Groups[1].Value;
                            length ??= id.Length.ToString();
                            Assert.AreEqual(length, id.Length.ToString(), "Alle Block-IDs müssen gleich lang sein.");
                            whole.Write(blocks[id]);
                        }
                        blobs[blob] = whole.ToArray();
                    }
                    return LocalHttpServer.Reply.Error(201);
                }
                default:
                    Assert.AreEqual("BlockBlob", call.Headers["x-ms-blob-type"]);
                    blobs[blob] = call.Body;
                    return LocalHttpServer.Reply.Error(201);
            }
        }

        private TransferTarget AzureTarget(string sas = "?sv=2021&sig=abc") {
            return new TransferTarget {
                Kind = TransferKind.AzureBlob, Host = server.Url + "/container", PasswordEncrypted = SecureSettings.Encrypt(sas)
            };
        }

        [TestMethod]
        public async Task Upload_WithPrefixRenameAndVerification() {
            string local = CreateFile("Bericht äöü #1.pdf", 2000);
            TransferTarget target = AzureTarget();
            target.WhenExists = ExistingFileAction.Rename;

            await using (ITransferSession session = await new AzureBlobTransport().OpenAsync(target, "/berichte/2026/", CancellationToken.None)) {
                Assert.AreEqual("Container erreichbar", session.Info);
                await session.UploadAsync(local, "Q4/Bericht äöü #1.pdf", CancellationToken.None);
                Assert.AreEqual("Q4/Bericht äöü #1 (2).pdf", await session.UploadAsync(local, "Q4/Bericht äöü #1.pdf", CancellationToken.None));
            }

            Assert.AreEqual(0, server.Failures.Count, string.Join("; ", server.Failures));
            Assert.AreEqual(2000, blobs["berichte/2026/Q4/Bericht äöü #1.pdf"].Length);
            Assert.IsTrue(blobs.ContainsKey("berichte/2026/Q4/Bericht äöü #1 (2).pdf"));
        }

        [TestMethod]
        public async Task Upload_LargeFileGoesUpInBlocks() {
            int size = (int)AzureBlobTransport.SingleRequestLimit + AzureBlobTransport.BlockSize + 5;
            string local = CreateLargeFile("gross.bin", size);
            await using (ITransferSession session = await new AzureBlobTransport().OpenAsync(AzureTarget(), string.Empty, CancellationToken.None)) {
                await session.UploadAsync(local, "gross.bin", CancellationToken.None);
            }
            Assert.AreEqual(0, server.Failures.Count, string.Join("; ", server.Failures));
            Assert.AreEqual(Hash(File.ReadAllBytes(local)), Hash(blobs["gross.bin"]));
            Assert.AreEqual(10, blocks.Count);
        }

        [TestMethod]
        public async Task SasUrlInAddressField_WorksWithoutSeparateToken() {
            string local = CreateFile("a.pdf", 10);
            var target = new TransferTarget { Kind = TransferKind.AzureBlob, Host = server.Url + "/container?sv=2021&sig=abc" };
            await using (ITransferSession session = await new AzureBlobTransport().OpenAsync(target, string.Empty, CancellationToken.None)) {
                await session.UploadAsync(local, "a.pdf", CancellationToken.None);
            }
            Assert.IsTrue(blobs.ContainsKey("a.pdf"));
        }

        [TestMethod]
        public async Task RejectedToken_IsNotRetriedAndWriteOnlyTokenIsAccepted() {
            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => new AzureBlobTransport().OpenAsync(AzureTarget("sig=falsch"), string.Empty, CancellationToken.None));
            StringAssert.Contains(ex.Message, "AuthenticationFailed");

            listAllowed = false;
            await using (ITransferSession session = await new AzureBlobTransport().OpenAsync(AzureTarget(), string.Empty, CancellationToken.None)) {
                StringAssert.Contains(session.Info, "nicht auflisten");
            }

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => new AzureBlobTransport().OpenAsync(new TransferTarget { Host = "konto" }, string.Empty, CancellationToken.None));
        }
    }
}
