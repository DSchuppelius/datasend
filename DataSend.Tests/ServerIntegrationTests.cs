using DataSend.Models;
using DataSend.Services;
using DataSend.Services.Transfers;

namespace DataSend.Tests {
    /// <summary>
    /// FTP, FTPS und SFTP gegen echte Server auf localhost (siehe TestServers\*.py). Läuft nur,
    /// wenn DATASEND_TEST_SERVERS auf den Ordner zeigt, unter dem die Server ihre Dateien ablegen
    /// (Unterordner "ftp" und "sftp"); die Ports sind 2121 (FTP), 2122 (FTPS) und 2222 (SFTP).
    /// </summary>
    [TestClass]
    public class ServerIntegrationTests : TestEnvironment {
        private string serverRoot = string.Empty;

        [TestInitialize]
        public void RequireServers() {
            serverRoot = Environment.GetEnvironmentVariable("DATASEND_TEST_SERVERS") ?? string.Empty;
            if (serverRoot.Length == 0) {
                Assert.Inconclusive("Nur mit DATASEND_TEST_SERVERS=<Ordner der Testserver>.");
            }
        }

        private static TransferTarget Target(TransferKind kind, int port, string password = "p") {
            return new TransferTarget {
                Kind = kind,
                Host = "127.0.0.1",
                Port = port,
                User = "u",
                PasswordEncrypted = SecureSettings.Encrypt(password),
                FtpSecurity = FtpSecurity.None,
                TimeoutSeconds = 15
            };
        }

        // Derselbe Ablauf für alle drei Protokolle: Unterordner anlegen, Umlaute, .part, Umbenennen, Überschreiben, Auslassen.
        private async Task ExerciseAsync(IFileTransport transport, TransferTarget target, string remotePath, string localFolder) {
            string run = Guid.NewGuid().ToString("N").Substring(0, 8);
            string local = CreateFile("Bericht äöü.pdf", 3000);
            string relative = $"{run}/tief/Bericht äöü.pdf";
            string folder = Path.Combine(localFolder, run, "tief");

            target.UseTempName = true;
            target.WhenExists = ExistingFileAction.Rename;
            await using (ITransferSession session = await transport.OpenAsync(target, remotePath, CancellationToken.None)) {
                Assert.AreEqual(relative, await session.UploadAsync(local, relative, CancellationToken.None));
                Assert.AreEqual($"{run}/tief/Bericht äöü (2).pdf", await session.UploadAsync(local, relative, CancellationToken.None));
            }
            Assert.AreEqual(3000, new FileInfo(Path.Combine(folder, "Bericht äöü.pdf")).Length);
            Assert.IsTrue(File.Exists(Path.Combine(folder, "Bericht äöü (2).pdf")));
            Assert.AreEqual(0, Directory.GetFiles(folder, "*.part").Length);

            File.WriteAllBytes(local, new byte[500]);
            target.WhenExists = ExistingFileAction.Skip;
            await using (ITransferSession session = await transport.OpenAsync(target, remotePath, CancellationToken.None)) {
                Assert.IsNull(await session.UploadAsync(local, relative, CancellationToken.None));
            }
            Assert.AreEqual(3000, new FileInfo(Path.Combine(folder, "Bericht äöü.pdf")).Length);

            target.WhenExists = ExistingFileAction.Overwrite;
            target.UseTempName = false;
            await using (ITransferSession session = await transport.OpenAsync(target, remotePath, CancellationToken.None)) {
                await session.UploadAsync(local, relative, CancellationToken.None);
            }
            Assert.AreEqual(500, new FileInfo(Path.Combine(folder, "Bericht äöü.pdf")).Length);

            // Mit .part über eine vorhandene Datei: Das Umbenennen muss sie ersetzen.
            File.WriteAllBytes(local, new byte[700]);
            target.UseTempName = true;
            await using (ITransferSession session = await transport.OpenAsync(target, remotePath, CancellationToken.None)) {
                await session.UploadAsync(local, relative, CancellationToken.None);
            }
            Assert.AreEqual(700, new FileInfo(Path.Combine(folder, "Bericht äöü.pdf")).Length);
        }

        [TestMethod]
        public async Task Ftp_UploadsIntoSubfolders() {
            await ExerciseAsync(new FtpTransport(), Target(TransferKind.Ftp, 2121), "/eingang", Path.Combine(serverRoot, "ftp", "eingang"));
        }

