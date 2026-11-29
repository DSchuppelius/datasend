using System.Text.Json;
using System.Text.Json.Serialization;

namespace DataSend.Services {
    /// <summary>
    /// Ablageorte der Anwendung. Die Umgebungsvariable <c>DATASEND_DATA_DIR</c> lenkt alles in einen
    /// anderen Ordner um, z. B. für Tests oder eine zweite, getrennte Konfiguration.
    /// </summary>
    public static class AppPaths {
        public const string DataDirVariable = "DATASEND_DATA_DIR";

        private static string? overrideDirectory = Environment.GetEnvironmentVariable(DataDirVariable);

        /// <summary>Aufträge, Einstellungen und Verlauf (%APPDATA%\DataSend).</summary>
        public static string DataDirectory {
            get {
                return !string.IsNullOrWhiteSpace(overrideDirectory)
                    ? overrideDirectory
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DataSend");
            }
        }

        /// <summary>True, wenn die Ablage umgelenkt ist (Tests, getrennte Konfiguration).</summary>
        public static bool IsOverridden {
            get { return !string.IsNullOrWhiteSpace(overrideDirectory); }
        }

        /// <summary>Lenkt die Ablage zur Laufzeit um; <c>null</c> stellt den Standard wieder her.</summary>
        internal static void OverrideDataDirectory(string? directory) {
            overrideDirectory = directory;
        }

        public static string JobsFile => Path.Combine(DataDirectory, "jobs.json");
        public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");
        public static string HistoryFile => Path.Combine(DataDirectory, "history.json");
        public static string StateFile => Path.Combine(DataDirectory, "state.json");
        public static string TokensFile => Path.Combine(DataDirectory, "tokens.json");
        public static string UploadsFile => Path.Combine(DataDirectory, "uploads.json");
    }

    /// <summary>
    /// Liest und schreibt die JSON-Dateien der Anwendung. Ein systemweiter Mutex verhindert, dass
    /// ein Lauf aus der Aufgabenplanung und das geöffnete Fenster sich gegenseitig überschreiben.
    /// </summary>
    internal static class JsonStore {
        // Über alle Sitzungen des Benutzers hinweg: Ein Lauf ohne Anmeldung arbeitet in einer anderen
        // Sitzung als die Oberfläche und muss trotzdem dieselbe Sperre sehen.
        private static readonly string MutexName = @"Global\DataSend.Store." + UserSid();

        private static string UserSid() {
            using (var identity = System.Security.Principal.WindowsIdentity.GetCurrent()) {
                return identity.User?.Value ?? Environment.UserName;
            }
        }

        internal static readonly JsonSerializerOptions Options = new JsonSerializerOptions {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };

        public static T? Read<T>(string path) where T : class {
            return Locked(() => {
                if (!File.Exists(path)) {
                    return null;
                }
                using (FileStream stream = File.OpenRead(path)) {
                    return JsonSerializer.Deserialize<T>(stream, Options);
                }
            });
        }

        public static void Write<T>(string path, T value) {
            Locked<object?>(() => {
                WriteUnlocked(path, value);
                return null;
            });
        }

        /// <summary>Liest, ändert und schreibt in einem Zug, ohne dass ein anderer Prozess dazwischenkommt.</summary>
        public static void Update<T>(string path, Func<T?, T> change) where T : class {
            Locked<object?>(() => {
                T? current = null;
                if (File.Exists(path)) {
                    try {
                        using (FileStream stream = File.OpenRead(path)) {
                            current = JsonSerializer.Deserialize<T>(stream, Options);
                        }
                    } catch (JsonException ex) {
                        Logger.Warn($"{Path.GetFileName(path)} ist beschädigt und wird neu angelegt: {ex.Message}", "JsonStore");
                    }
                }
                WriteUnlocked(path, change(current));
                return null;
            });
        }

        // Erst in eine Nachbardatei schreiben: Ein Abbruch mitten im Schreiben lässt die alte Datei heil.
        private static void WriteUnlocked<T>(string path, T value) {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + ".tmp";
            using (FileStream stream = File.Create(temp)) {
                JsonSerializer.Serialize(stream, value, Options);
            }
            File.Move(temp, path, overwrite: true);
        }

        private static T Locked<T>(Func<T> action) {
            using (var mutex = new Mutex(false, MutexName)) {
                bool owned = false;
                try {
                    try {
                        owned = mutex.WaitOne(TimeSpan.FromSeconds(10));
                    } catch (AbandonedMutexException) {
                        // Der vorige Besitzer ist abgestürzt; der Mutex gehört jetzt uns.
                        owned = true;
                    }
                    return action();
                } finally {
                    if (owned) {
                        mutex.ReleaseMutex();
                    }
                }
            }
        }
    }
}
