namespace DataSend.Models {
    /// <summary>Ausgang eines Laufs.</summary>
    public enum RunStatus {
        /// <summary>E-Mail wurde gesendet.</summary>
        Success,
        /// <summary>Nichts zu senden, es ging keine E-Mail raus.</summary>
        Skipped,
        /// <summary>E-Mail wurde gesendet, ein Folgeschritt (z. B. Archivieren) schlug fehl.</summary>
        Warning,
        /// <summary>Es ging keine E-Mail raus.</summary>
        Error
    }

    /// <summary>Ein Eintrag im Verlauf: fasst einen Lauf eines Auftrags zusammen.</summary>
    public class RunHistoryEntry {
        public string JobId { get; set; } = string.Empty;
        public string JobName { get; set; } = string.Empty;
        public DateTime StartTime { get; set; }
        public DateTime EndTime { get; set; }
        public RunStatus Status { get; set; }
        public string Message { get; set; } = string.Empty;
        public string Recipients { get; set; } = string.Empty;
        public List<string> Files { get; set; } = new List<string>();
        public long TotalBytes { get; set; }

        /// <summary>Anzahl der E-Mails, auf die die Dateien verteilt wurden.</summary>
        public int MailCount { get; set; }

        /// <summary>Hinweise, die den Lauf nicht verhindert haben, z. B. ausgelassene Dateien.</summary>
        public List<string> Warnings { get; set; } = new List<string>();

        /// <summary>True, wenn der Lauf über die Aufgabenplanung (<c>/run</c>) kam.</summary>
        public bool Unattended { get; set; }

        /// <summary>True bei einer Vorschau: Es wurde nichts gesendet und nichts verschoben.</summary>
        public bool DryRun { get; set; }
    }
}
