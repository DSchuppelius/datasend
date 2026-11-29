using System.Text;
using DataSend.Models;
using DataSend.Services;
using DataSend.Services.Transfers;
using DataSend.UI;

namespace DataSend.Pages {
    /// <summary>Liste der Sendeaufträge mit Anlegen, Bearbeiten, Vorschau und sofortigem Versand.</summary>
    internal sealed class JobsPage : PagePanel {
        private readonly ThemedListView jobList;
        private readonly Label statusLabel;
        private readonly NeonProgressBar progressBar;
        private readonly ThemedButton sendButton;
        private readonly ThemedButton previewButton;
        private readonly ThemedButton newButton;
        private readonly ThemedButton editButton;
        private readonly ThemedButton duplicateButton;
        private readonly ThemedButton deleteButton;
        private readonly ThemedButton importButton;
        private readonly ThemedButton exportButton;
        private readonly ThemedButton sentButton;
        private List<SendJob> jobs = new List<SendJob>();
        private HashSet<string>? registeredTasks;
        private CancellationTokenSource? runCancellation;
        private int refreshVersion;

        /// <summary>Ein Auftrag wurde angelegt, geändert oder gelöscht.</summary>
        public event EventHandler? JobsChanged;

        /// <summary>Ein von Hand gestarteter Lauf ist beendet.</summary>
        public event EventHandler? RunFinished;

        public JobsPage() {
            Size = new Size(802, 633);
            Dock = DockStyle.Fill;
            Font = Ui.BaseFont;

            Ui.PageHeader(this, "Aufträge", "Welche Dateien wann wohin gehen.");

            exportButton = Ui.Button(this, "Exportieren …", 116);
            exportButton.Size = new Size(116, 28);
            exportButton.Location = new Point(671, 18);
            exportButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            exportButton.Click += (s, e) => ExportJobs();

            importButton = Ui.Button(this, "Importieren …", 116);
            importButton.Size = new Size(116, 28);
            importButton.Location = new Point(547, 18);
            importButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            importButton.Click += (s, e) => ImportJobs();
            sentButton = Ui.Button(this, "Gesendet …", 116);
            sentButton.Size = new Size(116, 28);
            sentButton.Location = new Point(423, 18);
            sentButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            var sentMenu = new ContextMenuStrip();
            sentMenu.Items.Add(L.T("Alles erneut senden (Merkliste leeren)"), null, (s, e) => ForgetSent());
            sentMenu.Items.Add(L.T("Vorhandene Dateien als gesendet vermerken"), null, (s, e) => MarkSent());
            sentButton.Click += (s, e) => sentMenu.Show(sentButton, new Point(0, sentButton.Height));
            // Die Überschrift reicht über die ganze Breite und läge sonst über den Buttons.
            exportButton.BringToFront();
            importButton.BringToFront();
            sentButton.BringToFront();

            var card = new CardPanel {
                Location = new Point(4, 76),
                Size = new Size(799, 478),
                Anchor = Ui.AnchorAll
            };
            jobList = Ui.ListInCard(card,
                ("Auftrag", 170, HorizontalAlignment.Left),
                ("Ziel", 190, HorizontalAlignment.Left),
                ("Zeitplan", 190, HorizontalAlignment.Left),
                ("Nächster Lauf", 126, HorizontalAlignment.Left),
                ("Letzter Lauf", 116, HorizontalAlignment.Left));
            jobList.FillColumn = 2;
            jobList.ShowItemToolTips = true;
            jobList.SelectedIndexChanged += (s, e) => UpdateButtons();
            jobList.DoubleClick += (s, e) => EditSelected();
            jobList.KeyDown += (s, e) => {
                if (e.KeyCode == Keys.Delete) {
                    DeleteSelected();
                } else if (e.KeyCode == Keys.Enter) {
                    EditSelected();
                }
            };
            Controls.Add(card);

            statusLabel = Ui.Label(this, string.Empty, 24, 560, 763, subtle: true);
            statusLabel.Anchor = Ui.AnchorBottom;

            progressBar = new NeonProgressBar {
                Location = new Point(24, 582),
                Size = new Size(763, 4),
                Anchor = Ui.AnchorBottom,
                Visible = false
            };
            Controls.Add(progressBar);

            var actions = new FlowLayoutPanel {
                Location = new Point(24, 594),
                Size = new Size(763, 34),
                Anchor = Ui.AnchorBottom,
                WrapContents = false,
                Margin = Padding.Empty
            };
            sendButton = Ui.Button(actions, "Jetzt senden", 136, ButtonKind.Primary, IconKind.Send);
            previewButton = Ui.Button(actions, "Vorschau", 108, ButtonKind.Secondary, IconKind.Eye);
            newButton = Ui.Button(actions, "Neu", 88, ButtonKind.Secondary, IconKind.Plus);
            editButton = Ui.Button(actions, "Bearbeiten", 104);
            duplicateButton = Ui.Button(actions, "Duplizieren", 104);
            deleteButton = Ui.Button(actions, "Löschen", 96, ButtonKind.Danger, IconKind.Trash);
            sendButton.Click += (s, e) => RunSelected(dryRun: false);
            previewButton.Click += (s, e) => RunSelected(dryRun: true);
            newButton.Click += (s, e) => EditJob(NewJob(), previous: null);
            editButton.Click += (s, e) => EditSelected();
            duplicateButton.Click += (s, e) => DuplicateSelected();
            deleteButton.Click += (s, e) => DeleteSelected();
            Controls.Add(actions);

            UpdateButtons();
        }

