# Shared helpers for slice-0 spikes. Dot-source: . "$PSScriptRoot\lib.ps1"
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
if (-not ('Slice0.Native' -as [type])) {
Add-Type @"
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
namespace Slice0 {
public static class Native {
  [DllImport("user32.dll", SetLastError=true)] static extern IntPtr OpenInputDesktop(uint f, bool i, uint a);
  [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr h);
  [DllImport("user32.dll", SetLastError=true)] static extern bool GetUserObjectInformation(IntPtr h, int idx, StringBuilder buf, int len, out int need);
  public static bool IsLocked() {
    IntPtr h = OpenInputDesktop(0, false, 0x0001);
    if (h == IntPtr.Zero) return true;                       // access denied => secure desktop
    var sb = new StringBuilder(256); int n;
    GetUserObjectInformation(h, 2, sb, 512, out n); CloseDesktop(h);
    return sb.ToString() != "Default";
  }
  delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
  public static string Title(IntPtr h) { var sb = new StringBuilder(512); GetWindowText(h, sb, 512); return sb.ToString(); }
  public static List<IntPtr> WindowsOf(uint[] pids) {
    var set = new HashSet<uint>(pids); var list = new List<IntPtr>();
    EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (set.Contains(p) && Title(h).Length > 0) list.Add(h); return true; }, IntPtr.Zero);
    return list;
  }
}}
"@
}

$script:A  = [System.Windows.Automation.AutomationElement]
$script:TS = [System.Windows.Automation.TreeScope]

function Write-Log([string]$Path, [string]$Msg) {
  $line = "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss.fff') $Msg"
  Add-Content -Path $Path -Value $line; $line
}

function Get-AppWindows([string]$ProcessName) {
  $pids = @(Get-Process -Name $ProcessName -ErrorAction SilentlyContinue | ForEach-Object { [uint32]$_.Id })
  if ($pids.Count -eq 0) { return @() }
  [Slice0.Native]::WindowsOf($pids) | ForEach-Object {
    [pscustomobject]@{ Handle = $_; Title = [Slice0.Native]::Title($_); Visible = [Slice0.Native]::IsWindowVisible($_) }
  }
}

# Generic actionable-control snapshot of one window (same rule as SPEC `windows` module).
function Get-Snapshot([IntPtr]$Handle) {
  $root = $A::FromHandle($Handle)
  $all = $root.FindAll($TS::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
  $controls = @(); $texts = @()
  foreach ($el in $all) {
    try {
      $c = $el.Current
      if ($c.IsOffscreen -or [string]::IsNullOrWhiteSpace($c.Name)) { continue }
      $type = $c.ControlType.ProgrammaticName -replace 'ControlType.', ''
      $sup = @($el.GetSupportedPatterns() | ForEach-Object { $_.ProgrammaticName })
      $acts = @('Invoke','Toggle','Value','ExpandCollapse','SelectionItem') | Where-Object { $sup -contains "$($_)PatternIdentifiers.Pattern" }
      $name = ($c.Name -replace "`r|`n", ' '); if ($name.Length -gt 60) { $name = $name.Substring(0, 60) + '...' }
      if ($acts) { $controls += "$type|$name|$($acts -join '+')" }
      elseif ($type -eq 'Text') { $texts += $name }
    } catch {}
  }
  [pscustomobject]@{ Controls = $controls; Texts = $texts }
}

function Find-Element([IntPtr]$Handle, [string]$Name, [string]$AutomationId) {
  $root = $A::FromHandle($Handle)
  $prop = if ($AutomationId) { $A::AutomationIdProperty } else { $A::NameProperty }
  $val  = if ($AutomationId) { $AutomationId } else { $Name }
  $root.FindFirst($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($prop, $val)))
}
