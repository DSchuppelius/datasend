# DataSend – Paketierung / Veröffentlichung

Dieses Verzeichnis enthält das Skript und die Installer-Definition, aus denen die
verteilbaren Pakete von DataSend entstehen: ein Installer, die einzelne Exe und ein
portables ZIP.

## Release veröffentlichen

1. Alle Änderungen committen und pushen. Gebaut wird der Stand des Tags.
2. Die Version taggen und das Tag pushen:

   ```powershell
   git tag v1.0.0
   git push origin v1.0.0
   ```

Der Workflow `.github/workflows/release.yml` baut und testet dann und veröffentlicht
ein Release mit diesen Dateien. Die Version kommt aus dem Tag, die Release-Notizen
erzeugt GitHub aus den Commits.

| Datei                          | Inhalt                          |
|--------------------------------|---------------------------------|
| `DataSend-Setup-<Version>.exe` | Installer                       |
| `DataSend.exe`                 | Programm ohne Installation      |
| `DataSend-<Version>.zip`       | Programm, Lizenz und Anleitung  |

Schlägt ein Schritt fehl, entsteht kein Release. Gibt es zum Tag schon ein Release,
etwa weil es auf GitHub zusammen mit dem Tag angelegt wurde, behält es seinen Text
und bekommt nur die Dateien. Ein Release zu einem schon vorhandenen Tag startet den
Workflow nicht.

Ohne Tag lässt er sich unter **Actions → Release → Run workflow** als Probelauf
starten. Die Dateien liegen danach als Build-Artefakt am Lauf.

Bei jedem Push auf `main` und bei jedem Pull Request baut und testet außerdem
`.github/workflows/ci.yml`; dieser Workflow veröffentlicht nichts.

## Signieren

Signiert wird mit einem selbst ausgestellten Zertifikat auf den Namen „Daniel Jörg
Schuppelius“. Sein öffentlicher Teil liegt hier als `DataSend-Signatur.cer`; der private
Schlüssel liegt nur im Windows-Zertifikatsspeicher des Herausgebers.

Was die Signatur leistet und was nicht:

- Sie belegt, dass Exe und Installer seit dem Signieren nicht verändert wurden und von
  dem stammen, der den Schlüssel hat. Prüfen lässt sich das in den Eigenschaften der
  Datei unter „Digitale Signaturen“ oder mit `Get-AuthenticodeSignature`.
- Windows kennt den Aussteller nicht. SmartScreen warnt deshalb weiter beim ersten Start,
  und die Signatur gilt als „nicht vertrauenswürdig“. Das ändert nur ein Zertifikat einer
  anerkannten Zertifizierungsstelle (kostenpflichtig) – oder, auf eigenen Rechnern, das
  Installieren von `DataSend-Signatur.cer` unter „Vertrauenswürdige Stammzertifizierungsstellen“
  und „Vertrauenswürdige Herausgeber“.

Lokal signiert das Skript aus dem Zertifikatsspeicher:

```powershell
./packaging/build-package.ps1 -RunTests -CertificateThumbprint 4E7966E84B52B39CEE5F07A9E4AF5DC159CD6A1B
```

Der Release-Workflow signiert die Exe und den Installer, sobald im Repository unter
**Settings → Secrets and variables → Actions** zwei Secrets hinterlegt sind:

| Secret             | Inhalt                                                        |
|--------------------|---------------------------------------------------------------|
| `SIGN_CERTIFICATE` | PFX-Datei des Code-Signing-Zertifikats, Base64-kodiert        |
| `SIGN_PASSWORD`    | Kennwort der PFX-Datei                                        |

```powershell
[Convert]::ToBase64String([IO.File]::ReadAllBytes('zertifikat.pfx')) | Set-Clipboard
```

Ohne die Secrets entstehen dieselben Dateien unsigniert. Lokal signiert
`build-package.ps1 -CertificateFile zertifikat.pfx -CertificatePassword …`; dafür braucht es
`signtool.exe` aus dem Windows SDK. Zertifikate, deren Schlüssel auf einem Token oder in
einem Cloud-HSM liegt (bei neu ausgestellten Zertifikaten üblich), lassen sich nicht als
PFX exportieren – dann muss der Signierschritt auf das Werkzeug des Anbieters umgestellt
werden.

