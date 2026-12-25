; Installs the app to Program Files, where standard users cannot replace its files.
; Build with installer/build.ps1. Needs Inno Setup 7.
;
; The driver is not included yet. Setup only looks for it, and never changes Secure Boot, Test Mode,
; certificates or the old LibrePods app.

#ifndef SourceDir
  #error Pass /DSourceDir=<folder of the published app>
#endif
#define AppExe "AirpodController.exe"
; The name of the version may end in -beta or similar. Windows also wants one that is only numbers.
#ifndef AppVersion
  #error Pass /DAppVersion=<version>
#endif
#define FileVersion GetVersionNumbersString(AddBackslash(SourceDir) + AppExe)

[Setup]
AppId={{C2B7C0E1-6B0B-4C0B-9C44-0D2B6C5D8A11}
AppName=AirPods Controller
AppVersion={#AppVersion}
AppVerName=AirPods Controller {#AppVersion}
AppPublisher=AirpodController
AppPublisherURL=https://github.com/will-ch-h/AirpodControllerforWindows
VersionInfoVersion={#FileVersion}
LicenseFile=..\LICENSE
; Fixed, so that setup can never be pointed at a folder that others can write to.
DefaultDirName={autopf}\AirpodController
DisableDirPage=yes
UsePreviousAppDir=no
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
; Created by Program.cs. Setup and uninstall ask the user to quit the app first.
AppMutex=AirpodController.Running
CloseApplications=no
; The app's own settings and sign-in entry belong to the user, and are cleaned up below.
UsedUserAreasWarning=no
SetupIconFile=..\src\App\Assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
OutputBaseFilename=AirpodController-{#AppVersion}-setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern dynamic windows11

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[InstallDelete]
; Pictures that a newer version no longer uses.
Type: filesandordirs; Name: "{app}\Assets"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: recursesubdirs createallsubdirs ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\AirPods Controller"; Filename: "{app}\{#AppExe}"

[Registry]
; The app adds this only if the user turns on "Start with Windows". Setup never adds it.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "AirpodController"; ValueType: none; Flags: dontcreatekey uninsdeletevalue

[Run]
; As the signed-in user: the app must never run with setup's administrator rights.
Filename: "{app}\{#AppExe}"; Description: "Start AirPods Controller"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallDelete]
; Named one by one, so nothing else can be deleted. keys.dat holds the AirPods' Bluetooth keys.
Type: files; Name: "{localappdata}\AirpodController\keys.dat"
Type: files; Name: "{localappdata}\AirpodController\keys.dat.tmp"
Type: files; Name: "{localappdata}\AirpodController\settings.json"
Type: files; Name: "{localappdata}\AirpodController\settings.json.new"
Type: files; Name: "{localappdata}\AirpodController\volume.json"
Type: files; Name: "{localappdata}\AirpodController\taskbar-hint-shown"
Type: dirifempty; Name: "{localappdata}\AirpodController"

[Code]
function IsDriverInstalled: Boolean;
begin
  // The service of the current driver, or of the one before it.
  Result := RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\L2capBridge')
    or RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\BthEchoSampleCli');
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo,
  MemoGroupInfo, MemoTasksInfo: String): String;
begin
  Result := 'Install to:' + NewLine + Space + ExpandConstant('{app}') + NewLine + NewLine + 'AirPods driver:' + NewLine;
  if IsDriverInstalled then
    Result := Result + Space + 'Already installed. Setup will not change it.'
  else
    Result := Result + Space + 'Not found. The app will start, but it cannot control your' + NewLine
      + Space + 'AirPods until the driver is installed.';
end;
