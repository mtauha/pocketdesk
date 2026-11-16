<#
Read-only survey: generic actionable-control snapshot (SPEC `windows` rule) of every visible top-level
app window. Two passes per window (Chromium/Electron warm up on first query). Presses nothing.
#>
. "$PSScriptRoot\lib.ps1"
$log = Join-Path $PSScriptRoot "logs\survey-$(Get-Date -Format yyyyMMdd-HHmm).log"
New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null
$procs = Get-Process | Where-Object { $_.MainWindowHandle -ne 0 -and $_.MainWindowTitle } | Sort-Object ProcessName
foreach ($p in $procs) {
  $h = $p.MainWindowHandle
  try {
    $sw = [Diagnostics.Stopwatch]::StartNew(); $s1 = Get-Snapshot $h; $t1 = $sw.ElapsedMilliseconds
    $sw.Restart(); $s2 = Get-Snapshot $h; $t2 = $sw.ElapsedMilliseconds
    $kinds = ($s2.Controls | ForEach-Object { ($_ -split '\|')[2] -split '\+' } | Group-Object | ForEach-Object { "$($_.Name)=$($_.Count)" }) -join ' '
    Write-Log $log ("{0,-22} pass1={1,4} ({2,5} ms)  pass2={3,4} ({4,5} ms) texts={5,4}  [{6}]" -f $p.ProcessName, $s1.Controls.Count, $t1, $s2.Controls.Count, $t2, $s2.Texts.Count, $kinds)
  } catch { Write-Log $log ("{0,-22} ERROR {1}" -f $p.ProcessName, $_) }
}
Write-Log $log "survey done -> $log"
