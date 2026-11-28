#ifndef MyAppVersion
  #error MyAppVersion must be provided with /DMyAppVersion=<version>
#endif

#ifndef PublishDir
  #define PublishDir "dist\release"
#endif

#define MyAppPublisherURL "https://github.com/ethan-blue/PopGlot"
#define MyAppSupportURL "https://github.com/ethan-blue/PopGlot/issues"
#define MyAppUpdatesURL "https://github.com/ethan-blue/PopGlot/releases/latest"

[Setup]
; 升级识别的唯一身份，永不更改。
AppId={{9A6C4E1B-7D23-4F58-B0A1-C3E9D2751F80}
AppName=PopGlot
AppVersion={#MyAppVersion}
AppPublisher=PopGlot
AppPublisherURL={#MyAppPublisherURL}
AppSupportURL={#MyAppSupportURL}
AppUpdatesURL={#MyAppUpdatesURL}
VersionInfoVersion={#MyAppVersion}
VersionInfoCompany=PopGlot
SourceDir=..
DefaultDirName={autopf}\PopGlot
DefaultGroupName=PopGlot
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UsePreviousAppDir=yes
DisableDirPage=auto
DirExistsWarning=no
UpdateUninstallLogAppName=yes
Uninstallable=yes
CloseApplications=yes
CloseApplicationsFilter=*.exe
RestartApplications=yes
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
WizardResizable=yes
LanguageDetectionMethod=none
ShowLanguageDialog=no
AllowNoIcons=yes
AlwaysRestart=no
OutputDir=dist
OutputBaseFilename=PopGlot-v{#MyAppVersion}-win-x64-setup
SetupIconFile=apps\PopGlot.Windows\Assets\PopGlot-v5.ico
UninstallDisplayName=PopGlot {#MyAppVersion}
UninstallDisplayIcon={app}\PopGlot.exe
#ifdef POPGLOT_SIGNTOOL
SignTool=popglotsign $f
SignedUninstaller=yes
#endif

[Languages]
Name: "chinesesimplified"; MessagesFile: "{#SourcePath}\installer-languages\ChineseSimplified.isl"

[Tasks]
Name: "startmenuicon"; Description: "创建开始菜单快捷方式"; GroupDescription: "快捷方式："
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "快捷方式："; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\PopGlot"; Filename: "{app}\PopGlot.exe"; Tasks: startmenuicon
Name: "{group}\卸载 PopGlot"; Filename: "{uninstallexe}"; Tasks: startmenuicon
Name: "{autodesktop}\PopGlot"; Filename: "{app}\PopGlot.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\PopGlot.exe"; Description: "运行 PopGlot"; Flags: nowait postinstall skipifsilent unchecked

[UninstallDelete]
; 用户配置与历史位于 %LOCALAPPDATA%\PopGlot，卸载时刻意保留。

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'PopGlot');
  end;
  if (CurUninstallStep = usDone) and (not UninstallSilent) then
    MsgBox('你的配置与历史保留在 %LOCALAPPDATA%\PopGlot，不会被卸载删除。', mbInformation, MB_OK);
end;
