# Uses the window like a person: looks at it, opens the logs, and updates to a newer version from a stand-in download page.
param([string] $newer)
Add-Type -AssemblyName System.Windows.Forms, System.Drawing, UIAutomationClient, UIAutomationTypes
$ErrorActionPreference = 'Stop'
$data = "$env:LOCALAPPDATA\HeyClaude"
$app = "$pwd\installed\HeyClaude.exe"
function Shot($name) {
  $b = [Windows.Forms.Screen]::PrimaryScreen.Bounds
  $i = New-Object Drawing.Bitmap $b.Width, $b.Height
  [Drawing.Graphics]::FromImage($i).CopyFromScreen(0, 0, 0, 0, $i.Size)
  $i.Save("$pwd\$name.png")
}
function Find($name) {
  $c = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::NameProperty), $name
  [Windows.Automation.AutomationElement]::RootElement.FindFirst('Descendants', $c)
}
function Press($name) {
  $e = Find $name
  if (-not $e) { Shot 'missing'; throw "no button: $name" }
  # Doesn't wait for what the button opens.
  $e.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Check($good, $what) {
  "$(if ($good) { 'ok      ' } else { 'FAILED  ' }) $what"
  if (-not $good) { $script:failed = $true; Shot "failed-$($script:n++)" }
}
$failed = $false; $n = 0

New-Item -ItemType Directory -Force installed, page, $data | Out-Null
Copy-Item out/HeyClaude.exe $app
Copy-Item $newer page/HeyClaude.exe
$asset = @{ name = 'HeyClaude.exe'; size = (Get-Item $newer).Length; browser_download_url = 'http://127.0.0.1:8123/HeyClaude.exe'
  digest = 'sha256:' + (Get-FileHash $newer).Hash.ToLower() }
ConvertTo-Json -Depth 5 @(@{ tag_name = 'build-60000'; assets = @() }, @{ tag_name = 'laptop-60000'; body = "- Something new`r`n- Another thing`nPersonal build"; assets = @($asset) }, @{ tag_name = 'laptop-1'; body = '- Something old'; assets = @() }) | Set-Content page/releases.json
$server = Start-Process python -ArgumentList '-m', 'http.server', '8123', '--bind', '127.0.0.1', '--directory', 'page' -PassThru
$env:HEYCLAUDE_TEST_UPDATES = 'http://127.0.0.1:8123/releases.json'

Remove-Item "$data\*" -Recurse -ErrorAction SilentlyContinue
# Training from the version before this one: two examples.
$old = New-Object byte[] (1536 * 4 * 2); $old[3] = 0x3d
[IO.File]::WriteAllBytes("$data\voice.bin", $old)
'{"LinkOn":true,"LinkCode":"12345678"}' | Set-Content "$data\settings.json"

$p = Start-Process $app -PassThru
Start-Sleep 12
$p.Refresh()
Check (-not $p.HasExited -and $p.MainWindowTitle -eq 'Hey Claude Beta') 'the window opens'
Check ((Get-Item "$data\voices.bin" -ErrorAction SilentlyContinue).Length -eq 8 + 20 + 1536 * 4 * 2) 'keeps the training from the old version'
Check ($null -ne (Find '1234 5678')) 'keeps the pairing code'
Shot 'window'
$slider = Find 'Seconds of silence'
$slider.SetFocus()
[Windows.Forms.SendKeys]::SendWait('{RIGHT 5}')
Start-Sleep 1
Check ((Get-Content "$data\settings.json" -Raw) -match '"Silence":8') 'the slider sets how long the microphone stays on'
Check ($null -ne (Find "Claude's microphone stays on for 8 seconds of silence after Claude's answer. As long as it's on, other sound stays at 15%. Say $([char]0x201C)Hey Claude$([char]0x201D) to go on after that.")) 'and says so'
Press 'Logs'
Start-Sleep 2
Shot 'logs'
Check ($null -ne (Find 'Send by email')) 'the logs open'
Press 'Copy'
Start-Sleep 1
Check ((Get-Clipboard -Raw) -match 'Started 1\.0\.') 'the log is copied'
[Windows.Forms.SendKeys]::SendWait('%{F4}')
Start-Sleep 1

Press 'Check for updates'
Start-Sleep 5
$c = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ProcessIdProperty), $p.Id
$text = [Windows.Automation.AutomationElement]::RootElement.FindFirst('Children', $c).FindAll('Descendants', $c) | ForEach-Object { $_.Current.Name } | Where-Object { $_ -like 'Version 60000 is available.*' } | Select-Object -First 1
Check ($text -match '(?s)Something new.*Another thing' -and $text -notmatch 'old|Personal') "shows what is new ($text)"
Shot 'update'
Start-Sleep 10
Check (-not $p.HasExited -and -not (Test-Path "$data\update")) 'only looks, and downloads nothing yet'
Press 'Update now'
$done = $false
for ($i = 0; $i -lt 90 -and -not $done; $i++) {
  Start-Sleep 1
  $now = Get-Process HeyClaude -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $app -and $_.Id -ne $p.Id }
  $done = $now -and (Get-Item $app).VersionInfo.FileVersion -like '1.0.60000*' -and -not (Test-Path "$data\update")
}
Check $done "updates itself and starts again ($((Get-Item $app).VersionInfo.FileVersion))"
Check (-not (Test-Path "$app.tmp")) 'leaves nothing behind'
Start-Sleep 6
Shot 'updated'
Press 'Check for updates'
Start-Sleep 4
Check ($null -ne (Find 'Version 60000 is the newest.')) 'says when there is nothing newer'
Get-Content "$data\log.txt"
Get-Process HeyClaude -ErrorAction SilentlyContinue | Stop-Process
Stop-Process $server
if ($failed) { exit 1 }
