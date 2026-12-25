; Installs the app to Program Files, where standard users cannot replace its files.
; Build with installer/build.ps1. Needs Inno Setup 7.
;
; Includes the driver in installer/driver/package. Microsoft has not signed it, so setup offers it only if Windows is
; already in Test Mode, and then adds one certificate, made on that PC. Setup never changes Secure Boot, Test Mode
; or the old LibrePods app.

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

Source: "driver\Setup-Driver.ps1"; DestDir: "{app}\driver"; Flags: ignoreversion
Source: "driver\package\L2capBridge.*"; DestDir: "{app}\driver\package"; Flags: ignoreversion

[Tasks]
Name: "driver"; Description: "Install the AirPods driver, which listening modes and exact battery levels need. This makes Windows trust a certificate created on this PC."; Check: IsTestMode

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
Type: files; Name: "{app}\driver\error.txt"
Type: dirifempty; Name: "{localappdata}\AirpodController"

[Code]
const
  RestartNeeded = 3010;

var
  DriverNeedsRestart: Boolean;

// Setup never turns Test Mode on: it lowers the security of the whole PC, so it is the user's decision.
function IsTestMode: Boolean;
var
  Options: String;
begin
  Result := RegQueryStringValue(HKLM, 'SYSTEM\CurrentControlSet\Control', 'SystemStartOptions', Options)
    and (Pos('TESTSIGNING', Uppercase(Options)) > 0);
end;

// The service of the current driver, or of the one before it.
function IsDriverInstalled: Boolean;
begin
  Result := RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\L2capBridge')
    or RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\BthEchoSampleCli');
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo,
  MemoGroupInfo, MemoTasksInfo: String): String;
begin
  Result := 'Install to:' + NewLine + Space + ExpandConstant('{app}') + NewLine + NewLine + 'AirPods driver:' + NewLine;
  if WizardIsTaskSelected('driver') then
    Result := Result + Space + 'Will be installed, unless this version already is.'
  else if IsDriverInstalled then
    Result := Result + Space + 'Already installed. Setup will not change it.'
  else if IsTestMode then
    Result := Result + Space + 'Will not be installed. The app cannot control your AirPods without it.'
  else
    Result := Result + Space + 'Cannot be installed, because Windows is not in Test Mode. The app' + NewLine
      + Space + 'will start, but it cannot control your AirPods without the driver.';
end;

function RunDriverScript(Action: String): Integer;
begin
  if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + ExpandConstant('{app}\driver\Setup-Driver.ps1') + '" ' + Action,
    ExpandConstant('{app}\driver'), SW_HIDE, ewWaitUntilTerminated, Result) then
    Result := 1;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('driver') then
  begin
    WizardForm.StatusLabel.Caption := 'Installing the AirPods driver...';
    Code := RunDriverScript('-Install');
    DriverNeedsRestart := Code = RestartNeeded;
    if (Code <> 0) and (Code <> RestartNeeded) then
      SuppressibleMsgBox('The AirPods driver could not be installed. The app is installed, but it may not be able to '
        + 'control your AirPods. Run setup again to retry.', mbError, MB_OK, IDOK);
  end;
end;

function NeedRestart: Boolean;
begin
  Result := DriverNeedsRestart;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  // Before the files go, because the script is one of them.
  if (CurUninstallStep = usUninstall) and (RunDriverScript('-Remove') = 1) then
    SuppressibleMsgBox('The AirPods driver could not be removed. You can remove it in Device Manager.', mbError, MB_OK, IDOK);
end;
