namespace DataSend.Models {
    /// <summary>Rhythmus, in dem ein Auftrag läuft.</summary>
    public enum ScheduleKind {
        /// <summary>Nur von Hand oder über die Kommandozeile.</summary>
        Manual,
        Once,
        /// <summary>Alle <see cref="SendSchedule.IntervalMinutes"/> Minuten.</summary>
        Interval,
        Daily,
        Weekly,
        /// <summary>An festen Tagen des Monats (z. B. am 1. und 15.) oder am letzten Tag.</summary>
        Monthly,
        /// <summary>Am n-ten Wochentag des Monats, z. B. am 3. Freitag.</summary>
        MonthlyWeekday,
        /// <summary>Bei jeder Anmeldung des Benutzers.</summary>
        AtLogon,
        /// <summary>Sobald in den Quellordnern eine Datei neu erscheint oder sich ändert.</summary>
        Watch
    }

    /// <summary>Welche der gefundenen Dateien gesendet werden.</summary>
    public enum FileSelection {
        All,
        /// <summary>Nur Dateien, die seit dem letzten erfolgreichen Versand geändert wurden.</summary>
        ChangedSinceLastSend,
        /// <summary>Nur Dateien, die in diesem Stand (Pfad, Änderungszeit, Größe) noch nie gesendet wurden.</summary>
        NotYetSent
    }

    /// <summary>Verhalten, wenn keine Datei zu senden ist.</summary>
    public enum EmptyBehavior {
        Skip,
        SendWithoutFiles,
        Error
    }

    /// <summary>Was nach erfolgreichem Versand mit den gesendeten Dateien geschieht.</summary>
    public enum AfterSendAction {
        Keep,
        Move,
        Delete
    }

    public enum MailPriority {
        Normal,
        High,
        Low
    }

    /// <summary>Zeitplan eines Auftrags.</summary>
    public class SendSchedule {
        public ScheduleKind Kind { get; set; } = ScheduleKind.Daily;
        public int Hour { get; set; } = 8;
        public int Minute { get; set; }

        /// <summary>Nur bei <see cref="ScheduleKind.Weekly"/>.</summary>
        public List<DayOfWeek> DaysOfWeek { get; set; } = new List<DayOfWeek> { DayOfWeek.Monday };

        /// <summary>Nur bei <see cref="ScheduleKind.Monthly"/>; Tage, die ein Monat nicht hat, fallen in ihm aus.</summary>
        public List<int> DaysOfMonth { get; set; } = new List<int> { 1 };

        /// <summary>Nur bei <see cref="ScheduleKind.Monthly"/>: zusätzlich am letzten Tag des Monats.</summary>
        public bool LastDayOfMonth { get; set; }

        /// <summary>Nur bei <see cref="ScheduleKind.MonthlyWeekday"/>: 1 bis 4, oder 5 für den letzten.</summary>
        public int WeekOfMonth { get; set; } = 1;

        /// <summary>Nur bei <see cref="ScheduleKind.MonthlyWeekday"/>.</summary>
        public DayOfWeek Weekday { get; set; } = DayOfWeek.Monday;

        /// <summary>
        /// Nur bei <see cref="ScheduleKind.Watch"/>: So lange muss in den Ordnern Ruhe herrschen,
        /// bevor gesendet wird. Fasst mehrere Dateien zu einer E-Mail zusammen.
        /// </summary>
        public int WatchDelaySeconds { get; set; } = 30;

        /// <summary>
        /// Nur bei <see cref="ScheduleKind.Watch"/>: Dateien, die beim Einrichten schon da sind,
        /// gelten als gesendet.
        /// </summary>
        public bool WatchSkipExisting { get; set; } = true;

        /// <summary>Nur bei <see cref="ScheduleKind.Interval"/>; beginnt täglich neu ab der Uhrzeit.</summary>
        public int IntervalMinutes { get; set; } = 60;

        /// <summary>Nur bei <see cref="ScheduleKind.Once"/>: der Tag; die Uhrzeit steht in Hour/Minute.</summary>
        public DateTime OnceDate { get; set; } = DateTime.Today;

        public SendSchedule Clone() {
            var copy = (SendSchedule)MemberwiseClone();
            copy.DaysOfWeek = new List<DayOfWeek>(DaysOfWeek);
            copy.DaysOfMonth = new List<int>(DaysOfMonth);
            return copy;
        }
    }

