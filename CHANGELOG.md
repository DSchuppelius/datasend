# Änderungen

## 1.3.0

### Neu

- **Update aus dem Programm:** Ein Klick auf den Hinweis in der Fußzeile lädt bei der installierten
  Fassung den Installer, prüft ihn (Prüfsumme von GitHub, bei signierten Fassungen dieselbe Signatur
  wie das laufende Programm) und startet ihn; DataSend kommt danach von selbst wieder. Von Hand:
  Einstellungen → Mehr … → Nach Updates suchen.
- **Scharf auf hochauflösenden Bildschirmen:** Bei 150 % oder 200 % Skalierung zeichnet DataSend
  sich selbst in der passenden Größe, statt von Windows unscharf vergrößert zu werden.
- **Abgebrochene Uploads fortsetzen** jetzt auch bei S3, Azure, Dropbox, OneDrive und Google Drive –
  und über den Lauf hinaus: Der nächste Lauf knüpft an, solange die lokale Datei unverändert ist.
- **Prüfsumme nach dem Upload:** Neben der Größe lässt sich der Inhalt vergleichen, wo das Ziel es
  hergibt (Ordner, FTP mit Prüfsummen-Befehl, S3, Azure, Dropbox, Google Drive, privates OneDrive).
- **Bandbreite begrenzen:** Obergrenze in KB/s je Auftrag.
- **Am Ziel aufräumen:** Dateien, die ein Auftrag hochgeladen hat, nach einer Frist in Tagen wieder
  löschen – nur die eigenen, nie fremde Dateien im Zielordner.
- **Verschobene Exe:** DataSend bemerkt beim Start, wenn Aufgabenplanung oder Autostart noch auf
  einen anderen Ort zeigen, und stellt sie um. Von Hand: Einstellungen → Mehr … → Aufgaben neu
  eintragen.
- **Sprachwechsel:** DataSend bietet an, gleich neu zu starten.
- **Englische Anleitung:** [README.en.md](README.en.md).

### Geändert

- Der Hintergrund-Agent startet wieder von selbst, wenn DataSend geöffnet wird und er laufen sollte –
  etwa nach einem Update.

- Englische Oberfläche: Der CSV-Export und die Beschreibung der Aufgaben in der Windows-Aufgabenplanung
  folgen jetzt der Sprache; rund 40 Meldungen, die noch deutsch erschienen, sind übersetzt. Deutsch
  bleibt nur das technische Protokoll (Logdatei).
- „Merkliste leeren“ vergisst nicht mehr, was am Ziel noch zu löschen ist.
- Einstellungen: Der Knopf „Sicherung …“ heißt jetzt „Mehr …“ und enthält auch die neuen Punkte.
- Der Installer spricht auf einem nicht deutschen Windows Englisch.
- S3: Große Dateien gehen in eigenen Teilen hoch (vorher über die Hilfsklasse des AWS-SDK). Bricht
  ein Auftrag endgültig ab, kann ein begonnener Upload in Teilen im Bucket liegen bleiben; eine
  Lebenszyklus-Regel „unvollständige mehrteilige Uploads löschen“ räumt das ab.

### Behoben

- **Update bei laufender Ordnerüberwachung:** Der Installer konnte den Hintergrund-Agenten nicht
  schließen und brach nach etwa einer Minute mit „Datei in Benutzung“ ab. Der Agent beendet sich
  jetzt auf die Aufforderung von Windows selbst (auch beim Abmelden), und der Installer beendet
  ältere Agenten notfalls hart.

## 1.2.0

### Neu

- **Englische Oberfläche:** DataSend richtet sich nach der Sprache von Windows – auf einem deutschen
  Windows ist es deutsch, sonst englisch. In den Einstellungen lässt sich die Sprache fest wählen;
  sie wechselt beim nächsten Start. Übersetzt sind Fenster, Dialoge, Meldungen, Ergebnisse im
  Protokoll, Benachrichtigungen und Fehlermails. Deutsch bleiben das technische Protokoll (Logdatei),
  die Kopfzeilen des CSV-Exports und die Beschreibung der Aufgaben in der Windows-Aufgabenplanung.
- **Signatur:** Exe und Installer lassen sich mit einem Zertifikat aus dem Zertifikatsspeicher
  signieren (`build-package.ps1 -CertificateThumbprint …`). Der öffentliche Teil des Zertifikats, mit
  dem die Releases signiert werden, liegt unter `packaging/DataSend-Signatur.cer`.

## 1.1.0

### Neu

- **Mehrere Ziele je Auftrag:** Ein Auftrag beliefert beliebig viele Ziele, die E-Mail zuletzt. Als
  gesendet gilt eine Datei erst, wenn sie überall angekommen ist.
- **Verschlüsselung:** ZIP-Archive mit Passwort (AES-256) und OpenPGP-Verschlüsselung mit dem
  öffentlichen Schlüssel des Empfängers.
- **Anmeldung am Postausgang per OAuth** für Microsoft 365 / Outlook.com und Gmail / Google
  Workspace.
- **Betrieb ohne angemeldeten Benutzer:** Aufgaben und Hintergrund-Agent lassen sich mit
  hinterlegtem Windows-Kennwort einrichten.
- **Weitere Ziele:** Google Drive, Azure Blob Storage (SAS-Token), Netzwerkfreigaben mit eigenem
  Benutzer und Passwort.
- **Prüfung nach dem Upload:** Die Größe am Ziel wird mit der lokalen Datei verglichen.
- **Abgebrochene Uploads fortsetzen** bei FTP und SFTP.
- **Dateinamen:** reguläre Ausdrücke zum Ein- und Ausschließen; Namensmuster für die Datei am Ziel
  (`{date:yyyy-MM-dd}_{name}{ext}`).
- **Erkennung am Inhalt:** Umbenannte, sonst unveränderte Dateien gehen nicht noch einmal raus.
- **Befehle vor und nach dem Lauf.**
- **Merkliste „schon gesendet“** je Auftrag leeren oder mit dem jetzigen Ordnerinhalt füllen.
- **Sicherung:** Aufträge, Einstellungen, Passwörter und Anmeldungen in einer mit Kennwort
  verschlüsselten Datei – für den Umzug auf einen anderen Rechner.
- **Update-Hinweis** in der Fußzeile, wenn auf GitHub eine neuere Version liegt.
- **Deinstallation** entfernt die geplanten Aufgaben und den Autostart (`/uninstall`).

### Geändert

- Agent und Dateisperre gelten jetzt über alle Sitzungen eines Benutzers hinweg. Der Installer
  schließt einen laufenden Agenten beim Update von selbst. Wer die einzelne Exe austauscht, beendet
  den alten Agenten vorher (Symbol im Infobereich → „Überwachung beenden“); sonst laufen bis zur
  nächsten Anmeldung zwei Agenten nebeneinander.
- Der Auftragsdialog hat einen sechsten Reiter „Erweitert“.

### Projekt

- Die Tests laufen bei jedem Push auf GitHub.
- Das Release signiert Exe und Installer, wenn im Repository ein Zertifikat hinterlegt ist.

## 1.0.0

Erste Veröffentlichung: Versand per E-Mail, in Ordner und auf Freigaben, per FTP/FTPS, SFTP, WebDAV
und HTTP-Upload, nach Amazon S3, Dropbox und OneDrive/SharePoint; nach Zeitplan, bei der Anmeldung
oder per Ordnerüberwachung.
