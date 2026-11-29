using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using DataSend.Models;
using DataSend.Pages;
using DataSend.Services;
using DataSend.UI;

namespace DataSend.Tests {
    [TestClass]
    public class LocalizationTests : TestEnvironment {
        [TestCleanup]
        public void BackToGerman() {
            L.Initialize("de");
        }

        [TestMethod]
        public void German_IsLeftUntouched() {
            L.Initialize("de");
            Assert.IsFalse(L.English);
            Assert.AreEqual("Aufträge", L.T("Aufträge"));
            Assert.AreEqual("Täglich um 18:00", ScheduleCalculator.Describe(new SendSchedule { Kind = ScheduleKind.Daily, Hour = 18 }));
        }

        [TestMethod]
        public void English_TranslatesFixedTextsAndComposedMessages() {
            L.Initialize("en");
            Assert.IsTrue(L.English);
            Assert.AreEqual("Jobs", L.T("Aufträge"));
            Assert.AreEqual("3 file(s) sent, 2,3 MB.", L.T("3 Datei(en) gesendet, 2,3 MB."));
            // Was in den Platzhaltern steht, wird seinerseits übersetzt.
            Assert.AreEqual("2 file(s) transferred by Folder, 150 B.", L.T("2 Datei(en) per Ordner übertragen, 150 B."));
            Assert.AreEqual("Target 2 (Folder): No file to transfer.", L.T("Ziel 2 (Ordner): Keine Datei zu übertragen."));
            // Mehrzeilig: der feste Teil und die angehängten Zeilen.
            Assert.AreEqual("The job has been saved, but:\r\n\r\nWindows rejects the password.",
                L.T("Der Auftrag ist gespeichert, aber:\r\n\r\nWindows lehnt das Kennwort ab."));
            Assert.AreEqual("Notes:\r\n  Source not found: C:\\x", L.T("Hinweise:\r\n  Quelle nicht gefunden: C:\\x"));
            // Der genauere Eintrag gewinnt: "Ziel:       {0}" (Protokoll) vor "Ziel:   {0}" (Fehlermail).
            Assert.AreEqual("Target:     sftp://server/in", L.T("Ziel:       sftp://server/in"));
            Assert.AreEqual("Time:       29.11.2026 12:00:00 (4 s, automatic)", L.T("Zeit:       29.11.2026 12:00:00 (4 s, automatisch)"));
            // Ohne Eintrag bleibt der Text, wie er ist – auch Pfade und Namen des Benutzers.
            Assert.AreEqual(@"C:\Berichte\Übersicht 2026.pdf", L.T(@"C:\Berichte\Übersicht 2026.pdf"));
            Assert.AreEqual(string.Empty, L.T(null));
        }

        [TestMethod]
        public void English_SchedulesReadNaturally() {
            L.Initialize("en");
            Assert.AreEqual("Daily at 18:00", ScheduleCalculator.Describe(new SendSchedule { Kind = ScheduleKind.Daily, Hour = 18 }));
            Assert.AreEqual("Mon, Wed, Fri at 08:00", ScheduleCalculator.Describe(new SendSchedule {
                Kind = ScheduleKind.Weekly, Hour = 8, DaysOfWeek = new List<DayOfWeek> { DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday }
            }));
            Assert.AreEqual("Monthly on day 1, day 15 and the last day at 07:00", ScheduleCalculator.Describe(new SendSchedule {
                Kind = ScheduleKind.Monthly, Hour = 7, DaysOfMonth = new List<int> { 1, 15 }, LastDayOfMonth = true
            }));
            Assert.AreEqual("Monthly on the third Friday at 16:00", ScheduleCalculator.Describe(new SendSchedule {
                Kind = ScheduleKind.MonthlyWeekday, Hour = 16, WeekOfMonth = 3, Weekday = DayOfWeek.Friday
            }));
            Assert.AreEqual("Every 90 minutes, daily from 07:00", ScheduleCalculator.Describe(new SendSchedule { Kind = ScheduleKind.Interval, IntervalMinutes = 90, Hour = 7 }));
            var now = new DateTime(2026, 11, 29, 12, 0, 0);
            Assert.AreEqual("tomorrow 20:30", ScheduleCalculator.FormatWhen(now.AddDays(1).Date.AddHours(20.5), now));
        }

