<#
S2 — Tray-hidden window. Hide Workfolio to the tray first (close/minimize-to-tray), then run:
  powershell -ExecutionPolicy Bypass -File .\s2-tray.ps1
Lists all Workfolio top-level windows (incl. hidden), snapshots each via UIA, then (with -Restore)
shows the main window without activating it and snapshots again.
#>
param([string]$App = 'Workfolio', [switch]$Restore)
. "$PSScriptRoot\lib.ps1"
$log = Join-Path $PSScriptRoot "logs\s2-$(Get-Date -Format yyyyMMdd-HHmm).log"
New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null

$wins = @(Get-AppWindows $App)
Write-Log $log "S2 windows of $App : $($wins.Count)"
foreach ($w in $wins) {
  try { $s = Get-Snapshot $w.Handle; Write-Log $log "  '$($w.Title)' visible=$($w.Visible) controls=$($s.Controls.Count) texts=$($s.Texts.Count)" }
  catch { Write-Log $log "  '$($w.Title)' visible=$($w.Visible) snapshot ERROR $_" }
}
if ($Restore) {
  $main = $wins | Where-Object { $_.Title -eq $App } | Select-Object -First 1
  if (-not $main) { $main = $wins | Select-Object -First 1 }
  [void][Slice0.Native]::ShowWindow($main.Handle, 4)   # SW_SHOWNOACTIVATE
  Start-Sleep 2
  $s = Get-Snapshot $main.Handle
  Write-Log $log "  after restore: visible=$([Slice0.Native]::IsWindowVisible($main.Handle)) controls=$($s.Controls.Count)"
  $s.Controls | ForEach-Object { Write-Log $log "     $_" }
}
Write-Log $log "S2 done -> $log"
