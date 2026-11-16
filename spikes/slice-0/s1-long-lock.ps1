<#
S1 — Long lock. Run, then lock (Win+L) and walk away for 60+ minutes. Let the display turn off.
Every -IntervalSec while locked it logs a generic snapshot summary of each app window.
After -ActAfterMin minutes locked it performs a REVERSIBLE action (Workfolio theme toggle, twice)
and records whether it landed. Stops when you unlock (after a final snapshot) or after -MaxMin.

Run twice: once with lid open, once with lid closed (on AC, lid action = do nothing).
  powershell -ExecutionPolicy Bypass -File .\s1-long-lock.ps1 -Label lid-open
#>
param(
  [string]$Label = 'run',
  [string[]]$Apps = @('Workfolio', 'claude'),
  [int]$IntervalSec = 60,
  [int]$ActAfterMin = 60,
  [int]$MaxMin = 240,
  [switch]$DisplayOff   # turn the display off 10 s after locking (your AC setting never turns it off)
)
. "$PSScriptRoot\lib.ps1"
Add-Type @"
namespace Slice0 { public static class Mon {
  [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool PostMessage(System.IntPtr h, uint m, System.IntPtr w, System.IntPtr l);
  public static void Off() { PostMessage((System.IntPtr)0xFFFF, 0x0112, (System.IntPtr)0xF170, (System.IntPtr)2); } } }
"@
$log = Join-Path $PSScriptRoot "logs\s1-$Label-$(Get-Date -Format yyyyMMdd-HHmm).log"
New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null

function Summary {
  foreach ($app in $Apps) {
    $wins = @(Get-AppWindows $app)
    if ($wins.Count -eq 0) { Write-Log $log "  $app : no windows"; continue }
    foreach ($w in $wins) {
      try {
        $s = Get-Snapshot $w.Handle
        $timer = $s.Texts | Where-Object { $_ -match '^\d\d:\d\d:\d\d$' } | Select-Object -First 1
        Write-Log $log ("  {0} '{1}' visible={2} controls={3} texts={4}{5}" -f $app, $w.Title, $w.Visible, $s.Controls.Count, $s.Texts.Count, $(if ($timer) { " timer=$timer" }))
      } catch { Write-Log $log "  $app '$($w.Title)' ERROR $_" }
    }
  }
}

Write-Log $log "S1 start label=$Label. Baseline:"
Summary
Write-Log $log "Waiting for lock..."
while (-not [Slice0.Native]::IsLocked()) { Start-Sleep -Milliseconds 500 }
$lockedAt = Get-Date
Write-Log $log "LOCKED"
if ($DisplayOff) { Start-Sleep 10; [Slice0.Mon]::Off(); Write-Log $log "display off requested" }
$acted = $false
while ($true) {
  Start-Sleep -Seconds $IntervalSec
  $mins = [math]::Round(((Get-Date) - $lockedAt).TotalMinutes, 1)
  if (-not [Slice0.Native]::IsLocked()) { Write-Log $log "UNLOCKED after $mins min. Final:"; Summary; break }
  Write-Log $log "[locked $mins min]"; Summary
  if (-not $acted -and $mins -ge $ActAfterMin) {
    $acted = $true
    try {
      $w = @(Get-AppWindows 'Workfolio')[0]
      $tog = Find-Element $w.Handle -AutomationId 'theme-toggle'
      $tp = $tog.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
      $n0 = $tog.Current.Name; $tp.Toggle(); Start-Sleep 2; $n1 = $tog.Current.Name
      $tp.Toggle(); Start-Sleep 2; $n2 = $tog.Current.Name
      Write-Log $log "  ACTION workfolio theme-toggle x2: '$n0' -> '$n1' -> '$n2'"
    } catch { Write-Log $log "  ACTION failed: $_" }
  }
  if ($mins -ge $MaxMin) { Write-Log $log "max time reached"; break }
}
Write-Log $log "S1 done -> $log"