    /// <summary>
    /// Ein Sendeauftrag: welche Dateien wann an wen gehen.
    /// </summary>
    public class SendJob {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = string.Empty;
        public bool Enabled { get; set; } = true;

        // --- Dateien ---

        /// <summary>
        /// Je Eintrag eine Datei, ein Ordner (alle Dateien darin) oder ein Pfad mit Platzhaltern
        /// im Dateinamen, z. B. <c>C:\Berichte\*.pdf</c>. Umgebungsvariablen (%USERPROFILE%) und
        /// Datumsplatzhalter ({date:yyyy-MM}) werden aufgelöst.
        /// </summary>
        public List<string> Sources { get; set; } = new List<string>();
        public bool IncludeSubfolders { get; set; }

        /// <summary>Muster für auszulassende Dateien, durch Semikolon getrennt, z. B. <c>*.tmp;~$*</c>.</summary>
        public string ExcludePatterns { get; set; } = string.Empty;

        /// <summary>
        /// Regulärer Ausdruck, auf den der Dateiname (ohne Pfad) passen muss; leer = jeder Name.
        /// Groß-/Kleinschreibung zählt nicht. Ohne <c>^</c> und <c>$</c> genügt ein Treffer im Namen.
        /// </summary>
        public string NameRegex { get; set; } = string.Empty;

        /// <summary>Regulärer Ausdruck für Dateinamen, die ausgelassen werden; leer = keiner.</summary>
        public string ExcludeRegex { get; set; } = string.Empty;

        public FileSelection Selection { get; set; } = FileSelection.All;

        /// <summary>Dateien, die jünger sind, bleiben liegen (sie werden vielleicht noch geschrieben); 0 = aus.</summary>
        public int MinAgeMinutes { get; set; }

        /// <summary>Ältere Dateien werden nicht gesendet; 0 = aus.</summary>
        public int MaxAgeDays { get; set; }

        /// <summary>Größere Dateien werden ausgelassen; 0 = keine Grenze.</summary>
        public int MaxFileSizeMb { get; set; }

        /// <summary>Nur die N zuletzt geänderten Dateien; 0 = alle.</summary>
        public int NewestCount { get; set; }

        /// <summary>Dateien auslassen, die ein anderes Programm gerade exklusiv geöffnet hat.</summary>
        public bool SkipLockedFiles { get; set; } = true;

        public EmptyBehavior WhenEmpty { get; set; } = EmptyBehavior.Skip;

        // --- Anhänge ---

        public bool ZipAttachments { get; set; }
        public string ZipName { get; set; } = "{job}_{date:yyyy-MM-dd}.zip";

        /// <summary>Obergrenze der Anhänge je E-Mail in MB; 0 = keine Grenze.</summary>
        public int MaxTotalSizeMb { get; set; } = 20;

        /// <summary>Über der Grenze auf mehrere E-Mails verteilen statt mit Fehler abzubrechen.</summary>
        public bool SplitWhenTooLarge { get; set; } = true;

        // --- Ziel ---

        /// <summary>Wohin die Dateien gehen; Standard ist der Versand per E-Mail.</summary>
        public TransferTarget Target { get; set; } = new TransferTarget();

        /// <summary>
        /// Nur bei anderen Zielen als E-Mail: nach der Übertragung eine E-Mail (ohne Anhang) an die
        /// Empfänger senden.
        /// </summary>
        public bool NotifyByMail { get; set; }

        // --- E-Mail ---

        public string To { get; set; } = string.Empty;
        public string Cc { get; set; } = string.Empty;
        public string Bcc { get; set; } = string.Empty;
        public string ReplyTo { get; set; } = string.Empty;

        /// <summary>Leer = Absender aus den Einstellungen.</summary>
        public string FromAddress { get; set; } = string.Empty;
        public string FromName { get; set; } = string.Empty;

        public string Subject { get; set; } = "{job} vom {date}";
        public string Body { get; set; } = "Guten Tag,\r\n\r\nanbei {count} Datei(en) ({size}):\r\n{files}\r\n\r\nDiese E-Mail wurde automatisch erstellt.";
        public bool BodyIsHtml { get; set; }
        public MailPriority Priority { get; set; } = MailPriority.Normal;
        public bool RequestReadReceipt { get; set; }

        // --- Zeitplan ---

        public SendSchedule Schedule { get; set; } = new SendSchedule();

