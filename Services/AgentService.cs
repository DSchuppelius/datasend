using System.Diagnostics;
using DataSend.Models;
using Microsoft.Win32;

namespace DataSend.Services {
    /// <summary>
    /// Verwaltet den Hintergrund-Agenten (<c>DataSend.exe /agent</c>): Er überwacht Ordner und führt
    /// die Aufträge "bei Anmeldung" aus. Gestartet wird er über den Autostart des Benutzers
    /// (HKCU\...\Run) – das geht ohne Administratorrechte.
    /// </summary>
    public static class AgentService {
        /// <summary>
        /// Über alle Sitzungen hinweg eindeutig je Benutzer: Der Agent kann ohne Anmeldung laufen
        /// (Sitzung 0), und die Oberfläche in der Sitzung des Benutzers muss ihn trotzdem sehen.
        /// </summary>
        public static readonly string MutexName = @"Global\DataSend.Agent." + UserSid();

        private static string UserSid() {
            using (var identity = System.Security.Principal.WindowsIdentity.GetCurrent()) {
                return identity.User?.Value ?? Environment.UserName;
            }
        }
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValue = "DataSend Agent";

        /// <summary>Zeitpläne, die der Agent statt der Aufgabenplanung bedient.</summary>
        public static bool HandlesSchedule(ScheduleKind kind) {
            return kind == ScheduleKind.Watch || kind == ScheduleKind.AtLogon;
        }

        public static bool NeedsAgent(IEnumerable<SendJob> jobs) {
            return jobs.Any(j => j.Enabled && HandlesSchedule(j.Schedule.Kind));
        }

        public static bool IsRunning() {
            if (Mutex.TryOpenExisting(MutexName, out Mutex? mutex)) {
                mutex.Dispose();
                return true;
            }
            return false;
        }

        /// <summary>Nimmt Autostart und Agenten-Aufgabe zurück – für die Deinstallation.</summary>
        public static void RemoveAutostart() {
            try {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey)) {
                    key.DeleteValue(RunValue, false);
                }
            } catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException || ex is IOException) {
                Logger.Error(ex, "AgentService.RemoveAutostart");
            }
        }

        /// <summary>Welche Exe der Autostart startet; <c>null</c>, wenn keiner eingetragen ist.</summary>
        public static string? AutostartExePath() {
            try {
                using (RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey)) {
                    return ExeFromCommandLine(key?.GetValue(RunValue) as string);
                }
            } catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException || ex is IOException) {
                return null;
            }
        }

        // "C:\Pfad mit Leerzeichen\DataSend.exe" /agent /logon → der Pfad zwischen den Anführungszeichen.
        internal static string? ExeFromCommandLine(string? commandLine) {
            string text = (commandLine ?? string.Empty).Trim();
            if (text.Length == 0) {
                return null;
            }
            if (text.StartsWith('"')) {
                int end = text.IndexOf('"', 1);
                return end > 1 ? text.Substring(1, end - 1) : null;
            }
            int space = text.IndexOf(' ');
            return space < 0 ? text : text.Substring(0, space);
        }

        public static bool IsAutostartRegistered() {
            try {
                using (RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey)) {
                    return key?.GetValue(RunValue) != null;
                }
            } catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException || ex is IOException) {
                return false;
            }
        }

        /// <summary>
        /// Bringt Autostart und laufenden Agenten auf den Stand der Aufträge. Ein Agent ohne
        /// Arbeit beendet sich selbst, sobald er die geänderten Aufträge liest.
        /// </summary>
        public static bool Sync(IReadOnlyCollection<SendJob> jobs, out string message) {
            message = string.Empty;
            bool needed = NeedsAgent(jobs);
            string exePath = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule!.FileName;

            bool withoutLogon = AppSettingsStore.Current.RunWithoutLogon;

            try {
                // Eine umgelenkte Ablage (Tests) darf den echten Autostart nicht verändern.
                if (!AppPaths.IsOverridden) {
                    using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey)) {
                        // Ohne Anmeldung startet eine Aufgabe den Agenten mit dem Rechner; der Autostart entfällt dann.
                        if (needed && !withoutLogon) {
                            key.SetValue(RunValue, $"\"{exePath}\" /agent /logon");
                        } else {
                            key.DeleteValue(RunValue, false);
                        }
                    }
                    if (withoutLogon) {
                        // Läuft der Agent schon (etwa aus der Sitzung), reicht die Aufgabe für den nächsten Start.
                        if (needed && IsRunning() && SchedulerService.IsAgentTaskRegistered() && string.IsNullOrEmpty(SchedulerService.WindowsPassword)) {
                            return true;
                        }
                        return SchedulerService.SyncAgentTask(needed, out message);
                    }
                    SchedulerService.SyncAgentTask(false, out _);
                }

                bool watching = jobs.Any(j => j.Enabled && j.Schedule.Kind == ScheduleKind.Watch);
                if (watching && !IsRunning()) {
                    Process.Start(new ProcessStartInfo(exePath, "/agent") { UseShellExecute = false })?.Dispose();
                }
                return true;
            } catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException
                                         || ex is IOException || ex is System.ComponentModel.Win32Exception) {
                Logger.Error(ex, "AgentService.Sync");
                message = ex.Message;
                return false;
            }
        }
    }
}
