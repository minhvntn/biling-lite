; ==============================================================================
; INNO SETUP SCRIPT FOR SERVERMANAGER BILLING CLIENT AGENT
; ==============================================================================

#define MyAppName "ServerManager Billing Client"
#define MyAppVersion "2.0.0"
#define MyAppPublisher "ServerManager Billing"
#define MyAppExeName "Client.Agent.Wpf.exe"

[Setup]
AppId={{8B8A61E2-B3C5-4A17-B4CE-C223C7EFD541}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName=C:\ServerManagerBilling\Client
DisableDirPage=no
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=..\..\dist-packages\InnoSetup
OutputBaseFilename=Client_Setup_Inno
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesInstallIn64BitMode=x64

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "startupicon"; Description: "Khởi động và khóa máy cùng Windows"; GroupDescription: "Tự động khởi động"

[Files]
Source: "..\..\releasePackage\Client\Client-Agent\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\Máy Trạm (Client Agent)"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon
Name: "{commonstartup}\ClientAgent"; Filename: "{app}\{#MyAppExeName}"; Tasks: startupicon

[Run]
Filename: "netsh"; Parameters: "advfirewall firewall add rule name=""ServerManager Client Agent"" dir=in action=allow program=""{app}\{#MyAppExeName}"" enable=yes"; Flags: runhidden
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

