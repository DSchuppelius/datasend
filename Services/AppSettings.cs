namespace DataSend.Services {
    /// <summary>Verschlüsselung der Verbindung zum Postausgangsserver.</summary>
    public enum SmtpSecurity {
        /// <summary>STARTTLS, wenn der Server es anbietet; auf Port 465 direkt TLS.</summary>
        Auto,
        StartTls,
        /// <summary>TLS ab dem ersten Byte (meist Port 465).</summary>
        Ssl,
        None
    }

    /// <summary>Wie sich DataSend am Postausgangsserver ausweist.</summary>
    public enum SmtpAuthMode {
        Password,
        /// <summary>Microsoft 365 / Outlook.com: OAuth, Anmeldung per Gerätecode.</summary>
        Microsoft,
        /// <summary>Gmail / Google Workspace: OAuth, Anmeldung im Browser.</summary>
        Google
    }

    /// <summary>Einstellungen, die für alle Aufträge gelten.</summary>
    public class AppSettings {
        /// <summary>Unter diesem Schlüssel liegt die Anmeldung für den Postausgang im Tokenspeicher.</summary>
        public const string SmtpTokenId = "smtp";

        public SmtpAuthMode SmtpAuth { get; set; } = SmtpAuthMode.Password;

        /// <summary>OAuth: Anwendungs-ID (Microsoft) bzw. Client-ID (Google) der eigenen App-Registrierung.</summary>
        public string SmtpOAuthClientId { get; set; } = string.Empty;

        /// <summary>OAuth bei Google: Clientschlüssel, mit DPAPI verschlüsselt.</summary>
        public string SmtpOAuthSecretEncrypted { get; set; } = string.Empty;

        /// <summary>OAuth bei Microsoft: Mandant; leer = common.</summary>
        public string SmtpOAuthTenant { get; set; } = string.Empty;

        /// <summary>Sprache der Oberfläche: "System" (wie Windows; alles außer Deutsch ist Englisch), "de" oder "en".</summary>
        public string Language { get; set; } = "System";

        /// <summary>Beim Start der Oberfläche auf GitHub nach einer neueren Version sehen.</summary>
        public bool CheckForUpdates { get; set; } = true;

        /// <summary>
        /// Geplante Aufgaben und Hintergrund-Agent mit hinterlegtem Windows-Kennwort einrichten, damit
        /// sie auch laufen, wenn niemand angemeldet ist.
        /// </summary>
        public bool RunWithoutLogon { get; set; }

        public string SmtpHost { get; set; } = string.Empty;
        public int SmtpPort { get; set; } = 587;
        public SmtpSecurity SmtpSecurity { get; set; } = SmtpSecurity.StartTls;
        public string SmtpUser { get; set; } = string.Empty;

        /// <summary>Mit DPAPI an das Windows-Konto gebunden, siehe <see cref="SecureSettings"/>.</summary>
        public string SmtpPasswordEncrypted { get; set; } = string.Empty;

        public int SmtpTimeoutSeconds { get; set; } = 60;

        /// <summary>Nimmt auch selbst signierte oder abgelaufene Zertifikate an (interne Server).</summary>
        public bool AcceptInvalidCertificates { get; set; }

        public string FromAddress { get; set; } = string.Empty;
        public string FromName { get; set; } = string.Empty;

        /// <summary>Bekommt eine E-Mail, wenn ein Auftrag scheitert; leer = keine Fehlermail.</summary>
        public string ErrorNotifyAddress { get; set; } = string.Empty;

        /// <summary>"System", "Light" oder "Dark".</summary>
        public string ThemeOverride { get; set; } = "System";
        public bool VerboseLogging { get; set; }

        /// <summary>Zeigt nach einem fehlgeschlagenen Lauf aus der Aufgabenplanung eine Meldung.</summary>
        public bool NotifyOnError { get; set; } = true;

        public bool IsSmtpConfigured {
            get { return !string.IsNullOrWhiteSpace(SmtpHost) && !string.IsNullOrWhiteSpace(FromAddress); }
        }

        public AppSettings Clone() {
            return (AppSettings)MemberwiseClone();
        }
    }

    /// <summary>Lädt und speichert die <see cref="AppSettings"/> (settings.json).</summary>
    public static class AppSettingsStore {
        private static AppSettings? current;

        /// <summary>Die geladenen Einstellungen; beim ersten Zugriff von der Platte gelesen.</summary>
        public static AppSettings Current {
            get { return current ??= Load(); }
        }

        public static AppSettings Load() {
            try {
                return JsonStore.Read<AppSettings>(AppPaths.SettingsFile) ?? new AppSettings();
            } catch (Exception ex) {
                Logger.Error(ex, "AppSettingsStore.Load");
                return new AppSettings();
            }
        }

        public static bool Save(AppSettings settings) {
            try {
                JsonStore.Write(AppPaths.SettingsFile, settings);
                current = settings;
                return true;
            } catch (Exception ex) {
                Logger.Error(ex, "AppSettingsStore.Save");
                return false;
            }
        }

        /// <summary>Verwirft den Zwischenstand, damit der nächste Zugriff neu lädt.</summary>
        internal static void Reset() {
            current = null;
        }
    }
}
