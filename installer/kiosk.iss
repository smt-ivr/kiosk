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
CloseApplications=no
UninstallDisplayIcon={app}\Kiosk.exe

[Languages]
Name: "he"; MessagesFile: "compiler:Languages\Hebrew.isl"

[Messages]
ConfirmUninstall=להסיר את הקיוסק לגמרי?%n%nיימחקו התוכנה, כל הלקוחות, היתרות והקופונים, הדוחות והגדרות הנעילה, אצל כל המשתמשים במחשב. משתמש Windows שהקיוסק יצר יימחק עם כל הקבצים שבו. אי אפשר לשחזר אותם.

[Files]
Source: "..\out\*"; DestDir: "{app}"
Source: "stop-kiosk.ps1"; Flags: dontcopy

[Icons]
Name: "{group}\קיוסק"; Filename: "{app}\Kiosk.exe"
Name: "{group}\נעילת משתמש לקיוסק"; Filename: "{app}\setup-kiosk.cmd"
Name: "{group}\חילוץ ואיפוס סיסמה"; Filename: "{app}\rescue.cmd"
Name: "{group}\הסרת הקיוסק"; Filename: "{uninstallexe}"

[Run]
; Undoes what a lock by version 0.6.0 or 0.6.1 may have left in Windows
Filename: "{sysnative}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\lock-here.ps1"" -Restore"; Flags: runhidden
Filename: "{app}\Kiosk.exe"; Description: "פתיחת הקיוסק (בלי נעילה)"; Flags: nowait postinstall skipifsilent runasoriginaluser
; After an update started from inside the program
Filename: "{app}\Kiosk.exe"; Parameters: "{code:ReopenParameters}"; Check: MustReopen; Flags: nowait runasoriginaluser

[Code]
function PowerShell(Parameters: String): Boolean;
var
  Code: Integer;
begin
  Result := Exec(ExpandConstant('{sysnative}\WindowsPowerShell\v1.0\powershell.exe'), '-NoProfile -ExecutionPolicy Bypass -File ' + Parameters,
    ExpandConstant('{sys}'), SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
end;

function MustReopen: Boolean;
begin
  Result := ExpandConstant('{param:REOPEN|}') <> '';
end;

function ReopenParameters(Param: String): String;
begin
  if ExpandConstant('{param:REOPEN|}') = 'kiosk' then Result := '--kiosk --reopened' else Result := '--reopened';
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  ExtractTemporaryFile('stop-kiosk.ps1');
  if PowerShell('"' + ExpandConstant('{tmp}\stop-kiosk.ps1') + '" -Exe "' + ExpandConstant('{app}\Kiosk.exe') + '"') then
    Result := ''
  else
    Result := 'לא ניתן לסגור את הקיוסק הפועל. הפעילו מחדש את המחשב ונסו שוב.';
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
begin
  if Step <> usUninstall then Exit;
  // Desktops are restored before anything is deleted. If that fails, the program must stay.
  if not PowerShell('"' + ExpandConstant('{app}\rescue.ps1') + '" -Action Remove -Force -FromUninstaller') then
  begin
    SuppressibleMsgBox('ההסרה לא הושלמה. הפעילו מחדש את המחשב ונסו שוב.', mbError, MB_OK, IDOK);
    Abort;
  end;
end;

// Also after a failed or cancelled update: the service must not stay disabled.
procedure DeinitializeSetup;
var
  Code: Integer;
begin
  Exec(ExpandConstant('{sysnative}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -Command "Get-ScheduledTask -TaskName ''Kiosk Service'' -ErrorAction SilentlyContinue | Enable-ScheduledTask | Start-ScheduledTask"',
    ExpandConstant('{sys}'), SW_HIDE, ewWaitUntilTerminated, Code);
end;
