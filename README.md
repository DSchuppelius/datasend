# DataSend

Windows-Programm, das festgelegte Dateien automatisch versendet oder überträgt – per E-Mail, in
einen Ordner oder auf eine Netzwerkfreigabe, per FTP/FTPS, SFTP, WebDAV oder HTTP-Upload, nach
Amazon S3, Dropbox, OneDrive/SharePoint oder Google Drive. Es läuft
nach Zeitplan, bei der Anmeldung oder sobald in einem überwachten Ordner neue Dateien auftauchen.
Oberfläche und Aufbau folgen [DataClean](https://github.com/DSchuppelius/dataclean).

## Installation

Unter [Releases](https://github.com/DSchuppelius/datasend/releases) liegen ein Installer, die
einzelne `DataSend.exe` und ein ZIP. Die Exe läuft unter Windows x64 ohne weitere Dateien; .NET
muss nicht installiert sein. Wie die Pakete entstehen, steht in
[packaging/README.md](packaging/README.md).

## Benutzung

1. Für E-Mails unter **Einstellungen** den Postausgangsserver (SMTP) und die Absenderadresse
   eintragen und mit **Testmail senden** prüfen.
2. Unter **Aufträge** mit **Neu** einen Auftrag anlegen: Dateien, Ziel, Zeitplan.
3. **Vorschau** zeigt, welche Dateien ein Lauf jetzt senden würde, ohne etwas zu senden.

Die **Übersicht** zeigt die anstehenden Sendungen und die letzten Läufe, das **Protokoll** jeden
Lauf mit Dateien und Hinweisen.

### Dateien

Je Zeile eine Quelle: eine Datei, ein Ordner oder ein Muster wie `C:\Berichte\*.pdf`.
Umgebungsvariablen (`%USERPROFILE%`) und Platzhalter (`C:\Berichte\{date:yyyy-MM}`) werden aufgelöst.

- **Auswahl:** alle Dateien, nur seit dem letzten Versand geänderte oder nur noch nicht gesendete
- **Filter:** Unterordner, Ausschlussmuster (`*.tmp; ~$*`), Mindest- und Höchstalter, größte Datei,
  nur die N neuesten, Dateien in Benutzung auslassen
- **Reguläre Ausdrücke:** „Name passt auf“ lässt nur Dateien durch, deren Name passt, etwa
  `^Rechnung_\d{6}\.pdf$`; „nicht auf“ lässt Treffer aus, etwa `_Entwurf|_alt`. Geprüft wird der
  Dateiname ohne Pfad, Groß-/Kleinschreibung zählt nicht. Ohne `^` und `$` genügt ein Treffer
  irgendwo im Namen. Die Ausdrücke gelten zusätzlich zu den Mustern in den Quellen; die Syntax ist
  die von .NET.
- **Wenn nichts da ist:** nichts senden, E-Mail ohne Anhang senden oder als Fehler melden

### Ziel

Jeder Auftrag hat ein Ziel:

| Ziel                         | Angaben                                                          |
|------------------------------|------------------------------------------------------------------|
| E-Mail                       | Empfänger und Text im Reiter „E-Mail“, Dateien als Anhang        |
| Ordner oder Netzwerkfreigabe | Zielordner, z. B. `\\server\freigabe\Eingang`                    |
| FTP / FTPS                   | Server, Port, Verschlüsselung (explizit/implizit), passiver Modus |
| SFTP                         | Server, Passwort oder Schlüsseldatei, Fingerabdruck des Servers  |
| WebDAV                       | Adresse des Ordners, z. B. bei Nextcloud `https://…/remote.php/dav/files/<Name>/<Ordner>` |
| HTTP-Upload                  | Adresse, POST als Formular oder PUT, eigene Kopfzeilen (API-Schlüssel) |
| Amazon S3 und kompatible     | Bucket, Region, Zugriffsschlüssel; Endpunkt für MinIO, Wasabi, Backblaze B2 … |
| Dropbox                      | App-Schlüssel, Ordner; Anmeldung im Browser                      |
| OneDrive / SharePoint        | Anwendungs-ID, Mandant, Ordner; Anmeldung im Browser             |
| Google Drive                 | Client-ID, Geheimnis, Ordner (auch geteilte Ablagen); Anmeldung im Browser |

Der Zielordner darf Platzhalter enthalten (`/eingang/{date:yyyy-MM}`); fehlende Ordner legt
DataSend an. Für alle Ziele außer E-Mail gilt:

- **Schon vorhandene Dateien** überschreiben, unter neuem Namen ablegen („Bericht (2).pdf“) oder
  auslassen (nicht bei HTTP – dort entscheidet der Server)
- **Unterordner der Quelle** am Ziel nachbilden statt alles flach abzulegen
- **Erst als `.part` hochladen**, dann umbenennen, damit am Ziel niemand eine halbe Datei abholt
  (Ordner, FTP, SFTP, WebDAV; die Cloud-Speicher zeigen eine Datei ohnehin erst, wenn sie
  vollständig da ist)
- **Als ZIP** übertragen (Reiter „E-Mail“, Abschnitt Anhänge)
- **Danach eine E-Mail senden**, z. B. „{count} Dateien liegen bereit“
- **Verbindung testen** prüft Erreichbarkeit und Anmeldung. Bei SFTP zeigt der Test den
  Fingerabdruck des Servers und bietet an, ihn zu hinterlegen; spätere Läufe brechen ab, wenn sich
  ein anderer Server meldet.

#### Dropbox, OneDrive und Google Drive einrichten

Alle drei Dienste verlangen eine eigene, kostenlose App-Registrierung; DataSend bringt keine mit.
Angemeldet wird einmal im Browser über **Anmelden …** im Reiter „Ziel“. Ein App-Geheimnis braucht
es bei Dropbox und OneDrive nicht.

- **Dropbox:** Unter <https://www.dropbox.com/developers/apps> eine App mit „Scoped access“
  anlegen und ihr die Berechtigungen `files.content.write` und `files.metadata.read` geben. Den
  „App key“ in DataSend eintragen. Beim Anmelden zeigt Dropbox einen Code, der in DataSend
  einzufügen ist.
- **OneDrive / SharePoint:** Im Microsoft Entra Admin Center eine App registrieren, die delegierte
  Berechtigung `Files.ReadWrite` (für SharePoint-Bibliotheken `Files.ReadWrite.All`) vergeben und
  unter „Authentifizierung“ die öffentlichen Clientflows zulassen. Die „Anwendungs-ID (Client)“
  in DataSend eintragen. Mandant ist `common`, `consumers` (private Konten), `organizations` oder
  die Mandanten-ID. Beim Anmelden zeigt DataSend einen Code, der im Browser einzugeben ist. Ohne
  Laufwerk-ID geht es in das eigene OneDrive, mit ihr in eine SharePoint-Bibliothek.
- **Google Drive:** In der [Google Cloud Console](https://console.cloud.google.com/) ein Projekt
  anlegen, die „Google Drive API“ einschalten, den Zustimmungsbildschirm einrichten und einen
  OAuth-Client vom Typ „Desktop-App“ anlegen. Client-ID und Clientschlüssel („Geheimnis“) in
  DataSend eintragen. Beim Anmelden öffnet sich der Browser; nach der Zustimmung kehrt er von
  selbst zu DataSend zurück (über eine Adresse auf dem eigenen Rechner, `127.0.0.1`).
  - Steht das Projekt auf dem Veröffentlichungsstatus „Test“, verfällt die Anmeldung nach
    **7 Tagen**. Für den Dauerbetrieb die App auf „In Produktion“ stellen (bei einem
    Workspace-Konto genügt der Nutzertyp „Intern“). Google zeigt dann beim Anmelden den Hinweis,
    die App sei nicht überprüft – für die eigene App lässt er sich über „Erweitert“ übergehen.
  - DataSend verlangt den vollen Drive-Zugriff (`drive`), damit auch vorhandene und geteilte
    Ordner als Ziel taugen.
  - Ohne Ordner-ID beginnt der Pfad in „Meine Ablage“. Mit ihr beginnt er in diesem Ordner oder
    in einer geteilten Ablage; die ID steht in der Adresse des Ordners hinter `/folders/`, die
    ganze Adresse einzufügen geht auch.
  - Drive erlaubt mehrere gleichnamige Dateien in einem Ordner. DataSend sucht deshalb vor dem
    Hochladen nach dem Namen und ersetzt bei „Überschreiben“ den Inhalt der vorhandenen Datei;
    ihre Freigaben und ihr Versionsverlauf bleiben erhalten.

Die Anmeldung liegt verschlüsselt in `tokens.json` und gilt nur für dieses Windows-Konto. Verfällt
sie (bei Microsoft nach 90 Tagen ohne Lauf, bei Google nach sechs Monaten ohne Lauf) oder wird sie
widerrufen, meldet der Lauf das, und im Auftrag ist neu anzumelden.

Passwörter liegen verschlüsselt im Auftrag und sind an das Windows-Konto gebunden. Bricht eine
Übertragung mittendrin ab, gelten die schon übertragenen Dateien als erledigt; der nächste Lauf
holt mit der Auswahl „noch nicht gesendete Dateien“ nur den Rest nach.

### E-Mail

An, Cc, Bcc, Antwortadresse, eigener Absender je Auftrag, Priorität, Lesebestätigung, Text oder HTML.
Anhänge gehen einzeln oder als ZIP raus. Über der Größengrenze verteilt DataSend die Dateien auf
mehrere E-Mails („Teil 1 von 3“).

Platzhalter für Betreff, Text, ZIP-Name, Quellpfade und Archivordner:

| Platzhalter                          | Bedeutung                                         |
|--------------------------------------|---------------------------------------------------|
| `{job}`                              | Name des Auftrags                                 |
| `{date}`, `{time}`, `{datetime}`     | Datum und Uhrzeit, auch `{date:yyyy-MM-dd}`       |
| `{yesterday}`                        | Datum von gestern, auch mit Format                |
| `{weekday}`, `{month}`, `{year}`, `{week}` | Wochentag, Monatsname, Jahr, Kalenderwoche  |
| `{count}`, `{size}`, `{files}`       | Anzahl, Gesamtgröße und Liste der Dateien         |
| `{part}`, `{parts}`                  | Nummer und Anzahl der E-Mails bei Aufteilung      |
| `{computer}`, `{user}`               | Rechnername und angemeldeter Benutzer             |

### Zeitplan

| Zeitplan                      | Beispiel                              | Ausgeführt von         |
|-------------------------------|---------------------------------------|------------------------|
| Nur von Hand                  | „Jetzt senden“ oder `/run`            | –                      |
| Einmalig                      | am 02.01.2027 um 06:00                | Aufgabenplanung        |
| Im Intervall                  | alle 30 Minuten, täglich ab 07:00     | Aufgabenplanung        |
| Täglich                       | um 18:00                              | Aufgabenplanung        |
| Wöchentlich                   | Mo, Mi, Fr um 08:00                   | Aufgabenplanung        |
| Monatlich an festen Tagen     | am 1. und 15., am letzten Tag         | Aufgabenplanung        |
| Monatlich an einem Wochentag  | am 3. Freitag, am letzten Montag      | Aufgabenplanung        |
| Bei der Anmeldung             | etwa 20 Sekunden nach der Anmeldung   | Hintergrund-Agent      |
| Ordnerüberwachung             | sobald Dateien im Ordner erscheinen   | Hintergrund-Agent      |

Zeitgesteuerte Aufträge legt DataSend als Aufgaben im Ordner `DataSend` der Windows-Aufgabenplanung
an. Sie laufen auch, wenn DataSend nicht geöffnet ist. War der Rechner zur geplanten Zeit aus, wird
der Lauf beim nächsten Start nachgeholt. Administratorrechte braucht das nicht.

Der **Hintergrund-Agent** (`DataSend.exe /agent`) sitzt im Infobereich und startet über den
Autostart des Benutzers. Er überwacht die Quellordner, wartet nach der letzten Änderung die
eingestellte Zeit ab und sendet dann, was noch nicht gesendet wurde. Netzlaufwerke prüft er
zusätzlich alle 5 Minuten. DataSend trägt ihn ein und aus, je nachdem, ob ein Auftrag ihn braucht.

> [!IMPORTANT]
> Alle automatischen Läufe setzen voraus, dass der Benutzer an Windows angemeldet ist. Das
> SMTP-Passwort ist an sein Windows-Konto gebunden (DPAPI) und Netzlaufwerke sind nur in seiner
> Sitzung verbunden.

### Nach dem Versand

Die gesendeten Dateien bleiben liegen, wandern in einen Archivordner (auf Wunsch mit Unterordner je
Tag, vorhandene Dateien werden nicht überschrieben) oder werden gelöscht.

Scheitert der Versand, wiederholt DataSend ihn so oft wie eingestellt. Bleibt es beim Fehler, steht
er im Protokoll, erscheint als Windows-Benachrichtigung und geht – wenn in den Einstellungen eine
Adresse hinterlegt ist – als Fehlermail raus. Nicht gesendete Dateien werden nie verschoben oder
gelöscht.

### Kommandozeile

| Option                 | Wirkung                                        |
|------------------------|------------------------------------------------|
| `/run=<ID oder Name>`  | Auftrag ohne Fenster ausführen                 |
| `/run-all`             | Alle aktiven Aufträge ausführen                |
| `/dry-run`             | Mit `/run`: nur ermitteln, nichts senden       |
| `/agent`               | Hintergrund-Agent starten                      |
| `/verbose`             | Ausführliches Protokoll                        |
| `/help`, `/?`          | Hilfe anzeigen                                 |

Rückgabewert: 0 = gesendet oder nichts zu tun, 1 = Versand fehlgeschlagen, 2 = Auftrag nicht gefunden.

### Wo die Daten liegen

| Ort                               | Inhalt                                                    |
|-----------------------------------|-----------------------------------------------------------|
| `%APPDATA%\DataSend`              | Aufträge, Einstellungen, Verlauf, Stand gesendeter Dateien, Cloud-Anmeldungen |
| `%LOCALAPPDATA%\DataSend\Logs`    | Protokolle                                                |

Die Umgebungsvariable `DATASEND_DATA_DIR` lenkt den ersten Ordner um. Aufträge lassen sich über
**Exportieren** und **Importieren** auf einen anderen Rechner übertragen; das SMTP-Passwort wandert
dabei nicht mit.

## Entwicklung

Voraussetzung ist das .NET 10 SDK.

```powershell
dotnet build
dotnet test
```

Die Tests senden über MailKit an einen SMTP-Server, der nur für den Test auf localhost lauscht. Ob
die Aufgabenplanung alle Zeitplanarten annimmt, prüft ein Test nur auf Wunsch, weil er echte
Aufgaben anlegt und wieder entfernt:

```powershell
$env:DATASEND_TEST_SCHEDULER = "1"; dotnet test
```

FTP, FTPS und SFTP lassen sich gegen lokale Testserver prüfen. Dafür braucht es Python mit
`pyftpdlib`, `pyopenssl` und `paramiko`:

```powershell
$srv = "$env:TEMP\datasend-srv"; New-Item -ItemType Directory -Force "$srv\ftp", "$srv\sftp"
python DataSend.Tests\TestServers\make_cert.py "$srv\cert.pem"
Start-Process python "DataSend.Tests\TestServers\ftp_server.py $srv\ftp 2121"
Start-Process python "DataSend.Tests\TestServers\ftp_server.py $srv\ftp 2122 $srv\cert.pem"
Start-Process python "DataSend.Tests\TestServers\sftp_server.py $srv\sftp 2222"
$env:DATASEND_TEST_SERVERS = $srv; dotnet test --filter "FullyQualifiedName~ServerIntegrationTests"
```

S3 lässt sich gegen jeden S3-kompatiblen Testserver prüfen, etwa `moto_server -p 5000`
(`pip install "moto[server,s3]"`):

```powershell
$env:DATASEND_TEST_S3 = "http://127.0.0.1:5000"; dotnet test --filter "FullyQualifiedName~S3IntegrationTests"
```

Dropbox, OneDrive und Google Drive prüfen die Tests gegen nachgebaute Server auf localhost; gegen die echten
Dienste lässt sich das nur mit einem eigenen Konto ausprobieren.

Ein weiterer Übertragungsweg ist eine Klasse, die `IFileTransport` umsetzt
(`Services/Transfers/`); für Ziele mit Ordnern genügen die vier Grundoperationen von
`FolderSessionBase`.

Die Oberfläche (`UI/`) stammt aus DataClean und rechnet in festen Pixeln; die Anwendung läuft
deshalb wie DataClean ohne eigene DPI-Skalierung.