        [TestMethod]
        public async Task Ftp_ActiveModeAndRootFolder() {
            TransferTarget target = Target(TransferKind.Ftp, 2121);
            target.FtpPassive = false;
            await ExerciseAsync(new FtpTransport(), target, string.Empty, Path.Combine(serverRoot, "ftp"));
        }

        [TestMethod]
        public async Task Ftp_WrongPassword_IsAuthenticationError() {
            await Assert.ThrowsAsync<FluentFTP.Exceptions.FtpAuthenticationException>(
                () => new FtpTransport().OpenAsync(Target(TransferKind.Ftp, 2121, "falsch"), "/", CancellationToken.None));
        }

        [TestMethod]
        public async Task Ftps_ExplicitTls_WithSelfSignedCertificate() {
            TransferTarget target = Target(TransferKind.Ftp, 2122);
            target.FtpSecurity = FtpSecurity.Explicit;

            // Ohne Erlaubnis wird das selbst signierte Zertifikat abgelehnt.
            await Assert.ThrowsAsync<System.Security.Authentication.AuthenticationException>(
                () => new FtpTransport().OpenAsync(target, "/", CancellationToken.None));

            target.AcceptInvalidCertificates = true;
            await ExerciseAsync(new FtpTransport(), target, "/tls", Path.Combine(serverRoot, "ftp", "tls"));
        }

        [TestMethod]
        public async Task Sftp_UploadsIntoSubfolders_AbsoluteAndRelative() {
            await ExerciseAsync(new SftpTransport(), Target(TransferKind.Sftp, 2222), "/eingang/neu", Path.Combine(serverRoot, "sftp", "eingang", "neu"));
            await ExerciseAsync(new SftpTransport(), Target(TransferKind.Sftp, 2222), "relativ", Path.Combine(serverRoot, "sftp", "relativ"));
            await ExerciseAsync(new SftpTransport(), Target(TransferKind.Sftp, 2222), string.Empty, Path.Combine(serverRoot, "sftp"));
        }

        // Ein halber Upload aus einem abgebrochenen Versuch: Der nächste hängt nur den Rest an.
        private async Task ResumeAsync(IFileTransport transport, TransferTarget target, string scope, string localFolder) {
            string name = Guid.NewGuid().ToString("N").Substring(0, 8) + ".bin";
            string local = Path.Combine(Files, name);
            var data = new byte[300000];
            new Random(7).NextBytes(data);
            File.WriteAllBytes(local, data);

            Directory.CreateDirectory(localFolder);
            string partial = Path.Combine(localFolder, name + ".part");
            File.WriteAllBytes(partial, data.Take(120000).ToArray());
            FolderSessionBase.RememberStartedUpload(scope, name + ".part", local);

            target.UseTempName = true;
            await using (ITransferSession session = await transport.OpenAsync(target, "/fortsetzen", CancellationToken.None)) {
                await session.UploadAsync(local, name, CancellationToken.None);
            }
            CollectionAssert.AreEqual(data, File.ReadAllBytes(Path.Combine(localFolder, name)));

            // Ein Rest, den dieser Prozess nicht selbst begonnen hat, wird nicht fortgesetzt, sondern ersetzt.
            string other = Guid.NewGuid().ToString("N").Substring(0, 8) + ".bin";
            string otherLocal = Path.Combine(Files, other);
            File.WriteAllBytes(otherLocal, data);
            File.WriteAllBytes(Path.Combine(localFolder, other + ".part"), new byte[5000]);
            await using (ITransferSession session = await transport.OpenAsync(target, "/fortsetzen", CancellationToken.None)) {
                await session.UploadAsync(otherLocal, other, CancellationToken.None);
            }
            CollectionAssert.AreEqual(data, File.ReadAllBytes(Path.Combine(localFolder, other)));
        }

        [TestMethod]
        public async Task Ftp_ResumesInterruptedUpload() {
            await ResumeAsync(new FtpTransport(), Target(TransferKind.Ftp, 2121), "ftp|127.0.0.1|2121|u|/fortsetzen",
                Path.Combine(serverRoot, "ftp", "fortsetzen"));
        }

