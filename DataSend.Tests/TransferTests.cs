using System.Net;
using System.Text;
using DataSend.Models;
using DataSend.Services;
using DataSend.Services.Transfers;

namespace DataSend.Tests {
    /// <summary>Merkt sich die Uploads, statt sie auszuführen, und scheitert auf Wunsch.</summary>
    public sealed class FakeFileTransport : IFileTransport {
        public List<string> Uploaded { get; } = new List<string>();
        public int Sessions { get; private set; }
        public int Attempts { get; private set; }
        public string OpenedPath { get; private set; } = string.Empty;

        /// <summary>Wird vor jedem Upload gefragt; eine zurückgegebene Ausnahme lässt ihn scheitern.</summary>
        public Func<int, string, Exception?>? Fail { get; set; }

        /// <summary>Relative Pfade, die das Ziel als "schon vorhanden" auslässt.</summary>
        public HashSet<string> Existing { get; } = new HashSet<string>();

        public Task<ITransferSession> OpenAsync(TransferTarget target, string path, CancellationToken cancellationToken) {
            Sessions++;
            OpenedPath = path;
            return Task.FromResult<ITransferSession>(new Session(this));
        }

        private sealed class Session : ITransferSession {
            private readonly FakeFileTransport owner;

            public Session(FakeFileTransport owner) {
                this.owner = owner;
            }

            public string Info => string.Empty;

            public Task<string?> UploadAsync(string localPath, string relativePath, CancellationToken cancellationToken) {
                owner.Attempts++;
                Exception? failure = owner.Fail?.Invoke(owner.Attempts, relativePath);
                if (failure != null) {
                    return Task.FromException<string?>(failure);
                }
                Assert.IsTrue(File.Exists(localPath), $"Datei fehlt beim Upload: {localPath}");
                if (owner.Existing.Contains(relativePath)) {
                    return Task.FromResult<string?>(null);
                }
                owner.Uploaded.Add(relativePath);
                return Task.FromResult<string?>(relativePath);
            }

            public ValueTask DisposeAsync() {
                return ValueTask.CompletedTask;
            }
        }
    }

    [TestClass]
    public class TransferRunnerTests : TestEnvironment {
        private static readonly DateTime Now = new DateTime(2026, 11, 29, 12, 0, 0);
        private FakeTransport mail = new FakeTransport();
        private FakeFileTransport files = new FakeFileTransport();
        private AppSettings settings = new AppSettings();

        [TestInitialize]
        public void SetUp() {
            mail = new FakeTransport();
            files = new FakeFileTransport();
            settings = new AppSettings { SmtpHost = "smtp.example.org", FromAddress = "versand@example.org" };
        }

        private SendJob Job(TransferKind kind = TransferKind.Sftp) {
            return new SendJob {
                Name = "Upload",
                Sources = new List<string> { Files },
                IncludeSubfolders = true,
                RetryDelaySeconds = 0,
                Target = new TransferTarget { Kind = kind, Host = "files.example.org", User = "u", Path = "/eingang/{date:yyyy-MM}" }
            };
        }

        private Task<RunHistoryEntry> Run(SendJob job, bool dryRun = false, Func<TransferKind, IFileTransport>? transports = null) {
            var runner = new JobRunner(mail, settings, transports ?? (kind => files)) {
                Clock = () => Now,
                Delay = (delay, token) => Task.CompletedTask
            };
            return runner.RunAsync(job, new RunOptions { DryRun = dryRun }, null, CancellationToken.None);
        }

        [TestMethod]
        public async Task UploadsFlatAndRecordsRun() {
            CreateFile("a.pdf", 100);
            CreateFile(@"sub\b.pdf", 50);
            SendJob job = Job();

            RunHistoryEntry result = await Run(job);

            Assert.AreEqual(RunStatus.Success, result.Status, result.Message);
            Assert.AreEqual("2 Datei(en) per SFTP übertragen, 150 B.", result.Message);
            Assert.AreEqual("sftp://files.example.org/eingang/{date:yyyy-MM}", result.Recipients);
            Assert.AreEqual("/eingang/2026-11", files.OpenedPath);
            CollectionAssert.AreEqual(new[] { "a.pdf", "b.pdf" }, files.Uploaded);
            Assert.AreEqual(0, mail.Attempts, "Ohne Benachrichtigung geht keine E-Mail raus.");
            Assert.AreEqual(2, JobStateStore.Get(job.Id).SentFiles.Count);
            Assert.AreEqual(Now.ToUniversalTime(), JobStateStore.Get(job.Id).LastSuccessUtc);
        }

