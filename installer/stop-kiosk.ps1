# Used by the installer: closes running copies so that the program files can be replaced. The installer enables the service again at its end.
param([Parameter(Mandatory)][string]$Exe)
Get-ScheduledTask -TaskName 'Kiosk Service' -ErrorAction SilentlyContinue | Disable-ScheduledTask | Out-Null
$running = @(Get-CimInstance Win32_Process -Filter "Name='Kiosk.exe'" | Where-Object { $_.ExecutablePath -eq $Exe })
if (-not $running) { exit 0 }
$desktops = @(Get-Process explorer -ErrorAction SilentlyContinue | ForEach-Object { $_.SessionId })
$here = [Diagnostics.Process]::GetCurrentProcess().SessionId
$ids = @($running | Sort-Object { $_.CommandLine -notmatch '--guard' } | ForEach-Object { [int]$_.ProcessId })
Stop-Process -Id $ids -Force -ErrorAction SilentlyContinue
Wait-Process -Id $ids -Timeout 15 -ErrorAction SilentlyContinue
# Without the kiosk, a locked user has either an empty screen or a free desktop, so those users are signed out. Session 0 is Windows itself.
$leave = @($running | Where-Object { $_.SessionId -ne 0 -and $_.SessionId -ne $here -and ($_.CommandLine -match '--client' -or $desktops -notcontains $_.SessionId) } |
    ForEach-Object { [int]$_.SessionId } | Select-Object -Unique)
if ($leave) {
    $wts = Add-Type -Name Wts -Namespace Kiosk -PassThru -MemberDefinition '[DllImport("wtsapi32")] public static extern bool WTSLogoffSession(System.IntPtr server, int id, bool wait);'
    foreach ($id in $leave) { [void]$wts::WTSLogoffSession([IntPtr]::Zero, $id, $false) }
}
exit 0
