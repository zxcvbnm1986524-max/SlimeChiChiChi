; 史莱姆吃吃吃 安装包脚本（Inno Setup 6.3+ / 7.x）
; 编译：ISCC.exe tools\installer.iss  或  powershell -File tools\build_installer.ps1
; 说明：按用户安装到 %LOCALAPPDATA%\Programs\史莱姆吃吃吃（不需要管理员权限）。
;       应用把设置与历史写在 <exe 目录>\data，本脚本只打包 dist 下的程序文件与 web\，
;       绝不包含 dist\data（用户运行数据）。

#define MyAppName "史莱姆吃吃吃"
#define MyAppVersion "5.2.0"
#define MyAppPublisher "SlimeChiChiChi"
#define MyAppExeName "史莱姆吃吃吃.exe"
#define MyAppId "{{EF3C74F6-A368-49DF-A13A-6772AB8E5514}"

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
VersionInfoVersion={#MyAppVersion}.0
VersionInfoProductVersion={#MyAppVersion}.0
VersionInfoProductName={#MyAppName}
VersionInfoDescription={#MyAppName} 安装程序
VersionInfoCompany={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
AllowNoIcons=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir=..\release
OutputBaseFilename={#MyAppName}-Setup-{#MyAppVersion}
SetupIconFile=..\assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={cm:UninstallProgram,{#MyAppName}}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
SetupLogging=yes

[Languages]
Name: "chinesesimplified"; MessagesFile: "ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; 程序与 WebView2 运行库（显式列出；dist\data 是用户运行数据，不打进安装包）
Source: "..\dist\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\Microsoft.Web.WebView2.Core.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\Microsoft.Web.WebView2.WinForms.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\WebView2Loader.dll"; DestDir: "{app}"; Flags: ignoreversion
; 前端产物（index.html 与 assets\）
Source: "..\dist\web\*"; DestDir: "{app}\web"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; 覆盖升级时先清掉旧的 web 目录，避免旧版本带哈希的资源文件残留；不触碰 {app}\data
Type: filesandordirs; Name: "{app}\web"

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{group}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; 清理“开机自启动”写入的 HKCU Run 值（不存在时无操作）
Filename: "{sys}\reg.exe"; Parameters: "delete ""HKCU\Software\Microsoft\Windows\CurrentVersion\Run"" /v ""SlimeChiChiChi"" /f"; Flags: runhidden; RunOnceId: "DelAutoStart"
; 清理“记住管理员模式”创建的计划任务（best-effort）
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""SlimeChiChiChi_AdminLaunch"" /F"; Flags: runhidden; RunOnceId: "DelAdminLaunchTask"

[UninstallDelete]
; 用户运行数据（设置、历史、定时关机记录）与 WebView2 用户数据
Type: filesandordirs; Name: "{app}\data"
Type: filesandordirs; Name: "{localappdata}\SlimeChiChiChi"
