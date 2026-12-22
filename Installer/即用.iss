#define AppName "即用"
#define AppVersion "1.0.33"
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
AppMutex=JiyongSpike.SingleInstance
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

function InstalledProcessIsRunning(const Wmi: Variant;
  const ProcessName, ExecutablePath: String): Boolean;
var
  Processes, Process: Variant;
  I: Integer;
begin
  Result := False;
  Processes := Wmi.ExecQuery(
    'SELECT ExecutablePath FROM Win32_Process WHERE Name = ''' + ProcessName + '''');
  for I := 0 to Processes.Count - 1 do
  begin
    Process := Processes.ItemIndex(I);
    if not VarIsNull(Process.ExecutablePath) then
      if CompareText(Process.ExecutablePath, ExecutablePath) = 0 then
      begin
        Result := True;
        Exit;
      end;
  end;
end;

procedure WaitForBundledEverything(const Wmi: Variant;
  const EnginePath: String);
var
  I: Integer;
begin
  for I := 1 to 40 do
  begin
    if not InstalledProcessIsRunning(Wmi, 'Everything.exe', EnginePath) then
      Exit;
    Sleep(250);
  end;
  RaiseException('即用自带的 Everything 仍在运行。请从系统托盘退出即用后，再运行卸载程序。');
end;

procedure StopRemainingBundledEverything(const Wmi: Variant; const EnginePath: String);
var
  Processes, Process: Variant;
  I, ResultCode: Integer;
begin
  // Give the client time to honour -exit before stopping a stuck bundled process.
  for I := 1 to 8 do
  begin
    if not InstalledProcessIsRunning(Wmi, 'Everything.exe', EnginePath) then
      Exit;
    Sleep(250);
  end;

  Processes := Wmi.ExecQuery(
    'SELECT ExecutablePath, ProcessId FROM Win32_Process WHERE Name = ''Everything.exe''');
  for I := 0 to Processes.Count - 1 do
  begin
    Process := Processes.ItemIndex(I);
    if not VarIsNull(Process.ExecutablePath) then
      if CompareText(Process.ExecutablePath, EnginePath) = 0 then
      begin
        ResultCode := Process.Terminate(0);
        Log(Format('停止尚未退出的即用自带 Everything 进程，结果：%d。', [ResultCode]));
      end;
  end;
  WaitForBundledEverything(Wmi, EnginePath);
end;

procedure WaitForEverythingServiceToStop(const Wmi: Variant);
var
  Services: Variant;
  I: Integer;
begin
  for I := 1 to 40 do
  begin
    Services := Wmi.ExecQuery(
      'SELECT Name FROM Win32_Service WHERE Name = ''Everything'' AND State <> ''Stopped''');
    if Services.Count = 0 then
      Exit;
    Sleep(250);
  end;
  RaiseException('即用自带的 Everything 服务尚未停止，请稍后重试卸载。');
end;

procedure StopBundledEverything;
var
  Wmi, Locator: Variant;
  EnginePath, EngineDirectory, ServiceImage: String;
  ResultCode: Integer;
  OwnsBundledService: Boolean;
begin
  EnginePath := ExpandConstant('{app}\Everything\Everything.exe');
  if not FileExists(EnginePath) then
    Exit;
  EngineDirectory := ExtractFileDir(EnginePath);
  Locator := CreateOleObject('WbemScripting.SWbemLocator');
  Wmi := Locator.ConnectServer('.', 'root\CIMV2');

  OwnsBundledService := False;
  if JiyongOwnsEverythingService then
    if RegQueryStringValue(HKLM, 'SYSTEM\CurrentControlSet\Services\Everything',
       'ImagePath', ServiceImage) then
    begin
      ServiceImage := Lowercase(Trim(ServiceImage)) + ' ';
      OwnsBundledService := (Pos(Lowercase('"' + EnginePath + '" '), ServiceImage) = 1)
        or (Pos(Lowercase(EnginePath + ' '), ServiceImage) = 1);
    end;

  if OwnsBundledService then
  begin
    if not Exec(ExpandConstant('{sys}\sc.exe'), 'stop "Everything"', '',
       SW_HIDE, ewWaitUntilTerminated, ResultCode) then
      RaiseException('无法停止即用自带的 Everything 服务。');
    Log(Format('已请求停止即用自带的 Everything 服务，退出代码：%d。', [ResultCode]));
    WaitForEverythingServiceToStop(Wmi);
  end;

  if InstalledProcessIsRunning(Wmi, 'Everything.exe', EnginePath) then
  begin
    if not Exec(EnginePath, '-exit', EngineDirectory,
       SW_HIDE, ewWaitUntilTerminated, ResultCode) then
      RaiseException('无法关闭即用自带的 Everything 后台。');
    StopRemainingBundledEverything(Wmi, EnginePath);
  end;

  if OwnsBundledService then
  begin
    if not Exec(EnginePath, '-uninstall-service', EngineDirectory,
       SW_HIDE, ewWaitUntilTerminated, ResultCode) then
      RaiseException('无法卸载即用自带的 Everything 服务。');
    if EverythingServiceExists then
      RaiseException('即用自带的 Everything 服务尚未移除，请关闭服务管理窗口后重试。');
  end;
  WaitForBundledEverything(Wmi, EnginePath);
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

procedure WaitForJiyongExit;
var
  Locator, Wmi: Variant;
  ExecutablePath: String;
  I: Integer;
begin
  // The mutex is released during WPF shutdown, shortly before the process unloads its DLLs.
  ExecutablePath := ExpandConstant('{app}\{#AppExeName}');
  Locator := CreateOleObject('WbemScripting.SWbemLocator');
  Wmi := Locator.ConnectServer('.', 'root\CIMV2');
  for I := 1 to 40 do
  begin
    if not InstalledProcessIsRunning(Wmi, '{#AppExeName}', ExecutablePath) then
      Exit;
    Sleep(250);
  end;
  RaiseException('即用还在后台运行。请右键任务栏托盘中的即用图标，选择「退出」后重试卸载。');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    WaitForJiyongExit;
    StopBundledEverything;
  end;
  if CurUninstallStep = usPostUninstall then
  begin
    RegDeleteValue(HKLM, JiyongRegistryKey, ManagedServiceValueName);
    RegDeleteKeyIfEmpty(HKLM, JiyongRegistryKey);
  end;
end;
