#define AppName "即用"
#define AppVersion "1.0.2"
#define AppExeName "Jiyong.Spike.exe"

[Setup]
AppId={{CC5DC893-FD72-4B0E-9C44-EB9DA87D2A86}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} V{#AppVersion}
AppPublisher={#AppName}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
AllowNoIcons=yes
OutputDir=..\artifacts\installer
OutputBaseFilename=即用-安装程序-V{#AppVersion}
SetupIconFile=..\Assets\Brand\jiyong-logo.ico
UninstallDisplayName={#AppName} V{#AppVersion}
UninstallDisplayIcon={app}\{#AppExeName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
CloseApplications=yes
RestartApplications=no
MinVersion=10.0.17763
VersionInfoVersion={#AppVersion}.0
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName} Windows 安装程序
VersionInfoCompany={#AppName}
VersionInfoCopyright=即用

[Languages]
Name: "chinesesimplified"; MessagesFile: "ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加快捷方式："; Flags: unchecked

[Dirs]
Name: "{commonappdata}\JiyongSpike\Everything"; Permissions: users-modify

[Files]
Source: "..\artifacts\publish\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"
Name: "{group}\卸载{#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "启动{#AppName}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\Everything\Everything.exe"; Parameters: "-exit"; Flags: runhidden waituntilterminated; RunOnceId: "StopJiyongEverythingRuntime"; Check: ManagedEverythingRuntimeWasStarted
Filename: "{app}\Everything\Everything.exe"; Parameters: "-uninstall-service"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveJiyongEverythingService"; Check: JiyongOwnsEverythingService

[UninstallDelete]
Type: filesandordirs; Name: "{commonappdata}\JiyongSpike\Everything"

[Code]
const
  JiyongRegistryKey = 'Software\JiyongSpike';
  ManagedServiceValueName = 'ManagedEverythingService';

function EverythingServiceExists: Boolean;
var
  ResultCode: Integer;
begin
  Result := Exec(
    ExpandConstant('{sys}\sc.exe'),
    'query "Everything"',
    '',
    SW_HIDE,
    ewWaitUntilTerminated,
    ResultCode) and (ResultCode = 0);
end;

function JiyongOwnsEverythingService: Boolean;
var
  OwnedValue: Cardinal;
begin
  Result := RegQueryDWordValue(
    HKLM,
    JiyongRegistryKey,
    ManagedServiceValueName,
    OwnedValue) and (OwnedValue = 1);
end;

function ManagedEverythingRuntimeWasStarted: Boolean;
begin
  Result := FileExists(
    ExpandConstant('{commonappdata}\JiyongSpike\Everything\managed-runtime.marker'));
end;

procedure InstallManagedEverythingService;
var
  ResultCode: Integer;
  EnginePath: String;
begin
  if EverythingServiceExists then
  begin
    Log('检测到现有 Everything 服务，将直接复用。');
    if Exec(
      ExpandConstant('{sys}\sc.exe'),
      'start "Everything"',
      '',
      SW_HIDE,
      ewWaitUntilTerminated,
      ResultCode) then
      Log(Format('已请求启动现有 Everything 服务，退出代码：%d。', [ResultCode]));
    Exit;
  end;

  EnginePath := ExpandConstant('{app}\Everything\Everything.exe');
  if not FileExists(EnginePath) then
  begin
    MsgBox('即用内置文件搜索组件缺失，请重新下载安装包。', mbError, MB_OK);
    Exit;
  end;

  if Exec(
    EnginePath,
    '-install-service',
    ExpandConstant('{app}\Everything'),
    SW_HIDE,
    ewWaitUntilTerminated,
    ResultCode) and (ResultCode = 0) then
  begin
    RegWriteDWordValue(HKLM, JiyongRegistryKey, ManagedServiceValueName, 1);
    Log('已安装由即用管理的 Everything 服务。');
  end
  else
  begin
    MsgBox(
      '文件搜索服务安装失败。即用其他功能仍可使用，但 Everything 搜索可能不可用。' + #13#10 +
      '请重新运行安装程序，或联系开发者处理。',
      mbError,
      MB_OK);
    Log(Format('Everything 服务安装失败，退出代码：%d。', [ResultCode]));
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    InstallManagedEverythingService;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    RegDeleteValue(HKLM, JiyongRegistryKey, ManagedServiceValueName);
    RegDeleteKeyIfEmpty(HKLM, JiyongRegistryKey);
  end;
end;
