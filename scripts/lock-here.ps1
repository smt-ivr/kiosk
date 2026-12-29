<#
Protects the locked kiosk screen in the owner's own Windows account. The program starts it when "lock this computer now" is chosen.
While the screen is locked:
  - Task Manager is turned off for this user
  - Windows asks for the account's password, and not only for a click, before anything runs as administrator
Closing the kiosk with the manager password restores both. So does the next sign-in, after a restart or a power failure.
  -Restore   only restores
#>
#Requires -RunAsAdministrator
param(
    [ValidatePattern('^S-1-[0-9-]+$')][string]$Sid,
    [switch]$Restore,
    [string]$Exe
)
$ErrorActionPreference = 'Stop'
if (-not $Exe) { $Exe = Join-Path $PSScriptRoot 'Kiosk.exe' }
$saved = 'HKLM:\SOFTWARE\Kiosk\Here'
$task = 'Kiosk Restore'
$machine = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'

function Get-Changes($sid) {
    @(
        @{ Id = 'TaskManager'; Path = "Registry::HKEY_USERS\$sid\Software\Microsoft\Windows\CurrentVersion\Policies\System"; Name = 'DisableTaskMgr'; Value = 1 }
        @{ Id = 'Consent'; Path = $machine; Name = 'ConsentPromptBehaviorAdmin'; Value = 1 }
        @{ Id = 'Secure'; Path = $machine; Name = 'PromptOnSecureDesktop'; Value = 1 }
    )
}

function Restore-Windows {
    if (Test-Path $saved) {
        $old = Get-ItemProperty $saved
        foreach ($c in Get-Changes $old.Sid) {
            if (-not (Test-Path $c.Path)) { continue }
            # An empty text means that there was no value before.
            if ("$($old.($c.Id))" -eq '') { Remove-ItemProperty -Path $c.Path -Name $c.Name -ErrorAction SilentlyContinue }
            else { Set-ItemProperty -Path $c.Path -Name $c.Name -Value ([int]$old.($c.Id)) -Type DWord }
        }
        Remove-Item $saved -Recurse
        $parent = Get-Item 'HKLM:\SOFTWARE\Kiosk'
        if (-not $parent.Property -and -not $parent.SubKeyCount) { Remove-Item 'HKLM:\SOFTWARE\Kiosk' }
    }
    Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue | Unregister-ScheduledTask -Confirm:$false
}

if ($Restore) { Restore-Windows; exit 0 }
if (-not $Sid) { throw 'Sid is missing' }
$session = [Diagnostics.Process]::GetCurrentProcess().SessionId
Restore-Windows # what an interrupted lock left

try {
    # First the way back, then the changes.
    $name = (New-Object Security.Principal.SecurityIdentifier $Sid).Translate([Security.Principal.NTAccount]).Value
    $argument = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Restore"
    $action = New-ScheduledTaskAction -Execute "$PSHOME\powershell.exe" -Argument $argument
    $principal = New-ScheduledTaskPrincipal -UserId 'S-1-5-18' -LogonType ServiceAccount -RunLevel Highest
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
    Register-ScheduledTask -TaskName $task -Action $action -Trigger (New-ScheduledTaskTrigger -AtLogOn -User $name) -Principal $principal -Settings $settings -Force | Out-Null
    if (-not (Test-Path $saved)) { New-Item $saved -Force | Out-Null }
    Set-ItemProperty $saved -Name Sid -Value $Sid
    foreach ($c in Get-Changes $Sid) {
        Set-ItemProperty $saved -Name $c.Id -Value "$((Get-ItemProperty -Path $c.Path -Name $c.Name -ErrorAction SilentlyContinue).($c.Name))"
    }
    foreach ($c in Get-Changes $Sid) {
        if (-not (Test-Path $c.Path)) { New-Item $c.Path -Force | Out-Null }
        Set-ItemProperty -Path $c.Path -Name $c.Name -Value $c.Value -Type DWord
    }
    Set-ItemProperty $saved -Name Ready -Value 1 # the program now locks the screen
}
catch { Restore-Windows; throw }

function Find-Screen {
    for ($i = 0; $i -lt 60; $i++) {
        $p = Get-CimInstance Win32_Process -Filter "Name='Kiosk.exe'" | Where-Object {
            $_.ExecutablePath -eq $Exe -and $_.SessionId -eq $session -and $_.CommandLine -match '--(kiosk|room)' -and $_.CommandLine -notmatch '--(guard|client)' } | Select-Object -First 1
        if ($p) {
            $found = Get-Process -Id $p.ProcessId -ErrorAction SilentlyContinue
            if ($found) { [void]$found.Handle; return $found } # the handle keeps the exit code available
        }
        Start-Sleep -Milliseconds 500
    }
}

$user32 = Add-Type -Name Here -Namespace KioskLock -PassThru -MemberDefinition '[DllImport("user32")] public static extern bool LockWorkStation();'
$locked = $false
while ($true) {
    $screen = Find-Screen
    if (-not $screen) {
        Restore-Windows
        # It was closed by force and did not come back: nobody stays with a free computer.
        if ($locked) { shutdown.exe /l /f }
        exit 1
    }
    $locked = $true
    $screen.WaitForExit()
    if ($screen.ExitCode -eq 0) { Restore-Windows; exit 0 } # closed with the manager password
    [void]$user32::LockWorkStation()
}
