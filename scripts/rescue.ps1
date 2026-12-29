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
    Write-Host 'This deletes the kiosk, all customers, balances, coupons and reports,`nand Windows users that the kiosk created, with every file in them. It cannot be undone.'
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

# Only the copy next to this script is closed.
$running = @(if ($Action -ne 'Desktop') { Get-Process Kiosk -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } })
$desktops = @(Get-Process explorer -ErrorAction SilentlyContinue | ForEach-Object { $_.SessionId })
$empty = @($running | ForEach-Object { $_.SessionId } | Where-Object { $desktops -notcontains $_ } | Select-Object -Unique)
$running | Stop-Process -Force
Start-Sleep 1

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

# A kiosk user has no desktop behind the kiosk, so after closing it only an empty screen is left.
# Those users are signed out, after a delay that lets this script and the uninstaller finish.
function Exit-EmptySessions {
    foreach ($id in $empty) {
        $code = "Start-Sleep 10; (Add-Type -Name W -Namespace K -PassThru -MemberDefinition '[DllImport(""wtsapi32"")] public static extern bool WTSLogoffSession(IntPtr s, int id, bool wait);')::WTSLogoffSession([IntPtr]::Zero, $id, `$false)"
        $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($code))
        Start-Process powershell.exe "-NoProfile -EncodedCommand $encoded" -WindowStyle Hidden -WorkingDirectory $env:SystemRoot
    }
}

$problems = 0
switch ($Action) {
    'Desktop' {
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
        foreach ($name in 'Kiosk.exe', 'setup-kiosk.cmd', 'setup-kiosk.ps1', 'rescue.cmd', 'rescue.ps1') {
            $path = Join-Path $PSScriptRoot $name
            if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
        }
        Set-Location $env:SystemRoot
        if (-not (Get-ChildItem -LiteralPath $PSScriptRoot -Force)) { Remove-Item -LiteralPath $PSScriptRoot }
        if ($problems) { throw 'Some files are left. See the warnings above.' }
        Write-Host 'Done. The kiosk was removed.'
    }
}
Exit-EmptySessions
