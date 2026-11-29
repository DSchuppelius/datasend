using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace DataSend.Services {
    /// <summary>
    /// Sprache der Oberfläche. Die Texte stehen im Code auf Deutsch; für Englisch werden sie an
    /// den Stellen übersetzt, an denen sie auf den Bildschirm kommen. Die Übersetzungen liegen in
    /// <c>Lang\en.txt</c> (je Zeile deutscher Text, " ==> ", englischer Text; ein Zeilenumbruch im
    /// Text steht dort als <c>&lt;br&gt;</c>). Einträge mit
    /// Platzhaltern wie <c>{0}</c> passen auf zusammengesetzte Meldungen; was in den Platzhaltern
    /// steht, wird seinerseits übersetzt. Ohne Eintrag bleibt ein Text deutsch.
    /// </summary>
    public static class L {
        private const int CacheLimit = 5000;
        private const string Separator = " ==> ";

        private static Dictionary<string, string> exact = new Dictionary<string, string>(StringComparer.Ordinal);
        private static List<KeyValuePair<Regex, string>> templates = new List<KeyValuePair<Regex, string>>();
        private static readonly ConcurrentDictionary<string, string> Cache = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);

        /// <summary>True, wenn die Oberfläche englisch ist. Ohne <see cref="Initialize"/> ist sie deutsch.</summary>
        public static bool English { get; private set; }

        /// <param name="setting">"de", "en" oder alles andere für die Sprache von Windows.</param>
        public static void Initialize(string? setting) {
            bool english = string.Equals(setting, "en", StringComparison.OrdinalIgnoreCase)
                || (!string.Equals(setting, "de", StringComparison.OrdinalIgnoreCase) && CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "de");
            Cache.Clear();
            if (english && exact.Count == 0) {
                Load();
            }
            English = english;
        }

        /// <summary>Übersetzt einen Text der Oberfläche; im deutschen Betrieb kommt er unverändert zurück.</summary>
        public static string T(string? text) {
            if (!English || string.IsNullOrEmpty(text)) {
                return text ?? string.Empty;
            }
            if (Cache.TryGetValue(text, out string? cached)) {
                return cached;
            }
            string result = Translate(text, depth: 0);
            if (Cache.Count > CacheLimit) {
                Cache.Clear();
            }
            Cache[text] = result;
            return result;
        }

        private static string Translate(string text, int depth) {
            if (exact.TryGetValue(text, out string? direct)) {
                return direct;
            }

            // Rand aus Leerraum abtrennen, damit "  Text" und "Text\r\n" denselben Eintrag treffen.
            string trimmed = text.Trim();
            if (trimmed.Length == 0) {
                return text;
            }
            if (trimmed.Length != text.Length) {
                int start = text.IndexOf(trimmed, StringComparison.Ordinal);
                return text.Substring(0, start) + Translate(trimmed, depth) + text.Substring(start + trimmed.Length);
            }

            if (depth < 4) {
                foreach (KeyValuePair<Regex, string> template in templates) {
                    Match match = template.Key.Match(text);
                    if (!match.Success) {
                        continue;
                    }
                    return Regex.Replace(template.Value, @"\{(\d+)\}", hole => {
                        Group group = match.Groups["a" + hole.Groups[1].Value];
                        return group.Success ? Translate(group.Value, depth + 1) : hole.Value;
                    });
                }
            }

            // Mehrzeilige Texte, etwa eine Meldung mit angehängter Liste: Zeile für Zeile.
            if (text.Contains('\n')) {
                string[] lines = text.Split('\n');
                for (int i = 0; i < lines.Length; i++) {
                    bool carriageReturn = lines[i].EndsWith('\r');
                    string line = carriageReturn ? lines[i].Substring(0, lines[i].Length - 1) : lines[i];
                    lines[i] = (line.Length == 0 ? line : Translate(line, depth + 1)) + (carriageReturn ? "\r" : string.Empty);
                }
                return string.Join("\n", lines);
            }
            return text;
        }

        private static void Load() {
            var loadedExact = new Dictionary<string, string>(StringComparer.Ordinal);
            var loadedTemplates = new List<(int Weight, Regex Pattern, string English)>();

            using (Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("DataSend.Lang.en.txt")) {
                if (stream == null) {
                    return;
                }
                using (var reader = new StreamReader(stream, Encoding.UTF8)) {
                    string? line;
                    while ((line = reader.ReadLine()) != null) {
                        int separator = line.IndexOf(Separator, StringComparison.Ordinal);
                        if (separator <= 0 || line.StartsWith('#')) {
                            continue;
                        }
                        string german = Unescape(line.Substring(0, separator));
                        string english = Unescape(line.Substring(separator + Separator.Length));
                        if (!Regex.IsMatch(german, @"\{\d+\}")) {
                            loadedExact[german] = english;
                            continue;
                        }
                        // Aus "Ziel {0}: {1}" wird ein Muster, das die Werte der Platzhalter herausgreift.
                        string pattern = Regex.Replace(Regex.Escape(german), @"\\\{(\d+)}", "(?<a$1>.+?)");
                        int weight = Regex.Replace(german, @"\{\d+\}", string.Empty).Length;
                        loadedTemplates.Add((weight, new Regex("^" + pattern + "$", RegexOptions.Singleline | RegexOptions.CultureInvariant), english));
                    }
                }
            }

            exact = loadedExact;
            // Die Einträge mit dem meisten festen Text zuerst: Sie sind die genauesten.
            templates = loadedTemplates.OrderByDescending(t => t.Weight)
                .Select(t => new KeyValuePair<Regex, string>(t.Pattern, t.English)).ToList();
        }

        // Zeilenumbrüche stehen in der Datei als <br>; ein \n ginge mit Pfaden wie C:\neu durcheinander.
        private static string Unescape(string value) {
            return value.Replace("<br>", "\r\n");
        }

        /// <summary>
        /// Übersetzt die Beschriftungen unter einem Fenster und hält sie übersetzt, wenn der Code
        /// sie später ändert. Eingabefelder bleiben unberührt – ihr Inhalt gehört dem Benutzer.
        /// </summary>
        public static void Bind(System.Windows.Forms.Control root) {
            if (!English) {
                return;
            }
            if (root is System.Windows.Forms.Label || root is System.Windows.Forms.ButtonBase) {
                Apply(root);
                root.TextChanged += (s, e) => Apply((System.Windows.Forms.Control)s!);
            }
            foreach (System.Windows.Forms.Control child in root.Controls) {
                Bind(child);
            }
            root.ControlAdded += (s, e) => {
                if (e.Control != null) {
                    Bind(e.Control);
                }
            };
        }

        private static void Apply(System.Windows.Forms.Control control) {
            string translated = T(control.Text);
            if (!string.Equals(translated, control.Text, StringComparison.Ordinal)) {
                control.Text = translated;
            }
        }
    }
}
