; QuickNote Inno Setup 安装脚本（per-user，无需管理员）
; 由 tools/release/make-installer.ps1 用 ISCC 调用：
;   /DStageDir=<package.ps1 的 stage 包目录> /DAppVersion=<exe 版本> /DSetupOutDir=<out> /DSetupName=<输出文件名>
;
; 设计口径（2027-01-01）：
;   · 按用户安装 → {localappdata}\Programs\QuickNote，不要 Program Files（QuickNote 的数据写 exe 同目录 data\）
;   · .md 关联与开机自启由 App 自己的设置页管（--register-md / autostart 快捷方式），安装器不写注册表
;   · 卸载时保留 data\（用户笔记/配置/存档），安装器只删自己装的程序文件

#ifndef StageDir
  #error 必须传 /DStageDir
#endif
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SetupOutDir
  #define SetupOutDir "."
#endif
#ifndef SetupName
  #define SetupName "QuickNote-Setup"
#endif

[Setup]
AppId={{4C1E9F0B-7B7D-4B8A-9D4E-2E9F6A41C7B1}
AppName=QuickNote
AppVersion={#AppVersion}
AppVerName=QuickNote {#AppVersion}
AppPublisher=c-dyang
AppPublisherURL=https://github.com/c-dyang/QuickNote
AppSupportURL=https://github.com/c-dyang/QuickNote
AppUpdatesURL=https://github.com/c-dyang/QuickNote/releases
VersionInfoVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\QuickNote
DefaultGroupName=QuickNote
DisableProgramGroupPage=yes
DisableStartupPrompt=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#SetupOutDir}
OutputBaseFilename={#SetupName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
UninstallDisplayIcon={app}\QuickNote.Cs.exe
SetupLogging=yes

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional tasks:"; Flags: unchecked

[Files]
Source: "{#StageDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\QuickNote"; Filename: "{app}\QuickNote.Cs.exe"
Name: "{group}\Uninstall QuickNote"; Filename: "{uninstallexe}"
Name: "{autodesktop}\QuickNote"; Filename: "{app}\QuickNote.Cs.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\QuickNote.Cs.exe"; Description: "Launch QuickNote"; Flags: nowait postinstall skipifsilent
