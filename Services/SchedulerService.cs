using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;
using DataSend.Models;

namespace DataSend.Services {
    /// <summary>
    /// Erzeugt die Aufgabendefinition (XML) für einen Auftrag. Gegenüber den Schaltern von
    /// schtasks.exe erlaubt das XML auch "verpassten Lauf nachholen" und Intervalle.
    /// </summary>
    public static class TaskXmlBuilder {
        private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

        /// <returns><c>null</c>, wenn der Zeitplan keine Aufgabe braucht (nur von Hand).</returns>
        /// <param name="withoutLogon">
        /// Mit hinterlegtem Kennwort: Die Aufgabe läuft auch, wenn niemand angemeldet ist. Windows
        /// lädt dafür das Benutzerprofil, sodass die mit DPAPI geschützten Passwörter lesbar bleiben.
        /// </param>
        public static string? Build(SendJob job, string exePath, string userSid, DateTime today, bool withoutLogon = false) {
            XElement? trigger = BuildTrigger(job.Schedule, userSid, today);
            if (trigger == null) {
                return null;
            }
            return Document(L.T($"DataSend-Auftrag „{job.Name}“: {ScheduleCalculator.Describe(job.Schedule)}"), trigger, userSid, withoutLogon,
                "PT2H", exePath, $"/run={job.Id}");
        }

        /// <summary>
        /// Aufgabe für den Hintergrund-Agenten, wenn er ohne Anmeldung laufen soll: startet mit dem
        /// Rechner, läuft unbegrenzt und wird nach einem Absturz neu gestartet.
        /// </summary>
        public static string BuildAgent(string exePath, string userSid) {
            var trigger = new XElement(Ns + "BootTrigger",
                new XElement(Ns + "Enabled", "true"),
                // Dienste wie Netzwerk und Anmeldeinformationen brauchen nach dem Start einen Moment.
                new XElement(Ns + "Delay", "PT1M"));
            return Document(L.T("DataSend: Ordnerüberwachung und Aufträge „bei Anmeldung“, auch ohne angemeldeten Benutzer"), trigger, userSid, true,
                "PT0S", exePath, "/agent /service");
        }

        private static string Document(string description, XElement trigger, string userSid, bool withoutLogon, string timeLimit,
            string exePath, string arguments) {
            var settings = new XElement(Ns + "Settings",
                new XElement(Ns + "MultipleInstancesPolicy", "IgnoreNew"),
                new XElement(Ns + "DisallowStartIfOnBatteries", "false"),
                new XElement(Ns + "StopIfGoingOnBatteries", "false"),
                new XElement(Ns + "AllowHardTerminate", "true"),
                // War der Rechner zur geplanten Zeit aus, läuft der Auftrag beim nächsten Start.
                new XElement(Ns + "StartWhenAvailable", "true"),
                new XElement(Ns + "RunOnlyIfNetworkAvailable", "false"),
                new XElement(Ns + "AllowStartOnDemand", "true"),
                new XElement(Ns + "Enabled", "true"),
                new XElement(Ns + "Hidden", "false"),
                new XElement(Ns + "RunOnlyIfIdle", "false"),
                new XElement(Ns + "WakeToRun", "false"),
                new XElement(Ns + "ExecutionTimeLimit", timeLimit),
                new XElement(Ns + "Priority", "7"));
            if (timeLimit == "PT0S") {
                settings.Add(new XElement(Ns + "RestartOnFailure",
                    new XElement(Ns + "Interval", "PT5M"),
                    new XElement(Ns + "Count", "3")));
            }

            var document = new XDocument(
                new XElement(Ns + "Task", new XAttribute("version", "1.2"),
                    new XElement(Ns + "RegistrationInfo",
                        new XElement(Ns + "Author", "DataSend"),
                        new XElement(Ns + "Description", description)),
                    new XElement(Ns + "Triggers", trigger),
                    new XElement(Ns + "Principals",
                        new XElement(Ns + "Principal", new XAttribute("id", "Author"),
                            new XElement(Ns + "UserId", userSid),
                            // InteractiveToken läuft in der Sitzung des Benutzers; Password auch ohne sie.
                            // In beiden Fällen ist es der Benutzer selbst – nur er kann die mit DPAPI
                            // geschützten Passwörter entschlüsseln.
                            new XElement(Ns + "LogonType", withoutLogon ? "Password" : "InteractiveToken"),
                            new XElement(Ns + "RunLevel", "LeastPrivilege"))),
                    settings,
                    new XElement(Ns + "Actions", new XAttribute("Context", "Author"),
                        new XElement(Ns + "Exec",
                            new XElement(Ns + "Command", exePath),
                            new XElement(Ns + "Arguments", arguments)))));

            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>" + Environment.NewLine + document.ToString();
        }

