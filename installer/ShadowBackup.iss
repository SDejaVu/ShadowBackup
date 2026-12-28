; ShadowBackup — установщик Inno Setup
; Сборка: installer\build-installer.ps1 (или ISCC.exe после публикации dist\ShadowBackup-folder)

#define MyAppName "ShadowBackup"
#define MyAppVersion "1.0.5"
#define MyAppPublisher "ShadowBackup"
#define MyAppExeName "ShadowBackup.exe"
#define MyAppId "{{D68CD4C3-4718-433B-B75C-C41E5F1773FA}"

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppCopyright=© 2026 {#MyAppPublisher}
AppComments=Резервное копирование с теневым копированием VSS, расписанием и хранением версий
VersionInfoVersion={#MyAppVersion}.0
VersionInfoTextVersion={#MyAppVersion}
VersionInfoProductVersion={#MyAppVersion}
VersionInfoProductTextVersion={#MyAppVersion}
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription=Установщик ShadowBackup {#MyAppVersion}
VersionInfoProductName={#MyAppName}
VersionInfoCopyright=© 2026 {#MyAppPublisher}
VersionInfoOriginalFileName=ShadowBackup-{#MyAppVersion}-Setup-x64.exe

DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
DisableDirPage=no
AllowNoIcons=yes
UsePreviousAppDir=yes
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=commandline dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.14393
OutputDir=..\dist
OutputBaseFilename=ShadowBackup-{#MyAppVersion}-Setup-x64
SetupIconFile=..\src\ShadowBackup.App\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName} {#MyAppVersion}
UninstallFilesDir={app}
CreateUninstallRegKey=yes
Uninstallable=yes
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ShowLanguageDialog=no
SetupLogging=no
CloseApplications=yes
CloseApplicationsFilter={#MyAppExeName}
RestartApplications=no
DirExistsWarning=auto

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "Создать ярлык на рабочем столе"; GroupDescription: "Дополнительные ярлыки:"

[Files]
Source: "..\dist\ShadowBackup-folder\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\dist\_installer\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\_installer\README.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#MyAppExeName}"; Comment: "Резервное копирование ShadowBackup"
Name: "{autoprograms}\{#MyAppName}\Удалить {#MyAppName}"; Filename: "{uninstallexe}"; WorkingDir: "{app}"; IconFilename: "{app}\{#MyAppExeName}"; Comment: "Удалить ShadowBackup"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#MyAppExeName}"; Comment: "Резервное копирование ShadowBackup"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Запустить {#MyAppName}"; Flags: nowait postinstall skipifsilent shellexec

[InstallDelete]
Type: filesandordirs; Name: "{app}\temp"
Type: filesandordirs; Name: "{app}\.dotnet-cache"

[UninstallDelete]
Type: filesandordirs; Name: "{app}\temp"
Type: filesandordirs; Name: "{app}\.dotnet-cache"

[Code]
function InitializeSetup(): Boolean;
var
  InstallationType: String;
begin
  Result := True;
  if RegQueryStringValue(HKLM, 'SOFTWARE\Microsoft\Windows NT\CurrentVersion', 'InstallationType', InstallationType) then
  begin
    if (Pos('Core', InstallationType) > 0) and (not WizardSilent) then
    begin
      Result := MsgBox(
        'Внимание: Windows установлена в варианте Server Core (без графической оболочки).' + #13#10 + #13#10 +
        'Графический интерфейс ShadowBackup в этом режиме не отображается. Программа сможет работать только через командную строку.' + #13#10 + #13#10 +
        'Продолжить установку?',
        mbError, MB_YESNO or MB_DEFBUTTON2) = IDYES;
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
  ExePath: String;
  ResultCode: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    ExePath := ExpandConstant('{app}\ShadowBackup.exe');
    if FileExists(ExePath) then
    begin
      Log('Удаление задач Планировщика Windows...');
      if not Exec(ExePath, '--uninstall-tasks', ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ResultCode) then
        Log('Не удалось запустить ShadowBackup.exe --uninstall-tasks: ' + SysErrorMessage(ResultCode))
      else
        Log(Format('ShadowBackup.exe --uninstall-tasks завершился с кодом %d', [ResultCode]));
    end;

    DataDir := ExpandConstant('{commonappdata}\ShadowBackup');
    if (not UninstallSilent) and DirExists(DataDir) then
    begin
      if MsgBox(
        'Удалить также настройки заданий и журналы ShadowBackup?' + #13#10 + #13#10 +
        'Папка: ' + DataDir + #13#10 +
        'Резервные копии в выбранных вами папках назначения не будут затронуты.',
        mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      begin
        if not DelTree(DataDir, True, True, True) then
          MsgBox('Не удалось полностью удалить папку настроек:' + #13#10 + DataDir, mbError, MB_OK);
      end;
    end;
  end;
end;
