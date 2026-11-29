using System.Text;
using DataSend.Models;
using DataSend.Services;

namespace DataSend {
    internal static class Program {
        /// <summary>
        /// Rückgabewerte für Aufrufer wie die Aufgabenplanung: 0 = gesendet oder nichts zu tun,
        /// 1 = Fehler beim Versand, 2 = Auftrag nicht gefunden.
        /// </summary>
        [STAThread]
        private static int Main(string[] args) {
            ApplicationConfiguration.Initialize();

            AppSettings settings = AppSettingsStore.Current;
            bool verbose = settings.VerboseLogging || HasFlag(args, "verbose");
            Logger.MinimumLevel = verbose ? LogLevel.Info : LogLevel.Warn;
            L.Initialize(settings.Language);

            if (HasFlag(args, "help", "?")) {
                ShowUsage();
                return 0;
            }

            if (HasFlag(args, "uninstall")) {
                return Uninstall();
            }

            if (HasFlag(args, "agent")) {
                // "/service": von der Aufgabenplanung mit dem Rechner gestartet, ohne Anmeldung.
                return RunAgent(HasFlag(args, "logon", "service"));
            }

            bool dryRun = HasFlag(args, "dry-run", "dryrun");
            if (HasFlag(args, "run-all")) {
                return RunJobs(JobStore.LoadAll().Where(j => j.Enabled).ToList(), settings, dryRun);
            }

            string? jobKey = GetOptionValue(args, "run");
            if (jobKey != null) {
                SendJob? job = JobStore.Find(jobKey);
                if (job == null) {
                    Logger.Error($"Auftrag '{jobKey}' nicht gefunden.", "Program");
                    Notify(settings, $"Der Auftrag „{jobKey}“ wurde nicht gefunden.");
                    return 2;
                }
                return RunJobs(new List<SendJob> { job }, settings, dryRun);
            }

            Application.Run(new MainForm());
            return 0;
        }

        // Unbeaufsichtigter Lauf ohne Fenster; gemeldet wird nur ein Fehler.
        private static int RunJobs(List<SendJob> jobs, AppSettings settings, bool dryRun) {
            var runner = new JobRunner(new SmtpMailTransport(), settings);
            var failures = new StringBuilder();

            foreach (SendJob job in jobs) {
                RunHistoryEntry result = Task.Run(
                    () => runner.RunAsync(job, new RunOptions { Unattended = true, DryRun = dryRun }, null, CancellationToken.None))
                    .GetAwaiter().GetResult();
                if (result.Status == RunStatus.Error) {
                    failures.AppendLine($"{job.Name}: {result.Message}");
                }
            }

            if (failures.Length == 0) {
                return 0;
            }
            Notify(settings, failures.ToString().Trim());
            return 1;
        }

        // Bewusst eine Benachrichtigung und kein Dialog: Ein offener Dialog hielte den Prozess am
        // Leben, und die Aufgabenplanung würde alle folgenden Läufe des Auftrags auslassen.
        private static void Notify(AppSettings settings, string text) {
            // Ohne angemeldeten Benutzer gibt es keinen Infobereich, in dem die Meldung erschiene.
            if (!settings.NotifyOnError || !Environment.UserInteractive) {
                return;
            }
            using (var icon = new NotifyIcon { Icon = AppIcon.Load(), Text = "DataSend", Visible = true }) {
                text = L.T(text);
                string message = text.Length <= 250 ? text : text.Substring(0, 249) + "…";
                icon.ShowBalloonTip(10000, L.T("DataSend – Versand fehlgeschlagen"), message, ToolTipIcon.Error);

                // Windows braucht einen Moment, um die Meldung zu übernehmen; danach bleibt sie
                // im Benachrichtigungscenter, auch wenn der Prozess beendet ist.
                DateTime until = DateTime.UtcNow.AddSeconds(6);
                while (DateTime.UtcNow < until) {
                    Application.DoEvents();
                    Thread.Sleep(50);
                }
                icon.Visible = false;
            }
        }

        // Räumt vor der Deinstallation auf, was DataSend außerhalb seines Ordners eingerichtet hat:
        // geplante Aufgaben, Autostart und laufende Agenten. Aufträge und Einstellungen bleiben.
        private static int Uninstall() {
            SchedulerService.DeleteAll();
            AgentService.RemoveAutostart();

            string? exePath = Environment.ProcessPath;
            int own = Environment.ProcessId;
            foreach (System.Diagnostics.Process process in System.Diagnostics.Process.GetProcessesByName("DataSend")) {
                try {
                    if (process.Id != own && string.Equals(process.MainModule?.FileName, exePath, StringComparison.OrdinalIgnoreCase)) {
                        process.Kill();
                        process.WaitForExit(5000);
                    }
                } catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception || ex is NotSupportedException) {
                    // Schon beendet oder gehört einem anderen Benutzer.
                } finally {
                    process.Dispose();
                }
            }
            return 0;
        }

        private static int RunAgent(bool runLogonJobs) {
            using (var mutex = new Mutex(true, AgentService.MutexName, out bool createdNew)) {
                if (!createdNew) {
                    // Es läuft schon ein Agent; er liest geänderte Aufträge selbst neu ein.
                    return 0;
                }
                using (var agent = new WatchAgent(runLogonJobs)) {
                    Application.Run(agent);
                }
                GC.KeepAlive(mutex);
            }
            return 0;
        }

        // Prüft, ob eines der angegebenen Flags (ohne führende / bzw. -) vorhanden ist.
        private static bool HasFlag(string[] args, params string[] names) {
            foreach (string arg in args) {
                string normalized = arg.TrimStart('/', '-');
                int separator = normalized.IndexOfAny(new[] { '=', ':' });
                if (separator >= 0) {
                    normalized = normalized.Substring(0, separator);
                }
                if (names.Any(name => normalized.Equals(name, StringComparison.OrdinalIgnoreCase))) {
                    return true;
                }
            }
            return false;
        }

        // Liefert den Wert einer Option der Form /name=wert bzw. --name:wert.
        private static string? GetOptionValue(string[] args, string name) {
            foreach (string arg in args) {
                string normalized = arg.TrimStart('/', '-');
                int separator = normalized.IndexOfAny(new[] { '=', ':' });
                if (separator >= 0 && normalized.Substring(0, separator).Equals(name, StringComparison.OrdinalIgnoreCase)) {
                    return normalized.Substring(separator + 1).Trim('"');
                }
            }
            return null;
        }

        private static void ShowUsage() {
            string text =
                "DataSend – Kommandozeilenoptionen" + Environment.NewLine + Environment.NewLine +
                "  /run=<ID oder Name>   Auftrag ohne Fenster ausführen" + Environment.NewLine +
                "  /run-all              Alle aktiven Aufträge ausführen" + Environment.NewLine +
                "  /dry-run              Mit /run: nur ermitteln, nichts senden" + Environment.NewLine +
                "  /agent                Hintergrund-Agent (Ordnerüberwachung) starten" + Environment.NewLine +
                "  /verbose              Ausführliches Protokoll aktivieren" + Environment.NewLine +
                "  /uninstall            Geplante Aufgaben und Autostart entfernen" + Environment.NewLine +
                "  /help, /?             Diese Hilfe anzeigen";

            UI.AppDialog.Show(text, "DataSend – Hilfe", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
