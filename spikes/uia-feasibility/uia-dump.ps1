param([int]$ProcId, [int]$MaxDepth = 12, [int]$MaxNodes = 3000, [string]$Out)
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$A = [System.Windows.Automation.AutomationElement]
$cond = New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $ProcId)
$roots = $A::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $cond)
$walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
$sb = New-Object System.Text.StringBuilder
$script:count = 0
function Walk($el, $depth) {
  if ($script:count -ge $MaxNodes -or $depth -gt $MaxDepth) { return }
  $script:count++
  try {
    $c = $el.Current
    $pats = ($el.GetSupportedPatterns() | ForEach-Object { $_.ProgrammaticName -replace 'Identifiers.Pattern','' -replace 'Pattern','' }) -join ','
    $name = $c.Name; if ($name.Length -gt 80) { $name = $name.Substring(0,80) + '...' }
    $name = $name -replace "`r|`n", ' '
    [void]$sb.AppendLine(('  ' * $depth) + "[$($c.ControlType.ProgrammaticName -replace 'ControlType.','')] '$name' id=$($c.AutomationId) off=$($c.IsOffscreen) {$pats}")
  } catch { [void]$sb.AppendLine(('  ' * $depth) + "<error $_>") }
  $child = $walker.GetFirstChild($el)
  while ($child -ne $null) { Walk $child ($depth + 1); $child = $walker.GetNextSibling($child) }
}
foreach ($r in $roots) { Walk $r 0 }
[void]$sb.AppendLine("nodes=$script:count roots=$($roots.Count)")
Set-Content -Path $Out -Value $sb.ToString() -Encoding utf8
"nodes=$script:count roots=$($roots.Count) -> $Out"
