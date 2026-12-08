#ifndef AppVersion
  #define AppVersion "1.0.33"
#endif
#ifndef PackageVersion
  #define PackageVersion AppVersion + ".0"
#endif
#ifndef SourceDir
  #define SourceDir "..\dist\stage\MusicBar"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

[Setup]
#ifdef SignRelease
SignTool=MusicBarSign
SignedUninstaller=yes
#endif
AppId={{774672F7-379B-48D6-BDFE-563C496290BA}
AppName=MusicBar
AppVersion={#AppVersion}
AppVerName=MusicBar {#AppVersion}
AppPublisher=MusicBar 开源社区
DefaultDirName={localappdata}\Programs\MusicBar
DefaultGroupName=MusicBar
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
MinVersion=10.0.17763
OutputDir={#OutputDir}
OutputBaseFilename=MusicBar-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
LicenseFile={#SourceDir}\LICENSE.zh-CN.txt
SetupIconFile={#SourceDir}\MusicBar.ico
UninstallDisplayIcon={app}\MusicBar.exe
CloseApplications=yes
CloseApplicationsFilter=MusicBar.exe
RestartApplications=no
SetupMutex=MusicBarInstaller
VersionInfoVersion={#PackageVersion}

[Languages]
Name: "chinesesimp"; MessagesFile: "Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "快捷方式："; Flags: unchecked

[Files]
#ifdef LocalCertificatePath
Source: "{#LocalCertificatePath}"; DestName: "MusicBar-Local.cer"; Flags: dontcopy
#endif
Source: "{#SourceDir}\MusicBar.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\MusicBar.exe.config"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\MusicBar.ico"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\update-source.json"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\LICENSE.zh-CN.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\Microsoft.Web.WebView2.Core.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\Microsoft.Web.WebView2.WinForms.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\runtimes\*"; DestDir: "{app}\runtimes"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#SourceDir}\third-party\WebView2\*"; DestDir: "{app}\third-party\WebView2"; Flags: ignoreversion recursesubdirs createallsubdirs

[Dirs]
Name: "{app}\data"; Flags: uninsneveruninstall

[Icons]
Name: "{autoprograms}\MusicBar"; Filename: "{app}\MusicBar.exe"; IconFilename: "{app}\MusicBar.ico"; IconIndex: 0
Name: "{autodesktop}\MusicBar"; Filename: "{app}\MusicBar.exe"; IconFilename: "{app}\MusicBar.ico"; IconIndex: 0; Tasks: desktopicon

[Run]
Filename: "{app}\MusicBar.exe"; Description: "启动 MusicBar"; Flags: nowait postinstall skipifsilent

[Code]
const
  EventModifyState = $0002;
  ProcessTerminate = $0001;
  ProcessQueryLimitedInformation = $1000;
  Synchronize = $00100000;
  BytesPerProcessId = 4;
  OrdinalEqual = 2;
  WaitObject = 0;

var
  UpdatingExistingInstallation: Boolean;
  RemoveApplicationData, RevealInstallationFolder: Boolean;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then
    UpdatingExistingInstallation := FileExists(ExpandConstant('{app}\MusicBar.exe'))
  else if (CurStep = ssPostInstall) and UpdatingExistingInstallation then
    SaveStringToFile(ExpandConstant('{app}\data\installed-update.txt'), '{#PackageVersion}', False);
end;

#ifdef LocalCertificatePath
type
  TCertificateImportSource = record
    Size, SubjectChoice: Cardinal;
    CertificateContext: THandle;
    Flags: Cardinal;
    Password: THandle;
  end;

function OpenCertificateStore(Provider: THandle; Name: String): THandle;
  external 'CertOpenSystemStoreW@crypt32.dll stdcall setuponly';
function CloseCertificateStore(Store: THandle; Flags: Cardinal): Integer;
  external 'CertCloseStore@crypt32.dll stdcall setuponly';
function CreateCertificateContext(Encoding: Cardinal; Data: AnsiString; Size: Cardinal): THandle;
  external 'CertCreateCertificateContext@crypt32.dll stdcall setuponly';
function FreeCertificateContext(Context: THandle): Integer;
  external 'CertFreeCertificateContext@crypt32.dll stdcall setuponly';
function ShowCertificateImport(Flags: Cardinal; Parent: THandle; Title: String;
  var Source: TCertificateImportSource; Store: THandle): Integer;
  external 'CryptUIWizImport@cryptui.dll stdcall setuponly';

function ReleaseCertificateTrusted(): Boolean;
var
  RegistryPath: String;
begin
  RegistryPath := 'Software\Microsoft\SystemCertificates\Root\Certificates\{#LocalCertificateThumbprint}';
  Result := RegValueExists(HKCU, RegistryPath, 'Blob') or RegValueExists(HKLM, RegistryPath, 'Blob');
end;

function ConfirmReleaseCertificate(): Boolean;
var
  CertificateFile: String;
  CertificateBytes: AnsiString;
  Source: TCertificateImportSource;
  Store: THandle;
begin
  Result := False;
  ExtractTemporaryFile('MusicBar-Local.cer');
  CertificateFile := ExpandConstant('{tmp}\MusicBar-Local.cer');
  if (CompareText(GetSHA256OfFile(CertificateFile), '{#LocalCertificateHash}') <> 0) or
    not LoadStringFromFile(CertificateFile, CertificateBytes) then
    RaiseException('无法读取或验证内置的 MusicBar 证书。');

  Source.CertificateContext := CreateCertificateContext(1, CertificateBytes, Length(CertificateBytes));
  if Source.CertificateContext = 0 then
    RaiseException('无法加载 MusicBar 证书。');
  try
    Store := OpenCertificateStore(0, 'ROOT');
    if Store = 0 then
      RaiseException('无法打开当前用户的证书存储。');
    try
      Source.Size := SizeOf(Source);
      Source.SubjectChoice := 2; { CRYPTUI_WIZ_IMPORT_SUBJECT_CERT_CONTEXT }
      Source.Flags := 0;
      Source.Password := 0;
      { Keep destination fixed to the current user's Root store and accept certificates only. }
      Log('Opening Windows certificate import before the MusicBar installation wizard.');
      ShowCertificateImport($00030000, 0, 'MusicBar 签名证书 · 当前用户', Source, Store);
      Result := ReleaseCertificateTrusted();
      if not Result then
        Log('The certificate was not imported. Setup will exit.');
    finally
      CloseCertificateStore(Store, 0);
    end;
  finally
    FreeCertificateContext(Source.CertificateContext);
  end;
end;
#endif

function InitializeSetup(): Boolean;
var Release: Cardinal;
begin
  Result := RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release) and (Release >= 528040);
  if not Result then
    MsgBox('MusicBar 需要 .NET Framework 4.8。请安装后重新运行安装程序。' + #13#10 + 'https://dotnet.microsoft.com/download/dotnet-framework/net48', mbInformation, MB_OK);
#ifdef LocalCertificatePath
  if Result and not WizardSilent and not ReleaseCertificateTrusted() then
    Result := ConfirmReleaseCertificate();
#endif
end;

function OpenMusicBarEvent(Access: Cardinal; InheritHandle: Integer; Name: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall uninstallonly';
function SetMusicBarEvent(Handle: THandle): Integer;
  external 'SetEvent@kernel32.dll stdcall uninstallonly';
function CloseMusicBarHandle(Handle: THandle): Integer;
  external 'CloseHandle@kernel32.dll stdcall uninstallonly';
function ListProcesses(var FirstId: Cardinal; BufferBytes: Cardinal; var BytesWritten: Cardinal): Integer;
  external 'K32EnumProcesses@kernel32.dll stdcall uninstallonly';
function OpenMusicBarProcess(Access: Cardinal; InheritHandle: Integer; ProcessId: Cardinal): THandle;
  external 'OpenProcess@kernel32.dll stdcall uninstallonly';
function ReadProcessPath(Process: THandle; Flags: Cardinal; Buffer: String; var Characters: Cardinal): Integer;
  external 'QueryFullProcessImageNameW@kernel32.dll stdcall uninstallonly';
function CompareProcessPaths(Left: String; LeftLength: Integer; Right: String; RightLength: Integer; IgnoreCase: Integer): Integer;
  external 'CompareStringOrdinal@kernel32.dll stdcall uninstallonly';
function WaitForMusicBar(Handle: THandle; Timeout: Cardinal): Cardinal;
  external 'WaitForSingleObject@kernel32.dll stdcall uninstallonly';
function TerminateMusicBar(Handle: THandle; ExitCode: Cardinal): Integer;
  external 'TerminateProcess@kernel32.dll stdcall uninstallonly';

function StopMusicBarProcess(Process: THandle; ProcessId: Cardinal): Boolean;
var
  EventName: String;
  Signal, TerminableProcess: THandle;
  Attempt: Integer;
begin
  Result := False;
  EventName := 'Local\MusicBarUninstall-' + IntToStr(ProcessId);
  { Allow a process that is still starting to create its exit event. }
  for Attempt := 1 to 5 do
  begin
    if WaitForMusicBar(Process, 100) = WaitObject then
    begin
      Result := True;
      Exit;
    end;
    Signal := OpenMusicBarEvent(EventModifyState, 0, EventName);
    if Signal <> 0 then
    begin
      try
        if (SetMusicBarEvent(Signal) <> 0) and (WaitForMusicBar(Process, 8000) = WaitObject) then
        begin
          Log('MusicBar exited normally.');
          Result := True;
          Exit;
        end;
      finally
        CloseMusicBarHandle(Signal);
      end;
      Break;
    end;
  end;

  { Older builds have no exit event. Keep the original handle open while reopening
    the same process with terminate access, so Windows cannot reuse its process ID. }
  TerminableProcess := OpenMusicBarProcess(ProcessTerminate, 0, ProcessId);
  if TerminableProcess <> 0 then
  try
    Log('MusicBar did not acknowledge the exit request; ending the verified process.');
    TerminateMusicBar(TerminableProcess, 0);
  finally
    CloseMusicBarHandle(TerminableProcess);
  end;
  Result := WaitForMusicBar(Process, 5000) = WaitObject;
end;

function StopInstalledMusicBar(const Executable: String): Boolean;
var
  ProcessIds: array of Cardinal;
  BytesWritten, BufferBytes, PathLength: Cardinal;
  Index, Capacity: Integer;
  Process: THandle;
  ProcessPath: String;
begin
  Result := False;
  Capacity := 256;
  repeat
    SetArrayLength(ProcessIds, Capacity);
    BufferBytes := Capacity * BytesPerProcessId;
    if ListProcesses(ProcessIds[0], BufferBytes, BytesWritten) = 0 then Exit;
    Capacity := Capacity * 2;
  until BytesWritten < BufferBytes;

  for Index := 0 to (BytesWritten div BytesPerProcessId) - 1 do
  begin
    Process := OpenMusicBarProcess(ProcessQueryLimitedInformation or Synchronize, 0, ProcessIds[Index]);
    if Process <> 0 then
    try
      PathLength := 32768;
      SetLength(ProcessPath, PathLength);
      if ReadProcessPath(Process, 0, ProcessPath, PathLength) <> 0 then
        if CompareProcessPaths(ProcessPath, PathLength, Executable, Length(Executable), 1) = OrdinalEqual then
        begin
          Log('Closing installed MusicBar before uninstall: ' + Executable);
          if not StopMusicBarProcess(Process, ProcessIds[Index]) then Exit;
        end;
    finally
      CloseMusicBarHandle(Process);
    end;
  end;
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var StartupCommand, Expected, InstallFolder, DataFolder: String; ErrorCode: Integer;
begin
  InstallFolder := ExpandConstant('{app}');
  DataFolder := AddBackslash(InstallFolder) + 'data';
  if CurUninstallStep = usUninstall then begin
    if not UninstallSilent then
    begin
      RemoveApplicationData := MsgBox('是否同时删除 MusicBar 的应用数据？' + #13#10#13#10 +
        '应用数据包括设置、歌词缓存、本地歌词绑定和日志。' + #13#10 +
        '选择「否」会保留数据，并在卸载后打开安装目录。', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
      RevealInstallationFolder := not RemoveApplicationData;
    end;
    Expected := '"' + AddBackslash(InstallFolder) + 'MusicBar.exe' + '" --autostart';
    if not StopInstalledMusicBar(AddBackslash(InstallFolder) + 'MusicBar.exe') then
      RaiseException('MusicBar 尚未完全退出。请在托盘菜单选择「退出」，然后重新卸载。');
    if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'MusicBarTaskbarLyrics', StartupCommand) and (CompareText(StartupCommand, Expected) = 0) then
      RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'MusicBarTaskbarLyrics');
  end else if CurUninstallStep = usPostUninstall then begin
    if RemoveApplicationData and DirExists(DataFolder) then
    begin
      { DelTree deletes reparse points themselves without traversing their targets. }
      if not DelTree(DataFolder, True, True, True) then
        RaiseException('部分应用数据未能删除，请检查该目录：' + DataFolder);
      RemoveDir(InstallFolder);
    end;
    if RevealInstallationFolder then
    begin
      if not ForceDirectories(InstallFolder) then
        RaiseException('无法自动打开安装目录：' + InstallFolder);
      if not Exec(ExpandConstant('{win}\explorer.exe'), '"' + InstallFolder + '"', '',
        SW_SHOWNORMAL, ewNoWait, ErrorCode) then
        RaiseException('无法自动打开安装目录：' + InstallFolder + #13#10 + SysErrorMessage(ErrorCode));
      Log('Opened the retained installation folder: ' + InstallFolder);
    end;
  end;
end;
