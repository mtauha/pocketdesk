<#
S2 (generic) — can UIA read an app whose window is hidden (tray-style) or minimized, and does
restoring it WITHOUT activation make it readable? Read-only apart from window show/hide; the
original window state is always restored.
  .\s2-hidden.ps1 -App Slack
  .\s2-hidden.ps1 -App WhatsApp.Root -HiddenSec 5
#>
param([Parameter(Mandatory)][string]$App, [int]$HiddenSec = 10)
. "$PSScriptRoot\lib.ps1"
if (-not ('Slice0.Win' -as [type])) {
Add-Type @"
namespace Slice0 { public static class Win {
  [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool IsIconic(System.IntPtr h);
  [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool IsZoomed(System.IntPtr h); } }
"@
}
$log = Join-Path $PSScriptRoot "logs\s2-hidden-$(Get-Date -Format yyyyMMdd-HHmm).log"
New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null
$SW_HIDE = 0; $SW_SHOWNOACTIVATE = 4; $SW_SHOWMINNOACTIVE = 7; $SW_SHOWNA = 8

$p = Get-Process $App -ErrorAction Stop | Where-Object MainWindowHandle -ne 0 | Select-Object -First 1
$h = $p.MainWindowHandle
$wasMin = [Slice0.Win]::IsIconic($h); $wasMax = [Slice0.Win]::IsZoomed($h)
function Snap($label) {
  $sw = [Diagnostics.Stopwatch]::StartNew()
  try { $s = Get-Snapshot $h; Write-Log $log ("  {0,-34} controls={1,3} texts={2,3} ({3} ms) visible={4} minimized={5}" -f $label, $s.Controls.Count, $s.Texts.Count, $sw.ElapsedMilliseconds, [Slice0.Native]::IsWindowVisible($h), [Slice0.Win]::IsIconic($h)) }
  catch { Write-Log $log "  $label ERROR $_" }
}
Write-Log $log "S2-hidden app=$App title='$($p.MainWindowTitle)' startState: minimized=$wasMin maximized=$wasMax"
try {
  if ($wasMin) {
    Snap 'minimized (as found)'
    [void][Slice0.Native]::ShowWindow($h, $SW_SHOWNOACTIVATE); Start-Sleep 2
    Snap 'restored, not activated (+2s)'
    Snap 'restored, second pass'
    [void][Slice0.Native]::ShowWindow($h, $SW_HIDE); Start-Sleep 2
    Snap 'hidden after restore (+2s)'
    Start-Sleep $HiddenSec
    Snap "hidden (+$($HiddenSec + 2)s)"
  } else {
    Snap 'visible (baseline)'
    [void][Slice0.Native]::ShowWindow($h, $SW_HIDE); Start-Sleep 2
    Snap 'hidden (+2s)'
    Start-Sleep $HiddenSec
    Snap "hidden (+$($HiddenSec + 2)s)"
  }
} finally {
  if ($wasMin) { [void][Slice0.Native]::ShowWindow($h, $SW_SHOWMINNOACTIVE) } else { [void][Slice0.Native]::ShowWindow($h, $SW_SHOWNA) }
  Start-Sleep 1
  Write-Log $log "  restored original state: visible=$([Slice0.Native]::IsWindowVisible($h)) minimized=$([Slice0.Win]::IsIconic($h))"
}
