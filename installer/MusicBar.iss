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
var
  UpdatingExistingInstallation: Boolean;
#ifdef LocalCertificatePath
  CertificatePage: TWizardPage;
#endif

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then
    UpdatingExistingInstallation := FileExists(ExpandConstant('{app}\MusicBar.exe'))
  else if (CurStep = ssPostInstall) and UpdatingExistingInstallation then
    SaveStringToFile(ExpandConstant('{app}\data\installed-update.txt'), '{#PackageVersion}', False);
end;

#ifdef LocalCertificatePath
procedure OpenCertificate(Sender: TObject);
var
  CertificateFile: String;
  ErrorCode: Integer;
begin
  try
    CertificateFile := ExpandConstant('{tmp}\MusicBar-Local.cer');
    if not FileExists(CertificateFile) then
      ExtractTemporaryFile('MusicBar-Local.cer');
    if CompareText(GetSHA256OfFile(CertificateFile), '{#LocalCertificateHash}') <> 0 then
      RaiseException('证书文件的 SHA-256 校验值不匹配。');
    if not ShellExec('open', CertificateFile, '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode) then
      RaiseException(SysErrorMessage(ErrorCode));
  except
    MsgBox('无法打开签名证书。你仍可以继续安装。' + #13#10 + GetExceptionMessage, mbError, MB_OK);
  end;
end;

procedure InitializeWizard();
var
  Instructions: TNewStaticText;
  OpenButton: TNewButton;
begin
  if WizardSilent then
    Exit;
  CertificatePage := CreateCustomPage(wpWelcome, '签名证书', '你可以先查看并安装证书，再继续安装 MusicBar。');
  Instructions := TNewStaticText.Create(CertificatePage);
  Instructions.Parent := CertificatePage.Surface;
  Instructions.AutoSize := False;
  Instructions.WordWrap := True;
  Instructions.Width := CertificatePage.SurfaceWidth;
  Instructions.Caption := '此安装包使用 MusicBar 的自签名证书。请先确认安装包来源。' + #13#10#13#10 +
    '打开证书后，如需信任，请点击「安装证书」，依次选择「当前用户」「将所有的证书放入下列存储」和「受信任的根证书颁发机构」，并在 Windows 的提示中确认。' + #13#10#13#10 +
    '指纹（SHA-1）：{#LocalCertificateThumbprint}' + #13#10#13#10 +
    '点击「下一步」可继续安装，也可以跳过证书导入。';
  Instructions.AdjustHeight;

  OpenButton := TNewButton.Create(CertificatePage);
  OpenButton.Parent := CertificatePage.Surface;
  OpenButton.Caption := '打开签名证书';
  OpenButton.Top := Instructions.Top + Instructions.Height + ScaleY(12);
  OpenButton.Width := ScaleX(136);
  OpenButton.Height := ScaleY(25);
  OpenButton.OnClick := @OpenCertificate;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
var
  RegistryPath: String;
begin
  Result := False;
  if WizardSilent then
    Exit;
  if PageID = CertificatePage.ID then
  begin
    RegistryPath := 'Software\Microsoft\SystemCertificates\Root\Certificates\{#LocalCertificateThumbprint}';
    Result := RegValueExists(HKCU, RegistryPath, 'Blob') or RegValueExists(HKLM, RegistryPath, 'Blob');
  end;
end;
#endif

function InitializeSetup(): Boolean;
var Release: Cardinal;
begin
  Result := RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release) and (Release >= 528040);
  if not Result then
    MsgBox('MusicBar 需要 .NET Framework 4.8。请安装后重新运行安装程序。' + #13#10 + 'https://dotnet.microsoft.com/download/dotnet-framework/net48', mbInformation, MB_OK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var StartupCommand, Expected: String;
begin
  if CurUninstallStep = usUninstall then begin
    Expected := '"' + ExpandConstant('{app}\MusicBar.exe') + '" --autostart';
    if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'MusicBarTaskbarLyrics', StartupCommand) and (CompareText(StartupCommand, Expected) = 0) then
      RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'MusicBarTaskbarLyrics');
  end;
end;
