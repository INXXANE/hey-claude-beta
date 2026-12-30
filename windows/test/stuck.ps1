# Claude ignores the button that turns its microphone off. The music must not go up and down again and again for that.
$ErrorActionPreference = 'Stop'
$env:HEYCLAUDE_TEST_PROCESS = 'msedge'
$env:HEYCLAUDE_TEST_TITLE = 'Stand-in chat'
$failed = $false
$log = "$env:LOCALAPPDATA\HeyClaude\log.txt"
function Check($good, $what) { "$(if ($good) { 'ok      ' } else { 'FAILED  ' }) $what"; if (-not $good) { $script:failed = $true } }
function Title { (Get-Process msedge -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowTitle -like '*Stand-in chat*' } | Select-Object -First 1).MainWindowTitle }
function Wait-Title($word, $seconds) {
  for ($i = 0; $i -lt $seconds * 4; $i++) { if ((Title) -like "*$word*") { return $true }; Start-Sleep -Milliseconds 250 }
  $false
}
function Count($pattern) { @(Select-String -Path $log -Pattern $pattern).Count }
python -c "
import math, struct, wave
w = wave.open('music.wav', 'wb'); w.setparams((1, 2, 16000, 0, 'NONE', ''))
w.writeframes(b''.join(struct.pack('<h', int(500 * math.sin(i / 9))) for i in range(160000)))"
$music = Start-Process powershell -ArgumentList '-Command', "`$p = New-Object Media.SoundPlayer '$pwd\music.wav'; `$p.PlayLooping(); Start-Sleep 600" -PassThru
$edge = @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
$page = 'file:///' + (Resolve-Path windows/test/always.html).Path.Replace('\', '/') + '#stuck'
Start-Process $edge "--app=$page", "--user-data-dir=$env:TEMP\edge-stuck", '--no-first-run', '--window-size=900,700', '--use-fake-ui-for-media-stream', '--autoplay-policy=no-user-gesture-required'
Start-Process out/HeyClaude.exe -ArgumentList '--test-train', 'windows\test\train.wav' -Wait
$app = Start-Process out/HeyClaude.exe -ArgumentList '--quiet' -PassThru
Start-Sleep 15
foreach ($try in 1..3) {
  Start-Process python -ArgumentList 'windows\test\say.py', 'windows\test\yes0.wav' -NoNewWindow -Wait
  if (Wait-Title 'ON 1' 10) { break }
}
Check ((Title) -like '*ON 1*') "the phrase starts a call ($(Title))"
Check (Wait-Title 'IGNORED 1' 60) "Claude ignores the button ($(Title))"
Start-Sleep 8
$before = Count 'Turned down'
Check (Wait-Title 'IGNORED 2' 60) "the app tries it again later ($(Title))"
Check (Wait-Title 'MUTED' 60) "and then it works ($(Title))"
Check ((Count 'Turned down') -eq $before) "the music stays as it is meanwhile ($((Count 'Turned down') - $before) times turned down)"
Check ((Count 'turned on by hand') -eq 0) 'nobody is taken for having turned the microphone on'
Start-Sleep 5
Start-Process out/HeyClaude.exe -ArgumentList '--test-volumes', 'volumes.txt' -Wait
Check ([bool](Select-String -Path volumes.txt -Pattern '^powershell=1\.00' -Quiet)) 'and the music has its volume'
Get-Content volumes.txt
Get-Content $log | Select-Object -Last 90
Get-Process msedge -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Stop-Process $app, $music -ErrorAction SilentlyContinue
if ($failed) { exit 1 }
