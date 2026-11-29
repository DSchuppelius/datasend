using System.Net;
using System.Net.Http.Headers;
using System.Text;
using DataSend.Models;

namespace DataSend.Services.Transfers {
    /// <summary>Gemeinsames für die beiden Wege über HTTP.</summary>
    internal static class WebClientFactory {
        public static HttpClient Create(TransferTarget target) {
            var handler = new SocketsHttpHandler {
                ConnectTimeout = TimeSpan.FromSeconds(Math.Max(5, target.TimeoutSeconds)),
                // Die Anmeldung steht als Kopfzeile in jeder Anfrage; Umleitungen auf fremde Server folgen wir damit nicht.
                AllowAutoRedirect = false
            };
            if (target.AcceptInvalidCertificates) {
                handler.SslOptions.RemoteCertificateValidationCallback = (sender, certificate, chain, errors) => true;
            }

            // Das Zeitlimit des Auftrags gilt für den Verbindungsaufbau; große Dateien dürfen länger laufen.
            var client = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromHours(4) };
            if (!string.IsNullOrEmpty(target.User)) {
                string credentials = target.User.Trim() + ":" + SecureSettings.Decrypt(target.PasswordEncrypted);
                client.DefaultRequestHeaders.Authorization =
                    new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials)));
            }
            foreach (var header in FileTransports.ParseHeaders(target.HttpHeaders)) {
                client.DefaultRequestHeaders.TryAddWithoutValidation(header.Key, header.Value);
            }
            client.DefaultRequestHeaders.UserAgent.ParseAdd("DataSend/1.0");
            return client;
        }

        public static Uri ParseBase(string path, string what) {
            if (!Uri.TryCreate(path, UriKind.Absolute, out Uri? uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) {
                throw new InvalidOperationException($"{what} braucht eine Adresse, die mit http:// oder https:// beginnt.");
            }
            return uri;
        }

        /// <summary>Hängt einen relativen Pfad an die Adresse und maskiert dabei jedes Stück.</summary>
        public static Uri Combine(Uri baseUri, string relativePath) {
            string basePath = baseUri.GetLeftPart(UriPartial.Path).TrimEnd('/');
            if (relativePath.Length == 0) {
                return new Uri(basePath + "/" + baseUri.Query);
            }
            string escaped = string.Join("/", relativePath.Split('/').Select(Uri.EscapeDataString));
            return new Uri(basePath + "/" + escaped + baseUri.Query);
        }

        public static async Task ThrowUnlessSuccessAsync(HttpResponseMessage response, string action, CancellationToken cancellationToken) {
            if (response.IsSuccessStatusCode) {
                return;
            }
            string detail = string.Empty;
            try {
                string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                detail = body.Length > 200 ? body.Substring(0, 200) + "…" : body;
            } catch (Exception ex) when (ex is IOException || ex is HttpRequestException) {
                // Die Statuszeile reicht als Auskunft.
            }
            string reason = response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden
                ? "Anmeldung abgelehnt"
                : $"{(int)response.StatusCode} {response.ReasonPhrase}";
            throw new HttpRequestException($"{action}: {reason}{(detail.Trim().Length > 0 ? " – " + detail.Trim() : string.Empty)}", null, response.StatusCode);
        }
    }

    /// <summary>Upload per WebDAV (Nextcloud, ownCloud, SharePoint und andere).</summary>
    public sealed class WebDavTransport : IFileTransport {
        public async Task<ITransferSession> OpenAsync(TransferTarget target, string path, CancellationToken cancellationToken) {
            Uri baseUri = WebClientFactory.ParseBase(path, "WebDAV");
            HttpClient client = WebClientFactory.Create(target);
            try {
                // Prüft Erreichbarkeit und Anmeldung, bevor die erste Datei hochgeht.
                using (var request = new HttpRequestMessage(new HttpMethod("PROPFIND"), WebClientFactory.Combine(baseUri, string.Empty))) {
                    request.Headers.Add("Depth", "0");
                    using (HttpResponseMessage response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                        // 404: Der Zielordner fehlt noch und wird beim ersten Upload angelegt.
                        if (response.StatusCode != HttpStatusCode.NotFound) {
                            await WebClientFactory.ThrowUnlessSuccessAsync(response, "WebDAV-Ordner abfragen", cancellationToken).ConfigureAwait(false);
                        }
                    }
                }
                return new Session(target, client, baseUri);
            } catch {
                client.Dispose();
                throw;
            }
        }

        private sealed class Session : FolderSessionBase {
            private readonly HttpClient client;
            private readonly Uri baseUri;

            public Session(TransferTarget target, HttpClient client, Uri baseUri) : base(target) {
                this.client = client;
                this.baseUri = baseUri;
            }

            protected override async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) {
                using (var request = new HttpRequestMessage(HttpMethod.Head, WebClientFactory.Combine(baseUri, path)))
                using (HttpResponseMessage response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                    if (response.StatusCode == HttpStatusCode.NotFound) {
                        return false;
                    }
                    await WebClientFactory.ThrowUnlessSuccessAsync(response, "WebDAV-Datei prüfen", cancellationToken).ConfigureAwait(false);
                    return true;
                }
            }

            protected override async Task<long?> GetSizeAsync(string path, CancellationToken cancellationToken) {
                using (var request = new HttpRequestMessage(HttpMethod.Head, WebClientFactory.Combine(baseUri, path)))
                using (HttpResponseMessage response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                    return response.IsSuccessStatusCode ? response.Content.Headers.ContentLength : null;
                }
            }

            // MKCOL legt nur eine Ebene an und antwortet mit 405, wenn es den Ordner schon gibt.
            protected override async Task EnsureDirectoryAsync(string directory, CancellationToken cancellationToken) {
                var levels = new List<string> { string.Empty };
                string current = string.Empty;
                foreach (string part in directory.Split('/', StringSplitOptions.RemoveEmptyEntries)) {
                    current = current.Length == 0 ? part : current + "/" + part;
                    levels.Add(current);
                }

                foreach (string level in levels) {
                    using (var request = new HttpRequestMessage(new HttpMethod("MKCOL"), WebClientFactory.Combine(baseUri, level)))
                    using (HttpResponseMessage response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                        if (response.StatusCode == HttpStatusCode.MethodNotAllowed) {
                            continue;
                        }
                        if (response.StatusCode == HttpStatusCode.Conflict) {
                            throw new HttpRequestException("WebDAV: Der Ordner über dem Zielordner fehlt; bitte zuerst anlegen.", null, response.StatusCode);
                        }
                        await WebClientFactory.ThrowUnlessSuccessAsync(response, "WebDAV-Ordner anlegen", cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            protected override async Task PutAsync(string localPath, string path, CancellationToken cancellationToken) {
                using (var source = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true))
                using (var content = new StreamContent(Throttle(source))) {
                    content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                    using (HttpResponseMessage response = await client.PutAsync(WebClientFactory.Combine(baseUri, path), content, cancellationToken).ConfigureAwait(false)) {
                        await WebClientFactory.ThrowUnlessSuccessAsync(response, $"WebDAV-Upload von {Path.GetFileName(localPath)}", cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            protected override async Task RemoveAsync(string path, CancellationToken cancellationToken) {
                using (HttpResponseMessage response = await client.DeleteAsync(WebClientFactory.Combine(baseUri, path), cancellationToken).ConfigureAwait(false)) {
                    if (response.StatusCode != HttpStatusCode.NotFound) {
                        await WebClientFactory.ThrowUnlessSuccessAsync(response, "WebDAV-Löschen", cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            protected override async Task MoveAsync(string from, string to, CancellationToken cancellationToken) {
                using (var request = new HttpRequestMessage(new HttpMethod("MOVE"), WebClientFactory.Combine(baseUri, from))) {
                    request.Headers.Add("Destination", WebClientFactory.Combine(baseUri, to).AbsoluteUri);
                    request.Headers.Add("Overwrite", "T");
                    using (HttpResponseMessage response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                        await WebClientFactory.ThrowUnlessSuccessAsync(response, "WebDAV-Umbenennen", cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            public override ValueTask DisposeAsync() {
                client.Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    /// <summary>
    /// Upload an eine Web-Adresse: als Formular (POST, multipart/form-data) oder als PUT an
    /// Adresse + Dateiname. Was der Server mit gleichnamigen Dateien tut, entscheidet er selbst.
    /// </summary>
    public sealed class HttpUploadTransport : IFileTransport {
        public Task<ITransferSession> OpenAsync(TransferTarget target, string path, CancellationToken cancellationToken) {
            Uri baseUri = WebClientFactory.ParseBase(path, "Der HTTP-Upload");
            return Task.FromResult<ITransferSession>(new Session(target, WebClientFactory.Create(target), baseUri));
        }

        private sealed class Session : ITransferSession {
            private readonly TransferTarget target;
            private readonly HttpClient client;
            private readonly Uri baseUri;
            private Pacer? pacer;

            public Session(TransferTarget target, HttpClient client, Uri baseUri) {
                this.target = target;
                this.client = client;
                this.baseUri = baseUri;
            }

            public string Info {
                get { return string.Empty; }
            }

            public async Task<string?> UploadAsync(string localPath, string relativePath, CancellationToken cancellationToken) {
                string relative = string.Join("/", relativePath.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".."));
                string action = $"HTTP-Upload von {Path.GetFileName(localPath)}";

                using (var source = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true)) {
                    if (pacer == null && target.RateLimitKb > 0) {
                        pacer = new Pacer(target.RateLimitKb * 1024L);
                    }
                    var fileContent = new StreamContent(pacer == null ? source : new ThrottledStream(source, pacer));
                    fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

                    if (target.HttpMethod == HttpUploadMethod.Put) {
                        Uri uri = WebClientFactory.Combine(baseUri, relative);
                        using (fileContent)
                        using (HttpResponseMessage response = await client.PutAsync(uri, fileContent, cancellationToken).ConfigureAwait(false)) {
                            await WebClientFactory.ThrowUnlessSuccessAsync(response, action, cancellationToken).ConfigureAwait(false);
                        }
                        return uri.GetLeftPart(UriPartial.Path);
                    }

                    using (var form = new MultipartFormDataContent()) {
                        string field = string.IsNullOrWhiteSpace(target.HttpFieldName) ? "file" : target.HttpFieldName.Trim();
                        form.Add(fileContent, field, relative);
                        using (HttpResponseMessage response = await client.PostAsync(baseUri, form, cancellationToken).ConfigureAwait(false)) {
                            await WebClientFactory.ThrowUnlessSuccessAsync(response, action, cancellationToken).ConfigureAwait(false);
                        }
                    }
                    return baseUri.GetLeftPart(UriPartial.Path);
                }
            }

            public ValueTask DisposeAsync() {
                client.Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
