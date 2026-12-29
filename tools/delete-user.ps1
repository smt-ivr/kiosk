<#
Deletes a Windows user completely: the account, its registration in Windows and every file in its folder.
Also cleans up folders left by a user of the same name that was deleted earlier.
Run as administrator from another account:  .\delete-user.ps1 -User kiosk
#>
#Requires -RunAsAdministrator
param([string]$User = 'kiosk', [switch]$Force)
$ErrorActionPreference = 'Stop'

if ($User -notmatch '^[A-Za-z0-9_-]{1,20}$') { throw 'Invalid user name.' }
if ($User -eq $env:USERNAME) { throw 'This is the user you are signed in with. Sign in with another one.' }
$account = Get-LocalUser -Name $User -ErrorAction SilentlyContinue
if ($account -and $account.SID.Value -match '-(500|501|503|504)$') { throw 'This is a built-in Windows account.' }

# Folders are named kiosk, or kiosk.SOMETHING when Windows found an older one in the way.
$users = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList').ProfilesDirectory
$pattern = '^' + [regex]::Escape($User) + '(\..+)?$'
function Test-AccountExists($sid) {
    try { [void](New-Object Security.Principal.SecurityIdentifier $sid).Translate([Security.Principal.NTAccount]); $true } catch { $false }
}
$all = @(Get-CimInstance Win32_UserProfile | Where-Object { -not $_.Special -and $_.LocalPath })
$profiles = @($all | Where-Object {
    ($account -and $_.SID -eq $account.SID.Value) -or
    ((Split-Path $_.LocalPath -Leaf) -match $pattern -and -not (Test-AccountExists $_.SID))
})
$keep = @($all | Where-Object { $profiles.SID -notcontains $_.SID } | ForEach-Object { $_.LocalPath })
$folders = @(@($profiles | ForEach-Object { $_.LocalPath }) +
    @(Get-ChildItem -LiteralPath $users -Directory -Force | Where-Object { $_.Name -match $pattern } | ForEach-Object { $_.FullName }) |
    Where-Object { $keep -notcontains $_ -and (Split-Path $_ -Parent) -eq $users -and (Test-Path -LiteralPath $_) } | Select-Object -Unique)

if (-not $account -and -not $profiles -and -not $folders) { Write-Host "Nothing is left of $User."; return }
if ($profiles | Where-Object { Test-Path "Registry::HKEY_USERS\$($_.SID)" }) {
    throw "$User is still signed in. Restart the computer, do not sign in as $User, and run this again."
}

Write-Host 'This will be deleted and cannot be restored:'
if ($account) { Write-Host "  Windows user: $User" }
$folders | ForEach-Object { Write-Host "  Folder and all its files: $_" }
if (-not $Force -and (Read-Host 'Type DELETE to continue') -cne 'DELETE') { throw 'Nothing was changed.' }

if ($account) { Remove-LocalUser -SID $account.SID }
foreach ($p in $profiles) { try { $p | Remove-CimInstance } catch { } } # what it leaves is handled below
foreach ($folder in $folders) {
    if (-not (Test-Path -LiteralPath $folder)) { continue }
    # rd removes links without touching what they point to.
    cmd.exe /c rd /s /q "`"$folder`"" 2>&1 | Out-Null
    if (Test-Path -LiteralPath $folder) {
        icacls.exe $folder /setowner '*S-1-5-32-544' /t /c /q /l 2>&1 | Out-Null
        icacls.exe $folder /reset /t /c /q /l 2>&1 | Out-Null
        icacls.exe $folder /grant '*S-1-5-32-544:(OI)(CI)F' /c /q /l 2>&1 | Out-Null
        cmd.exe /c rd /s /q "`"$folder`"" 2>&1 | Out-Null
    }
}
foreach ($p in $profiles) {
    $key = "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$($p.SID)"
    if (Test-Path $key) { Remove-Item $key -Recurse }
}

$left = @($folders | Where-Object { Test-Path -LiteralPath $_ })
if ($left) { throw "Files in use are left in: $($left -join ', '). Restart the computer and run this again." }
Write-Host "Done. Nothing is left of $User."