        public bool IsBusy {
            get { return runCancellation != null; }
        }

        public void CancelRun() {
            runCancellation?.Cancel();
        }

        private SendJob? SelectedJob {
            get { return jobList.SelectedItems.Count > 0 ? jobs.FirstOrDefault(j => j.Id == jobList.SelectedItems[0].Name) : null; }
        }

        public void RefreshData() {
            string? selectedId = SelectedJob?.Id;
            jobs = JobStore.LoadAll().OrderBy(j => j.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            Populate(selectedId);

            // Die Aufgabenplanung zu fragen dauert spürbar; die Warnsymbole kommen deshalb nach.
            int version = ++refreshVersion;
            Task.Run(SchedulerService.RegisteredJobIds).ContinueWith(task => {
                if (version != refreshVersion || IsDisposed || task.IsFaulted) {
                    return;
                }
                registeredTasks = task.Result;
                Populate(SelectedJob?.Id);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private void Populate(string? selectedId) {
            DateTime now = DateTime.Now;
            var lastRuns = new Dictionary<string, RunHistoryEntry>();
            foreach (RunHistoryEntry entry in HistoryStore.LoadAll()) {
                lastRuns.TryAdd(entry.JobId, entry);
            }

            jobList.BeginUpdate();
            jobList.Items.Clear();
            foreach (SendJob job in jobs) {
                lastRuns.TryGetValue(job.Id, out RunHistoryEntry? last);
                bool taskMissing = registeredTasks != null && SchedulerService.NeedsTask(job) && !registeredTasks.Contains(job.Id);

                StatusKind status;
                string tip;
                if (!job.Enabled) {
                    status = StatusKind.Pending;
                    tip = "Inaktiv";
                } else if (taskMissing) {
                    status = StatusKind.Warning;
                    tip = "Die Aufgabe in der Windows-Aufgabenplanung fehlt. Auftrag öffnen und speichern legt sie neu an.";
                } else if (last != null && last.Status == RunStatus.Error) {
                    status = StatusKind.Error;
                    tip = $"Letzter Lauf fehlgeschlagen: {last.Message}";
                } else {
                    status = StatusKind.Success;
                    tip = last != null ? last.Message : "Aktiv";
                }

                var item = new ListViewItem(job.Name) { Name = job.Id, Tag = status, ToolTipText = L.T(tip) };
                item.SubItems.Add(FileTransports.Describe(job));
                item.SubItems.Add(ScheduleCalculator.Describe(job.Schedule));
                item.SubItems.Add(!job.Enabled ? "inaktiv"
                    : job.Schedule.Kind == ScheduleKind.Watch ? "bei Änderung"
                    : job.Schedule.Kind == ScheduleKind.AtLogon ? "bei Anmeldung"
                    : ScheduleCalculator.FormatWhen(ScheduleCalculator.NextRun(job.Schedule, now), now));
                item.SubItems.Add(last != null ? ScheduleCalculator.FormatWhen(last.StartTime, now) : "–");
                jobList.Items.Add(item);
                if (job.Id == selectedId) {
                    item.Selected = true;
                }
            }
            jobList.EndUpdate();
            jobList.FitColumns();
            UpdateButtons();
        }

        private void UpdateButtons() {
            bool idle = !IsBusy;
            bool selected = SelectedJob != null;
            sendButton.Enabled = idle && selected;
            previewButton.Enabled = idle && selected;
            newButton.Enabled = idle;
            editButton.Enabled = idle && selected;
            duplicateButton.Enabled = idle && selected;
            deleteButton.Enabled = idle && selected;
            importButton.Enabled = idle;
            exportButton.Enabled = idle && jobs.Count > 0;
            sentButton.Enabled = idle && selected;
        }

        // Betreff und Text eines neuen Auftrags beginnen in der Sprache der Oberfläche; danach gehören sie dem Benutzer.
        private static SendJob NewJob() {
            var job = new SendJob();
            job.Subject = L.T(job.Subject);
            job.Body = L.T(job.Body);
            return job;
        }

        // Was ein Auftrag als "schon gesendet" kennt, lässt sich hier in beide Richtungen korrigieren.
        private void ForgetSent() {
            SendJob? job = SelectedJob;
            if (job == null || IsBusy) {
                return;
            }
            int known = JobStateStore.Get(job.Id).SentFiles.Count;
            DialogResult answer = AppDialog.Show(FindForm(),
                $"Die Merkliste von „{job.Name}“ leeren?\r\n\r\nDer Auftrag kennt {known} gesendete Datei(en). Danach gelten alle wieder als neu " +
                "und gehen beim nächsten Lauf noch einmal raus.",
                "Alles erneut senden", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer == DialogResult.Yes) {
                JobStateStore.ForgetSent(job.Id);
                SetStatus($"Merkliste von „{job.Name}“ geleert.", busy: false);
            }
        }

        private async void MarkSent() {
            SendJob? job = SelectedJob;
            if (job == null || IsBusy) {
                return;
            }
            DialogResult answer = AppDialog.Show(FindForm(),
                $"Alle Dateien, die jetzt in den Quellen von „{job.Name}“ liegen, als gesendet vermerken?\r\n\r\n" +
                "Gesendet wird dabei nichts. Der Auftrag überspringt sie künftig, wenn er nur Ungesendetes sendet.",
                "Als gesendet vermerken", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) {
                return;
            }
            SetStatus("Dateien werden vermerkt …", busy: true);
            var problems = new List<string>();
            int count = await Task.Run(() => JobActivation.MarkAllAsSent(job, problems));
            if (IsDisposed) {
                return;
            }
            SetStatus($"{count} Datei(en) als gesendet vermerkt.", busy: false);
            if (problems.Count > 0) {
                AppDialog.Show(FindForm(), string.Join("\r\n", problems), "Aufträge", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        /// <summary>
        /// Fragt das Windows-Kennwort ab, wenn Aufgaben ohne Anmeldung laufen sollen und es in dieser
        /// Sitzung noch nicht eingegeben wurde.
        /// </summary>
        internal static void EnsureWindowsPassword(IWin32Window? owner) {
            if (!AppSettingsStore.Current.RunWithoutLogon || !string.IsNullOrEmpty(SchedulerService.WindowsPassword) || AppPaths.IsOverridden) {
                return;
            }
            SchedulerService.WindowsPassword = InputDialog.Ask(owner, "Windows-Kennwort",
                $"Damit Aufträge auch ohne Anmeldung laufen, braucht die Aufgabenplanung das Windows-Kennwort von {Environment.UserName}. " +
                "DataSend speichert es nicht; Windows verwahrt es bei der Aufgabe.", password: true);
        }

        private void EditSelected() {
            SendJob? job = SelectedJob;
            if (job != null && !IsBusy) {
                EditJob(job.Clone(), job);
            }
        }

        private void DuplicateSelected() {
            SendJob? job = SelectedJob;
            if (job == null) {
                return;
            }
            SendJob copy = job.Clone();
            copy.Id = Guid.NewGuid().ToString("N");
            copy.Name = job.Name + " (Kopie)";
            EditJob(copy, previous: null);
        }

        private async void EditJob(SendJob job, SendJob? previous) {
            using (var dialog = new JobEditDialog(job, isNew: previous == null)) {
                if (dialog.ShowDialog(FindForm()) != DialogResult.OK) {
                    return;
                }
            }
            await SaveAsync(job, previous);
        }

        private async Task SaveAsync(SendJob job, SendJob? previous) {
            if (!JobStore.Save(job)) {
                AppDialog.Show(FindForm(), "Der Auftrag konnte nicht gespeichert werden. Näheres steht im Protokoll.", "Aufträge",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            if (SchedulerService.NeedsTask(job) || AgentService.HandlesSchedule(job.Schedule.Kind)) {
                EnsureWindowsPassword(FindForm());
            }
            SetStatus("Zeitplan wird eingerichtet …", busy: true);
            List<string> problems;
            try {
                problems = await Task.Run(() => JobActivation.Apply(job, previous));
            } catch (Exception ex) {
                Logger.Error(ex, "JobsPage.SaveAsync");
                problems = new List<string> { ex.Message };
            }
            SetStatus(string.Empty, busy: false);

            RefreshData();
            SelectJob(job.Id);
            JobsChanged?.Invoke(this, EventArgs.Empty);

            if (problems.Count > 0) {
                AppDialog.Show(FindForm(), "Der Auftrag ist gespeichert, aber:\r\n\r\n" + string.Join("\r\n", problems), "Aufträge",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void SelectJob(string id) {
            foreach (ListViewItem item in jobList.Items) {
                item.Selected = item.Name == id;
            }
        }

        private async void DeleteSelected() {
            SendJob? job = SelectedJob;
            if (job == null || IsBusy) {
                return;
            }
            DialogResult answer = AppDialog.Show(FindForm(),
                $"Auftrag „{job.Name}“ löschen?\r\n\r\nDer Zeitplan wird entfernt. Dateien und der Verlauf bleiben erhalten.",
                "Auftrag löschen", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) {
                return;
            }

            if (!JobStore.Delete(job.Id)) {
                AppDialog.Show(FindForm(), "Der Auftrag konnte nicht gelöscht werden.", "Aufträge", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            await Task.Run(() => JobActivation.Remove(job));
            RefreshData();
            JobsChanged?.Invoke(this, EventArgs.Empty);
        }

        private async void RunSelected(bool dryRun) {
            SendJob? job = SelectedJob;
            if (job == null || IsBusy) {
                return;
            }

            if (!dryRun) {
                DialogResult answer = AppDialog.Show(FindForm(),
                    $"Auftrag „{job.Name}“ jetzt ausführen?\r\n\r\nZiel: {FileTransports.Describe(job)}",
                    "Jetzt senden", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes) {
                    return;
                }
            }

            runCancellation = new CancellationTokenSource();
            SetStatus(dryRun ? "Vorschau wird erstellt …" : "Versand läuft …", busy: true);
            var progress = new Progress<string>(text => statusLabel.Text = text);
            RunHistoryEntry result;
            try {
                var runner = new JobRunner(new SmtpMailTransport(), AppSettingsStore.Load());
                CancellationToken token = runCancellation.Token;
                result = await Task.Run(() => runner.RunAsync(job, new RunOptions { DryRun = dryRun }, progress, token));
            } finally {
                runCancellation.Dispose();
                runCancellation = null;
            }

            if (IsDisposed) {
                return;
            }
            SetStatus(result.Message, busy: false);
            RefreshData();
            RunFinished?.Invoke(this, EventArgs.Empty);

            if (dryRun || result.Status != RunStatus.Success || result.Warnings.Count > 0) {
                MessageBoxIcon icon = result.Status == RunStatus.Error ? MessageBoxIcon.Error
                    : result.Status == RunStatus.Warning || (!dryRun && result.Warnings.Count > 0) ? MessageBoxIcon.Warning
                    : MessageBoxIcon.Information;
                AppDialog.Show(FindForm(), DescribeResult(result), dryRun ? $"Vorschau – {job.Name}" : job.Name, MessageBoxButtons.OK, icon);
            }
        }

        /// <summary>Ergebnis eines Laufs als Text: Meldung, Dateien und Hinweise.</summary>
        internal static string DescribeResult(RunHistoryEntry result) {
            var text = new StringBuilder(result.Message);
            if (result.Files.Count > 0) {
                text.AppendLine().AppendLine().AppendLine(result.DryRun ? "Diese Dateien würden gesendet:" : "Dateien:");
                foreach (string file in result.Files.Take(200)) {
                    text.AppendLine("  " + file);
                }
                if (result.Files.Count > 200) {
                    text.AppendLine($"  … und {result.Files.Count - 200} weitere");
                }
            }
            if (result.Warnings.Count > 0) {
                text.AppendLine().AppendLine(result.DryRun ? "Im Einzelnen:" : "Hinweise:");
                foreach (string warning in result.Warnings) {
                    text.AppendLine("  " + warning);
                }
            }
            return text.ToString().TrimEnd();
        }

        private void SetStatus(string text, bool busy) {
            statusLabel.Text = text;
            progressBar.Visible = busy;
            progressBar.Marquee = busy;
            UpdateButtons();
        }

        private void ExportJobs() {
            using (var dialog = new SaveFileDialog {
                Title = L.T("Aufträge exportieren"),
                Filter = L.T("DataSend-Aufträge (*.json)|*.json"),
                FileName = $"DataSend-Aufträge-{DateTime.Now:yyyy-MM-dd}.json"
            }) {
                if (dialog.ShowDialog(FindForm()) != DialogResult.OK) {
                    return;
                }
                try {
                    JobStore.Export(jobs, dialog.FileName);
                    SetStatus($"{jobs.Count} Aufträge exportiert nach {dialog.FileName}", busy: false);
                } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
                    AppDialog.Show(FindForm(), $"Export fehlgeschlagen: {ex.Message}", "Aufträge", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void ImportJobs() {
            using (var dialog = new OpenFileDialog {
                Title = L.T("Aufträge importieren"),
                Filter = L.T("DataSend-Aufträge (*.json)|*.json|Alle Dateien (*.*)|*.*")
            }) {
                if (dialog.ShowDialog(FindForm()) != DialogResult.OK) {
                    return;
                }
                try {
                    List<SendJob> imported = JobStore.ReadExport(dialog.FileName);
                    foreach (SendJob job in imported) {
                        // Erst prüfen, dann scharf schalten: Pfade und Empfänger stammen von woanders.
                        job.Enabled = false;
                        JobStore.Save(job);
                    }
                    RefreshData();
                    JobsChanged?.Invoke(this, EventArgs.Empty);
                    AppDialog.Show(FindForm(),
                        $"{imported.Count} Aufträge importiert. Sie sind zunächst inaktiv – bitte prüfen und im Auftrag „Aktiv“ einschalten.",
                        "Aufträge", MessageBoxButtons.OK, MessageBoxIcon.Information);
                } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Text.Json.JsonException) {
                    AppDialog.Show(FindForm(), $"Import fehlgeschlagen: {ex.Message}", "Aufträge", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }
    }
}
