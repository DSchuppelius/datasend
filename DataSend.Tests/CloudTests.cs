using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using DataSend.Models;
using DataSend.Services;
using DataSend.Services.Transfers;

namespace DataSend.Tests {
    /// <summary>Nimmt Anfragen auf localhost an und reicht sie an eine Funktion des Tests weiter.</summary>
    internal sealed class LocalHttpServer : IDisposable {
        public sealed class Call {
            public string Method = string.Empty;
            /// <summary>Pfad wie gesendet, ohne Query und ohne führenden Schrägstrich, aber noch maskiert.</summary>
            public string RawPath = string.Empty;
            public string Path = string.Empty;
            public string Query = string.Empty;
            public System.Collections.Specialized.NameValueCollection Headers = new System.Collections.Specialized.NameValueCollection();
            public byte[] Body = Array.Empty<byte>();

            public string Text => Encoding.UTF8.GetString(Body);
            public System.Collections.Specialized.NameValueCollection Form => HttpUtility.ParseQueryString(Text);
        }

        public sealed class Reply {
            public int Status = 200;
            public string Json = "{}";
            public Dictionary<string, string> Headers = new Dictionary<string, string>();
            /// <summary>Für Antworten auf HEAD: Länge melden, ohne einen Inhalt zu senden.</summary>
            public long? ContentLength;

            public static Reply Ok(string json = "{}") => new Reply { Json = json };
            public static Reply Error(int status, string json = "{}") => new Reply { Status = status, Json = json };
        }

        private readonly HttpListener listener = new HttpListener();
        private readonly Func<Call, Reply> handler;

