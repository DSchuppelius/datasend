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
        public const string MutexName = @"Local\DataSend.Agent";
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

            try {
                // Eine umgelenkte Ablage (Tests) darf den echten Autostart nicht verändern.
                if (!AppPaths.IsOverridden) {
                    using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey)) {
                        if (needed) {
                            key.SetValue(RunValue, $"\"{exePath}\" /agent /logon");
                        } else {
                            key.DeleteValue(RunValue, false);
                        }
                    }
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