        [TestMethod]
        public async Task NoMailSettingsNeededWithoutNotification() {
            CreateFile("a.pdf");
            settings = new AppSettings();
            RunHistoryEntry result = await Run(Job());
            Assert.AreEqual(RunStatus.Success, result.Status, result.Message);
        }

        [TestMethod]
        public async Task KeepFolderStructure_PreservesSubfolders() {
            CreateFile("a.pdf");
            CreateFile(@"2026\nov\b.pdf");
            SendJob job = Job();
            job.Target.KeepFolderStructure = true;
            await Run(job);
            CollectionAssert.AreEqual(new[] { "2026/nov/b.pdf", "a.pdf" }, files.Uploaded);
        }

        [TestMethod]
        public async Task Flat_SameNamesFromSubfoldersGetCounter() {
            CreateFile("a.pdf");
            CreateFile(@"sub\a.pdf");
            await Run(Job());
            CollectionAssert.AreEquivalent(new[] { "a.pdf", "a (2).pdf" }, files.Uploaded);
        }

        [TestMethod]
        public async Task Zip_UploadsSingleArchive() {
            CreateFile("a.pdf");
            CreateFile("b.pdf");
            SendJob job = Job();
            job.ZipAttachments = true;
            job.ZipName = "{job}_{date:yyyyMMdd}";

            RunHistoryEntry result = await Run(job);

            CollectionAssert.AreEqual(new[] { "Upload_20261129.zip" }, files.Uploaded);
            Assert.AreEqual(2, result.Files.Count);
        }

        [TestMethod]
        public async Task TransientFailure_ReconnectsAndContinues() {
            CreateFile("a.pdf");
            CreateFile("b.pdf");
            CreateFile("c.pdf");
            files.Fail = (attempt, path) => attempt == 2 ? new IOException("Verbindung getrennt") : null;
            SendJob job = Job();
            job.RetryCount = 1;

            RunHistoryEntry result = await Run(job);

            Assert.AreEqual(RunStatus.Success, result.Status, result.Message);
            CollectionAssert.AreEqual(new[] { "a.pdf", "b.pdf", "c.pdf" }, files.Uploaded);
            Assert.AreEqual(2, files.Sessions, "Nach dem Fehler wird neu verbunden.");
        }

        [TestMethod]
        public async Task PermanentFailure_KeepsWhatWasUploaded() {
            string first = CreateFile("a.pdf");
            string second = CreateFile("b.pdf");
            files.Fail = (attempt, path) => path == "b.pdf" ? new IOException("Platte voll") : null;
            SendJob job = Job();
            job.RetryCount = 1;
            job.AfterSend = AfterSendAction.Delete;

            RunHistoryEntry result = await Run(job);

            Assert.AreEqual(RunStatus.Error, result.Status);
            StringAssert.Contains(result.Message, "Nach 1 von 2 Dateien abgebrochen");
            StringAssert.Contains(result.Message, "Platte voll");
            Assert.IsFalse(File.Exists(first), "Die übertragene Datei wird nachbereitet.");
            Assert.IsTrue(File.Exists(second), "Die nicht übertragene Datei bleibt liegen.");
            Assert.IsNull(JobStateStore.Get(job.Id).LastSuccessUtc);
        }

        [TestMethod]
        public async Task AuthenticationFailure_IsNotRetried() {
            CreateFile("a.pdf");
            files.Fail = (attempt, path) => new Renci.SshNet.Common.SshAuthenticationException("Permission denied");
            SendJob job = Job();
            job.RetryCount = 5;
            RunHistoryEntry result = await Run(job);
            Assert.AreEqual(RunStatus.Error, result.Status);
            Assert.AreEqual(1, files.Attempts);
        }

        [TestMethod]
        public async Task ExistingFileAtTarget_IsSkippedWithHintButCountsAsDone() {
            CreateFile("a.pdf");
            CreateFile("b.pdf");
            files.Existing.Add("a.pdf");
            SendJob job = Job();
            job.Selection = FileSelection.NotYetSent;

            RunHistoryEntry result = await Run(job);

            Assert.AreEqual(RunStatus.Success, result.Status);
            StringAssert.Contains(result.Warnings.Single(), "a.pdf");
            await Run(job);
            Assert.AreEqual(2, files.Attempts, "Die ausgelassene Datei kommt beim nächsten Lauf nicht wieder.");
        }

