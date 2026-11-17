<#
.SYNOPSIS
  Success criterion 7: p90 of window snapshots (< 1.5 s) and control actions (< 2 s) from the agent's request log.

.EXAMPLE
  .\tools\acceptance-report.ps1                       # last 20 of each
  .\tools\acceptance-report.ps1 -Since '2026-11-17 18:00' -Last 50
#>
param(
    [string]$DataDirectory = (Join-Path $env:LOCALAPPDATA 'Connector'),
    [datetime]$Since = [datetime]::MinValue,
    [int]$Last = 20
)

$ErrorActionPreference = 'Stop'
$files = @('requests.csv.1', 'requests.csv') | ForEach-Object { Join-Path $DataDirectory $_ } | Where-Object { Test-Path $_ }
if (-not $files) { throw "No request log in $DataDirectory yet. Use the phone first." }
$rows = $files | ForEach-Object { Import-Csv $_ } | Where-Object { ([datetime]$_.timestamp).ToLocalTime() -ge $Since }

function P90([double[]]$values) {
    if ($values.Count -eq 0) { return $null }
    $sorted = $values | Sort-Object
    $rank = [math]::Ceiling(0.9 * $sorted.Count) - 1   # nearest-rank
    return $sorted[$rank]
}

$checks = @(
    @{ Name = 'Snapshot'; Route = '/api/apps/{appId}/windows/{windowId}/snapshot'; Status = @('200'); LimitMs = 1500 },
    @{ Name = 'Action';   Route = '/api/apps/{appId}/windows/{windowId}/controls/{controlId}/{action}'; Status = @('200', '409'); LimitMs = 2000 }
)

foreach ($check in $checks) {
    $sample = @($rows | Where-Object { $_.route -eq $check.Route -and $check.Status -contains $_.status } | Select-Object -Last $Last)
    $times = [double[]]($sample | ForEach-Object { [double]$_.ms })
    $p90 = P90 $times
    if ($null -eq $p90) {
        Write-Host ("{0,-9} no requests yet" -f $check.Name) -ForegroundColor Yellow
        continue
    }
    $pass = $p90 -lt $check.LimitMs
    $note = if ($sample.Count -lt $Last) { " (only $($sample.Count) of $Last trials)" } else { '' }
    Write-Host ("{0,-9} p90 {1,7:N0} ms  limit {2,5} ms  over {3} requests{4}  {5}" -f $check.Name, $p90, $check.LimitMs, $sample.Count, $note, $(if ($pass) { 'PASS' } else { 'FAIL' })) `
        -ForegroundColor $(if ($pass) { 'Green' } else { 'Red' })
}
Write-Host "`nAgent-side times (request in -> response out). Tailscale transit adds the phone's round trip on top." -ForegroundColor DarkGray
