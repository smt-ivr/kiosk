<#
Closes Task Manager while the owner's own Windows account is locked. The program starts it when "lock this computer now" is
chosen. It needs an administrator, because Windows runs Task Manager as one in such an account. It changes no Windows
setting, and ends together with the locked screen.
  -Restore   only undoes what versions 0.6.0 and 0.6.1 changed in Windows
#>
#Requires -RunAsAdministrator
param([switch]$Restore, [string]$Exe)
$ErrorActionPreference = 'Stop'
if (-not $Exe) { $Exe = Join-Path $PSScriptRoot 'Kiosk.exe' }

# Versions 0.6.0 and 0.6.1 turned off Task Manager and changed the administrator prompt. An empty text means that there was no value before.
$old = 'HKLM:\SOFTWARE\Kiosk\Here'
if (Test-Path $old) {
    $was = Get-ItemProperty $old
    $machine = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'
    foreach ($c in @(
        @("Registry::HKEY_USERS\$($was.Sid)\Software\Microsoft\Windows\CurrentVersion\Policies\System", 'DisableTaskMgr', $was.TaskManager),
        @($machine, 'ConsentPromptBehaviorAdmin', $was.Consent),
        @($machine, 'PromptOnSecureDesktop', $was.Secure))) {
        if (-not (Test-Path $c[0])) { continue }
        if ("$($c[2])" -eq '') { Remove-ItemProperty -Path $c[0] -Name $c[1] -ErrorAction SilentlyContinue }
        else { Set-ItemProperty -Path $c[0] -Name $c[1] -Value ([int]$c[2]) -Type DWord }
    }
    Remove-Item $old -Recurse
    $parent = Get-Item 'HKLM:\SOFTWARE\Kiosk'
    if (-not $parent.Property -and -not $parent.SubKeyCount) { Remove-Item 'HKLM:\SOFTWARE\Kiosk' }
}
Get-ScheduledTask -TaskName 'Kiosk Restore' -ErrorAction SilentlyContinue | Unregister-ScheduledTask -Confirm:$false
if ($Restore) { exit 0 }

$session = [Diagnostics.Process]::GetCurrentProcess().SessionId
function Find-Screen {
    Get-CimInstance Win32_Process -Filter "Name='Kiosk.exe'" | Where-Object {
        $_.ExecutablePath -eq $Exe -and $_.SessionId -eq $session -and $_.CommandLine -match '--(kiosk|room)' -and $_.CommandLine -notmatch '--client' } |
        Select-Object -First 1 | ForEach-Object { Get-Process -Id $_.ProcessId -ErrorAction SilentlyContinue }
}

# The program reads here how many times Task Manager was closed. A volatile key is gone after a restart.
$name = 'SOFTWARE\KioskWatch'
$key = [Microsoft.Win32.Registry]::LocalMachine.CreateSubKey($name, [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree, [Microsoft.Win32.RegistryOptions]::Volatile)
try {
    $closed = 0
    $key.SetValue('Closed', 0)
    $screen = $null
    $waited = [Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        if (-not $screen) {
            $screen = Find-Screen
            if ($screen) { [void]$screen.Handle } # keeps the exit code available
            elseif ($waited.Elapsed.TotalSeconds -gt 30) { break }
        }
        elseif ($screen.HasExited) {
            if ($screen.ExitCode -ne 2) { break }
            $screen = $null # an error in the program, which starts again by itself
            $waited.Restart()
        }
        foreach ($p in @(Get-Process Taskmgr -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $session })) {
            try { $p.Kill(); [void]$p.WaitForExit(2000); $closed++; $key.SetValue('Closed', $closed) } catch { }
        }
        Start-Sleep -Milliseconds 200
    }
}
finally {
    $key.Close()
    [Microsoft.Win32.Registry]::LocalMachine.DeleteSubKey($name, $false)
}
