param([int]$WorkfolioPid, [int]$ClaudePid, [switch]$WaitForLock, [string]$Log)
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$A = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]
function L($m) { $line = "$(Get-Date -Format HH:mm:ss.fff) $m"; Add-Content -Path $Log -Value $line; $line }
function IsLocked { [bool](Get-Process LogonUI -ErrorAction SilentlyContinue) }
function Win($procId) {
  $c = New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $procId)
  $A::RootElement.FindFirst($TS::Children, $c)
}
function Find($root, $prop, $val) {
  $c = New-Object System.Windows.Automation.PropertyCondition($prop, $val)
  $root.FindFirst($TS::Descendants, $c)
}

if ($WaitForLock) {
  L "waiting for lock (up to 10 min)..."
  $deadline = (Get-Date).AddMinutes(10)
  while (-not (IsLocked) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
  if (-not (IsLocked)) { L "never locked; abort"; exit 1 }
  Start-Sleep -Seconds 3
}
L "locked=$(IsLocked)"

# --- Workfolio: read timer + status, toggle theme twice (reversible) ---
try {
  $w = Win $WorkfolioPid
  $doc = Find $w $A::AutomationIdProperty 'RootWebArea'
  $texts = $doc.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)))
  $timer = ($texts | Where-Object { $_.Current.Name -match '^\d\d:\d\d:\d\d$' } | Select-Object -First 1).Current.Name
  L "workfolio timer=$timer"
  $clock = Find $doc $A::NameProperty 'Clock out'
  L "workfolio 'Clock out' found=$($clock -ne $null) enabled=$($clock.Current.IsEnabled)"
  $tog = Find $doc $A::AutomationIdProperty 'theme-toggle'
  $tp = $tog.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
  $before = $tp.Current.ToggleState; $nameBefore = $tog.Current.Name
  $tp.Toggle(); Start-Sleep -Milliseconds 800
  $mid = $tog.Current.Name
  $tp.Toggle(); Start-Sleep -Milliseconds 800
  L "workfolio theme toggle: '$nameBefore' -> '$mid' -> '$($tog.Current.Name)' (state before=$before)"
} catch { L "workfolio ERROR: $_" }

# --- Claude: read prompt, set test text, read back, restore ---
try {
  $c = Win $ClaudePid
  $edit = Find $c $A::NameProperty 'Prompt'
  if ($edit -eq $null) { L "claude prompt NOT found" } else {
    $vp = $edit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $orig = $vp.Current.Value
    L "claude prompt original length=$($orig.Length)"
    $vp.SetValue("spike test from UIA")
    Start-Sleep -Milliseconds 600
    L "claude prompt after SetValue='$($vp.Current.Value)'"
    $vp.SetValue($orig)
    Start-Sleep -Milliseconds 400
    L "claude prompt restored length=$($vp.Current.Value.Length)"
  }
  $stop = Find $c $A::NameProperty 'Stop'
  L "claude 'Stop' found=$($stop -ne $null)"
} catch { L "claude ERROR: $_" }
L "done"
