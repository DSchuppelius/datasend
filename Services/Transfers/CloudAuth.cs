using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DataSend.Services.Transfers {
    /// <summary>
    /// Adressen der Cloud-Dienste. Tests lenken sie auf einen Server auf localhost um.
    /// </summary>
    internal static class CloudEndpoints {
        public static string DropboxAuthorize { get; set; } = "https://www.dropbox.com/oauth2/authorize";
        public static string DropboxApi { get; set; } = "https://api.dropboxapi.com";
        public static string DropboxContent { get; set; } = "https://content.dropboxapi.com";
        public static string MicrosoftLogin { get; set; } = "https://login.microsoftonline.com";
        public static string Graph { get; set; } = "https://graph.microsoft.com/v1.0";
        public static string GoogleAuthorize { get; set; } = "https://accounts.google.com/o/oauth2/v2/auth";
        public static string GoogleToken { get; set; } = "https://oauth2.googleapis.com/token";
        public static string GoogleDrive { get; set; } = "https://www.googleapis.com/drive/v3";
        public static string GoogleUpload { get; set; } = "https://www.googleapis.com/upload/drive/v3";

        public static void Reset() {
            GoogleAuthorize = "https://accounts.google.com/o/oauth2/v2/auth";
            GoogleToken = "https://oauth2.googleapis.com/token";
            GoogleDrive = "https://www.googleapis.com/drive/v3";
            GoogleUpload = "https://www.googleapis.com/upload/drive/v3";
            DropboxAuthorize = "https://www.dropbox.com/oauth2/authorize";
            DropboxApi = "https://api.dropboxapi.com";
            DropboxContent = "https://content.dropboxapi.com";
            MicrosoftLogin = "https://login.microsoftonline.com";
            Graph = "https://graph.microsoft.com/v1.0";
        }
    }

    /// <summary>Gemeinsamer HTTP-Client der Cloud-Dienste.</summary>
    internal static class CloudHttp {
        // Ein Client für alle: Verbindungen werden wiederverwendet. Große Dateien dürfen lange laufen.
        public static readonly HttpClient Client = new HttpClient(new SocketsHttpHandler {
            ConnectTimeout = TimeSpan.FromSeconds(30),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        }) { Timeout = TimeSpan.FromHours(4) };

        /// <summary>Liest die Antwort als Text; für Fehlermeldungen auf 300 Zeichen gekürzt.</summary>
        public static async Task<string> ReadBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken) {
            try {
                return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            } catch (Exception ex) when (ex is IOException || ex is HttpRequestException) {
                return string.Empty;
            }
        }

        /// <summary>Liest eine Zahl aus der obersten Ebene einer JSON-Antwort; <c>null</c>, wenn sie fehlt.</summary>
        public static long? Number(string json, string name) {
            try {
                using (JsonDocument document = JsonDocument.Parse(json)) {
                    return document.RootElement.ValueKind == JsonValueKind.Object
                        && document.RootElement.TryGetProperty(name, out JsonElement value)
                        && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number) ? number : null;
                }
            } catch (JsonException) {
                return null;
            }
        }

        /// <summary>Macht aus einer Fehlantwort eine Ausnahme, die der Lauf richtig einordnet.</summary>
        public static async Task ThrowUnlessSuccessAsync(HttpResponseMessage response, string action, CancellationToken cancellationToken) {
            if (response.IsSuccessStatusCode) {
                return;
            }
            string body = await ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
            string detail = body.Length > 300 ? body.Substring(0, 300) + "…" : body;

            if (response.StatusCode == HttpStatusCode.Unauthorized) {
                // Das Zugriffstoken ist abgelaufen; ein neuer Versuch holt ein frisches.
                throw new IOException($"{action}: Die Anmeldung ist abgelaufen.");
            }
            throw new HttpRequestException($"{action}: {(int)response.StatusCode} {response.ReasonPhrase}{(detail.Trim().Length > 0 ? " – " + detail.Trim() : string.Empty)}",
                null, response.StatusCode);
        }
    }

    /// <summary>
    /// Bewahrt die Anmeldungen bei Dropbox, OneDrive und Google Drive auf (tokens.json), mit DPAPI an das
    /// Windows-Konto gebunden. Getrennt von den Aufträgen, weil Microsoft das Token bei jeder
    /// Benutzung erneuert und ein Lauf im Hintergrund es dann zurückschreiben muss.
    /// </summary>
    public static class TokenStore {
        public static string Get(string tokenId) {
            if (string.IsNullOrEmpty(tokenId)) {
                return string.Empty;
            }
            try {
                var all = JsonStore.Read<Dictionary<string, string>>(AppPaths.TokensFile);
                return all != null && all.TryGetValue(tokenId, out string? encrypted) ? SecureSettings.Decrypt(encrypted) : string.Empty;
            } catch (Exception ex) {
                Logger.Error(ex, "TokenStore.Get");
                return string.Empty;
            }
        }

        public static bool Has(string tokenId) {
            return Get(tokenId).Length > 0;
        }

        public static void Set(string tokenId, string refreshToken) {
            JsonStore.Update<Dictionary<string, string>>(AppPaths.TokensFile, all => {
                all ??= new Dictionary<string, string>();
                all[tokenId] = SecureSettings.Encrypt(refreshToken);
                return all;
            });
        }

        public static void Remove(string tokenId) {
            if (string.IsNullOrEmpty(tokenId)) {
                return;
            }
            try {
                JsonStore.Update<Dictionary<string, string>>(AppPaths.TokensFile, all => {
                    all ??= new Dictionary<string, string>();
                    all.Remove(tokenId);
                    return all;
                });
            } catch (Exception ex) {
                Logger.Error(ex, "TokenStore.Remove");
            }
        }
    }

    /// <summary>Antwort eines OAuth-Token-Endpunkts.</summary>
    internal sealed class TokenResponse {
        public string AccessToken = string.Empty;
        public string RefreshToken = string.Empty;
        public string Error = string.Empty;
        public string ErrorDescription = string.Empty;

        public static async Task<TokenResponse> PostAsync(string url, Dictionary<string, string> form, CancellationToken cancellationToken) {
            using (var content = new FormUrlEncodedContent(form))
            using (HttpResponseMessage response = await CloudHttp.Client.PostAsync(url, content, cancellationToken).ConfigureAwait(false)) {
                string body = await CloudHttp.ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
                var result = new TokenResponse();
                try {
                    using (JsonDocument json = JsonDocument.Parse(body)) {
                        result.AccessToken = Text(json.RootElement, "access_token");
                        result.RefreshToken = Text(json.RootElement, "refresh_token");
                        result.Error = Text(json.RootElement, "error");
                        result.ErrorDescription = Text(json.RootElement, "error_description");
                    }
                } catch (JsonException) {
                    result.Error = $"{(int)response.StatusCode} {response.ReasonPhrase}";
                }
                if (!response.IsSuccessStatusCode && result.Error.Length == 0) {
                    result.Error = $"{(int)response.StatusCode} {response.ReasonPhrase}";
                }
                return result;
            }
        }

        public static string Text(JsonElement element, string name) {
            return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;
        }

        /// <summary>Erste Zeile der Fehlerbeschreibung; Microsoft hängt Korrelations-IDs in weiteren Zeilen an.</summary>
        public string Reason {
            get {
                string text = ErrorDescription.Length > 0 ? ErrorDescription : Error;
                int lineBreak = text.IndexOfAny(new[] { '\r', '\n' });
                return lineBreak > 0 ? text.Substring(0, lineBreak) : text;
            }
        }
    }

    /// <summary>
    /// Anmeldung bei Dropbox: OAuth mit PKCE und ohne Umleitungsadresse. Der Benutzer bestätigt im
    /// Browser und fügt den angezeigten Code hier ein. Ein App-Geheimnis braucht es so nicht.
    /// </summary>
    public static class DropboxAuth {
        /// <summary>Liefert die Adresse für den Browser und den Prüfwert, der zum Einlösen des Codes gehört.</summary>
        public static (string Url, string Verifier) BeginAuthorization(string appKey) {
            string verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
            string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            string url = $"{CloudEndpoints.DropboxAuthorize}?client_id={Uri.EscapeDataString(appKey)}&response_type=code" +
                         $"&code_challenge={challenge}&code_challenge_method=S256&token_access_type=offline";
            return (url, verifier);
        }

        /// <summary>Löst den Code aus dem Browser gegen ein dauerhaftes Aktualisierungstoken ein.</summary>
        public static async Task<string> ExchangeCodeAsync(string appKey, string code, string verifier, CancellationToken cancellationToken) {
            TokenResponse response = await TokenResponse.PostAsync(CloudEndpoints.DropboxApi + "/oauth2/token", new Dictionary<string, string> {
                ["code"] = code.Trim(),
                ["grant_type"] = "authorization_code",
                ["code_verifier"] = verifier,
                ["client_id"] = appKey
            }, cancellationToken).ConfigureAwait(false);

            if (response.RefreshToken.Length == 0) {
                throw new InvalidOperationException($"Dropbox hat die Anmeldung nicht angenommen: {response.Reason}");
            }
            return response.RefreshToken;
        }

        public static async Task<string> GetAccessTokenAsync(string appKey, string refreshToken, CancellationToken cancellationToken) {
            if (refreshToken.Length == 0) {
                throw new InvalidOperationException("Bei Dropbox ist noch niemand angemeldet. Bitte im Auftrag unter „Ziel“ anmelden.");
            }
            TokenResponse response = await TokenResponse.PostAsync(CloudEndpoints.DropboxApi + "/oauth2/token", new Dictionary<string, string> {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refreshToken,
                ["client_id"] = appKey
            }, cancellationToken).ConfigureAwait(false);

            if (response.AccessToken.Length == 0) {
                throw new InvalidOperationException($"Die Anmeldung bei Dropbox gilt nicht mehr ({response.Reason}). Bitte im Auftrag unter „Ziel“ neu anmelden.");
            }
            return response.AccessToken;
        }

        internal static string Base64Url(byte[] data) {
            return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }
    }

    /// <summary>
    /// Anmeldung bei Google: OAuth mit PKCE für Desktop-Apps. Google schickt den Browser nach der
    /// Zustimmung an eine Adresse auf diesem Rechner (127.0.0.1); dort wartet DataSend für die
    /// Dauer der Anmeldung auf den Code.
    /// </summary>
    public static class GoogleAuth {
        /// <summary>
        /// Voller Zugriff auf die Ablage. Der engere Bereich drive.file sähe nur Ordner, die
        /// DataSend selbst angelegt hat – vorhandene oder geteilte Zielordner blieben unsichtbar.
        /// </summary>
        public const string Scope = "https://www.googleapis.com/auth/drive";

        /// <summary>Senden über Gmail per SMTP; einen engeren Bereich bietet Google dafür nicht an.</summary>
        public const string MailScope = "https://mail.google.com/";

        /// <param name="openBrowser">Bekommt die Adresse der Google-Anmeldung; wird sofort gerufen, vor dem ersten Warten.</param>
        /// <returns>Das dauerhafte Aktualisierungstoken.</returns>
        public static async Task<string> SignInAsync(string clientId, string clientSecret, Action<string> openBrowser, CancellationToken cancellationToken,
            string scope = Scope) {
            string verifier = DropboxAuth.Base64Url(RandomNumberGenerator.GetBytes(32));
            string challenge = DropboxAuth.Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            string state = DropboxAuth.Base64Url(RandomNumberGenerator.GetBytes(16));

            int port;
            using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0)) {
                probe.Start();
                port = ((IPEndPoint)probe.LocalEndpoint).Port;
            }
            string redirectUri = $"http://127.0.0.1:{port}";

            using (var listener = new HttpListener()) {
                listener.Prefixes.Add(redirectUri + "/");
                listener.Start();

                // prompt=consent: Ohne erneute Zustimmung gäbe Google bei einer zweiten Anmeldung kein Aktualisierungstoken mehr aus.
                openBrowser($"{CloudEndpoints.GoogleAuthorize}?client_id={Uri.EscapeDataString(clientId)}" +
                            $"&redirect_uri={Uri.EscapeDataString(redirectUri)}&response_type=code&scope={Uri.EscapeDataString(scope)}" +
                            $"&code_challenge={challenge}&code_challenge_method=S256&state={state}&access_type=offline&prompt=consent");

                string code = await WaitForCodeAsync(listener, state, cancellationToken).ConfigureAwait(false);

                var form = new Dictionary<string, string> {
                    ["code"] = code,
                    ["client_id"] = clientId,
                    ["redirect_uri"] = redirectUri,
                    ["grant_type"] = "authorization_code",
                    ["code_verifier"] = verifier
                };
                AddSecret(form, clientSecret);
                TokenResponse response = await TokenResponse.PostAsync(CloudEndpoints.GoogleToken, form, cancellationToken).ConfigureAwait(false);
                if (response.RefreshToken.Length == 0) {
                    throw new InvalidOperationException(response.AccessToken.Length > 0
                        ? "Google hat kein dauerhaftes Token ausgestellt."
                        : $"Google hat die Anmeldung nicht angenommen: {response.Reason}");
                }
                return response.RefreshToken;
            }
        }

        // Der Browser fragt nebenbei auch nach /favicon.ico; nur die Anfrage mit unserem Prüfwert zählt.
        private static async Task<string> WaitForCodeAsync(HttpListener listener, string state, CancellationToken cancellationToken) {
            while (true) {
                HttpListenerContext context = await listener.GetContextAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
                System.Collections.Specialized.NameValueCollection query = context.Request.QueryString;
                string code = query["code"] ?? string.Empty;
                string error = query["error"] ?? string.Empty;
                bool ours = query["state"] == state && (code.Length > 0 || error.Length > 0);

                string text = !ours ? "Diese Adresse gehört zur Anmeldung von DataSend."
                    : error.Length > 0 ? "Die Anmeldung wurde nicht abgeschlossen. Sie können dieses Fenster schließen."
                    : "Die Anmeldung ist abgeschlossen. Sie können dieses Fenster schließen und zu DataSend zurückkehren.";
                byte[] page = Encoding.UTF8.GetBytes(
                    $"<!doctype html><html lang=\"de\"><head><meta charset=\"utf-8\"><title>DataSend</title></head>" +
                    $"<body style=\"font-family:Segoe UI,sans-serif;margin:3em\"><h2>DataSend</h2><p>{L.T(text)}</p></body></html>");
                try {
                    context.Response.StatusCode = ours ? 200 : 404;
                    context.Response.ContentType = "text/html; charset=utf-8";
                    await context.Response.OutputStream.WriteAsync(page, cancellationToken).ConfigureAwait(false);
                    context.Response.Close();
                } catch (Exception ex) when (ex is HttpListenerException || ex is IOException) {
                    // Der Browser hat die Verbindung schon geschlossen; der Code ist trotzdem angekommen.
                }

                if (!ours) {
                    continue;
                }
                if (error.Length > 0) {
                    throw new InvalidOperationException(error == "access_denied"
                        ? "Die Anmeldung wurde im Browser abgelehnt."
                        : $"Google hat die Anmeldung abgelehnt: {error}");
                }
                return code;
            }
        }

        /// <param name="service">Wofür die Anmeldung gilt, für die Fehlermeldung.</param>
        /// <param name="where">Wo der Benutzer sich neu anmeldet, für die Fehlermeldung.</param>
        public static async Task<string> GetAccessTokenAsync(string clientId, string clientSecret, string refreshToken, CancellationToken cancellationToken,
            string service = "Google Drive", string where = "im Auftrag unter „Ziel“") {
            if (refreshToken.Length == 0) {
                throw new InvalidOperationException($"Bei {service} ist noch niemand angemeldet. Bitte {where} anmelden.");
            }
            var form = new Dictionary<string, string> {
                ["grant_type"] = "refresh_token",
                ["client_id"] = clientId,
                ["refresh_token"] = refreshToken
            };
            AddSecret(form, clientSecret);
            TokenResponse response = await TokenResponse.PostAsync(CloudEndpoints.GoogleToken, form, cancellationToken).ConfigureAwait(false);
            if (response.AccessToken.Length == 0) {
                throw new InvalidOperationException($"Die Anmeldung bei {service} gilt nicht mehr ({response.Reason}). Bitte {where} neu anmelden.");
            }
            return response.AccessToken;
        }

        // Bei Desktop-Apps ist das "Geheimnis" kein echtes; Google verlangt es je nach Client trotzdem.
        private static void AddSecret(Dictionary<string, string> form, string clientSecret) {
            if (!string.IsNullOrWhiteSpace(clientSecret)) {
                form["client_secret"] = clientSecret.Trim();
            }
        }
    }

    /// <summary>Was der Benutzer für die Anmeldung per Gerätecode braucht.</summary>
    public sealed record DeviceCodeInfo(string DeviceCode, string UserCode, string VerificationUri, int IntervalSeconds, int ExpiresInSeconds);

    /// <summary>
    /// Anmeldung bei Microsoft per Gerätecode: Der Benutzer gibt im Browser einen kurzen Code ein;
    /// die Anwendung fragt so lange nach, bis er fertig ist. Braucht keine Umleitungsadresse und
    /// kein Geheimnis, aber eine App-Registrierung mit erlaubten öffentlichen Clientflows.
    /// </summary>
    public static class MicrosoftAuth {
        /// <param name="allDrives">Auch Laufwerke anderer (SharePoint-Bibliotheken), nicht nur das eigene OneDrive.</param>
        public static string Scope(bool allDrives) {
            return (allDrives ? "Files.ReadWrite.All" : "Files.ReadWrite") + " offline_access";
        }

        public static string Tenant(string? tenant) {
            return string.IsNullOrWhiteSpace(tenant) ? "common" : tenant.Trim();
        }

        /// <summary>Senden über den Postausgang von Microsoft 365 und Outlook.com.</summary>
        public const string MailScope = "https://outlook.office.com/SMTP.Send offline_access";

        public static Task<DeviceCodeInfo> StartDeviceCodeAsync(string tenant, string clientId, bool allDrives, CancellationToken cancellationToken) {
            return StartDeviceCodeAsync(tenant, clientId, Scope(allDrives), cancellationToken);
        }

        public static async Task<DeviceCodeInfo> StartDeviceCodeAsync(string tenant, string clientId, string scope, CancellationToken cancellationToken) {
            string url = $"{CloudEndpoints.MicrosoftLogin}/{Uri.EscapeDataString(Tenant(tenant))}/oauth2/v2.0/devicecode";
            using (var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["client_id"] = clientId, ["scope"] = scope }))
            using (HttpResponseMessage response = await CloudHttp.Client.PostAsync(url, content, cancellationToken).ConfigureAwait(false)) {
                string body = await CloudHttp.ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
                try {
                    using (JsonDocument json = JsonDocument.Parse(body)) {
                        JsonElement root = json.RootElement;
                        string deviceCode = TokenResponse.Text(root, "device_code");
                        if (deviceCode.Length == 0) {
                            string reason = TokenResponse.Text(root, "error_description");
                            int lineBreak = reason.IndexOfAny(new[] { '\r', '\n' });
                            throw new InvalidOperationException(
                                $"Microsoft hat die Anmeldung nicht begonnen: {(lineBreak > 0 ? reason.Substring(0, lineBreak) : reason)}");
                        }
                        return new DeviceCodeInfo(
                            deviceCode,
                            TokenResponse.Text(root, "user_code"),
                            TokenResponse.Text(root, "verification_uri"),
                            root.TryGetProperty("interval", out JsonElement interval) && interval.TryGetInt32(out int seconds) ? seconds : 5,
                            root.TryGetProperty("expires_in", out JsonElement expires) && expires.TryGetInt32(out int lifetime) ? lifetime : 900);
                    }
                } catch (JsonException) {
                    throw new InvalidOperationException($"Microsoft hat die Anmeldung nicht begonnen: {(int)response.StatusCode} {response.ReasonPhrase}");
                }
            }
        }

        /// <summary>Fragt nach, bis der Benutzer im Browser fertig ist, und liefert das Aktualisierungstoken.</summary>
        public static async Task<string> WaitForSignInAsync(string tenant, string clientId, DeviceCodeInfo code, CancellationToken cancellationToken) {
            string url = $"{CloudEndpoints.MicrosoftLogin}/{Uri.EscapeDataString(Tenant(tenant))}/oauth2/v2.0/token";
            int interval = Math.Max(1, code.IntervalSeconds);
            DateTime deadline = DateTime.UtcNow.AddSeconds(code.ExpiresInSeconds);

            while (DateTime.UtcNow < deadline) {
                TokenResponse response = await TokenResponse.PostAsync(url, new Dictionary<string, string> {
                    ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                    ["client_id"] = clientId,
                    ["device_code"] = code.DeviceCode
                }, cancellationToken).ConfigureAwait(false);

                if (response.RefreshToken.Length > 0) {
                    return response.RefreshToken;
                }
                switch (response.Error) {
                    case "authorization_pending":
                        break;
                    case "slow_down":
                        interval += 5;
                        break;
                    case "authorization_declined":
                        throw new InvalidOperationException("Die Anmeldung wurde im Browser abgelehnt.");
                    case "expired_token":
                        throw new InvalidOperationException("Der Code ist abgelaufen. Bitte die Anmeldung neu beginnen.");
                    default:
                        throw new InvalidOperationException(response.AccessToken.Length > 0
                            ? "Microsoft hat kein dauerhaftes Token ausgestellt (offline_access fehlt in der App-Registrierung)."
                            : $"Die Anmeldung bei Microsoft ist fehlgeschlagen: {response.Reason}");
                }
                await Task.Delay(TimeSpan.FromSeconds(interval), cancellationToken).ConfigureAwait(false);
            }
            throw new InvalidOperationException("Der Code ist abgelaufen. Bitte die Anmeldung neu beginnen.");
        }

        /// <summary>
        /// Holt ein Zugriffstoken. Microsoft gibt dabei meist ein neues Aktualisierungstoken aus,
        /// das das alte ersetzt; es wird unter <paramref name="tokenId"/> zurückgeschrieben.
        /// </summary>
        /// <param name="scope">Für welchen Dienst das Zugriffstoken gelten soll; leer = wie bei der Anmeldung.</param>
        public static async Task<string> GetAccessTokenAsync(string tenant, string clientId, string tokenId, CancellationToken cancellationToken,
            string scope = "", string service = "OneDrive", string where = "im Auftrag unter „Ziel“") {
            string refreshToken = TokenStore.Get(tokenId);
            if (refreshToken.Length == 0) {
                throw new InvalidOperationException($"Bei {service} ist noch niemand angemeldet. Bitte {where} anmelden.");
            }

            string url = $"{CloudEndpoints.MicrosoftLogin}/{Uri.EscapeDataString(Tenant(tenant))}/oauth2/v2.0/token";
            var form = new Dictionary<string, string> {
                ["grant_type"] = "refresh_token",
                ["client_id"] = clientId,
                ["refresh_token"] = refreshToken
            };
            if (scope.Length > 0) {
                form["scope"] = scope;
            }
            TokenResponse response = await TokenResponse.PostAsync(url, form, cancellationToken).ConfigureAwait(false);

            if (response.AccessToken.Length == 0) {
                throw new InvalidOperationException($"Die Anmeldung bei {service} gilt nicht mehr ({response.Reason}). Bitte {where} neu anmelden.");
            }
            if (response.RefreshToken.Length > 0 && response.RefreshToken != refreshToken) {
                TokenStore.Set(tokenId, response.RefreshToken);
            }
            return response.AccessToken;
        }
    }
}
