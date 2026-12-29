<#
Gets you out of the kiosk, or removes it completely. Open rescue.cmd from an administrator account.
Without -Action it shows a menu.
  Desktop   give the regular desktop back to kiosk users; data is kept
  Password  set a new kiosk manager password
  Remove    delete the program, its data and its Windows settings, for all users
#>
#Requires -RunAsAdministrator
param(
    [ValidateSet('Desktop', 'Password', 'Remove')][string]$Action,
    [string]$NewPassword,
    [switch]$Force,
    [switch]$FromUninstaller
)
$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'Kiosk.exe'

if (-not $Action) {
    Write-Host "1 - Give the regular desktop back (data is kept)"
    Write-Host "2 - Set a new manager password"
    Write-Host "3 - Remove everything"
    $Action = switch (Read-Host 'Choose 1, 2 or 3') { '1' { 'Desktop' } '2' { 'Password' } '3' { 'Remove' } default { throw 'Nothing was changed.' } }
}
if ($Action -eq 'Remove' -and -not $Force) {
    Write-Host 'This deletes the kiosk, all customers, balances, coupons and reports,' -NoNewline
    Write-Host ' and Windows users that the kiosk created, with every file in them. It cannot be undone.'
    if ((Read-Host 'Type DELETE to continue') -cne 'DELETE') { throw 'Nothing was changed.' }
}

# An installed copy is removed by its own uninstaller, which calls this script again.
$uninstaller = Join-Path $PSScriptRoot 'unins000.exe'
if ($Action -eq 'Remove' -and -not $FromUninstaller -and (Test-Path -LiteralPath $uninstaller)) {
    Set-Location $env:SystemRoot
    $p = Start-Process $uninstaller '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -PassThru -Wait
    if ($p.ExitCode -ne 0) { throw 'The kiosk was not removed. Restart the computer and try again.' }
    Write-Host 'Done. The kiosk was removed.'
    return
}

