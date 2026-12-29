<#
Sets which web sites Chrome and Edge may open for the locked kiosk users. An empty list opens all sites.
  .\web-policy.ps1 -Sites "gov.il,example.co.il"
#>
#Requires -RunAsAdministrator
param([string]$Sites = '')
$ErrorActionPreference = 'Stop'
$list = @($Sites -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
foreach ($s in $list) { if ($s -notmatch '^[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+$') { throw "Not a site name: $s" } }

$users = Get-Item 'HKLM:\SOFTWARE\Kiosk\Users' -ErrorAction SilentlyContinue
if (-not $users -or -not $users.Property) { Write-Host 'There is no locked kiosk user.'; exit 5 }

foreach ($sid in $users.Property) {
    $hive = $sid
    $loaded = $false
    if (-not (Test-Path "Registry::HKEY_USERS\$sid")) {
        $folder = (Get-CimInstance Win32_UserProfile -Filter "SID='$sid'").LocalPath
        if (-not $folder) { continue } # the user was deleted
        reg.exe load 'HKU\KioskSites' (Join-Path $folder 'NTUSER.DAT') | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Could not load the settings of $sid" }
        ($hive, $loaded) = ('KioskSites', $true)
    }
    try {
        foreach ($browser in 'Google\Chrome', 'Microsoft\Edge') {
            $root = "Registry::HKEY_USERS\$hive\Software\Policies\$browser"
            foreach ($name in 'URLBlocklist', 'URLAllowlist') {
                if (Test-Path "$root\$name") { Remove-Item "$root\$name" -Recurse }
            }
            if (-not $list) { continue }
            New-Item "$root\URLBlocklist" -Force | Out-Null
            New-ItemProperty "$root\URLBlocklist" -Name '1' -Value '*' | Out-Null
            New-Item "$root\URLAllowlist" -Force | Out-Null
            for ($i = 0; $i -lt $list.Count; $i++) { New-ItemProperty "$root\URLAllowlist" -Name "$($i + 1)" -Value $list[$i] | Out-Null }
        }
    }
    finally {
        if ($loaded) {
            [gc]::Collect(); [gc]::WaitForPendingFinalizers()
            reg.exe unload 'HKU\KioskSites' | Out-Null
            if ($LASTEXITCODE -ne 0) { Write-Warning 'Restart the computer to finish.' }
        }
    }
}
Write-Host 'Done.'
exit 0
