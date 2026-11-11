; ==============================================================================
; INNO SETUP SCRIPT FOR SERVERMANAGER BILLING SERVER
; ==============================================================================

#define MyAppName "ServerManager Billing Server"
#define MyAppVersion "2.0.0"
#define MyAppPublisher "ServerManager Billing"
#define MyAppExeName "Server.Admin.App.exe"

[Setup]
AppId={{5E16E7F8-A294-47E5-A238-12B005370C12}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName=C:\ServerManagerBilling\Server
DisableDirPage=no
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=..\..\dist-packages\InnoSetup
OutputBaseFilename=Server_Setup_Inno
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesInstallIn64BitMode=x64

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\..\releasePackage\Server\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\Server-Admin-App\{#MyAppExeName}"
Name: "{autodesktop}\Quản Lý Phòng Net (Server Admin)"; Filename: "{app}\Server-Admin-App\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "netsh"; Parameters: "advfirewall firewall add rule name=""ServerManager Backend API (39090)"" dir=in action=allow protocol=TCP localport=39090"; Flags: runhidden
Filename: "netsh"; Parameters: "advfirewall firewall add rule name=""ServerManager Admin Web (5400)"" dir=in action=allow protocol=TCP localport=5400"; Flags: runhidden
Filename: "netsh"; Parameters: "advfirewall firewall add rule name=""ServerManager Database (5432)"" dir=in action=allow protocol=TCP localport=5432"; Flags: runhidden
Filename: "{app}\Server-Admin-App\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

