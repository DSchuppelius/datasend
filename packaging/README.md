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

## Voraussetzungen zum lokalen Bauen

- .NET 10 SDK
- Für den Installer: Inno Setup 6.3 oder neuer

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
  bleiben. Läuft der Hintergrund-Agent (Ordnerüberwachung), schließt ihn der Installer.
  Er startet wieder, wenn DataSend geöffnet wird oder der Benutzer sich neu anmeldet.
- **Anderer Speicherort:** Die geplanten Aufgaben und der Autostart des Agenten merken
  sich den Pfad der Exe. Wer die Exe verschiebt oder von der portablen auf die
  installierte Fassung wechselt, öffnet danach jeden Auftrag einmal und speichert ihn –
  das trägt den neuen Pfad ein.
- **Deinstallation:** Der Installer legt keine geplanten Aufgaben und keinen Autostart
  an und entfernt auch keine. Vor dem Deinstallieren die Aufträge in DataSend löschen
  oder deaktivieren; sonst bleiben Aufgaben unter `DataSend\` in der Aufgabenplanung
  zurück, die ins Leere laufen.
