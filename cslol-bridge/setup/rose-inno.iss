;  Rose 换肤版 1.5.10 —— Inno Setup 脚本（单文件 setup.exe）
;  由 build-inno.ps1 调用，可用 -SRC / -OUT / -VER 覆盖默认值。
;  生产/测试分离：test/tests/__pycache__/.git/config/datastore/logs/overlay
;  以及 *.py *.cs *.log *test* *.bak* selftest.ps1 等开发文件一律不进包。

#define MyAppName "Rose 换肤版"
#ifndef MyAppVersion
  #define MyAppVersion "1.5.10"
#endif
#define MyAppPublisher "Rose 换肤版"
#define MyAppURL "https://github.com/HaHa8877/Rose"
#define MyAppExeName "Rose.exe"
#define SrcDefault "D:\cslol\Rose"
#define OutDefault "D:\cslol\_pack"
#define LicFile "D:\cslol\_repo\Rose\cslol-bridge\msi\license.rtf"

#ifndef Src
  #define Src SrcDefault
#endif
#ifndef Out
  #define Out OutDefault
#endif

[Setup]
AppId={{8F3A2C71-5D64-4B8E-9C1F-7A2B6D4E9C30}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
VersionInfoVersion=1.5.10.0
DefaultDirName={autopf}\Rose
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
DisableDirPage=no
LicenseFile={#LicFile}
OutputDir={#Out}
OutputBaseFilename=Rose换肤版-{#MyAppVersion}-setup
SetupIconFile={#Src}\_internal\assets\icon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; 注入游戏需要管理员；但仍允许命令行/对话框选择“仅为我安装”（/CURRENTUSER）
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=commandline dialog
CloseApplications=yes
RestartApplications=no
AllowNoIcons=yes
UsePreviousAppDir=yes

[Languages]
Name: "cn"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
; --- 主程序与运行库 -------------------------------------------------------
Source: "{#Src}\Rose.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Src}\_internal\*"; DestDir: "{app}\_internal"; Flags: ignoreversion recursesubdirs createallsubdirs; \
    Excludes: "\injection\tools\hashes.game.txt,\base_library.zip.bak,*.py,*.pyc,*.pyo,*.pdb,*.log,*.log.old,*.bak,*.bak-*,*.orig,*.orig.exe,*.rej,*.dmp,selftest.ps1,selftest.cmd,*.cs,*.csproj,*.sln,__pycache__\*,config\*,datastore\*,logs\*,overlay\*,ltf_staging\*,*test*,RoseCslolInjector.cs"
; --- 桌面/开始菜单快捷方式用的图标已随 _internal\assets 安装 ---------------

[Dirs]
; Rose 会在这些目录里写运行时数据
Name: "{app}\_internal\config"; Permissions: users-modify
Name: "{app}\_internal\datastore"; Permissions: users-modify
; The launcher rewrites hashes.game.txt when the game patches, and it writes a
; sidecar next to it first; without this the update fails on an account that
; cannot write into Program Files.
Name: "{app}\_internal\injection\tools"; Permissions: users-modify

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{group}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
; hashes.game.txt 只存一份（_internal\rose-cslol），给 injection\tools 建硬链接，
; 并授予 Users 修改权限——Rose 启动时会更新这个文件。
Filename: "cmd.exe"; Parameters: "/c if not exist ""{app}\_internal\injection\tools\hashes.game.txt"" mklink /H ""{app}\_internal\injection\tools\hashes.game.txt"" ""{app}\_internal\rose-cslol\hashes.game.txt"" & icacls ""{app}\_internal\injection\tools\hashes.game.txt"" /grant *S-1-5-32-545:M >nul"; \
    Flags: runhidden waituntilterminated; StatusMsg: "正在准备游戏哈希表…"
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; \
    Flags: nowait postinstall skipifsilent

[UninstallRun]
; Pengu Loader 的 core.dll 被英雄联盟客户端加载着时，卸载器删不掉那个目录，
; 于是留下半个 _internal。先把 Rose、注入器和 Pengu Loader 全关掉。
Filename: "{cmd}"; Parameters: "/c taskkill /f /im Rose.exe >nul 2>&1 & taskkill /f /im RoseCslol.exe >nul 2>&1 & taskkill /f /im ""Pengu Loader.exe"" >nul 2>&1 & exit /b 0"; \
    Flags: runhidden waituntilterminated; RunOnceId: "StopRoseProcesses"

[UninstallDelete]
; 这个文件是 [Run] 里用 mklink 建的硬链接，卸载器不认识它，必须显式删
Type: files; Name: "{app}\_internal\injection\tools\hashes.game.txt"
; 仅清掉安装目录内的运行时临时文件；%LOCALAPPDATA%\Rose（皮肤库、历史记录）保留
Type: filesandordirs; Name: "{app}\_internal\logs"
Type: filesandordirs; Name: "{app}\_internal\overlay"
Type: filesandordirs; Name: "{app}\_internal\ltf_staging"
; 兜底：运行时在包内写过的 config/datastore/mods，以及被占用而没删掉的残留，
; 统一在卸载末尾清空 _internal（{app} 本身若已空也会被卸载器删除）
Type: filesandordirs; Name: "{app}\_internal"
Type: dirifempty; Name: "{app}"

[Code]
function InitializeSetup(): Boolean;
begin
  Result := True;
end;


{ Inno silently drops an unquoted /DIR value and installs into the default folder, so
  compare what the command line asked for with what we actually used. }
function RequestedDir(): String;
var
  I: Integer;
  S: String;
begin
  Result := '';
  for I := 1 to ParamCount do
  begin
    S := ParamStr(I);
    if CompareText(Copy(S, 1, 5), '/DIR=') = 0 then
      Result := RemoveQuotes(Copy(S, 6, Length(S)));
  end;
end;

function SameDir(const A, B: String): Boolean;
var
  X, Y: String;
begin
  X := A;
  Y := B;
  if (Length(X) > 0) and (X[Length(X)] = '\') then Delete(X, Length(X), 1);
  if (Length(Y) > 0) and (Y[Length(Y)] = '\') then Delete(Y, Length(Y), 1);
  Result := CompareText(X, Y) = 0;
end;

procedure CheckRequestedDir();
var
  Want, Actual: String;
begin
  Want := RequestedDir();
  if Want = '' then
    Exit;
  Actual := ExpandConstant('{app}');
  if SameDir(Want, Actual) then
    Exit;
  Log('requested /DIR=' + Want + ' but installing into ' + Actual +
      ' - quote the /DIR value; Inno drops an unquoted path');
  if not WizardSilent then
    SuppressibleMsgBox('安装程序没有收到你指定的安装目录（' + Want + '），将安装到默认的 ' + Actual + #13#10 + #13#10 +
      '原因：/DIR 的值必须带引号，例如 /DIR="D:\Games\Rose"', mbInformation, MB_OK, IDOK);
end;

{ Record the paths the injector resolves, for support. The probe exits 3 when the
  client is not installed yet, which must never fail the installation, so it runs
  from code instead of a [Run] entry. Its output goes to
  %LOCALAPPDATA%\Rose\logs\install-probe.txt, because SW_HIDE throws stdout away. }
procedure ProbePaths();
var
  ResultCode: Integer;
  Exe, LogDir, LogFile, Cmd: String;
begin
  Exe := ExpandConstant('{app}\_internal\rose-cslol\RoseCslol.exe');
  if not FileExists(Exe) then
    Exit;

  LogDir := ExpandConstant('{localappdata}\Rose\logs');
  ForceDirectories(LogDir);
  LogFile := LogDir + '\install-probe.txt';

  Cmd := ExpandConstant('{cmd}');
  Exec(Cmd, '/c ""' + Exe + '" --probe > "' + LogFile + '" 2>&1"',
       ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    CheckRequestedDir();
    ProbePaths();
end;