        private static XElement? BuildTrigger(SendSchedule schedule, string userSid, DateTime today) {
            var time = new TimeSpan(Math.Clamp(schedule.Hour, 0, 23), Math.Clamp(schedule.Minute, 0, 59), 0);
            string start = Boundary(today.Date + time);

            switch (schedule.Kind) {
                case ScheduleKind.Once:
                    return new XElement(Ns + "TimeTrigger",
                        new XElement(Ns + "StartBoundary", Boundary(schedule.OnceDate.Date + time)),
                        new XElement(Ns + "Enabled", "true"));

                case ScheduleKind.Interval: {
                    int minutes = Math.Clamp(schedule.IntervalMinutes, 1, 24 * 60 - 1);
                    return new XElement(Ns + "CalendarTrigger",
                        new XElement(Ns + "Repetition",
                            new XElement(Ns + "Interval", Duration(minutes)),
                            new XElement(Ns + "Duration", "P1D"),
                            new XElement(Ns + "StopAtDurationEnd", "false")),
                        new XElement(Ns + "StartBoundary", start),
                        new XElement(Ns + "Enabled", "true"),
                        new XElement(Ns + "ScheduleByDay", new XElement(Ns + "DaysInterval", "1")));
                }

                case ScheduleKind.Daily:
                    return new XElement(Ns + "CalendarTrigger",
                        new XElement(Ns + "StartBoundary", start),
                        new XElement(Ns + "Enabled", "true"),
                        new XElement(Ns + "ScheduleByDay", new XElement(Ns + "DaysInterval", "1")));

                case ScheduleKind.Weekly: {
                    var days = ScheduleCalculator.WeekOrder.Where(schedule.DaysOfWeek.Contains)
                        .Select(d => new XElement(Ns + d.ToString())).ToList();
                    if (days.Count == 0) {
                        return null;
                    }
                    return new XElement(Ns + "CalendarTrigger",
                        new XElement(Ns + "StartBoundary", start),
                        new XElement(Ns + "Enabled", "true"),
                        new XElement(Ns + "ScheduleByWeek",
                            new XElement(Ns + "DaysOfWeek", days),
                            new XElement(Ns + "WeeksInterval", "1")));
                }

                case ScheduleKind.Monthly: {
                    var days = ScheduleCalculator.NormalizeDays(schedule.DaysOfMonth)
                        .Select(d => new XElement(Ns + "Day", d.ToString(CultureInfo.InvariantCulture))).ToList();
                    if (schedule.LastDayOfMonth) {
                        days.Add(new XElement(Ns + "Day", "Last"));
                    }
                    if (days.Count == 0) {
                        return null;
                    }
                    return new XElement(Ns + "CalendarTrigger",
                        new XElement(Ns + "StartBoundary", start),
                        new XElement(Ns + "Enabled", "true"),
                        new XElement(Ns + "ScheduleByMonth",
                            new XElement(Ns + "DaysOfMonth", days),
                            new XElement(Ns + "Months", AllMonths())));
                }

                case ScheduleKind.MonthlyWeekday: {
                    string week = schedule.WeekOfMonth >= 5 ? "Last" : Math.Clamp(schedule.WeekOfMonth, 1, 4).ToString(CultureInfo.InvariantCulture);
                    return new XElement(Ns + "CalendarTrigger",
                        new XElement(Ns + "StartBoundary", start),
                        new XElement(Ns + "Enabled", "true"),
                        new XElement(Ns + "ScheduleByMonthDayOfWeek",
                            new XElement(Ns + "Weeks", new XElement(Ns + "Week", week)),
                            new XElement(Ns + "DaysOfWeek", new XElement(Ns + schedule.Weekday.ToString())),
                            new XElement(Ns + "Months", AllMonths())));
                }

                // "Bei Anmeldung" und die Ordnerüberwachung übernimmt der Hintergrund-Agent.
                default:
                    return null;
            }
        }

