using DataSend.Models;

namespace DataSend.Services {
    /// <summary>
    /// Macht einen gespeicherten Auftrag wirksam: Aufgabenplanung, Hintergrund-Agent und – bei der
    /// Ordnerüberwachung – der Ausgangsbestand der schon vorhandenen Dateien.
    /// </summary>
    public static class JobActivation {
        /// <returns>Probleme, die der Benutzer kennen muss; leer, wenn alles eingerichtet ist.</returns>
        public static List<string> Apply(SendJob job, SendJob? previous) {
            var problems = new List<string>();

            bool startsWatching = job.Schedule.Kind == ScheduleKind.Watch
                && (previous == null || previous.Schedule.Kind != ScheduleKind.Watch);
            if (startsWatching && job.Schedule.WatchSkipExisting) {
                MarkAllAsSent(job, problems);
            }

            if (!SchedulerService.Sync(job, out string taskMessage)) {
                problems.Add($"Die Aufgabe in der Windows-Aufgabenplanung konnte nicht angelegt werden: {taskMessage}");
            }

            List<SendJob> all = JobStore.LoadAll();
            if (!AgentService.Sync(all, out string agentMessage)) {
                problems.Add($"Der Hintergrund-Agent konnte nicht eingerichtet werden: {agentMessage}");
            }
            if (previous != null) {
                ForgetUnusedTokens(previous, all);
            }
            return problems;
        }

        /// <summary>
        /// Richtet Aufgabenplanung und Agent für alle Aufträge neu ein – nach einer eingespielten
        /// Sicherung oder wenn sich ändert, ob Aufgaben ohne Anmeldung laufen.
        /// </summary>
        public static List<string> ReapplyAll() {
            var problems = new List<string>();
            List<SendJob> all = JobStore.LoadAll();
            foreach (SendJob job in all) {
                if (!SchedulerService.Sync(job, out string message)) {
                    problems.Add($"{job.Name}: {message}");
                    if (message == SchedulerService.PasswordNeededMessage || message == "Windows lehnt das Kennwort ab.") {
                        // Derselbe Grund gilt für alle weiteren; einmal melden genügt.
                        break;
                    }
                }
            }
            if (!AgentService.Sync(all, out string agentMessage)) {
                problems.Add($"Hintergrund-Agent: {agentMessage}");
            }
            return problems;
        }

        /// <summary>
        /// Stellt fest, ob Aufgabenplanung oder Autostart DataSend noch von einem anderen Ort starten
        /// als dem des laufenden Programms – etwa nachdem die Exe verschoben oder von der einzelnen
        /// Exe auf die installierte Fassung gewechselt wurde.
        /// </summary>
        /// <returns>Der andere Ort; <c>null</c>, wenn alles passt oder nichts eingetragen ist.</returns>
        public static string? RegisteredElsewhere() {
            string? current = Environment.ProcessPath;
            if (current == null) {
                return null;
            }
            var candidates = new List<string?> { AgentService.AutostartExePath() };
            SendJob? scheduled = JobStore.LoadAll().FirstOrDefault(SchedulerService.NeedsTask);
            if (scheduled != null) {
                candidates.Add(SchedulerService.ExePathOfTask(SchedulerService.TaskNameFor(scheduled.Id)));
            }
            if (AppSettingsStore.Current.RunWithoutLogon) {
                candidates.Add(SchedulerService.ExePathOfTask(SchedulerService.AgentTaskName));
            }
            return candidates.FirstOrDefault(path => path != null && !SamePath(path, current));
        }

        internal static bool SamePath(string first, string second) {
            try {
                return string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);
            } catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) {
                return string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>Räumt hinter einem gelöschten Auftrag auf.</summary>
        public static void Remove(SendJob job) {
            SchedulerService.Delete(job.Id);
            JobStateStore.Remove(job.Id);
            List<SendJob> remaining = JobStore.LoadAll();
            ForgetUnusedTokens(job, remaining);
            AgentService.Sync(remaining, out _);
        }

        // Eine Anmeldung bei Dropbox, OneDrive oder Google Drive bleibt, solange ein Auftrag (auch eine Kopie) sie nutzt.
        private static void ForgetUnusedTokens(SendJob former, List<SendJob> current) {
            var inUse = new HashSet<string>(current.SelectMany(j => j.AllTargets()).Select(t => t.TokenId), StringComparer.Ordinal);
            foreach (string tokenId in former.AllTargets().Select(t => t.TokenId).Where(id => id.Length > 0).Distinct()) {
                if (!inUse.Contains(tokenId)) {
                    Transfers.TokenStore.Remove(tokenId);
                }
            }
        }

        /// <summary>
        /// Vermerkt alles, was jetzt in den Quellen liegt, als schon gesendet – ohne etwas zu senden.
        /// Ohne diesen Ausgangsbestand ginge beim Einrichten der Überwachung der ganze Ordnerinhalt raus.
        /// </summary>
        /// <returns>Anzahl der vermerkten Dateien.</returns>
        public static int MarkAllAsSent(SendJob job, List<string> problems) {
            SendJob probe = job.Clone();
            probe.Selection = FileSelection.All;
            probe.Schedule.Kind = ScheduleKind.Manual;
            probe.MinAgeMinutes = 0;
            probe.MaxAgeDays = 0;
            probe.MaxFileSizeMb = 0;
            probe.NewestCount = 0;
            probe.SkipLockedFiles = false;

            CollectResult existing;
            try {
                existing = FileCollector.Collect(probe, new JobState(), DateTime.Now);
            } catch (InvalidOperationException ex) {
                // Ein ungültiger regulärer Ausdruck, etwa aus einem importierten Auftrag.
                problems.Add(ex.Message);
                return 0;
            }
            JobStateStore.MarkSent(job.Id,
                existing.Files.Select(f => new KeyValuePair<string, string>(f.Path, f.Fingerprint)),
                job.DetectByContent ? existing.Files.Select(f => f.ContentHash).Where(h => h.Length > 0).ToList() : null);
            problems.AddRange(existing.Warnings);
            return existing.Files.Count;
        }
    }
}