        private static void Collect(Control root, HashSet<string> texts) {
            var pending = new Queue<Control>(new[] { root });
            while (pending.Count > 0) {
                Control control = pending.Dequeue();
                switch (control) {
                    case Label _:
                    case ButtonBase _:
                        texts.Add(control.Text);
                        break;
                    case ComboBox combo:
                        foreach (object item in combo.Items) {
                            texts.Add(L.T(item.ToString()));
                        }
                        break;
                    case TextBox box:
                        texts.Add(box.PlaceholderText);
                        break;
                    case CardPanel card:
                        texts.Add(L.T(card.Title));
                        break;
                    case ListView list:
                        foreach (ColumnHeader column in list.Columns) {
                            texts.Add(L.T(column.Text));
                        }
                        break;
                    case NavItem nav:
                        texts.Add(L.T(nav.Text));
                        break;
                }
                foreach (Control child in control.Controls) {
                    pending.Enqueue(child);
                }
            }
        }

        private static T Field<T>(object owner, string name) {
            return (T)owner.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner)!;
        }

        /// <summary>Baut jede Seite, jeden Reiter, jede Zielart und jeden Zeitplan auf und sammelt alle Beschriftungen.</summary>
        private HashSet<string> BuildWholeUi(string language) {
            var texts = new HashSet<string>(StringComparer.Ordinal);
            Exception? failure = null;
            var thread = new Thread(() => {
                try {
                    L.Initialize(language);
                    Type mainType = typeof(JobEditDialog).Assembly.GetType("DataSend.MainForm")!;
                    using (var main = (Form)Activator.CreateInstance(mainType, true)!) {
                        main.StartPosition = FormStartPosition.Manual;
                        main.Location = new System.Drawing.Point(-4000, -4000);
                        main.Show();
                        Application.DoEvents();
                        var settingsPage = Field<Control>(main, "settingsPage");
                        settingsPage.GetType().GetMethod("EnsureLoaded")!.Invoke(settingsPage, null);
                        ComboBox auth = Field<ComboBox>(settingsPage, "authCombo");
                        for (int i = 0; i < auth.Items.Count; i++) {
                            auth.SelectedIndex = i;
                            Application.DoEvents();
                            Collect(main, texts);
                        }
                    }

                    var job = new SendJob { Name = "Job" };
                    job.ExtraTargets.Add(new TransferTarget { Kind = TransferKind.Folder });
                    using (var dialog = new JobEditDialog(job, false)) {
                        dialog.StartPosition = FormStartPosition.Manual;
                        dialog.Location = new System.Drawing.Point(-4000, -4000);
                        dialog.Show();
                        ComboBox target = Field<ComboBox>(dialog, "targetCombo");
                        for (int i = 0; i < target.Items.Count; i++) {
                            target.SelectedIndex = i;
                            Application.DoEvents();
                            Collect(dialog, texts);
                        }
                        ComboBox schedule = Field<ComboBox>(dialog, "scheduleCombo");
                        for (int i = 0; i < schedule.Items.Count; i++) {
                            schedule.SelectedIndex = i;
                            Application.DoEvents();
                            Collect(dialog, texts);
                        }
                    }
                } catch (Exception ex) {
                    failure = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) {
                throw new AssertFailedException("Die Oberfläche ließ sich nicht aufbauen: " + failure);
            }
            return texts;
        }

        private static string LanguageFile => Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Lang", "en.txt");

        /// <summary>
        /// Baut die ganze Oberfläche einmal deutsch und einmal englisch auf. Jede Beschriftung, die in
        /// beiden Sprachen gleich dasteht, muss in Lang\en.txt ausdrücklich so eingetragen sein
        /// ("Server ==> Server") – sonst ist sie beim Übersetzen vergessen worden.
        /// </summary>
        [TestMethod]
        public void English_NoLabelIsForgotten() {
            JobStore.Save(new SendJob { Name = "Job", Sources = new List<string> { Files }, Schedule = new SendSchedule { Kind = ScheduleKind.Daily } });
            AppSettingsStore.Save(new AppSettings { CheckForUpdates = false });

            HashSet<string> german = BuildWholeUi("de");
            HashSet<string> english = BuildWholeUi("en");

            var sameOnPurpose = new HashSet<string>(File.ReadAllLines(LanguageFile)
                .Select(line => line.Split(new[] { " ==> " }, 2, StringSplitOptions.None))
                .Where(parts => parts.Length == 2 && parts[0] == parts[1])
                .Select(parts => parts[0].Replace("<br>", "\r\n")), StringComparer.Ordinal);

            List<string> forgotten = german.Intersect(english)
                // Zahlen, Uhrzeiten und Zeichen sind in jeder Sprache gleich; der Auftragsname gehört dem Benutzer.
                .Where(t => Regex.IsMatch(t, "[A-Za-zÄÖÜäöüß]{2,}") && t != "Job" && !sameOnPurpose.Contains(t))
                .OrderBy(t => t, StringComparer.Ordinal).ToList();

            Assert.AreEqual(0, forgotten.Count, "In beiden Sprachen gleich und nicht eingetragen:\r\n" + string.Join("\r\n", forgotten));
            Assert.IsTrue(german.Count > 250, $"Zu wenige Texte gefunden ({german.Count}); der Test sieht die Oberfläche nicht mehr.");
        }

        // --- Meldungen im Quelltext ---

        private static string SourceRoot => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));

