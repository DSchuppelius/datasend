using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DataSend.Models;
using DataSend.Services.Transfers;

namespace DataSend.Services {
    /// <summary>Eine neuere Version, die auf GitHub bereitsteht.</summary>
    /// <param name="InstallerUrl">Adresse des Installers im Release; leer, wenn das Release keinen hat.</param>
    /// <param name="InstallerSha256">Prüfsumme des Installers, wie GitHub sie nennt; leer, wenn es keine nennt.</param>
    public sealed record UpdateInfo(Version Version, string Url, string InstallerUrl = "", string InstallerSha256 = "", long InstallerSize = 0);

    /// <summary>
    /// Fragt GitHub nach dem neuesten Release. Übertragen wird dabei nichts außer der Anfrage
    /// selbst; abschalten lässt es sich in den Einstellungen.
    /// </summary>
    public static class UpdateChecker {
        internal static string LatestReleaseUrl { get; set; } = "https://api.github.com/repos/DSchuppelius/datasend/releases/latest";
        public const string ReleasesPage = "https://github.com/DSchuppelius/datasend/releases";

        public static Version CurrentVersion {
            get {
                Version version = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
                return new Version(version.Major, version.Minor, Math.Max(0, version.Build));
            }
        }

        /// <returns>Die neuere Version; <c>null</c>, wenn es keine gibt oder GitHub nicht erreichbar ist.</returns>
        public static async Task<UpdateInfo?> CheckAsync(Version current, CancellationToken cancellationToken) {
            try {
                using (var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseUrl)) {
                    // GitHub verlangt einen User-Agent; mehr als den Programmnamen verrät er nicht.
                    request.Headers.UserAgent.ParseAdd("DataSend");
                    request.Headers.Accept.ParseAdd("application/vnd.github+json");
                    using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, cancellationToken).ConfigureAwait(false)) {
                        if (!response.IsSuccessStatusCode) {
                            return null;
                        }
                        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                        using (JsonDocument json = JsonDocument.Parse(body)) {
                            Version? latest = ParseTag(TokenResponse.Text(json.RootElement, "tag_name"));
                            if (latest == null || latest <= current) {
                                return null;
                            }
                            string url = TokenResponse.Text(json.RootElement, "html_url");
                            // Geöffnet wird nur eine Adresse auf GitHub, was auch immer die Antwort behauptet.
                            var info = new UpdateInfo(latest, url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase) ? url : ReleasesPage);
                            return WithInstaller(info, json.RootElement);
                        }
                    }
                }
            } catch (Exception ex) when (ex is HttpRequestException || ex is JsonException || ex is IOException || ex is OperationCanceledException) {
                Logger.Info($"Keine Auskunft über Updates: {ex.Message}", "UpdateChecker");
                return null;
            }
        }

        /// <summary>Unter dieser Adresse müssen die Dateien eines Releases liegen; alles andere wird nicht geladen.</summary>
        internal static string DownloadPrefix { get; set; } = "https://github.com/DSchuppelius/datasend/releases/download/";

        // Sucht im Release den Installer "DataSend-Setup-<Version>.exe".
        private static UpdateInfo WithInstaller(UpdateInfo info, JsonElement release) {
            if (!release.TryGetProperty("assets", out JsonElement assets) || assets.ValueKind != JsonValueKind.Array) {
                return info;
            }
            foreach (JsonElement asset in assets.EnumerateArray()) {
                string name = TokenResponse.Text(asset, "name");
                string url = TokenResponse.Text(asset, "browser_download_url");
                if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"^DataSend-Setup-[0-9.]+\.exe$")
                    || !url.StartsWith(DownloadPrefix, StringComparison.OrdinalIgnoreCase)) {
                    continue;
                }
                string digest = TokenResponse.Text(asset, "digest");
                long size = asset.TryGetProperty("size", out JsonElement sizeElement) && sizeElement.TryGetInt64(out long value) ? value : 0;
                return info with {
                    InstallerUrl = url,
                    InstallerSha256 = digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest.Substring(7) : string.Empty,
                    InstallerSize = size
                };
            }
            return info;
        }

        /// <summary>Liest "v1.2.3" oder "1.2.3"; alles andere ist keine Version.</summary>
        internal static Version? ParseTag(string tag) {
            string text = tag.Trim().TrimStart('v', 'V');
            return Version.TryParse(text, out Version? version) && version.Build >= 0 ? new Version(version.Major, version.Minor, version.Build) : null;
        }
    }

    /// <summary>
    /// Komplettsicherung für den Umzug auf einen anderen Rechner oder ein anderes Windows-Konto:
    /// Aufträge, Einstellungen, Anmeldungen und der Stand "schon gesendet". Passwörter sind sonst an
    /// das Windows-Konto gebunden; in der Sicherung schützt sie stattdessen ein Kennwort, das der
    /// Benutzer wählt (AES-256-GCM, Schlüssel per PBKDF2).
    /// </summary>
    public static class BackupService {
        private const int Iterations = 600000;
        private const string Format = "DataSend-Sicherung";

        private sealed class Envelope {
            public string Format { get; set; } = string.Empty;
            public int Version { get; set; } = 1;
            public DateTime Created { get; set; }
            public string Salt { get; set; } = string.Empty;
            public string Nonce { get; set; } = string.Empty;
            public string Tag { get; set; } = string.Empty;
            public string Data { get; set; } = string.Empty;
        }

        private sealed class Payload {
            public List<SendJob> Jobs { get; set; } = new List<SendJob>();
            public AppSettings Settings { get; set; } = new AppSettings();
            public Dictionary<string, string> Tokens { get; set; } = new Dictionary<string, string>();
            public Dictionary<string, JobState> State { get; set; } = new Dictionary<string, JobState>();
        }

        public static void Create(string path, string passphrase) {
            if (string.IsNullOrEmpty(passphrase)) {
                throw new InvalidOperationException("Die Sicherung braucht ein Kennwort – sie enthält alle Passwörter.");
            }
            var payload = new Payload {
                Jobs = JobStore.LoadAll().Select(j => j.Clone()).ToList(),
                Settings = AppSettingsStore.Load().Clone(),
                State = JsonStore.Read<Dictionary<string, JobState>>(AppPaths.StateFile) ?? new Dictionary<string, JobState>()
            };
            // Innerhalb der Sicherung stehen die Geheimnisse im Klartext; DPAPI-Werte wären anderswo wertlos.
            Recode(payload, SecureSettings.Decrypt);
            var tokenIds = payload.Jobs.SelectMany(j => j.AllTargets()).Select(t => t.TokenId).Where(id => id.Length > 0).Append(AppSettings.SmtpTokenId);
            foreach (string id in tokenIds.Distinct()) {
                string token = TokenStore.Get(id);
                if (token.Length > 0) {
                    payload.Tokens[id] = token;
                }
            }

            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(payload, JsonStore.Options);
            byte[] salt = RandomNumberGenerator.GetBytes(16);
            byte[] nonce = RandomNumberGenerator.GetBytes(12);
            byte[] cipher = new byte[plain.Length];
            byte[] tag = new byte[16];
            using (var aes = new AesGcm(DeriveKey(passphrase, salt), 16)) {
                aes.Encrypt(nonce, plain, cipher, tag);
            }
            CryptographicOperations.ZeroMemory(plain);

            var envelope = new Envelope {
                Format = Format,
                Created = DateTime.Now,
                Salt = Convert.ToBase64String(salt),
                Nonce = Convert.ToBase64String(nonce),
                Tag = Convert.ToBase64String(tag),
                Data = Convert.ToBase64String(cipher)
            };
            File.WriteAllText(path, JsonSerializer.Serialize(envelope, JsonStore.Options), Encoding.UTF8);
        }

        /// <summary>
        /// Spielt eine Sicherung ein: Einstellungen und Anmeldungen werden ersetzt, Aufträge mit
        /// derselben ID überschrieben, alle anderen bleiben.
        /// </summary>
        /// <returns>Die eingespielten Aufträge – der Aufrufer richtet für sie Aufgabenplanung und Agent ein.</returns>
        public static List<SendJob> Restore(string path, string passphrase) {
            Envelope? envelope;
            try {
                envelope = JsonSerializer.Deserialize<Envelope>(File.ReadAllText(path, Encoding.UTF8), JsonStore.Options);
            } catch (JsonException) {
                envelope = null;
            }
            if (envelope == null || envelope.Format != Format) {
                throw new InvalidOperationException("Die Datei ist keine Sicherung von DataSend.");
            }

            Payload? payload;
            try {
                byte[] cipher = Convert.FromBase64String(envelope.Data);
                byte[] plain = new byte[cipher.Length];
                using (var aes = new AesGcm(DeriveKey(passphrase, Convert.FromBase64String(envelope.Salt)), 16)) {
                    aes.Decrypt(Convert.FromBase64String(envelope.Nonce), cipher, Convert.FromBase64String(envelope.Tag), plain);
                }
                payload = JsonSerializer.Deserialize<Payload>(plain, JsonStore.Options);
                CryptographicOperations.ZeroMemory(plain);
            } catch (Exception ex) when (ex is CryptographicException || ex is FormatException || ex is JsonException) {
                throw new InvalidOperationException("Die Sicherung lässt sich nicht öffnen. Stimmt das Kennwort?", ex);
            }
            if (payload == null) {
                throw new InvalidOperationException("Die Sicherung ist leer.");
            }

            Recode(payload, SecureSettings.Encrypt);
            // Ob Aufgaben ohne Anmeldung laufen, hängt am Windows-Kennwort dieses Kontos; das stellt der Benutzer hier neu ein.
            payload.Settings.RunWithoutLogon = false;
            if (!AppSettingsStore.Save(payload.Settings)) {
                throw new IOException("Die Einstellungen konnten nicht gespeichert werden.");
            }
            foreach (var token in payload.Tokens) {
                TokenStore.Set(token.Key, token.Value);
            }
            foreach (SendJob job in payload.Jobs) {
                JobStore.Save(job);
            }
            if (payload.State.Count > 0) {
                JsonStore.Update<Dictionary<string, JobState>>(AppPaths.StateFile, all => {
                    all ??= new Dictionary<string, JobState>();
                    foreach (var state in payload.State) {
                        all[state.Key] = state.Value;
                    }
                    return all;
                });
            }
            return payload.Jobs;
        }

        private static void Recode(Payload payload, Func<string, string> convert) {
            payload.Settings.SmtpPasswordEncrypted = convert(payload.Settings.SmtpPasswordEncrypted);
            payload.Settings.SmtpOAuthSecretEncrypted = convert(payload.Settings.SmtpOAuthSecretEncrypted);
            foreach (SendJob job in payload.Jobs) {
                job.ZipPasswordEncrypted = convert(job.ZipPasswordEncrypted);
                job.Target.PasswordEncrypted = convert(job.Target.PasswordEncrypted);
                foreach (TransferTarget target in job.ExtraTargets) {
                    target.PasswordEncrypted = convert(target.PasswordEncrypted);
                }
            }
        }

        private static byte[] DeriveKey(string passphrase, byte[] salt) {
            return Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passphrase), salt, Iterations, HashAlgorithmName.SHA256, 32);
        }
    }
}