        [TestMethod]
        public async Task Sftp_ResumesInterruptedUpload() {
            await ResumeAsync(new SftpTransport(), Target(TransferKind.Sftp, 2222), "sftp|127.0.0.1|2222|u|/fortsetzen",
                Path.Combine(serverRoot, "sftp", "fortsetzen"));
        }

        // Prüfsumme (wo der Server eine nennt), Drosselung und Löschen – für beide Protokolle derselbe Ablauf.
        private async Task ExtrasAsync(IFileTransport transport, TransferTarget target, string localFolder) {
            string name = Guid.NewGuid().ToString("N").Substring(0, 8) + ".bin";
            string local = Path.Combine(Files, name);
            var data = new byte[200000];
            new Random(3).NextBytes(data);
            File.WriteAllBytes(local, data);

            target.VerifyChecksum = true;
            target.RateLimitKb = 400;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            await using (ITransferSession session = await transport.OpenAsync(target, "/extras", CancellationToken.None)) {
                await session.UploadAsync(local, name, CancellationToken.None);
                watch.Stop();
                CollectionAssert.AreEqual(data, File.ReadAllBytes(Path.Combine(localFolder, name)));
                // 200 kB bei 400 KB/s: etwa eine halbe Sekunde.
                Assert.IsTrue(watch.Elapsed.TotalSeconds > 0.25, $"nicht gebremst: {watch.Elapsed.TotalSeconds:0.00} s");

                var cleanup = (IRemoteCleanup)session;
                await cleanup.DeleteAsync(name, CancellationToken.None);
                Assert.IsFalse(File.Exists(Path.Combine(localFolder, name)));
                await cleanup.DeleteAsync(name, CancellationToken.None);
            }
        }

        [TestMethod]
        public async Task Ftp_ChecksumThrottleAndDelete() {
            await ExtrasAsync(new FtpTransport(), Target(TransferKind.Ftp, 2121), Path.Combine(serverRoot, "ftp", "extras"));
        }

        [TestMethod]
        public async Task Sftp_ChecksumThrottleAndDelete() {
            await ExtrasAsync(new SftpTransport(), Target(TransferKind.Sftp, 2222), Path.Combine(serverRoot, "sftp", "extras"));
        }

        [TestMethod]
        public async Task Sftp_WrongPassword_IsAuthenticationError() {
            await Assert.ThrowsAsync<Renci.SshNet.Common.SshAuthenticationException>(
                () => new SftpTransport().OpenAsync(Target(TransferKind.Sftp, 2222, "falsch"), "/", CancellationToken.None));
        }

        [TestMethod]
        public async Task Sftp_FingerprintPinning() {
            TransferTarget target = Target(TransferKind.Sftp, 2222);
            string fingerprint = await FileTransports.TestAsync(target, CancellationToken.None);
            StringAssert.StartsWith(fingerprint, "SHA256:");

            target.HostKeyFingerprint = fingerprint;
            Assert.AreEqual(fingerprint, await FileTransports.TestAsync(target, CancellationToken.None));

            target.HostKeyFingerprint = "SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => FileTransports.TestAsync(target, CancellationToken.None));
            StringAssert.Contains(ex.Message, "anderen Schlüssel");
        }

        [TestMethod]
        public async Task Runner_SftpJobEndToEnd() {
            CreateFile(@"quelle\a.pdf", 100);
            CreateFile(@"quelle\sub\b.pdf", 200);
            string run = Guid.NewGuid().ToString("N").Substring(0, 8);
            var job = new SendJob {
                Name = "SFTP-Test",
                Sources = new List<string> { Path.Combine(Files, "quelle") },
                IncludeSubfolders = true,
                Target = Target(TransferKind.Sftp, 2222)
            };
            job.Target.Path = $"/lauf/{run}/{{date:yyyy}}";
            job.Target.KeepFolderStructure = true;

            var runner = new JobRunner(new FakeTransport(), new AppSettings());
            RunHistoryEntry result = await runner.RunAsync(job, new RunOptions(), null, CancellationToken.None);

            Assert.AreEqual(RunStatus.Success, result.Status, result.Message);
            string folder = Path.Combine(serverRoot, "sftp", "lauf", run, DateTime.Now.Year.ToString());
            Assert.AreEqual(100, new FileInfo(Path.Combine(folder, "a.pdf")).Length);
            Assert.AreEqual(200, new FileInfo(Path.Combine(folder, "sub", "b.pdf")).Length);
        }
    }
}
