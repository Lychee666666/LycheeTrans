; LycheeTrans Multi-Language Windows Installer Script (Inno Setup 6)
; Keywords: Screenshot Translator, PDF Academic Literature Reader, Zhiyun Alternative, Chromium PDFium,
; PDF Annotator, PDF Page Editor (Rotate/Delete/Extract/Split/Insert/Replace/Crop), WinRT Offline OCR,
; Scrolling Screenshot, Screen Recorder, Pin & Annotate, CET-4/CET-6/KaoYan Offline Dictionary, Free Open Source
#define MyAppName "LycheeTrans"
#define MyAppVersion "1.0.7"
#define MyAppPublisher "LycheeTrans Open Source"
#define MyAppURL "https://github.com/Lychee666666/LycheeTrans"
#define MyAppExeName "LycheeTrans.exe"

[Setup]
AppId={{8D4F6E2A-9B3C-4E15-A761-3C8F90D12E5B}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
AllowNoIcons=yes
LicenseFile=..\LICENSE
OutputDir=..\ReleasePackages
OutputBaseFilename=LycheeTrans-Setup-v{#MyAppVersion}-win-x64
SetupIconFile=..\Assets\app_icon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=force
RestartApplications=no
ShowLanguageDialog=yes

[Languages]
Name: "chinesesimp"; MessagesFile: "Languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "chinesetrad"; MessagesFile: "Languages\ChineseTraditional.isl"
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"
Name: "french"; MessagesFile: "compiler:Languages\French.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"

[CustomMessages]
english.AutoStartApp=Launch LycheeTrans automatically at Windows startup
japanese.AutoStartApp=Windows起動時に LycheeTrans を自動起動する
korean.AutoStartApp=Windows 시작 시 LycheeTrans 자동 실행
french.AutoStartApp=Démarrer LycheeTrans automatiquement avec Windows
german.AutoStartApp=LycheeTrans beim Windows-Start automatisch ausführen
russian.AutoStartApp=Автозапуск LycheeTrans при входе в Windows
spanish.AutoStartApp=Iniciar LycheeTrans automáticamente con Windows

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "autostart"; Description: "{cm:AutoStartApp}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\publish\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "LycheeTrans"; ValueData: """{app}\{#MyAppExeName}"" --minimized"; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent runasoriginaluser
