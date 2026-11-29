using DataSend.Models;

namespace DataSend.Services {
    /// <summary>Persistiert die Sendeaufträge (jobs.json).</summary>
    public static class JobStore {
        public static List<SendJob> LoadAll() {
            try {
                return JsonStore.Read<List<SendJob>>(AppPaths.JobsFile) ?? new List<SendJob>();
            } catch (Exception ex) {
                Logger.Error(ex, "JobStore.LoadAll");
                return new List<SendJob>();
            }
        }

        /// <summary>Sucht einen Auftrag über seine ID oder, ersatzweise, über seinen Namen.</summary>
        public static SendJob? Find(string idOrName) {
            List<SendJob> jobs = LoadAll();
            return jobs.FirstOrDefault(j => string.Equals(j.Id, idOrName, StringComparison.OrdinalIgnoreCase))
                ?? jobs.FirstOrDefault(j => string.Equals(j.Name, idOrName, StringComparison.CurrentCultureIgnoreCase));
        }

        /// <summary>Legt den Auftrag an oder ersetzt den mit derselben ID.</summary>
        public static bool Save(SendJob job) {
            try {
                JsonStore.Update<List<SendJob>>(AppPaths.JobsFile, jobs => {
                    jobs ??= new List<SendJob>();
                    int index = jobs.FindIndex(j => j.Id == job.Id);
                    if (index >= 0) {
                        jobs[index] = job;
                    } else {
                        jobs.Add(job);
                    }
                    return jobs;
                });
                return true;
            } catch (Exception ex) {
                Logger.Error(ex, "JobStore.Save");
                return false;
            }
        }

        public static bool Delete(string id) {
            try {
                JsonStore.Update<List<SendJob>>(AppPaths.JobsFile, jobs => {
                    jobs ??= new List<SendJob>();
                    jobs.RemoveAll(j => j.Id == id);
                    return jobs;
                });
                return true;
            } catch (Exception ex) {
                Logger.Error(ex, "JobStore.Delete");
                return false;
            }
        }

        /// <summary>Schreibt Aufträge in eine Datei, um sie auf einem anderen Rechner einzulesen.</summary>
        public static void Export(IEnumerable<SendJob> jobs, string path) {
            // Passwörter sind an dieses Windows-Konto gebunden und anderswo wertlos; sie bleiben hier.
            List<SendJob> copies = jobs.Select(j => j.Clone()).ToList();
            foreach (SendJob copy in copies) {
                foreach (TransferTarget target in copy.AllTargets()) {
                    target.PasswordEncrypted = string.Empty;
                }
                copy.ZipPasswordEncrypted = string.Empty;
            }
            JsonStore.Write(path, copies);
        }

        /// <summary>
        /// Liest Aufträge aus einer Exportdatei. Sie bekommen neue IDs, damit ein zweiter Import
        /// bestehende Aufträge nicht überschreibt.
        /// </summary>
        public static List<SendJob> ReadExport(string path) {
            List<SendJob> jobs = JsonStore.Read<List<SendJob>>(path) ?? new List<SendJob>();
            foreach (SendJob job in jobs) {
                job.Id = Guid.NewGuid().ToString("N");
            }
            return jobs;
        }
    }

    /// <summary>Was sich die Anwendung je Auftrag über vergangene Läufe merkt.</summary>
    public class JobState {
        public DateTime? LastSuccessUtc { get; set; }

        /// <summary>Gesendete Dateien: Pfad → Fingerabdruck aus Änderungszeit und Größe.</summary>
        public Dictionary<string, string> SentFiles { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>SHA-256 der gesendeten Inhalte, älteste zuerst; nur bei Aufträgen mit Inhaltserkennung gefüllt.</summary>
        public List<string> SentHashes { get; set; } = new List<string>();

        /// <summary>
        /// Was der Auftrag hochgeladen hat und nach Ablauf der Frist am Ziel wieder löschen soll; nur
        /// gefüllt, wenn im Auftrag eine Frist steht.
        /// </summary>
        public List<UploadedFile> Uploaded { get; set; } = new List<UploadedFile>();
    }

