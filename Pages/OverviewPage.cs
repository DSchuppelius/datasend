using DataSend.Models;
using DataSend.Services;
using DataSend.UI;

namespace DataSend.Pages {
    /// <summary>Zuordnung der Laufergebnisse zu Icon und Farbe der Tabellen.</summary>
    internal static class StatusMap {
        public static StatusKind For(RunStatus status) {
            switch (status) {
                case RunStatus.Success: return StatusKind.Success;
                case RunStatus.Skipped: return StatusKind.Skipped;
                case RunStatus.Warning: return StatusKind.Warning;
                default: return StatusKind.Error;
            }
        }

        public static string Text(RunStatus status) {
            switch (status) {
                case RunStatus.Success: return "Gesendet";
                case RunStatus.Skipped: return "Übersprungen";
                case RunStatus.Warning: return "Gesendet, mit Hinweisen";
                default: return "Fehler";
            }
        }
    }

    /// <summary>Startseite: was als Nächstes rausgeht und was zuletzt passiert ist.</summary>
    internal sealed class OverviewPage : PagePanel {
        private enum Hint {
            None,
            OpenSettings,
            OpenJobs,
            StartAgent
        }

        private readonly Label heroLabel;
        private readonly Label statusLabel;
        private readonly StatCard statNext;
        private readonly StatCard statLast;
        private readonly StatCard statSent;
        private readonly IconLabel infoLine;
        private readonly ThemedListView upcomingList;
        private readonly ThemedListView activityList;
        private Hint hint;
        private int refreshVersion;

        public event EventHandler? OpenJobsRequested;
        public event EventHandler? OpenSettingsRequested;

        public OverviewPage() {
            Size = new Size(802, 633);
            Dock = DockStyle.Fill;
            Font = Ui.BaseFont;

            var header = Ui.Label(this, "Übersicht", 20, 14, 767);
            header.Font = Ui.HeaderFont;
            header.Height = 20;
            header.Anchor = Ui.AnchorTop;

            heroLabel = Ui.Label(this, "Kein aktiver Auftrag", 16, 32, 771);
            heroLabel.Font = Ui.HeroFont;
            heroLabel.Height = 48;
            heroLabel.Anchor = Ui.AnchorTop;

            statusLabel = Ui.Label(this, string.Empty, 21, 80, 766, subtle: true);
            statusLabel.Font = Ui.SubtitleFont;
            statusLabel.Height = 22;
            statusLabel.Anchor = Ui.AnchorTop;

            var stats = new TableLayoutPanel {
                Location = new Point(24, 112),
                Size = new Size(763, 46),
                Anchor = Ui.AnchorTop,
                ColumnCount = 3,
                RowCount = 1,
                Margin = Padding.Empty
            };
            for (int i = 0; i < 3; i++) {
                stats.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33333F));
            }
            stats.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            statNext = new StatCard { Caption = "Nächster Versand", Value = "–", Dock = DockStyle.Fill, Margin = new Padding(0, 0, 9, 0) };
            statLast = new StatCard { Caption = "Letzter Versand", Value = "–", Dock = DockStyle.Fill, LeadingRule = true, Margin = new Padding(5, 0, 5, 0) };
            statSent = new StatCard { Caption = "Gesendet in 30 Tagen", Value = "0 Dateien", Dock = DockStyle.Fill, LeadingRule = true, Margin = new Padding(9, 0, 0, 0) };
            stats.Controls.Add(statNext, 0, 0);
            stats.Controls.Add(statLast, 1, 0);
            stats.Controls.Add(statSent, 2, 0);
            Controls.Add(stats);

            infoLine = new IconLabel {
                Location = new Point(24, 166),
                Size = new Size(763, 22),
                Anchor = Ui.AnchorTop,
                Font = Ui.BaseFont,
                Visible = false
            };
            infoLine.Click += (s, e) => FollowHint();
            Controls.Add(infoLine);

