#ifndef AppRelease
  #error Build with Build-Setup.ps1 and a verified portable release folder
#endif
#define MainExe AppName + ".exe"

[Setup]
AppId={{0B7907AF-EA86-4645-8371-1581C55DA6C7}
AppName={#AppName}
AppVersion={#AppRelease}
AppVerName={#AppName} {#AppRelease}
AppPublisher=Polaris
AppCopyright=Polaris
AppPublisherURL=https://github.com/AMCCAMA/DCS-Director
AppSupportURL=https://github.com/AMCCAMA/DCS-Director/issues
VersionInfoVersion={#BinaryVersion}
VersionInfoProductVersion={#BinaryVersion}
VersionInfoTextVersion={#AppRelease}
VersionInfoProductTextVersion={#AppRelease}
VersionInfoDescription={#AppName} {#AppRelease} Setup
UsePreviousAppDir=no
UsePreviousGroup=no
DefaultDirName={code:DefaultFolder}
DefaultGroupName={#AppName}
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
Compression=lzma2/fast
SolidCompression=yes
SetupLogging=yes
WizardStyle=modern
WizardSizePercent=100,100
WizardResizable=no
#ifdef WizardArtwork
WizardImageFile=Art\Panel.bmp
WizardSmallImageFile=Art\Mark.bmp
WizardImageStretch=yes
#endif
#ifdef DirectorIcon
SetupIconFile={#ReleaseDir}\Assets\director.ico
#endif
UninstallDisplayIcon={app}\{#MainExe}
UninstallDisplayName={#AppName} {#AppRelease}
OutputDir={#OutputDirPath}
OutputBaseFilename={#BaseName}-{#AppRelease}-Setup-x64
DisableWelcomePage=no
DisableDirPage=no
DisableProgramGroupPage=yes
AllowNoIcons=yes
UsePreviousTasks=yes
DisableReadyMemo=no
AppMutex=Local\Polaris.DCSDirector.Singleton.v1
CloseApplications=no
RestartApplications=no
SetupMutex=PolarisDirectorSetup0B7907AF
ShowLanguageDialog=no

[Languages]
#ifdef ChineseMessages
Name: "zhCN"; MessagesFile: "ChineseSimplified.isl"
#else
Name: "en"; MessagesFile: "compiler:Default.isl"
#endif

[LangOptions]
DialogFontName=Microsoft YaHei UI
DialogFontSize=9
WelcomeFontName=Microsoft YaHei UI
WelcomeFontSize=16
TitleFontName=Microsoft YaHei UI

[Messages]
SetupWindowTitle={#AppName}  ·  {#AppRelease}
WelcomeLabel1=欢迎使用 {#AppName}
WelcomeLabel2=规划航路、制作任务膝板，或连接 DCS 主机调度单位。%n%n此向导将为当前 Windows 用户安装 {#AppName} {#AppRelease}，已包含桌面运行环境。%n%n安装不会改动 DCS 任务或主机脚本。需要联机控制时，请在软件设置中单独安装主机插件。
WizardSelectDir=安装位置
SelectDirDesc=选择 {#AppName} 的安装文件夹。
WizardSelectTasks=快捷方式
SelectTasksDesc=选择启动 {#AppName} 的方式。
SelectTasksLabel2=安装后可以从开始菜单打开软件，也可以在桌面创建快捷方式。
WizardReady=准备安装
ReadyLabel2a=确认下方选项后，点击“安装”。
WizardInstalling=正在安装 {#AppName}
InstallingLabel=正在写入应用、地图资源与运行环境，请稍候。
FinishedHeadingLabel={#AppName} 已安装
FinishedLabel=启动后可直接规划航路或制作任务膝板。%n%n使用导演控制台时，可从右上角的设置进入“目录与主机插件”，选择 DCS 目录并配置主机连接。
ButtonInstall=安装(&I)
ButtonFinish=完成(&F)
ButtonNext=下一步(&N) >
ButtonBack=< 上一步(&B)

[Files]
Source: "{#ReleaseDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Tasks]
Name: "desktopicon"; Description: "在桌面创建快捷方式"; GroupDescription: "桌面"

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#MainExe}"; WorkingDir: "{app}"
Name: "{group}\Quickstart"; Filename: "{app}\{#AppName} Quickstart.txt"; WorkingDir: "{app}"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\{#MainExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MainExe}"; Description: "启动 {#AppName}"; WorkingDir: "{app}"; Flags: postinstall nowait skipifsilent

[Code]
const
  InstalledKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{0B7907AF-EA86-4645-8371-1581C55DA6C7}_is1';

  LegacyName = 'DCS导演控制台';

var
  LegacyFolder, LegacyHash, MovedTo: String;
  UpgradeComplete: Boolean;

function ReplacementFolder(const Previous: String): String;
begin
  Result := RemoveBackslashUnlessRoot(Previous);
  if CompareText(ExtractFileName(Result), LegacyName) = 0 then
    Result := AddBackslash(ExtractFileDir(Result)) + '{#AppName}';
end;

function DefaultFolder(Param: String): String;
var Previous: String;
begin
  Result := ExpandConstant('{localappdata}\Programs\{#AppName}');
  if RegQueryStringValue(HKCU, InstalledKey, 'InstallLocation', Previous) and
     (Previous <> '') and DirExists(Previous) then
    Result := ReplacementFolder(Previous);
end;

function VersionRank(Value: String): Integer;
var Delim: Integer;
begin
  if UpperCase(Copy(Value,1,1)) = 'V' then Delete(Value,1,1);
  Delim := Pos('.', Value);
  Result := StrToIntDef(Copy(Value,1,Delim-1),0) * 1000 +
    StrToIntDef(Copy(Value,Delim+1,Length(Value)),0);
end;

function InitializeSetup: Boolean;
var Previous: String;
begin
  Result := True;
  if RegQueryStringValue(HKCU, InstalledKey, 'DisplayVersion', Previous) and
      (VersionRank(Previous) > VersionRank('{#AppRelease}')) then begin
    Log('Downgrade blocked: ' + Previous + ' > {#AppRelease}');
    SuppressibleMsgBox('已安装更新的版本 ' + Previous + '。请使用同版本或更新的安装包。', mbError, MB_OK, IDOK);
    Result := False;
  end;
end;

function TryOpenForWrite(Path: String; Access, Share, Security, Creation, Flags, Template: LongWord): Integer;
  external 'CreateFileW@kernel32.dll stdcall';
function ReleaseFile(Handle: Integer): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

function ConflictingFile(const Folder: String): String;
var Paths, Relative: String;
    Split: Integer;
begin
  Result := '';
  Paths := '{#ProtectedPaths}';
  Split := Pos('|', Paths);
  while Split > 0 do begin
    Relative := Copy(Paths, 1, Split - 1);
    if FileExists(Folder + Relative) or DirExists(Folder + Relative) then begin
      Result := Relative;
      Exit;
    end;
    Delete(Paths, 1, Split);
    Split := Pos('|', Paths);
  end;
end;

function IsLegacyInstall(const Folder: String): Boolean;
var Expected, FileName: String;
begin
  FileName := Folder + LegacyName + '.exe';
  Result := FileExists(FileName) and
    RegQueryStringValue(HKCU, InstalledKey, 'PolarisExecutableHash', Expected) and
    (CompareText(GetSHA256OfFile(FileName), Expected) = 0);
end;

function CheckDestination: String;
var
  PreviousFolder, Folder, MainFile, Hash, Filename, UninstallString: String;
  Registered, HasApp: Boolean;
  F: TFindRec;
  Handle: Integer;
begin
  Result := '';
  LegacyFolder := '';
  LegacyHash := '';
  Folder := AddBackslash(WizardDirValue);
  Registered := RegQueryStringValue(HKCU, InstalledKey, 'InstallLocation', PreviousFolder) and
    (PreviousFolder <> '') and DirExists(PreviousFolder);
  if Registered and (CompareText(AddBackslash(PreviousFolder), Folder) <> 0) then begin
    if (CompareText(AddBackslash(ReplacementFolder(PreviousFolder)), Folder) <> 0) or
       not IsLegacyInstall(AddBackslash(PreviousFolder)) then begin
      Result := '已安装的程序位于 ' + PreviousFolder + '。请使用建议的目录更新，如需更换目录，请先卸载原程序。';
      Exit;
    end;
    if DirExists(Folder) or FileExists(WizardDirValue) then begin
      Result := '英文安装目录已存在。请先移开该目录，避免合并两个版本。';
      Exit;
    end;
    Folder := AddBackslash(PreviousFolder);
  end;
  if not DirExists(Folder) then Exit;
  MainFile := Folder + '{#MainExe}';
  if Registered and IsLegacyInstall(Folder) then begin
    if FileExists(MainFile) or FileExists(Folder + '{#AppName}.dll') or
       FileExists(Folder + '{#AppName}.deps.json') or FileExists(Folder + '{#AppName}.runtimeconfig.json') or
       FileExists(Folder + '{#AppName} Quickstart.txt') then begin
      Result := '旧目录中已有同名英文文件。请先将其移出安装目录。';
      Exit;
    end;
    LegacyFolder := Folder;
    MainFile := Folder + LegacyName + '.exe';
  end;
  HasApp := FileExists(MainFile);
  if not (Registered or HasApp) then begin
    Filename := ConflictingFile(Folder);
    if Filename <> '' then begin
      Result := '安装目录中已有文件 ' + Filename + '。为避免覆盖，请选择其他安装目录。';
      Exit;
    end;
  end;
  RegQueryStringValue(HKCU, InstalledKey, 'UninstallString', UninstallString);
  if FindFirst(Folder + '*', F) then begin
    try
      repeat
        Filename := Lowercase(F.Name);
        if (Filename <> '.') and (Filename <> '..') then begin
          if (Copy(Filename,1,5) = 'unins') then begin
            if not Registered or
                (CompareText(ChangeFileExt(RemoveQuotes(UninstallString),''), ChangeFileExt(Folder + F.Name,'')) <> 0) then begin
              Result := '该目录包含其他安装的卸载文件。请选择单独的文件夹。';
              Exit;
            end;
          end else if (ExtractFileExt(Filename) = '.exe') and
                (CompareText(Filename, ExtractFileName(MainFile)) <> 0) and
                not ((Registered or HasApp) and (Filename = 'createdump.exe')) then begin
            Result := '该目录包含其他程序 ' + F.Name + '。请选择单独的文件夹。';
            Exit;
          end;
          if (not Registered) and (not HasApp) and
              ((ExtractFileExt(Filename) = '.dll') or
               (((Filename = 'assets') or (Filename = 'bridge') or (Filename = 'zh-hans')) and
                not DirExists(Folder + F.Name))) then begin
            Result := '目标文件夹已包含与本次安装重名的文件或目录。请改用单独的文件夹。';
            Exit;
          end;
        end;
      until not FindNext(F);
    finally
      FindClose(F);
    end;
  end;
  if HasApp then begin
    Handle := TryOpenForWrite(MainFile, $40000000, 0, 0, 3, 0, 0);
    if Handle = -1 then begin
      Result := '现有程序正在运行或不可写。请先退出程序并检查目录权限。';
      Exit;
    end;
    ReleaseFile(Handle);
    Hash := GetSHA256OfFile(MainFile);
    if LegacyFolder <> '' then LegacyHash := Hash;
    if (CompareText(Hash,'{#PayloadHash}') <> 0) and
       (CompareText(Hash,'95DBA5B3C4075096ACC166B1FF220252F4E3A404A6CA7EBB7148EC01D544CC0E') <> 0) and
       not (Registered and RegQueryStringValue(HKCU, InstalledKey, 'PolarisExecutableHash', Filename) and
        (CompareText(Filename,Hash) = 0)) then begin
      Result := '文件夹内有同名程序，但无法确认其来源。请另选目录，以保留原文件。';
      Exit;
    end;
    if not Registered and not (FileExists(Folder + '{#AppName}.dll') and
       FileExists(Folder + 'Assets\director.ico') and FileExists(Folder + 'Bridge\Mission.lua')) then
      Result := '无法确认该文件夹中的免安装版是否完整。请另选目录。';
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if CheckForMutexes('Local\Polaris.DCSDirector.Singleton.v1') then begin
    Result := '请先退出 {#AppName}，再继续安装。';
    Exit;
  end;
  Result := CheckDestination;
  if Result <> '' then begin
    Log('Blocked: ' + Result);
    Exit;
  end;
  if (LegacyFolder <> '') and (CompareText(LegacyFolder, AddBackslash(WizardDirValue)) <> 0) then begin
    if not RenameFile(RemoveBackslash(LegacyFolder), WizardDirValue) then begin
      Result := '无法更新安装目录名称。请关闭占用该目录的程序后重试。';
      Exit;
    end;
    MovedTo := WizardDirValue;
  end;
end;

procedure RemoveOldLink(const Path, Target: String);
var Shell, Link: Variant;
begin
  if not FileExists(Path) then Exit;
  try
    Shell := CreateOleObject('WScript.Shell');
    Link := Shell.CreateShortcut(Path);
    if CompareText(Link.TargetPath, Target) = 0 then DeleteFile(Path);
  except
    Log('Could not inspect old shortcut: ' + Path);
  end;
end;

procedure FinishRename;
var Base, OldTarget, GroupPath, GuideHash: String;
begin
  Base := ExpandConstant('{app}\') + LegacyName;
  if (LegacyHash = '') or not FileExists(Base + '.exe') or
     (CompareText(GetSHA256OfFile(Base + '.exe'), LegacyHash) <> 0) then Exit;
  OldTarget := LegacyFolder + LegacyName;
  GroupPath := ExpandConstant('{userprograms}\') + LegacyName;
  RemoveOldLink(ExpandConstant('{userdesktop}\') + LegacyName + '.lnk', OldTarget + '.exe');
  RemoveOldLink(GroupPath + '\' + LegacyName + '.lnk', OldTarget + '.exe');
  RemoveOldLink(GroupPath + '\快速上手.lnk', OldTarget + ' 快速上手.txt');
  RemoveDir(GroupPath);
  DeleteFile(Base + '.exe');
  DeleteFile(Base + '.dll');
  DeleteFile(Base + '.deps.json');
  DeleteFile(Base + '.runtimeconfig.json');
  if FileExists(Base + ' 快速上手.txt') then begin
    GuideHash := Lowercase(GetSHA256OfFile(Base + ' 快速上手.txt'));
    if (GuideHash = '6667841b713b8a9d24b8fb3b2aa0a44d8d5e0793ec7b6641730a773eaab27a93') or
       (GuideHash = '2d349811c185266489ce9f17ea411b671e54c64fdb554a8f8cb827269451e305') then
      DeleteFile(Base + ' 快速上手.txt');
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then begin
    UpgradeComplete := True;
    if LegacyFolder <> '' then FinishRename;
    RegWriteStringValue(HKCU, InstalledKey, 'PolarisExecutableHash', '{#PayloadHash}');
  end;
end;

procedure DeinitializeSetup;
begin
  if not UpgradeComplete and (MovedTo <> '') and not DirExists(LegacyFolder) then
    if not RenameFile(MovedTo, RemoveBackslash(LegacyFolder)) then Log('Could not restore previous folder');
end;

procedure InitializeWizard;
var Brand: TNewStaticText;
begin
  WizardForm.WelcomeLabel1.Font.Color := $00522620;
  WizardForm.FinishedHeadingLabel.Font.Color := $00522620;
  WizardForm.WelcomeLabel2.Font.Color := $00594435;
  WizardForm.FinishedLabel.Font.Color := $00594435;
  WizardForm.PageNameLabel.Font.Color := $00983D48;
  WizardForm.PageNameLabel.Font.Style := [fsBold];
  WizardForm.PageDescriptionLabel.Font.Color := $006C554B;
  WizardForm.Color := $00FFF7F7;
  Brand := TNewStaticText.Create(WizardForm);
  Brand.Parent := WizardForm;
  Brand.AutoSize := True;
  Brand.Caption := 'POLARIS   /   {#AppRelease}';
  Brand.Font.Name := 'Segoe UI';
  Brand.Font.Size := 9;
  Brand.Font.Style := [fsBold];
  Brand.Font.Color := $00983D48;
  Brand.Left := ScaleX(14);
  Brand.Top := WizardForm.NextButton.Top + (WizardForm.NextButton.Height - Brand.Height) div 2;
end;
