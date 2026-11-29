using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using DataSend.Models;

namespace DataSend.Services.Transfers {
    /// <summary>
    /// Upload in einen S3-Bucket (AWS SDK). Mit eigenem Endpunkt auch für kompatible Speicher wie
    /// MinIO, Wasabi oder Backblaze B2. Große Dateien gehen automatisch in Teilen hoch.
    /// </summary>
    public sealed class S3Transport : IFileTransport {
        // Bis zu dieser Größe geht eine Datei in einer Anfrage hoch, darüber in Teilen.
        internal const long SingleRequestLimit = 16L * 1024 * 1024;
        internal const int PartSize = 8 * 1024 * 1024;

        public async Task<ITransferSession> OpenAsync(TransferTarget target, string path, CancellationToken cancellationToken) {
            string bucket = target.Container.Trim();
            if (bucket.Length == 0) {
                throw new InvalidOperationException("Es ist kein Bucket angegeben.");
            }
            if (string.IsNullOrWhiteSpace(target.User)) {
                throw new InvalidOperationException("Für S3 wird ein Zugriffsschlüssel gebraucht.");
            }

            string region = string.IsNullOrWhiteSpace(target.Region) ? "us-east-1" : target.Region.Trim();
            var config = new AmazonS3Config {
                Timeout = TimeSpan.FromSeconds(Math.Max(5, target.TimeoutSeconds)),
                // Wiederholt wird im Lauf selbst, mit der Pause aus dem Auftrag.
                MaxErrorRetry = 0
            };
            if (string.IsNullOrWhiteSpace(target.Host)) {
                config.RegionEndpoint = RegionEndpoint.GetBySystemName(region);
            } else {
                config.ServiceURL = target.Host.Trim();
                config.AuthenticationRegion = region;
                config.ForcePathStyle = true;
                // Viele kompatible Speicher kennen die neueren Prüfsummen-Kopfzeilen von AWS nicht.
                config.RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED;
                config.ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED;
            }

            string prefix = path.Replace('\\', '/').Trim('/');
            var client = new AmazonS3Client(target.User.Trim(), SecureSettings.Decrypt(target.PasswordEncrypted), config);
            try {
                string info = string.Empty;
                try {
                    await client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Prefix = prefix, MaxKeys = 1 }, cancellationToken)
                        .ConfigureAwait(false);
                } catch (AmazonS3Exception ex) when (ex.ErrorCode == "AccessDenied") {
                    // Schlüssel, die nur hochladen dürfen, können den Bucket nicht auflisten. Falsche
                    // Schlüssel melden sich dagegen mit InvalidAccessKeyId oder SignatureDoesNotMatch.
                    info = "Der Schlüssel darf den Bucket nicht auflisten; ob das Hochladen erlaubt ist, zeigt erst ein Lauf.";
                }
                return new Session(target, client, bucket, prefix, info);
            } catch {
                client.Dispose();
                throw;
            }
        }

        private sealed class Session : FolderSessionBase {
            private readonly AmazonS3Client client;
            private readonly string bucket;
            private readonly string prefix;

            public Session(TransferTarget target, AmazonS3Client client, string bucket, string prefix, string info) : base(target) {
                this.client = client;
                this.bucket = bucket;
                this.prefix = prefix;
                Info = info;
            }

            // Ein Objekt erscheint erst, wenn es vollständig hochgeladen ist.
            protected override bool SupportsTempName {
                get { return false; }
            }

            private string Key(string path) {
                return prefix.Length == 0 ? path : prefix + "/" + path;
            }

            protected override async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) {
                try {
                    await client.GetObjectMetadataAsync(bucket, Key(path), cancellationToken).ConfigureAwait(false);
                    return true;
                } catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound) {
                    return false;
                }
            }

            protected override async Task<long?> GetSizeAsync(string path, CancellationToken cancellationToken) {
                try {
                    GetObjectMetadataResponse metadata = await client.GetObjectMetadataAsync(bucket, Key(path), cancellationToken).ConfigureAwait(false);
                    return metadata.ContentLength;
                } catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.Forbidden) {
                    // Schlüssel, die nur schreiben dürfen, können nicht nachsehen.
                    return null;
                }
            }

            // S3 kennt keine Ordner; der Schrägstrich im Schlüssel genügt.
            protected override Task EnsureDirectoryAsync(string directory, CancellationToken cancellationToken) {
                return Task.CompletedTask;
            }

            protected override string ResumeScope {
                get { return $"s3|{Target.Host.Trim()}|{bucket}|{prefix}|{Target.User.Trim()}"; }
            }

            protected override async Task PutAsync(string localPath, string path, CancellationToken cancellationToken) {
                string key = Key(path);
                string name = Path.GetFileName(localPath);

                // Ein Upload in Teilen, den ein früherer Stand der Datei begonnen hat, belegt nur noch Platz.
                string[] stale = StaleResumeToken.Split('|');
                if (stale.Length == 2 && stale[0].Length > 0) {
                    try {
                        await client.AbortMultipartUploadAsync(bucket, key, stale[0], cancellationToken).ConfigureAwait(false);
                    } catch (AmazonS3Exception) {
                        // Schon abgelaufen oder nicht erlaubt; der neue Upload hängt nicht daran.
                    }
                }

                using (var file = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true)) {
                    long total = file.Length;
                    if (total <= SingleRequestLimit) {
                        var single = new PutObjectRequest { BucketName = bucket, Key = key, InputStream = Throttle(file), AutoCloseStream = false };
                        if (Target.VerifyChecksum) {
                            // Mit dieser Kopfzeile lehnt der Speicher ab, was unterwegs verändert wurde.
                            single.MD5Digest = Convert.ToBase64String(await System.Security.Cryptography.MD5.HashDataAsync(file, cancellationToken).ConfigureAwait(false));
                            file.Position = 0;
                        }
                        await client.PutObjectAsync(single, cancellationToken).ConfigureAwait(false);
                        return;
                    }

                    // Höchstens 10 000 Teile je Datei: Ab etwa 70 GB wachsen die Teile mit.
                    const long mebibyte = 1024 * 1024;
                    int partSize = (int)Math.Max(PartSize, (total / 9000 / mebibyte + 1) * mebibyte);
                    string uploadId = string.Empty;
                    var done = new Dictionary<int, (long Size, string ETag)>();

                    string[] token = ResumeToken.Split('|');
                    if (token.Length == 2 && token[0].Length > 0 && int.TryParse(token[1], out int startedSize) && startedSize > 0) {
                        try {
                            done = await ListPartsAsync(key, token[0], cancellationToken).ConfigureAwait(false);
                            uploadId = token[0];
                            partSize = startedSize;
                        } catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound || ex.StatusCode == HttpStatusCode.Forbidden) {
                            // Der begonnene Upload ist abgelaufen oder lässt sich nicht einsehen: von vorn.
                        }
                    }
                    if (uploadId.Length == 0) {
                        InitiateMultipartUploadResponse started = await client.InitiateMultipartUploadAsync(
                            new InitiateMultipartUploadRequest { BucketName = bucket, Key = key }, cancellationToken).ConfigureAwait(false);
                        uploadId = started.UploadId;
                        SaveResumeToken($"{uploadId}|{partSize}");
                    }

                    var buffer = new byte[partSize];
                    var etags = new List<PartETag>();
                    int number = 1;
                    for (long offset = 0; offset < total; offset += partSize, number++) {
                        int size = (int)Math.Min(partSize, total - offset);
                        if (done.TryGetValue(number, out (long Size, string ETag) known) && known.Size == size) {
                            etags.Add(new PartETag(number, known.ETag));
                            continue;
                        }
                        file.Position = offset;
                        int read = await DropboxTransport.ReadFullAsync(file, buffer.AsMemory(0, size), cancellationToken).ConfigureAwait(false);
                        if (read != size) {
                            throw new IOException($"{name} ist während des Uploads kürzer geworden.");
                        }
                        var part = new UploadPartRequest {
                            BucketName = bucket, Key = key, UploadId = uploadId, PartNumber = number, PartSize = read,
                            InputStream = Throttle(new MemoryStream(buffer, 0, read, writable: false))
                        };
                        if (Target.VerifyChecksum) {
                            part.MD5Digest = Convert.ToBase64String(System.Security.Cryptography.MD5.HashData(buffer.AsSpan(0, read)));
                        }
                        UploadPartResponse response = await client.UploadPartAsync(part, cancellationToken).ConfigureAwait(false);
                        etags.Add(new PartETag(number, response.ETag));
                    }

                    await client.CompleteMultipartUploadAsync(
                        new CompleteMultipartUploadRequest { BucketName = bucket, Key = key, UploadId = uploadId, PartETags = etags },
                        cancellationToken).ConfigureAwait(false);
                }
            }

            /// <summary>Die Teile, die ein begonnener Upload schon hat: Nummer → Größe und ETag.</summary>
            private async Task<Dictionary<int, (long Size, string ETag)>> ListPartsAsync(string key, string uploadId, CancellationToken cancellationToken) {
                var parts = new Dictionary<int, (long Size, string ETag)>();
                string? marker = null;
                while (true) {
                    ListPartsResponse response = await client.ListPartsAsync(
                        new ListPartsRequest { BucketName = bucket, Key = key, UploadId = uploadId, PartNumberMarker = marker },
                        cancellationToken).ConfigureAwait(false);
                    foreach (PartDetail part in response.Parts ?? new List<PartDetail>()) {
                        parts[Convert.ToInt32(part.PartNumber)] = (Convert.ToInt64(part.Size), part.ETag);
                    }
                    if (!Convert.ToBoolean(response.IsTruncated)) {
                        return parts;
                    }
                    marker = Convert.ToString(response.NextPartNumberMarker, System.Globalization.CultureInfo.InvariantCulture);
                }
            }

            protected override Task RemoveAsync(string path, CancellationToken cancellationToken) {
                // Ein Objekt, das es nicht gibt, löscht S3 ohne Fehler.
                return client.DeleteObjectAsync(bucket, Key(path), cancellationToken);
            }

            protected override Task MoveAsync(string from, string to, CancellationToken cancellationToken) {
                throw new NotSupportedException();
            }

            public override ValueTask DisposeAsync() {
                client.Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    /// <summary>Upload in eine Dropbox über die HTTP-API (v2).</summary>
    public sealed class DropboxTransport : IFileTransport {
        // Bis zu dieser Größe geht eine Datei in einer Anfrage hoch (Grenze von Dropbox: 150 MiB).
        internal const long SingleRequestLimit = 16L * 1024 * 1024;

        // Teile einer Upload-Sitzung müssen Vielfache von 4 MiB sein.
        internal const int ChunkSize = 8 * 1024 * 1024;

        public async Task<ITransferSession> OpenAsync(TransferTarget target, string path, CancellationToken cancellationToken) {
            if (string.IsNullOrWhiteSpace(target.User)) {
                throw new InvalidOperationException("Für Dropbox wird der App-Schlüssel gebraucht.");
            }
            string accessToken = await DropboxAuth.GetAccessTokenAsync(target.User.Trim(), TokenStore.Get(target.TokenId), cancellationToken).ConfigureAwait(false);

            var session = new Session(target, accessToken, path);
            // Prüft, ob das Token wirklich Zugriff gibt, bevor die erste Datei hochgeht.
            await session.CheckAccountAsync(cancellationToken).ConfigureAwait(false);
            return session;
        }

        private sealed class Session : FolderSessionBase {
            private readonly string accessToken;
            private readonly string root;

            public Session(TransferTarget target, string accessToken, string path) : base(target) {
                this.accessToken = accessToken;
                string trimmed = path.Replace('\\', '/').Trim('/');
                root = trimmed.Length == 0 ? string.Empty : "/" + trimmed;
            }

            protected override bool SupportsTempName {
                get { return false; }
            }

            private string Remote(string path) {
                return root + "/" + path;
            }

            private HttpRequestMessage Request(string url) {
                var request = new HttpRequestMessage(HttpMethod.Post, url);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                return request;
            }

            // Der Standard-Serialisierer schreibt Umlaute als \uXXXX – so verlangt es Dropbox für Kopfzeilen.
            private static string Arg(object value) {
                return JsonSerializer.Serialize(value);
            }

            public async Task CheckAccountAsync(CancellationToken cancellationToken) {
                using (HttpRequestMessage request = Request(CloudEndpoints.DropboxApi + "/2/users/get_current_account"))
                using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                    await CloudHttp.ThrowUnlessSuccessAsync(response, "Dropbox-Konto abfragen", cancellationToken).ConfigureAwait(false);
                    string body = await CloudHttp.ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
                    try {
                        using (JsonDocument json = JsonDocument.Parse(body)) {
                            string email = TokenResponse.Text(json.RootElement, "email");
                            Info = email.Length > 0 ? $"Angemeldet als {email}" : string.Empty;
                        }
                    } catch (JsonException) {
                        // Die Auskunft ist nur Beiwerk.
                    }
                }
            }

            protected override async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) {
                return await MetadataAsync(path, cancellationToken).ConfigureAwait(false) != null;
            }

            protected override async Task<long?> GetSizeAsync(string path, CancellationToken cancellationToken) {
                string? body = await MetadataAsync(path, cancellationToken).ConfigureAwait(false);
                return body == null ? null : CloudHttp.Number(body, "size");
            }

            /// <returns>Die Angaben zur Datei als JSON; <c>null</c>, wenn es sie nicht gibt.</returns>
            private async Task<string?> MetadataAsync(string path, CancellationToken cancellationToken) {
                using (HttpRequestMessage request = Request(CloudEndpoints.DropboxApi + "/2/files/get_metadata")) {
                    request.Content = new StringContent(Arg(new { path = Remote(path) }), Encoding.UTF8, "application/json");
                    using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                        if (response.StatusCode == HttpStatusCode.Conflict) {
                            string body = await CloudHttp.ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
                            if (body.Contains("not_found", StringComparison.Ordinal)) {
                                return null;
                            }
                            throw new HttpRequestException($"Dropbox-Datei prüfen: {body}", null, response.StatusCode);
                        }
                        await CloudHttp.ThrowUnlessSuccessAsync(response, "Dropbox-Datei prüfen", cancellationToken).ConfigureAwait(false);
                        return await CloudHttp.ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            // Dropbox legt fehlende Ordner beim Hochladen selbst an.
            protected override Task EnsureDirectoryAsync(string directory, CancellationToken cancellationToken) {
                return Task.CompletedTask;
            }

            protected override async Task PutAsync(string localPath, string path, CancellationToken cancellationToken) {
                var commit = new {
                    path = Remote(path),
                    mode = "overwrite",
                    autorename = false,
                    mute = true,
                    client_modified = File.GetLastWriteTimeUtc(localPath).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'")
                };
                string name = Path.GetFileName(localPath);

                using (var source = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true)) {
                    long total = source.Length;
                    if (total <= SingleRequestLimit) {
                        await PostContentAsync("/2/files/upload", Arg(commit), new StreamContent(Throttle(source)), $"Dropbox-Upload von {name}", cancellationToken)
                            .ConfigureAwait(false);
                        return;
                    }

                    // Fortsetzen: Die Sitzung eines früheren Versuchs sagt selbst, wie weit sie gekommen ist.
                    string sessionId = string.Empty;
                    long offset = 0;
                    bool resumed = false;
                    if (ResumeToken.Length > 0) {
                        long? received = await ProbeSessionAsync(ResumeToken, total, cancellationToken).ConfigureAwait(false);
                        if (received.HasValue && received.Value <= total) {
                            sessionId = ResumeToken;
                            offset = received.Value;
                            resumed = true;
                        }
                    }
                    if (sessionId.Length == 0) {
                        using (JsonDocument started = JsonDocument.Parse(await PostContentAsync("/2/files/upload_session/start", Arg(new { close = false }),
                            new ByteArrayContent(Array.Empty<byte>()), $"Dropbox-Upload von {name} beginnen", cancellationToken).ConfigureAwait(false))) {
                            sessionId = TokenResponse.Text(started.RootElement, "session_id");
                        }
                        SaveResumeToken(sessionId);
                    }

                    try {
                        var buffer = new byte[ChunkSize];
                        source.Position = offset;
                        while (offset < total) {
                            int read = await ReadFullAsync(source, buffer, cancellationToken).ConfigureAwait(false);
                            if (read == 0) {
                                throw new IOException($"{name} ist während des Uploads kürzer geworden.");
                            }
                            bool last = offset + read >= total;
                            string arg = Arg(new { cursor = new { session_id = sessionId, offset }, close = last });
                            await PostContentAsync("/2/files/upload_session/append_v2", arg, Chunk(buffer, read),
                                $"Dropbox-Upload von {name}", cancellationToken).ConfigureAwait(false);
                            offset += read;
                        }

                        await PostContentAsync("/2/files/upload_session/finish", Arg(new { cursor = new { session_id = sessionId, offset }, commit }),
                            new ByteArrayContent(Array.Empty<byte>()), $"Dropbox-Upload von {name} abschließen", cancellationToken).ConfigureAwait(false);
                    } catch (HttpRequestException ex) when (resumed && ex.StatusCode == HttpStatusCode.Conflict) {
                        // Die alte Sitzung passt nicht mehr; der nächste Versuch beginnt eine neue.
                        SaveResumeToken(string.Empty);
                        throw new IOException($"Dropbox kann den begonnenen Upload von {name} nicht fortsetzen: {ex.Message}", ex);
                    }
                }
            }

            /// <summary>
            /// Fragt eine Upload-Sitzung, wie viele Bytes sie schon hat: Ein leeres Stück mit Stand 0
            /// lehnt Dropbox ab und nennt dabei den richtigen Stand.
            /// </summary>
            /// <returns><c>null</c>, wenn es die Sitzung nicht mehr gibt.</returns>
            private async Task<long?> ProbeSessionAsync(string sessionId, long total, CancellationToken cancellationToken) {
                using (HttpRequestMessage request = Request(CloudEndpoints.DropboxContent + "/2/files/upload_session/append_v2")) {
                    request.Content = new ByteArrayContent(Array.Empty<byte>());
                    request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                    request.Headers.TryAddWithoutValidation("Dropbox-API-Arg", Arg(new { cursor = new { session_id = sessionId, offset = 0 }, close = false }));
                    using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                        if (response.IsSuccessStatusCode) {
                            return 0;
                        }
                        if (response.StatusCode != HttpStatusCode.Conflict) {
                            await CloudHttp.ThrowUnlessSuccessAsync(response, "Dropbox-Upload fortsetzen", cancellationToken).ConfigureAwait(false);
                        }
                        string body = await CloudHttp.ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
                        try {
                            using (JsonDocument json = JsonDocument.Parse(body)) {
                                if (json.RootElement.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.Object) {
                                    string tag = TokenResponse.Text(error, ".tag");
                                    if (tag == "incorrect_offset" && error.TryGetProperty("correct_offset", out JsonElement correct)
                                        && correct.TryGetInt64(out long received)) {
                                        return received;
                                    }
                                    if (tag == "closed") {
                                        // Alle Stücke sind da; es fehlt nur der Abschluss.
                                        return total;
                                    }
                                }
                            }
                        } catch (JsonException) {
                            // Unverständliche Antwort: wie eine verlorene Sitzung behandeln.
                        }
                        return null;
                    }
                }
            }

            protected override string ResumeScope {
                get { return $"dropbox|{Target.TokenId}|{root}"; }
            }

            protected override async Task<bool?> ChecksumMatchesAsync(string localPath, string path, CancellationToken cancellationToken) {
                string? body = await MetadataAsync(path, cancellationToken).ConfigureAwait(false);
                if (body == null) {
                    return null;
                }
                string remote;
                using (JsonDocument json = JsonDocument.Parse(body)) {
                    remote = TokenResponse.Text(json.RootElement, "content_hash");
                }
                if (remote.Length == 0) {
                    return null;
                }
                return string.Equals(remote, await Checksums.DropboxAsync(localPath, cancellationToken).ConfigureAwait(false), StringComparison.OrdinalIgnoreCase);
            }

            protected override async Task RemoveAsync(string path, CancellationToken cancellationToken) {
                using (HttpRequestMessage request = Request(CloudEndpoints.DropboxApi + "/2/files/delete_v2")) {
                    request.Content = new StringContent(Arg(new { path = Remote(path) }), Encoding.UTF8, "application/json");
                    using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                        if (response.StatusCode == HttpStatusCode.Conflict) {
                            string body = await CloudHttp.ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
                            if (body.Contains("not_found", StringComparison.Ordinal)) {
                                return;
                            }
                            throw new HttpRequestException($"Dropbox-Datei löschen: {body}", null, response.StatusCode);
                        }
                        await CloudHttp.ThrowUnlessSuccessAsync(response, "Dropbox-Datei löschen", cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            private async Task<string> PostContentAsync(string endpoint, string arg, HttpContent content, string action, CancellationToken cancellationToken) {
                using (content)
                using (HttpRequestMessage request = Request(CloudEndpoints.DropboxContent + endpoint)) {
                    content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                    request.Content = content;
                    request.Headers.TryAddWithoutValidation("Dropbox-API-Arg", arg);
                    using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                        await CloudHttp.ThrowUnlessSuccessAsync(response, action, cancellationToken).ConfigureAwait(false);
                        return await CloudHttp.ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            protected override Task MoveAsync(string from, string to, CancellationToken cancellationToken) {
                throw new NotSupportedException();
            }

            public override ValueTask DisposeAsync() {
                return ValueTask.CompletedTask;
            }
        }

        // Ein einzelnes Read darf weniger liefern als verlangt; die Teilgröße muss aber stimmen.
        internal static async Task<int> ReadFullAsync(Stream source, Memory<byte> buffer, CancellationToken cancellationToken) {
            int total = 0;
            while (total < buffer.Length) {
                int read = await source.ReadAsync(buffer.Slice(total), cancellationToken).ConfigureAwait(false);
                if (read == 0) {
                    break;
                }
                total += read;
            }
            return total;
        }
    }

    /// <summary>
    /// Upload nach Google Drive (API v3), auch in geteilte Ablagen. Drive kennt keine Pfade: Jeder
    /// Ordner und jede Datei hat eine ID, und gleiche Namen dürfen mehrfach nebeneinander liegen.
    /// Deshalb wird hier jeder Pfad Ebene für Ebene in IDs aufgelöst.
    /// </summary>
    public sealed class GoogleDriveTransport : IFileTransport {
        // Teile eines Uploads müssen Vielfache von 256 KiB sein; 32 davon sind 8 MiB.
        internal const int ChunkSize = 32 * 256 * 1024;

        private const string FolderType = "application/vnd.google-apps.folder";
        private const string AllDrives = "supportsAllDrives=true";

        /// <summary>
        /// Aus dem Feld "Ordner-ID": leer ist "Meine Ablage"; aus einer eingefügten Ordner-Adresse
        /// (…/folders/ID) wird die ID herausgelöst.
        /// </summary>
        internal static string FolderId(string? text) {
            string trimmed = (text ?? string.Empty).Trim();
            var match = System.Text.RegularExpressions.Regex.Match(trimmed, "/folders/([A-Za-z0-9_-]+)");
            return match.Success ? match.Groups[1].Value : trimmed.Length == 0 ? "root" : trimmed;
        }

        public async Task<ITransferSession> OpenAsync(TransferTarget target, string path, CancellationToken cancellationToken) {
            if (string.IsNullOrWhiteSpace(target.User)) {
                throw new InvalidOperationException("Für Google Drive wird die Client-ID gebraucht.");
            }
            string accessToken = await GoogleAuth.GetAccessTokenAsync(target.User.Trim(), SecureSettings.Decrypt(target.PasswordEncrypted),
                TokenStore.Get(target.TokenId), cancellationToken).ConfigureAwait(false);

            var session = new Session(target, accessToken, path);
            await session.CheckRootAsync(cancellationToken).ConfigureAwait(false);
            return session;
        }

        private sealed class Session : FolderSessionBase {
            private readonly string accessToken;
            private readonly string rootId;
            private readonly string root;
            private readonly Dictionary<string, string> folderIds = new Dictionary<string, string>(StringComparer.Ordinal);

            public Session(TransferTarget target, string accessToken, string path) : base(target) {
                this.accessToken = accessToken;
                rootId = FolderId(target.Container);
                root = path.Replace('\\', '/').Trim('/');
            }

            protected override bool SupportsTempName {
                get { return false; }
            }

            private string Full(string path) {
                return root.Length == 0 ? path : path.Length == 0 ? root : root + "/" + path;
            }

            private static (string Directory, string Name) Split(string fullPath) {
                int slash = fullPath.LastIndexOf('/');
                return slash < 0 ? (string.Empty, fullPath) : (fullPath.Substring(0, slash), fullPath.Substring(slash + 1));
            }

            private HttpRequestMessage Request(HttpMethod method, string url, object? body = null) {
                var request = new HttpRequestMessage(method, url);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                if (body != null) {
                    request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
                }
                return request;
            }

            /// <summary>Schickt die Anfrage und liefert die Antwort als Text; Fehlantworten werden zur Ausnahme.</summary>
            private async Task<string> SendAsync(HttpRequestMessage request, string action, CancellationToken cancellationToken) {
                using (request)
                using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                    await CloudHttp.ThrowUnlessSuccessAsync(response, action, cancellationToken).ConfigureAwait(false);
                    return await CloudHttp.ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
                }
            }

            public async Task CheckRootAsync(CancellationToken cancellationToken) {
                string body = await SendAsync(
                    Request(HttpMethod.Get, $"{CloudEndpoints.GoogleDrive}/files/{Uri.EscapeDataString(rootId)}?fields=id,name&{AllDrives}"),
                    "Google-Drive-Ordner abfragen", cancellationToken).ConfigureAwait(false);
                try {
                    using (JsonDocument json = JsonDocument.Parse(body)) {
                        string name = TokenResponse.Text(json.RootElement, "name");
                        Info = name.Length > 0 ? $"Ordner „{name}“ erreichbar" : string.Empty;
                    }
                } catch (JsonException) {
                    // Die Auskunft ist nur Beiwerk.
                }
            }

            // Größe der zuletzt gefundenen Datei, wie Drive sie nennt (als Text).
            private long? foundSize;
            private string foundMd5 = string.Empty;

            protected override async Task<long?> GetSizeAsync(string path, CancellationToken cancellationToken) {
                (string directory, string name) = Split(Full(path));
                string? parentId = await ResolveFolderAsync(directory, create: false, cancellationToken).ConfigureAwait(false);
                if (parentId == null || await FindAsync(parentId, name, folder: false, cancellationToken).ConfigureAwait(false) == null) {
                    return null;
                }
                return foundSize;
            }

            /// <summary>Sucht in einem Ordner nach einem Namen; bei mehreren gleichnamigen gilt der erste.</summary>
            private async Task<string?> FindAsync(string parentId, string name, bool folder, CancellationToken cancellationToken) {
                // In Suchausdrücken werden \ und ' mit einem \ maskiert.
                string escaped = name.Replace("\\", "\\\\").Replace("'", "\\'");
                string query = $"name = '{escaped}' and '{parentId}' in parents and mimeType {(folder ? "=" : "!=")} '{FolderType}' and trashed = false";
                string body = await SendAsync(
                    Request(HttpMethod.Get, $"{CloudEndpoints.GoogleDrive}/files?q={Uri.EscapeDataString(query)}&fields=files(id,size,md5Checksum)&pageSize=10" +
                                            $"&{AllDrives}&includeItemsFromAllDrives=true"),
                    "Google Drive durchsuchen", cancellationToken).ConfigureAwait(false);
                using (JsonDocument json = JsonDocument.Parse(body)) {
                    if (json.RootElement.TryGetProperty("files", out JsonElement files) && files.ValueKind == JsonValueKind.Array) {
                        foreach (JsonElement file in files.EnumerateArray()) {
                            string id = TokenResponse.Text(file, "id");
                            if (id.Length > 0) {
                                foundSize = long.TryParse(TokenResponse.Text(file, "size"), out long size) ? size : null;
                                foundMd5 = TokenResponse.Text(file, "md5Checksum");
                                return id;
                            }
                        }
                    }
                }
                return null;
            }

            /// <returns>Die ID des Ordners; <c>null</c>, wenn es ihn nicht gibt und er nicht angelegt werden soll.</returns>
            private async Task<string?> ResolveFolderAsync(string fullPath, bool create, CancellationToken cancellationToken) {
                string parentId = rootId;
                string current = string.Empty;
                foreach (string part in fullPath.Split('/', StringSplitOptions.RemoveEmptyEntries)) {
                    current = current.Length == 0 ? part : current + "/" + part;
                    if (!folderIds.TryGetValue(current, out string? id)) {
                        id = await FindAsync(parentId, part, folder: true, cancellationToken).ConfigureAwait(false);
                        if (id == null) {
                            if (!create) {
                                return null;
                            }
                            string body = await SendAsync(
                                Request(HttpMethod.Post, $"{CloudEndpoints.GoogleDrive}/files?fields=id&{AllDrives}",
                                    new { name = part, mimeType = FolderType, parents = new[] { parentId } }),
                                $"Google-Drive-Ordner „{part}“ anlegen", cancellationToken).ConfigureAwait(false);
                            using (JsonDocument json = JsonDocument.Parse(body)) {
                                id = TokenResponse.Text(json.RootElement, "id");
                            }
                            if (id.Length == 0) {
                                throw new IOException($"Google Drive hat für den Ordner „{part}“ keine ID geliefert.");
                            }
                        }
                        folderIds[current] = id;
                    }
                    parentId = id;
                }
                return parentId;
            }

            protected override async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) {
                (string directory, string name) = Split(Full(path));
                string? parentId = await ResolveFolderAsync(directory, create: false, cancellationToken).ConfigureAwait(false);
                return parentId != null && await FindAsync(parentId, name, folder: false, cancellationToken).ConfigureAwait(false) != null;
            }

            protected override Task EnsureDirectoryAsync(string directory, CancellationToken cancellationToken) {
                return ResolveFolderAsync(Full(directory), create: true, cancellationToken);
            }

            protected override async Task PutAsync(string localPath, string path, CancellationToken cancellationToken) {
                (string directory, string remoteName) = Split(Full(path));
                string name = Path.GetFileName(localPath);
                string parentId = (await ResolveFolderAsync(directory, create: true, cancellationToken).ConfigureAwait(false))!;
                // Ohne diese Suche läge nach jedem Lauf eine weitere gleichnamige Datei im Ordner.
                string? existingId = await FindAsync(parentId, remoteName, folder: false, cancellationToken).ConfigureAwait(false);

                var metadata = new Dictionary<string, object> {
                    ["modifiedTime"] = File.GetLastWriteTimeUtc(localPath).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'")
                };
                if (existingId == null) {
                    metadata["name"] = remoteName;
                    metadata["parents"] = new[] { parentId };
                }
                string fileUrl = existingId == null ? "/files" : "/files/" + Uri.EscapeDataString(existingId);
                HttpMethod method = existingId == null ? HttpMethod.Post : HttpMethod.Patch;

                using (var source = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true)) {
                    long total = source.Length;
                    if (total == 0) {
                        // Eine leere Datei besteht nur aus ihren Angaben; eine vorhandene wird zusätzlich geleert.
                        await SendAsync(Request(method, $"{CloudEndpoints.GoogleDrive}{fileUrl}?{AllDrives}", metadata),
                            $"Google-Drive-Upload von {name}", cancellationToken).ConfigureAwait(false);
                        if (existingId != null) {
                            HttpRequestMessage clear = Request(HttpMethod.Patch, $"{CloudEndpoints.GoogleUpload}{fileUrl}?uploadType=media&{AllDrives}");
                            clear.Content = new ByteArrayContent(Array.Empty<byte>());
                            clear.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                            await SendAsync(clear, $"Google-Drive-Upload von {name}", cancellationToken).ConfigureAwait(false);
                        }
                        return;
                    }

                    // Fortsetzen: Die Upload-Adresse eines früheren Versuchs sagt, wie viel schon da ist.
                    string uploadUrl = string.Empty;
                    long offset = 0;
                    if (IsUploadAddress(ResumeToken)) {
                        using (HttpRequestMessage query = Request(HttpMethod.Put, ResumeToken)) {
                            query.Content = new ByteArrayContent(Array.Empty<byte>());
                            query.Content.Headers.TryAddWithoutValidation("Content-Range", "bytes */" + total.ToString(System.Globalization.CultureInfo.InvariantCulture));
                            using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(query, cancellationToken).ConfigureAwait(false)) {
                                if (response.IsSuccessStatusCode) {
                                    // Es fehlte nur noch die Bestätigung.
                                    return;
                                }
                                if ((int)response.StatusCode == 308) {
                                    uploadUrl = ResumeToken;
                                    offset = Math.Min(ReceivedBytes(response), total);
                                }
                                // Alles andere (404, 410): Die Adresse ist abgelaufen, es geht von vorn los.
                            }
                        }
                    }

                    if (uploadUrl.Length == 0) {
                        using (HttpRequestMessage start = Request(method, $"{CloudEndpoints.GoogleUpload}{fileUrl}?uploadType=resumable&{AllDrives}", metadata)) {
                            start.Headers.TryAddWithoutValidation("X-Upload-Content-Type", "application/octet-stream");
                            start.Headers.TryAddWithoutValidation("X-Upload-Content-Length", total.ToString(System.Globalization.CultureInfo.InvariantCulture));
                            using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(start, cancellationToken).ConfigureAwait(false)) {
                                await CloudHttp.ThrowUnlessSuccessAsync(response, $"Google-Drive-Upload von {name} beginnen", cancellationToken).ConfigureAwait(false);
                                uploadUrl = response.Headers.Location?.ToString() ?? string.Empty;
                            }
                        }
                        if (uploadUrl.Length == 0) {
                            throw new IOException("Google Drive hat keine Upload-Adresse geliefert.");
                        }
                        SaveResumeToken(uploadUrl);
                    }

                    var buffer = new byte[(int)Math.Min(ChunkSize, total)];
                    while (offset < total) {
                        source.Position = offset;
                        int read = await DropboxTransport.ReadFullAsync(source, buffer, cancellationToken).ConfigureAwait(false);
                        if (read == 0) {
                            throw new IOException($"{name} ist während des Uploads kürzer geworden.");
                        }
                        using (HttpRequestMessage request = Request(HttpMethod.Put, uploadUrl)) {
                            request.Content = Chunk(buffer, read);
                            request.Content.Headers.ContentRange = new ContentRangeHeaderValue(offset, offset + read - 1, total);
                            using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                                if ((int)response.StatusCode != 308) {
                                    await CloudHttp.ThrowUnlessSuccessAsync(response, $"Google-Drive-Upload von {name}", cancellationToken).ConfigureAwait(false);
                                    return;
                                }
                                // 308 heißt "weiter"; die Kopfzeile Range sagt, wie viel wirklich angekommen ist.
                                long received = ReceivedBytes(response);
                                if (received <= offset) {
                                    throw new IOException($"Google Drive hat einen Teil von {name} nicht angenommen.");
                                }
                                offset = received;
                            }
                        }
                    }
                    throw new IOException($"Google Drive hat den Upload von {name} nicht abgeschlossen.");
                }
            }

            // Die gemerkte Adresse bekommt das Zugriffstoken mit; sie muss deshalb wirklich zu Google führen.
            private static bool IsUploadAddress(string address) {
                return Uri.TryCreate(address, UriKind.Absolute, out Uri? uri)
                    && Uri.TryCreate(CloudEndpoints.GoogleUpload, UriKind.Absolute, out Uri? expected)
                    && uri.Scheme == expected.Scheme && string.Equals(uri.Host, expected.Host, StringComparison.OrdinalIgnoreCase) && uri.Port == expected.Port;
            }

            protected override string ResumeScope {
                get { return $"gdrive|{Target.TokenId}|{rootId}|{root}"; }
            }

            protected override async Task<bool?> ChecksumMatchesAsync(string localPath, string path, CancellationToken cancellationToken) {
                (string directory, string name) = Split(Full(path));
                string? parentId = await ResolveFolderAsync(directory, create: false, cancellationToken).ConfigureAwait(false);
                if (parentId == null || await FindAsync(parentId, name, folder: false, cancellationToken).ConfigureAwait(false) == null || foundMd5.Length == 0) {
                    return null;
                }
                return Checksums.SameHex(await Checksums.Md5Async(localPath, cancellationToken).ConfigureAwait(false), foundMd5);
            }

            // In den Papierkorb statt endgültig: Dort lässt sich ein Irrtum 30 Tage lang zurückholen.
            protected override async Task RemoveAsync(string path, CancellationToken cancellationToken) {
                (string directory, string name) = Split(Full(path));
                string? parentId = await ResolveFolderAsync(directory, create: false, cancellationToken).ConfigureAwait(false);
                string? id = parentId == null ? null : await FindAsync(parentId, name, folder: false, cancellationToken).ConfigureAwait(false);
                if (id == null) {
                    return;
                }
                await SendAsync(Request(HttpMethod.Patch, $"{CloudEndpoints.GoogleDrive}/files/{Uri.EscapeDataString(id)}?{AllDrives}", new { trashed = true }),
                    $"Google-Drive-Datei „{name}“ löschen", cancellationToken).ConfigureAwait(false);
            }

            // "Range: bytes=0-8388607" → 8388608; ohne Kopfzeile ist noch nichts angekommen.
            private static long ReceivedBytes(HttpResponseMessage response) {
                if (response.Headers.TryGetValues("Range", out IEnumerable<string>? values)) {
                    string range = values.FirstOrDefault() ?? string.Empty;
                    int dash = range.LastIndexOf('-');
                    if (dash >= 0 && long.TryParse(range.AsSpan(dash + 1), out long last)) {
                        return last + 1;
                    }
                }
                return 0;
            }

            protected override Task MoveAsync(string from, string to, CancellationToken cancellationToken) {
                throw new NotSupportedException();
            }

            public override ValueTask DisposeAsync() {
                return ValueTask.CompletedTask;
            }
        }
    }

    /// <summary>Upload nach OneDrive oder in eine SharePoint-Bibliothek über Microsoft Graph.</summary>
    public sealed class OneDriveTransport : IFileTransport {
        // Kleine Dateien gehen in einer Anfrage hoch, größere über eine Upload-Sitzung.
        internal const long SingleRequestLimit = 4L * 1024 * 1024;

        // Teile einer Upload-Sitzung müssen Vielfache von 320 KiB sein; 32 davon sind 10 MiB.
        internal const int FragmentSize = 32 * 320 * 1024;

        public async Task<ITransferSession> OpenAsync(TransferTarget target, string path, CancellationToken cancellationToken) {
            if (string.IsNullOrWhiteSpace(target.User)) {
                throw new InvalidOperationException("Für OneDrive wird die Anwendungs-ID gebraucht.");
            }
            string accessToken = await MicrosoftAuth.GetAccessTokenAsync(target.Host, target.User.Trim(), target.TokenId, cancellationToken).ConfigureAwait(false);

            var session = new Session(target, accessToken, path);
            await session.CheckDriveAsync(cancellationToken).ConfigureAwait(false);
            return session;
        }

        private sealed class Session : FolderSessionBase {
            private readonly string accessToken;
            private readonly string drive;
            private readonly string root;

            public Session(TransferTarget target, string accessToken, string path) : base(target) {
                this.accessToken = accessToken;
                string driveId = target.Container.Trim();
                drive = CloudEndpoints.Graph + (driveId.Length == 0 ? "/me/drive" : "/drives/" + Uri.EscapeDataString(driveId));
                root = path.Replace('\\', '/').Trim('/');
            }

            protected override bool SupportsTempName {
                get { return false; }
            }

            private string Full(string path) {
                return root.Length == 0 ? path : path.Length == 0 ? root : root + "/" + path;
            }

            /// <summary>Adresse eines Elements über seinen Pfad; <paramref name="suffix"/> z. B. "/content".</summary>
            private string ItemUrl(string fullPath, string suffix = "") {
                if (fullPath.Length == 0) {
                    return drive + "/root" + suffix;
                }
                string escaped = string.Join("/", fullPath.Split('/').Select(Uri.EscapeDataString));
                return $"{drive}/root:/{escaped}{(suffix.Length > 0 ? ":" + suffix : string.Empty)}";
            }

            private HttpRequestMessage Request(HttpMethod method, string url) {
                var request = new HttpRequestMessage(method, url);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                return request;
            }

            public async Task CheckDriveAsync(CancellationToken cancellationToken) {
                using (HttpRequestMessage request = Request(HttpMethod.Get, drive + "?$select=id,driveType,owner"))
                using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                    await CloudHttp.ThrowUnlessSuccessAsync(response, "OneDrive-Laufwerk abfragen", cancellationToken).ConfigureAwait(false);
                    string body = await CloudHttp.ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
                    try {
                        using (JsonDocument json = JsonDocument.Parse(body)) {
                            string type = TokenResponse.Text(json.RootElement, "driveType");
                            Info = type.Length > 0 ? $"Laufwerk vom Typ „{type}“ erreichbar" : string.Empty;
                        }
                    } catch (JsonException) {
                        // Die Auskunft ist nur Beiwerk.
                    }
                }
            }

            private async Task<bool> ItemExistsAsync(string fullPath, CancellationToken cancellationToken) {
                using (HttpRequestMessage request = Request(HttpMethod.Get, ItemUrl(fullPath) + "?$select=id"))
                using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                    if (response.StatusCode == HttpStatusCode.NotFound) {
                        return false;
                    }
                    await CloudHttp.ThrowUnlessSuccessAsync(response, "OneDrive-Element prüfen", cancellationToken).ConfigureAwait(false);
                    return true;
                }
            }

            protected override Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) {
                return ItemExistsAsync(Full(path), cancellationToken);
            }

            protected override async Task<long?> GetSizeAsync(string path, CancellationToken cancellationToken) {
                using (HttpRequestMessage request = Request(HttpMethod.Get, ItemUrl(Full(path)) + "?$select=id,size"))
                using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                    if (!response.IsSuccessStatusCode) {
                        return null;
                    }
                    return CloudHttp.Number(await CloudHttp.ReadBodyAsync(response, cancellationToken).ConfigureAwait(false), "size");
                }
            }

            // Ordner entstehen Ebene für Ebene; ein schon vorhandener meldet sich mit 409.
            protected override async Task EnsureDirectoryAsync(string directory, CancellationToken cancellationToken) {
                string full = Full(directory);
                if (full.Length == 0 || await ItemExistsAsync(full, cancellationToken).ConfigureAwait(false)) {
                    return;
                }

                string parent = string.Empty;
                foreach (string part in full.Split('/', StringSplitOptions.RemoveEmptyEntries)) {
                    string current = parent.Length == 0 ? part : parent + "/" + part;
                    if (!await ItemExistsAsync(current, cancellationToken).ConfigureAwait(false)) {
                        using (HttpRequestMessage request = Request(HttpMethod.Post, ItemUrl(parent, "/children"))) {
                            // Der Schlüssel mit @ lässt sich nicht als anonymer Typ schreiben.
                            var body = new Dictionary<string, object> {
                                ["name"] = part,
                                ["folder"] = new Dictionary<string, object>(),
                                ["@microsoft.graph.conflictBehavior"] = "fail"
                            };
                            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
                            using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                                if (response.StatusCode != HttpStatusCode.Conflict) {
                                    await CloudHttp.ThrowUnlessSuccessAsync(response, $"OneDrive-Ordner „{part}“ anlegen", cancellationToken).ConfigureAwait(false);
                                }
                            }
                        }
                    }
                    parent = current;
                }
            }

            protected override async Task PutAsync(string localPath, string path, CancellationToken cancellationToken) {
                string full = Full(path);
                string name = Path.GetFileName(localPath);

                using (var source = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true)) {
                    if (source.Length <= SingleRequestLimit) {
                        using (HttpRequestMessage request = Request(HttpMethod.Put, ItemUrl(full, "/content"))) {
                            request.Content = new StreamContent(Throttle(source));
                            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                            using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                                await CloudHttp.ThrowUnlessSuccessAsync(response, $"OneDrive-Upload von {name}", cancellationToken).ConfigureAwait(false);
                            }
                        }
                        return;
                    }

                    long total = source.Length;
                    // Fortsetzen: Die Sitzung eines früheren Versuchs nennt die Stelle, ab der sie weiter erwartet.
                    string uploadUrl = string.Empty;
                    long offset = 0;
                    if (ResumeToken.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || ResumeToken.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) {
                        long? expected = await QueryUploadSessionAsync(ResumeToken, cancellationToken).ConfigureAwait(false);
                        if (expected.HasValue && expected.Value < total) {
                            uploadUrl = ResumeToken;
                            offset = expected.Value;
                        }
                    }
                    if (uploadUrl.Length == 0) {
                        uploadUrl = await CreateUploadSessionAsync(full, name, cancellationToken).ConfigureAwait(false);
                        SaveResumeToken(uploadUrl);
                    }

                    var buffer = new byte[FragmentSize];
                    source.Position = offset;
                    while (offset < total) {
                        int read = await DropboxTransport.ReadFullAsync(source, buffer, cancellationToken).ConfigureAwait(false);
                        if (read == 0) {
                            throw new IOException($"{name} ist während des Uploads kürzer geworden.");
                        }
                        // Die Adresse der Sitzung ist selbst der Ausweis; ein Authorization-Kopf wäre hier falsch.
                        using (var request = new HttpRequestMessage(HttpMethod.Put, uploadUrl)) {
                            request.Content = Chunk(buffer, read);
                            request.Content.Headers.ContentRange = new ContentRangeHeaderValue(offset, offset + read - 1, total);
                            using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                                await CloudHttp.ThrowUnlessSuccessAsync(response, $"OneDrive-Upload von {name}", cancellationToken).ConfigureAwait(false);
                            }
                        }
                        offset += read;
                    }
                }
            }

            /// <returns>Ab welchem Byte die Sitzung weiter erwartet; <c>null</c>, wenn es sie nicht mehr gibt.</returns>
            private static async Task<long?> QueryUploadSessionAsync(string uploadUrl, CancellationToken cancellationToken) {
                using (var request = new HttpRequestMessage(HttpMethod.Get, uploadUrl))
                using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                    if (!response.IsSuccessStatusCode) {
                        return null;
                    }
                    try {
                        using (JsonDocument json = JsonDocument.Parse(await CloudHttp.ReadBodyAsync(response, cancellationToken).ConfigureAwait(false))) {
                            if (json.RootElement.TryGetProperty("nextExpectedRanges", out JsonElement ranges) && ranges.ValueKind == JsonValueKind.Array) {
                                foreach (JsonElement range in ranges.EnumerateArray()) {
                                    // "26214400-" oder "26214400-52428799": Es zählt der Anfang.
                                    string text = range.GetString() ?? string.Empty;
                                    int dash = text.IndexOf('-');
                                    if (long.TryParse(dash < 0 ? text : text.Substring(0, dash), out long start)) {
                                        return start;
                                    }
                                }
                            }
                        }
                    } catch (JsonException) {
                        // Unverständliche Antwort: wie eine verlorene Sitzung behandeln.
                    }
                    return null;
                }
            }

            protected override string ResumeScope {
                get { return $"onedrive|{Target.TokenId}|{drive}|{root}"; }
            }

            // Private Konten nennen SHA-256 oder SHA-1; OneDrive for Business und SharePoint nur einen
            // eigenen Wert (quickXorHash) – dort bleibt es beim Vergleich der Größe.
            protected override async Task<bool?> ChecksumMatchesAsync(string localPath, string path, CancellationToken cancellationToken) {
                using (HttpRequestMessage request = Request(HttpMethod.Get, ItemUrl(Full(path)) + "?$select=id,file"))
                using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                    if (!response.IsSuccessStatusCode) {
                        return null;
                    }
                    string sha256 = string.Empty;
                    string sha1 = string.Empty;
                    try {
                        using (JsonDocument json = JsonDocument.Parse(await CloudHttp.ReadBodyAsync(response, cancellationToken).ConfigureAwait(false))) {
                            if (json.RootElement.TryGetProperty("file", out JsonElement file) && file.ValueKind == JsonValueKind.Object
                                && file.TryGetProperty("hashes", out JsonElement hashes) && hashes.ValueKind == JsonValueKind.Object) {
                                sha256 = TokenResponse.Text(hashes, "sha256Hash");
                                sha1 = TokenResponse.Text(hashes, "sha1Hash");
                            }
                        }
                    } catch (JsonException) {
                        return null;
                    }
                    if (sha256.Length > 0) {
                        return Checksums.SameHex(await Checksums.Sha256Async(localPath, cancellationToken).ConfigureAwait(false), sha256);
                    }
                    if (sha1.Length > 0) {
                        return Checksums.SameHex(await Checksums.Sha1Async(localPath, cancellationToken).ConfigureAwait(false), sha1);
                    }
                    return null;
                }
            }

            // Gelöschtes landet im Papierkorb des Laufwerks.
            protected override async Task RemoveAsync(string path, CancellationToken cancellationToken) {
                using (HttpRequestMessage request = Request(HttpMethod.Delete, ItemUrl(Full(path))))
                using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                    if (response.StatusCode != HttpStatusCode.NotFound) {
                        await CloudHttp.ThrowUnlessSuccessAsync(response, "OneDrive-Element löschen", cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            private async Task<string> CreateUploadSessionAsync(string fullPath, string name, CancellationToken cancellationToken) {
                using (HttpRequestMessage request = Request(HttpMethod.Post, ItemUrl(fullPath, "/createUploadSession"))) {
                    var body = new Dictionary<string, object> {
                        ["item"] = new Dictionary<string, object> { ["@microsoft.graph.conflictBehavior"] = "replace" }
                    };
                    request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
                    using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                        await CloudHttp.ThrowUnlessSuccessAsync(response, $"OneDrive-Upload von {name} beginnen", cancellationToken).ConfigureAwait(false);
                        using (JsonDocument json = JsonDocument.Parse(await CloudHttp.ReadBodyAsync(response, cancellationToken).ConfigureAwait(false))) {
                            string url = TokenResponse.Text(json.RootElement, "uploadUrl");
                            if (url.Length == 0) {
                                throw new IOException("OneDrive hat keine Upload-Adresse geliefert.");
                            }
                            return url;
                        }
                    }
                }
            }

            protected override Task MoveAsync(string from, string to, CancellationToken cancellationToken) {
                throw new NotSupportedException();
            }

            public override ValueTask DisposeAsync() {
                return ValueTask.CompletedTask;
            }
        }
    }
}