        private static IEnumerable<XElement> AllMonths() {
            return CultureInfo.InvariantCulture.DateTimeFormat.MonthNames.Take(12).Select(m => new XElement(Ns + m));
        }

        private static string Boundary(DateTime value) {
            return value.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
        }

        private static string Duration(int minutes) {
            int hours = minutes / 60;
            int rest = minutes % 60;
            return "PT" + (hours > 0 ? hours + "H" : string.Empty) + (rest > 0 || hours == 0 ? rest + "M" : string.Empty);
        }
    }

    /// <summary>
    /// Trägt Aufträge in die Windows-Aufgabenplanung ein (Ordner "DataSend"), je Auftrag eine
    /// Aufgabe, die <c>DataSend.exe /run=&lt;ID&gt;</c> startet. Braucht keine Administratorrechte.
    /// </summary>
    public static class SchedulerService {
        public const string TaskFolder = "DataSend";
        private const string TaskPrefix = "Job-";

        public static string TaskNameFor(string jobId) {
            return $@"{TaskFolder}\{TaskPrefix}{jobId}";
        }

        /// <summary>True, wenn der Auftrag eine Aufgabe in der Aufgabenplanung haben soll.</summary>
        public static bool NeedsTask(SendJob job) {
            return job.Enabled && !AgentService.HandlesSchedule(job.Schedule.Kind) && job.Schedule.Kind != ScheduleKind.Manual;
        }

        /// <summary>
        /// Bringt die Aufgabenplanung auf den Stand des Auftrags: anlegen bzw. ersetzen, wenn er
        /// aktiv ist und einen Zeitplan hat, sonst entfernen.
        /// </summary>
        public static bool Sync(SendJob job, out string message) {
            if (!NeedsTask(job)) {
                Delete(job.Id);
                message = string.Empty;
                return true;
            }

            string exePath = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule!.FileName;
            string sid;
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent()) {
                sid = identity.User!.Value;
            }

            bool withoutLogon = AppSettingsStore.Current.RunWithoutLogon;
            string? xml = TaskXmlBuilder.Build(job, exePath, sid, DateTime.Today, withoutLogon);
            if (xml == null) {
                Delete(job.Id);
                message = "Der Zeitplan ist unvollständig (kein Tag gewählt).";
                return false;
            }
            if (withoutLogon) {
                return RegisterWithPassword(TaskNameFor(job.Id), xml, out message);
            }

