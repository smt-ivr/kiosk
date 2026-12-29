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
$plain = 'Aa1!' + [guid]::NewGuid().ToString('N').Substring(0, 12)
$secure = ConvertTo-SecureString $plain -AsPlainText -Force
New-LocalUser kiosktest -Password $secure | Out-Null
Add-LocalGroupMember -SID 'S-1-5-32-545' -Member kiosktest
# Running anything as the user creates its profile.
Start-Process cmd.exe '/c exit' -Credential (New-Object pscredential 'kiosktest', $secure) -LoadUserProfile -WorkingDirectory C:\ -Wait
$sid = (Get-LocalUser kiosktest).SID.Value
for ($i = 0; $i -lt 30 -and (Test-Path "Registry::HKEY_USERS\$sid"); $i++) { Start-Sleep 1 }
$home1 = (Get-CimInstance Win32_UserProfile -Filter "SID='$sid'").LocalPath

function Read-Settings {
    reg.exe load HKU\KioskCheck "$home1\NTUSER.DAT" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not load the test user settings' }
    $w = reg.exe query 'HKU\KioskCheck\Software\Microsoft\Windows NT\CurrentVersion\Winlogon' | Out-String
    $s = reg.exe query 'HKU\KioskCheck\Software\Microsoft\Windows\CurrentVersion\Policies' /s | Out-String
    reg.exe unload HKU\KioskCheck | Out-Null
    $global:LASTEXITCODE = 0
    "$w $s"
}

& "$dir\setup-kiosk.ps1" -User kiosktest -Exe "$dir\Kiosk.exe"
$s = Read-Settings
Check 'kiosk replaces the desktop' ($s -match 'Kiosk\.exe" --kiosk')
Check 'task manager disabled' ($s -match 'DisableTaskMgr')

& "$dir\rescue.ps1" -Action Desktop
$s = Read-Settings
Check 'desktop restored' ($s -notmatch 'Kiosk\.exe')
Check 'task manager restored' ($s -notmatch 'DisableTaskMgr')

# Data left by the earlier start check, plus a copy for the kiosk user.
$mine = "$env:LOCALAPPDATA\Kiosk"
Check 'data exists' (Test-Path "$mine\kiosk.db")
Copy-Item $mine "$home1\AppData\Local\Kiosk" -Recurse
& "$dir\rescue.ps1" -Action Password -NewPassword 'newpass123'
$short = $false
try { & "$dir\rescue.ps1" -Action Password -NewPassword 'abc' } catch { $short = $_.Exception.Message -match 'too short' }
Check 'short password refused' $short

& "$dir\setup-kiosk.ps1" -User kiosktest -Exe "$dir\Kiosk.exe"
& "$dir\rescue.ps1" -Action Remove -Force
$s = Read-Settings
Check 'removal restores the desktop' ($s -notmatch 'Kiosk\.exe|DisableTaskMgr|NoWinKeys')
Check 'my data deleted' (-not (Test-Path $mine))
Check 'kiosk user data deleted' (-not (Test-Path "$home1\AppData\Local\Kiosk"))
for ($i = 0; $i -lt 20 -and (Test-Path $dir); $i++) { Start-Sleep 1 } # the uninstaller deletes itself last
Check 'not listed in Windows apps' (-not (Test-Path $entry))
Check 'program folder deleted' (-not (Test-Path $dir))
exit 0
