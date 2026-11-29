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
                MarkExistingAsSent(job, problems);
            }

            if (!SchedulerService.Sync(job, out string taskMessage)) {
                problems.Add($"Die Aufgabe in der Windows-Aufgabenplanung konnte nicht angelegt werden: {taskMessage}");
            }

            if (!AgentService.Sync(JobStore.LoadAll(), out string agentMessage)) {
                problems.Add($"Der Hintergrund-Agent konnte nicht eingerichtet werden: {agentMessage}");
            }
            return problems;
        }

        /// <summary>Räumt hinter einem gelöschten Auftrag auf.</summary>
        public static void Remove(SendJob job) {
            SchedulerService.Delete(job.Id);
            JobStateStore.Remove(job.Id);
            List<SendJob> remaining = JobStore.LoadAll();
            // Eine Anmeldung bei Dropbox, OneDrive oder Google Drive bleibt, solange ein anderer Auftrag (eine Kopie) sie nutzt.
            if (job.Target.TokenId.Length > 0 && !remaining.Any(j => j.Target.TokenId == job.Target.TokenId)) {
                Transfers.TokenStore.Remove(job.Target.TokenId);
            }
            AgentService.Sync(remaining, out _);
        }

        // Ohne Ausgangsbestand ginge beim Einrichten der Überwachung der ganze Ordnerinhalt raus.
        private static void MarkExistingAsSent(SendJob job, List<string> problems) {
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
                return;
            }
            JobStateStore.MarkSent(job.Id, existing.Files.Select(f => new KeyValuePair<string, string>(f.Path, f.Fingerprint)));
            problems.AddRange(existing.Warnings);
        }
    }
}
