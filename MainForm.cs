using System.Diagnostics;
using DataSend.Pages;
using DataSend.Services;
using DataSend.UI;

namespace DataSend {
    /// <summary>
    /// Hauptfenster: Sidebar mit den Seiten Übersicht, Aufträge, Protokoll und Einstellungen.
    /// </summary>
    internal sealed class MainForm : FuturisticForm {
        private enum Page {
            Overview,
            Jobs,
            History,
            Settings
        }

        private readonly OverviewPage overviewPage;
        private readonly JobsPage jobsPage;
        private readonly HistoryPage historyPage;
        private readonly SettingsPage settingsPage;
        private readonly Panel footerPanel;
        private Panel updateSeparator = null!;
        private LinkLabel updateLink = null!;
        private UpdateInfo? availableUpdate;
        private bool updating;
        private readonly System.Windows.Forms.Timer refreshTimer;
        private NavItem? navOverview;
        private NavItem? navJobs;
        private NavItem? navHistory;
        private NavItem? navSettings;
        private Page currentPage = Page.Overview;

        public MainForm() {
            Text = "DataSend";
            Font = Ui.BaseFont;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(802, 677);
            StartPosition = FormStartPosition.CenterScreen;
            Icon = AppIcon.Load();

            EnableSidebar = true;
            EnableMaximizeButton = true;
            AllowResize = true;
            ResizeMinimum = new Size(880, 640);
            CaptionSubtitle = "Dateien zeitgesteuert versenden und übertragen";

            overviewPage = new OverviewPage();
            jobsPage = new JobsPage { Visible = false };
            historyPage = new HistoryPage { Visible = false };
            settingsPage = new SettingsPage { Visible = false };
            footerPanel = BuildFooter();

            Controls.Add(overviewPage);
            Controls.Add(jobsPage);
            Controls.Add(historyPage);
            Controls.Add(settingsPage);
            Controls.Add(footerPanel);
            FooterControl = footerPanel;

            // Das Logo steckt bereits als Anwendungssymbol in der Exe.
            using (var logo = new Icon(Icon, 128, 128)) {
                SidebarLogo = logo.ToBitmap();
            }
            using (var small = new Icon(Icon, 32, 32)) {
                AppTheme.BrandImage = small.ToBitmap();
            }

            jobsPage.JobsChanged += (s, e) => overviewPage.RefreshData();
            jobsPage.RunFinished += (s, e) => {
                overviewPage.RefreshData();
                historyPage.RefreshData();
            };
            overviewPage.OpenJobsRequested += (s, e) => ShowPage(Page.Jobs);
            overviewPage.OpenSettingsRequested += (s, e) => ShowPage(Page.Settings);
            settingsPage.RestartRequested += (s, e) => Restart();
            settingsPage.UpdateCheckRequested += (s, e) => CheckForUpdate(manual: true);
            settingsPage.Saved += (s, e) => {
                // Das Design kann geändert worden sein – geöffnete Seiten direkt anpassen.
                ReapplyTheme();
                overviewPage.RefreshData();
            };

            // Läufe aus Aufgabenplanung und Agent erscheinen so auch im offenen Fenster.
            refreshTimer = new System.Windows.Forms.Timer { Interval = 30000 };
            refreshTimer.Tick += (s, e) => RefreshCurrentPage();
        }

        private Panel BuildFooter() {
            var panel = new Panel { Dock = DockStyle.Bottom, Size = new Size(802, 44) };
            var flow = new FlowLayoutPanel {
                Dock = DockStyle.Fill,
                Padding = new Padding(18, 13, 0, 0),
                WrapContents = false
            };
            var footerFont = Dpi.Font("Segoe UI", 9.75F);

            flow.Controls.Add(new Label { AutoSize = true, Font = footerFont, Margin = Padding.Empty, Text = "Daniel Jörg Schuppelius" });
            flow.Controls.Add(new Panel { Size = new Size(1, 18), Margin = new Padding(14, 0, 14, 0), Tag = "separator" });

            var webLink = new LinkLabel { AutoSize = true, Font = footerFont, Margin = Padding.Empty, Text = "schuppelius.org", TabStop = true };
            webLink.LinkClicked += (s, e) => OpenShell("https://schuppelius.org");
            flow.Controls.Add(webLink);
            flow.Controls.Add(new Panel { Size = new Size(1, 18), Margin = new Padding(14, 0, 14, 0), Tag = "separator" });

            var mailLink = new LinkLabel { AutoSize = true, Font = footerFont, Margin = Padding.Empty, Text = "info@schuppelius.org", TabStop = true };
            mailLink.LinkClicked += (s, e) => OpenShell($"mailto:{mailLink.Text}?subject=Anfrage");
            flow.Controls.Add(mailLink);

            // Erscheint nur, wenn auf GitHub eine neuere Version liegt.
            updateSeparator = new Panel { Size = new Size(1, 18), Margin = new Padding(14, 0, 14, 0), Tag = "separator", Visible = false };
            updateLink = new LinkLabel { AutoSize = true, Font = footerFont, Margin = Padding.Empty, TabStop = true, Visible = false };
            updateLink.LinkClicked += (s, e) => InstallUpdate();
            flow.Controls.Add(updateSeparator);
            flow.Controls.Add(updateLink);

            panel.Controls.Add(flow);
            return panel;
        }

