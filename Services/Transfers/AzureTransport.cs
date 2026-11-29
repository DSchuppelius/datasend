using System.Net;
using System.Net.Http.Headers;
using System.Text;
using DataSend.Models;

namespace DataSend.Services.Transfers {
    /// <summary>
    /// Upload in einen Container von Azure Blob Storage über die REST-Schnittstelle. Angemeldet wird
    /// mit einem SAS-Token (Shared Access Signature) für den Container; ein Kontoschlüssel wird so
    /// nie gebraucht. Große Dateien gehen in Blöcken hoch.
    /// </summary>
    public sealed class AzureBlobTransport : IFileTransport {
        // Bis zu dieser Größe geht eine Datei in einer Anfrage hoch.
        internal const long SingleRequestLimit = 64L * 1024 * 1024;
        internal const int BlockSize = 8 * 1024 * 1024;
        private const string ApiVersion = "2021-08-06";

        /// <summary>
        /// Zerlegt die Angaben in Container-Adresse und SAS-Token. Wer die ganze "Blob-SAS-URL" aus
        /// dem Azure-Portal in das Adressfeld einfügt, muss das Token nicht getrennt eintragen.
        /// </summary>
        internal static (string Container, string Sas) Parse(TransferTarget target) {
            string address = target.Host.Trim();
            string sas = SecureSettings.Decrypt(target.PasswordEncrypted).Trim();
            int question = address.IndexOf('?');
            if (question >= 0) {
                if (sas.Length == 0) {
                    sas = address.Substring(question + 1);
                }
                address = address.Substring(0, question);
            }
            if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
                || uri.AbsolutePath.Trim('/').Length == 0) {
                throw new InvalidOperationException(
                    "Für Azure wird die Adresse des Containers gebraucht, z. B. https://konto.blob.core.windows.net/container.");
            }
            if (sas.Length == 0) {
                throw new InvalidOperationException("Für Azure wird ein SAS-Token für den Container gebraucht.");
            }
            return (address.TrimEnd('/'), sas.TrimStart('?'));
        }

        public async Task<ITransferSession> OpenAsync(TransferTarget target, string path, CancellationToken cancellationToken) {
            (string container, string sas) = Parse(target);
            var session = new Session(target, container, sas, path);
            await session.CheckContainerAsync(cancellationToken).ConfigureAwait(false);
            return session;
        }

        private sealed class Session : FolderSessionBase {
            private readonly string container;
            private readonly string sas;
            private readonly string prefix;

            public Session(TransferTarget target, string container, string sas, string path) : base(target) {
                this.container = container;
                this.sas = sas;
                prefix = path.Replace('\\', '/').Trim('/');
            }

            // Ein Blob erscheint erst, wenn er vollständig hochgeladen ist.
            protected override bool SupportsTempName {
                get { return false; }
            }

            private string BlobUrl(string path, string extraQuery = "") {
                string full = prefix.Length == 0 ? path : prefix + "/" + path;
                string escaped = string.Join("/", full.Split('/').Select(Uri.EscapeDataString));
                return $"{container}/{escaped}?{extraQuery}{(extraQuery.Length > 0 ? "&" : string.Empty)}{sas}";
            }

            private static HttpRequestMessage Request(HttpMethod method, string url) {
                var request = new HttpRequestMessage(method, url);
                request.Headers.TryAddWithoutValidation("x-ms-version", ApiVersion);
                return request;
            }

            public async Task CheckContainerAsync(CancellationToken cancellationToken) {
                using (HttpRequestMessage request = Request(HttpMethod.Get, $"{container}?restype=container&comp=list&maxresults=1&{sas}"))
                using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                    if (response.StatusCode == HttpStatusCode.Forbidden && ErrorCode(response) == "AuthorizationPermissionMismatch") {
                        // Ein Token, das nur schreiben darf, kann den Container nicht auflisten.
                        Info = "Das SAS-Token darf den Container nicht auflisten; ob das Hochladen erlaubt ist, zeigt erst ein Lauf.";
                        return;
                    }
                    await ThrowUnlessSuccessAsync(response, "Azure-Container abfragen", cancellationToken).ConfigureAwait(false);
                    Info = "Container erreichbar";
                }
            }

            private static string ErrorCode(HttpResponseMessage response) {
                return response.Headers.TryGetValues("x-ms-error-code", out IEnumerable<string>? values) ? values.FirstOrDefault() ?? string.Empty : string.Empty;
            }

