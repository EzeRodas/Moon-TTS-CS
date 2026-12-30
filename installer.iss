#ifndef MyAppVersion
  #define MyAppVersion "0.1.0"
#endif

#define MyAppName "Moon-TTS"
#define MyAppPublisher "EzeRodas"
#define MyAppURL "https://github.com/EzeRodas/Moon-TTS-CS"
#define MyAppExeName "MoonTTS.Avalonia.exe"

[Setup]
AppId={{8F4E7A21-5B9C-4D3E-A1F2-9C8B7D6E5F4A}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
PrivilegesRequired=lowest
CloseApplications=yes
CloseApplicationsFilter=*.exe,*.dll
DisableWelcomePage=no
OutputDir=dist
OutputBaseFilename=MoonTTS-Setup-{#MyAppVersion}-win-x64
SetupIconFile=MoonTTS.Avalonia\Assets\icon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
ChangesEnvironment=yes

[Messages]
WelcomeLabel1=Welcome to the {#MyAppName} Setup Wizard
WelcomeLabel2=This installer sets up {#MyAppName}, a lightweight local Text-to-Speech accessibility HUD and CLI, along with its offline neural speech engines.%n%nIt is recommended that you close {#MyAppName} before continuing.

[Components]
Name: "core"; Description: "Moon-TTS Application & CLI"; Types: full compact custom; Flags: fixed
Name: "engines\kokoro"; Description: "Kokoro ONNX Neural Engine"; Types: full compact
Name: "engines\kitten"; Description: "Kitten TTS Lightweight ONNX Engine"; Types: full
Name: "engines\mbrola"; Description: "MBROLA Multilingual Diphone Engine"; Types: full
Name: "engines\sano"; Description: "sanoTTS Ultra-Lightweight Streaming Engine"; Types: full

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "startupicon"; Description: "Start {#MyAppName} automatically when Windows starts"; GroupDescription: "Startup:"; Flags: unchecked

[InstallDelete]
; Clear cached voices.json files on install/update so updated engines regenerate fresh voice catalogs
Type: files; Name: "{userappdata}\Moon-TTS\engines\Kokoro\voices.json"; Components: engines\kokoro
Type: files; Name: "{userappdata}\Moon-TTS\engines\Kitten\voices.json"; Components: engines\kitten
Type: files; Name: "{userappdata}\Moon-TTS\engines\Mbrola\voices.json"; Components: engines\mbrola
Type: files; Name: "{userappdata}\Moon-TTS\engines\Sano\voices.json"; Components: engines\sano

[Files]
; Main GUI (MoonTTS.Avalonia.exe), CLI (mtts.exe), and runtime DLLs
Source: "dist\app\*"; DestDir: "{app}"; Components: core; Excludes: "*.pdb,*.dbg,*.xml"; Flags: ignoreversion recursesubdirs createallsubdirs

; Engine workers installed to %APPDATA%\Moon-TTS\engines
Source: "dist\engines\Kokoro\*"; DestDir: "{userappdata}\Moon-TTS\engines\Kokoro"; Components: engines\kokoro; Excludes: "*.pdb,*.dbg,*.xml"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "dist\engines\Kitten\*"; DestDir: "{userappdata}\Moon-TTS\engines\Kitten"; Components: engines\kitten; Excludes: "*.pdb,*.dbg,*.xml"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "dist\engines\Mbrola\*"; DestDir: "{userappdata}\Moon-TTS\engines\Mbrola"; Components: engines\mbrola; Excludes: "*.pdb,*.dbg,*.xml"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "dist\engines\Sano\*"; DestDir: "{userappdata}\Moon-TTS\engines\Sano"; Components: engines\sano; Excludes: "*.pdb,*.dbg,*.xml"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon
Name: "{userstartup}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: startupicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent


[Code]
const
  UninstallRegKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{8F4E7A21-5B9C-4D3E-A1F2-9C8B7D6E5F4A}_is1';
  VcRedistRegKey = 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64';
  VcRedistUrl = 'https://aka.ms/vs/17/release/vc_redist.x64.exe';
  VcRedistFileName = 'vc_redist.x64.exe';

var
  MaintenancePage: TInputOptionWizardPage;
  DownloadPage: TDownloadWizardPage;
  ExistingUninstallExe: string;
  ExitWithoutPrompt: Boolean;

{ Checks whether a sufficiently recent Microsoft Visual C++ 2015-2022 Redistributable (x64) is installed }
function IsVcRedistInstalled(): Boolean;
var
  Installed, Major, Minor: Cardinal;
  HasRegistry: Boolean;
begin
  HasRegistry := False;
  if RegQueryDWordValue(HKLM64, VcRedistRegKey, 'Installed', Installed) and (Installed = 1) then
  begin
    if RegQueryDWordValue(HKLM64, VcRedistRegKey, 'Major', Major) and
       RegQueryDWordValue(HKLM64, VcRedistRegKey, 'Minor', Minor) and
       ((Major > 14) or ((Major = 14) and (Minor >= 36))) then
      HasRegistry := True;
  end
  else if RegQueryDWordValue(HKLM32, VcRedistRegKey, 'Installed', Installed) and (Installed = 1) then
  begin
    if RegQueryDWordValue(HKLM32, VcRedistRegKey, 'Major', Major) and
       RegQueryDWordValue(HKLM32, VcRedistRegKey, 'Minor', Minor) and
       ((Major > 14) or ((Major = 14) and (Minor >= 36))) then
      HasRegistry := True;
  end;

  Result := HasRegistry and
            FileExists(ExpandConstant('{sys}\vcruntime140_1.dll')) and
            FileExists(ExpandConstant('{sys}\msvcp140_1.dll'));
end;

{ Returns True when an ONNX Runtime engine is selected and the x64 VC++ Redistributable is missing }
function NeedsVcRedistForSelectedEngines(): Boolean;
begin
  Result := (WizardIsComponentSelected('engines\kokoro') or WizardIsComponentSelected('engines\kitten')) and
            (not IsVcRedistInstalled());
end;

{ Updates progress text on the built-in Inno Setup download page }
function OnVcRedistDownloadProgress(const Url, FileName: string; const Progress, ProgressMax: Int64): Boolean;
begin
  if ProgressMax <> 0 then
    DownloadPage.Msg1Label.Caption := Format('Downloading %s (%d KB of %d KB)...', [FileName, Progress div 1024, ProgressMax div 1024])
  else
    DownloadPage.Msg1Label.Caption := Format('Downloading %s...', [FileName]);
  Result := True;
end;

{ Looks up an existing Moon-TTS installation's UninstallString in HKCU or HKLM }
function GetUninstallString(): string;
var
  UninstallPath: string;
begin
  Result := '';
  if RegQueryStringValue(HKCU, UninstallRegKey, 'UninstallString', UninstallPath) then
    Result := RemoveQuotes(UninstallPath)
  else if RegQueryStringValue(HKLM, UninstallRegKey, 'UninstallString', UninstallPath) then
    Result := RemoveQuotes(UninstallPath);
end;

{ Looks up the currently installed Moon-TTS version string, if present }
function GetInstalledVersion(): string;
var
  VersionStr: string;
begin
  Result := '';
  if RegQueryStringValue(HKCU, UninstallRegKey, 'DisplayVersion', VersionStr) then
    Result := VersionStr
  else if RegQueryStringValue(HKLM, UninstallRegKey, 'DisplayVersion', VersionStr) then
    Result := VersionStr;
end;

{ Adds an Update / Uninstall choice page right after Welcome when an existing install is detected }
procedure InitializeWizard();
var
  InstalledVer, SubCaption: string;
begin
  ExitWithoutPrompt := False;
  ExistingUninstallExe := GetUninstallString();
  DownloadPage := CreateDownloadPage(
    'Downloading Required Component',
    'Downloading the official Microsoft Visual C++ 2015-2022 Redistributable (x64)...',
    @OnVcRedistDownloadProgress
  );
  DownloadPage.ShowBaseNameInsteadOfUrl := True;

  if ExistingUninstallExe <> '' then
  begin
    InstalledVer := GetInstalledVersion();
    if InstalledVer <> '' then
      SubCaption := '{#MyAppName} (version ' + InstalledVer + ') is already installed on this computer. Select an action below:'
    else
      SubCaption := '{#MyAppName} is already installed on this computer. Select an action below:';

    MaintenancePage := CreateInputOptionPage(
      wpWelcome,
      'Existing Installation Detected',
      'Choose whether to update or uninstall {#MyAppName}.',
      SubCaption,
      True,
      False
    );
    MaintenancePage.Add('Update {#MyAppName} to version {#MyAppVersion} (keeps settings and models; refreshes cached voice lists)');
    MaintenancePage.Add('Uninstall {#MyAppName} from this computer');
    MaintenancePage.SelectedValueIndex := 0;
  end;
end;

{ Handles Uninstall maintenance flow and prompts to download/run Microsoft's official VC++ Redistributable when missing }
function NextButtonClick(CurPageID: Integer): Boolean;
var
  ResultCode, ErrorCode: Integer;
  VcRedistPath: string;
  DownloadOk: Boolean;
begin
  Result := True;

  if (MaintenancePage <> nil) and (CurPageID = MaintenancePage.ID) and (MaintenancePage.SelectedValueIndex = 1) then
  begin
    if FileExists(ExistingUninstallExe) then
    begin
      Exec(ExistingUninstallExe, '', '', SW_SHOW, ewWaitUntilTerminated, ResultCode);
      ExitWithoutPrompt := True;
      WizardForm.Close;
      Result := False;
    end
    else
    begin
      MsgBox('Could not find the uninstaller at:' + #13#10 + ExistingUninstallExe, mbError, MB_OK);
      Result := False;
    end;
    Exit;
  end;

  if (CurPageID = wpReady) and (not WizardSilent) and NeedsVcRedistForSelectedEngines() then
  begin
    if MsgBox(
      'The Kokoro and Kitten ONNX speech engines require the Microsoft Visual C++ 2015-2022 Redistributable (x64), which was not detected on this computer.' + #13#10#13#10 +
      'Would you like Setup to download the official installer directly from Microsoft and launch it now so you can review Microsoft''s license agreement and install it?' + #13#10#13#10 +
      '(If you choose No, Moon-TTS will still install and MBROLA / sanoTTS will work, but Kokoro and Kitten will require installing the Visual C++ Redistributable later.)',
      mbConfirmation,
      MB_YESNO
    ) = IDYES then
    begin
      DownloadOk := False;
      DownloadPage.Clear;
      DownloadPage.Add(VcRedistUrl, VcRedistFileName, '');
      DownloadPage.Show;
      try
        try
          DownloadPage.Download;
          DownloadOk := True;
        except
          if DownloadPage.AbortedByUser then
            MsgBox('Download cancelled. Continuing with Moon-TTS installation.', mbInformation, MB_OK)
          else
            MsgBox(
              'Failed to download the Microsoft Visual C++ Redistributable:' + #13#10 +
              GetExceptionMessage + #13#10#13#10 +
              'You can download and install it manually later from:' + #13#10 +
              VcRedistUrl,
              mbError,
              MB_OK
            );
        end;
      finally
        DownloadPage.Hide;
      end;

      if DownloadOk then
      begin
        VcRedistPath := ExpandConstant('{tmp}\' + VcRedistFileName);
        if not ShellExec('open', VcRedistPath, '', '', SW_SHOW, ewWaitUntilTerminated, ErrorCode) then
        begin
          MsgBox(
            'Could not launch the Microsoft Visual C++ Redistributable installer (error ' + IntToStr(ErrorCode) + ').' + #13#10#13#10 +
            'You can install it manually from:' + #13#10 +
            VcRedistUrl,
            mbError,
            MB_OK
          );
        end;
      end;
    end;
  end;
end;

{ Suppresses the exit confirmation dialog when closing Setup after launching the uninstaller }
procedure CancelButtonClick(CurPageID: Integer; var Cancel, Confirm: Boolean);
begin
  if ExitWithoutPrompt then
    Confirm := False;
end;

{ Gracefully stops any running background daemon before replacing installed binaries }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  CliPath: string;
  ResultCode: Integer;
begin
  Result := '';
  CliPath := ExpandConstant('{app}\mtts.exe');
  if FileExists(CliPath) then
    Exec(CliPath, 'daemon kill', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

{ Adds app to the per-user PATH so the mtts CLI resolves from any terminal; idempotent }
function PathContains(const Dir: string): Boolean;
var
  Paths: string;
begin
  if not RegQueryStringValue(HKCU, 'Environment', 'Path', Paths) then
    Paths := '';
  Result := Pos(';' + Lowercase(Dir) + ';', ';' + Lowercase(Paths) + ';') > 0;
end;

procedure AddToPath(const Dir: string);
var
  Paths: string;
begin
  if PathContains(Dir) then Exit;
  if not RegQueryStringValue(HKCU, 'Environment', 'Path', Paths) then
    Paths := '';
  if (Paths <> '') and (Copy(Paths, Length(Paths), 1) <> ';') then
    Paths := Paths + ';';
  RegWriteExpandStringValue(HKCU, 'Environment', 'Path', Paths + Dir);
end;

procedure RemoveFromPath(const Dir: string);
var
  Paths, Wrapped, Needle: string;
  P: Integer;
begin
  if not RegQueryStringValue(HKCU, 'Environment', 'Path', Paths) then Exit;
  Wrapped := ';' + Paths + ';';
  Needle := ';' + Dir + ';';
  P := Pos(Lowercase(Needle), Lowercase(Wrapped));
  if P = 0 then Exit;
  Delete(Wrapped, P, Length(Needle) - 1);
  Paths := Copy(Wrapped, 2, Length(Wrapped) - 2);
  RegWriteExpandStringValue(HKCU, 'Environment', 'Path', Paths);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    AddToPath(ExpandConstant('{app}'));
end;

{ Cleans up PATH and optionally removes %APPDATA%\Moon-TTS user data on uninstall (works from both Setup and Windows Settings) }
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  UserDataDir: string;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    RemoveFromPath(ExpandConstant('{app}'));

    if not UninstallSilent then
    begin
      UserDataDir := ExpandConstant('{userappdata}\Moon-TTS');
      if DirExists(UserDataDir) then
      begin
        if MsgBox(
          'Do you also want to remove all {#MyAppName} user data?' + #13#10#13#10 +
          'This includes your settings, phonetic dictionary, hotkey profiles, synthesis history, logs, and downloaded TTS models in:' + #13#10 +
          UserDataDir,
          mbConfirmation,
          MB_YESNO or MB_DEFBUTTON2
        ) = IDYES then
        begin
          DelTree(UserDataDir, True, True, True);
        end;
      end;
    end;
  end;
end;
