"""Generate a synthetic, non-copyrighted melody and an excerpt for fingerprint tests."""
import array
import math
import random
import sys
import wave
from pathlib import Path

out = Path(sys.argv[1]); out.mkdir(parents=True, exist_ok=True)
rate = 11025
rng = random.Random(42)
notes = [rng.choice([48, 50, 52, 55, 57, 60, 62, 64, 67, 69, 72]) for _ in range(160)]
samples = array.array('h')
for n in range(rate * 40):
    t = n / rate
    beat = int(t / .25); phase = t % .25
    f = 440 * 2 ** ((notes[beat] - 69) / 12)
    env = min(1, phase * 45) * min(1, (.25 - phase) * 25)
    v = math.sin(2 * math.pi * f * t) + .4 * math.sin(4 * math.pi * f * t) + .2 * math.sin(6 * math.pi * f * t)
    samples.append(int(11000 * env * v))
def save(name, data):
    with wave.open(str(out / name), 'wb') as f:
        f.setnchannels(1); f.setsampwidth(2); f.setframerate(rate); f.writeframes(data.tobytes())
save('Artist - Test.wav', samples)
save('excerpt.wav', samples[rate * 12:rate * 24])
save('live.wav', samples[rate * 12:rate * 28])