        [TestMethod]
        public async Task Notification_SendsMailWithoutAttachments() {
            CreateFile("a.pdf", 100);
            SendJob job = Job();
            job.NotifyByMail = true;
            job.To = "team@example.org";
            job.Subject = "{count} Datei(en) hochgeladen";

            RunHistoryEntry result = await Run(job);

            Assert.AreEqual(RunStatus.Success, result.Status, result.Message);
            OutgoingMail notification = mail.Sent.Single();
            Assert.AreEqual("1 Datei(en) hochgeladen", notification.Subject);
            Assert.AreEqual(0, notification.Attachments.Count);
            StringAssert.Contains(notification.Body, "a.pdf");
        }

        [TestMethod]
        public async Task Notification_FailureIsWarningBecauseFilesArrived() {
            CreateFile("a.pdf");
            mail.Fail = (attempt, m) => new IOException("SMTP weg");
            SendJob job = Job();
            job.NotifyByMail = true;
            job.To = "team@example.org";
            job.RetryCount = 0;

            RunHistoryEntry result = await Run(job);

            Assert.AreEqual(RunStatus.Warning, result.Status);
            CollectionAssert.AreEqual(new[] { "a.pdf" }, files.Uploaded);
            Assert.IsNotNull(JobStateStore.Get(job.Id).LastSuccessUtc);
        }

        [TestMethod]
        public async Task Notification_NeedsRecipient() {
            CreateFile("a.pdf");
            SendJob job = Job();
            job.NotifyByMail = true;
            RunHistoryEntry result = await Run(job);
            Assert.AreEqual(RunStatus.Error, result.Status);
            Assert.AreEqual(0, files.Sessions);
        }

        [TestMethod]
        public async Task DryRun_ListsTargetsWithoutConnecting() {
            CreateFile("a.pdf");
            SendJob job = Job();
            job.Target.KeepFolderStructure = true;
            RunHistoryEntry result = await Run(job, dryRun: true);
            Assert.AreEqual(RunStatus.Success, result.Status);
            Assert.AreEqual(0, files.Sessions);
            Assert.IsTrue(result.Warnings.Any(w => w.Contains("a.pdf")));
        }

        [TestMethod]
        public async Task NoFiles_IsSkippedWithoutConnecting() {
            RunHistoryEntry result = await Run(Job());
            Assert.AreEqual(RunStatus.Skipped, result.Status);
            Assert.AreEqual(0, files.Sessions);
        }

        [TestMethod]
        public async Task FolderTarget_EndToEndWithArchive() {
            string source = CreateFile(@"eingang\a.pdf", 100);
            CreateFile(@"eingang\sub\b.pdf", 50);
            string target = Path.Combine(Root, "ziel");
            SendJob job = Job(TransferKind.Folder);
            job.Sources = new List<string> { Path.Combine(Files, "eingang") };
            job.Target.Path = Path.Combine(target, "{date:yyyy}");
            job.Target.KeepFolderStructure = true;
            job.Target.UseTempName = true;
            job.AfterSend = AfterSendAction.Move;
            job.ArchiveFolder = Path.Combine(Root, "archiv");

            RunHistoryEntry result = await Run(job, transports: FileTransports.Create);

            Assert.AreEqual(RunStatus.Success, result.Status, result.Message);
            Assert.AreEqual(100, new FileInfo(Path.Combine(target, "2026", "a.pdf")).Length);
            Assert.AreEqual(50, new FileInfo(Path.Combine(target, "2026", "sub", "b.pdf")).Length);
            Assert.AreEqual(0, Directory.GetFiles(target, "*.part", SearchOption.AllDirectories).Length);
            Assert.IsFalse(File.Exists(source));
            Assert.IsTrue(File.Exists(Path.Combine(Root, "archiv", "a.pdf")));
        }
    }

    [TestClass]
    public class FolderTransportTests : TestEnvironment {
        private async Task<string?> Upload(TransferTarget target, string local, string relative) {
            await using (ITransferSession session = await new FolderTransport().OpenAsync(target, Path.Combine(Root, "ziel"), CancellationToken.None)) {
                return await session.UploadAsync(local, relative, CancellationToken.None);
            }
        }

