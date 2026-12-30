# A whole conversation with a stand-in for Claude, while music plays: the phrase, the answer, and silence.
param([switch]$HideMicrophone) # as on a laptop where Windows doesn't say that Claude is recording
$ErrorActionPreference = 'Stop'
if ($HideMicrophone) { $env:HEYCLAUDE_TEST_HIDE_MICROPHONE = '1' }
$env:HEYCLAUDE_TEST_PROCESS = 'msedge'
$env:HEYCLAUDE_TEST_TITLE = 'Stand-in chat'
$failed = $false
function Check($good, $what) { "$(if ($good) { 'ok      ' } else { 'FAILED  ' }) $what"; if (-not $good) { $script:failed = $true } }
function Volume {
  Start-Process out/HeyClaude.exe -ArgumentList '--test-volumes', 'volumes.txt' -Wait
  $line = Get-Content volumes.txt | Where-Object { $_ -like 'powershell=*' } | Select-Object -First 1
  if ($line) { [double]($line -split '=')[1] } else { -1 }
}
function Title { (Get-Process msedge -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowTitle -like '*Stand-in chat*' } | Select-Object -First 1).MainWindowTitle }
function Wait-Title($word, $seconds) {
  for ($i = 0; $i -lt $seconds * 4; $i++) { if ((Title) -like "*$word*") { return $true }; Start-Sleep -Milliseconds 250 }
  $false
}
python -c "
import math, struct, wave
w = wave.open('music.wav', 'wb'); w.setparams((1, 2, 16000, 0, 'NONE', ''))
w.writeframes(b''.join(struct.pack('<h', int(500 * math.sin(i / 9))) for i in range(160000)))"
function Music { Start-Process powershell -ArgumentList '-Command', "`$p = New-Object Media.SoundPlayer '$pwd\music.wav'; `$p.PlayLooping(); Start-Sleep 600" -PassThru }
$music = Music
$edge = @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
$page = 'file:///' + (Resolve-Path windows/test/conversation.html).Path.Replace('\', '/')
if (-not $HideMicrophone) { $page += '#hand' }
Start-Process $edge "--app=$page", "--user-data-dir=$env:TEMP\edge-talk", '--no-first-run', '--window-size=900,700', '--use-fake-ui-for-media-stream', '--autoplay-policy=no-user-gesture-required'
Start-Process out/HeyClaude.exe -ArgumentList '--test-train', 'windows\test\train.wav' -Wait
# The name that a browser gives a second download.
Copy-Item out/HeyClaude.exe 'out/HeyClaude(2).exe'
$app = Start-Process 'out/HeyClaude(2).exe' -ArgumentList '--quiet' -PassThru
Start-Sleep 12
# The microphone hears only what the speakers play, and that is taken out. So the app adds the user's voice itself.
function Say([string[]]$files) {
  Start-Process python -ArgumentList 'windows\test\say.py', ($files -join ' ') -PassThru -NoNewWindow
}
function Quiet($when) { $v = Volume; Check ($v -gt 0.1 -and $v -lt 0.2) "the music is quiet $when ($v)" }
function Loud($when) { $v = Volume; Check ($v -eq 1) "the music has its volume $when ($v)" }
# On a slow test machine the app looks at Claude's buttons and fades the volume more slowly.
function Soon($when) {
  $clock = [Diagnostics.Stopwatch]::StartNew()
  do { $v = Volume } while ($v -ne 1 -and $clock.Elapsed.TotalSeconds -lt 2)
  Check ($v -eq 1) "the music has its volume $when ($v)"
}
function Phrase {
  foreach ($try in 1..3) {
    (Say 'windows\test\yes0.wav').WaitForExit()
    for ($i = 0; $i -lt 32 -and (Title) -notmatch ' (CONNECTS|ON|ANSWERS)$'; $i++) { Start-Sleep -Milliseconds 250 }
    if ((Title) -like '*CONNECTS*') { Start-Sleep 5; Quiet 'while voice mode connects' }
    for ($i = 0; $i -lt 20 -and (Title) -notmatch ' (ON|ANSWERS)$'; $i++) { Start-Sleep -Milliseconds 250 }
    if ((Title) -match ' (ON|ANSWERS)$') { break }
  }
}
Loud 'before'
Phrase
Check ((Title) -match ' ON|ANSWERS') 'the phrase opens voice mode'
Quiet 'after the phrase'
Check (Wait-Title 'ANSWERS' 10) 'Claude answers'
Start-Sleep 10
Quiet 'in the middle of a long answer'
Check (Wait-Title 'SILENT' 20) 'the long answer is not cut off'
$talk = Say 'windows\test\no1.wav', 'windows\test\no2.wav', 'windows\test\no3.wav'
Start-Sleep 8
Quiet 'while the user talks'
$talk.WaitForExit()
Check ((Title) -notlike '*MUTED*') "the user isn't cut off ($(Title))"
Check (Wait-Title 'DONE' 25) 'Claude replies after thinking'
$clock = [Diagnostics.Stopwatch]::StartNew()
do { $v = Volume } while ($v -ne 1 -and $clock.Elapsed.TotalSeconds -lt 9)
$seconds = $clock.Elapsed.TotalSeconds
Check ($v -eq 1 -and $seconds -gt 2) "the music comes back $([Math]::Round($seconds, 1)) s after the last word"
Check ((Title) -like '*DONE*') "and the microphone is still on ($(Title))"
(Say 'windows\test\no1.wav').WaitForExit()
Quiet 'again when the user goes on'
Check (Wait-Title 'READY' 25) "and Claude can answer ($(Title))"
$clock.Restart()
$muted = Wait-Title 'MUTED' 25
$seconds = $clock.Elapsed.TotalSeconds
Check ((Title) -notlike '*ENDED*') 'the app never ends voice mode'
Check ($muted -and $seconds -gt 12 -and $seconds -lt 22) "the microphone goes off $([Math]::Round($seconds, 1)) s after the last word"
Loud 'right after that'
Check (Wait-Title 'LATE' 20) 'Claude says something by itself'
Check (Wait-Title 'LATE ON' 5) 'its microphone comes on again for that'
Quiet 'then'
Check (Wait-Title 'QUIET ON' 12) 'the microphone stays on until Claude has finished'
$clock.Restart()
$muted = Wait-Title 'LATE MUTED' 12
$seconds = $clock.Elapsed.TotalSeconds
Check ($muted -and $seconds -gt 2 -and $seconds -lt 7) "and goes off $([Math]::Round($seconds, 1)) s after that"
Start-Sleep 1
Loud 'after that'
Phrase
Check ((Title) -match ' ON|ANSWERS') 'the phrase turns the microphone on again'
if (-not $HideMicrophone) {
  Check (Wait-Title 'chat HAND' 30) 'the user turns the microphone off'
  Start-Sleep -Milliseconds 1500
  Soon 'right after that'
  Start-Sleep 2
  Loud 'and still'
  Check (Wait-Title 'HAND DONE' 45) "a microphone that the user turned off stays off ($(Title))"
  Check (Wait-Title 'HUNG UP' 12) 'the user hangs up'
  Start-Sleep 1
  Loud 'while Claude makes a sound for that'
  Start-Sleep 2
  Loud 'and after it'
  Check (Wait-Title 'SHORT ON' 20) 'a short conversation'
  Start-Sleep 3
  Quiet 'in it'
  Check (Wait-Title 'CUT' 10) 'the user hangs up in the middle of it'
  Start-Sleep -Milliseconds 1500
  Soon 'right after that'
  Start-Sleep 2
  Loud 'and still'
  Check (Wait-Title 'chat ON' 20) 'the user turns voice mode on by hand'
  Start-Sleep 3
  Quiet 'as long as that microphone is on'
  Check (Wait-Title 'SILENT' 15) 'Claude answers'
  $clock.Restart()
  Check (Wait-Title 'MUTED' 15) "the microphone goes off after that too"
  Start-Sleep 1
  Loud 'and after that'
  Check (Wait-Title 'BACK ON' 12) 'the user turns it on again while Claude still records'
  Start-Sleep 5
  Quiet 'then too'
  Check (Wait-Title 'MUTED' 25) 'and the microphone goes off by itself again'
}
if ($HideMicrophone) {
  Stop-Process $music
  Check (Wait-Title 'MUTED' 30) 'the conversation ends again'
  Check (Select-String -Path "$env:LOCALAPPDATA\HeyClaude\log.txt" -Pattern 'powershell stopped playing' -Quiet) 'the log says that the music stopped'
  Start-Sleep 2
  $music = Music
  Start-Sleep 8
  $v = Volume
  Check ($v -eq 1) "music that was closed while it was quiet has its volume back too ($v)"
}
# While the app presses Claude's button, Claude is muted for a moment.
Start-Sleep 5
[void](Volume)
Get-Content volumes.txt
Check (-not (Select-String -Path volumes.txt -Pattern 'msedge=.*muted' -Quiet)) 'Claude is not left muted'
Check (Select-String -Path "$env:LOCALAPPDATA\HeyClaude\log.txt" -Pattern 'muted for the button: ([1-9]) of \1 back' -Quiet) 'Claude makes no sound when the app presses its button'
# Claude may answer right after that. The first time a new call is started, where it says nothing yet.
$muted = @(Select-String -Path "$env:LOCALAPPDATA\HeyClaude\log.txt" -Pattern 'back after (\d+) ms' | ForEach-Object { [int]$_.Matches[0].Groups[1].Value } | Select-Object -Skip 1)
Check ($muted.Count -gt 0 -and ($muted | Measure-Object -Maximum).Maximum -lt 2200) "and only briefly, so that Claude's first words are heard ($($muted -join ', ') ms)"
Check (-not (Select-String -Path "$env:LOCALAPPDATA\HeyClaude\log.txt" -Pattern 'Turned down:.*HeyClaude' -Quiet)) 'its own chime keeps its volume'
Get-Content "$env:LOCALAPPDATA\HeyClaude\log.txt" | Select-Object -Last 160
Get-Process msedge -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Stop-Process $app, $music -ErrorAction SilentlyContinue
if ($failed) { exit 1 }
