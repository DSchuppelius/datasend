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
        private string updateUrl = UpdateChecker.ReleasesPage;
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
            var footerFont = new Font("Segoe UI", 9.75F);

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
            updateLink.LinkClicked += (s, e) => OpenShell(updateUrl);
            flow.Controls.Add(updateSeparator);
            flow.Controls.Add(updateLink);

            panel.Controls.Add(flow);
            return panel;
        }

        private async void CheckForUpdate() {
            // Mit umgelenkter Ablage (Tests, Zweitkonfiguration) bleibt die Anwendung für sich.
            if (!AppSettingsStore.Current.CheckForUpdates || AppPaths.IsOverridden) {
                return;
            }
            UpdateInfo? update;
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15))) {
                update = await UpdateChecker.CheckAsync(UpdateChecker.CurrentVersion, timeout.Token);
            }
            if (update == null || IsDisposed) {
                return;
            }
            updateUrl = update.Url;
            updateLink.Text = $"Version {update.Version} ist verfügbar";
            updateSeparator.Visible = true;
            updateLink.Visible = true;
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