            var upcomingCard = new CardPanel {
                Title = "Anstehende Sendungen",
                Location = new Point(4, 196),
                Size = new Size(799, 186),
                Anchor = Ui.AnchorTop
            };
            upcomingList = Ui.ListInCard(upcomingCard,
                ("Auftrag", 230, HorizontalAlignment.Left),
                ("Zeitplan", 300, HorizontalAlignment.Left),
                ("Nächster Lauf", 190, HorizontalAlignment.Left));
            upcomingList.FillColumn = 1;
            upcomingList.ShowSelection = false;
            upcomingList.DoubleClick += (s, e) => OpenJobsRequested?.Invoke(this, EventArgs.Empty);
            Controls.Add(upcomingCard);

            var activityCard = new CardPanel {
                Title = "Letzte Aktivität",
                Location = new Point(4, 390),
                Size = new Size(799, 239),
                Anchor = Ui.AnchorAll
            };
            activityList = Ui.ListInCard(activityCard,
                ("Zeit", 170, HorizontalAlignment.Left),
                ("Auftrag", 200, HorizontalAlignment.Left),
                ("Ergebnis", 380, HorizontalAlignment.Left));
            activityList.ShowSelection = false;
            activityList.ShowItemToolTips = true;
            Controls.Add(activityCard);
        }

        public void RefreshData() {
            DateTime now = DateTime.Now;
            List<SendJob> jobs = JobStore.LoadAll();
            List<RunHistoryEntry> history = HistoryStore.LoadAll();
            List<SendJob> active = jobs.Where(j => j.Enabled).ToList();

            heroLabel.Text = active.Count == 0 ? "Kein aktiver Auftrag"
                : active.Count == 1 ? "1 aktiver Auftrag"
                : $"{active.Count} aktive Aufträge";

            var upcoming = active
                .Where(j => j.Schedule.Kind != ScheduleKind.Manual)
                .Select(j => new { Job = j, Next = ScheduleCalculator.NextRun(j.Schedule, now) })
                .OrderBy(x => x.Next ?? DateTime.MaxValue)
                .ThenBy(x => x.Job.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            var next = upcoming.FirstOrDefault(x => x.Next.HasValue);
            int watching = active.Count(j => j.Schedule.Kind == ScheduleKind.Watch);
            if (next != null) {
                statusLabel.Text = $"Als Nächstes: {next.Job.Name} – {ScheduleCalculator.FormatWhen(next.Next, now)}";
            } else if (watching > 0) {
                statusLabel.Text = watching == 1 ? "Ein Ordner wird überwacht." : $"{watching} Aufträge überwachen Ordner.";
            } else {
                statusLabel.Text = "Kein Versand geplant.";
            }
            statNext.Value = next != null ? ScheduleCalculator.FormatWhen(next.Next, now) : "–";

            RunHistoryEntry? lastSent = history.FirstOrDefault(h => h.Status == RunStatus.Success || h.Status == RunStatus.Warning);
            statLast.Value = lastSent != null ? ScheduleCalculator.FormatWhen(lastSent.StartTime, now) : "–";

            int files = history.Where(h => h.StartTime >= now.AddDays(-30) && h.Status != RunStatus.Error).Sum(h => h.Files.Count);
            statSent.Value = files == 1 ? "1 Datei" : $"{files} Dateien";

            upcomingList.BeginUpdate();
            upcomingList.Items.Clear();
            foreach (var entry in upcoming) {
                bool watch = entry.Job.Schedule.Kind == ScheduleKind.Watch;
                var item = new ListViewItem(entry.Job.Name) { Tag = watch ? StatusKind.Running : StatusKind.Pending };
                item.SubItems.Add(ScheduleCalculator.Describe(entry.Job.Schedule));
                item.SubItems.Add(watch ? "bei Änderung"
                    : entry.Job.Schedule.Kind == ScheduleKind.AtLogon ? "bei Anmeldung"
                    : ScheduleCalculator.FormatWhen(entry.Next, now));
                upcomingList.Items.Add(item);
            }
            upcomingList.EndUpdate();
            upcomingList.FitColumns();

            activityList.BeginUpdate();
            activityList.Items.Clear();
            foreach (RunHistoryEntry entry in history.Take(50)) {
                var item = new ListViewItem(entry.StartTime.ToString("dd.MM.yyyy HH:mm")) {
                    Tag = StatusMap.For(entry.Status),
                    ToolTipText = L.T(entry.Message)
                };
                item.SubItems.Add(entry.JobName);
                item.SubItems.Add(entry.Message);
                activityList.Items.Add(item);
            }
            activityList.EndUpdate();
            activityList.FitColumns();

            UpdateHint(jobs, active, history);
        }

        // Zeigt den dringendsten Hinweis; die Abfrage der Aufgabenplanung läuft nebenher.
        private void UpdateHint(List<SendJob> jobs, List<SendJob> active, List<RunHistoryEntry> history) {
            int version = ++refreshVersion;

            if (!AppSettingsStore.Current.IsSmtpConfigured) {
                ShowHint(Hint.OpenSettings, IconKind.Warning, Tone.Warning,
                    "Der Postausgangsserver ist noch nicht eingerichtet – hier klicken, um die Einstellungen zu öffnen.");
                return;
            }
            if (jobs.Count == 0) {
                ShowHint(Hint.OpenJobs, IconKind.Info, Tone.Accent, "Noch kein Auftrag angelegt – hier klicken, um den ersten anzulegen.");
                return;
            }
            if (active.Any(j => j.Schedule.Kind == ScheduleKind.Watch) && !AgentService.IsRunning()) {
                ShowHint(Hint.StartAgent, IconKind.Warning, Tone.Warning, "Die Ordnerüberwachung läuft nicht – hier klicken, um sie zu starten.");
                return;
            }

            RunHistoryEntry? last = history.FirstOrDefault();
            if (last != null && last.Status == RunStatus.Error) {
                ShowHint(Hint.None, IconKind.ErrorCircle, Tone.Error, $"Letzter Lauf fehlgeschlagen – {last.JobName}: {last.Message}");
            } else {
                ShowHint(Hint.None, IconKind.None, Tone.Muted, string.Empty);
            }

            List<SendJob> scheduled = active.Where(SchedulerService.NeedsTask).ToList();
            if (scheduled.Count == 0) {
                return;
            }
            Task.Run(SchedulerService.RegisteredJobIds).ContinueWith(task => {
                if (version != refreshVersion || IsDisposed || task.IsFaulted) {
                    return;
                }
                int missing = scheduled.Count(j => !task.Result.Contains(j.Id));
                if (missing > 0) {
                    ShowHint(Hint.OpenJobs, IconKind.Warning, Tone.Warning, missing == 1
                        ? "Für einen Auftrag fehlt die Aufgabe in der Windows-Aufgabenplanung – Auftrag öffnen und speichern."
                        : $"Für {missing} Aufträge fehlt die Aufgabe in der Windows-Aufgabenplanung – Aufträge öffnen und speichern.");
                }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private void ShowHint(Hint kind, IconKind icon, Tone tone, string text) {
            hint = kind;
            infoLine.Icon = icon;
            infoLine.Tone = tone;
            infoLine.Text = text;
            infoLine.Cursor = kind == Hint.None ? Cursors.Default : Cursors.Hand;
            infoLine.Visible = text.Length > 0;
        }

        private void FollowHint() {
            switch (hint) {
                case Hint.OpenSettings:
                    OpenSettingsRequested?.Invoke(this, EventArgs.Empty);
                    break;
                case Hint.OpenJobs:
                    OpenJobsRequested?.Invoke(this, EventArgs.Empty);
                    break;
                case Hint.StartAgent:
                    if (!AgentService.Sync(JobStore.LoadAll(), out string message)) {
                        AppDialog.Show(FindForm(), $"Die Ordnerüberwachung ließ sich nicht starten: {message}", "DataSend",
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                    ShowHint(Hint.None, IconKind.None, Tone.Muted, string.Empty);
                    break;
            }
        }
    }
}
