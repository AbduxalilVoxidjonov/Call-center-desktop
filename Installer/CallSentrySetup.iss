; CallSentry Desktop — Inno Setup installer script.
; Requires Inno Setup 6 (https://jrsoftware.org/isinfo.php) to compile (ISCC.exe).
;
; Build the app first:
;   dotnet publish src\CallSentry.App\CallSentry.App.csproj -c Release -r win-x64 ^
;       --self-contained true -p:PublishSingleFile=true -o publish
; Then compile this script:
;   iscc Installer\CallSentrySetup.iss
; Output goes to Installer\Output\CallSentrySetup-1.0.0.exe

#define MyAppName "CallSentry Desktop"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "CallSentry"
#define MyAppExeName "CallSentry.exe"
#define MyPublishDir "..\publish"

[Setup]
AppId={{6C9C2C1E-6B0D-4B7E-9C7F-CALLSENTRY01}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\CallSentry
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=Output
OutputBaseFilename=CallSentrySetup-{#MyAppVersion}
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
; Per-user install (no admin rights needed) — matches the app's own per-user
; auto-start (HKCU Run key) and per-user %LOCALAPPDATA% data/config/logs.
Uninstallable=yes
WizardStyle=modern

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "autostart"; Description: "Windows bilan birga avtomatik ishga tushirish"; GroupDescription: "Qo'shimcha sozlamalar:"
Name: "desktopicon"; Description: "Ish stolida yorliq yaratish"; GroupDescription: "Qo'shimcha yorliqlar:"; Flags: unchecked

[Files]
Source: "{#MyPublishDir}\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#MyPublishDir}\*.pdb"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{#MyAppName} ni o'chirish"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
; Mirrors what the app itself does via StartupService when the user later toggles
; "Windows bilan avtomatik ishga tushirish" in Settings — pre-checking the installer
; task just saves that one click on first install.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; \
    ValueName: "CallSentry"; ValueData: """{app}\{#MyAppExeName}"""; Tasks: autostart; Flags: uninsdeletevalue

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{#MyAppName} ni ishga tushirish"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Uninstall removes the app binaries only. Local data (config.json, secrets.dat,
; callsentry.db, call_recordings\, logs\) under %LOCALAPPDATA%\CallSentry is left in
; place intentionally, matching typical desktop-app uninstall expectations (a
; reinstall keeps the user's history/session) — delete it manually if a full wipe
; is desired: rmdir /s "%LOCALAPPDATA%\CallSentry"
