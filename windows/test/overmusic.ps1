# "Hey Claude" while loud music comes out of the speakers: first with the app as it was before, then as it is.
$ErrorActionPreference = 'Stop'
$env:HEYCLAUDE_TEST_PROCESS = 'msedge'
$env:HEYCLAUDE_TEST_TITLE = 'Stand-in chat'
$log = "$env:LOCALAPPDATA\HeyClaude\log.txt"
python windows/test/music.py loud.wav 24
Start-Process out/HeyClaude.exe -ArgumentList '--test-train', 'windows\test\train.wav' -Wait
function Round([string]$off) {
  $env:HEYCLAUDE_TEST_NO_TAP = $off
  $music = Start-Process powershell -ArgumentList '-Command', "`$p = New-Object Media.SoundPlayer '$pwd\loud.wav'; `$p.PlayLooping(); Start-Sleep 600" -PassThru
  $app = Start-Process out/HeyClaude.exe -ArgumentList '--quiet' -PassThru
  Start-Sleep 20
  $before = @(Select-String -Path $log -Pattern 'Starting Claude by').Count
  $falsely = $before - $script:heard
  foreach ($i in 0..3) {
    python windows/test/say.py "windows\test\yes$i.wav"
    Start-Sleep 3
    # After the phrase it waits for Claude, which isn't here, and hears no other one meanwhile.
    for ($w = 0; $w -lt 45 -and @(Select-String -Path $log -Pattern 'Starting Claude by').Count -gt @(Select-String -Path $log -Pattern 'Volume back').Count; $w++) { Start-Sleep 1 }
    Start-Sleep 5
  }
  $script:heard = @(Select-String -Path $log -Pattern 'Starting Claude by').Count
  Stop-Process $app, $music
  Start-Sleep 2
  "heard $($script:heard - $before) of 4, and $falsely times without the phrase"
  $script:result = $script:heard - $before
  $script:wrong = $falsely
}
$script:heard = if (Test-Path $log) { @(Select-String -Path $log -Pattern 'Starting Claude by').Count } else { 0 }
$start = if (Test-Path $log) { @(Get-Content $log).Count } else { 0 }
'With the music in it:'
Round '1'
$raw = $script:result
'With the music taken out:'
Round ''
Get-Content $log | Select-Object -Skip $start
if (-not (Select-String -Path $log -Pattern 'Taking the sound of' -Quiet)) { 'FAILED   the music is taken out'; exit 1 }
if ($script:result -lt 3 -or $script:wrong -gt 0) { 'FAILED   the phrase over music'; exit 1 }
"ok       the phrase is heard over music ($($script:result) of 4, before $raw)"
