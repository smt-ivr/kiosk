; Built by the GitHub workflow with Inno Setup. Expects the published files in ..\out
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif

[Setup]
AppId={{6B0C1F5E-3C0B-4C0E-9B57-5D2C8A7F41E3}
AppName=קיוסק
AppVersion={#AppVersion}
AppPublisher=smt-ivr
; Program Files, because customers' accounts cannot change files there
DefaultDirName={autopf}\Kiosk
DisableDirPage=yes
DisableProgramGroupPage=yes
DefaultGroupName=קיוסק
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir=..\dist
OutputBaseFilename=Kiosk-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\Kiosk.exe

[Languages]
Name: "he"; MessagesFile: "compiler:Languages\Hebrew.isl"

[Messages]
ConfirmUninstall=להסיר את הקיוסק לגמרי?%n%nיימחקו התוכנה, כל הקודים והיתרות, הדוחות והגדרות הנעילה, אצל כל המשתמשים במחשב. משתמש Windows שהקיוסק יצר יימחק עם כל הקבצים שבו. אי אפשר לשחזר אותם.

[Files]
Source: "..\out\*"; DestDir: "{app}"

[Icons]
Name: "{group}\קיוסק"; Filename: "{app}\Kiosk.exe"
Name: "{group}\נעילת משתמש לקיוסק"; Filename: "{app}\setup-kiosk.cmd"
Name: "{group}\חילוץ ואיפוס סיסמה"; Filename: "{app}\rescue.cmd"
Name: "{group}\הסרת הקיוסק"; Filename: "{uninstallexe}"

[Run]
Filename: "{app}\Kiosk.exe"; Description: "פתיחת הקיוסק (בלי נעילה)"; Flags: nowait postinstall skipifsilent runasoriginaluser

[Code]
procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Code: Integer;
begin
  if Step <> usUninstall then Exit;
  // Desktops are restored before anything is deleted. If that fails, the program must stay.
  if not Exec(ExpandConstant('{sysnative}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -ExecutionPolicy Bypass -File "' + ExpandConstant('{app}\rescue.ps1') + '" -Action Remove -Force -FromUninstaller',
    ExpandConstant('{sys}'), SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
  begin
    SuppressibleMsgBox('ההסרה לא הושלמה. הפעילו מחדש את המחשב ונסו שוב.', mbError, MB_OK, IDOK);
    Abort;
  end;
end;
