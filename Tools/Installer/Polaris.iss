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
VersionInfoDescription={#AppName} {#AppRelease} 安装程序
DefaultDirName={localappdata}\Programs\{#AppName}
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
OutputBaseFilename={#AppName}-{#AppRelease}-Setup-x64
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
Name: "{group}\快速上手"; Filename: "{app}\{#AppName} 快速上手.txt"; WorkingDir: "{app}"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\{#MainExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MainExe}"; Description: "启动 {#AppName}"; WorkingDir: "{app}"; Flags: postinstall nowait skipifsilent

[Code]
const
  InstalledKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{0B7907AF-EA86-4645-8371-1581C55DA6C7}_is1';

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

function CheckDestination: String;
var
  PreviousFolder, Folder, MainFile, Hash, Filename, UninstallString: String;
  Registered, HasApp: Boolean;
  F: TFindRec;
  Handle: Integer;
begin
  Result := '';
  Folder := AddBackslash(WizardDirValue);
  MainFile := Folder + '{#MainExe}';
  HasApp := FileExists(MainFile);
  Registered := RegQueryStringValue(HKCU, InstalledKey, 'InstallLocation', PreviousFolder) and (PreviousFolder <> '');
  if Registered and (CompareText(AddBackslash(PreviousFolder), Folder) <> 0) then begin
    if DirExists(PreviousFolder) then begin
      Result := '已安装的程序位于 ' + PreviousFolder + '。请使用原目录更新，如需更换目录，请先卸载原程序。';
      Exit;
    end;
    Registered := False;
  end;
  if not DirExists(Folder) then Exit;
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
                (CompareText(Filename, '{#MainExe}') <> 0) and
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
  Result := CheckDestination;
  if CheckForMutexes('Local\Polaris.DCSDirector.Singleton.v1') then
    Result := '请先退出 {#AppName}，再继续安装。';
  if Result <> '' then Log('Blocked: ' + Result);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    RegWriteStringValue(HKCU, InstalledKey, 'PolarisExecutableHash', '{#PayloadHash}');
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
