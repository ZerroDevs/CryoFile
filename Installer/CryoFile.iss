; CryoFile installer script (Inno Setup 6)
; Build from the repository root with build-installer.ps1, or directly:
;   ISCC.exe /DAppVersion=1.2.0 /DVariant=Full Installer\CryoFile.iss
;   ISCC.exe /DAppVersion=1.2.0 /DVariant=Lite Installer\CryoFile.iss

#ifndef AppVersion
#define AppVersion "1.2.0"
#endif

#ifndef Variant
#define Variant "Full"
#endif

#if Variant == "Lite"
#define PublishDir "..\publish\win-x64-lite"
#define SetupBaseName "CryoFile-Lite-Setup-" + AppVersion
#define SetupAppName "CryoFile Lite"
#else
#define PublishDir "..\publish\win-x64"
#define SetupBaseName "CryoFile-Setup-" + AppVersion
#define SetupAppName "CryoFile"
#endif

[Setup]
AppId={{9C4E8A21-6F3B-4A19-8D42-2E7A1B5C9014}
AppName={#SetupAppName}
AppVersion={#AppVersion}
AppVerName={#SetupAppName} {#AppVersion}
AppPublisher=ZeroNuxi - ZerroDevs
AppPublisherURL=https://github.com/ZerroDevs/CryoFile
AppSupportURL=https://github.com/ZerroDevs/CryoFile/issues
AppUpdatesURL=https://github.com/ZerroDevs/CryoFile/releases
DefaultDirName={autopf}\CryoFile
DefaultGroupName=CryoFile
; Installed copies must be elevated from a location standard users cannot modify.
DisableDirPage=yes
UsePreviousAppDir=no
LicenseFile=..\LICENSE
SetupIconFile=..\Images\CryoFile.ico
UninstallDisplayIcon={app}\CryoFile.exe
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
PrivilegesRequired=admin
OutputDir=Output
OutputBaseFilename={#SetupBaseName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs; Excludes: "*.pdb,LICENSE,VERSION,\cs\*,\de\*,\es\*,\fr\*,\it\*,\ja\*,\ko\*,\pl\*,\pt-BR\*,\ru\*,\tr\*,\zh-Hans\*,\zh-Hant\*,\mscordaccore.dll,\mscordaccore_amd64_amd64_*.dll,\mscordbi.dll,\Microsoft.DiaSymReader.Native.amd64.dll,\libMonoPosixHelper.dll,\MonoPosixHelper.dll"
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\VERSION"; DestDir: "{app}"; Flags: ignoreversion

[Dirs]
Name: "{app}"; Permissions: admins-full system-full users-readexec

[InstallDelete]
#if Variant == "Lite"
; Clean stale self-contained .NET runtime DLLs when upgrading from an older Full install.
Type: files; Name: "{app}\*.dll"
#endif
Type: dirifempty; Name: "{app}\cs"
Type: dirifempty; Name: "{app}\de"
Type: dirifempty; Name: "{app}\es"
Type: dirifempty; Name: "{app}\fr"
Type: dirifempty; Name: "{app}\it"
Type: dirifempty; Name: "{app}\ja"
Type: dirifempty; Name: "{app}\ko"
Type: dirifempty; Name: "{app}\pl"
Type: dirifempty; Name: "{app}\pt-BR"
Type: dirifempty; Name: "{app}\ru"
Type: dirifempty; Name: "{app}\tr"
Type: dirifempty; Name: "{app}\zh-Hans"
Type: dirifempty; Name: "{app}\zh-Hant"

[Icons]
Name: "{group}\CryoFile"; Filename: "{app}\CryoFile.exe"
Name: "{autodesktop}\CryoFile"; Filename: "{app}\CryoFile.exe"; Tasks: desktopicon

[Run]
Filename: "{sys}\compact.exe"; Parameters: "/c /s:""{app}"" /i /q"; StatusMsg: "Compressing CryoFile application folder..."; Flags: runhidden waituntilterminated
Filename: "{sys}\icacls.exe"; Parameters: """{app}"" /setowner *S-1-5-32-544 /T /C /Q"; StatusMsg: "Protecting the CryoFile application folder..."; Flags: runhidden waituntilterminated
Filename: "{app}\CryoFile.exe"; Description: "{cm:LaunchProgram,CryoFile}"; Flags: shellexec nowait postinstall skipifsilent

[Code]
#if Variant == "Lite"
const
  DotNet10DesktopUrl = 'https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe';
  DotNet10SetupFile = 'windowsdesktop-runtime-10-win-x64.exe';

var
  PreviousAppDir: String;
  DownloadPage: TDownloadWizardPage;
  RuntimeDownloaded: Boolean;

function HasDotNet10Prefix(const Value: String): Boolean;
begin
  Result := (Length(Value) >= 3) and (Copy(Value, 1, 3) = '10.');
end;

function IsDotNetDesktop10Installed: Boolean;
var
  Names: TArrayOfString;
  I: Integer;
  FindRec: TFindRec;
begin
  Result := False;
  if RegGetValueNames(HKLM64, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App', Names) then
  begin
    for I := 0 to GetArrayLength(Names) - 1 do
    begin
      if HasDotNet10Prefix(Names[I]) then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;

  if FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\10.*'), FindRec) then
  begin
    FindClose(FindRec);
    Result := True;
  end;
end;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage(
    'Installing .NET 10 Desktop Runtime',
    'CryoFile Lite requires Microsoft .NET 10 Desktop Runtime (x64).',
    nil);
  DownloadPage.ShowBaseNameInsteadOfUrl := True;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  ErrorMsg: String;
begin
  Result := True;
  if (CurPageID = wpReady) and (not IsDotNetDesktop10Installed) and (not RuntimeDownloaded) then
  begin
    DownloadPage.Clear;
    DownloadPage.Add(DotNet10DesktopUrl, DotNet10SetupFile, '');
    DownloadPage.Show;
    try
      try
        DownloadPage.Download;
        RuntimeDownloaded := True;
      except
        if DownloadPage.AbortedByUser then
          Log('Runtime download aborted by user.')
        else begin
          ErrorMsg := Format('Could not download .NET 10 Desktop Runtime (%s). Connect to the internet or use the CryoFile Full Offline Setup.', [GetExceptionMessage]);
          SuppressibleMsgBox(ErrorMsg, mbCriticalError, MB_OK, IDOK);
        end;
        Result := False;
      end;
    finally
      DownloadPage.Hide;
    end;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  TempInstaller: String;
  ResultCode: Integer;
  Switches: String;
begin
  Result := '';
  if IsDotNetDesktop10Installed then
    Exit;

  TempInstaller := ExpandConstant('{tmp}\') + DotNet10SetupFile;
  if not RuntimeDownloaded then
  begin
    try
      DownloadTemporaryFile(DotNet10DesktopUrl, DotNet10SetupFile, '', nil);
      RuntimeDownloaded := True;
    except
      Result := Format('CryoFile Lite requires .NET 10 Desktop Runtime (x64), and downloading it failed: %s. Connect to the internet or install CryoFile-Setup (Full Offline).', [GetExceptionMessage]);
      Exit;
    end;
  end;

  if not FileExists(TempInstaller) then
  begin
    Result := 'The downloaded .NET 10 Desktop Runtime installer could not be found.';
    Exit;
  end;

  if WizardSilent then
    Switches := '/install /quiet /norestart'
  else
    Switches := '/install /passive /norestart';

  if not ShellExec('', TempInstaller, Switches, '', SW_SHOW, ewWaitUntilTerminated, ResultCode) then
  begin
    Result := Format('Failed to launch .NET 10 Desktop Runtime installer (code %d).', [ResultCode]);
    Exit;
  end;

  if (ResultCode <> 0) and (ResultCode <> 3010) and (ResultCode <> 1641) then
  begin
    Result := Format('.NET 10 Desktop Runtime installation failed (exit code %d).', [ResultCode]);
    Exit;
  end;

  if (ResultCode = 3010) or (ResultCode = 1641) then
    NeedsRestart := True;
end;
#else
var
  PreviousAppDir: String;
#endif

function GetFileAttributesW(lpFileName: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function IsReparsePointPath(const Path: String): Boolean;
var
  Attrs: Cardinal;
begin
  Attrs := GetFileAttributesW(Path);
  Result := (Attrs <> $FFFFFFFF) and ((Attrs and $00000400) <> 0);
end;

function GetPreviousInstallLocation: String;
var
  Value: String;
begin
  Result := '';
  if IsWin64 and
     RegQueryStringValue(HKLM64,
       'Software\Microsoft\Windows\CurrentVersion\Uninstall\{9C4E8A21-6F3B-4A19-8D42-2E7A1B5C9014}_is1',
       'InstallLocation', Value) then
  begin
    Result := RemoveBackslash(Value);
    Exit;
  end;

  if IsWin64 and
     RegQueryStringValue(HKLM32,
       'Software\Microsoft\Windows\CurrentVersion\Uninstall\{9C4E8A21-6F3B-4A19-8D42-2E7A1B5C9014}_is1',
       'InstallLocation', Value) then
  begin
    Result := RemoveBackslash(Value);
    Exit;
  end;

  if RegQueryStringValue(HKLM,
       'Software\Microsoft\Windows\CurrentVersion\Uninstall\{9C4E8A21-6F3B-4A19-8D42-2E7A1B5C9014}_is1',
       'InstallLocation', Value) then
  begin
    Result := RemoveBackslash(Value);
  end;
end;

function IsPathInside(const ChildPath, ParentPath: String): Boolean;
var
  Child, Parent: String;
begin
  Child := RemoveBackslash(ChildPath);
  Parent := RemoveBackslash(ParentPath);
  if Length(Child) <= Length(Parent) then
  begin
    Result := False;
    Exit;
  end;

  Result := CompareText(Copy(Child, 1, Length(Parent)), Parent) = 0;
  if Result then
    Result := Child[Length(Parent) + 1] = '\';
end;

function IsSafePreviousInstall(const Path: String): Boolean;
var
  Candidate, AppDir, WindowsDir, SystemDir: String;
begin
  Result := False;
  if Path = '' then
    Exit;

  Candidate := RemoveBackslash(ExpandFileName(Path));
  if (Candidate = '') or (Length(Candidate) <= 3) or (Pos('..', Path) > 0) then
    Exit;

  if IsReparsePointPath(Candidate) then
    Exit;

  if not FileExists(AddBackslash(Candidate) + 'CryoFile.exe') or
     (not FileExists(AddBackslash(Candidate) + 'unins000.exe') and
      not FileExists(AddBackslash(Candidate) + 'unins001.exe')) then
    Exit;

  AppDir := RemoveBackslash(ExpandFileName(ExpandConstant('{app}')));
  WindowsDir := RemoveBackslash(ExpandFileName(ExpandConstant('{win}')));
  SystemDir := RemoveBackslash(ExpandFileName(ExpandConstant('{sys}')));

  if (CompareText(Candidate, AppDir) = 0) or
     (CompareText(Candidate, WindowsDir) = 0) or
     (CompareText(Candidate, SystemDir) = 0) or
     IsPathInside(Candidate, WindowsDir) or
     IsPathInside(Candidate, SystemDir) or
     IsPathInside(AppDir, Candidate) or
     IsPathInside(Candidate, AppDir) then
    Exit;

  Result := True;
end;

procedure StopCryoFile;
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM CryoFile.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

function IsUpdateInstall: Boolean;
var
  Index: Integer;
begin
  Result := False;
  for Index := 1 to ParamCount do
  begin
    if CompareText(ParamStr(Index), '/PRESERVEUPDATE') = 0 then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

function InitializeSetup: Boolean;
begin
  PreviousAppDir := GetPreviousInstallLocation;
  StopCryoFile;
  if not IsUpdateInstall then
  begin
    DeleteFile(ExpandConstant('{commonappdata}\CryoFile\Update\last-update.json'));
  end;
  Result := True;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    if IsSafePreviousInstall(PreviousAppDir) then
    begin
      DelTree(PreviousAppDir, True, True, True);
    end;
  end;
end;

function InitializeUninstall: Boolean;
begin
  StopCryoFile;
  Result := True;
end;
