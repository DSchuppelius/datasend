using System.Diagnostics;
using DataSend.Models;
using DataSend.Services;

namespace DataSend {
    /// <summary>
    /// Der Hintergrund-Agent: sitzt im Infobereich, überwacht die Quellordner der Aufträge mit
    /// Ordnerüberwachung und führt beim Start die Aufträge "bei Anmeldung" aus.
    /// </summary>
    internal sealed class WatchAgent : ApplicationContext {
        // Netzlaufwerke melden Änderungen nicht zuverlässig; deshalb zusätzlich regelmäßig nachsehen.
        private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan LogonDelay = TimeSpan.FromSeconds(20);

        private sealed class WatchedJob {
            public SendJob Job = new SendJob();
            public DateTime? DueAt;
            public bool Running;
        }

        /// <summary>
        /// Unsichtbares Fenster, über das Windows den Agenten zum Beenden auffordert – beim Abmelden
        /// und wenn der Installer die Exe ersetzen will. Das Symbol im Infobereich allein nimmt solche
        /// Aufforderungen nicht an; der Installer könnte ein Update dann nicht einspielen.
        /// </summary>
        private sealed class ShutdownWindow : NativeWindow {
            private const int WM_CLOSE = 0x0010;
            private const int WM_QUERYENDSESSION = 0x0011;
            private const int WM_ENDSESSION = 0x0016;
            private readonly Action exit;

            public ShutdownWindow(Action exit) {
                this.exit = exit;
                // WS_POPUP, nie angezeigt; WS_EX_TOOLWINDOW hält es aus Taskleiste und Alt+Tab heraus.
                CreateHandle(new CreateParams { Caption = "DataSend Agent", Style = unchecked((int)0x80000000), ExStyle = 0x80 });
            }

            protected override void WndProc(ref Message m) {
                switch (m.Msg) {
                    case WM_QUERYENDSESSION:
                        m.Result = (IntPtr)1;
                        return;
                    case WM_ENDSESSION:
                        if (m.WParam != IntPtr.Zero) {
                            exit();
                        }
                        m.Result = IntPtr.Zero;
                        return;
                    case WM_CLOSE:
                        exit();
                        return;
                }
                base.WndProc(ref m);
            }
        }

        private readonly object sync = new object();
        private readonly ShutdownWindow shutdownWindow;
        private readonly NotifyIcon trayIcon;
        private readonly System.Windows.Forms.Timer timer;
        private readonly List<FileSystemWatcher> watchers = new List<FileSystemWatcher>();
        private readonly Dictionary<string, WatchedJob> watched = new Dictionary<string, WatchedJob>();
        private readonly CancellationTokenSource shutdown = new CancellationTokenSource();
        private FileSystemWatcher? configWatcher;
        private DateTime? reloadAt;
        private DateTime nextPoll;
        private DateTime? logonRunAt;
        private bool missingTargets;
        private int runningLogonJobs;

        public WatchAgent(bool runLogonJobs) {
            shutdownWindow = new ShutdownWindow(ExitThread);
            var menu = new ContextMenuStrip { Renderer = new UI.ThemedMenuRenderer() };
            menu.Items.Add(L.T("DataSend öffnen"), null, (s, e) => OpenMainWindow());
            menu.Items.Add(L.T("Jetzt nach neuen Dateien sehen"), null, (s, e) => MarkAllDue(DateTime.Now));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(L.T("Überwachung beenden"), null, (s, e) => ExitThread());

            trayIcon = new NotifyIcon {
                Icon = AppIcon.Load(),
                Text = "DataSend",
                ContextMenuStrip = menu,
                Visible = true
            };
            trayIcon.DoubleClick += (s, e) => OpenMainWindow();

            if (runLogonJobs) {
                // Kurz warten: Direkt nach der Anmeldung fehlen oft noch Netzwerk und Netzlaufwerke.
                logonRunAt = DateTime.Now + LogonDelay;
            }

            WatchConfiguration();
            Reload();

            timer = new System.Windows.Forms.Timer { Interval = 2000 };
            timer.Tick += (s, e) => Tick();
            timer.Start();
        }