# Only the copy next to this script is closed. A locked user is signed out with it, because otherwise only an empty screen
# or a free desktop is left. Session 0 is Windows itself, where the background service runs.
$service = 'Kiosk Service'
$here = [Diagnostics.Process]::GetCurrentProcess().SessionId
$leave = @()
if ($Action -ne 'Desktop') {
    Get-ScheduledTask -TaskName $service -ErrorAction SilentlyContinue | Disable-ScheduledTask | Out-Null
    $running = @(Get-CimInstance Win32_Process -Filter "Name='Kiosk.exe'" | Where-Object { $_.ExecutablePath -eq $exe })
    $desktops = @(Get-Process explorer -ErrorAction SilentlyContinue | ForEach-Object { $_.SessionId })
    $leave = @($running | Where-Object { $_.SessionId -ne 0 -and ($_.CommandLine -match '--client' -or $desktops -notcontains $_.SessionId) } |
        ForEach-Object { [int]$_.SessionId } | Select-Object -Unique)
    $running | Sort-Object { $_.CommandLine -notmatch '--guard' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    $others = @($leave | Where-Object { $_ -ne $here })
    if ($others) {
        $wts = Add-Type -Name Wts -Namespace KioskRescue -PassThru -MemberDefinition '[DllImport("wtsapi32")] public static extern bool WTSLogoffSession(System.IntPtr server, int id, bool wait);'
        foreach ($id in $others) { [void]$wts::WTSLogoffSession([IntPtr]::Zero, $id, $true) }
        Start-Sleep 3 # Windows closes the user's settings file a moment later
    }
    Start-Sleep 1
}

$profiles = Get-CimInstance Win32_UserProfile | Where-Object { -not $_.Special -and $_.LocalPath -and (Test-Path -LiteralPath $_.LocalPath) }

function Restore-Desktop($userProfile) {
    $sid = $userProfile.SID
    $loaded = $false
    if (-not (Test-Path "Registry::HKEY_USERS\$sid")) {
        $file = Join-Path $userProfile.LocalPath 'NTUSER.DAT'
        if (-not (Test-Path -LiteralPath $file)) { return }
        reg.exe load 'HKU\KioskRescue' $file | Out-Null
        if ($LASTEXITCODE -ne 0) { Write-Warning "Could not check $($userProfile.LocalPath)"; $script:problems++; return }
        $loaded = $true
        $sid = 'KioskRescue'
    }
    try {
        $root = "Registry::HKEY_USERS\$sid\Software\Microsoft\Windows"
        $winlogon = "$root NT\CurrentVersion\Winlogon"
        $shell = (Get-ItemProperty -Path $winlogon -Name Shell -ErrorAction SilentlyContinue).Shell
        if ($shell -notlike '*Kiosk.exe*') { return } # not ours: leave it alone
        # The same names that setup-kiosk.ps1 sets.
        foreach ($name in 'DisableTaskMgr', 'DisableLockWorkstation', 'DisableChangePassword', 'DisableRegistryTools') {
            Remove-ItemProperty -Path "$root\CurrentVersion\Policies\System" -Name $name -ErrorAction SilentlyContinue
        }
        foreach ($name in 'NoWinKeys', 'NoRun') {
            Remove-ItemProperty -Path "$root\CurrentVersion\Policies\Explorer" -Name $name -ErrorAction SilentlyContinue
        }
        # And the site lists of web-policy.ps1.
        foreach ($browser in 'Google\Chrome', 'Microsoft\Edge') {
            foreach ($name in 'URLBlocklist', 'URLAllowlist') {
                $list = "Registry::HKEY_USERS\$sid\Software\Policies\$browser\$name"
                if (Test-Path $list) { Remove-Item $list -Recurse }
            }
        }
        Remove-ItemProperty -Path $winlogon -Name Shell
        Write-Host "Regular desktop restored: $($userProfile.LocalPath)"
    }
    finally {
        if ($loaded) {
            [gc]::Collect(); [gc]::WaitForPendingFinalizers()
            reg.exe unload 'HKU\KioskRescue' | Out-Null
            if ($LASTEXITCODE -ne 0) { Write-Warning 'Restart the computer to finish.' }
        }
    }
}

# When this runs inside the locked user itself, that user is signed out after a delay that lets this script and the uninstaller finish.
function Exit-ThisSession {
    if ($leave -notcontains $here) { return }
    $code = "Start-Sleep 10; (Add-Type -Name W -Namespace K -PassThru -MemberDefinition '[DllImport(""wtsapi32"")] public static extern bool WTSLogoffSession(IntPtr s, int id, bool wait);')::WTSLogoffSession([IntPtr]::Zero, $here, `$false)"
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($code))
    Start-Process powershell.exe "-NoProfile -EncodedCommand $encoded" -WindowStyle Hidden -WorkingDirectory $env:SystemRoot
}

# The service stops watching first, so that it does not sign out a user who has the regular desktop again.
function Remove-Watch { if (Test-Path 'HKLM:\SOFTWARE\Kiosk\Users') { Remove-Item 'HKLM:\SOFTWARE\Kiosk\Users' -Recurse } }

# Also undoes a lock in the owner's own account that was interrupted.
$lockScript = Join-Path $PSScriptRoot 'lock-here.ps1'
if (Test-Path -LiteralPath $lockScript) { & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $lockScript -Restore }

