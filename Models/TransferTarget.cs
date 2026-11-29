namespace DataSend.Models {
    /// <summary>Weg, auf dem ein Auftrag seine Dateien abliefert.</summary>
    public enum TransferKind {
        Mail,
        /// <summary>Lokaler Ordner oder Netzwerkfreigabe (UNC).</summary>
        Folder,
        /// <summary>FTP, wahlweise mit TLS (FTPS).</summary>
        Ftp,
        Sftp,
        /// <summary>WebDAV, z. B. Nextcloud, ownCloud oder SharePoint.</summary>
        WebDav,
        /// <summary>Upload an eine Web-Adresse per POST (Formular) oder PUT.</summary>
        Http,
        /// <summary>Amazon S3 und kompatible Speicher (MinIO, Wasabi, Backblaze B2 …).</summary>
        S3,
        Dropbox,
        /// <summary>OneDrive oder eine SharePoint-Bibliothek über Microsoft Graph.</summary>
        OneDrive,
        /// <summary>Google Drive, auch geteilte Ablagen.</summary>
        GoogleDrive,
        /// <summary>Azure Blob Storage; <see cref="TransferTarget.Host"/> ist die Adresse des Containers, das Passwort das SAS-Token.</summary>
        AzureBlob
    }

    public enum FtpSecurity {
        None,
        /// <summary>TLS nach dem Verbinden (AUTH TLS), meist Port 21.</summary>
        Explicit,
        /// <summary>TLS ab dem ersten Byte, meist Port 990.</summary>
        Implicit
    }

    /// <summary>Verhalten, wenn am Ziel schon eine Datei gleichen Namens liegt.</summary>
    public enum ExistingFileAction {
        Overwrite,
        /// <summary>Unter neuem Namen ablegen: "Bericht (2).pdf".</summary>
        Rename,
        Skip
    }

    public enum HttpUploadMethod {
        /// <summary>Formular-Upload (multipart/form-data), je Datei eine Anfrage.</summary>
        PostMultipart,
        /// <summary>Dateiinhalt per PUT an Adresse + Dateiname.</summary>
        Put
    }

    /// <summary>
    /// Ziel einer Übertragung. Welche Felder gelten, hängt von <see cref="Kind"/> ab; bei
    /// <see cref="TransferKind.Mail"/> stehen Empfänger und Text direkt im Auftrag.
    /// </summary>
    public class TransferTarget {
        public TransferKind Kind { get; set; } = TransferKind.Mail;

        /// <summary>FTP und SFTP: Servername.</summary>
        public string Host { get; set; } = string.Empty;

        /// <summary>FTP und SFTP; 0 = üblicher Port des Protokolls.</summary>
        public int Port { get; set; }

        public string User { get; set; } = string.Empty;

        /// <summary>
        /// Mit DPAPI an das Windows-Konto gebunden. Bei SFTP mit Schlüsseldatei ist es deren Passphrase,
        /// bei S3 das Geheimnis zum Zugriffsschlüssel, bei Google Drive das Clientgeheimnis.
        /// </summary>
        public string PasswordEncrypted { get; set; } = string.Empty;

        /// <summary>
        /// Wohin die Dateien gehen: Ordner (lokal, UNC oder auf dem Server) bzw. die Adresse (URL)
        /// bei WebDAV und HTTP. Platzhalter wie {date:yyyy-MM} werden aufgelöst.
        /// </summary>
        public string Path { get; set; } = string.Empty;

        /// <summary>
        /// S3: Bucket. OneDrive: ID des Laufwerks; leer = das eigene OneDrive. Google Drive: ID des
        /// Ordners oder der geteilten Ablage, ab der <see cref="Path"/> gilt; leer = "Meine Ablage".
        /// </summary>
        public string Container { get; set; } = string.Empty;

        /// <summary>S3: Region, z. B. eu-central-1.</summary>
        public string Region { get; set; } = string.Empty;

        /// <summary>
        /// Dropbox, OneDrive und Google Drive: Schlüssel, unter dem die Anmeldung (das Aktualisierungstoken)
        /// im Tokenspeicher liegt. Bei diesen Zielen ist <see cref="User"/> die App-, Anwendungs- bzw. Client-ID
        /// und <see cref="Host"/> bei OneDrive der Mandant; bei S3 ist <see cref="Host"/> der Endpunkt.
        /// </summary>
        public string TokenId { get; set; } = string.Empty;

        public FtpSecurity FtpSecurity { get; set; } = FtpSecurity.Explicit;
        public bool FtpPassive { get; set; } = true;

        /// <summary>SFTP: private Schlüsseldatei (OpenSSH- oder PEM-Format) statt Passwort.</summary>
        public string PrivateKeyFile { get; set; } = string.Empty;

        /// <summary>
        /// SFTP: erwarteter SHA256-Fingerabdruck des Servers. Leer = jeden Server annehmen.
        /// </summary>
        public string HostKeyFingerprint { get; set; } = string.Empty;

        public HttpUploadMethod HttpMethod { get; set; } = HttpUploadMethod.PostMultipart;

        /// <summary>HTTP-POST: Name des Formularfelds mit der Datei.</summary>
        public string HttpFieldName { get; set; } = "file";

        /// <summary>HTTP und WebDAV: zusätzliche Kopfzeilen, je Zeile "Name: Wert" (z. B. ein API-Schlüssel).</summary>
        public string HttpHeaders { get; set; } = string.Empty;

        public ExistingFileAction WhenExists { get; set; } = ExistingFileAction.Overwrite;

        /// <summary>Unterordner der Quelle am Ziel nachbilden, statt alles flach abzulegen.</summary>
        public bool KeepFolderStructure { get; set; }

        /// <summary>
        /// Erst als ".part" hochladen und dann umbenennen, damit am Ziel niemand eine halbe Datei
        /// abholt.
        /// </summary>
        public bool UseTempName { get; set; }

        /// <summary>
        /// Nach dem Hochladen die Größe am Ziel mit der lokalen vergleichen; eine Abweichung gilt als
        /// fehlgeschlagener Versuch. Ziele, die keine Größe verraten (HTTP-Upload), prüfen nichts.
        /// </summary>
        public bool VerifyUpload { get; set; } = true;

        /// <summary>
        /// Zusätzlich zur Größe die Prüfsumme vergleichen, wo das Ziel eine liefert oder beim Hochladen
        /// selbst prüft. Kostet einen zweiten Lesedurchgang über die lokale Datei.
        /// </summary>
        public bool VerifyChecksum { get; set; }

        /// <summary>
        /// Obergrenze für den Upload in KB/s, vom Lauf aus dem Auftrag übernommen; 0 = ungebremst.
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public int RateLimitKb { get; set; }

        /// <summary>FTPS, WebDAV und HTTP: auch selbst signierte oder abgelaufene Zertifikate annehmen.</summary>
        public bool AcceptInvalidCertificates { get; set; }

        public int TimeoutSeconds { get; set; } = 60;

        public TransferTarget Clone() {
            return (TransferTarget)MemberwiseClone();
        }
    }
}