        private void WatchConfiguration() {
            try {
                Directory.CreateDirectory(AppPaths.DataDirectory);
                configWatcher = new FileSystemWatcher(AppPaths.DataDirectory, Path.GetFileName(AppPaths.JobsFile)) {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                    EnableRaisingEvents = true
                };
                FileSystemEventHandler changed = (s, e) => {
                    lock (sync) {
                        reloadAt = DateTime.Now.AddSeconds(2);
                    }
                };
                configWatcher.Changed += changed;
                configWatcher.Created += changed;
                configWatcher.Renamed += (s, e) => changed(s, e);
            } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) {
                Logger.Warn($"Auftragsdatei wird nicht überwacht: {ex.Message}", "WatchAgent");
            }
        }

        // Liest die Aufträge neu und baut die Überwachung passend dazu auf.
        private void Reload() {
            List<SendJob> jobs = JobStore.LoadAll().Where(j => j.Enabled && j.Schedule.Kind == ScheduleKind.Watch).ToList();
            DateTime now = DateTime.Now;

            lock (sync) {
                foreach (FileSystemWatcher watcher in watchers) {
                    watcher.Dispose();
                }
                watchers.Clear();
                missingTargets = false;

                var previous = new Dictionary<string, WatchedJob>(watched);
                watched.Clear();

                foreach (SendJob job in jobs) {
                    previous.TryGetValue(job.Id, out WatchedJob? old);
                    var entry = new WatchedJob {
                        Job = job,
                        Running = old?.Running ?? false,
                        // Neu aufgenommene Aufträge gleich einmal prüfen: Es kann schon etwas daliegen.
                        DueAt = old != null ? old.DueAt : now.AddSeconds(Math.Max(1, job.Schedule.WatchDelaySeconds))
                    };
                    watched[job.Id] = entry;

                    foreach (FileCollector.WatchTarget target in FileCollector.WatchTargets(job, now)) {
                        FileSystemWatcher? watcher = CreateWatcher(target, job.Id);
                        if (watcher != null) {
                            watchers.Add(watcher);
                        } else {
                            missingTargets = true;
                        }
                    }
                }

                nextPoll = now + PollInterval;
                reloadAt = null;
            }

            int folders;
            lock (sync) {
                folders = watchers.Count;
            }
            trayIcon.Text = jobs.Count == 0
                ? "DataSend"
                : Truncate(L.T($"DataSend – {jobs.Count} Auftrag/Aufträge, {folders} Ordner überwacht"), 63);
            Logger.Info($"Überwachung: {jobs.Count} Aufträge, {folders} Ordner.", "WatchAgent");
        }

