param([int[]]$Pids, [string]$Log)
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class Desk2 {
  [DllImport("user32.dll", SetLastError=true)] static extern IntPtr OpenInputDesktop(uint f, bool i, uint a);
  [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr h);
  [DllImport("user32.dll", SetLastError=true)] static extern bool GetUserObjectInformation(IntPtr h, int idx, System.Text.StringBuilder buf, int len, out int need);
  public static string InputDesktop() {
    IntPtr h = OpenInputDesktop(0, false, 0x0001);
    if (h == IntPtr.Zero) return "<inaccessible>";
    var sb = new System.Text.StringBuilder(256); int n;
    GetUserObjectInformation(h, 2, sb, 512, out n); CloseDesktop(h); return sb.ToString();
  }
}
"@
$A = [System.Windows.Automation.AutomationElement]; $TS = [System.Windows.Automation.TreeScope]
$P = @{ Invoke=[System.Windows.Automation.InvokePattern]::Pattern; Toggle=[System.Windows.Automation.TogglePattern]::Pattern;
        Value=[System.Windows.Automation.ValuePattern]::Pattern; Expand=[System.Windows.Automation.ExpandCollapsePattern]::Pattern;
        Select=[System.Windows.Automation.SelectionItemPattern]::Pattern }
function L($m) { $line = "$(Get-Date -Format HH:mm:ss.fff) $m"; Add-Content -Path $Log -Value $line; $line }
function Locked { [Desk2]::InputDesktop() -ne 'Default' }

# Generic: every on-screen, named control that supports an action pattern.
function Snapshot($procId) {
  $root = $A::RootElement.FindFirst($TS::Children, (New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $procId)))
  if ($root -eq $null) { return @() }
  $all = $root.FindAll($TS::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
  $out = @()
  foreach ($el in $all) {
    try {
      $c = $el.Current
      if ($c.IsOffscreen -or [string]::IsNullOrWhiteSpace($c.Name)) { continue }
      $sup = @($el.GetSupportedPatterns() | ForEach-Object { $_.ProgrammaticName })
      $acts = @(@('Invoke','Toggle','Value','ExpandCollapse','SelectionItem') | Where-Object { $sup -contains "$($_)PatternIdentifiers.Pattern" })
      if ($acts.Count -eq 0) { continue }
      $n = $c.Name -replace "`r|`n", ' '; if ($n.Length -gt 50) { $n = $n.Substring(0, 50) + '...' }
      $out += "$($c.ControlType.ProgrammaticName -replace 'ControlType.','')|$n|$($acts -join '+')"
    } catch {}
  }
  return $out
}

$base = @{}
foreach ($p in $Pids) { $base[$p] = Snapshot $p; L "BASELINE pid=$p controls=$($base[$p].Count)"; $base[$p] | ForEach-Object { L "   $_" } }

L "waiting for lock (up to 10 min)"
$deadline = (Get-Date).AddMinutes(10)
while (-not (Locked) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
if (-not (Locked)) { L "never locked; abort"; exit 1 }
L "LOCKED"
$end = (Get-Date).AddSeconds(75)
while ((Get-Date) -lt $end) {
  $state = if (Locked) { 'locked' } else { 'UNLOCKED' }
  foreach ($p in $Pids) {
    $now = Snapshot $p
    $missing = @($base[$p] | Where-Object { $now -notcontains $_ })
    L "[$state] pid=$p controls=$($now.Count)/$($base[$p].Count) missing=$($missing.Count) $(if ($missing.Count) { '(' + (($missing | Select-Object -First 4) -join '; ') + ')' })"
  }
  if ($state -eq 'UNLOCKED') { L "unlocked; stopping"; break }
  Start-Sleep -Seconds 3
}
L "done"
