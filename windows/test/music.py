"""Loud music with a singer, as long as asked, for hearing the phrase over it."""
import array, math, random, sys, wave
R = 16000
random.seed(5)
def read(name):
    with wave.open(name) as w:
        return array.array('h', w.readframes(w.getnframes()))
song = [read(f'windows/test/no{i}.wav') for i in range(4)]
voice = [x for part in song for x in part]
out = array.array('h')
chords = [(220, 277.2, 329.6), (196, 246.9, 293.7), (174.6, 220, 261.6), (164.8, 207.7, 246.9)]
for bar in range(int(sys.argv[2])):
    chord = chords[bar // 2 % 4]
    for i in range(R):
        t = i / R
        x = sum(math.sin(2 * math.pi * f * h * t + h) / h for f in chord for h in (1, 2, 3, 5)) * math.exp(-1.5 * t) * 700
        beat = i % 4000
        x += random.gauss(0, 1) * 2500 * math.exp(-beat / (250 if i // 4000 % 2 else 900))
        x += voice[(bar * R + i) % len(voice)] * 0.8
        out.append(max(-32000, min(32000, int(x * 3.5))))
with wave.open(sys.argv[1], 'wb') as w:
    w.setparams((1, 2, R, 0, 'NONE', ''))
    w.writeframes(out.tobytes())