            string file = Path.Combine(Path.GetTempPath(), $"DataSend-Task-{Guid.NewGuid():N}.xml");
            try {
                File.WriteAllText(file, xml, Encoding.Unicode);
                return RunSchtasks($"/Create /TN \"{TaskNameFor(job.Id)}\" /XML \"{file}\" /F", out message);
            } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
                Logger.Error(ex, "SchedulerService.Sync");
                message = ex.Message;
                return false;
            } finally {
                try {
                    File.Delete(file);
                } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
                    // Bleibt im Temp-Ordner liegen; enthält keine Geheimnisse.
                }
            }
        }

        public const string PasswordNeededMessage =
            "Für „auch ohne Anmeldung ausführen“ wird das Windows-Kennwort gebraucht. Bitte den Auftrag in DataSend noch einmal speichern.";

        /// <summary>
        /// Das Windows-Kennwort des Benutzers für Aufgaben, die ohne Anmeldung laufen. Es wird nur
        /// im Speicher gehalten, solange die Oberfläche offen ist, und nirgends abgelegt – Windows
        /// selbst verwahrt es zur Aufgabe.
        /// </summary>
        public static string? WindowsPassword { get; set; }

        public static string AgentTaskName {
            get { return $@"{TaskFolder}\Agent"; }
        }

        private static bool RegisterWithPassword(string taskName, string xml, out string message) {
            if (string.IsNullOrEmpty(WindowsPassword)) {
                message = PasswordNeededMessage;
                return false;
            }
            string user;
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent()) {
                user = identity.Name;
            }
            return RegisterViaCom(taskName, xml, user, WindowsPassword, logonType: 1, out message);
        }

        /// <summary>
        /// Trägt eine Aufgabe über die Schnittstelle der Aufgabenplanung ein. Anders als bei
        /// schtasks.exe steht das Kennwort so nie in einer Befehlszeile.
        /// </summary>
        /// <param name="logonType">1 = mit Kennwort (läuft ohne Anmeldung), 3 = in der Sitzung des Benutzers.</param>
        internal static bool RegisterViaCom(string taskName, string xml, string? user, string? password, int logonType, out string message) {
            try {
                Type? type = Type.GetTypeFromProgID("Schedule.Service");
                if (type == null) {
                    message = "Die Aufgabenplanung ist auf diesem Rechner nicht erreichbar.";
                    return false;
                }
                dynamic service = Activator.CreateInstance(type)!;
                try {
                    service.Connect();
                    dynamic root = service.GetFolder(@"\");
                    try {
                        // 6 = anlegen oder ersetzen. Fehlende Ordner im Namen legt die Aufgabenplanung selbst an.
                        dynamic task = root.RegisterTask(taskName, xml, 6, user, password, logonType, null);
                        System.Runtime.InteropServices.Marshal.FinalReleaseComObject(task);
                    } finally {
                        System.Runtime.InteropServices.Marshal.FinalReleaseComObject(root);
                    }
                } finally {
                    System.Runtime.InteropServices.Marshal.FinalReleaseComObject(service);
                }
                message = string.Empty;
                return true;
            } catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException || ex is UnauthorizedAccessException
                                         || ex is Microsoft.CSharp.RuntimeBinder.RuntimeBinderException || ex is ArgumentException) {
                Logger.Warn($"Aufgabe {taskName} nicht eingetragen: {ex.Message}", "SchedulerService");
                int code = ex.HResult;
                message = code == unchecked((int)0x8007052E) || code == unchecked((int)0x80070056)
                    ? "Windows lehnt das Kennwort ab."
                    : code == unchecked((int)0x80070569)
                        ? "Dem Benutzerkonto fehlt das Recht „Anmelden als Stapelverarbeitungsauftrag“ (Lokale Sicherheitsrichtlinie)."
                        : ex.Message.Trim();
                // Ein falsches Kennwort soll nicht bei jedem weiteren Auftrag erneut probiert werden.
                if (message == "Windows lehnt das Kennwort ab.") {
                    WindowsPassword = null;
                }
                return false;
            }
        }

        /// <summary>Richtet die Aufgabe für den Agenten ohne Anmeldung ein und startet sie.</summary>
        public static bool SyncAgentTask(bool needed, out string message) {
            message = string.Empty;
            if (!needed) {
                RunSchtasks($"/Delete /TN \"{AgentTaskName}\" /F", out _, logFailure: false);
                return true;
            }
            string exePath = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule!.FileName;
            string sid;
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent()) {
                sid = identity.User!.Value;
            }
            if (!RegisterWithPassword(AgentTaskName, TaskXmlBuilder.BuildAgent(exePath, sid), out message)) {
                return false;
            }
            return RunSchtasks($"/Run /TN \"{AgentTaskName}\"", out message);
        }

        /// <summary>True, wenn die Aufgabe für den Agenten eingetragen ist.</summary>
        public static bool IsAgentTaskRegistered() {
            return RunSchtasks($"/Query /TN \"{AgentTaskName}\"", out _, logFailure: false);
        }

        /// <summary>Welche Exe eine eingetragene Aufgabe startet; <c>null</c>, wenn es die Aufgabe nicht gibt.</summary>
        public static string? ExePathOfTask(string taskName) {
            if (!RunSchtasks($"/Query /TN \"{taskName}\" /XML", out string xml, logFailure: false, fullOutput: true)) {
                return null;
            }
            return CommandFromTaskXml(xml);
        }

        internal static string? CommandFromTaskXml(string xml) {
            var match = System.Text.RegularExpressions.Regex.Match(xml, @"<Command>\s*(.*?)\s*</Command>", System.Text.RegularExpressions.RegexOptions.Singleline);
            if (!match.Success) {
                return null;
            }
            string command = System.Net.WebUtility.HtmlDecode(match.Groups[1].Value).Trim().Trim('"');
            return command.Length == 0 ? null : command;
        }

        /// <summary>Entfernt die Aufgabe des Auftrags; fehlt sie, ist das kein Fehler.</summary>
        public static void Delete(string jobId) {
            RunSchtasks($"/Delete /TN \"{TaskNameFor(jobId)}\" /F", out _, logFailure: false);
        }

        /// <summary>Entfernt alles, was DataSend in der Aufgabenplanung eingetragen hat – für die Deinstallation.</summary>
        public static void DeleteAll() {
            foreach (string id in RegisteredJobIds()) {
                Delete(id);
            }
            RunSchtasks($"/Delete /TN \"{AgentTaskName}\" /F", out _, logFailure: false);
        }

        /// <summary>Die IDs aller Aufträge, für die eine Aufgabe eingetragen ist.</summary>
        public static HashSet<string> RegisteredJobIds() {
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!RunSchtasks("/Query /FO CSV /NH", out string output, logFailure: false, fullOutput: true)) {
                return ids;
            }

            string marker = $@"\{TaskFolder}\{TaskPrefix}";
            foreach (string line in output.Split('\n')) {
                int index = line.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                if (index < 0) {
                    continue;
                }
                int start = index + marker.Length;
                int end = line.IndexOf('"', start);
                if (end > start) {
                    ids.Add(line.Substring(start, end - start));
                }
            }
            return ids;
        }

        private static bool RunSchtasks(string arguments, out string message, bool logFailure = true, bool fullOutput = false) {
            try {
                Encoding encoding = ConsoleEncoding();
                var psi = new ProcessStartInfo("schtasks.exe", arguments) {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = encoding,
                    StandardErrorEncoding = encoding
                };

                using (Process process = Process.Start(psi)!) {
                    // Beide Ströme gleichzeitig leeren: Sonst blockiert schtasks, sobald ein Puffer voll ist.
                    Task<string> stderrTask = process.StandardError.ReadToEndAsync();
                    string stdout = process.StandardOutput.ReadToEnd();
                    string stderr = stderrTask.GetAwaiter().GetResult();
                    process.WaitForExit();

                    bool success = process.ExitCode == 0;
                    message = fullOutput && success ? stdout : (string.IsNullOrWhiteSpace(stderr) ? stdout.Trim() : stderr.Trim());
                    if (!success && logFailure) {
                        Logger.Warn($"schtasks beendet mit Code {process.ExitCode}: {message}", "SchedulerService");
                    }
                    return success;
                }
            } catch (Exception ex) {
                Logger.Error(ex, "SchedulerService");
                message = ex.Message;
                return false;
            }
        }

        // schtasks schreibt in der OEM-Codepage der Konsole (850 auf deutschem Windows).
        private static Encoding ConsoleEncoding() {
            try {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
            } catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException) {
                return Encoding.UTF8;
            }
        }
    }
}