        /// <param name="manual">Vom Benutzer angestoßen: Dann gibt es auch eine Antwort, wenn nichts Neues da ist.</param>
        private async void CheckForUpdate(bool manual = false) {
            // Mit umgelenkter Ablage (Tests, Zweitkonfiguration) bleibt die Anwendung für sich.
            if (!manual && (!AppSettingsStore.Current.CheckForUpdates || AppPaths.IsOverridden)) {
                return;
            }
            UpdateInfo? update;
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15))) {
                update = await UpdateChecker.CheckAsync(UpdateChecker.CurrentVersion, timeout.Token);
            }
            if (IsDisposed) {
                return;
            }
            if (update == null) {
                if (manual) {
                    AppDialog.Show(this, $"Es gibt keine neuere Version als {UpdateChecker.CurrentVersion} – oder GitHub ist gerade nicht erreichbar.",
                        "Update", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return;
            }
            availableUpdate = update;
            updateLink.Text = $"Version {update.Version} ist verfügbar";
            updateSeparator.Visible = true;
            updateLink.Visible = true;
            if (manual) {
                InstallUpdate();
            }
        }

        // Die installierte Fassung holt sich den Installer selbst; die einzelne Exe führt zur Release-Seite.
        private async void InstallUpdate() {
            UpdateInfo? update = availableUpdate;
            if (update == null || updating) {
                return;
            }
            if (update.InstallerUrl.Length == 0 || !UpdateInstaller.IsInstalledCopy()) {
                OpenShell(update.Url);
                return;
            }
            if (jobsPage.IsBusy) {
                AppDialog.Show(this, "Es wird gerade gesendet. Bitte das Update danach starten.", "Update", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            DialogResult answer = AppDialog.Show(this,
                $"Version {update.Version} jetzt herunterladen und installieren?\r\n\r\n" +
                "DataSend wird dafür kurz geschlossen und startet danach wieder. Aufträge und Einstellungen bleiben erhalten.\r\n\r\n" +
                "„Nein“ öffnet stattdessen die Seite mit den Änderungen.",
                "Update", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (answer == DialogResult.No) {
                OpenShell(update.Url);
            }
            if (answer != DialogResult.Yes) {
                return;
            }

            updating = true;
            string linkText = updateLink.Text;
            try {
                var progress = new Progress<int>(percent => {
                    if (!IsDisposed) {
                        updateLink.Text = percent >= 0 ? $"Update wird geladen … {percent} %" : "Update wird geladen …";
                    }
                });
                string installer;
                using (var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(15))) {
                    CancellationToken token = timeout.Token;
                    installer = await Task.Run(() => UpdateInstaller.DownloadAsync(update, progress, token));
                }
                if (IsDisposed) {
                    return;
                }
                UpdateInstaller.Launch(installer);
                Close();
            } catch (Exception ex) when (ex is IOException || ex is HttpRequestException || ex is InvalidOperationException || ex is OperationCanceledException
                                         || ex is UnauthorizedAccessException || ex is System.ComponentModel.Win32Exception) {
                Logger.Warn($"Update nicht installiert: {ex.Message}", "MainForm");
                if (IsDisposed) {
                    return;
                }
                updateLink.Text = linkText;
                string reason = ex is OperationCanceledException ? "Das Herunterladen hat zu lange gedauert." : ex.Message;
                AppDialog.Show(this, $"Das Update ließ sich nicht installieren:\r\n\r\n{reason}\r\n\r\nDie neue Version steht auch auf der Release-Seite bereit.",
                    "Update", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            } finally {
                updating = false;
            }
        }

        // Für Einstellungen, die erst beim Start wirken (Sprache).
        private void Restart() {
            string? exe = Environment.ProcessPath;
            if (exe == null || jobsPage.IsBusy) {
                return;
            }
            try {
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })?.Dispose();
            } catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException) {
                AppDialog.Show(this, $"DataSend ließ sich nicht neu starten: {ex.Message}", "Fehler", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            Close();
        }

        /// <summary>
        /// Beim Start: Zeigen Aufgabenplanung oder Autostart noch auf eine andere Exe, werden sie auf
        /// diese umgestellt; und ein Agent, der laufen sollte, wird gestartet.
        /// </summary>
        private async void CheckRegistrations() {
            if (AppPaths.IsOverridden) {
                return;
            }
            string? elsewhere = await Task.Run(JobActivation.RegisteredElsewhere);
            if (IsDisposed) {
                return;
            }
            if (elsewhere == null) {
                // Nach einem Update oder einem Absturz läuft der Agent nicht mehr; hier kommt er wieder.
                await Task.Run(() => AgentService.Sync(JobStore.LoadAll(), out _));
                return;
            }

            // Gibt es die andere Exe noch, ist der Wechsel eine Entscheidung; ist sie weg, laufen die Aufgaben ins Leere.
            if (File.Exists(elsewhere)) {
                DialogResult answer = AppDialog.Show(this,
                    "Die geplanten Aufgaben starten DataSend noch von einem anderen Ort:\r\n\r\n" + elsewhere +
                    "\r\n\r\nAuf dieses Programm umstellen?\r\n\r\n" + Environment.ProcessPath,
                    "DataSend", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes) {
                    return;
                }
            }
            JobsPage.EnsureWindowsPassword(this);
            List<string> problems = await Task.Run(JobActivation.ReapplyAll);
            if (IsDisposed) {
                return;
            }
            jobsPage.RefreshData();
            if (problems.Count > 0) {
                AppDialog.Show(this, "Beim Eintragen der Aufgaben gab es Probleme:\r\n\r\n" + string.Join("\r\n", problems), "DataSend",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OpenShell(string target) {
            try {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
            } catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException) {
                AppDialog.Show(this, $"Lässt sich nicht öffnen: {ex.Message}", "Fehler", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        protected override void OnLoad(EventArgs e) {
            base.OnLoad(e);
            CheckForUpdate();
            navOverview = AddNavItem(IconKind.Home, "Übersicht", (s, ev) => ShowPage(Page.Overview));
            navJobs = AddNavItem(IconKind.Mail, "Aufträge", (s, ev) => ShowPage(Page.Jobs));
            navHistory = AddNavItem(IconKind.Document, "Protokoll", (s, ev) => ShowPage(Page.History));
            navSettings = AddNavItem(IconKind.Gear, "Einstellungen", (s, ev) => ShowPage(Page.Settings));

            ShowPage(Page.Overview);
            CenterToScreen();
            refreshTimer.Start();
            CheckRegistrations();
        }

        private void ShowPage(Page page) {
            if (currentPage == Page.Settings && page != Page.Settings && !settingsPage.ConfirmLeave()) {
                SelectNavItem(navSettings);
                return;
            }

            currentPage = page;
            overviewPage.Visible = page == Page.Overview;
            jobsPage.Visible = page == Page.Jobs;
            historyPage.Visible = page == Page.History;
            settingsPage.Visible = page == Page.Settings;

            switch (page) {
                case Page.Jobs: SelectNavItem(navJobs); break;
                case Page.History: SelectNavItem(navHistory); break;
                case Page.Settings: SelectNavItem(navSettings); break;
                default: SelectNavItem(navOverview); break;
            }

            if (page == Page.Settings) {
                settingsPage.EnsureLoaded();
            } else {
                RefreshCurrentPage();
            }
        }

        private void RefreshCurrentPage() {
            switch (currentPage) {
                case Page.Overview: overviewPage.RefreshData(); break;
                case Page.Jobs: jobsPage.RefreshData(); break;
                case Page.History: historyPage.RefreshData(); break;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e) {
            if (jobsPage.IsBusy) {
                DialogResult answer = AppDialog.Show(this,
                    "Es wird gerade gesendet. Wirklich schließen? Der laufende Versand wird abgebrochen.",
                    "DataSend", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (answer != DialogResult.Yes) {
                    e.Cancel = true;
                    return;
                }
                jobsPage.CancelRun();
            }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing) {
            if (disposing) {
                refreshTimer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
