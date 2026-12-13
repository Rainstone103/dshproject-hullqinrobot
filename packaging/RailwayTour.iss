; RailwayTour 安装包脚本（Inno Setup）
;
; 打包命令：
;   ISCC.exe /DMyVersion=1.4.3 packaging\RailwayTour.iss
;
; 前置：先跑 packaging\build-release.ps1 生成自包含发布目录。

#define MyAppName "桌游 AI 对局台"
#define MyAppNameEn "RailwayTour"
#define MyAppPublisher "hullqinrobot"
#define MyAppUrl "https://github.com/Rainstone103/dshproject-hullqinrobot"
#define MyAppExeName "RailwayTour.App.exe"

#ifndef MyVersion
  #define MyVersion "0.0.0"
#endif

[Setup]
AppId={{8F3C2A41-7D95-4E6B-B8C1-3A5F9E2D4C77}
AppName={#MyAppName}
AppVersion={#MyVersion}
AppVerName={#MyAppName} {#MyVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppUrl}
AppSupportURL={#MyAppUrl}
AppUpdatesURL={#MyAppUrl}/releases

; 装到用户目录，免管理员权限（用户是个人电脑，避免 UAC 麻烦）
DefaultDirName={autopf}\{#MyAppNameEn}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog

; 64 位程序
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

OutputDir=..\dist
OutputBaseFilename=RailwayTour-Setup-{#MyVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\src\RailwayTour.App\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName} {#MyVersion}

; 最小系统要求：Win10 1903+（WebView2 要求）
MinVersion=10.0.17763

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[InstallDelete]
; 升级安装时先删掉桌面/开始菜单里的旧快捷方式，
; 之后由 [Icons] 重新创建，保证指向的是新版本目录。
; （不删的话，某些情况下旧 .lnk 会残留并指向已失效的路径，
;   用户双击桌面图标打不开——「桌面若有老版本则替换」就是要避免这个。）
Type: files; Name: "{autodesktop}\{#MyAppName}.lnk"
Type: files; Name: "{group}\{#MyAppName}.lnk"

[Files]
; 自包含发布产物（含 .NET 运行时，用户无需装 .NET）
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
; 桌面快捷方式：无条件创建（不是可选任务）。
; 同名的旧快捷方式已被上面的 [InstallDelete] 清掉，这里写的是全新的，
; 所以升级安装后桌面图标一定指向新版本。
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#MyAppExeName}"
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; 卸载时清掉构建产物缓存，但保留用户设置与回放（在 %LOCALAPPDATA%）
Type: filesandordirs; Name: "{app}"
