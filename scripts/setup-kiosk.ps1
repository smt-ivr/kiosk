<#
Turns a dedicated Windows user into a kiosk user: Kiosk.exe replaces the desktop for that user only.
Run as administrator from another account. A missing user is created, without a Windows password.
Apps, codes and the manager password are copied from -CopyFrom, unless that user already has its own.

  .\setup-kiosk.ps1 -User kiosk
To undo, run rescue.cmd.
#>
#Requires -RunAsAdministrator
param(
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9_-]{1,20}$')][string]$User,
    [string]$Exe = (Join-Path $PSScriptRoot 'Kiosk.exe'),
    [string]$CopyFrom = (Join-Path $env:LOCALAPPDATA 'Kiosk'),
    [switch]$Create
)
$ErrorActionPreference = 'Stop'

if ($User -eq $env:USERNAME) { throw "Choose a different user from the one running this script." }
if (-not (Test-Path -LiteralPath $Exe -PathType Leaf)) { throw "File not found: $Exe" }

$account = Get-LocalUser -Name $User -ErrorAction SilentlyContinue
if (-not $account) {
    if (-not $Create -and (Read-Host "$User does not exist. Create it? (Y/N)") -ne 'Y') { throw 'Nothing was changed.' }
    # rescue.ps1 recognizes users created here by this description, and removes them with the kiosk.
    $account = New-LocalUser -Name $User -NoPassword -UserMayNotChangePassword -Description 'Created by the Kiosk program'
    Set-LocalUser -Name $User -PasswordNeverExpires $true
    Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $User
}
$sid = $account.SID.Value
$admins = Get-LocalGroupMember -SID 'S-1-5-32-544' | ForEach-Object { $_.SID.Value }
if ($admins -contains $sid) { throw "$User is an administrator. Use a standard user." }
if (Test-Path "Registry::HKEY_USERS\$sid") { throw "$User is signed in. Sign out first." }

$userProfile = (Get-CimInstance Win32_UserProfile -Filter "SID='$sid'").LocalPath
if (-not $userProfile) {
    # Prepares the user's folder now, so that nobody has to sign in once first.
    $api = Add-Type -Name Profile -Namespace KioskSetup -PassThru -MemberDefinition '[DllImport("userenv", CharSet = CharSet.Unicode)] public static extern int CreateProfile(string sid, string user, System.Text.StringBuilder path, uint size);'
    $buffer = New-Object System.Text.StringBuilder 260
    $result = $api::CreateProfile($sid, $User, $buffer, 260)
    if ($result -ne 0) { throw ('Could not prepare the folder of {0} (0x{1:X8}).' -f $User, $result) }
    $userProfile = $buffer.ToString()
}

$data = Join-Path $userProfile 'AppData\Local\Kiosk'
if (-not (Test-Path -LiteralPath (Join-Path $data 'kiosk.db'))) {
    if (-not (Test-Path -LiteralPath (Join-Path $CopyFrom 'kiosk.db'))) {
        throw 'Open the kiosk in your own account first, and set a manager password and apps.'
    }
    New-Item -ItemType Directory -Path $data -Force | Out-Null
    Copy-Item -Path (Join-Path $CopyFrom 'kiosk.db*') -Destination $data
}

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
    if (-not (Test-Path $winlogon)) { New-Item -Path $winlogon -Force | Out-Null }
    Set-ItemProperty -Path $winlogon -Name Shell -Value "`"$Exe`" --kiosk"
    foreach ($key in $policies.Keys) {
        if (-not (Test-Path $key)) { New-Item -Path $key -Force | Out-Null }
        foreach ($name in $policies[$key]) { Set-ItemProperty -Path $key -Name $name -Value 1 -Type DWord }
    }
    Write-Host "Done. The next time $User signs in, only the kiosk opens."
}
finally {
    [gc]::Collect(); [gc]::WaitForPendingFinalizers()
    reg.exe unload $hive | Out-Null
    if ($LASTEXITCODE -ne 0) { Write-Warning "Settings are still loaded. Restart the computer before signing in as $User." }
}
