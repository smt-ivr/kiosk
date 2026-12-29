# Runs on a disposable build machine only.
$ErrorActionPreference = 'Stop'
if (-not $env:CI) { throw 'Run this only on a build machine.' }
function Check($what, $ok) { if (-not $ok) { throw "FAILED: $what" }; Write-Host "ok: $what" }
$api = Add-Type -Name P -Namespace T -PassThru -MemberDefinition '[DllImport("userenv", CharSet = CharSet.Unicode)] public static extern int CreateProfile(string sid, string user, System.Text.StringBuilder path, uint size);'
function New-TestUser($name) {
    $u = New-LocalUser $name -NoPassword
    $b = New-Object Text.StringBuilder 260
    if ($api::CreateProfile($u.SID.Value, $name, $b, 260) -ne 0) { throw 'profile' }
    $b.ToString()
}
function Run { powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\delete-user.ps1 -User kiosk -Force; if ($LASTEXITCODE) { throw 'script failed' } }

$other = New-TestUser 'kiosk2'
$old = New-TestUser 'kiosk'
Remove-LocalUser kiosk            # deleted by hand: its folder stays
$new = New-TestUser 'kiosk'       # gets a folder with another name
Write-Host "$old | $new"
Check 'leftover reproduced' ((Test-Path $old) -and (Test-Path $new) -and $old -ne $new)
# A file nobody may touch, and a link to a folder that must survive.
Set-Content "$new\locked.txt" x; icacls "$new\locked.txt" /inheritance:r /deny '*S-1-1-0:(F)' | Out-Null
New-Item -ItemType Directory C:\Precious | Out-Null; Set-Content C:\Precious\a.txt x
cmd /c mklink /j "$new\link" C:\Precious | Out-Null
Run
Check 'account deleted' (-not (Get-LocalUser kiosk -ErrorAction SilentlyContinue))
Check 'folders deleted' (-not (Test-Path $old) -and -not (Test-Path $new))
Check 'no registration left' (-not (Get-CimInstance Win32_UserProfile | Where-Object { $_.LocalPath -in $old, $new }))
Check 'linked folder untouched' (Test-Path C:\Precious\a.txt)
Check 'similar user untouched' ((Get-LocalUser kiosk2) -and (Test-Path $other))
Run
exit 0