        private FileSystemWatcher? CreateWatcher(FileCollector.WatchTarget target, string jobId) {
            try {
                if (!Directory.Exists(target.Directory)) {
                    Logger.Warn($"Ordner nicht erreichbar, wird später erneut versucht: {target.Directory}", "WatchAgent");
                    return null;
                }

                var watcher = new FileSystemWatcher(target.Directory, target.Filter) {
                    IncludeSubdirectories = target.Recurse,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
                    InternalBufferSize = 64 * 1024
                };
                FileSystemEventHandler onChange = (s, e) => MarkDue(jobId);
                watcher.Created += onChange;
                watcher.Changed += onChange;
                watcher.Renamed += (s, e) => MarkDue(jobId);
                // Bei einem Pufferüberlauf gehen Ereignisse verloren; dann einfach nachsehen.
                watcher.Error += (s, e) => MarkDue(jobId);
                watcher.EnableRaisingEvents = true;
                return watcher;
            } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) {
                Logger.Warn($"Ordner lässt sich nicht überwachen: {target.Directory} ({ex.Message})", "WatchAgent");
                return null;
            }
        }

        // Jede Änderung schiebt den Versand hinaus, bis im Ordner Ruhe eingekehrt ist.
        private void MarkDue(string jobId) {
            lock (sync) {
                if (watched.TryGetValue(jobId, out WatchedJob? entry)) {
                    entry.DueAt = DateTime.Now.AddSeconds(Math.Max(1, entry.Job.Schedule.WatchDelaySeconds));
                }
            }
        }

        private void MarkAllDue(DateTime when) {
            lock (sync) {
                foreach (WatchedJob entry in watched.Values) {
                    if (!entry.DueAt.HasValue || entry.DueAt.Value > when) {
                        entry.DueAt = when;
                    }
                }
            }
        }

        private void Tick() {
            DateTime now = DateTime.Now;
            bool reload;
            var due = new List<WatchedJob>();

            lock (sync) {
                reload = reloadAt.HasValue && reloadAt.Value <= now;
            }
            if (reload) {
                Reload();
            }

            if (logonRunAt.HasValue && logonRunAt.Value <= now) {
                logonRunAt = null;
                RunLogonJobs();
            }

            lock (sync) {
                if (now >= nextPoll) {
                    nextPoll = now + PollInterval;
                    if (missingTargets) {
                        reloadAt = now;
                    }
                    foreach (WatchedJob entry in watched.Values) {
                        entry.DueAt ??= now;
                    }
                }

                foreach (WatchedJob entry in watched.Values) {
                    if (!entry.Running && entry.DueAt.HasValue && entry.DueAt.Value <= now) {
                        entry.Running = true;
                        entry.DueAt = null;
                        due.Add(entry);
                    }
                }

                // Ohne Arbeit braucht es keinen Agenten; der Autostart ist dann schon ausgetragen.
                if (watched.Count == 0 && !logonRunAt.HasValue && runningLogonJobs == 0) {
                    ExitThread();
                    return;
                }
            }

            foreach (WatchedJob entry in due) {
                _ = RunAsync(entry.Job, () => {
                    lock (sync) {
                        entry.Running = false;
                    }
                });
            }
        }

        private void RunLogonJobs() {
            foreach (SendJob job in JobStore.LoadAll().Where(j => j.Enabled && j.Schedule.Kind == ScheduleKind.AtLogon)) {
                Interlocked.Increment(ref runningLogonJobs);
                _ = RunAsync(job, () => Interlocked.Decrement(ref runningLogonJobs));
            }
        }

        private async Task RunAsync(SendJob job, Action finished) {
            try {
                AppSettings settings = AppSettingsStore.Load();
                var runner = new JobRunner(new SmtpMailTransport(), settings);
                RunHistoryEntry result = await Task.Run(
                    () => runner.RunAsync(job, new RunOptions { Unattended = true }, null, shutdown.Token)).ConfigureAwait(true);

                if (result.Status == RunStatus.Error && settings.NotifyOnError && !shutdown.IsCancellationRequested) {
                    trayIcon.ShowBalloonTip(10000, L.T($"DataSend: „{job.Name}“ fehlgeschlagen"), Truncate(L.T(result.Message), 250), ToolTipIcon.Error);
                }
            } catch (Exception ex) {
                Logger.Error(ex, "WatchAgent.RunAsync");
            } finally {
                finished();
            }
        }

        private static void OpenMainWindow() {
            try {
                string exePath = Environment.ProcessPath ?? Application.ExecutablePath;
                Process.Start(new ProcessStartInfo(exePath) { UseShellExecute = false })?.Dispose();
            } catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException) {
                Logger.Error(ex, "WatchAgent.OpenMainWindow");
            }
        }

        private static string Truncate(string text, int length) {
            return text.Length <= length ? text : text.Substring(0, length - 1) + "…";
        }

        protected override void ExitThreadCore() {
            shutdown.Cancel();
            timer?.Stop();
            trayIcon.Visible = false;
            base.ExitThreadCore();
        }

        protected override void Dispose(bool disposing) {
            if (disposing) {
                timer?.Dispose();
                configWatcher?.Dispose();
                lock (sync) {
                    foreach (FileSystemWatcher watcher in watchers) {
                        watcher.Dispose();
                    }
                    watchers.Clear();
                }
                trayIcon.Dispose();
                shutdownWindow.DestroyHandle();
                shutdown.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>Das Anwendungssymbol, das als Ressource in der Exe steckt.</summary>
    internal static class AppIcon {
        public static Icon Load() {
            using (Stream? stream = typeof(AppIcon).Assembly.GetManifestResourceStream("DataSend.app.ico")) {
                return stream != null ? new Icon(stream) : SystemIcons.Application;
            }
        }
    }
}
