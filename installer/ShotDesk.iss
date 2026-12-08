; Установщик ShotDesk. Ставится для текущего пользователя, права администратора не нужны.
#ifndef AppVersion
  #error Версия не задана: собирайте через scripts\build-installer.ps1 -Version X.Y.Z
#endif

[Setup]
AppId={{6B1E7C52-3D0A-4F8E-9A41-5D2C0B7E9F11}
AppName=ShotDesk
AppVersion={#AppVersion}
AppPublisher=ShotDesk
DefaultDirName={localappdata}\Programs\ShotDesk
DefaultGroupName=ShotDesk
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
; Windows 10 2004 и новее: на старых программа поставилась бы, но не запустилась
MinVersion=10.0.19041
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=Output
OutputBaseFilename=ShotDesk_Setup_{#AppVersion}
SetupIconFile=..\src\ShotDesk.App\shotdesk.ico
UninstallDisplayIcon={app}\ShotDesk.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
DisableProgramGroupPage=yes
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "Ярлык на рабочем столе"; Flags: unchecked
Name: "installocr"; Description: "Установить русский пакет распознавания текста Windows (нужен для чтения плашек; запросит права администратора, нужен интернет)"
Name: "autostart"; Description: "Запускать ShotDesk при входе в Windows (в трей)"

[InstallDelete]
; при обновлении убираем файлы прежней сборки, которых в новой уже нет (настройки и скриншоты лежат в другом месте и не затрагиваются)
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.pdb"
Type: files; Name: "{app}\*.deps.json"
Type: files; Name: "{app}\*.runtimeconfig.json"
Type: filesandordirs; Name: "{app}\runtimes"

[Files]
Source: "publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\ShotDesk"; Filename: "{app}\ShotDesk.exe"
Name: "{autodesktop}\ShotDesk"; Filename: "{app}\ShotDesk.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "ShotDesk"; \
  ValueType: string; ValueData: """{app}\ShotDesk.exe"" --tray"; Tasks: autostart; Check: IsManualInstall; Flags: uninsdeletevalue

[Run]
Filename: "{app}\ShotDesk.exe"; Description: "Запустить ShotDesk"; Flags: nowait postinstall skipifsilent
; тихая установка (обновление из программы): сразу открываем программу заново, чтобы было видно, что она вернулась
Filename: "{app}\ShotDesk.exe"; Flags: nowait skipifnotsilent

; Настройки, журналы и скриншоты (%APPDATA%\ShotDesk и папка со скриншотами) при удалении не трогаются.

[Code]
// Тихое обновление из программы (/SILENT) не должно возвращать автозапуск, который человек выключил, и не должно снова просить права администратора.
function IsManualInstall: Boolean;
begin
  Result := not WizardSilent;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
begin
  if (CurStep = ssPostInstall) and IsManualInstall and WizardIsTaskSelected('installocr') then
  begin
    WizardForm.StatusLabel.Caption := 'Установка русского пакета распознавания текста (подтвердите запрос Windows)…';
    // если пакет уже есть, команда завершается мгновенно; отказ в запросе или ошибка установку не прерывают
    ShellExec('runas', 'powershell.exe',
      '-NoProfile -ExecutionPolicy Bypass -Command "Add-WindowsCapability -Online -Name ''Language.OCR~~~ru-RU~0.0.1.0''"',
      '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;
end;
