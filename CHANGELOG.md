# Änderungen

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