    /// <summary>Eine Datei, die ein Auftrag an ein Ziel geliefert hat.</summary>
    public class UploadedFile {
        /// <summary>Kennzeichnet das Ziel ohne Geheimnisse: Art, Server, Benutzer, Bucket.</summary>
        public string Target { get; set; } = string.Empty;

        /// <summary>Zielordner bzw. Adresse mit aufgelösten Platzhaltern, wie beim Hochladen.</summary>
        public string Root { get; set; } = string.Empty;

        /// <summary>Platz der Datei unterhalb von <see cref="Root"/>.</summary>
        public string Path { get; set; } = string.Empty;

        public DateTime TimeUtc { get; set; }

        public bool SamePlace(UploadedFile other) {
            return Target == other.Target && Root == other.Root && string.Equals(Path, other.Path, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Zustand der Aufträge (state.json). Getrennt von den Aufträgen, damit ein Lauf im
    /// Hintergrund keine gerade bearbeiteten Aufträge überschreibt.
    /// </summary>
    public static class JobStateStore {
        /// <summary>Mehr gesendete Dateien merkt sich ein Auftrag nicht; die ältesten fallen heraus.</summary>
        public const int MaxSentFiles = 5000;

        public static JobState Get(string jobId) {
            try {
                var all = JsonStore.Read<Dictionary<string, JobState>>(AppPaths.StateFile);
                if (all != null && all.TryGetValue(jobId, out JobState? state) && state != null) {
                    // Nach dem Einlesen ist das Wörterbuch wieder schreibungsabhängig.
                    state.SentFiles = new Dictionary<string, string>(state.SentFiles, StringComparer.OrdinalIgnoreCase);
                    return state;
                }
            } catch (Exception ex) {
                Logger.Error(ex, "JobStateStore.Get");
            }
            return new JobState();
        }

        /// <summary>Vermerkt einen erfolgreichen Versand samt der gesendeten Dateien.</summary>
        public static void RecordSuccess(string jobId, DateTime startUtc, IEnumerable<KeyValuePair<string, string>> sentFiles,
            IEnumerable<string>? hashes = null) {
            Change(jobId, state => {
                state.LastSuccessUtc = startUtc;
                Remember(state, sentFiles, hashes);
            });
        }

        /// <summary>Vermerkt Dateien als gesendet, ohne dass der Lauf als Ganzes als Erfolg zählt.</summary>
        public static void MarkSent(string jobId, IEnumerable<KeyValuePair<string, string>> sentFiles, IEnumerable<string>? hashes = null) {
            Change(jobId, state => Remember(state, sentFiles, hashes));
        }

        private static void Remember(JobState state, IEnumerable<KeyValuePair<string, string>> sentFiles, IEnumerable<string>? hashes) {
            foreach (var pair in sentFiles) {
                state.SentFiles.Remove(pair.Key);
                state.SentFiles[pair.Key] = pair.Value;
            }
            while (state.SentFiles.Count > MaxSentFiles) {
                state.SentFiles.Remove(state.SentFiles.Keys.First());
            }
            if (hashes != null) {
                foreach (string hash in hashes) {
                    state.SentHashes.Remove(hash);
                    state.SentHashes.Add(hash);
                }
                if (state.SentHashes.Count > MaxSentFiles) {
                    state.SentHashes.RemoveRange(0, state.SentHashes.Count - MaxSentFiles);
                }
            }
        }

        /// <summary>Mehr hochgeladene Dateien merkt sich ein Auftrag nicht zum späteren Löschen.</summary>
        public const int MaxUploaded = 20000;

        /// <summary>
        /// Vermerkt hochgeladene Dateien für das spätere Löschen am Ziel. Eine Datei, die erneut an
        /// denselben Platz ging, zählt ab dem neuen Upload.
        /// </summary>
        public static void RecordUploads(string jobId, IReadOnlyCollection<UploadedFile> uploaded) {
            if (uploaded.Count == 0) {
                return;
            }
            Change(jobId, state => {
                state.Uploaded.RemoveAll(old => uploaded.Any(u => u.SamePlace(old)));
                state.Uploaded.AddRange(uploaded);
                if (state.Uploaded.Count > MaxUploaded) {
                    state.Uploaded.RemoveRange(0, state.Uploaded.Count - MaxUploaded);
                }
            });
        }

        /// <summary>Streicht Vermerke, deren Dateien am Ziel gelöscht sind – aber nur, wenn sie seither nicht neu hochgeladen wurden.</summary>
        public static void ForgetUploads(string jobId, IReadOnlyCollection<UploadedFile> gone) {
            if (gone.Count == 0) {
                return;
            }
            Change(jobId, state => state.Uploaded.RemoveAll(old => gone.Any(g => g.SamePlace(old) && g.TimeUtc == old.TimeUtc)));
        }

        /// <summary>
        /// Leert die Merkliste "schon gesendet"; der nächste Lauf sendet wieder alle Dateien. Was am
        /// Ziel noch zu löschen ist, bleibt vermerkt.
        /// </summary>
        public static void ForgetSent(string jobId) {
            Change(jobId, state => {
                state.LastSuccessUtc = null;
                state.SentFiles.Clear();
                state.SentHashes.Clear();
            });
        }

        /// <summary>Vergisst alles über den Auftrag, wenn er gelöscht wird.</summary>
        public static void Remove(string jobId) {
            try {
                JsonStore.Update<Dictionary<string, JobState>>(AppPaths.StateFile, all => {
                    all ??= new Dictionary<string, JobState>();
                    all.Remove(jobId);
                    return all;
                });
            } catch (Exception ex) {
                Logger.Error(ex, "JobStateStore.Remove");
            }
        }

        private static void Change(string jobId, Action<JobState> change) {
            try {
                JsonStore.Update<Dictionary<string, JobState>>(AppPaths.StateFile, all => {
                    all ??= new Dictionary<string, JobState>();
                    if (!all.TryGetValue(jobId, out JobState? state) || state == null) {
                        state = new JobState();
                    }
                    state.SentFiles = new Dictionary<string, string>(state.SentFiles, StringComparer.OrdinalIgnoreCase);
                    change(state);
                    all[jobId] = state;
                    return all;
                });
            } catch (Exception ex) {
                Logger.Error(ex, "JobStateStore.Change");
            }
        }
    }

    /// <summary>Verlauf der Läufe (history.json), neueste zuerst, höchstens <see cref="MaxEntries"/>.</summary>
    public static class HistoryStore {
        public const int MaxEntries = 1000;

        public static List<RunHistoryEntry> LoadAll() {
            try {
                var list = JsonStore.Read<List<RunHistoryEntry>>(AppPaths.HistoryFile) ?? new List<RunHistoryEntry>();
                return list.OrderByDescending(e => e.StartTime).ToList();
            } catch (Exception ex) {
                Logger.Error(ex, "HistoryStore.LoadAll");
                return new List<RunHistoryEntry>();
            }
        }

        public static bool Append(RunHistoryEntry entry) {
            try {
                JsonStore.Update<List<RunHistoryEntry>>(AppPaths.HistoryFile, list => {
                    list ??= new List<RunHistoryEntry>();
                    list.Add(entry);
                    return list.OrderByDescending(e => e.StartTime).Take(MaxEntries).ToList();
                });
                return true;
            } catch (Exception ex) {
                Logger.Error(ex, "HistoryStore.Append");
                return false;
            }
        }

        public static bool Clear() {
            try {
                JsonStore.Write(AppPaths.HistoryFile, new List<RunHistoryEntry>());
                return true;
            } catch (Exception ex) {
                Logger.Error(ex, "HistoryStore.Clear");
                return false;
            }
        }
    }
}