$problems = 0
try {
    switch ($Action) {
        'Desktop' {
            Remove-Watch
            $profiles | ForEach-Object { Restore-Desktop $_ }
            if ($problems) { throw 'Some users could not be checked. See the warnings above.' }
            Write-Host 'Done. If the kiosk user is signed in, sign out and in again.'
        }
        'Password' {
            $databases = @(@($profiles | ForEach-Object { Join-Path $_.LocalPath 'AppData\Local\Kiosk\kiosk.db' }) + (Join-Path $env:ProgramData 'Kiosk\kiosk.db') | Where-Object { Test-Path -LiteralPath $_ })
            if (-not $databases) { throw 'No kiosk data was found.' }
            if (-not $NewPassword) {
                $secure = Read-Host 'New manager password (at least 6 characters)' -AsSecureString
                $NewPassword = (New-Object System.Net.NetworkCredential('', $secure)).Password
            }
            foreach ($db in $databases) {
                $start = New-Object System.Diagnostics.ProcessStartInfo $exe, "--set-password `"$db`""
                $start.UseShellExecute = $false
                $start.RedirectStandardInput = $true
                $p = [System.Diagnostics.Process]::Start($start)
                $p.StandardInput.WriteLine([Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($NewPassword)))
                $p.StandardInput.Close()
                $p.WaitForExit()
                if ($p.ExitCode -eq 4) { throw 'The password is too short.' }
                if ($p.ExitCode -ne 0) { throw "Could not change the password in $db" }
                Write-Host "Password changed: $db"
            }
        }
        'Remove' {
            # Desktops first: if one fails, the program stays so that nobody is left without either.
            $profiles | ForEach-Object { Restore-Desktop $_ }
            if ($problems) { throw 'Nothing was deleted, because some users could not be checked. Restart the computer and try again.' }
            Remove-Watch
            Get-ScheduledTask -TaskName $service -ErrorAction SilentlyContinue | Unregister-ScheduledTask -Confirm:$false
            foreach ($p in $profiles) {
                foreach ($folder in 'AppData\Local\Kiosk', 'AppData\Local\Temp\.net\Kiosk') {
                    $path = Join-Path $p.LocalPath $folder
                    if (-not (Test-Path -LiteralPath $path)) { continue }
                    cmd.exe /c rd /s /q "`"$path`"" # rd does not follow links out of the folder
                    if (Test-Path -LiteralPath $path) { Write-Warning "Could not delete $path"; $problems++ }
                }
            }
            if (Test-Path 'HKLM:\SOFTWARE\Kiosk') {
                $path = Join-Path $env:ProgramData 'Kiosk'
                cmd.exe /c rd /s /q "`"$path`""
                if (Test-Path -LiteralPath $path) { Write-Warning "Could not delete $path"; $problems++ }
                else { Remove-Item 'HKLM:\SOFTWARE\Kiosk' -Recurse }
            }
            foreach ($u in Get-LocalUser | Where-Object { $_.Description -eq 'Created by the Kiosk program' }) {
                $sid = $u.SID.Value
                if (Test-Path "Registry::HKEY_USERS\$sid") {
                    Write-Warning "The Windows user $($u.Name) is signed in, so it was kept. You can delete it in Windows settings."
                    continue
                }
                Get-CimInstance Win32_UserProfile -Filter "SID='$sid'" | Remove-CimInstance
                Remove-LocalUser -SID $u.SID
            }
            # Named files only, in case the folder also holds something of yours.
            foreach ($name in 'Kiosk.exe', 'setup-kiosk.cmd', 'setup-kiosk.ps1', 'rescue.cmd', 'rescue.ps1', 'web-policy.ps1', 'lock-here.ps1',
                'av_libglesv2.dll', 'e_sqlite3.dll', 'libHarfBuzzSharp.dll', 'libSkiaSharp.dll') {
                $path = Join-Path $PSScriptRoot $name
                if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
            }
            Set-Location $env:SystemRoot
            if (-not (Get-ChildItem -LiteralPath $PSScriptRoot -Force)) { Remove-Item -LiteralPath $PSScriptRoot }
            if ($problems) { throw 'Some files are left. See the warnings above.' }
            Write-Host 'Done. The kiosk was removed.'
        }
    }
}
finally {
    # Still there unless everything was removed.
    if ($Action -ne 'Desktop') { Get-ScheduledTask -TaskName $service -ErrorAction SilentlyContinue | Enable-ScheduledTask | Start-ScheduledTask }
}
Exit-ThisSession
