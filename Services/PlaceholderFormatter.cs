using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace DataSend.Services {
    /// <summary>Werte, aus denen die Platzhalter in Betreff, Text, ZIP-Name und Pfaden entstehen.</summary>
    public sealed class PlaceholderContext {
        public string JobName { get; set; } = string.Empty;
        public DateTime Now { get; set; } = DateTime.Now;
        public IReadOnlyList<CollectedFile> Files { get; set; } = Array.Empty<CollectedFile>();

        /// <summary>Nummer dieser E-Mail, wenn die Dateien auf mehrere verteilt sind.</summary>
        public int Part { get; set; } = 1;
        public int PartCount { get; set; } = 1;

        /// <summary>Die Datei, um deren Namen es gerade geht; nur beim Namensmuster gesetzt.</summary>
        public CollectedFile? Current { get; set; }
    }

    /// <summary>
    /// Ersetzt Platzhalter der Form <c>{name}</c> oder <c>{name:format}</c>. Unbekannte Platzhalter
    /// bleiben stehen, damit geschweifte Klammern im Text nichts zerstören.
    /// </summary>
    public static class PlaceholderFormatter {
        private static readonly Regex Pattern = new Regex(@"\{(?<name>[A-Za-z]+)(?::(?<format>[^{}]+))?\}", RegexOptions.Compiled);

        /// <summary>Alle Platzhalter mit Erklärung, für die Hilfe im Auftragsdialog.</summary>
        public static readonly IReadOnlyList<KeyValuePair<string, string>> Help = new[] {
            new KeyValuePair<string, string>("{job}", "Name des Auftrags"),
            new KeyValuePair<string, string>("{date}", "Datum, auch mit Format: {date:yyyy-MM-dd}"),
            new KeyValuePair<string, string>("{time}", "Uhrzeit (HH:mm)"),
            new KeyValuePair<string, string>("{datetime}", "Datum und Uhrzeit"),
            new KeyValuePair<string, string>("{yesterday}", "Datum von gestern, auch mit Format"),
            new KeyValuePair<string, string>("{weekday}", "Wochentag"),
            new KeyValuePair<string, string>("{month}", "Monatsname"),
            new KeyValuePair<string, string>("{year}", "Jahr"),
            new KeyValuePair<string, string>("{week}", "Kalenderwoche"),
            new KeyValuePair<string, string>("{count}", "Anzahl der Dateien"),
            new KeyValuePair<string, string>("{size}", "Gesamtgröße der Dateien"),
            new KeyValuePair<string, string>("{files}", "Liste der Dateien mit Größe"),
            new KeyValuePair<string, string>("{part}", "Nummer der E-Mail bei Aufteilung"),
            new KeyValuePair<string, string>("{parts}", "Anzahl der E-Mails bei Aufteilung"),
            new KeyValuePair<string, string>("{computer}", "Name dieses Rechners"),
            new KeyValuePair<string, string>("{user}", "Angemeldeter Benutzer")
        };

        /// <param name="html">Erzeugt die Dateiliste als HTML-Liste und maskiert eingesetzte Werte.</param>
        public static string Format(string? template, PlaceholderContext context, bool html = false) {
            if (string.IsNullOrEmpty(template)) {
                return string.Empty;
            }

            CultureInfo culture = CultureInfo.CurrentCulture;
            return Pattern.Replace(template, match => {
                string name = match.Groups["name"].Value.ToLowerInvariant();
                string? format = match.Groups["format"].Success ? match.Groups["format"].Value : null;

                if (name == "files") {
                    return FileList(context.Files, html);
                }

                string? value = Resolve(name, format, context, culture);
                if (value == null) {
                    return match.Value;
                }
                return html ? WebUtility.HtmlEncode(value) : value;
            });
        }

        /// <summary>
        /// Löst einen Quellpfad auf: Umgebungsvariablen und die Platzhalter, die nicht von den
        /// Dateien abhängen (Datum, Rechner, Benutzer).
        /// </summary>
        public static string ExpandPath(string path, DateTime now, string jobName = "") {
            string expanded = Environment.ExpandEnvironmentVariables(path ?? string.Empty);
            return Format(expanded, new PlaceholderContext { JobName = jobName, Now = now });
        }

        private static string? Resolve(string name, string? format, PlaceholderContext context, CultureInfo culture) {
            DateTime now = context.Now;
            try {
                switch (name) {
                    case "job": return context.JobName;
                    case "date": return now.ToString(format ?? "dd.MM.yyyy", culture);
                    case "time": return now.ToString(format ?? "HH:mm", culture);
                    case "datetime": return now.ToString(format ?? "dd.MM.yyyy HH:mm", culture);
                    case "yesterday": return now.AddDays(-1).ToString(format ?? "dd.MM.yyyy", culture);
                    case "weekday": return now.ToString("dddd", culture);
                    case "month": return now.ToString(format ?? "MMMM", culture);
                    case "year": return now.ToString("yyyy", culture);
                    case "week": return ISOWeek.GetWeekOfYear(now).ToString("00", culture);
                    case "count": return context.Files.Count.ToString(culture);
                    case "size": return ByteFormatter.Format(context.Files.Sum(f => f.Size));
                    case "part": return context.Part.ToString(culture);
                    case "parts": return context.PartCount.ToString(culture);
                    case "computer": return Environment.MachineName;
                    case "user": return Environment.UserName;
                    case "name": return context.Current == null ? null : Path.GetFileNameWithoutExtension(context.Current.Name);
                    case "ext": return context.Current == null ? null : Path.GetExtension(context.Current.Name);
                    case "filedate": return context.Current?.LastWriteUtc.ToLocalTime().ToString(format ?? "yyyy-MM-dd", culture);
                    default: return null;
                }
            } catch (FormatException) {
                // Ungültiges Datumsformat: Platzhalter stehen lassen, statt den Lauf abzubrechen.
                return null;
            }
        }

        private static string FileList(IReadOnlyList<CollectedFile> files, bool html) {
            var builder = new StringBuilder();
            if (html) {
                builder.Append("<ul>");
                foreach (CollectedFile file in files) {
                    builder.Append("<li>").Append(WebUtility.HtmlEncode(file.Name))
                        .Append(" (").Append(WebUtility.HtmlEncode(ByteFormatter.Format(file.Size))).Append(")</li>");
                }
                builder.Append("</ul>");
            } else {
                for (int i = 0; i < files.Count; i++) {
                    if (i > 0) {
                        builder.Append("\r\n");
                    }
                    builder.Append("  - ").Append(files[i].Name).Append(" (").Append(ByteFormatter.Format(files[i].Size)).Append(')');
                }
            }
            return builder.ToString();
        }
    }
}
