using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Transfer;
using DataSend.Models;

namespace DataSend.Services.Transfers {
    /// <summary>
    /// Upload in einen S3-Bucket (AWS SDK). Mit eigenem Endpunkt auch für kompatible Speicher wie
    /// MinIO, Wasabi oder Backblaze B2. Große Dateien gehen automatisch in Teilen hoch.
    /// </summary>
    public sealed class S3Transport : IFileTransport {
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
            private readonly TransferUtility transfer;
            private readonly string bucket;
            private readonly string prefix;

            public Session(TransferTarget target, AmazonS3Client client, string bucket, string prefix, string info) : base(target) {
                this.client = client;
                this.bucket = bucket;
                this.prefix = prefix;
                transfer = new TransferUtility(client);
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

            protected override Task PutAsync(string localPath, string path, CancellationToken cancellationToken) {
                return transfer.UploadAsync(localPath, bucket, Key(path), cancellationToken);
            }

            protected override Task MoveAsync(string from, string to, CancellationToken cancellationToken) {
                throw new NotSupportedException();
            }

            public override ValueTask DisposeAsync() {
                transfer.Dispose();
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
                    if (source.Length <= SingleRequestLimit) {
                        await PostContentAsync("/2/files/upload", Arg(commit), new StreamContent(source), $"Dropbox-Upload von {name}", cancellationToken)
                            .ConfigureAwait(false);
                        return;
                    }

                    string sessionId;
                    using (JsonDocument started = JsonDocument.Parse(await PostContentAsync("/2/files/upload_session/start", Arg(new { close = false }),
                        new ByteArrayContent(Array.Empty<byte>()), $"Dropbox-Upload von {name} beginnen", cancellationToken).ConfigureAwait(false))) {
                        sessionId = TokenResponse.Text(started.RootElement, "session_id");
                    }

                    var buffer = new byte[ChunkSize];
                    long offset = 0;
                    while (offset < source.Length) {
                        int read = await ReadFullAsync(source, buffer, cancellationToken).ConfigureAwait(false);
                        bool last = offset + read >= source.Length;
                        string arg = Arg(new { cursor = new { session_id = sessionId, offset }, close = last });
                        await PostContentAsync("/2/files/upload_session/append_v2", arg, new ByteArrayContent(buffer, 0, read),
                            $"Dropbox-Upload von {name}", cancellationToken).ConfigureAwait(false);
                        offset += read;
                    }

                    await PostContentAsync("/2/files/upload_session/finish", Arg(new { cursor = new { session_id = sessionId, offset }, commit }),
                        new ByteArrayContent(Array.Empty<byte>()), $"Dropbox-Upload von {name} abschließen", cancellationToken).ConfigureAwait(false);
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
        internal static async Task<int> ReadFullAsync(Stream source, byte[] buffer, CancellationToken cancellationToken) {
            int total = 0;
            while (total < buffer.Length) {
                int read = await source.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancellationToken).ConfigureAwait(false);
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
                    Request(HttpMethod.Get, $"{CloudEndpoints.GoogleDrive}/files?q={Uri.EscapeDataString(query)}&fields=files(id,size)&pageSize=10" +
                                            $"&{AllDrives}&includeItemsFromAllDrives=true"),
                    "Google Drive durchsuchen", cancellationToken).ConfigureAwait(false);
                using (JsonDocument json = JsonDocument.Parse(body)) {
                    if (json.RootElement.TryGetProperty("files", out JsonElement files) && files.ValueKind == JsonValueKind.Array) {
                        foreach (JsonElement file in files.EnumerateArray()) {
                            string id = TokenResponse.Text(file, "id");
                            if (id.Length > 0) {
                                foundSize = long.TryParse(TokenResponse.Text(file, "size"), out long size) ? size : null;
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

                    string uploadUrl;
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

                    var buffer = new byte[(int)Math.Min(ChunkSize, total)];
                    long offset = 0;
                    while (offset < total) {
                        source.Position = offset;
                        int read = await DropboxTransport.ReadFullAsync(source, buffer, cancellationToken).ConfigureAwait(false);
                        if (read == 0) {
                            throw new IOException($"{name} ist während des Uploads kürzer geworden.");
                        }
                        using (HttpRequestMessage request = Request(HttpMethod.Put, uploadUrl)) {
                            request.Content = new ByteArrayContent(buffer, 0, read);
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
                            request.Content = new StreamContent(source);
                            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                            using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                                await CloudHttp.ThrowUnlessSuccessAsync(response, $"OneDrive-Upload von {name}", cancellationToken).ConfigureAwait(false);
                            }
                        }
                        return;
                    }

                    string uploadUrl = await CreateUploadSessionAsync(full, name, cancellationToken).ConfigureAwait(false);
                    var buffer = new byte[FragmentSize];
                    long total = source.Length;
                    long offset = 0;
                    while (offset < total) {
                        int read = await DropboxTransport.ReadFullAsync(source, buffer, cancellationToken).ConfigureAwait(false);
                        // Die Adresse der Sitzung ist selbst der Ausweis; ein Authorization-Kopf wäre hier falsch.
                        using (var request = new HttpRequestMessage(HttpMethod.Put, uploadUrl)) {
                            request.Content = new ByteArrayContent(buffer, 0, read);
                            request.Content.Headers.ContentRange = new ContentRangeHeaderValue(offset, offset + read - 1, total);
                            using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                                await CloudHttp.ThrowUnlessSuccessAsync(response, $"OneDrive-Upload von {name}", cancellationToken).ConfigureAwait(false);
                            }
                        }
                        offset += read;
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