            // Azure meldet ein abgelaufenes oder falsches Token mit 403; Wiederholen hilft dann nicht.
            private static async Task ThrowUnlessSuccessAsync(HttpResponseMessage response, string action, CancellationToken cancellationToken) {
                if (response.IsSuccessStatusCode) {
                    return;
                }
                string code = ErrorCode(response);
                if (response.StatusCode == HttpStatusCode.Forbidden || response.StatusCode == HttpStatusCode.Unauthorized) {
                    throw new InvalidOperationException(
                        $"{action}: Azure lehnt das SAS-Token ab ({(code.Length > 0 ? code : ((int)response.StatusCode).ToString())}). Ist es abgelaufen oder fehlt ihm ein Recht?");
                }
                if (response.StatusCode == HttpStatusCode.NotFound && code == "ContainerNotFound") {
                    throw new InvalidOperationException($"{action}: Den Container gibt es nicht.");
                }
                await CloudHttp.ThrowUnlessSuccessAsync(response, action, cancellationToken).ConfigureAwait(false);
            }

            protected override async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) {
                return await HeadAsync(path, cancellationToken).ConfigureAwait(false) != null;
            }

            protected override async Task<long?> GetSizeAsync(string path, CancellationToken cancellationToken) {
                return await HeadAsync(path, cancellationToken).ConfigureAwait(false);
            }

            /// <returns>Die Größe des Blobs; <c>null</c>, wenn es ihn nicht gibt oder das Token nicht lesen darf.</returns>
            private async Task<long?> HeadAsync(string path, CancellationToken cancellationToken) {
                using (HttpRequestMessage request = Request(HttpMethod.Head, BlobUrl(path)))
                using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                    if (response.StatusCode == HttpStatusCode.NotFound || response.StatusCode == HttpStatusCode.Forbidden) {
                        return null;
                    }
                    await ThrowUnlessSuccessAsync(response, "Azure-Blob prüfen", cancellationToken).ConfigureAwait(false);
                    return response.Content.Headers.ContentLength ?? 0;
                }
            }

            // Azure kennt keine Ordner; der Schrägstrich im Namen genügt.
            protected override Task EnsureDirectoryAsync(string directory, CancellationToken cancellationToken) {
                return Task.CompletedTask;
            }

            protected override async Task PutAsync(string localPath, string path, CancellationToken cancellationToken) {
                string name = Path.GetFileName(localPath);
                using (var source = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true)) {
                    if (source.Length <= SingleRequestLimit) {
                        using (HttpRequestMessage request = Request(HttpMethod.Put, BlobUrl(path))) {
                            request.Headers.TryAddWithoutValidation("x-ms-blob-type", "BlockBlob");
                            request.Content = new StreamContent(source);
                            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                            using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                                await ThrowUnlessSuccessAsync(response, $"Azure-Upload von {name}", cancellationToken).ConfigureAwait(false);
                            }
                        }
                        return;
                    }

                    // Blöcke hochladen und am Ende zur Datei zusammensetzen. Alle Block-IDs müssen gleich lang sein.
                    var blockIds = new List<string>();
                    var buffer = new byte[BlockSize];
                    while (true) {
                        int read = await DropboxTransport.ReadFullAsync(source, buffer, cancellationToken).ConfigureAwait(false);
                        if (read == 0) {
                            break;
                        }
                        string blockId = Convert.ToBase64String(Encoding.ASCII.GetBytes(blockIds.Count.ToString("D6")));
                        using (HttpRequestMessage request = Request(HttpMethod.Put, BlobUrl(path, "comp=block&blockid=" + Uri.EscapeDataString(blockId)))) {
                            request.Content = new ByteArrayContent(buffer, 0, read);
                            using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                                await ThrowUnlessSuccessAsync(response, $"Azure-Upload von {name}", cancellationToken).ConfigureAwait(false);
                            }
                        }
                        blockIds.Add(blockId);
                    }

                    var list = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?><BlockList>");
                    foreach (string blockId in blockIds) {
                        list.Append("<Latest>").Append(blockId).Append("</Latest>");
                    }
                    list.Append("</BlockList>");
                    using (HttpRequestMessage request = Request(HttpMethod.Put, BlobUrl(path, "comp=blocklist"))) {
                        request.Content = new StringContent(list.ToString(), Encoding.UTF8, "application/xml");
                        request.Headers.TryAddWithoutValidation("x-ms-blob-content-type", "application/octet-stream");
                        using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                            await ThrowUnlessSuccessAsync(response, $"Azure-Upload von {name} abschließen", cancellationToken).ConfigureAwait(false);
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
