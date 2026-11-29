# DataSend

Windows-Programm, das festgelegte Dateien automatisch versendet oder überträgt – per E-Mail, in
einen Ordner oder auf eine Netzwerkfreigabe, per FTP/FTPS, SFTP, WebDAV oder HTTP-Upload, nach
Amazon S3, Azure Blob Storage, Dropbox, OneDrive/SharePoint oder Google Drive, auf Wunsch an mehrere
Ziele zugleich und verschlüsselt. Es läuft nach Zeitplan, bei der Anmeldung oder sobald in einem
überwachten Ordner neue Dateien auftauchen.
Oberfläche und Aufbau folgen [DataClean](https://github.com/DSchuppelius/dataclean).

*English: [README.en.md](README.en.md)*

![Übersicht](docs/uebersicht.png)

## Installation

Unter [Releases](https://github.com/DSchuppelius/datasend/releases) liegen ein Installer, die
einzelne `DataSend.exe` und ein ZIP. Die Exe läuft unter Windows x64 ohne weitere Dateien; .NET
muss nicht installiert sein. Wie die Pakete entstehen, steht in
[packaging/README.md](packaging/README.md), was sich geändert hat, in [CHANGELOG.md](CHANGELOG.md).

Windows SmartScreen warnt beim ersten Start; über „Weitere Informationen“ lässt sich das Programm
ausführen. Trägt ein Paket eine Signatur, stammt sie von einem selbst ausgestellten Zertifikat
(„Daniel Jörg Schuppelius“): Sie belegt, dass die Datei unverändert vom Herausgeber kommt, aber
Windows kennt den Aussteller nicht, und die Warnung bleibt. Näheres steht in
[packaging/README.md](packaging/README.md).

Liegt auf GitHub eine neuere Version, zeigt DataSend das in der Fußzeile an (abschaltbar in den
Einstellungen; von Hand unter Einstellungen → Mehr … → Nach Updates suchen). Ein Klick darauf lädt
bei der installierten Fassung den Installer, prüft ihn und startet ihn; DataSend schließt sich kurz
und kommt mit der neuen Version wieder. Ausgeführt wird der Installer nur, wenn er zur Prüfsumme
passt, die GitHub nennt, und – bei signierten Fassungen – dieselbe Signatur trägt wie das laufende
Programm. Wer die einzelne Exe oder das ZIP benutzt, landet auf der Release-Seite und tauscht die
Datei selbst.

Die Oberfläche gibt es auf **Deutsch und Englisch**. DataSend richtet sich nach der Sprache von
Windows; in den Einstellungen lässt sie sich fest wählen. Sie wechselt beim nächsten Start – DataSend
bietet an, gleich neu zu starten. Auf Bildschirmen mit 150 % oder 200 % Skalierung zeichnet DataSend
sich selbst in der passenden Größe und bleibt scharf.

## Benutzung

1. Für E-Mails unter **Einstellungen** den Postausgangsserver (SMTP) und die Absenderadresse
   eintragen und mit **Testmail senden** prüfen.
2. Unter **Aufträge** mit **Neu** einen Auftrag anlegen: Dateien, Ziel, Zeitplan.
3. **Vorschau** zeigt, welche Dateien ein Lauf jetzt senden würde, ohne etwas zu senden.

Die **Übersicht** zeigt die anstehenden Sendungen und die letzten Läufe, das **Protokoll** jeden
Lauf mit Dateien und Hinweisen.

![Auftrag bearbeiten](docs/auftrag.png)

### Dateien

Je Zeile eine Quelle: eine Datei, ein Ordner oder ein Muster wie `C:\Berichte\*.pdf`.
Umgebungsvariablen (`%USERPROFILE%`) und Platzhalter (`C:\Berichte\{date:yyyy-MM}`) werden aufgelöst.

- **Auswahl:** alle Dateien, nur seit dem letzten Versand geänderte oder nur noch nicht gesendete.
  DataSend merkt sich je Auftrag Pfad, Änderungsdatum und Größe der gesendeten Dateien. Mit
  **auch am Inhalt erkennen** kommt eine Prüfsumme dazu: Eine umbenannte oder verschobene, sonst
  unveränderte Datei geht dann nicht noch einmal raus. Über **Gesendet …** in der Auftragsliste
  lässt sich diese Merkliste leeren (alles erneut senden) oder mit dem jetzigen Ordnerinhalt füllen.
- **Filter:** Unterordner, Ausschlussmuster (`*.tmp; ~$*`), Mindest- und Höchstalter, größte Datei,
  nur die N neuesten, Dateien in Benutzung auslassen
- **Reguläre Ausdrücke:** „Name passt auf“ lässt nur Dateien durch, deren Name passt, etwa
  `^Rechnung_\d{6}\.pdf$`; „nicht auf“ lässt Treffer aus, etwa `_Entwurf|_alt`. Geprüft wird der
  Dateiname ohne Pfad, Groß-/Kleinschreibung zählt nicht. Ohne `^` und `$` genügt ein Treffer
  irgendwo im Namen. Die Ausdrücke gelten zusätzlich zu den Mustern in den Quellen; die Syntax ist
  die von .NET.
- **Wenn nichts da ist:** nichts senden, E-Mail ohne Anhang senden oder als Fehler melden

### Ziel

Jeder Auftrag hat ein Ziel oder mehrere. Weitere Ziele kommen im Reiter „Ziel“ über **+** dazu,
etwa „per E-Mail an den Steuerberater und zusätzlich ins Archiv“. Der Lauf beliefert sie der Reihe
nach, die E-Mail zuletzt. Als gesendet gilt eine Datei erst, wenn sie überall angekommen ist;
scheitert ein Ziel, kommt sie beim nächsten Lauf für alle wieder. Ein Auftrag kann nur ein
E-Mail-Ziel haben.

| Ziel                         | Angaben                                                          |
|------------------------------|------------------------------------------------------------------|
| E-Mail                       | Empfänger und Text im Reiter „E-Mail“, Dateien als Anhang        |
| Ordner oder Netzwerkfreigabe | Zielordner, z. B. `\\server\freigabe\Eingang`; für Freigaben mit eigener Anmeldung Benutzer und Passwort |
| FTP / FTPS                   | Server, Port, Verschlüsselung (explizit/implizit), passiver Modus |
| SFTP                         | Server, Passwort oder Schlüsseldatei, Fingerabdruck des Servers  |
| WebDAV                       | Adresse des Ordners, z. B. bei Nextcloud `https://…/remote.php/dav/files/<Name>/<Ordner>` |
| HTTP-Upload                  | Adresse, POST als Formular oder PUT, eigene Kopfzeilen (API-Schlüssel) |
| Amazon S3 und kompatible     | Bucket, Region, Zugriffsschlüssel; Endpunkt für MinIO, Wasabi, Backblaze B2 … |
| Azure Blob Storage           | Adresse des Containers und SAS-Token (oder die ganze SAS-URL), Ordner |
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
- **Prüfen nach dem Hochladen:** In der Stufe „Größe prüfen“ (Vorgabe) vergleicht DataSend die
  Größe am Ziel mit der lokalen Datei. Eine Abweichung gilt als fehlgeschlagener Versuch und wird
  wiederholt – wichtig vor allem zusammen mit „nach dem Versand löschen“. Der HTTP-Upload verrät
  keine Größe und prüft nichts.
  „Größe und Prüfsumme prüfen“ vergleicht zusätzlich den Inhalt und kostet dafür einen zweiten
  Lesedurchgang über die lokale Datei. Wie geprüft wird, hängt am Ziel:

  | Ziel | Prüfsumme |
  |---|---|
  | Ordner, Freigabe | Die Kopie wird zurückgelesen (auf einer Freigabe also noch einmal über das Netz) |
  | FTP | nur wenn der Server einen Prüfsummen-Befehl kennt (HASH, XMD5, XSHA1 …) |
  | S3, Azure | Die Prüfsumme geht mit; der Speicher lehnt ab, was unterwegs verändert wurde |
  | Dropbox, Google Drive | Vergleich mit der Prüfsumme, die der Dienst nennt |
  | OneDrive | bei privaten Konten; OneDrive for Business und SharePoint nennen nur einen eigenen Wert, dort bleibt es bei der Größe |
  | SFTP, WebDAV | keine – es bleibt bei der Größe |

- **Abgebrochene Uploads fortsetzen:** Bricht ein Upload ab, knüpft der nächste Versuch an, statt
  eine große Datei von vorn zu senden – bei FTP, SFTP, S3, Azure, Dropbox, OneDrive und Google
  Drive. Das gilt für die Wiederholungen eines Laufs und, bei Dateien ab 1 MB, auch für den
  nächsten Lauf (bis zu sechs Tage später), solange die lokale Datei unverändert ist. Dateien, die
  DataSend für den Versand erst erzeugt (ZIP, PGP), entstehen bei jedem Lauf neu und werden nur
  innerhalb des Laufs fortgesetzt. WebDAV, HTTP und Ordner beginnen immer von vorn.
- **Als ZIP** übertragen (Reiter „E-Mail“, Abschnitt Anhänge)
- **Danach eine E-Mail senden**, z. B. „{count} Dateien liegen bereit“
- **Verbindung testen** prüft Erreichbarkeit und Anmeldung. Bei SFTP zeigt der Test den
  Fingerabdruck des Servers und bietet an, ihn zu hinterlegen; spätere Läufe brechen ab, wenn sich
  ein anderer Server meldet.

Google Cloud Storage geht über das S3-Ziel: Endpunkt `https://storage.googleapis.com` und ein
HMAC-Schlüssel aus den Interoperabilitäts-Einstellungen des Buckets. HTTP-Verbindungen (WebDAV,
HTTP-Upload, Cloud-Speicher) nutzen den Proxy, der in Windows eingestellt ist.

#### Azure Blob Storage einrichten

Im Azure-Portal am Container unter „Freigegebene Zugriffstoken“ ein SAS-Token erzeugen, mit den
Rechten **Erstellen** und **Schreiben**. Sollen vorhandene Dateien erkannt und Uploads geprüft
werden, zusätzlich **Lesen** und **Auflisten**. In DataSend entweder die Adresse des Containers
(`https://konto.blob.core.windows.net/container`) und das Token getrennt eintragen oder die ganze
„Blob-SAS-URL“ in das Adressfeld einfügen. Das Token hat ein Ablaufdatum; danach scheitern die
Läufe, bis ein neues eingetragen ist.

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

#### Anmeldung am Postausgang: Passwort oder OAuth

In den Einstellungen steht unter „Anmeldung“, wie sich DataSend am Postausgangsserver ausweist:

- **Benutzer und Passwort** – für eigene Mailserver und die meisten Anbieter. Gmail nimmt hier nur
  ein App-Passwort an.
- **Microsoft 365 / Outlook.com (OAuth)** – Microsoft schaltet die Anmeldung mit Passwort für SMTP
  ab. Im Microsoft Entra Admin Center eine App registrieren, die delegierte Berechtigung
  `SMTP.Send` (Office 365 Exchange Online) vergeben und die öffentlichen Clientflows zulassen. Im
  Mandanten muss „Authentifiziertes SMTP“ für das Postfach erlaubt sein. In DataSend die
  Anwendungs-ID und als Benutzer die Adresse des Postfachs eintragen, dann **Anmelden …**.
- **Gmail / Google Workspace (OAuth)** – in der Google Cloud Console einen OAuth-Client vom Typ
  „Desktop-App“ anlegen und die Gmail-API einschalten; Client-ID und Geheimnis eintragen, dann
  **Anmelden …**. Google bietet für SMTP nur den vollen Zugriff auf das Postfach
  (`https://mail.google.com/`) an. Für den Veröffentlichungsstatus gilt dasselbe wie bei Google
  Drive: Im Status „Test“ verfällt die Anmeldung nach 7 Tagen.

#### Verschlüsseln und umbenennen (Reiter „Erweitert“)

- **Name am Ziel:** ein Muster wie `{date:yyyy-MM-dd}_{name}{ext}` benennt die Dateien am Ziel und
  als Anhang um. `{name}` ist der Dateiname ohne Endung, `{ext}` die Endung mit Punkt, `{filedate}`
  das Änderungsdatum der Datei. Die Quelldateien bleiben, wie sie sind.
- **ZIP-Passwort:** verschlüsselt das ZIP-Archiv mit AES-256. Zum Öffnen braucht der Empfänger ein
  Programm wie 7-Zip; der Windows-Explorer kann AES-verschlüsselte ZIPs nicht entpacken. Das
  Passwort muss den Empfänger auf einem anderen Weg erreichen.
- **PGP-Schlüssel:** Mit dem öffentlichen OpenPGP-Schlüssel des Empfängers (`.asc`) verschlüsselt
  DataSend jede Datei bzw. das ZIP; sie bekommen die Endung `.pgp`. Öffnen kann sie nur, wer den
  privaten Schlüssel hat, etwa mit GnuPG oder Kleopatra. Signiert wird nicht.
- **Befehl vorher / nachher:** eine Befehlszeile, die vor dem Ermitteln der Dateien bzw. nach
  einem erfolgreichen Lauf über `cmd.exe` läuft – etwa ein Export, der die Dateien erst erzeugt.
  Scheitert der Befehl vorher, wird nichts gesendet. Die Befehle erfahren den Auftrag über
  `%DATASEND_JOB%`, der Befehl nachher außerdem `%DATASEND_STATUS%` und `%DATASEND_FILE_COUNT%`.
- **Bandbreite:** eine Obergrenze in KB/s für die Uploads des Auftrags, damit die Leitung für
  anderes frei bleibt. Sie gilt für jedes Ziel des Auftrags außer der E-Mail.
- **Am Ziel löschen nach … Tagen:** DataSend merkt sich, was der Auftrag hochgeladen hat, und löscht
  diese Dateien nach Ablauf der Frist beim nächsten erfolgreichen Lauf wieder – nur die eigenen,
  nie fremde Dateien im Zielordner. Geht eine Datei erneut an denselben Platz, zählt die Frist ab
  dem neuen Upload. Bei Google Drive und OneDrive landen die Dateien im Papierkorb des Dienstes.
  Die Frist gilt für Dateien, die hochgeladen werden, während sie eingetragen ist; E-Mail und
  HTTP-Upload sind ausgenommen. Wird der Auftrag gelöscht, bleibt am Ziel liegen, was noch dort ist.

#### Platzhalter

Für Betreff, Text, ZIP-Name, Quellpfade und Archivordner:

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

#### Ohne angemeldeten Benutzer

Ohne weiteres Zutun laufen die Aufträge nur, solange der Benutzer an Windows angemeldet ist. Mit
der Einstellung **Aufträge auch ausführen, wenn niemand angemeldet ist** trägt DataSend die
Aufgaben mit hinterlegtem Windows-Kennwort ein; sie laufen dann auch auf einem Server, an dem
niemand angemeldet ist. Der Hintergrund-Agent startet in diesem Fall mit dem Rechner statt mit der
Anmeldung und hat kein Symbol im Infobereich; Aufträge „bei der Anmeldung“ laufen dann beim Start
des Rechners.

- DataSend fragt das Windows-Kennwort beim Einschalten und danach einmal je Sitzung, wenn ein
  Auftrag gespeichert wird. Es speichert das Kennwort nicht; Windows verwahrt es bei der Aufgabe.
- Nach einer Änderung des Windows-Kennworts laufen die Aufgaben nicht mehr, bis die Einstellung
  einmal aus- und wieder eingeschaltet wurde.
- Das Konto braucht das Recht „Anmelden als Stapelverarbeitungsauftrag“. Administratoren haben es;
  bei anderen Konten meldet DataSend, wenn es fehlt.
- Netzlaufwerke mit Buchstaben gibt es ohne Anmeldung nicht. Quellen und Ziele auf Freigaben
  deshalb als `\\server\freigabe\…` angeben.
- Die Läufe arbeiten weiter unter dem Benutzerkonto, weil Passwörter und Anmeldungen daran
  gebunden sind (DPAPI).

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
| `/uninstall`           | Geplante Aufgaben und Autostart entfernen, Agent beenden |
| `/help`, `/?`          | Hilfe anzeigen                                 |

Rückgabewert: 0 = gesendet oder nichts zu tun, 1 = Versand fehlgeschlagen, 2 = Auftrag nicht gefunden.

### Wo die Daten liegen

| Ort                               | Inhalt                                                    |
|-----------------------------------|-----------------------------------------------------------|
| `%APPDATA%\DataSend`              | Aufträge, Einstellungen, Verlauf, Stand gesendeter Dateien, Cloud-Anmeldungen |
| `%LOCALAPPDATA%\DataSend\Logs`    | Protokolle                                                |

Die Umgebungsvariable `DATASEND_DATA_DIR` lenkt den ersten Ordner um.

Für den Umzug auf einen anderen Rechner oder ein anderes Windows-Konto gibt es zwei Wege:

- **Sicherung** (Einstellungen → Mehr …) nimmt alles mit: Aufträge, Einstellungen, Passwörter,
  Anmeldungen und die Merklisten „schon gesendet“. Die Datei ist mit einem Kennwort verschlüsselt,
  das Sie beim Erstellen wählen; ohne es lässt sie sich nicht einspielen. Die Einstellung „ohne
  Anmeldung ausführen“ ist nach dem Einspielen aus und wird am neuen Konto neu gesetzt.
- **Exportieren / Importieren** (Aufträge) überträgt nur die Aufträge, ohne Passwörter – zum
  Weitergeben einer Vorlage. Importierte Aufträge sind zunächst inaktiv.

Passwörter und Anmeldungen sind sonst an das Windows-Konto gebunden (DPAPI); die Dateien aus
`%APPDATA%\DataSend` einfach zu kopieren reicht deshalb nicht.

Die geplanten Aufgaben und der Autostart des Agenten merken sich den Pfad der Exe. Wird sie
verschoben oder von der einzelnen Exe auf die installierte Fassung gewechselt, bemerkt DataSend das
beim nächsten Start und stellt die Aufgaben um – ohne Rückfrage, wenn es die alte Exe nicht mehr
gibt, sonst nach einer Frage. Von Hand geht es unter Einstellungen → Mehr … → Aufgaben neu
eintragen.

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

Dropbox, OneDrive, Google Drive und Azure prüfen die Tests gegen nachgebaute Server auf localhost,
ebenso die OAuth-Anmeldung am Postausgang; gegen die echten Dienste lässt sich das nur mit einem
eigenen Konto ausprobieren. Bei jedem Push laufen die Tests auf GitHub
(`.github/workflows/ci.yml`).

Die Texte der Oberfläche stehen im Code auf Deutsch. Die englischen liegen in `Lang/en.txt`, je
Zeile `deutscher Text ==> englischer Text`; Einträge mit Platzhaltern (`{0}`) passen auf
zusammengesetzte Meldungen. Ein Test baut die ganze Oberfläche in beiden Sprachen auf und schlägt
fehl, wenn eine neue Beschriftung dort fehlt; ein zweiter liest alle Meldungen aus dem Quelltext und
verlangt für jede einen Eintrag.

Ein weiterer Übertragungsweg ist eine Klasse, die `IFileTransport` umsetzt
(`Services/Transfers/`); für Ziele mit Ordnern genügen die vier Grundoperationen von
`FolderSessionBase`.

Die Oberfläche (`UI/`) stammt aus DataClean und ist in Pixeln für 100 % entworfen. Auf Bildschirmen
mit höherer Skalierung vergrößert jedes Fenster sich und seinen Inhalt beim Laden einmal im Ganzen
(`UI/Dpi.cs`); die Zeichenroutinen der eigenen Steuerelemente nehmen ihre Maße durch `Dpi.S(…)`.
Maßgeblich ist die Skalierung des Hauptbildschirms bei der Anmeldung – auf einem zweiten Bildschirm
mit anderer Skalierung rechnet Windows das Fenster um. Ohne passenden Bildschirm lässt sich das mit
`$env:DATASEND_UI_SCALE = "1.5"` ausprobieren.