        // --- Nach dem Versand ---

        public AfterSendAction AfterSend { get; set; } = AfterSendAction.Keep;
        public string ArchiveFolder { get; set; } = string.Empty;

        /// <summary>Im Archiv einen Unterordner je Tag anlegen (yyyy-MM-dd).</summary>
        public bool ArchiveDatedSubfolder { get; set; }

        // --- Fehlerbehandlung ---

        /// <summary>Zusätzliche Versuche, wenn der Versand scheitert.</summary>
        public int RetryCount { get; set; } = 2;
        public int RetryDelaySeconds { get; set; } = 30;

        // --- Weitere Ziele, Namen, Schutz, Befehle ---

        /// <summary>
        /// Zusätzliche Ziele neben <see cref="Target"/>. Der Lauf beliefert alle; als gesendet gilt
        /// eine Datei erst, wenn sie überall angekommen ist.
        /// </summary>
        public List<TransferTarget> ExtraTargets { get; set; } = new List<TransferTarget>();

        /// <summary>
        /// Name der Datei am Ziel bzw. als Anhang, z. B. <c>{date:yyyy-MM-dd}_{name}{ext}</c>. Zu den
        /// üblichen Platzhaltern kommen {name} (ohne Endung) und {ext} (mit Punkt). Leer = unverändert.
        /// </summary>
        public string NamePattern { get; set; } = string.Empty;

        /// <summary>Passwort für das ZIP-Archiv (AES-256), mit DPAPI verschlüsselt; leer = kein Passwort.</summary>
        public string ZipPasswordEncrypted { get; set; } = string.Empty;

        /// <summary>
        /// Datei mit dem öffentlichen OpenPGP-Schlüssel des Empfängers. Ist sie angegeben, wird jede
        /// Datei (bzw. das ZIP) vor dem Versand damit verschlüsselt und bekommt die Endung .pgp.
        /// </summary>
        public string PgpPublicKeyFile { get; set; } = string.Empty;

        /// <summary>
        /// Nicht gesendete Dateien zusätzlich am Inhalt (SHA-256) erkennen: Eine umbenannte oder
        /// verschobene, sonst unveränderte Datei geht dann nicht noch einmal raus.
        /// </summary>
        public bool DetectByContent { get; set; }

        /// <summary>Befehlszeile, die vor dem Ermitteln der Dateien läuft; scheitert sie, endet der Lauf.</summary>
        public string PreCommand { get; set; } = string.Empty;

        /// <summary>Befehlszeile, die nach einem erfolgreichen Lauf läuft.</summary>
        public string PostCommand { get; set; } = string.Empty;

        public int CommandTimeoutSeconds { get; set; } = 300;

        /// <summary>Obergrenze für Uploads in KB/s, damit die Leitung für anderes frei bleibt; 0 = ungebremst.</summary>
        public int MaxKilobytesPerSecond { get; set; }

        /// <summary>
        /// Dateien, die dieser Auftrag hochgeladen hat, nach so vielen Tagen am Ziel wieder löschen;
        /// 0 = nie. Gilt nicht für E-Mail und HTTP-Upload.
        /// </summary>
        public int TargetRetentionDays { get; set; }

        public SendJob Clone() {
            var copy = (SendJob)MemberwiseClone();
            copy.Sources = new List<string>(Sources);
            copy.Schedule = Schedule.Clone();
            copy.Target = Target.Clone();
            copy.ExtraTargets = ExtraTargets.Select(t => t.Clone()).ToList();
            return copy;
        }

        /// <summary>
        /// Alle Ziele in der Reihenfolge der Belieferung: Übertragungen zuerst, die E-Mail zuletzt –
        /// scheitert eine Übertragung, geht so keine E-Mail raus, die beim nächsten Versuch doppelt käme.
        /// </summary>
        public List<TransferTarget> AllTargets() {
            var all = new List<TransferTarget> { Target };
            all.AddRange(ExtraTargets);
            return all.OrderBy(t => t.Kind == TransferKind.Mail ? 1 : 0).ToList();
        }

        /// <summary>True, wenn der Auftrag eine E-Mail sendet – als Ziel oder als Benachrichtigung.</summary>
        public bool SendsMail {
            get { return Target.Kind == TransferKind.Mail || ExtraTargets.Any(t => t.Kind == TransferKind.Mail) || NotifyByMail; }
        }
    }
}
