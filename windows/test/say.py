"""Says recordings one after the other to the app under test, and ends when they are over."""
import os, sys, tempfile, time, wave
sound = b''
for name in sys.argv[1:]:
    with wave.open(name) as w:
        sound += w.readframes(w.getnframes())
path = os.path.join(tempfile.gettempdir(), 'heyclaude-voice.wav')
with wave.open(path + '.new', 'wb') as w:
    w.setparams((1, 2, 16000, 0, 'NONE', ''))
    w.writeframes(sound)
os.replace(path + '.new', path)
time.sleep(len(sound) / 32000 + 0.3)
