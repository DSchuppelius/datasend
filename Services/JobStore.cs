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

        /// <summary>Vergisst alles über den Auftrag; der nächste Lauf sendet wieder alle Dateien.</summary>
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
