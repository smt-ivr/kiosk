<#
Turns a dedicated Windows user into a kiosk user: Kiosk.exe replaces the desktop for that user only.
Run as administrator from another account. A missing user is created, without a Windows password.
The data moves to a folder shared by the kiosk user and -Owner, who goes on managing from their own account.

  .\setup-kiosk.ps1 -User kiosk
To undo, run rescue.cmd.
#>
#Requires -RunAsAdministrator
param(
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9_-]{1,20}$')][string]$User,
    [string]$Exe,
    [string]$CopyFrom = (Join-Path $env:LOCALAPPDATA 'Kiosk'),
    [ValidatePattern('^S-1-[0-9-]+$')][string]$Owner = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value,
    [switch]$Create
)
$ErrorActionPreference = 'Stop'
# Not a parameter default: Windows PowerShell has no $PSScriptRoot there when started with -File.
if (-not $Exe) { $Exe = Join-Path $PSScriptRoot 'Kiosk.exe' }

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

$shared = Join-Path $env:ProgramData 'Kiosk'
$key = 'HKLM:\SOFTWARE\Kiosk'
$inUse = (Get-ItemProperty -Path $key -Name DataDir -ErrorAction SilentlyContinue).DataDir -eq $shared
if (-not $inUse) {
    # The owner's data; or, when there is none, what was set up inside the kiosk user by an earlier version.
    $source = @($CopyFrom, (Join-Path $userProfile 'AppData\Local\Kiosk')) | Where-Object { Test-Path -LiteralPath (Join-Path $_ 'kiosk.db') } | Select-Object -First 1
    if (-not $source) { throw 'Open the kiosk in your own account first, and set a manager password and apps.' }
    # Any user can create folders there, so one that this script did not register is not trusted.
    if (Test-Path -LiteralPath $shared) { Rename-Item -LiteralPath $shared -NewName ('Kiosk.old-' + [guid]::NewGuid().ToString('N')) }
    New-Item -ItemType Directory -Path $shared | Out-Null
}
# Administrators, Windows, the owner and the kiosk user. Other users have no access.
icacls.exe $shared /inheritance:r /grant '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-18:(OI)(CI)F' "*${Owner}:(OI)(CI)M" "*${sid}:(OI)(CI)M" | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Could not set the permissions of the shared data.' }
if (-not $inUse) {
    Copy-Item -Path (Join-Path $source 'kiosk.db*') -Destination $shared
    if (-not (Test-Path $key)) { New-Item -Path $key | Out-Null }
    Set-ItemProperty -Path $key -Name DataDir -Value $shared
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