        public LocalHttpServer(Func<Call, Reply> handler) {
            this.handler = handler;
            int port;
            using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0)) {
                probe.Start();
                port = ((IPEndPoint)probe.LocalEndpoint).Port;
            }
            Url = $"http://localhost:{port}";
            listener.Prefixes.Add(Url + "/");
            listener.Start();
            _ = ServeAsync();
        }

        public string Url { get; }
        public List<Call> Calls { get; } = new List<Call>();
        public List<string> Failures { get; } = new List<string>();

        private async Task ServeAsync() {
            while (listener.IsListening) {
                HttpListenerContext context;
                try {
                    context = await listener.GetContextAsync();
                } catch (Exception ex) when (ex is HttpListenerException || ex is ObjectDisposedException) {
                    return;
                }

                Reply reply;
                try {
                    HttpListenerRequest request = context.Request;
                    string raw = request.RawUrl ?? "/";
                    int question = raw.IndexOf('?');
                    var call = new Call {
                        Method = request.HttpMethod,
                        RawPath = (question < 0 ? raw : raw.Substring(0, question)).TrimStart('/'),
                        Query = question < 0 ? string.Empty : raw.Substring(question + 1),
                        Headers = request.Headers
                    };
                    call.Path = Uri.UnescapeDataString(call.RawPath);
                    using (var buffer = new MemoryStream()) {
                        request.InputStream.CopyTo(buffer);
                        call.Body = buffer.ToArray();
                    }
                    lock (Calls) {
                        Calls.Add(call);
                    }
                    reply = handler(call);
                } catch (Exception ex) {
                    lock (Failures) {
                        Failures.Add(ex.Message);
                    }
                    reply = Reply.Error(500, JsonSerializer.Serialize(new { error = ex.Message }));
                }

                byte[] bytes = Encoding.UTF8.GetBytes(reply.Json);
                context.Response.StatusCode = reply.Status;
                context.Response.ContentType = "application/json";
                foreach (KeyValuePair<string, string> header in reply.Headers) {
                    context.Response.Headers[header.Key] = header.Value;
                }
                if (reply.ContentLength.HasValue) {
                    context.Response.ContentLength64 = reply.ContentLength.Value;
                } else {
                    context.Response.OutputStream.Write(bytes, 0, bytes.Length);
                }
                context.Response.Close();
            }
        }

        public void Dispose() {
            listener.Close();
        }
    }

    public abstract class CloudTestBase : TestEnvironment {
        [TestCleanup]
        public void ResetEndpoints() {
            CloudEndpoints.Reset();
        }

        protected string CreateLargeFile(string name, int size) {
            string path = Path.Combine(Files, name);
            var data = new byte[size];
            new Random(42).NextBytes(data);
            File.WriteAllBytes(path, data);
            return path;
        }

        protected static string Hash(byte[] data) {
            return Convert.ToHexString(SHA256.HashData(data));
        }
    }

    [TestClass]
    public class DropboxTests : CloudTestBase {
        private LocalHttpServer server = null!;
        private readonly Dictionary<string, byte[]> files = new Dictionary<string, byte[]>();
        private readonly Dictionary<string, MemoryStream> sessions = new Dictionary<string, MemoryStream>();
        private string expectedChallenge = string.Empty;

        [TestInitialize]
        public void StartServer() {
            files.Clear();
            sessions.Clear();
            server = new LocalHttpServer(Handle);
            CloudEndpoints.DropboxApi = server.Url;
            CloudEndpoints.DropboxContent = server.Url;
        }

        [TestCleanup]
        public void StopServer() {
            server.Dispose();
        }

        private LocalHttpServer.Reply Handle(LocalHttpServer.Call call) {
            if (call.Path == "oauth2/token") {
                var form = call.Form;
                Assert.AreEqual("APPKEY", form["client_id"]);
                Assert.IsNull(form["client_secret"], "Mit PKCE geht kein App-Geheimnis mit.");
                if (form["grant_type"] == "authorization_code") {
                    string challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]!)))
                        .TrimEnd('=').Replace('+', '-').Replace('/', '_');
                    if (form["code"] != "CODE" || challenge != expectedChallenge) {
                        return LocalHttpServer.Reply.Error(400, "{\"error\":\"invalid_grant\",\"error_description\":\"code doesn't exist or has expired\"}");
                    }
                    return LocalHttpServer.Reply.Ok("{\"access_token\":\"AT\",\"refresh_token\":\"RT\",\"expires_in\":14400}");
                }
                return form["refresh_token"] == "RT"
                    ? LocalHttpServer.Reply.Ok("{\"access_token\":\"AT\",\"expires_in\":14400}")
                    : LocalHttpServer.Reply.Error(400, "{\"error\":\"invalid_grant\",\"error_description\":\"refresh token is invalid or revoked\"}");
            }

            if (call.Headers["Authorization"] != "Bearer AT") {
                return LocalHttpServer.Reply.Error(401, "{\"error_summary\":\"invalid_access_token/\"}");
            }

            string arg = call.Headers["Dropbox-API-Arg"] ?? "{}";
            Assert.IsTrue(arg.All(c => c < 0x7F), "Dropbox-API-Arg darf nur ASCII enthalten.");
            using (JsonDocument json = JsonDocument.Parse(call.Path == "2/files/get_metadata" || call.Path == "2/files/delete_v2" ? call.Text : arg)) {
                JsonElement root = json.RootElement;
                switch (call.Path) {
                    case "2/users/get_current_account":
                        return LocalHttpServer.Reply.Ok("{\"email\":\"name@example.org\"}");
                    case "2/files/get_metadata":
                        return files.TryGetValue(root.GetProperty("path").GetString()!, out byte[]? known)
                            ? LocalHttpServer.Reply.Ok(JsonSerializer.Serialize(new Dictionary<string, object> {
                                [".tag"] = "file", ["size"] = known.Length, ["content_hash"] = ContentHash(known)
                            }))
                            : LocalHttpServer.Reply.Error(409, "{\"error_summary\":\"path/not_found/..\",\"error\":{\".tag\":\"path\",\"path\":{\".tag\":\"not_found\"}}}");
                    case "2/files/delete_v2":
                        return files.Remove(root.GetProperty("path").GetString()!)
                            ? LocalHttpServer.Reply.Ok()
                            : LocalHttpServer.Reply.Error(409, "{\"error_summary\":\"path_lookup/not_found/..\"}");
                    case "2/files/upload": {
                        Assert.AreEqual("overwrite", root.GetProperty("mode").GetString());
                        Assert.AreEqual("application/octet-stream", call.Headers["Content-Type"]);
                        byte[] stored = call.Body;
                        if (corruptUploads && stored.Length > 0) {
                            stored = (byte[])stored.Clone();
                            stored[0] ^= 0xFF;
                        }
                        files[root.GetProperty("path").GetString()!] = stored;
                        return LocalHttpServer.Reply.Ok();
                    }
                    case "2/files/upload_session/start":
                        sessions["S1"] = new MemoryStream();
                        return LocalHttpServer.Reply.Ok("{\"session_id\":\"S1\"}");
                    case "2/files/upload_session/append_v2": {
                        JsonElement cursor = root.GetProperty("cursor");
                        if (!sessions.TryGetValue(cursor.GetProperty("session_id").GetString()!, out MemoryStream? session)) {
                            return LocalHttpServer.Reply.Error(409, "{\"error_summary\":\"not_found/..\",\"error\":{\".tag\":\"not_found\"}}");
                        }
                        if (session.Length != cursor.GetProperty("offset").GetInt64()) {
                            // Wie Dropbox: ablehnen und den richtigen Stand nennen.
                            return LocalHttpServer.Reply.Error(409,
                                "{\"error_summary\":\"incorrect_offset/..\",\"error\":{\".tag\":\"incorrect_offset\",\"correct_offset\":" + session.Length + "}}");
                        }
                        if (!root.GetProperty("close").GetBoolean()) {
                            Assert.AreEqual(0, call.Body.Length % (4 * 1024 * 1024), "Teile müssen Vielfache von 4 MiB sein.");
                        }
                        session.Write(call.Body, 0, call.Body.Length);
                        return LocalHttpServer.Reply.Ok();
                    }
                    case "2/files/upload_session/finish": {
                        JsonElement cursor = root.GetProperty("cursor");
                        MemoryStream session = sessions[cursor.GetProperty("session_id").GetString()!];
                        Assert.AreEqual(session.Length, cursor.GetProperty("offset").GetInt64());
                        files[root.GetProperty("commit").GetProperty("path").GetString()!] = session.ToArray();
                        return LocalHttpServer.Reply.Ok();
                    }
                }
            }
            return LocalHttpServer.Reply.Error(404);
        }

        private bool corruptUploads;

        // Der Prüfwert, wie Dropbox ihn bildet: SHA-256 über die SHA-256 der 4-MiB-Blöcke.
        private static string ContentHash(byte[] data) {
            using (var all = new MemoryStream()) {
                for (int offset = 0; offset < data.Length; offset += 4 * 1024 * 1024) {
                    all.Write(SHA256.HashData(data.AsSpan(offset, Math.Min(4 * 1024 * 1024, data.Length - offset))));
                }
                return Convert.ToHexString(SHA256.HashData(all.ToArray())).ToLowerInvariant();
            }
        }

        [TestMethod]
        public async Task Upload_ResumesTheSessionOfAnEarlierAttempt() {
            int size = (int)DropboxTransport.SingleRequestLimit + 1024 * 1024 + 7;
            string local = CreateLargeFile("gross.bin", size);
            // Ein früherer Versuch hat das erste Stück schon abgeliefert.
            var begun = new MemoryStream();
            begun.Write(File.ReadAllBytes(local), 0, DropboxTransport.ChunkSize);
            sessions["ALT"] = begun;
            TransferTarget target = SignedInTarget();
            FolderSessionBase.RememberStartedUpload("dropbox|dropbox-test|", "gross.bin", local, "ALT");

            await using (ITransferSession session = await new DropboxTransport().OpenAsync(target, "/", CancellationToken.None)) {
                await session.UploadAsync(local, "gross.bin", CancellationToken.None);
            }

            Assert.AreEqual(0, server.Failures.Count, string.Join("; ", server.Failures));
            Assert.AreEqual(Hash(File.ReadAllBytes(local)), Hash(files["/gross.bin"]));
            Assert.AreEqual(0, server.Calls.Count(c => c.Path.EndsWith("upload_session/start", StringComparison.Ordinal)), "Es darf keine neue Sitzung beginnen.");
            // Eine Nachfrage nach dem Stand, dann nur die zwei fehlenden Stücke.
            var appends = server.Calls.Where(c => c.Path.EndsWith("append_v2", StringComparison.Ordinal)).ToList();
            Assert.AreEqual(3, appends.Count);
            Assert.AreEqual(size - DropboxTransport.ChunkSize, appends.Sum(c => c.Body.Length));
        }

        [TestMethod]
        public async Task Upload_LostSessionStartsOver() {
            int size = (int)DropboxTransport.SingleRequestLimit + 5;
            string local = CreateLargeFile("gross.bin", size);
            FolderSessionBase.RememberStartedUpload("dropbox|dropbox-test|", "gross.bin", local, "WEG");

            await using (ITransferSession session = await new DropboxTransport().OpenAsync(SignedInTarget(), "/", CancellationToken.None)) {
                await session.UploadAsync(local, "gross.bin", CancellationToken.None);
            }
            Assert.AreEqual(Hash(File.ReadAllBytes(local)), Hash(files["/gross.bin"]));
            Assert.AreEqual(1, server.Calls.Count(c => c.Path.EndsWith("upload_session/start", StringComparison.Ordinal)));
        }

        [TestMethod]
        public async Task Checksum_DetectsContentChangedOnTheWay() {
            string local = CreateLargeFile("a.bin", 5000);
            TransferTarget target = SignedInTarget();
            target.VerifyChecksum = true;

            await using (ITransferSession session = await new DropboxTransport().OpenAsync(target, "/", CancellationToken.None)) {
                await session.UploadAsync(local, "gut.bin", CancellationToken.None);
                corruptUploads = true;
                IOException ex = await Assert.ThrowsAsync<IOException>(() => session.UploadAsync(local, "kaputt.bin", CancellationToken.None));
                StringAssert.Contains(ex.Message, "Prüfsumme");
            }
            Assert.AreEqual(0, server.Failures.Count, string.Join("; ", server.Failures));
        }

        [TestMethod]
        public async Task Delete_RemovesFileAndIgnoresMissingOne() {
            files["/Ablage/alt.pdf"] = new byte[3];
            await using (ITransferSession session = await new DropboxTransport().OpenAsync(SignedInTarget(), "Ablage", CancellationToken.None)) {
                var cleanup = (IRemoteCleanup)session;
                await cleanup.DeleteAsync("alt.pdf", CancellationToken.None);
                await cleanup.DeleteAsync("gibtesnicht.pdf", CancellationToken.None);
            }
            Assert.AreEqual(0, files.Count);
        }

        private TransferTarget SignedInTarget() {
            var target = new TransferTarget { Kind = TransferKind.Dropbox, User = "APPKEY", TokenId = "dropbox-test" };
            TokenStore.Set(target.TokenId, "RT");
            return target;
        }

        [TestMethod]
        public async Task Authorization_UsesPkceWithoutSecret() {
            (string url, string verifier) = DropboxAuth.BeginAuthorization("APPKEY");
            var query = HttpUtility.ParseQueryString(new Uri(url).Query);
            Assert.AreEqual("APPKEY", query["client_id"]);
            Assert.AreEqual("code", query["response_type"]);
            Assert.AreEqual("S256", query["code_challenge_method"]);
            Assert.AreEqual("offline", query["token_access_type"]);
            Assert.IsNull(query["redirect_uri"]);
            expectedChallenge = query["code_challenge"]!;

            Assert.AreEqual("RT", await DropboxAuth.ExchangeCodeAsync("APPKEY", " CODE ", verifier, CancellationToken.None));
            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => DropboxAuth.ExchangeCodeAsync("APPKEY", "FALSCH", verifier, CancellationToken.None));
            StringAssert.Contains(ex.Message, "expired");
        }

        [TestMethod]
        public async Task Upload_SmallFileWithUmlautsIntoSubfolder() {
            string local = CreateFile("Bericht äöü.pdf", 1234);
            TransferTarget target = SignedInTarget();
            target.WhenExists = ExistingFileAction.Rename;

            await using (ITransferSession session = await new DropboxTransport().OpenAsync(target, @"Berichte\2026", CancellationToken.None)) {
                Assert.AreEqual("Angemeldet als name@example.org", session.Info);
                Assert.AreEqual("sub/Bericht äöü.pdf", await session.UploadAsync(local, "sub/Bericht äöü.pdf", CancellationToken.None));
                Assert.AreEqual("sub/Bericht äöü (2).pdf", await session.UploadAsync(local, "sub/Bericht äöü.pdf", CancellationToken.None));
            }

            Assert.AreEqual(1234, files["/Berichte/2026/sub/Bericht äöü.pdf"].Length);
            Assert.IsTrue(files.ContainsKey("/Berichte/2026/sub/Bericht äöü (2).pdf"));
            Assert.AreEqual(0, server.Failures.Count, string.Join("; ", server.Failures));
        }

        [TestMethod]
        public async Task Upload_RootFolderAndSkipExisting() {
            string local = CreateFile("a.pdf", 10);
            TransferTarget target = SignedInTarget();
            target.WhenExists = ExistingFileAction.Skip;
            files["/a.pdf"] = new byte[3];

            await using (ITransferSession session = await new DropboxTransport().OpenAsync(target, string.Empty, CancellationToken.None)) {
                Assert.IsNull(await session.UploadAsync(local, "a.pdf", CancellationToken.None));
                Assert.AreEqual("b.pdf", await session.UploadAsync(local, "b.pdf", CancellationToken.None));
            }
            Assert.AreEqual(3, files["/a.pdf"].Length);
            Assert.AreEqual(10, files["/b.pdf"].Length);
        }

        [TestMethod]
        public async Task Upload_LargeFileGoesThroughUploadSession() {
            int size = (int)DropboxTransport.SingleRequestLimit + 1024 * 1024 + 7;
            string local = CreateLargeFile("gross.bin", size);

            await using (ITransferSession session = await new DropboxTransport().OpenAsync(SignedInTarget(), "/", CancellationToken.None)) {
                await session.UploadAsync(local, "gross.bin", CancellationToken.None);
            }

            Assert.AreEqual(0, server.Failures.Count, string.Join("; ", server.Failures));
            Assert.AreEqual(Hash(File.ReadAllBytes(local)), Hash(files["/gross.bin"]));
            Assert.AreEqual(3, server.Calls.Count(c => c.Path.EndsWith("append_v2", StringComparison.Ordinal)));
        }

        [TestMethod]
        public async Task NotSignedIn_AsksToSignIn() {
            var target = new TransferTarget { Kind = TransferKind.Dropbox, User = "APPKEY", TokenId = "leer" };
            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => new DropboxTransport().OpenAsync(target, "/", CancellationToken.None));
            StringAssert.Contains(ex.Message, "anmelden");
        }

        [TestMethod]
        public async Task RevokedToken_AsksToSignInAgain() {
            var target = new TransferTarget { Kind = TransferKind.Dropbox, User = "APPKEY", TokenId = "alt" };
            TokenStore.Set(target.TokenId, "WIDERRUFEN");
            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => new DropboxTransport().OpenAsync(target, "/", CancellationToken.None));
            StringAssert.Contains(ex.Message, "neu anmelden");
        }

        [TestMethod]
        public void Token_IsStoredEncrypted() {
            TokenStore.Set("x", "GEHEIMES-TOKEN");
            Assert.IsFalse(File.ReadAllText(AppPaths.TokensFile).Contains("GEHEIMES-TOKEN"));
            Assert.AreEqual("GEHEIMES-TOKEN", TokenStore.Get("x"));
            TokenStore.Remove("x");
            Assert.IsFalse(TokenStore.Has("x"));
        }
    }

    [TestClass]
    public class OneDriveTests : CloudTestBase {
        private LocalHttpServer server = null!;
        private readonly Dictionary<string, byte[]> files = new Dictionary<string, byte[]>();
        private readonly HashSet<string> folders = new HashSet<string>();
        private readonly MemoryStream upload = new MemoryStream();
        private string uploadPath = string.Empty;
        private int tokenPolls;
        private int refreshes;

        [TestInitialize]
        public void StartServer() {
            files.Clear();
            folders.Clear();
            upload.SetLength(0);
            tokenPolls = 0;
            refreshes = 0;
            server = new LocalHttpServer(Handle);
            CloudEndpoints.MicrosoftLogin = server.Url;
            CloudEndpoints.Graph = server.Url + "/graph";
        }

        [TestCleanup]
        public void StopServer() {
            server.Dispose();
        }

        // Zerlegt "…/root:/a/b:/content" in Pfad ("a/b") und Aktion ("content").
        private static (string Path, string Action) Split(string path, string drivePrefix) {
            string rest = path.Substring(drivePrefix.Length);
            if (rest == "/root") {
                return (string.Empty, string.Empty);
            }
            if (rest.StartsWith("/root/", StringComparison.Ordinal)) {
                return (string.Empty, rest.Substring(6));
            }
            Assert.IsTrue(rest.StartsWith("/root:/", StringComparison.Ordinal), $"Unerwartete Adresse: {path}");
            rest = rest.Substring(7);
            int marker = rest.LastIndexOf(":/", StringComparison.Ordinal);
            return marker < 0 ? (rest, string.Empty) : (rest.Substring(0, marker), rest.Substring(marker + 2));
        }

        private LocalHttpServer.Reply Handle(LocalHttpServer.Call call) {
            if (call.Path == "common/oauth2/v2.0/devicecode") {
                Assert.AreEqual("CLIENT", call.Form["client_id"]);
                Assert.AreEqual("Files.ReadWrite offline_access", call.Form["scope"]);
                return LocalHttpServer.Reply.Ok(
                    "{\"device_code\":\"DC\",\"user_code\":\"ABCD-EFGH\",\"verification_uri\":\"https://microsoft.com/devicelogin\",\"expires_in\":900,\"interval\":1}");
            }
            if (call.Path == "common/oauth2/v2.0/token") {
                var form = call.Form;
                Assert.AreEqual("CLIENT", form["client_id"]);
                if (form["grant_type"] == "urn:ietf:params:oauth:grant-type:device_code") {
                    Assert.AreEqual("DC", form["device_code"]);
                    return ++tokenPolls < 2
                        ? LocalHttpServer.Reply.Error(400, "{\"error\":\"authorization_pending\",\"error_description\":\"AADSTS70016: pending\\r\\nTrace ID: x\"}")
                        : LocalHttpServer.Reply.Ok("{\"access_token\":\"AT0\",\"refresh_token\":\"RT0\"}");
                }
                Assert.AreEqual("refresh_token", form["grant_type"]);
                if (form["refresh_token"] != "RT" + refreshes) {
                    return LocalHttpServer.Reply.Error(400, "{\"error\":\"invalid_grant\",\"error_description\":\"AADSTS700082: The refresh token has expired.\\r\\nTrace ID: x\"}");
                }
                refreshes++;
                return LocalHttpServer.Reply.Ok($"{{\"access_token\":\"AT\",\"refresh_token\":\"RT{refreshes}\"}}");
            }

            if (call.Path.StartsWith("upload/", StringComparison.Ordinal)) {
                Assert.IsNull(call.Headers["Authorization"], "An die Upload-Adresse geht kein Authorization-Kopf.");
                if (call.Path != "upload/1") {
                    return LocalHttpServer.Reply.Error(404, "{\"error\":{\"code\":\"itemNotFound\"}}");
                }
                if (call.Method == "GET") {
                    return LocalHttpServer.Reply.Ok("{\"expirationDateTime\":\"2030-01-01T00:00:00Z\",\"nextExpectedRanges\":[\"" + upload.Length + "-\"]}");
                }
                string range = call.Headers["Content-Range"]!;
                string[] parts = range.Substring(6).Split('-', '/');
                long start = long.Parse(parts[0]), end = long.Parse(parts[1]), total = long.Parse(parts[2]);
                Assert.AreEqual(upload.Length, start, "Beginn des Teils");
                Assert.AreEqual(call.Body.Length, end - start + 1);
                upload.Write(call.Body, 0, call.Body.Length);
                if (upload.Length < total) {
                    Assert.AreEqual(0, call.Body.Length % (320 * 1024), "Teile müssen Vielfache von 320 KiB sein.");
                    return LocalHttpServer.Reply.Error(202, "{\"nextExpectedRanges\":[\"" + upload.Length + "-\"]}");
                }
                files[uploadPath] = upload.ToArray();
                return LocalHttpServer.Reply.Error(201, "{\"id\":\"1\"}");
            }

            if (call.Headers["Authorization"] != "Bearer AT") {
                return LocalHttpServer.Reply.Error(401, "{\"error\":{\"code\":\"InvalidAuthenticationToken\"}}");
            }

            string drive = call.Path.StartsWith("graph/drives/LIB1", StringComparison.Ordinal) ? "graph/drives/LIB1" : "graph/me/drive";
            Assert.IsTrue(call.Path.StartsWith(drive, StringComparison.Ordinal), $"Unerwartete Adresse: {call.Path}");
            if (call.Path == drive) {
                return LocalHttpServer.Reply.Ok("{\"id\":\"d1\",\"driveType\":\"personal\"}");
            }

            (string path, string action) = Split(call.Path, drive);
            switch (call.Method + " " + action) {
                case "GET ":
                    if (files.TryGetValue(path, out byte[]? content)) {
                        return LocalHttpServer.Reply.Ok(JsonSerializer.Serialize(new {
                            id = "1", size = content.Length, file = new { hashes = new { sha256Hash = reportedHash ?? Hash(content) } }
                        }));
                    }
                    return path.Length == 0 || folders.Contains(path)
                        ? LocalHttpServer.Reply.Ok("{\"id\":\"1\"}")
                        : LocalHttpServer.Reply.Error(404, "{\"error\":{\"code\":\"itemNotFound\"}}");
                case "DELETE ":
                    return files.Remove(path) ? LocalHttpServer.Reply.Error(204, string.Empty) : LocalHttpServer.Reply.Error(404, "{\"error\":{\"code\":\"itemNotFound\"}}");
                case "POST children": {
                    using (JsonDocument json = JsonDocument.Parse(call.Text)) {
                        Assert.IsTrue(json.RootElement.TryGetProperty("folder", out _));
                        Assert.AreEqual("fail", json.RootElement.GetProperty("@microsoft.graph.conflictBehavior").GetString());
                        Assert.IsTrue(path.Length == 0 || folders.Contains(path), $"Elternordner fehlt: {path}");
                        string folder = (path.Length == 0 ? string.Empty : path + "/") + json.RootElement.GetProperty("name").GetString();
                        return folders.Add(folder)
                            ? LocalHttpServer.Reply.Error(201, "{\"id\":\"1\"}")
                            : LocalHttpServer.Reply.Error(409, "{\"error\":{\"code\":\"nameAlreadyExists\"}}");
                    }
                }
                case "PUT content":
                    files[path] = call.Body;
                    return LocalHttpServer.Reply.Error(201, "{\"id\":\"1\"}");
                case "POST createUploadSession":
                    StringAssert.Contains(call.Text, "\"@microsoft.graph.conflictBehavior\":\"replace\"");
                    uploadPath = path;
                    upload.SetLength(0);
                    return LocalHttpServer.Reply.Ok($"{{\"uploadUrl\":\"{server.Url}/upload/1\"}}");
            }
            return LocalHttpServer.Reply.Error(400, "{\"error\":{\"code\":\"unexpected\"}}");
        }

        private string? reportedHash;

        [TestMethod]
        public async Task Upload_ResumesTheSessionOfAnEarlierAttempt() {
            int size = OneDriveTransport.FragmentSize + 1024 * 1024 + 3;
            string local = CreateLargeFile("gross.bin", size);
            // Ein früherer Versuch hat das erste Stück schon abgeliefert.
            upload.Write(File.ReadAllBytes(local), 0, OneDriveTransport.FragmentSize);
            uploadPath = "gross.bin";
            FolderSessionBase.RememberStartedUpload($"onedrive|onedrive-test|{server.Url}/graph/me/drive|", "gross.bin", local, server.Url + "/upload/1");

            await using (ITransferSession session = await new OneDriveTransport().OpenAsync(SignedInTarget(), string.Empty, CancellationToken.None)) {
                await session.UploadAsync(local, "gross.bin", CancellationToken.None);
            }

            Assert.AreEqual(0, server.Failures.Count, string.Join("; ", server.Failures));
            Assert.AreEqual(Hash(File.ReadAllBytes(local)), Hash(files["gross.bin"]));
            Assert.IsFalse(server.Calls.Any(c => c.Path.EndsWith("createUploadSession", StringComparison.Ordinal)), "Es darf keine neue Sitzung beginnen.");
            Assert.AreEqual(1, server.Calls.Count(c => c.Path == "upload/1" && c.Method == "PUT"), "Nur das fehlende Stück geht noch hoch.");
        }

        [TestMethod]
        public async Task Upload_ExpiredSessionStartsOver() {
            int size = OneDriveTransport.FragmentSize + 3;
            string local = CreateLargeFile("gross.bin", size);
            FolderSessionBase.RememberStartedUpload($"onedrive|onedrive-test|{server.Url}/graph/me/drive|", "gross.bin", local, server.Url + "/upload/abgelaufen");

            await using (ITransferSession session = await new OneDriveTransport().OpenAsync(SignedInTarget(), string.Empty, CancellationToken.None)) {
                await session.UploadAsync(local, "gross.bin", CancellationToken.None);
            }
            Assert.AreEqual(0, server.Failures.Count, string.Join("; ", server.Failures));
            Assert.AreEqual(Hash(File.ReadAllBytes(local)), Hash(files["gross.bin"]));
        }

        [TestMethod]
        public async Task Checksum_ComparesTheHashOneDriveReports() {
            string local = CreateLargeFile("a.bin", 5000);
            TransferTarget target = SignedInTarget();
            target.VerifyChecksum = true;

            await using (ITransferSession session = await new OneDriveTransport().OpenAsync(target, string.Empty, CancellationToken.None)) {
                await session.UploadAsync(local, "gut.bin", CancellationToken.None);
                reportedHash = new string('0', 64);
                IOException ex = await Assert.ThrowsAsync<IOException>(() => session.UploadAsync(local, "kaputt.bin", CancellationToken.None));
                StringAssert.Contains(ex.Message, "Prüfsumme");
            }
        }

        [TestMethod]
        public async Task Delete_RemovesFileAndIgnoresMissingOne() {
            files["Ablage/alt.pdf"] = new byte[3];
            await using (ITransferSession session = await new OneDriveTransport().OpenAsync(SignedInTarget(), "Ablage", CancellationToken.None)) {
                var cleanup = (IRemoteCleanup)session;
                await cleanup.DeleteAsync("alt.pdf", CancellationToken.None);
                await cleanup.DeleteAsync("gibtesnicht.pdf", CancellationToken.None);
            }
            Assert.AreEqual(0, files.Count);
        }

        private TransferTarget SignedInTarget() {
            var target = new TransferTarget { Kind = TransferKind.OneDrive, User = "CLIENT", TokenId = "onedrive-test" };
            TokenStore.Set(target.TokenId, "RT0");
            return target;
        }

        [TestMethod]
        public async Task DeviceCode_WaitsUntilUserHasSignedIn() {
            DeviceCodeInfo info = await MicrosoftAuth.StartDeviceCodeAsync(string.Empty, "CLIENT", allDrives: false, CancellationToken.None);
            Assert.AreEqual("ABCD-EFGH", info.UserCode);
            Assert.AreEqual("https://microsoft.com/devicelogin", info.VerificationUri);

            string refreshToken = await MicrosoftAuth.WaitForSignInAsync(string.Empty, "CLIENT", info, CancellationToken.None);
            Assert.AreEqual("RT0", refreshToken);
            Assert.AreEqual(2, tokenPolls);
        }

        [TestMethod]
        public async Task RefreshedTokenReplacesStoredOne() {
            TransferTarget target = SignedInTarget();
            await using (await new OneDriveTransport().OpenAsync(target, string.Empty, CancellationToken.None)) {
            }
            Assert.AreEqual("RT1", TokenStore.Get(target.TokenId));

            // Der zweite Lauf muss mit dem neuen Token arbeiten; das alte nimmt der Server nicht mehr.
            await using (await new OneDriveTransport().OpenAsync(target, string.Empty, CancellationToken.None)) {
            }
            Assert.AreEqual("RT2", TokenStore.Get(target.TokenId));
        }

        [TestMethod]
        public async Task ExpiredSignIn_AsksToSignInAgainWithoutTraceNoise() {
            var target = new TransferTarget { Kind = TransferKind.OneDrive, User = "CLIENT", TokenId = "alt" };
            TokenStore.Set(target.TokenId, "ABGELAUFEN");
            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => new OneDriveTransport().OpenAsync(target, string.Empty, CancellationToken.None));
            StringAssert.Contains(ex.Message, "neu anmelden");
            StringAssert.Contains(ex.Message, "refresh token has expired");
            Assert.IsFalse(ex.Message.Contains("Trace ID"));
        }

        [TestMethod]
        public async Task Upload_CreatesFoldersLevelByLevel() {
            string local = CreateFile("Bericht äöü #1.pdf", 2000);
            TransferTarget target = SignedInTarget();
            target.WhenExists = ExistingFileAction.Rename;

            await using (ITransferSession session = await new OneDriveTransport().OpenAsync(target, "/Berichte/2026/", CancellationToken.None)) {
                StringAssert.Contains(session.Info, "personal");
                await session.UploadAsync(local, "Q4/Bericht äöü #1.pdf", CancellationToken.None);
                Assert.AreEqual("Q4/Bericht äöü #1 (2).pdf", await session.UploadAsync(local, "Q4/Bericht äöü #1.pdf", CancellationToken.None));
                await session.UploadAsync(local, "oben.pdf", CancellationToken.None);
            }

            Assert.AreEqual(0, server.Failures.Count, string.Join("; ", server.Failures));
            CollectionAssert.AreEquivalent(new[] { "Berichte", "Berichte/2026", "Berichte/2026/Q4" }, folders.ToList());
            Assert.AreEqual(2000, files["Berichte/2026/Q4/Bericht äöü #1.pdf"].Length);
            Assert.IsTrue(files.ContainsKey("Berichte/2026/Q4/Bericht äöü #1 (2).pdf"));
            Assert.IsTrue(files.ContainsKey("Berichte/2026/oben.pdf"));
            // "#" und Leerzeichen müssen maskiert in der Adresse stehen, sonst schneidet der Server den Pfad ab.
            Assert.IsTrue(server.Calls.Any(c => c.RawPath.Contains("Bericht%20%C3%A4%C3%B6%C3%BC%20%231.pdf", StringComparison.OrdinalIgnoreCase)));
        }

        [TestMethod]
        public async Task Upload_LargeFileGoesThroughUploadSessionInFragments() {
            int size = OneDriveTransport.FragmentSize + 1024 * 1024 + 3;
            string local = CreateLargeFile("gross.bin", size);

            await using (ITransferSession session = await new OneDriveTransport().OpenAsync(SignedInTarget(), string.Empty, CancellationToken.None)) {
                await session.UploadAsync(local, "gross.bin", CancellationToken.None);
            }

            Assert.AreEqual(0, server.Failures.Count, string.Join("; ", server.Failures));
            Assert.AreEqual(Hash(File.ReadAllBytes(local)), Hash(files["gross.bin"]));
            Assert.AreEqual(2, server.Calls.Count(c => c.Path.StartsWith("upload/", StringComparison.Ordinal)));
        }

        [TestMethod]
        public async Task Upload_IntoSharePointLibraryByDriveId() {
            string local = CreateFile("a.pdf", 10);
            TransferTarget target = SignedInTarget();
            target.Container = "LIB1";
            await using (ITransferSession session = await new OneDriveTransport().OpenAsync(target, "Eingang", CancellationToken.None)) {
                await session.UploadAsync(local, "a.pdf", CancellationToken.None);
            }
            Assert.IsTrue(files.ContainsKey("Eingang/a.pdf"));
            Assert.IsTrue(server.Calls.Any(c => c.Path.StartsWith("graph/drives/LIB1/root:/Eingang/a.pdf", StringComparison.Ordinal)));
        }

        [TestMethod]
        public async Task Runner_OneDriveJobEndToEnd() {
            CreateFile("a.pdf", 100);
            var job = new SendJob {
                Name = "Cloud",
                Sources = new List<string> { Files },
                Target = SignedInTarget()
            };
            job.Target.Path = "Ablage/{date:yyyy}";

            RunHistoryEntry result = await new JobRunner(new FakeTransport(), new AppSettings()).RunAsync(job, new RunOptions(), null, CancellationToken.None);

            Assert.AreEqual(RunStatus.Success, result.Status, result.Message);
            Assert.AreEqual("1 Datei(en) per OneDrive übertragen, 100 B.", result.Message);
            Assert.AreEqual("OneDrive: /Ablage/{date:yyyy}", result.Recipients);
            Assert.IsTrue(files.ContainsKey($"Ablage/{DateTime.Now.Year}/a.pdf"));
        }
    }

    [TestClass]
    public class GoogleDriveTests : CloudTestBase {
        private const string FolderType = "application/vnd.google-apps.folder";

        private sealed class Node {
            public string Id = string.Empty;
            public string Name = string.Empty;
            public string Parent = string.Empty;
            public bool Folder;
            public byte[] Data = Array.Empty<byte>();
            public string ModifiedTime = string.Empty;
        }

        private sealed class Upload {
            public Node? Existing;
            public string Name = string.Empty;
            public string Parent = string.Empty;
            public string ModifiedTime = string.Empty;
            public long Total;
            public MemoryStream Received = new MemoryStream();
        }

        private LocalHttpServer server = null!;
        private readonly List<Node> nodes = new List<Node>();
        private readonly Dictionary<string, Upload> uploads = new Dictionary<string, Upload>();
        private string expectedChallenge = string.Empty;
        private string expectedRedirect = string.Empty;
        private int nextId;

        [TestInitialize]
        public void StartServer() {
            nodes.Clear();
            uploads.Clear();
            nextId = 0;
            server = new LocalHttpServer(Handle);
            CloudEndpoints.GoogleAuthorize = server.Url + "/auth";
            CloudEndpoints.GoogleToken = server.Url + "/token";
            CloudEndpoints.GoogleDrive = server.Url + "/drive/v3";
            CloudEndpoints.GoogleUpload = server.Url + "/upload/drive/v3";
        }

        [TestCleanup]
        public void StopServer() {
            server.Dispose();
        }

        private Node Add(string name, string parent, bool folder, byte[]? data = null) {
            var node = new Node { Id = "id" + (++nextId), Name = name, Parent = parent, Folder = folder, Data = data ?? Array.Empty<byte>() };
            nodes.Add(node);
            return node;
        }

        /// <summary>Pfad eines Elements ab "Meine Ablage" bzw. ab der geteilten Ablage.</summary>
        private string PathOf(Node node) {
            Node? parent = nodes.FirstOrDefault(n => n.Id == node.Parent);
            return parent == null ? node.Parent + ":" + node.Name : PathOf(parent) + "/" + node.Name;
        }

        private byte[] FileAt(string path) {
            return nodes.Single(n => !n.Folder && PathOf(n) == path).Data;
        }

        private static string Json(Node node) {
            return JsonSerializer.Serialize(new { id = node.Id, name = node.Name });
        }

        private LocalHttpServer.Reply Handle(LocalHttpServer.Call call) {
            var query = HttpUtility.ParseQueryString(call.Query);

            if (call.Path == "token") {
                var form = call.Form;
                Assert.AreEqual("CLIENT", form["client_id"]);
                Assert.AreEqual("SECRET", form["client_secret"]);
                if (form["grant_type"] == "authorization_code") {
                    Assert.AreEqual("CODE", form["code"]);
                    Assert.AreEqual(expectedRedirect, form["redirect_uri"]);
                    string challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]!)))
                        .TrimEnd('=').Replace('+', '-').Replace('/', '_');
                    Assert.AreEqual(expectedChallenge, challenge, "Der Prüfwert muss zur Anfrage im Browser passen.");
                    return LocalHttpServer.Reply.Ok("{\"access_token\":\"AT\",\"refresh_token\":\"RT\",\"expires_in\":3599}");
                }
                Assert.AreEqual("refresh_token", form["grant_type"]);
                // Wie bei Google: Die Antwort auf eine Erneuerung enthält kein neues Aktualisierungstoken.
                return form["refresh_token"] == "RT"
                    ? LocalHttpServer.Reply.Ok("{\"access_token\":\"AT\",\"expires_in\":3599}")
                    : LocalHttpServer.Reply.Error(400, "{\"error\":\"invalid_grant\",\"error_description\":\"Token has been expired or revoked.\"}");
            }

            if (call.Headers["Authorization"] != "Bearer AT") {
                return LocalHttpServer.Reply.Error(401, "{\"error\":{\"code\":401}}");
            }

            if (call.Path.StartsWith("session/", StringComparison.Ordinal)) {
                if (!uploads.TryGetValue(call.Path, out Upload? upload)) {
                    return LocalHttpServer.Reply.Error(404, "{\"error\":{\"code\":404}}");
                }
                if (call.Headers["Content-Range"]!.StartsWith("bytes */", StringComparison.Ordinal)) {
                    // Nachfrage nach dem Stand eines begonnenen Uploads.
                    Assert.AreEqual(0, call.Body.Length);
                    var status = LocalHttpServer.Reply.Error(308);
                    if (upload.Received.Length > 0) {
                        status.Headers["Range"] = $"bytes=0-{upload.Received.Length - 1}";
                    }
                    return status;
                }
                string[] parts = call.Headers["Content-Range"]!.Substring(6).Split('-', '/');
                long start = long.Parse(parts[0]), end = long.Parse(parts[1]), total = long.Parse(parts[2]);
                Assert.AreEqual(upload.Total, total);
                Assert.AreEqual(upload.Received.Length, start, "Beginn des Teils");
                Assert.AreEqual(call.Body.Length, end - start + 1);
                upload.Received.Write(call.Body, 0, call.Body.Length);
                if (upload.Received.Length < total) {
                    Assert.AreEqual(0, call.Body.Length % (256 * 1024), "Teile müssen Vielfache von 256 KiB sein.");
                    var incomplete = LocalHttpServer.Reply.Error(308);
                    incomplete.Headers["Range"] = $"bytes=0-{upload.Received.Length - 1}";
                    return incomplete;
                }
                Node node = upload.Existing ?? Add(upload.Name, upload.Parent, folder: false);
                node.Data = upload.Received.ToArray();
                node.ModifiedTime = upload.ModifiedTime;
                return LocalHttpServer.Reply.Ok(Json(node));
            }

            Assert.AreEqual("true", query["supportsAllDrives"], $"supportsAllDrives fehlt: {call.Method} {call.Path}");

            if (call.Path.StartsWith("upload/drive/v3/files", StringComparison.Ordinal)) {
                string id = call.Path.Substring("upload/drive/v3/files".Length).TrimStart('/');
                Node? existing = id.Length == 0 ? null : nodes.Single(n => n.Id == id);
                Assert.AreEqual(existing == null ? "POST" : "PATCH", call.Method);
                if (query["uploadType"] == "media") {
                    existing!.Data = call.Body;
                    return LocalHttpServer.Reply.Ok(Json(existing));
                }
                Assert.AreEqual("resumable", query["uploadType"]);
                using (JsonDocument json = JsonDocument.Parse(call.Text)) {
                    var upload = new Upload {
                        Existing = existing,
                        Total = long.Parse(call.Headers["X-Upload-Content-Length"]!),
                        ModifiedTime = json.RootElement.GetProperty("modifiedTime").GetString()!
                    };
                    if (existing == null) {
                        upload.Name = json.RootElement.GetProperty("name").GetString()!;
                        upload.Parent = json.RootElement.GetProperty("parents")[0].GetString()!;
                    } else {
                        Assert.IsFalse(json.RootElement.TryGetProperty("parents", out _), "Beim Aktualisieren darf kein Elternordner mitgehen.");
                    }
                    string session = "session/" + (uploads.Count + 1);
                    uploads[session] = upload;
                    var started = LocalHttpServer.Reply.Ok(string.Empty);
                    started.Headers["Location"] = $"{server.Url}/{session}";
                    return started;
                }
            }

            if (call.Path == "drive/v3/files" && call.Method == "GET") {
                Assert.AreEqual("true", query["includeItemsFromAllDrives"]);
                var match = System.Text.RegularExpressions.Regex.Match(query["q"]!,
                    @"^name = '(.*)' and '([^']+)' in parents and mimeType (=|!=) 'application/vnd\.google-apps\.folder' and trashed = false$");
                Assert.IsTrue(match.Success, $"Unerwarteter Suchausdruck: {query["q"]}");
                string name = match.Groups[1].Value;
                Assert.IsFalse(System.Text.RegularExpressions.Regex.IsMatch(name, @"(?<!\\)(\\\\)*'"), $"Unmaskiertes Hochkomma: {name}");
                name = name.Replace("\\'", "'").Replace("\\\\", "\\");
                bool folder = match.Groups[3].Value == "=";
                var found = nodes.Where(n => n.Parent == match.Groups[2].Value && n.Name == name && n.Folder == folder)
                    .Select(n => new { id = n.Id, size = n.Data.Length.ToString(), md5Checksum = reportedMd5 ?? Convert.ToHexString(MD5.HashData(n.Data)).ToLowerInvariant() });
                return LocalHttpServer.Reply.Ok(JsonSerializer.Serialize(new { files = found }));
            }

            if (call.Path == "drive/v3/files" && call.Method == "POST") {
                using (JsonDocument json = JsonDocument.Parse(call.Text)) {
                    JsonElement root = json.RootElement;
                    bool folder = root.TryGetProperty("mimeType", out JsonElement type) && type.GetString() == FolderType;
                    string parent = root.GetProperty("parents")[0].GetString()!;
                    Assert.IsTrue(parent == "root" || parent == "SHARED" || nodes.Any(n => n.Id == parent && n.Folder), $"Elternordner fehlt: {parent}");
                    return LocalHttpServer.Reply.Ok(Json(Add(root.GetProperty("name").GetString()!, parent, folder)));
                }
            }

            if (call.Path.StartsWith("drive/v3/files/", StringComparison.Ordinal)) {
                string id = call.Path.Substring("drive/v3/files/".Length);
                if (call.Method == "GET") {
                    if (id == "root") {
                        return LocalHttpServer.Reply.Ok("{\"id\":\"root0\",\"name\":\"Meine Ablage\"}");
                    }
                    if (id == "SHARED") {
                        return LocalHttpServer.Reply.Ok("{\"id\":\"SHARED\",\"name\":\"Team\"}");
                    }
                    return LocalHttpServer.Reply.Error(404, "{\"error\":{\"code\":404,\"message\":\"File not found: " + id + ".\"}}");
                }
                Assert.AreEqual("PATCH", call.Method);
                Node patched = nodes.Single(n => n.Id == id);
                if (call.Text.Contains("\"trashed\":true", StringComparison.Ordinal)) {
                    nodes.Remove(patched);
                }
                return LocalHttpServer.Reply.Ok(Json(patched));
            }
            return LocalHttpServer.Reply.Error(400, "{\"error\":{\"code\":400}}");
        }

        private string? reportedMd5;

        [TestMethod]
        public async Task Upload_ResumesAtTheAddressOfAnEarlierAttempt() {
            int size = 2 * GoogleDriveTransport.ChunkSize + 1024 * 1024 + 3;
            string local = CreateLargeFile("gross.bin", size);
            // Ein früherer Versuch hat das erste Stück schon abgeliefert.
            var begun = new Upload { Name = "gross.bin", Parent = "root", Total = size, ModifiedTime = "2026-01-01T00:00:00.000Z" };
            begun.Received.Write(File.ReadAllBytes(local), 0, GoogleDriveTransport.ChunkSize);
            uploads["session/alt"] = begun;
            FolderSessionBase.RememberStartedUpload("gdrive|google-test|root|", "gross.bin", local, server.Url + "/session/alt");

            await using (ITransferSession session = await new GoogleDriveTransport().OpenAsync(SignedInTarget(), string.Empty, CancellationToken.None)) {
                await session.UploadAsync(local, "gross.bin", CancellationToken.None);
            }

            Assert.AreEqual(0, server.Failures.Count, string.Join("; ", server.Failures));
            Assert.AreEqual(Hash(File.ReadAllBytes(local)), Hash(FileAt("root:gross.bin")));
            Assert.IsFalse(server.Calls.Any(c => c.Path.StartsWith("upload/drive/v3/files", StringComparison.Ordinal)), "Es darf kein neuer Upload beginnen.");
            // Eine Nachfrage nach dem Stand, dann die zwei fehlenden Stücke.
            Assert.AreEqual(3, server.Calls.Count(c => c.Path == "session/alt"));
        }

        [TestMethod]
        public async Task Upload_ExpiredAddressStartsOver_AndForeignAddressIsNeverCalled() {
            int size = GoogleDriveTransport.ChunkSize + 3;
            string local = CreateLargeFile("gross.bin", size);
            FolderSessionBase.RememberStartedUpload("gdrive|google-test|root|", "gross.bin", local, server.Url + "/session/abgelaufen");
            await using (ITransferSession session = await new GoogleDriveTransport().OpenAsync(SignedInTarget(), string.Empty, CancellationToken.None)) {
                await session.UploadAsync(local, "gross.bin", CancellationToken.None);
            }
            Assert.AreEqual(Hash(File.ReadAllBytes(local)), Hash(FileAt("root:gross.bin")));

            // Eine gemerkte Adresse, die nicht zu Google führt, bekäme sonst das Zugriffstoken.
            using (var foreign = new LocalHttpServer(call => LocalHttpServer.Reply.Error(308))) {
                string other = CreateLargeFile("zwei.bin", size);
                FolderSessionBase.RememberStartedUpload("gdrive|google-test|root|", "zwei.bin", other, foreign.Url + "/session/x");
                await using (ITransferSession session = await new GoogleDriveTransport().OpenAsync(SignedInTarget(), string.Empty, CancellationToken.None)) {
                    await session.UploadAsync(other, "zwei.bin", CancellationToken.None);
                }
                Assert.AreEqual(0, foreign.Calls.Count);
                Assert.AreEqual(size, FileAt("root:zwei.bin").Length);
            }
        }

        [TestMethod]
        public async Task Checksum_ComparesTheMd5DriveReports() {
            string local = CreateLargeFile("a.bin", 5000);
            TransferTarget target = SignedInTarget();
            target.VerifyChecksum = true;

            await using (ITransferSession session = await new GoogleDriveTransport().OpenAsync(target, string.Empty, CancellationToken.None)) {
                await session.UploadAsync(local, "gut.bin", CancellationToken.None);
                reportedMd5 = new string('0', 32);
                IOException ex = await Assert.ThrowsAsync<IOException>(() => session.UploadAsync(local, "kaputt.bin", CancellationToken.None));
                StringAssert.Contains(ex.Message, "Prüfsumme");
            }
            Assert.AreEqual(0, server.Failures.Count, string.Join("; ", server.Failures));
        }

        [TestMethod]
        public async Task Delete_MovesFileToTrashAndIgnoresMissingOne() {
            Node folder = Add("Ablage", "root", folder: true);
            Add("alt.pdf", folder.Id, folder: false, new byte[3]);
            await using (ITransferSession session = await new GoogleDriveTransport().OpenAsync(SignedInTarget(), "Ablage", CancellationToken.None)) {
                var cleanup = (IRemoteCleanup)session;
                await cleanup.DeleteAsync("alt.pdf", CancellationToken.None);
                await cleanup.DeleteAsync("gibtesnicht.pdf", CancellationToken.None);
            }
            Assert.AreEqual(0, server.Failures.Count, string.Join("; ", server.Failures));
            Assert.AreEqual(0, nodes.Count(n => !n.Folder));
        }

        private static TransferTarget SignedInTarget() {
            var target = new TransferTarget {
                Kind = TransferKind.GoogleDrive,
                User = "CLIENT",
                PasswordEncrypted = SecureSettings.Encrypt("SECRET"),
                TokenId = "google-test"
            };
            TokenStore.Set(target.TokenId, "RT");
            return target;
        }

        /// <summary>Spielt den Browser: prüft die Anmeldeadresse und ruft die Rücksprungadresse auf.</summary>
        private Action<string> Browser(string answer) {
            return url => {
                var uri = new Uri(url);
                Assert.AreEqual(server.Url + "/auth", uri.GetLeftPart(UriPartial.Path));
                var query = HttpUtility.ParseQueryString(uri.Query);
                Assert.AreEqual("CLIENT", query["client_id"]);
                Assert.AreEqual("code", query["response_type"]);
                Assert.AreEqual("https://www.googleapis.com/auth/drive", query["scope"]);
                Assert.AreEqual("S256", query["code_challenge_method"]);
                Assert.AreEqual("offline", query["access_type"]);
                expectedChallenge = query["code_challenge"]!;
                expectedRedirect = query["redirect_uri"]!;
                StringAssert.StartsWith(expectedRedirect, "http://127.0.0.1:");
                string state = query["state"]!;

                _ = Task.Run(async () => {
                    using (var client = new HttpClient()) {
                        // Was ein Browser nebenbei abruft oder ein Fremder schickt, darf die Anmeldung nicht beenden.
                        (await client.GetAsync(expectedRedirect + "/favicon.ico")).Dispose();
                        (await client.GetAsync(expectedRedirect + "/?code=FREMD&state=falsch")).Dispose();
                        using (HttpResponseMessage page = await client.GetAsync($"{expectedRedirect}/?state={state}&{answer}")) {
                            StringAssert.Contains(await page.Content.ReadAsStringAsync(), "DataSend");
                        }
                    }
                });
            };
        }

        [TestMethod]
        public async Task SignIn_ReceivesCodeOnLoopbackAndExchangesIt() {
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30))) {
                string refreshToken = await GoogleAuth.SignInAsync("CLIENT", "SECRET", Browser("code=CODE"), timeout.Token);
                Assert.AreEqual("RT", refreshToken);
            }
            Assert.AreEqual(0, server.Failures.Count, string.Join("; ", server.Failures));
        }

        [TestMethod]
        public async Task SignIn_DeniedInBrowser() {
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30))) {
                InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => GoogleAuth.SignInAsync("CLIENT", "SECRET", Browser("error=access_denied"), timeout.Token));
                StringAssert.Contains(ex.Message, "abgelehnt");
            }
            Assert.IsFalse(server.Calls.Any(c => c.Path == "token"));
        }

        [TestMethod]
        public async Task SignIn_CanBeCancelledWhileWaiting() {
            using (var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300))) {
                await Assert.ThrowsAsync<TaskCanceledException>(() => GoogleAuth.SignInAsync("CLIENT", "SECRET", url => { }, cancel.Token));
            }
        }

        [TestMethod]
        public async Task ExpiredSignIn_AsksToSignInAgain() {
            TransferTarget target = SignedInTarget();
            TokenStore.Set(target.TokenId, "ABGELAUFEN");
            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => new GoogleDriveTransport().OpenAsync(target, string.Empty, CancellationToken.None));
            StringAssert.Contains(ex.Message, "neu anmelden");
            StringAssert.Contains(ex.Message, "expired or revoked");
        }

        [TestMethod]
        public async Task Upload_ResolvesFoldersToIdsAndReusesExistingOnes() {
            Node existing = Add("Berichte", "root", folder: true);
            string local = CreateFile("O'Brien äöü #1.pdf", 2000);
            TransferTarget target = SignedInTarget();
            target.WhenExists = ExistingFileAction.Rename;

            await using (ITransferSession session = await new GoogleDriveTransport().OpenAsync(target, "/Berichte/2026/", CancellationToken.None)) {
                StringAssert.Contains(session.Info, "Meine Ablage");
                await session.UploadAsync(local, "Q4/O'Brien äöü #1.pdf", CancellationToken.None);
                Assert.AreEqual("Q4/O'Brien äöü #1 (2).pdf", await session.UploadAsync(local, "Q4/O'Brien äöü #1.pdf", CancellationToken.None));
                await session.UploadAsync(local, "oben.pdf", CancellationToken.None);
            }

            Assert.AreEqual(0, server.Failures.Count, string.Join("; ", server.Failures));
            CollectionAssert.AreEquivalent(new[] { "root:Berichte", "root:Berichte/2026", "root:Berichte/2026/Q4" },
                nodes.Where(n => n.Folder).Select(PathOf).ToList());
            Assert.AreEqual(1, nodes.Count(n => n.Name == "Berichte"), "Der vorhandene Ordner muss wiederverwendet werden.");
            Assert.AreEqual(existing.Id, nodes.Single(n => n.Name == "2026").Parent);
            Assert.AreEqual(2000, FileAt("root:Berichte/2026/Q4/O'Brien äöü #1.pdf").Length);
            Assert.AreEqual(2000, FileAt("root:Berichte/2026/Q4/O'Brien äöü #1 (2).pdf").Length);
            Assert.AreEqual(2000, FileAt("root:Berichte/2026/oben.pdf").Length);
        }

        [TestMethod]
        public async Task Upload_OverwriteUpdatesTheExistingFileInsteadOfAddingATwin() {
            Node old = Add("a.pdf", "root", folder: false, new byte[5]);
            string local = CreateFile("a.pdf", 300);
            File.SetLastWriteTimeUtc(local, new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc));

            await using (ITransferSession session = await new GoogleDriveTransport().OpenAsync(SignedInTarget(), string.Empty, CancellationToken.None)) {
                await session.UploadAsync(local, "a.pdf", CancellationToken.None);
            }

            Assert.AreEqual(0, server.Failures.Count, string.Join("; ", server.Failures));
            Assert.AreEqual(1, nodes.Count, "Drive erlaubt gleiche Namen mehrfach; entstehen darf trotzdem keine zweite Datei.");
            Assert.AreEqual(300, old.Data.Length);
            Assert.AreEqual("2026-03-04T05:06:07.000Z", old.ModifiedTime);
        }

        [TestMethod]
        public async Task Upload_SkipLeavesExistingFileAlone() {
            Node old = Add("a.pdf", "root", folder: false, new byte[5]);
            string local = CreateFile("a.pdf", 300);
            TransferTarget target = SignedInTarget();
            target.WhenExists = ExistingFileAction.Skip;

            await using (ITransferSession session = await new GoogleDriveTransport().OpenAsync(target, string.Empty, CancellationToken.None)) {
                Assert.IsNull(await session.UploadAsync(local, "a.pdf", CancellationToken.None));
            }
            Assert.AreEqual(5, old.Data.Length);
        }

        [TestMethod]
        public async Task Upload_LargeFileGoesUpInChunks() {
            int size = 2 * GoogleDriveTransport.ChunkSize + 1024 * 1024 + 3;
            string local = CreateLargeFile("gross.bin", size);

            await using (ITransferSession session = await new GoogleDriveTransport().OpenAsync(SignedInTarget(), string.Empty, CancellationToken.None)) {
                await session.UploadAsync(local, "gross.bin", CancellationToken.None);
            }

            Assert.AreEqual(0, server.Failures.Count, string.Join("; ", server.Failures));
            Assert.AreEqual(Hash(File.ReadAllBytes(local)), Hash(FileAt("root:gross.bin")));
            Assert.AreEqual(3, server.Calls.Count(c => c.Path.StartsWith("session/", StringComparison.Ordinal)));
        }

        [TestMethod]
        public async Task Upload_EmptyFile_NewAndOverExisting() {
            Node old = Add("alt.txt", "root", folder: false, new byte[5]);
            string empty = CreateFile("leer.txt", 0);

            await using (ITransferSession session = await new GoogleDriveTransport().OpenAsync(SignedInTarget(), string.Empty, CancellationToken.None)) {
                await session.UploadAsync(empty, "leer.txt", CancellationToken.None);
                await session.UploadAsync(empty, "alt.txt", CancellationToken.None);
            }

            Assert.AreEqual(0, server.Failures.Count, string.Join("; ", server.Failures));
            Assert.AreEqual(0, FileAt("root:leer.txt").Length);
            Assert.AreEqual(0, old.Data.Length);
            Assert.AreEqual(2, nodes.Count);
        }

        [TestMethod]
        public async Task Upload_IntoSharedDriveByIdOrFolderAddress() {
            string local = CreateFile("a.pdf", 10);
            TransferTarget target = SignedInTarget();
            target.Container = "https://drive.google.com/drive/folders/SHARED?usp=sharing";

            await using (ITransferSession session = await new GoogleDriveTransport().OpenAsync(target, "Eingang", CancellationToken.None)) {
                StringAssert.Contains(session.Info, "Team");
                await session.UploadAsync(local, "a.pdf", CancellationToken.None);
            }
            Assert.AreEqual(10, FileAt("SHARED:Eingang/a.pdf").Length);
        }

        [TestMethod]
        public async Task Open_UnknownFolderIdFails() {
            TransferTarget target = SignedInTarget();
            target.Container = "GIBTESNICHT";
            HttpRequestException ex = await Assert.ThrowsAsync<HttpRequestException>(
                () => new GoogleDriveTransport().OpenAsync(target, string.Empty, CancellationToken.None));
            StringAssert.Contains(ex.Message, "404");
        }

        [TestMethod]
        public async Task Runner_GoogleDriveJobEndToEnd() {
            CreateFile("a.pdf", 100);
            var job = new SendJob {
                Name = "Cloud",
                Sources = new List<string> { Files },
                Target = SignedInTarget()
            };
            job.Target.Path = "Ablage/{date:yyyy}";

            RunHistoryEntry result = await new JobRunner(new FakeTransport(), new AppSettings()).RunAsync(job, new RunOptions(), null, CancellationToken.None);

            Assert.AreEqual(RunStatus.Success, result.Status, result.Message);
            Assert.AreEqual("1 Datei(en) per Google Drive übertragen, 100 B.", result.Message);
            Assert.AreEqual("Google Drive: /Ablage/{date:yyyy}", result.Recipients);
            Assert.AreEqual(100, FileAt($"root:Ablage/{DateTime.Now.Year}/a.pdf").Length);
        }
    }

    /// <summary>
    /// S3 gegen einen S3-kompatiblen Server. Läuft nur mit DATASEND_TEST_S3=&lt;Endpunkt&gt;,
    /// z. B. http://127.0.0.1:5000 für "moto_server".
    /// </summary>
    [TestClass]
    public class S3IntegrationTests : CloudTestBase {
        private string endpoint = string.Empty;
        private string bucket = string.Empty;

        [TestInitialize]
        public async Task CreateBucket() {
            endpoint = Environment.GetEnvironmentVariable("DATASEND_TEST_S3") ?? string.Empty;
            if (endpoint.Length == 0) {
                Assert.Inconclusive("Nur mit DATASEND_TEST_S3=<Endpunkt eines S3-Testservers>.");
            }
            bucket = "datasend-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            using (Amazon.S3.AmazonS3Client client = Client()) {
                await client.PutBucketAsync(bucket);
            }
        }

        private Amazon.S3.AmazonS3Client Client() {
            return new Amazon.S3.AmazonS3Client("key", "secret", new Amazon.S3.AmazonS3Config {
                ServiceURL = endpoint,
                ForcePathStyle = true,
                AuthenticationRegion = "us-east-1"
            });
        }

        private TransferTarget Target() {
            return new TransferTarget {
                Kind = TransferKind.S3,
                Host = endpoint,
                Region = "us-east-1",
                Container = bucket,
                User = "key",
                PasswordEncrypted = SecureSettings.Encrypt("secret"),
                TimeoutSeconds = 30
            };
        }

        private async Task<long> SizeOf(string key) {
            using (Amazon.S3.AmazonS3Client client = Client()) {
                return (await client.GetObjectMetadataAsync(bucket, key)).ContentLength;
            }
        }

        [TestMethod]
        public async Task Upload_WithPrefixRenameAndSkip() {
            string local = CreateFile("Bericht äöü.pdf", 3000);
            TransferTarget target = Target();
            target.WhenExists = ExistingFileAction.Rename;
            // Bei S3 hat ".part" keinen Sinn und darf den Upload nicht stören.
            target.UseTempName = true;

            await using (ITransferSession session = await new S3Transport().OpenAsync(target, "/berichte/2026/", CancellationToken.None)) {
                Assert.AreEqual("q4/Bericht äöü.pdf", await session.UploadAsync(local, "q4/Bericht äöü.pdf", CancellationToken.None));
                Assert.AreEqual("q4/Bericht äöü (2).pdf", await session.UploadAsync(local, "q4/Bericht äöü.pdf", CancellationToken.None));
            }
            Assert.AreEqual(3000, await SizeOf("berichte/2026/q4/Bericht äöü.pdf"));
            Assert.AreEqual(3000, await SizeOf("berichte/2026/q4/Bericht äöü (2).pdf"));

            File.WriteAllBytes(local, new byte[10]);
            target.WhenExists = ExistingFileAction.Skip;
            await using (ITransferSession session = await new S3Transport().OpenAsync(target, "berichte/2026", CancellationToken.None)) {
                Assert.IsNull(await session.UploadAsync(local, "q4/Bericht äöü.pdf", CancellationToken.None));
            }
            Assert.AreEqual(3000, await SizeOf("berichte/2026/q4/Bericht äöü.pdf"));

            target.WhenExists = ExistingFileAction.Overwrite;
            await using (ITransferSession session = await new S3Transport().OpenAsync(target, string.Empty, CancellationToken.None)) {
                await session.UploadAsync(local, "oben.pdf", CancellationToken.None);
            }
            Assert.AreEqual(10, await SizeOf("oben.pdf"));
        }

        [TestMethod]
        public async Task Upload_LargeFileInParts() {
            string local = CreateLargeFile("gross.bin", 20 * 1024 * 1024 + 5);
            await using (ITransferSession session = await new S3Transport().OpenAsync(Target(), "gross", CancellationToken.None)) {
                await session.UploadAsync(local, "gross.bin", CancellationToken.None);
            }
            using (Amazon.S3.AmazonS3Client client = Client())
            using (Amazon.S3.Model.GetObjectResponse response = await client.GetObjectAsync(bucket, "gross/gross.bin"))
            using (var buffer = new MemoryStream()) {
                await response.ResponseStream.CopyToAsync(buffer);
                Assert.AreEqual(Hash(File.ReadAllBytes(local)), Hash(buffer.ToArray()));
            }
        }

        private async Task<byte[]> ContentOf(string key) {
            using (Amazon.S3.AmazonS3Client client = Client())
            using (Amazon.S3.Model.GetObjectResponse response = await client.GetObjectAsync(bucket, key))
            using (var buffer = new MemoryStream()) {
                await response.ResponseStream.CopyToAsync(buffer);
                return buffer.ToArray();
            }
        }

        [TestMethod]
        public async Task Upload_WithChecksumThrottleAndDelete() {
            string small = CreateLargeFile("klein.bin", 200000);
            string large = CreateLargeFile("gross.bin", (int)S3Transport.SingleRequestLimit + 5);
            TransferTarget target = Target();
            target.VerifyChecksum = true;
            target.RateLimitKb = 400;

            await using (ITransferSession session = await new S3Transport().OpenAsync(target, "extras", CancellationToken.None)) {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                await session.UploadAsync(small, "klein.bin", CancellationToken.None);
                watch.Stop();
                Assert.IsTrue(watch.Elapsed.TotalSeconds > 0.25, $"nicht gebremst: {watch.Elapsed.TotalSeconds:0.00} s");
                Assert.AreEqual(Hash(File.ReadAllBytes(small)), Hash(await ContentOf("extras/klein.bin")));

                var cleanup = (IRemoteCleanup)session;
                await cleanup.DeleteAsync("klein.bin", CancellationToken.None);
                await cleanup.DeleteAsync("klein.bin", CancellationToken.None);
                await Assert.ThrowsAsync<Amazon.S3.AmazonS3Exception>(() => SizeOf("extras/klein.bin"));
            }

            // Die große Datei ungebremst, aber mit Prüfsumme je Teil.
            target.RateLimitKb = 0;
            await using (ITransferSession session = await new S3Transport().OpenAsync(target, "extras", CancellationToken.None)) {
                await session.UploadAsync(large, "gross.bin", CancellationToken.None);
            }
            Assert.AreEqual(Hash(File.ReadAllBytes(large)), Hash(await ContentOf("extras/gross.bin")));
        }

        [TestMethod]
        public async Task Upload_ResumesTheMultipartUploadOfAnEarlierAttempt() {
            int size = (int)S3Transport.SingleRequestLimit + S3Transport.PartSize + 5;
            string local = CreateLargeFile("gross.bin", size);
            byte[] data = File.ReadAllBytes(local);

            // Ein früherer Versuch hat den Upload begonnen und den ersten Teil abgeliefert.
            string uploadId;
            using (Amazon.S3.AmazonS3Client client = Client()) {
                uploadId = (await client.InitiateMultipartUploadAsync(bucket, "gross.bin")).UploadId;
                await client.UploadPartAsync(new Amazon.S3.Model.UploadPartRequest {
                    BucketName = bucket, Key = "gross.bin", UploadId = uploadId, PartNumber = 1, PartSize = S3Transport.PartSize,
                    InputStream = new MemoryStream(data, 0, S3Transport.PartSize)
                });
            }
            FolderSessionBase.RememberStartedUpload($"s3|{endpoint}|{bucket}||key", "gross.bin", local, $"{uploadId}|{S3Transport.PartSize}");

            await using (ITransferSession session = await new S3Transport().OpenAsync(Target(), string.Empty, CancellationToken.None)) {
                await session.UploadAsync(local, "gross.bin", CancellationToken.None);
            }

            Assert.AreEqual(Hash(data), Hash(await ContentOf("gross.bin")));
            using (Amazon.S3.AmazonS3Client client = Client()) {
                var open = await client.ListMultipartUploadsAsync(bucket);
                Assert.AreEqual(0, (open.MultipartUploads ?? new List<Amazon.S3.Model.MultipartUpload>()).Count,
                    "Der begonnene Upload muss abgeschlossen sein; ein zweiter daneben hieße, es wurde nicht fortgesetzt.");
            }
        }

        [TestMethod]
        public async Task Upload_ChangedFileAbortsTheStaleMultipartUpload() {
            string local = CreateLargeFile("gross.bin", (int)S3Transport.SingleRequestLimit + 5);
            string uploadId;
            using (Amazon.S3.AmazonS3Client client = Client()) {
                uploadId = (await client.InitiateMultipartUploadAsync(bucket, "gross.bin")).UploadId;
            }
            FolderSessionBase.RememberStartedUpload($"s3|{endpoint}|{bucket}||key", "gross.bin", local, $"{uploadId}|{S3Transport.PartSize}");
            // Die Datei hat sich seit dem ersten Versuch geändert.
            File.SetLastWriteTimeUtc(local, DateTime.UtcNow.AddMinutes(5));

            await using (ITransferSession session = await new S3Transport().OpenAsync(Target(), string.Empty, CancellationToken.None)) {
                await session.UploadAsync(local, "gross.bin", CancellationToken.None);
            }
            Assert.AreEqual(Hash(File.ReadAllBytes(local)), Hash(await ContentOf("gross.bin")));
            using (Amazon.S3.AmazonS3Client client = Client()) {
                var open = await client.ListMultipartUploadsAsync(bucket);
                Assert.AreEqual(0, (open.MultipartUploads ?? new List<Amazon.S3.Model.MultipartUpload>()).Count);
            }
        }

        [TestMethod]
        public async Task MissingBucket_FailsOnOpen() {
            TransferTarget target = Target();
            target.Container = "gibt-es-nicht-" + Guid.NewGuid().ToString("N");
            Amazon.S3.AmazonS3Exception ex = await Assert.ThrowsAsync<Amazon.S3.AmazonS3Exception>(
                () => new S3Transport().OpenAsync(target, string.Empty, CancellationToken.None));
            Assert.AreEqual("NoSuchBucket", ex.ErrorCode);
        }

        [TestMethod]
        public async Task Runner_S3JobEndToEnd() {
            CreateFile(@"quelle\a.pdf", 100);
            CreateFile(@"quelle\sub\b.pdf", 200);
            var job = new SendJob {
                Name = "S3",
                Sources = new List<string> { Path.Combine(Files, "quelle") },
                IncludeSubfolders = true,
                Target = Target()
            };
            job.Target.Path = "lauf/{date:yyyy}";
            job.Target.KeepFolderStructure = true;

            RunHistoryEntry result = await new JobRunner(new FakeTransport(), new AppSettings()).RunAsync(job, new RunOptions(), null, CancellationToken.None);

            Assert.AreEqual(RunStatus.Success, result.Status, result.Message);
            Assert.AreEqual($"s3://{bucket}/lauf/{{date:yyyy}}", result.Recipients);
            Assert.AreEqual(100, await SizeOf($"lauf/{DateTime.Now.Year}/a.pdf"));
            Assert.AreEqual(200, await SizeOf($"lauf/{DateTime.Now.Year}/sub/b.pdf"));
        }
    }
}
