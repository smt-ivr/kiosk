# Runs on a disposable build machine only: creates a Windows user, installs the kiosk for it, rescues and removes.
$ErrorActionPreference = 'Stop'
if (-not $env:CI) { throw 'This test changes Windows users. Run it only on a build machine.' }
function Check($what, $ok) { if (-not $ok) { throw "FAILED: $what" }; Write-Host "ok: $what" }

$dir = "$env:ProgramFiles\Kiosk"
$p = Start-Process dist\Kiosk-Setup.exe '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -PassThru -Wait
Check 'installer finished' ($p.ExitCode -eq 0 -and (Test-Path "$dir\Kiosk.exe"))
$menu = "$env:ProgramData\Microsoft\Windows\Start Menu\Programs"
# Read the shortcut files directly: WScript.Shell cannot open Hebrew file names on an English system.
$latin = [Text.Encoding]::GetEncoding(28591)
$links = @(Get-ChildItem $menu -Recurse -Filter *.lnk | Where-Object { [IO.File]::ReadAllText($_.FullName, $latin).Replace("`0", '') -match 'Program Files\\Kiosk' })
$links | ForEach-Object { Write-Host "shortcut: $($_.FullName)" }
Check 'start menu shortcuts' ($links.Count -eq 4)
$entry = 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{6B0C1F5E-3C0B-4C0E-9B57-5D2C8A7F41E3}_is1'
Check 'listed in Windows apps' (Test-Path $entry)
New-LocalUser mine -NoPassword | Out-Null # a user of the owner, which removal must keep
# Started the way the program and the shortcuts start it: a new Windows PowerShell with -File.
function Run($script) {
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$dir\$script" @args
    if ($LASTEXITCODE -ne 0) { throw "$script failed" }
}

function Screens { @(Get-CimInstance Win32_Process -Filter "Name='Kiosk.exe'" | Where-Object { $_.CommandLine -notmatch '--service' }) }
function Test-Service {
    for ($i = 0; $i -lt 15; $i++) {
        $probe = Start-Process "$dir\Kiosk.exe" '--probe' -PassThru -Wait
        if ($probe.ExitCode -eq 0) { return $true }
        Start-Sleep 1
    }
    $false
}

function Read-Settings {
    reg.exe load HKU\KioskCheck "$home1\NTUSER.DAT" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not load the test user settings' }
    $w = reg.exe query 'HKU\KioskCheck\Software\Microsoft\Windows NT\CurrentVersion\Winlogon' | Out-String
    $s = reg.exe query 'HKU\KioskCheck\Software\Microsoft\Windows\CurrentVersion\Policies' /s | Out-String
    $b = reg.exe query 'HKU\KioskCheck\Software\Policies' /s | Out-String
    reg.exe unload HKU\KioskCheck | Out-Null
    $global:LASTEXITCODE = 0
    "$w $s $b"
}

