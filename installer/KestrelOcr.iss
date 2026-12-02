#define MyAppName "Kestrel OCR"
#define MyAppVersion "0.1.0"
#define MyAppPublisher "Kestrel OCR"
#define MyAppExeName "KestrelOCR.exe"
#define DotNet10Url "https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0"

[Setup]
AppId={{8D4F5C1E-9C43-4F8B-A1E7-4B8F7E6A9210}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
LicenseFile=..\LICENSE.txt
DefaultDirName={autopf}\KestrelOCR
DefaultGroupName={#MyAppName}
AllowNoIcons=yes
OutputDir=..\publish\installer
OutputBaseFilename=KestrelOCR-Setup-{#MyAppVersion}-win-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\src\Kestrel.App\Resources\kestrel.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
; The publish directory already contains LICENSE.txt, THIRD-PARTY-NOTICES.md and licenses/
Source: "..\publish\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
function HasDotNet10DesktopRuntime(): Boolean;
var
  Names: TArrayOfString;
  I: Integer;
begin
  Result := False;
  if RegGetValueNames(HKLM, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App', Names) then
  begin
    for I := 0 to GetArrayLength(Names) - 1 do
    begin
      if Copy(Names[I], 1, 3) = '10.' then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;
end;

function InitializeSetup(): Boolean;
var
  ErrorCode: Integer;
begin
  Result := True;
  if not HasDotNet10DesktopRuntime() then
  begin
    if MsgBox(
      '检测到当前系统未安装 .NET 10 Desktop Runtime (x64)。' + #13#10 +
      'Kestrel OCR 采用轻量级框架依赖发布，需要安装 .NET 10 桌面运行时后才能启动。' + #13#10#13#10 +
      '是否立即打开微软官方下载页面？（点击“否”可继续安装程序，稍后再安装运行时）',
      mbConfirmation, MB_YESNO) = IDYES then
    begin
      ShellExec('open', '{#DotNet10Url}', '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
    end;
  end;
end;
