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
# Locked in the owner's own account. The screen runs without administrator rights, as it does on a real computer.
New-Item HKLM:\SOFTWARE\Kiosk\Here -Force | Out-Null # what version 0.6.1 left
Set-ItemProperty HKLM:\SOFTWARE\Kiosk\Here -Name Sid -Value ([Security.Principal.WindowsIdentity]::GetCurrent().User.Value)
$policy = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Policies\System'
New-Item $policy -Force | Out-Null
Set-ItemProperty $policy -Name DisableTaskMgr -Value 1 -Type DWord
$system = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'
foreach ($c in @('Consent', 'ConsentPromptBehaviorAdmin'), @('Secure', 'PromptOnSecureDesktop')) { Set-ItemProperty HKLM:\SOFTWARE\Kiosk\Here -Name $c[0] -Value "$((Get-ItemProperty $system).($c[1]))" }
$lock = Start-Process powershell.exe "-NoProfile -ExecutionPolicy Bypass -File `"$dir\lock-here.ps1`"" -PassThru
function Get-Closed { (Get-ItemProperty HKLM:\SOFTWARE\KioskWatch -ErrorAction SilentlyContinue).Closed }
for ($i = 0; $i -lt 40 -and $null -eq (Get-Closed); $i++) { Start-Sleep -Milliseconds 500 }
Check 'the settings that version 0.6.1 changed are restored' (-not (Get-ItemProperty $policy).DisableTaskMgr -and -not (Test-Path HKLM:\SOFTWARE\Kiosk\Here))
Start-Process runas.exe ('/trustlevel:0x20000 "\"{0}\Kiosk.exe\" --room"' -f $dir)
Start-Sleep 8
$screen = @(Screens)
$screen | ForEach-Object { Write-Host "screen: $($_.ProcessId) $($_.CommandLine)" }
Check 'the locked screen runs alone' ($screen.Count -eq 1)
Check 'without errors' (-not (Get-Process WerFault -ErrorAction SilentlyContinue) -and -not (Test-Path "$env:LOCALAPPDATA\Kiosk\errors.log"))
foreach ($n in 1..3) {
    Start-Process taskmgr.exe
    for ($i = 0; $i -lt 40 -and (Get-Closed) -lt $n; $i++) { Start-Sleep -Milliseconds 250 }
}
Start-Sleep 2
Check 'task manager is closed each time' ((Get-Closed) -ge 3 -and -not (Get-Process Taskmgr -ErrorAction SilentlyContinue))
Check 'and the screen stays' (@(Screens).Count -eq 1 -and @(Screens)[0].ProcessId -eq $screen[0].ProcessId)
Stop-Process -Id $screen[0].ProcessId -Force
Check 'the watch ends together with the screen' ($lock.WaitForExit(15000) -and $null -eq (Get-Closed) -and -not (Screens))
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