Run setup-kiosk.ps1 -User kiosktest -Create
$sid = (Get-LocalUser kiosktest).SID.Value
$home1 = (Get-CimInstance Win32_UserProfile -Filter "SID='$sid'").LocalPath
Check 'user created with a folder' (Test-Path "$home1\NTUSER.DAT")
$shared = "$env:ProgramData\Kiosk"
Check 'data shared' (Test-Path "$shared\kiosk.db")
$acl = icacls "$shared\kiosk.db" | Out-String
Check 'only the owner can write, not the kiosk user' ($acl -notmatch 'kiosktest' -and $acl -match "$($env:USERNAME):.*\(M\)")
Check 'other users cannot read' ($acl -notmatch 'BUILTIN\\Users|Everyone|Authenticated')
Check 'service answers' (Test-Service)
# Locked in the owner's own account: closed by force, the screen must come back.
$screen = Start-Process "$dir\Kiosk.exe" '--kiosk' -PassThru
Start-Sleep 8
Check 'a guard watches the locked screen' ([bool](Screens | Where-Object { $_.CommandLine -match '--guard' }))
Stop-Process -Id $screen.Id -Force
Start-Sleep 8
$back = @(Screens | Where-Object { $_.CommandLine -match '--kiosk' -and $_.CommandLine -notmatch '--guard' })
Check 'the locked screen comes back after being closed by force' ($back.Count -eq 1 -and $back[0].ProcessId -ne $screen.Id)
Screens | Sort-Object { $_.CommandLine -notmatch '--guard' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force }
Start-Sleep 2
Check 'the locked screen can be stopped by an administrator' (-not (Screens))
# Protection of the owner's own account, with a stand-in for the screen that closes by itself.
$system = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'
$mySid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$consent = (Get-ItemProperty $system).ConsentPromptBehaviorAdmin
function Get-TaskManagerPolicy { (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Policies\System' -ErrorAction SilentlyContinue).DisableTaskMgr }
$stand = New-Item -ItemType Directory "$env:SystemDrive\kiosk-stand-in" # not the temporary folder, whose short name differs from the path that Windows reports
Copy-Item "$env:SystemRoot\System32\cmd.exe" "$stand\Kiosk.exe"
$lock = Start-Process powershell.exe "-NoProfile -ExecutionPolicy Bypass -File `"$dir\lock-here.ps1`" -Sid $mySid -Exe `"$stand\Kiosk.exe`"" -PassThru
[void]$lock.Handle # keeps the exit code available
for ($i = 0; $i -lt 60 -and -not (Get-ItemProperty HKLM:\SOFTWARE\Kiosk\Here -Name Ready -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 500 }
Check 'task manager is off and Windows asks for a password' ((Get-TaskManagerPolicy) -eq 1 -and (Get-ItemProperty $system).ConsentPromptBehaviorAdmin -eq 1)
Check 'the next sign-in would restore' ([bool](Get-ScheduledTask -TaskName 'Kiosk Restore'))
Start-Process "$stand\Kiosk.exe" '/c ping -n 8 127.0.0.1 >nul & exit 0 & --room' -WindowStyle Hidden
$ended = $lock.WaitForExit(40000)
Write-Host "lock ended: $ended, code $($lock.ExitCode)"
Check 'the lock ends when the screen is closed properly' ($ended -and $lock.ExitCode -eq 0)
Check 'Windows is as it was' (-not (Get-TaskManagerPolicy) -and (Get-ItemProperty $system).ConsentPromptBehaviorAdmin -eq $consent -and -not (Test-Path HKLM:\SOFTWARE\Kiosk\Here) -and -not (Get-ScheduledTask -TaskName 'Kiosk Restore' -ErrorAction SilentlyContinue))
Remove-Item $stand -Recurse
$app = Start-Process "$dir\Kiosk.exe" -PassThru
Start-Sleep 8
Check 'owner manages the shared data' (-not $app.HasExited -and (Test-Path "$shared\kiosk.db-shm"))
# Update over a running copy, the way the program starts it.
$p = Start-Process dist\Kiosk-Setup.exe '/SILENT /SUPPRESSMSGBOXES /NORESTART /REOPEN=window' -PassThru
# Not -Wait: that would also wait for the reopened kiosk.
if (-not $p.WaitForExit(120000)) { throw 'FAILED: the update did not finish' }
Start-Sleep 8
$again = @(Screens)
Check 'update replaces the running copy and reopens it' ($p.ExitCode -eq 0 -and $app.HasExited -and $again.Count -eq 1)
Check 'data kept by the update' (Test-Path "$shared\kiosk.db")
Check 'service answers after the update' (Test-Service)
Stop-Process -Id $again[0].ProcessId
Check 'user is standard' (-not (Get-LocalGroupMember -SID 'S-1-5-32-544' | Where-Object { $_.SID.Value -eq $sid }))
$s = Read-Settings
Check 'kiosk replaces the desktop' ($s -match 'Kiosk\.exe" --kiosk --client')
Check 'task manager disabled' ($s -match 'DisableTaskMgr')

Run web-policy.ps1 -Sites 'gov.il,example.co.il'
$s = Read-Settings
Check 'only the chosen sites open' ($s -match 'URLAllowlist' -and $s -match 'example\.co\.il' -and $s -match 'URLBlocklist')
Run setup-kiosk.ps1 -User kiosktest -Create -Mode Room
$s = Read-Settings
Check 'computer room keeps the desktop behind the kiosk' ($s -match 'explorer\.exe,".*Kiosk\.exe" --room --client' -and $s -notmatch 'NoWinKeys' -and $s -match 'DisableTaskMgr')
Run rescue.ps1 -Action Desktop
Check 'the user is no longer watched' (-not (Test-Path HKLM:\SOFTWARE\Kiosk\Users))
$s = Read-Settings
Check 'desktop restored' ($s -notmatch 'Kiosk\.exe')
Check 'task manager and sites restored' ($s -notmatch 'DisableTaskMgr|URLBlocklist|URLAllowlist')

# Data left by the earlier start check.
$mine = "$env:LOCALAPPDATA\Kiosk"
Check 'data exists' (Test-Path "$mine\kiosk.db")
Run rescue.ps1 -Action Password -NewPassword 'newpass123'
Check 'service answers after a new password' (Test-Service)
$short = $false
try { & "$dir\rescue.ps1" -Action Password -NewPassword 'abc' } catch { $short = $_.Exception.Message -match 'too short' }
Check 'short password refused' $short

Run setup-kiosk.ps1 -User kiosktest -Create
Run rescue.ps1 -Action Remove -Force
Check 'created user deleted' (-not (Get-LocalUser kiosktest -ErrorAction SilentlyContinue))
Check 'its folder deleted' (-not (Test-Path $home1))
Check 'service removed' (-not (Get-ScheduledTask -TaskName 'Kiosk Service' -ErrorAction SilentlyContinue))
Check 'other users kept' ([bool](Get-LocalUser mine))
Check 'shared data deleted' (-not (Test-Path $shared) -and -not (Test-Path HKLM:\SOFTWARE\Kiosk))
Check 'my data deleted' (-not (Test-Path $mine))
for ($i = 0; $i -lt 20 -and (Test-Path $dir); $i++) { Start-Sleep 1 } # the uninstaller deletes itself last
Check 'not listed in Windows apps' (-not (Test-Path $entry))
Check 'program folder deleted' (-not (Test-Path $dir))
exit 0
