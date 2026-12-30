# Uses Edge as a stand-in for Claude: the same kind of window, with a voice button.
Add-Type @'
using System; using System.Text; using System.Runtime.InteropServices;
public static class W {
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
  [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int i);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  public static string Title(IntPtr h) { var s = new StringBuilder(200); GetWindowText(h, s, 200); return s.ToString(); }
}
'@
$env:HEYCLAUDE_TEST_PROCESS = 'msedge'
$env:HEYCLAUDE_TEST_TITLE = 'Stand-in chat'
$page = 'file:///' + (Resolve-Path windows/test/press.html).Path.Replace('\', '/')
$edge = @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
$failed = $false
# Claude also has see-through windows on top of everything, with the same title and no buttons.
$overlay = @'
using System; using System.Runtime.InteropServices;
class O {
  delegate IntPtr Proc(IntPtr h, uint m, IntPtr w, IntPtr l);
  [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] struct WC { public uint style; public Proc proc; public int a, b; public IntPtr inst, icon, cursor, back; public string menu, name; }
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern ushort RegisterClassW(ref WC c);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr CreateWindowExW(uint ex, string c, string t, uint s, int x, int y, int w, int h, IntPtr p, IntPtr m, IntPtr i, IntPtr l);
  [DllImport("user32.dll")] static extern IntPtr DefWindowProcW(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint k, byte a, uint f);
  [DllImport("user32.dll")] static extern int GetMessageW(byte[] m, IntPtr h, uint a, uint b);
  [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(byte[] m);
  static void Main() {
    Proc p = DefWindowProcW; var c = new WC { proc = p, name = "Chrome_WidgetWin_9" }; RegisterClassW(ref c);
    var h = CreateWindowExW(0x080800A8, c.name, "Stand-in chat", 0x90000000, 0, 0, 1000, 760, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
    SetLayeredWindowAttributes(h, 0, 1, 2);
    var m = new byte[64]; while (GetMessageW(m, IntPtr.Zero, 0, 0) > 0) DispatchMessageW(m);
    GC.KeepAlive(p);
  }
}
'@
New-Item -ItemType Directory -Force overlay | Out-Null
Set-Content overlay/o.cs $overlay
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /out:overlay\msedge.exe overlay\o.cs
foreach ($start in 'minimised', 'behind', 'overlay') {
  Start-Process $edge "--app=$page", "--user-data-dir=$env:TEMP\edge-$start", '--no-first-run', '--window-size=900,700'
  $h = [IntPtr]::Zero
  for ($i = 0; $i -lt 60 -and $h -eq [IntPtr]::Zero; $i++) {
    Start-Sleep -Milliseconds 500
    $p = Get-Process msedge -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowTitle -like '*Stand-in chat*' } | Select-Object -First 1
    if ($p) { $h = $p.MainWindowHandle }
  }
  if ($h -eq [IntPtr]::Zero) { "no stand-in window"; exit 1 }
  Start-Sleep 3
  $note = Start-Process notepad -PassThru
  Start-Sleep 3
  if ($start -eq 'minimised') { [void][W]::ShowWindow($h, 7); Start-Sleep 1 }
  if ($start -eq 'overlay') {
    Start-Process overlay\msedge.exe; Start-Sleep 2
    if (Test-Path before-out/HeyClaude.exe) {
      Start-Process before-out/HeyClaude.exe -ArgumentList '--test-press', 'press-before.txt' -Wait
      "overlay, version before : result=$(Get-Content press-before.txt)"
    }
  }
  $before = [W]::GetForegroundWindow()
  $run = Start-Process out/HeyClaude.exe -ArgumentList '--test-press', "press-$start.txt" -Wait -PassThru
  $after = [W]::GetForegroundWindow()
  "$start : result=$(Get-Content press-$start.txt) title='$([W]::Title($h))' front before='$([W]::Title($before))' after='$([W]::Title($after))' minimised=$([W]::IsIconic($h)) layered=$(([W]::GetWindowLong($h, -20) -band 0x80000) -ne 0)"
  if ($run.ExitCode -ne 0 -or [W]::Title($h) -notlike '*ON*' -or $after -eq $h -or $before -ne $after -or [W]::IsIconic($h) -ne ($start -eq 'minimised')) { $failed = $true }
  Get-Process msedge, notepad -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
  Start-Sleep 2
}
# Claude starts a call only while its window is drawn, or even only once it is opened. 1.0.68 fails the first two.
curl.exe -sSfL -o old.exe "https://github.com/$env:GITHUB_REPOSITORY/releases/download/laptop-68/HeyClaude.exe"
foreach ($case in 'drawn minimised', 'drawn covered', 'opened minimised') {
  $needs, $start = $case -split ' '
  foreach ($app in 'old.exe', 'out/HeyClaude.exe') {
    Start-Process $edge "--app=$page#$needs", "--user-data-dir=$env:TEMP\edge-$needs-$start", '--no-first-run', '--window-size=900,700'
    Start-Sleep 8
    $h = (Get-Process msedge -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowTitle -like '*Stand-in chat*' } | Select-Object -First 1).MainWindowHandle
    Start-Process notepad -WindowStyle Maximized
    Start-Sleep 3
    if ($start -eq 'minimised') { [void][W]::ShowWindow($h, 7) }
    Start-Sleep 3
    $title = [W]::Title($h)
    $before = [W]::GetForegroundWindow()
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $run = Start-Process $app -ArgumentList '--test-press', 'press-case.txt' -Wait -PassThru
    $after = [W]::GetForegroundWindow()
    "$case, $app : result=$(Get-Content press-case.txt) after $([Math]::Round($clock.Elapsed.TotalSeconds, 1)) s, title before='$title' after='$([W]::Title($h))' focus kept=$($before -eq $after) in front=$($after -eq $h) minimised=$([W]::IsIconic($h)) styles=$('{0:X}' -f [W]::GetWindowLong($h, -20))"
    if ($app -ne 'old.exe') {
      $good = $run.ExitCode -eq 0 -and [W]::Title($h) -like '*ON*' -and ([W]::GetWindowLong($h, -20) -band 0x80028) -eq 0
      if ($needs -eq 'drawn') { $good = $good -and $before -eq $after -and [W]::IsIconic($h) -eq ($start -eq 'minimised') }
      else { $good = $good -and $after -eq $h -and -not [W]::IsIconic($h) }
      if (-not $good) { "FAILED $case"; $failed = $true }
    }
    Get-Process msedge, notepad -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep 2
  }
}
# Claude is closed. Windows opens it by its link, as it does the real one.
$key = 'HKCU:\Software\Classes\claude'
New-Item -Force "$key\shell\open\command" | Out-Null
Set-ItemProperty $key '(default)' 'URL:claude'
Set-ItemProperty $key 'URL Protocol' ''
Set-ItemProperty "$key\shell\open\command" '(default)' "`"$edge`" --app=$page#closed --user-data-dir=$env:TEMP\edge-closed --no-first-run --window-size=900,700"
$run = Start-Process out/HeyClaude.exe -ArgumentList '--test-press', 'press-closed.txt' -PassThru
$null = $run.Handle
# -Wait would also wait for the stand-in that it opens.
if (-not $run.WaitForExit(90000)) { 'still running'; $run.Kill() }
$title = (Get-Process msedge -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowTitle -like '*Stand-in chat*' } | Select-Object -First 1).MainWindowTitle
"closed : result=$(Get-Content press-closed.txt) title='$title'"
if ($run.ExitCode -ne 0 -or $title -notlike '*ON*') { $failed = $true }
Get-Process msedge -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Get-Content "$env:LOCALAPPDATA\HeyClaude\log.txt"
if ($failed) { exit 1 }
