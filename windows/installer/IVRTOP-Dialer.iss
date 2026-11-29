; Optional per-machine installer (Inno Setup 6) for organisations that deploy software centrally.
; The default consumer route is the Velopack per-user Setup (auto-updates, no admin) - see docs/INSTALLER.md.
; Build:  iscc /DArch=x64 /DVersion=1.0.0 /DPublishDir=..\publish\win-x64 IVRTOP-Dialer.iss

#ifndef Arch
  #define Arch "x64"
#endif
#ifndef Version
  #define Version "1.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\publish\win-" + Arch
#endif

[Setup]
AppId={{5C1A7E2B-9E43-4C8E-8A1D-7B3F2E6C9D10}
AppName=חייגן השיחות של אהבת ישראל
AppVersion={#Version}
AppPublisher=אהבת ישראל – פתרונות תקשורת ואוטומציות
AppPublisherURL=https://ivr.top
AppSupportURL=https://ivr.top
DefaultDirName={autopf}\IVRTOP Dialer
DefaultGroupName=IVRTOP Dialer
OutputBaseFilename=IVRTOP-Dialer-Machine-Setup-{#Arch}
SetupIconFile=..\src\IVRTOP.Dialer.App\Assets\AppIcon.ico
UninstallDisplayIcon={app}\IVRTOP.Dialer.exe
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
MinVersion=10.0.17763
SignedUninstaller=yes
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "hebrew"; MessagesFile: "compiler:Languages\Hebrew.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "autostart"; Description: "הפעלה אוטומטית עם הכניסה ל-Windows / Start with Windows"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\חייגן אהבת ישראל"; Filename: "{app}\IVRTOP.Dialer.exe"
Name: "{autodesktop}\חייגן אהבת ישראל"; Filename: "{app}\IVRTOP.Dialer.exe"; Tasks: desktopicon

[Registry]
; ivrtop-dialer:// handler (machine-wide). tel:/sip:/callto: are offered as capabilities; the USER picks the default.
Root: HKLM; Subkey: "Software\Classes\ivrtop-dialer"; ValueType: string; ValueName: ""; ValueData: "URL:IVRTOP Dialer"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\ivrtop-dialer"; ValueType: string; ValueName: "URL Protocol"; ValueData: ""
Root: HKLM; Subkey: "Software\Classes\ivrtop-dialer\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\IVRTOP.Dialer.exe"" --uri ""%1"""
Root: HKLM; Subkey: "Software\Classes\IVRTOP.Dialer.tel\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\IVRTOP.Dialer.exe"" --uri ""%1"""; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\IVRTOP\Dialer\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "IVRTOP Dialer"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\IVRTOP\Dialer\Capabilities\URLAssociations"; ValueType: string; ValueName: "tel"; ValueData: "IVRTOP.Dialer.tel"
Root: HKLM; Subkey: "Software\IVRTOP\Dialer\Capabilities\URLAssociations"; ValueType: string; ValueName: "callto"; ValueData: "IVRTOP.Dialer.tel"
Root: HKLM; Subkey: "Software\IVRTOP\Dialer\Capabilities\URLAssociations"; ValueType: string; ValueName: "sip"; ValueData: "IVRTOP.Dialer.tel"
Root: HKLM; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "IVRTOP Dialer"; ValueData: "Software\IVRTOP\Dialer\Capabilities"; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "IVRTOP Dialer"; ValueData: """{app}\IVRTOP.Dialer.exe"" --background"; Tasks: autostart; Flags: uninsdeletevalue

[Run]
Filename: "{app}\IVRTOP.Dialer.exe"; Description: "{cm:LaunchProgram,IVRTOP Dialer}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{cmd}"; Parameters: "/C taskkill /IM IVRTOP.Dialer.exe /F"; Flags: runhidden; RunOnceId: "KillDialer"

[Code]
// Ask whether to keep the user's data (kept by default - safe for upgrades / reinstall).
function InitializeUninstall(): Boolean;
begin
  Result := True;
  if MsgBox('למחוק גם את החשבונות, אנשי הקשר וההגדרות שלך?' #13#10 'Also delete your accounts, contacts and settings?', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
    DelTree(ExpandConstant('{localappdata}\IVRTOP\Dialer'), True, True, True);
end;
