using System.IO.Enumeration;
using System.Text.RegularExpressions;
using DataSend.Models;

namespace DataSend.Services {
    /// <summary>Eine zum Versand ausgewählte Datei.</summary>
    public sealed class CollectedFile {
        public CollectedFile(string path, long size, DateTime lastWriteUtc, string? relativePath = null) {
            Path = path;
            Name = System.IO.Path.GetFileName(path);
            Size = size;
            LastWriteUtc = lastWriteUtc;
            RelativePath = string.IsNullOrEmpty(relativePath) ? Name : relativePath;
        }

        public string Path { get; }
        public string Name { get; }

        /// <summary>
        /// Pfad relativ zum Quellordner, über den die Datei gefunden wurde (mit Rückstrichen);
        /// bei einzeln angegebenen Dateien nur der Name.
        /// </summary>
        public string RelativePath { get; }
        public long Size { get; }
        public DateTime LastWriteUtc { get; }

        /// <summary>Erkennt, ob dieselbe Datei in diesem Stand schon einmal gesendet wurde.</summary>
        public string Fingerprint {
            get { return $"{LastWriteUtc.Ticks}|{Size}"; }
        }

        private string? contentHash;

        /// <summary>
        /// SHA-256 des Inhalts, beim ersten Zugriff berechnet; leer, wenn die Datei nicht lesbar ist.
        /// Erkennt eine schon gesendete Datei auch unter neuem Namen.
        /// </summary>
        public string ContentHash {
            get {
                if (contentHash == null) {
                    try {
                        using (var stream = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
                            contentHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
                        }
                    } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
                        contentHash = string.Empty;
                    }
                }
                return contentHash;
            }
        }
    }

    public sealed class CollectResult {
        public List<CollectedFile> Files { get; } = new List<CollectedFile>();

        /// <summary>Hinweise zu fehlenden Quellen und ausgelassenen Dateien.</summary>
        public List<string> Warnings { get; } = new List<string>();
    }

    /// <summary>
    /// Ermittelt aus den Quellen eines Auftrags die Dateien, die jetzt zu senden sind, und wendet
    /// dabei alle Filter des Auftrags an.
    /// </summary>
    public static class FileCollector {
        public static CollectResult Collect(SendJob job, JobState state, DateTime now) {
            var result = new CollectResult();
            var found = new Dictionary<string, FoundFile>(StringComparer.OrdinalIgnoreCase);

            foreach (string raw in job.Sources) {
                if (string.IsNullOrWhiteSpace(raw)) {
                    continue;
                }
                string source = PlaceholderFormatter.ExpandPath(raw.Trim().Trim('"'), now, job.Name);
                try {
                    int before = found.Count;
                    bool exists = AddSource(source, job.IncludeSubfolders, found);
                    if (!exists) {
                        result.Warnings.Add($"Quelle nicht gefunden: {source}");
                    } else if (found.Count == before && Logger.MinimumLevel == LogLevel.Info) {
                        Logger.Info($"Quelle ohne Dateien: {source}", "FileCollector");
                    }
                } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException) {
                    result.Warnings.Add($"Quelle nicht lesbar: {source} ({ex.Message})");
                }
            }

            string[] excludes = SplitPatterns(job.ExcludePatterns);
            Regex? nameRegex = CompileNameRegex(job.NameRegex);
            Regex? excludeRegex = CompileNameRegex(job.ExcludeRegex);
            DateTime nowUtc = now.ToUniversalTime();
            var candidates = new List<CollectedFile>();
            FileSelection selection = EffectiveSelection(job);

            foreach (FoundFile entry in found.Values) {
                FileInfo info = entry.Info;
                if (IsExcluded(info, excludes)) {
                    continue;
                }
                if (nameRegex != null && !Matches(nameRegex, info.Name)) {
                    continue;
                }
                if (excludeRegex != null && Matches(excludeRegex, info.Name)) {
                    continue;
                }
                if (job.MinAgeMinutes > 0 && info.LastWriteTimeUtc > nowUtc.AddMinutes(-job.MinAgeMinutes)) {
                    continue;
                }
                if (job.MaxAgeDays > 0 && info.LastWriteTimeUtc < nowUtc.AddDays(-job.MaxAgeDays)) {
                    continue;
                }

                var file = new CollectedFile(info.FullName, info.Length, info.LastWriteTimeUtc, entry.RelativePath);
                if (selection == FileSelection.ChangedSinceLastSend && state.LastSuccessUtc.HasValue
                    && file.LastWriteUtc <= state.LastSuccessUtc.Value) {
                    continue;
                }
                if (selection == FileSelection.NotYetSent
                    && state.SentFiles.TryGetValue(file.Path, out string? sent) && sent == file.Fingerprint) {
                    continue;
                }
                if (job.MaxFileSizeMb > 0 && file.Size > job.MaxFileSizeMb * 1024L * 1024L) {
                    result.Warnings.Add($"Zu groß, ausgelassen: {file.Name} ({ByteFormatter.Format(file.Size)})");
                    continue;
                }
                candidates.Add(file);
            }

            // Erst jetzt, weil das Lesen des Inhalts teuer ist: nur für Dateien, die alle anderen Filter bestanden haben.
            if (selection == FileSelection.NotYetSent && job.DetectByContent && state.SentHashes.Count > 0) {
                var known = new HashSet<string>(state.SentHashes, StringComparer.Ordinal);
                candidates.RemoveAll(f => f.ContentHash.Length > 0 && known.Contains(f.ContentHash));
            }

            IEnumerable<CollectedFile> selected = candidates;
            if (job.NewestCount > 0) {
                selected = candidates.OrderByDescending(f => f.LastWriteUtc).Take(job.NewestCount);
            }

            foreach (CollectedFile file in selected.OrderBy(f => f.Path, StringComparer.CurrentCultureIgnoreCase)) {
                // Erst jetzt prüfen: Das Öffnen ist teurer als alle Filter davor.
                if (job.SkipLockedFiles && IsLocked(file.Path)) {
                    result.Warnings.Add($"In Benutzung, ausgelassen: {file.Name}");
                    continue;
                }
                result.Files.Add(file);
            }

            return result;
        }

        /// <summary>
        /// Die Ordnerüberwachung läuft bei jeder Änderung; "alle Dateien" hieße dort, bei jeder
        /// neuen Datei den ganzen Ordner erneut zu senden. Sie sendet deshalb nur Ungesendetes.
        /// </summary>
        public static FileSelection EffectiveSelection(SendJob job) {
            return job.Schedule.Kind == ScheduleKind.Watch && job.Selection == FileSelection.All
                ? FileSelection.NotYetSent
                : job.Selection;
        }

        /// <summary>Ein Ordner, den die Überwachung beobachten muss, samt Dateimuster.</summary>
        public sealed record WatchTarget(string Directory, string Filter, bool Recurse);

        /// <summary>Leitet aus den Quellen eines Auftrags die zu beobachtenden Ordner ab.</summary>
        public static List<WatchTarget> WatchTargets(SendJob job, DateTime now) {
            var targets = new List<WatchTarget>();
            foreach (string raw in job.Sources) {
                if (string.IsNullOrWhiteSpace(raw)) {
                    continue;
                }
                string source = PlaceholderFormatter.ExpandPath(raw.Trim().Trim('"'), now, job.Name);
                string fileName = Path.GetFileName(source);
                try {
                    if (fileName.IndexOfAny(new[] { '*', '?' }) >= 0) {
                        string? directory = Path.GetDirectoryName(source);
                        if (!string.IsNullOrEmpty(directory)) {
                            targets.Add(new WatchTarget(directory, fileName, job.IncludeSubfolders));
                        }
                    } else if (Directory.Exists(source)) {
                        targets.Add(new WatchTarget(source, "*", job.IncludeSubfolders));
                    } else {
                        // Einzelne Datei, die es vielleicht noch nicht gibt: ihren Ordner beobachten.
                        string? directory = Path.GetDirectoryName(source);
                        if (!string.IsNullOrEmpty(directory) && fileName.Length > 0) {
                            targets.Add(new WatchTarget(directory, fileName, false));
                        }
                    }
                } catch (ArgumentException) {
                    // Ungültiger Pfad: Der Lauf selbst meldet ihn als fehlende Quelle.
                }
            }
            return targets;
        }

        private readonly record struct FoundFile(FileInfo Info, string RelativePath);

        // Liefert false, wenn es die Quelle nicht gibt. Ein vorhandener Ordner ohne Treffer ist kein Fehler.
        private static bool AddSource(string source, bool recurse, Dictionary<string, FoundFile> found) {
            string fileName = Path.GetFileName(source);
            bool hasWildcard = fileName.IndexOfAny(new[] { '*', '?' }) >= 0;

            if (hasWildcard) {
                string? directory = Path.GetDirectoryName(source);
                if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) {
                    return false;
                }
                AddDirectory(directory, fileName, recurse, found);
                return true;
            }

            if (Directory.Exists(source)) {
                AddDirectory(source, "*", recurse, found);
                return true;
            }

            if (File.Exists(source)) {
                var info = new FileInfo(source);
                found.TryAdd(info.FullName, new FoundFile(info, info.Name));
                return true;
            }

            return false;
        }

        private static void AddDirectory(string directory, string pattern, bool recurse, Dictionary<string, FoundFile> found) {
            var options = new EnumerationOptions {
                RecurseSubdirectories = recurse,
                IgnoreInaccessible = true,
                MatchCasing = MatchCasing.CaseInsensitive,
                // Versteckte und Systemdateien (desktop.ini, Thumbs.db) gehören nicht in eine E-Mail.
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System
            };
            string root = Path.GetFullPath(directory);
            foreach (FileInfo info in new DirectoryInfo(root).EnumerateFiles(pattern, options)) {
                // Die erste Quelle, die eine Datei liefert, bestimmt deren Platz in der Ordnerstruktur.
                found.TryAdd(info.FullName, new FoundFile(info, Path.GetRelativePath(root, info.FullName)));
            }
        }

        internal static string[] SplitPatterns(string? patterns) {
            return (patterns ?? string.Empty)
                .Split(new[] { ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        // Muster mit Pfadanteil gelten für den ganzen Pfad, alle anderen nur für den Dateinamen.
        internal static bool IsExcluded(FileInfo info, string[] patterns) {
            foreach (string pattern in patterns) {
                bool matchesPath = pattern.Contains('\\') || pattern.Contains('/');
                string subject = matchesPath ? info.FullName : info.Name;
                // Im Muster ist der Rückstrich ein Maskierungszeichen; als Pfadtrenner muss er doppelt stehen.
                string expression = matchesPath ? pattern.Replace('/', '\\').Replace(@"\", @"\\") : pattern;
                if (FileSystemName.MatchesSimpleExpression(expression, subject, ignoreCase: true)) {
                    return true;
                }
            }
            return false;
        }

        /// <summary>Prüft einen regulären Ausdruck aus dem Auftrag.</summary>
        /// <returns>Was daran falsch ist, oder <c>null</c>, wenn er gültig (oder leer) ist.</returns>
        public static string? RegexError(string? pattern) {
            try {
                CompileNameRegex(pattern);
                return null;
            } catch (InvalidOperationException ex) {
                return ex.Message;
            }
        }

        /// <exception cref="InvalidOperationException">Der Ausdruck ist ungültig. Der Lauf bricht dann ab, statt ungefiltert zu senden.</exception>
        internal static Regex? CompileNameRegex(string? pattern) {
            if (string.IsNullOrWhiteSpace(pattern)) {
                return null;
            }
            try {
                // Die Zeitgrenze fängt Ausdrücke ab, die an einem unglücklichen Namen endlos rechnen würden.
                return new Regex(pattern.Trim(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            } catch (ArgumentException ex) {
                throw new InvalidOperationException($"Der reguläre Ausdruck „{pattern.Trim()}“ ist ungültig: {ex.Message}");
            }
        }

        private static bool Matches(Regex regex, string name) {
            try {
                return regex.IsMatch(name);
            } catch (RegexMatchTimeoutException) {
                throw new InvalidOperationException($"Der reguläre Ausdruck „{regex}“ braucht für „{name}“ zu lange. Bitte vereinfachen.");
            }
        }

        private static bool IsLocked(string path) {
            try {
                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                    return false;
                }
            } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
                return true;
            }
        }
    }

    /// <summary>Verteilt Dateien so auf E-Mails, dass keine die Größengrenze überschreitet.</summary>
    public static class AttachmentPlanner {
        /// <param name="maxBytes">Grenze je E-Mail; 0 = keine Grenze.</param>
        /// <param name="split">Über der Grenze auf mehrere E-Mails verteilen.</param>
        /// <param name="warnings">Nimmt Dateien auf, die allein schon zu groß sind.</param>
        /// <exception cref="InvalidOperationException">Zu groß und Aufteilen ist nicht erlaubt.</exception>
        public static List<List<CollectedFile>> Plan(IReadOnlyList<CollectedFile> files, long maxBytes, bool split, List<string> warnings) {
            var parts = new List<List<CollectedFile>>();
            if (files.Count == 0) {
                return parts;
            }

            long total = files.Sum(f => f.Size);
            if (maxBytes <= 0 || total <= maxBytes) {
                parts.Add(files.ToList());
                return parts;
            }

            if (!split) {
                throw new InvalidOperationException(
                    $"Die Anhänge sind mit {ByteFormatter.Format(total)} größer als die Grenze von {ByteFormatter.Format(maxBytes)}.");
            }

            var current = new List<CollectedFile>();
            long currentSize = 0;
            foreach (CollectedFile file in files) {
                if (file.Size > maxBytes) {
                    warnings.Add($"Größer als die Grenze je E-Mail, ausgelassen: {file.Name} ({ByteFormatter.Format(file.Size)})");
                    continue;
                }
                if (current.Count > 0 && currentSize + file.Size > maxBytes) {
                    parts.Add(current);
                    current = new List<CollectedFile>();
                    currentSize = 0;
                }
                current.Add(file);
                currentSize += file.Size;
            }
            if (current.Count > 0) {
                parts.Add(current);
            }
            return parts;
        }
    }
}
