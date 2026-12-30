# Shows how the real Claude app's windows look to a screen reader. Clicks nothing.
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @'
using System; using System.Text; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class D {
 public delegate bool P(IntPtr h, IntPtr l);
 [StructLayout(LayoutKind.Sequential)] public struct R { public int L,T,Rt,B; }
 [DllImport("user32.dll")] public static extern bool EnumWindows(P p, IntPtr l);
 [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr h, P p, IntPtr l);
 [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
 [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
 [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
 [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
 [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
 [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
 [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int i);
 [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint f, uint t, out IntPtr r);
 [DllImport("user32.dll")] public static extern bool SystemParametersInfo(uint a, uint p, IntPtr v, uint f);
 public static string C(IntPtr h){ var s=new StringBuilder(256); GetClassName(h,s,256); return s.ToString(); }
 public static string N(IntPtr h){ var s=new StringBuilder(256); GetWindowText(h,s,256); return s.ToString(); }
 public static List<IntPtr> Top(){ var a=new List<IntPtr>(); EnumWindows((h,l)=>{a.Add(h);return true;},IntPtr.Zero); return a; }
 public static List<IntPtr> Kids(IntPtr w){ var a=new List<IntPtr>(); EnumChildWindows(w,(h,l)=>{a.Add(h);return true;},IntPtr.Zero); return a; }
}
'@
$ids = @{}; Get-Process claude -ErrorAction SilentlyContinue | ForEach-Object { $ids[[uint32]$_.Id] = $_.Path }
"processes: $($ids.Count); $(($ids.Values | Sort-Object -Unique) -join ' | ')"
$button = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ControlTypeProperty), ([Windows.Automation.ControlType]::Button)
function Count($h, $what) {
  try {
    $e = [Windows.Automation.AutomationElement]::FromHandle($h)
    $all = $e.FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition); $b = $e.FindAll('Descendants', $button)
    "  ${what}: elements=$($all.Count) buttons=$($b.Count): $(($b | Select-Object -First 12 | ForEach-Object { $_.Current.Name }) -join ' | ')"
  } catch { "  ${what}: $($_.Exception.Message)" }
}
foreach ($h in [D]::Top()) {
  [uint32]$o = 0; [void][D]::GetWindowThreadProcessId($h, [ref]$o)
  if (-not $ids.ContainsKey($o)) { continue }
  $r = New-Object D+R; [void][D]::GetWindowRect($h, [ref]$r)
  "WINDOW $h class=$([D]::C($h)) title='$([D]::N($h))' visible=$([D]::IsWindowVisible($h)) minimised=$([D]::IsIconic($h)) size=$($r.Rt-$r.L)x$($r.B-$r.T) ex=0x$('{0:X}' -f [D]::GetWindowLong($h,-20))"
  if (-not [D]::N($h) -or [D]::C($h) -notlike 'Chrome_WidgetWin*') { continue }
  $kids = [D]::Kids($h); "  children: $(($kids | ForEach-Object { [D]::C($_) }) -join ', ')"
  Count $h 'as it is'
  foreach ($round in 1..3) {
    $x = [IntPtr]::Zero
    [void][D]::SendMessageTimeout($h, 0x3D, [IntPtr]::Zero, [IntPtr](-25), 2, 1000, [ref]$x)
    foreach ($k in $kids) { foreach ($m in 1, -4) { [void][D]::SendMessageTimeout($k, 0x3D, [IntPtr]::Zero, [IntPtr]$m, 2, 1000, [ref]$x) } }
    Start-Sleep 2
    Count $h "woken $round"
  }
  $handler = [Windows.Automation.AutomationFocusChangedEventHandler] { }
  [Windows.Automation.Automation]::AddAutomationFocusChangedEventHandler($handler)
  Start-Sleep 3; Count $h 'listening for focus'
  [Windows.Automation.Automation]::RemoveAutomationFocusChangedEventHandler($handler)
  [void][D]::SystemParametersInfo(0x47, 1, [IntPtr]::Zero, 2)
  Start-Sleep 3; Count $h 'screen reader flag'
  [void][D]::SystemParametersInfo(0x47, 0, [IntPtr]::Zero, 2)
  foreach ($k in $kids) { Count $k "child $([D]::C($k))" }
}
