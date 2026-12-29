# Used by the installer: closes running copies so that the program file can be replaced.
param([Parameter(Mandatory)][string]$Exe)
$running = @(Get-Process Kiosk -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $Exe })
if (-not $running) { exit 0 }
$desktops = @(Get-Process explorer -ErrorAction SilentlyContinue | ForEach-Object { $_.SessionId })
$here = [Diagnostics.Process]::GetCurrentProcess().SessionId
$running | Stop-Process -Force
$running | Wait-Process -Timeout 15 -ErrorAction SilentlyContinue
# Kiosk users in other sessions have nothing on the screen now, so they are signed out. The installer reopens the kiosk in this session.
$empty = @($running | ForEach-Object { $_.SessionId } | Where-Object { $_ -ne $here -and $desktops -notcontains $_ } | Select-Object -Unique)
if ($empty) {
    $wts = Add-Type -Name Wts -Namespace Kiosk -PassThru -MemberDefinition '[DllImport("wtsapi32")] public static extern bool WTSLogoffSession(System.IntPtr server, int id, bool wait);'
    foreach ($id in $empty) { [void]$wts::WTSLogoffSession([IntPtr]::Zero, $id, $false) }
}
exit 0
