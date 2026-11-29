using System.Diagnostics;
using System.Text;
using DataSend.Models;
using DataSend.Services;
using DataSend.UI;

namespace DataSend.Pages {
    /// <summary>Verlauf aller Läufe mit Details zum ausgewählten Eintrag.</summary>
    internal sealed class HistoryPage : PagePanel {
        private readonly ThemedComboBox filterCombo;
        private readonly ThemedListView historyList;
        private readonly ThemedTextBox detailBox;
        private readonly ThemedButton exportButton;
        private readonly ThemedButton clearButton;
        private List<RunHistoryEntry> entries = new List<RunHistoryEntry>();
        private List<RunHistoryEntry> shown = new List<RunHistoryEntry>();

        public HistoryPage() {
            Size = new Size(802, 633);
            Dock = DockStyle.Fill;
            Font = Ui.BaseFont;

            Ui.PageHeader(this, "Protokoll", "Was wann wohin gesendet wurde.");

            filterCombo = Ui.Combo(this, 627, 18, 160, "Alle Läufe", "Gesendet", "Übersprungen", "Fehler und Hinweise");
            filterCombo.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            filterCombo.SelectedIndexChanged += (s, e) => Populate();
            // Die Überschrift reicht über die ganze Breite und läge sonst über dem Filter.
            filterCombo.BringToFront();

            var listCard = new CardPanel {
                Location = new Point(4, 76),
                Size = new Size(799, 322),
                Anchor = Ui.AnchorAll
            };
            historyList = Ui.ListInCard(listCard,
                ("Zeit", 150, HorizontalAlignment.Left),
                ("Auftrag", 170, HorizontalAlignment.Left),
                ("Ergebnis", 280, HorizontalAlignment.Left),
                ("Dateien", 70, HorizontalAlignment.Right),
                ("Größe", 92, HorizontalAlignment.Right));
            historyList.FillColumn = 2;
            historyList.SelectedIndexChanged += (s, e) => ShowDetails();
            Controls.Add(listCard);

            var detailCard = new CardPanel {
                Title = "Details",
                Location = new Point(4, 402),
                Size = new Size(799, 184),
                Anchor = Ui.AnchorBottom
            };
            detailBox = new ThemedTextBox {
                Multiline = true,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                ScrollBars = ScrollBars.Vertical,
                WordWrap = false,
                Font = AppTheme.MonoFont,
                Location = new Point(20, 40),
                Size = new Size(762, 138),
                Anchor = Ui.AnchorAll
            };
            detailBox.ApplyTheme();
            detailCard.Controls.Add(detailBox);
            Controls.Add(detailCard);

            var actions = new FlowLayoutPanel {
                Location = new Point(24, 594),
                Size = new Size(763, 34),
                Anchor = Ui.AnchorBottom,
                WrapContents = false,
                Margin = Padding.Empty
            };
            var logButton = Ui.Button(actions, "Protokollordner öffnen", 176, ButtonKind.Secondary, IconKind.Folder);
            exportButton = Ui.Button(actions, "Als CSV exportieren …", 170);
            clearButton = Ui.Button(actions, "Verlauf leeren", 130, ButtonKind.Danger);
            logButton.Click += (s, e) => OpenLogFolder();
            exportButton.Click += (s, e) => ExportCsv();
            clearButton.Click += (s, e) => ClearHistory();
            Controls.Add(actions);
        }

        public void RefreshData() {
            entries = HistoryStore.LoadAll();
            Populate();
        }

        private void Populate() {
            RunHistoryEntry? selected = historyList.SelectedIndices.Count > 0 ? shown[historyList.SelectedIndices[0]] : null;

            switch (filterCombo.SelectedIndex) {
                case 1: shown = entries.Where(e => e.Status == RunStatus.Success || e.Status == RunStatus.Warning).ToList(); break;
                case 2: shown = entries.Where(e => e.Status == RunStatus.Skipped).ToList(); break;
                case 3: shown = entries.Where(e => e.Status == RunStatus.Error || e.Status == RunStatus.Warning || e.Warnings.Count > 0).ToList(); break;
                default: shown = entries.ToList(); break;
            }

            historyList.BeginUpdate();
            historyList.Items.Clear();
            foreach (RunHistoryEntry entry in shown) {
                var item = new ListViewItem(entry.StartTime.ToString("dd.MM.yyyy HH:mm:ss")) { Tag = StatusMap.For(entry.Status) };
                item.SubItems.Add(entry.JobName);
                item.SubItems.Add(entry.Message);
                item.SubItems.Add(entry.Files.Count.ToString());
                item.SubItems.Add(ByteFormatter.Format(entry.TotalBytes));
                historyList.Items.Add(item);
                // Derselbe Lauf bleibt gewählt, auch wenn oben neue dazukommen.
                if (selected != null && entry.StartTime == selected.StartTime && entry.JobId == selected.JobId) {
                    item.Selected = true;
                }
            }
            historyList.EndUpdate();
            historyList.FitColumns();

            exportButton.Enabled = entries.Count > 0;
            clearButton.Enabled = entries.Count > 0;
            ShowDetails();
        }

