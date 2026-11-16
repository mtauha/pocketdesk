<#
S5 — Wake display while locked. Run, then lock (Win+L) and WATCH the screen.
Sequence after lock: turn display off -> wait -> try each wake method with a pause between,
logging the time of each so you can note which one (if any) turned the screen on.
  powershell -ExecutionPolicy Bypass -File .\s5-wake-display.ps1
#>
param([int]$GapSec = 15)
. "$PSScriptRoot\lib.ps1"
Add-Type @"
using System; using System.Runtime.InteropServices;
namespace Slice0 {
public static class Power {
  [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
  struct REASON_CONTEXT { public uint Version; public uint Flags; public string Reason; IntPtr pad1; IntPtr pad2; }
  [DllImport("kernel32.dll", SetLastError=true)] static extern IntPtr PowerCreateRequest(ref REASON_CONTEXT c);
  [DllImport("kernel32.dll", SetLastError=true)] static extern bool PowerSetRequest(IntPtr h, int type);
  [DllImport("kernel32.dll")] public static extern uint SetThreadExecutionState(uint f);
  [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] static extern void mouse_event(uint f, int dx, int dy, uint d, UIntPtr e);
  public static void MonitorOff() { PostMessage((IntPtr)0xFFFF, 0x0112, (IntPtr)0xF170, (IntPtr)2); }
  public static void MonitorOnMsg() { PostMessage((IntPtr)0xFFFF, 0x0112, (IntPtr)0xF170, (IntPtr)(-1)); }
  public static void MouseNudge() { mouse_event(0x0001, 1, 0, 0, UIntPtr.Zero); mouse_event(0x0001, -1, 0, 0, UIntPtr.Zero); }
  public static bool DisplayRequest() {
    var c = new REASON_CONTEXT { Version = 0, Flags = 1, Reason = "slice-0 wake test" };
    IntPtr h = PowerCreateRequest(ref c); return h != IntPtr.Zero && PowerSetRequest(h, 0);
  }
}}
"@
$log = Join-Path $PSScriptRoot "logs\s5-$(Get-Date -Format yyyyMMdd-HHmm).log"
New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null

Write-Log $log "S5 waiting for lock..."
while (-not [Slice0.Native]::IsLocked()) { Start-Sleep -Milliseconds 500 }
Write-Log $log "LOCKED. Display OFF in 5 s."
Start-Sleep 5; [Slice0.Power]::MonitorOff(); Write-Log $log "display off requested"
Start-Sleep $GapSec
Write-Log $log ("M1 SetThreadExecutionState(CONTINUOUS|DISPLAY_REQUIRED) = 0x{0:X}" -f [Slice0.Power]::SetThreadExecutionState(0x80000002))
Start-Sleep $GapSec
Write-Log $log "M2 PowerSetRequest(DisplayRequired) ok=$([Slice0.Power]::DisplayRequest())"
Start-Sleep $GapSec
[Slice0.Power]::MonitorOnMsg(); Write-Log $log "M3 SC_MONITORPOWER on (-1) broadcast"
Start-Sleep $GapSec
[Slice0.Power]::MouseNudge(); Write-Log $log "M4 mouse_event nudge"
Start-Sleep $GapSec
[void][Slice0.Power]::SetThreadExecutionState(0x80000000)
Write-Log $log "S5 done. Note which M# (time) turned the screen on, if any -> $log"
