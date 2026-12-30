# The call that stays open: Claude's microphone stays on, a call that Claude ends goes on, and one that the user ends doesn't.
$ErrorActionPreference = 'Stop'
$env:HEYCLAUDE_TEST_PROCESS = 'msedge'
$env:HEYCLAUDE_TEST_TITLE = 'Stand-in chat'
$env:HEYCLAUDE_TEST_ALWAYS = '1'
$failed = $false
$log = "$env:LOCALAPPDATA\HeyClaude\log.txt"
function Check($good, $what) { "$(if ($good) { 'ok      ' } else { 'FAILED  ' }) $what"; if (-not $good) { $script:failed = $true } }
function Window { Get-Process msedge -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowTitle -like '*Stand-in chat*' } | Select-Object -First 1 }
function Title { (Window).MainWindowTitle }
function Wait-Title($word, $seconds) {
  for ($i = 0; $i -lt $seconds * 4; $i++) { if ((Title) -like "*$word*") { return $true }; Start-Sleep -Milliseconds 250 }
  $false
}
function Logged($pattern) { [bool](Select-String -Path $log -Pattern $pattern -Quiet) }
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Mouse {
  [StructLayout(LayoutKind.Sequential)] public struct R { public int L, T, Rr, B; }
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr w, out R r);
  [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr w);
  [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] static extern void mouse_event(uint f, uint x, uint y, uint d, IntPtr e);
  public static void Click(IntPtr w) {
    SetForegroundWindow(w);
    R r; GetWindowRect(w, out r);
    SetCursorPos((r.L + r.Rr) / 2, (r.T + r.B) / 2 + 60);
    System.Threading.Thread.Sleep(200);
    mouse_event(2, 0, 0, 0, IntPtr.Zero); System.Threading.Thread.Sleep(60); mouse_event(4, 0, 0, 0, IntPtr.Zero);
  }
}
'@
$edge = @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
$page = 'file:///' + (Resolve-Path windows/test/always.html).Path.Replace('\', '/')
Start-Process $edge "--app=$page", "--user-data-dir=$env:TEMP\edge-always", '--no-first-run', '--window-size=900,700', '--use-fake-ui-for-media-stream', '--autoplay-policy=no-user-gesture-required'
Start-Process out/HeyClaude.exe -ArgumentList '--test-train', 'windows\test\train.wav' -Wait
$app = Start-Process out/HeyClaude.exe -ArgumentList '--quiet' -PassThru
Start-Sleep 15
Check ((Title) -like '*Stand-in chat' ) "no call starts by itself with the app ($(Title))"
foreach ($try in 1..3) {
  Start-Process python -ArgumentList 'windows\test\say.py', 'windows\test\yes0.wav' -NoNewWindow -Wait
  if (Wait-Title 'ON 1' 10) { break }
}
Check ((Title) -like '*ON 1*') "the phrase starts a call ($(Title))"
Check (Wait-Title 'CLOSED 1' 60) "the microphone stays on until Claude ends the call ($(Title))"
Check (-not (Logged 'microphone off: True')) 'the app has not turned it off'
Check (Logged 'the microphone stays on, and Claude hears nothing') 'but Claude heard nothing any more after a while'
Check (Wait-Title 'ON 2' 15) "the call starts again ($(Title))"
Check (Wait-Title 'CLOSED 2' 60) "Claude ends that too ($(Title))"
Check (Wait-Title 'ON 3' 15) "and it starts again ($(Title))"
Start-Sleep 12
[Mouse]::Click((Window).MainWindowHandle)
Check (Wait-Title 'HUNG UP 3' 5) "the user hangs up ($(Title))"
Start-Sleep 25
Check ((Title) -like '*HUNG UP 3*') "and no call starts after that ($(Title))"
Check (Logged "isn't started again: the user hung up") 'the log says why'
Get-Content $log | Select-Object -Last 120
Get-Process msedge -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Stop-Process $app -ErrorAction SilentlyContinue
if ($failed) { exit 1 }