        private void ShowDetails() {
            if (historyList.SelectedIndices.Count == 0) {
                detailBox.Text = L.T(shown.Count == 0 ? "Noch keine Läufe." : "Einen Lauf auswählen, um Dateien und Hinweise zu sehen.");
                return;
            }

            RunHistoryEntry entry = shown[historyList.SelectedIndices[0]];
            var text = new StringBuilder();
            text.AppendLine($"Auftrag:    {entry.JobName}");
            text.AppendLine($"Zeit:       {entry.StartTime:dd.MM.yyyy HH:mm:ss} ({(entry.EndTime - entry.StartTime).TotalSeconds:0.#} s, " +
                            $"{(entry.Unattended ? "automatisch" : "von Hand")})");
            text.AppendLine($"Ergebnis:   {StatusMap.Text(entry.Status)} – {entry.Message}");
            text.AppendLine($"Ziel:       {entry.Recipients}");
            if (entry.MailCount > 1) {
                text.AppendLine($"E-Mails:    {entry.MailCount}");
            }
            if (entry.Files.Count > 0) {
                text.AppendLine();
                text.AppendLine($"Dateien ({entry.Files.Count}, {ByteFormatter.Format(entry.TotalBytes)}):");
                foreach (string file in entry.Files) {
                    text.AppendLine("  " + file);
                }
            }
            if (entry.Warnings.Count > 0) {
                text.AppendLine();
                text.AppendLine("Hinweise:");
                foreach (string warning in entry.Warnings) {
                    text.AppendLine("  " + warning);
                }
            }
            detailBox.Text = L.T(text.ToString().TrimEnd());
        }

        private void OpenLogFolder() {
            try {
                Directory.CreateDirectory(Logger.LogDirectory);
                Process.Start(new ProcessStartInfo(Logger.LogDirectory) { UseShellExecute = true })?.Dispose();
            } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.ComponentModel.Win32Exception) {
                AppDialog.Show(FindForm(), $"Der Protokollordner lässt sich nicht öffnen: {ex.Message}", "Protokoll",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ExportCsv() {
            using (var dialog = new SaveFileDialog {
                Title = L.T("Verlauf exportieren"),
                Filter = L.T("CSV-Datei (*.csv)|*.csv"),
                FileName = $"DataSend-Verlauf-{DateTime.Now:yyyy-MM-dd}.csv"
            }) {
                if (dialog.ShowDialog(FindForm()) != DialogResult.OK) {
                    return;
                }
                try {
                    File.WriteAllText(dialog.FileName, BuildCsv(shown), new UTF8Encoding(true));
                } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
                    AppDialog.Show(FindForm(), $"Export fehlgeschlagen: {ex.Message}", "Protokoll", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        /// <summary>Verlauf als CSV mit Semikolon, wie Excel es auf deutschem Windows erwartet.</summary>
        internal static string BuildCsv(IEnumerable<RunHistoryEntry> entries) {
            // Kopfzeile und Texte in der Sprache der Oberfläche; Zahlen und Zeiten bleiben, wie sie sind.
            string[] columns = { "Start", "Ende", "Auftrag", "Status", "Meldung", "Ziel", "E-Mails", "Dateien", "Bytes", "Automatisch", "Dateiliste", "Hinweise" };
            var csv = new StringBuilder(string.Join(";", columns.Select(L.T))).Append("\r\n");
            foreach (RunHistoryEntry entry in entries) {
                csv.Append(entry.StartTime.ToString("yyyy-MM-dd HH:mm:ss")).Append(';')
                    .Append(entry.EndTime.ToString("yyyy-MM-dd HH:mm:ss")).Append(';')
                    .Append(Quote(entry.JobName)).Append(';')
                    .Append(Quote(L.T(StatusMap.Text(entry.Status)))).Append(';')
                    .Append(Quote(L.T(entry.Message))).Append(';')
                    .Append(Quote(entry.Recipients)).Append(';')
                    .Append(entry.MailCount).Append(';')
                    .Append(entry.Files.Count).Append(';')
                    .Append(entry.TotalBytes).Append(';')
                    .Append(L.T(entry.Unattended ? "ja" : "nein")).Append(';')
                    .Append(Quote(string.Join(" | ", entry.Files))).Append(';')
                    .Append(Quote(string.Join(" | ", entry.Warnings.Select(L.T)))).Append("\r\n");
            }
            return csv.ToString();
        }

        private static string Quote(string? value) {
            string text = (value ?? string.Empty).Replace("\r", " ").Replace("\n", " ");
            // Ein führendes =, +, - oder @ würde Excel als Formel ausführen.
            if (text.Length > 0 && "=+-@".IndexOf(text[0]) >= 0) {
                text = "'" + text;
            }
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }

        private void ClearHistory() {
            DialogResult answer = AppDialog.Show(FindForm(),
                "Den gesamten Verlauf löschen?\r\n\r\nWelche Dateien schon gesendet wurden, merkt sich DataSend weiterhin.",
                "Verlauf leeren", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (answer == DialogResult.Yes) {
                HistoryStore.Clear();
                RefreshData();
            }
        }
    }
}