        [TestMethod]
        public async Task ExistingFile_OverwriteRenameSkip() {
            string local = CreateFile("a.pdf", 10);
            var target = new TransferTarget { Kind = TransferKind.Folder };
            string destination = Path.Combine(Root, "ziel", "a.pdf");

            Assert.AreEqual("a.pdf", await Upload(target, local, "a.pdf"));

            File.WriteAllBytes(local, new byte[20]);
            target.WhenExists = ExistingFileAction.Skip;
            Assert.IsNull(await Upload(target, local, "a.pdf"));
            Assert.AreEqual(10, new FileInfo(destination).Length);

            target.WhenExists = ExistingFileAction.Rename;
            Assert.AreEqual("a (2).pdf", await Upload(target, local, "a.pdf"));
            Assert.AreEqual("a (3).pdf", await Upload(target, local, "a.pdf"));

            target.WhenExists = ExistingFileAction.Overwrite;
            await Upload(target, local, "a.pdf");
            Assert.AreEqual(20, new FileInfo(destination).Length);
        }

        [TestMethod]
        public async Task RelativePath_CannotEscapeTargetFolder() {
            string local = CreateFile("a.pdf");
            string? location = await Upload(new TransferTarget(), local, @"..\..\sub\a.pdf");
            Assert.AreEqual("sub/a.pdf", location);
            Assert.IsTrue(File.Exists(Path.Combine(Root, "ziel", "sub", "a.pdf")));
        }

        [TestMethod]
        public async Task KeepsLastWriteTime() {
            DateTime stamp = new DateTime(2025, 5, 4, 3, 2, 0, DateTimeKind.Utc);
            string local = CreateFile("a.pdf", lastWriteUtc: stamp);
            await Upload(new TransferTarget(), local, "a.pdf");
            Assert.AreEqual(stamp, File.GetLastWriteTimeUtc(Path.Combine(Root, "ziel", "a.pdf")));
        }
    }

    [TestClass]
    public class FileTransportsTests {
        [TestMethod]
        public void Describe_ShowsTargetWithoutCredentials() {
            var job = new SendJob { To = "a@example.org; b@example.org" };
            Assert.AreEqual("a@example.org; b@example.org", FileTransports.Describe(job));

            job.Target = new TransferTarget { Kind = TransferKind.Ftp, Host = "ftp.example.org", Path = "eingang", FtpSecurity = FtpSecurity.Explicit };
            Assert.AreEqual("ftps://ftp.example.org/eingang", FileTransports.Describe(job));

            job.Target = new TransferTarget { Kind = TransferKind.Sftp, Host = "s.example.org", Path = "" };
            Assert.AreEqual("sftp://s.example.org", FileTransports.Describe(job));

            job.Target = new TransferTarget { Kind = TransferKind.WebDav, Path = "https://name:geheim@cloud.example.org/dav/x" };
            Assert.AreEqual("https://cloud.example.org/dav/x", FileTransports.Describe(job));
        }

        [TestMethod]
        public void ParseHeaders_ReadsNameValueLines() {
            var headers = FileTransports.ParseHeaders("X-Api-Key: abc:def\r\nohne doppelpunkt\r\n Accept :  application/json ");
            Assert.AreEqual(2, headers.Count);
            Assert.AreEqual("X-Api-Key", headers[0].Key);
            Assert.AreEqual("abc:def", headers[0].Value);
            Assert.AreEqual("application/json", headers[1].Value);
        }

        [TestMethod]
        public void SftpFingerprint_ComparesWithoutPrefixAndPadding() {
            Assert.AreEqual(SftpTransport.NormalizeFingerprint("SHA256:abc/DEF+1="), SftpTransport.NormalizeFingerprint(" abc/DEF+1 "));
            Assert.AreEqual(string.Empty, SftpTransport.NormalizeFingerprint(null));
        }

        [TestMethod]
        public void Export_DropsTargetPassword() {
            string file = Path.Combine(Path.GetTempPath(), $"DataSend.Tests.{Guid.NewGuid():N}.json");
            try {
                var job = new SendJob { Name = "A", Target = new TransferTarget { Kind = TransferKind.Sftp, PasswordEncrypted = "GEHEIM" } };
                JobStore.Export(new[] { job }, file);
                Assert.IsFalse(File.ReadAllText(file).Contains("GEHEIM"));
                Assert.AreEqual("GEHEIM", job.Target.PasswordEncrypted, "Der Auftrag selbst behält sein Passwort.");
                Assert.AreEqual(TransferKind.Sftp, JobStore.ReadExport(file).Single().Target.Kind);
            } finally {
                File.Delete(file);
            }
        }
    }

    /// <summary>WebDAV und HTTP-Upload gegen einen Server, der nur für den Test auf localhost lauscht.</summary>
    [TestClass]
    public class WebTransportTests : TestEnvironment {
        private TestWebServer server = null!;