        /// <summary>
        /// Alle Zeichenketten des Programms, die nach einem deutschen Satz aussehen – auch solche, die
        /// über mehrere Zeilen mit + zusammengesetzt sind. Werte in {…} werden zu Platzhaltern.
        /// </summary>
        private static List<(string File, string Text)> GermanTextsInSource() {
            var result = new List<(string, string)>();
            var literal = new Regex(@"(?<![@\w])\$?""(?:[^""\\\r\n]|\\.)*""(?:\s*\+\s*\$?""(?:[^""\\\r\n]|\\.)*"")*");
            var files = Directory.GetFiles(SourceRoot, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains(@"\DataSend.Tests\") && !f.Contains(@"\bin\") && !f.Contains(@"\obj\") && !f.Contains(@"\artifacts\"));
            foreach (string file in files) {
                foreach (string rawLine in SplitStatements(File.ReadAllText(file))) {
                    // Das technische Protokoll bleibt deutsch; Attribute und Kommentare zeigt niemand an.
                    string line = rawLine.TrimStart();
                    if (line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith("[", StringComparison.Ordinal) || line.Contains("Logger.")
                        || line.Contains("DllImport") || line.Contains("Assert.")) {
                        continue;
                    }
                    foreach (Match match in literal.Matches(rawLine)) {
                        string text = Unquote(match.Value);
                        if (LooksGerman(text)) {
                            result.Add((Path.GetFileName(file), text));
                        }
                    }
                }
            }
            return result;
        }

        // Eine Anweisung kann über mehrere Zeilen gehen; zusammengehalten wird, was mit + weitergeht.
        private static IEnumerable<string> SplitStatements(string source) {
            var current = new System.Text.StringBuilder();
            foreach (string line in source.Split('\n')) {
                string trimmed = line.TrimEnd('\r').TrimEnd();
                current.Append(trimmed);
                if (trimmed.EndsWith("+", StringComparison.Ordinal) || trimmed.EndsWith("(", StringComparison.Ordinal) || trimmed.EndsWith(",", StringComparison.Ordinal)) {
                    current.Append(' ');
                    continue;
                }
                yield return current.ToString();
                current.Clear();
            }
            if (current.Length > 0) {
                yield return current.ToString();
            }
        }

        private static string Unquote(string concatenated) {
            var text = new System.Text.StringBuilder();
            int hole = 0;
            foreach (Match part in Regex.Matches(concatenated, @"(\$?)""((?:[^""\\]|\\.)*)""")) {
                string body = Regex.Replace(part.Groups[2].Value, @"\\(.)", m => m.Groups[1].Value switch {
                    "r" => "\r", "n" => "\n", "t" => "\t", _ => m.Groups[1].Value
                });
                if (part.Groups[1].Value == "$") {
                    body = body.Replace("{{", "\u0001").Replace("}}", "\u0002");
                    body = Regex.Replace(body, @"\{[^{}]*\}", m => "\u0003" + (hole++) + "\u0003");
                    body = body.Replace("\u0001", "{").Replace("\u0002", "}");
                }
                text.Append(body);
            }
            // Platzhalter bekommen Werte, die in keiner Sprache etwas bedeuten.
            return Regex.Replace(text.ToString(), "\u0003(\\d+)\u0003", m => "Q" + m.Groups[1].Value + "Q");
        }

        private static bool LooksGerman(string text) {
            if (text.Length < 12 || !text.Contains(' ')) {
                return false;
            }
            // Mindestens ein Wort, das es nur im Deutschen gibt, oder ein Umlaut.
            return Regex.IsMatch(text, "[äöüÄÖÜß]") || Regex.IsMatch(text, @"\b(der|die|das|und|nicht|ist|wird|werden|wurde|kein|keine|eine|einen|für|mit|bitte|oder|auf|zu|von|beim|sich)\b", RegexOptions.IgnoreCase);
        }

        /// <summary>
        /// Jede Meldung, die das Programm auf Deutsch zusammensetzt, muss sich ins Englische
        /// übersetzen lassen – sonst erscheint sie in der englischen Oberfläche deutsch. Was mit
        /// Absicht deutsch bleibt (Vorgabetexte neuer Aufträge, die danach dem Benutzer gehören),
        /// steht in der Liste unten.
        /// </summary>
        [TestMethod]
        public void English_EveryMessageInTheSourceHasATranslation() {
            string[] onPurpose = {
                // Vorgaben für neue Aufträge: Sie werden beim Anlegen übersetzt und gehören danach dem Benutzer.
                "Guten Tag,", "{job} vom {date}",
                // Kommandozeilenhilfe und Beschreibungen, die nur im Quelltext stehen.
            };
            List<(string File, string Text)> texts = GermanTextsInSource();
            Assert.IsTrue(texts.Count > 300, $"Nur {texts.Count} Texte gefunden; der Test liest den Quelltext nicht mehr richtig.");

            // Die deutschen Seiten aller Einträge, Zeile für Zeile; Platzhalter als beliebiger Text.
            List<string> entryLines = File.ReadAllLines(LanguageFile)
                .Where(line => !line.StartsWith('#') && line.Contains(" ==> "))
                .SelectMany(line => line.Substring(0, line.IndexOf(" ==> ", StringComparison.Ordinal)).Split(new[] { "<br>" }, StringSplitOptions.None))
                .Select(line => Regex.Replace(line, @"\{\d+\}", "QxQ"))
                .ToList();

            L.Initialize("en");
            var missing = new SortedSet<string>(StringComparer.Ordinal);
            foreach ((string file, string text) in texts) {
                // Zeitpläne beschreibt ScheduleCalculator in jeder Sprache selbst (DescribeEnglish).
                if (onPurpose.Any(text.StartsWith) || file == "ScheduleCalculator.cs") {
                    continue;
                }
                string translated = L.T(text);
                // Zeile für Zeile: Bleibt eine deutsch aussehende Zeile unverändert, fehlt ihr Eintrag.
                string[] before = text.Split('\n');
                string[] after = translated.Split('\n');
                for (int i = 0; i < before.Length; i++) {
                    string line = before[i].Trim();
                    if (!LooksGerman(line) || i >= after.Length || after[i].Trim() != line) {
                        continue;
                    }
                    // Ein Satz, den der Code aus Bausteinen zusammensetzt, steht als Ganzes in der Sprachdatei;
                    // der Baustein muss dann in einem der Einträge vorkommen.
                    string pattern = Regex.Replace(Regex.Escape(line.Trim('.', ' ')), @"Q\d+Q", ".+?");
                    if (!entryLines.Any(entry => Regex.IsMatch(entry, pattern))) {
                        missing.Add($"{file}: {line}");
                    }
                }
            }
            Assert.AreEqual(0, missing.Count, $"{missing.Count} Meldungen ohne englischen Eintrag:\r\n" + string.Join("\r\n", missing));
        }

        [TestMethod]
        public void EveryEntryOfTheLanguageFileIsWellFormed() {
            string file = LanguageFile;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            int entries = 0;
            foreach (string line in File.ReadAllLines(file)) {
                if (line.Length == 0 || line.StartsWith('#')) {
                    continue;
                }
                int separator = line.IndexOf(" ==> ", StringComparison.Ordinal);
                Assert.IsTrue(separator > 0, $"Ohne Trennzeichen: {line}");
                string german = line.Substring(0, separator);
                string english = line.Substring(separator + 5);
                Assert.IsTrue(seen.Add(german), $"Doppelt: {german}");
                Assert.IsTrue(english.Trim().Length > 0, $"Ohne Übersetzung: {german}");
                // Dieselben Platzhalter auf beiden Seiten, sonst fehlt in der Meldung ein Wert.
                var left = Regex.Matches(german, @"\{\d+\}").Select(m => m.Value).OrderBy(v => v).ToList();
                var right = Regex.Matches(english, @"\{\d+\}").Select(m => m.Value).OrderBy(v => v).ToList();
                CollectionAssert.AreEqual(left, right, $"Platzhalter stimmen nicht: {german}");
                entries++;
            }
            Assert.IsTrue(entries > 500, $"Nur {entries} Einträge.");
        }
    }
}
