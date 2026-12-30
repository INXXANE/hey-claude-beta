# Does the version in use, and the new one, see the buttons of the real Claude app in every state its window can be in?
param([string[]] $apps)
$log = "$env:LOCALAPPDATA\HeyClaude\log.txt"
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class S { [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c); [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l); }
'@
$family = (Get-AppxPackage *Claude* | Select-Object -First 1)
$manifest = $family | Get-AppxPackageManifest
$id = @($manifest.Package.Applications.Application.Id)[0]
"extensions: $(($manifest.Package.Applications.Application.Extensions.Extension | ForEach-Object { $_.OuterXml }) -join "`n")"
$text = [IO.File]::ReadAllText("$($family.InstallLocation)\app\resources\app.asar", [Text.Encoding]::GetEncoding(28591))
foreach ($what in 'wasOpenedAtLogin', '--startup', 'openAtLogin', 'transparent:!0', 'setIgnoreMouseEvents') {
  "--- $what"
  $at = 0
  for ($i = 0; $i -lt 4; $i++) {
    $at = $text.IndexOf($what, $at + 1, [StringComparison]::Ordinal)
    if ($at -lt 0) { break }
    '    ' + $text.Substring([Math]::Max(0, $at - 200), 480).Replace("`n", ' ')
  }
}
$text = $null
function Try-All($state, [scriptblock] $prepare) {
  foreach ($app in $apps) {
    & $prepare
    Start-Sleep 3
    Remove-Item $log -ErrorAction SilentlyContinue
    Start-Process $app -ArgumentList '--test-press', 'r.txt' -Wait
    "STATE $state | $app | $(Get-Content r.txt) | $((Get-Content $log -ErrorAction SilentlyContinue) -join ' / ')"
  }
}
function Window { Get-Process claude | Where-Object MainWindowHandle -ne 0 | Select-Object -First 1 -ExpandProperty MainWindowHandle }
function Open { Start-Process explorer.exe "shell:AppsFolder\$($family.PackageFamilyName)!$id"; Start-Sleep 8 }
Try-All 'open' { Open }
Try-All 'minimised' { Open; [void][S]::ShowWindow((Window), 6) }
Try-All 'closed to the tray' { Open; [void][S]::PostMessage((Window), 0x10, [IntPtr]::Zero, [IntPtr]::Zero) }
Try-All 'started with Windows' {
  Get-Process claude -ErrorAction SilentlyContinue | Where-Object { $_.Path -like '*WindowsApps*' } | Stop-Process -Force
  Start-Sleep 3
  Start-Process "$($family.InstallLocation)\app\Claude.exe" -ArgumentList '--startup'
  Start-Sleep 25
}
& "$PSScriptRoot\claude-window.ps1"