        [TestInitialize]
        public void StartServer() {
            server = new TestWebServer(Path.Combine(Root, "web"));
        }

        [TestCleanup]
        public void StopServer() {
            server.Dispose();
        }

        private TransferTarget Target(TransferKind kind) {
            return new TransferTarget {
                Kind = kind,
                User = "name",
                PasswordEncrypted = SecureSettings.Encrypt("geheim"),
                HttpHeaders = "X-Api-Key: 123",
                TimeoutSeconds = 10
            };
        }

        [TestMethod]
        public async Task WebDav_CreatesFoldersUploadsAndRenames() {
            string local = CreateFile("Bericht Größe.pdf", 300);
            TransferTarget target = Target(TransferKind.WebDav);
            target.UseTempName = true;
            target.WhenExists = ExistingFileAction.Rename;

            await using (ITransferSession session = await new WebDavTransport().OpenAsync(target, server.Url + "dav/Ordner neu", CancellationToken.None)) {
                Assert.AreEqual("2026/Bericht Größe.pdf", await session.UploadAsync(local, "2026/Bericht Größe.pdf", CancellationToken.None));
                Assert.AreEqual("2026/Bericht Größe (2).pdf", await session.UploadAsync(local, "2026/Bericht Größe.pdf", CancellationToken.None));
            }

            string folder = Path.Combine(Root, "web", "dav", "Ordner neu", "2026");
            Assert.AreEqual(300, new FileInfo(Path.Combine(folder, "Bericht Größe.pdf")).Length);
            Assert.IsTrue(File.Exists(Path.Combine(folder, "Bericht Größe (2).pdf")));
            Assert.AreEqual(0, Directory.GetFiles(folder, "*.part").Length);
            Assert.IsTrue(server.Requests.All(r => r.Authorized && r.ApiKey == "123"), "Anmeldung und Kopfzeilen gehen mit jeder Anfrage mit.");
        }

        [TestMethod]
        public async Task WebDav_WrongPassword_FailsOnOpen() {
            TransferTarget target = Target(TransferKind.WebDav);
            target.PasswordEncrypted = SecureSettings.Encrypt("falsch");
            HttpRequestException ex = await Assert.ThrowsAsync<HttpRequestException>(
                () => new WebDavTransport().OpenAsync(target, server.Url + "dav", CancellationToken.None));
            StringAssert.Contains(ex.Message, "Anmeldung abgelehnt");
            Assert.AreEqual(HttpStatusCode.Unauthorized, ex.StatusCode);
        }

        [TestMethod]
        public async Task Http_PutSendsFileToAddressPlusName() {
            string local = CreateFile("a b.pdf", 120);
            TransferTarget target = Target(TransferKind.Http);
            target.HttpMethod = HttpUploadMethod.Put;

            await using (ITransferSession session = await new HttpUploadTransport().OpenAsync(target, server.Url + "dav/put", CancellationToken.None)) {
                await session.UploadAsync(local, "sub/a b.pdf", CancellationToken.None);
            }
            Assert.AreEqual(120, new FileInfo(Path.Combine(Root, "web", "dav", "put", "sub", "a b.pdf")).Length);
        }

        [TestMethod]
        public async Task Http_PostSendsMultipartForm() {
            string local = CreateFile("a.pdf", 64);
            TransferTarget target = Target(TransferKind.Http);
            target.HttpFieldName = "upload";

            await using (ITransferSession session = await new HttpUploadTransport().OpenAsync(target, server.Url + "form", CancellationToken.None)) {
                await session.UploadAsync(local, "a.pdf", CancellationToken.None);
            }

            TestWebServer.Request post = server.Requests.Single(r => r.Method == "POST");
            StringAssert.StartsWith(post.ContentType, "multipart/form-data");
            StringAssert.Contains(post.Body, "name=upload");
            StringAssert.Contains(post.Body, "filename=a.pdf");
        }

        [TestMethod]
        public async Task Http_ServerError_ReportsStatus() {
            string local = CreateFile("a.pdf");
            await using (ITransferSession session = await new HttpUploadTransport().OpenAsync(Target(TransferKind.Http), server.Url + "kaputt", CancellationToken.None)) {
                HttpRequestException ex = await Assert.ThrowsAsync<HttpRequestException>(() => session.UploadAsync(local, "a.pdf", CancellationToken.None));
                Assert.AreEqual(HttpStatusCode.InternalServerError, ex.StatusCode);
            }
        }

