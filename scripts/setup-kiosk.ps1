<#
Turns a dedicated Windows user into a kiosk user: Kiosk.exe replaces the desktop for that user only.
Run as administrator from another account. The kiosk user must be a standard user who has
signed in at least once and is now signed out.

  .\setup-kiosk.ps1 -User kiosk -Exe "C:\Kiosk\Kiosk.exe"
  .\setup-kiosk.ps1 -User kiosk -Remove
#>
#Requires -RunAsAdministrator
param(
    [Parameter(Mandatory)][string]$User,
    [string]$Exe = "C:\Kiosk\Kiosk.exe",
    [switch]$Remove
)
$ErrorActionPreference = 'Stop'

if ($User -eq $env:USERNAME) { throw "Choose a different user from the one running this script." }
$sid = (Get-LocalUser -Name $User).SID.Value
$admins = Get-LocalGroupMember -SID 'S-1-5-32-544' | ForEach-Object { $_.SID.Value }
if ($admins -contains $sid) { throw "$User is an administrator. Use a standard user." }
if (-not $Remove -and -not (Test-Path -LiteralPath $Exe -PathType Leaf)) { throw "File not found: $Exe" }

$userProfile = (Get-CimInstance Win32_UserProfile -Filter "SID='$sid'").LocalPath
if (-not $userProfile) { throw "$User has never signed in. Sign in once, sign out, and run again." }
if (Test-Path "Registry::HKEY_USERS\$sid") { throw "$User is signed in. Sign out first." }

$hive = 'HKU\KioskSetup'
reg.exe load $hive (Join-Path $userProfile 'NTUSER.DAT') | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not load the settings of $User." }
try {
    $root = 'Registry::HKEY_USERS\KioskSetup\Software\Microsoft\Windows'
    $winlogon = "$root NT\CurrentVersion\Winlogon"
    $policies = @{
        "$root\CurrentVersion\Policies\System"   = 'DisableTaskMgr', 'DisableLockWorkstation', 'DisableChangePassword', 'DisableRegistryTools'
        "$root\CurrentVersion\Policies\Explorer" = 'NoWinKeys', 'NoRun'
    }
    if ($Remove) {
        Remove-ItemProperty -Path $winlogon -Name Shell -ErrorAction SilentlyContinue
        foreach ($key in $policies.Keys) {
            foreach ($name in $policies[$key]) { Remove-ItemProperty -Path $key -Name $name -ErrorAction SilentlyContinue }
        }
        Write-Host "Done. $User gets the regular desktop back."
    }
    else {
        if (-not (Test-Path $winlogon)) { New-Item -Path $winlogon -Force | Out-Null }
        Set-ItemProperty -Path $winlogon -Name Shell -Value "`"$Exe`""
        foreach ($key in $policies.Keys) {
            if (-not (Test-Path $key)) { New-Item -Path $key -Force | Out-Null }
            foreach ($name in $policies[$key]) { Set-ItemProperty -Path $key -Name $name -Value 1 -Type DWord }
        }
        Write-Host "Done. The next time $User signs in, only the kiosk opens."
    }
}
finally {
    [gc]::Collect(); [gc]::WaitForPendingFinalizers()
    reg.exe unload $hive | Out-Null
    if ($LASTEXITCODE -ne 0) { Write-Warning "Settings are still loaded. Restart the computer before signing in as $User." }
}
