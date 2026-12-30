# Claude's window was closed, which only hides it. 1.0.77 showed it from outside, and it stayed stuck.
Add-Type @'
using System; using System.Text; using System.Runtime.InteropServices;
public static class C {
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
  [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int i);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  public static string Title(IntPtr h) { var s = new StringBuilder(200); GetWindowText(h, s, 200); return s.ToString(); }
}
'@
New-Item -ItemType Directory -Force electron | Out-Null
Push-Location electron
npm init -y | Out-Null
npm install electron@40 --no-audit --no-fund
Pop-Location
Copy-Item -Recurse electron/node_modules/electron/dist standin-claude
Rename-Item standin-claude/electron.exe claude.exe
New-Item -ItemType Directory -Force standin-claude/resources/app | Out-Null
Copy-Item windows/test/closed/*, windows/test/press.html standin-claude/resources/app
curl.exe -sSfL -o before.exe "https://github.com/$env:GITHUB_REPOSITORY/releases/download/laptop-77/HeyClaude.exe"
$failed = $false
foreach ($case in 'closed before.exe', 'closed out/HeyClaude.exe', 'covered out/HeyClaude.exe') {
  $start, $app = $case -split ' '
  Remove-Item "$env:LOCALAPPDATA\HeyClaude\log.txt" -ErrorAction SilentlyContinue
  Start-Process standin-claude/claude.exe
  $h = [IntPtr]::Zero
  for ($i = 0; $i -lt 60 -and $h -eq [IntPtr]::Zero; $i++) {
    Start-Sleep -Milliseconds 500
    $p = Get-Process claude -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowTitle -like '*Stand-in chat*' } | Select-Object -First 1
    if ($p) { $h = $p.MainWindowHandle }
  }
  if ($h -eq [IntPtr]::Zero) { 'no stand-in window'; exit 1 }
  Start-Sleep 3
  Start-Process notepad
  Start-Sleep 2
  if ($start -ne 'covered') { [void][C]::PostMessage($h, 0x10, [IntPtr]::Zero, [IntPtr]::Zero) }
  Start-Sleep 2
  $hidden = -not [C]::IsWindowVisible($h)
  $front = [C]::GetForegroundWindow()
  $clock = [Diagnostics.Stopwatch]::StartNew()
  $run = Start-Process $app -ArgumentList '--test-press', 'closed.txt' -PassThru
  $null = $run.Handle
  if (-not $run.WaitForExit(90000)) { 'still running'; $run.Kill() }
  $title = [C]::Title($h)
  $kept = $front -eq [C]::GetForegroundWindow()
  "$case : hidden before=$hidden result=$(Get-Content closed.txt) after $([Math]::Round($clock.Elapsed.TotalSeconds, 1)) s, title='$title' focus kept=$kept (from '$([C]::Title($front))' to '$([C]::Title([C]::GetForegroundWindow()))') minimised=$([C]::IsIconic($h)) styles=$('{0:X}' -f [C]::GetWindowLong($h, -20))"
  Get-Content "$env:LOCALAPPDATA\HeyClaude\log.txt"
  $away = $start -eq 'closed'
  $good = $hidden -eq $away -and $run.ExitCode -eq 0 -and $title -like '*ON*' -and $kept -and [C]::IsIconic($h) -eq $away -and ([C]::GetWindowLong($h, -20) -band 0x80028) -eq 0
  if ($app -eq 'before.exe') { if ($good) { 'the old version did not get stuck, so this test shows nothing'; $failed = $true } }
  elseif (-not $good) { 'FAILED'; $failed = $true }
  Get-Process claude, notepad -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
  Start-Sleep 2
}
if ($failed) { exit 1 }