        [TestMethod]
        public void InvalidAddress_IsRejected() {
            Assert.ThrowsExactly<InvalidOperationException>(() => WebClientFactoryProbe("ftp://example.org/x"));
        }

        private static void WebClientFactoryProbe(string path) {
            new HttpUploadTransport().OpenAsync(new TransferTarget(), path, CancellationToken.None).GetAwaiter().GetResult();
        }

        /// <summary>Kleiner WebDAV-artiger Server über einem Ordner; /form nimmt Formulare an, /kaputt antwortet mit 500.</summary>
        private sealed class TestWebServer : IDisposable {
            public sealed record Request(string Method, string Path, bool Authorized, string? ApiKey, string ContentType, string Body);

            private readonly HttpListener listener = new HttpListener();
            private readonly string root;

            public TestWebServer(string root) {
                this.root = root;
                Directory.CreateDirectory(Path.Combine(root, "dav"));
                int port;
                using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0)) {
                    probe.Start();
                    port = ((IPEndPoint)probe.LocalEndpoint).Port;
                }
                Url = $"http://localhost:{port}/";
                listener.Prefixes.Add(Url);
                listener.Start();
                _ = ServeAsync();
            }

            public string Url { get; }
            public List<Request> Requests { get; } = new List<Request>();

            private async Task ServeAsync() {
                while (listener.IsListening) {
                    HttpListenerContext context;
                    try {
                        context = await listener.GetContextAsync();
                    } catch (Exception ex) when (ex is HttpListenerException || ex is ObjectDisposedException) {
                        return;
                    }
                    try {
                        Handle(context);
                    } catch (Exception) {
                        context.Response.StatusCode = 500;
                    }
                    context.Response.Close();
                }
            }

            private void Handle(HttpListenerContext context) {
                HttpListenerRequest request = context.Request;
                // Ordner spricht WebDAV mit abschließendem Schrägstrich an.
                string relative = Uri.UnescapeDataString(request.Url!.AbsolutePath).Trim('/');
                string local = Path.Combine(root, relative.Replace('/', '\\'));
                string expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("name:geheim"));
                bool authorized = request.Headers["Authorization"] == expected;

                byte[] body;
                using (var buffer = new MemoryStream()) {
                    request.InputStream.CopyTo(buffer);
                    body = buffer.ToArray();
                }
                lock (Requests) {
                    Requests.Add(new Request(request.HttpMethod, relative, authorized, request.Headers["X-Api-Key"],
                        request.ContentType ?? string.Empty, Encoding.Latin1.GetString(body)));
                }

                if (!authorized) {
                    context.Response.StatusCode = 401;
                    return;
                }
                if (relative.StartsWith("kaputt", StringComparison.Ordinal)) {
                    context.Response.StatusCode = 500;
                    return;
                }

                switch (request.HttpMethod) {
                    case "PROPFIND":
                        context.Response.StatusCode = Directory.Exists(local) ? 207 : 404;
                        break;
                    case "MKCOL":
                        if (Directory.Exists(local)) {
                            context.Response.StatusCode = 405;
                        } else if (!Directory.Exists(Path.GetDirectoryName(local))) {
                            context.Response.StatusCode = 409;
                        } else {
                            Directory.CreateDirectory(local);
                            context.Response.StatusCode = 201;
                        }
                        break;
                    case "HEAD":
                        context.Response.StatusCode = File.Exists(local) ? 200 : 404;
                        break;
                    case "PUT":
                        if (!Directory.Exists(Path.GetDirectoryName(local))) {
                            // Wie ein einfacher Upload-Endpunkt: fehlende Ordner entstehen von selbst.
                            Directory.CreateDirectory(Path.GetDirectoryName(local)!);
                        }
                        File.WriteAllBytes(local, body);
                        context.Response.StatusCode = 201;
                        break;
                    case "MOVE": {
                        var destination = new Uri(request.Headers["Destination"]!);
                        string target = Path.Combine(root, Uri.UnescapeDataString(destination.AbsolutePath).TrimStart('/').Replace('/', '\\'));
                        File.Move(local, target, overwrite: true);
                        context.Response.StatusCode = 201;
                        break;
                    }
                    case "POST":
                        context.Response.StatusCode = 200;
                        break;
                    default:
                        context.Response.StatusCode = 405;
                        break;
                }
            }

            public void Dispose() {
                listener.Close();
            }
        }
    }
}
