; Installer für DataSend (Inno Setup). Aufruf über packaging\build-package.ps1 -Installer,
; das Skript übergibt Version und Build-Ausgabe.
;
; Der Installer legt bewusst keine geplanten Aufgaben und keinen Autostart an: Beides richtet
; DataSend selbst ein, je Benutzer und passend zu dessen Aufträgen, sobald ein Auftrag gespeichert
; wird. Beim Deinstallieren räumt DataSend beides wieder ab (siehe [UninstallRun]).
; Die .NET-Laufzeit steckt in der Exe; geprüft oder nachinstalliert wird hier nichts.

#ifndef AppVersion
  #error AppVersion fehlt. Bitte über packaging\build-package.ps1 -Installer bauen.
#endif
#ifndef BuildDir
  #error BuildDir fehlt. Bitte über packaging\build-package.ps1 -Installer bauen.
#endif

[Setup]
; Die AppId darf sich nie ändern, sonst gilt ein Update als zweite, getrennte Installation.
AppId={{FE1C3AE5-8750-4452-90F7-4EF4ADF17F75}
AppName=DataSend
AppVersion={#AppVersion}
AppPublisher=Daniel Jörg Schuppelius
AppPublisherURL=https://schuppelius.org
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\DataSend
DisableProgramGroupPage=yes
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=commandline
; Die Exe ist für x64 gebaut.
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\artifacts
OutputBaseFilename=DataSend-Setup-{#AppVersion}
SetupIconFile=..\djs-ani.ico
UninstallDisplayIcon={app}\DataSend.exe
UninstallDisplayName=DataSend
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; Ein laufender Hintergrund-Agent hält die Exe offen und wird für das Update geschlossen. Agenten
; bis Version 1.2 reagieren auf die Aufforderung nicht; deshalb beendet der Installer sie notfalls
; hart (force) – sonst bräche das Update mit "Datei in Benutzung" ab. Von selbst startet der Agent
; nicht wieder – das übernimmt DataSend beim nächsten Öffnen oder Anmelden.
CloseApplications=force
RestartApplications=no

[Languages]
; Der Assistent richtet sich nach der Sprache von Windows, wie DataSend selbst.
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "{#BuildDir}\DataSend.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\DataSend"; Filename: "{app}\DataSend.exe"
Name: "{autodesktop}\DataSend"; Filename: "{app}\DataSend.exe"; Tasks: desktopicon

[UninstallRun]
; Entfernt die geplanten Aufgaben und den Autostart des Benutzers, der deinstalliert, und beendet
; den Hintergrund-Agenten – sonst blieben Aufgaben zurück, die ins Leere laufen. Aufträge und
; Einstellungen unter %APPDATA% bleiben erhalten.
Filename: "{app}\DataSend.exe"; Parameters: "/uninstall"; RunOnceId: "DataSendCleanup"; Flags: runhidden

[Run]
; Als der Benutzer, der die Einrichtung gestartet hat – nicht mit den Administratorrechten des Installers.
Filename: "{app}\DataSend.exe"; Description: "{cm:LaunchProgram,DataSend}"; Flags: nowait postinstall skipifsilent runasoriginaluser
; Update aus DataSend heraus: Es ruft den Installer mit /SILENT /RELAUNCH=1 auf und startet danach von selbst wieder.
Filename: "{app}\DataSend.exe"; Flags: nowait runasoriginaluser; Check: ShouldRelaunch

[Code]
function ShouldRelaunch: Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:RELAUNCH|0}') = '1');
end;