## Voraussetzungen zum lokalen Bauen

- .NET 10 SDK
- Für den Installer: Inno Setup 6.3 oder neuer (liegt es nicht am üblichen Ort, `-IsccPath` angeben)

## Pakete lokal erstellen

```powershell
# Aus dem Projektstamm ausführen:
./packaging/build-package.ps1 -RunTests -Installer
```

Ohne `-Version` gilt die Version aus `datasend.csproj`. Das Ergebnis liegt unter
`artifacts/`.

Die `DataSend.exe` ist eine einzelne, eigenständige Datei für Windows x64: Die
.NET-Laufzeit und alle Bibliotheken stecken darin. Sie ist deshalb rund 55 MB groß,
braucht auf dem Zielrechner aber keine Installation von .NET.

## Installation beim Endanwender

Der Installer legt DataSend unter `%ProgramFiles%\DataSend` ab, trägt es ins Startmenü
ein und bietet am Ende an, es zu starten. Beim ZIP genügt es, den Inhalt in einen
Ordner zu entpacken; die einzelne `DataSend.exe` läuft ohne weitere Dateien.

Aufträge, Einstellungen und Anmeldungen liegen je Benutzer unter `%APPDATA%\DataSend`,
die Protokolle unter `%LOCALAPPDATA%\DataSend`. Sie hängen nicht am Ort der Exe.

- **Update:** Ein neuer Installer ersetzt die alte Version; Aufträge und Einstellungen
  bleiben. Läuft der Hintergrund-Agent (Ordnerüberwachung), schließt ihn der Installer: Ab
  Version 1.3 beendet sich der Agent auf die Aufforderung selbst, ältere beendet der Installer
  hart (`CloseApplications=force`). Der Installer bis 1.2.0 konnte das nicht und brach mit
  „Datei in Benutzung“ ab, solange ein Agent lief. Der Agent startet wieder, wenn DataSend
  geöffnet wird oder der Benutzer sich neu anmeldet.
- **Update aus dem Programm:** DataSend lädt den Installer des neuesten Releases
  (`DataSend-Setup-<Version>.exe`) und ruft ihn mit `/SILENT /RELAUNCH=1` auf; der Installer
  startet DataSend danach wieder. Vorher prüft DataSend die Datei gegen die Prüfsumme, die
  GitHub zum Release nennt, und – wenn das laufende Programm signiert ist – darauf, dass der
  Installer dieselbe Signatur trägt. **Wechselt das Signaturzertifikat**, lehnen ältere
  Fassungen den neuen Installer deshalb ab und verweisen auf die Release-Seite; das Update
  auf die erste Fassung mit neuem Zertifikat geht dann einmal von Hand.
- **Ohne Administratorrechte:** `DataSend-Setup-<Version>.exe /CURRENTUSER` installiert nur für
  den angemeldeten Benutzer nach `%LOCALAPPDATA%\Programs\DataSend`. Ein späteres Update von Hand
  braucht denselben Schalter – ohne ihn legt der Installer daneben eine zweite Installation für
  alle Benutzer an. Das Update aus dem Programm setzt ihn selbst.
- **Anderer Speicherort:** Die geplanten Aufgaben und der Autostart des Agenten merken
  sich den Pfad der Exe. Wer die Exe verschiebt oder von der portablen auf die
  installierte Fassung wechselt, öffnet danach jeden Auftrag einmal und speichert ihn –
  das trägt den neuen Pfad ein.
- **Deinstallation:** Der Deinstaller ruft `DataSend.exe /uninstall` auf. Das entfernt
  die geplanten Aufgaben unter `DataSend\` und den Autostart und beendet den
  Hintergrund-Agenten – für das Konto, das deinstalliert. Hat ein anderer Benutzer des
  Rechners eigene Aufträge, bleiben dessen Aufgaben stehen; er entfernt sie, indem er vor
  der Deinstallation selbst `DataSend.exe /uninstall` ausführt. Aufträge und
  Einstellungen unter `%APPDATA%\DataSend` bleiben in jedem Fall erhalten.
