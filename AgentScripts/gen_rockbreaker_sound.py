"""Generate loopable diesel engine SFX for the RockBreaker (WAV, 44.1kHz mono 16-bit).

Voice: harmonic stack (saw-ish) + sub sine + AM "chug" + low-passed exhaust noise.
Loops use the extra-tail crossfade trick so sample N-1 flows into sample 0.
"""
import numpy as np
import wave
import os

SR = 44100
XF = int(0.08 * SR)
OUT_DIR = os.path.join(os.path.dirname(__file__), "..", "Assets", "Tools", "SFX", "RockBreaker")
os.makedirs(OUT_DIR, exist_ok=True)
rng = np.random.default_rng(11)


def diesel_voice(duration, f0, chug_hz, chug_depth, noise_amt, sub_amt=0.25,
                 extra_len=XF, drift=1.5, chug_drift=0.15):
    """One engine voice. extra_len>0 appends tail samples for loop crossfade."""
    n = int(SR * duration) + extra_len
    t = np.arange(n) / SR

    # slow RPM wander
    f_inst = f0 + drift * np.sin(2 * np.pi * 0.4 * t) + 0.8 * np.sin(2 * np.pi * 1.7 * t)
    phase = 2 * np.pi * np.cumsum(f_inst) / SR

    voice = np.zeros(n)
    for k in range(1, 9):
        voice += np.sin(k * phase) / (k ** 1.2)
    voice *= 0.20

    # cylinder chug: each firing thumps the amplitude
    chug_phase = 2 * np.pi * (chug_hz * t + chug_drift * np.sin(2 * np.pi * 0.9 * t))
    am = 1.0 - chug_depth * (0.5 + 0.5 * np.sin(chug_phase))
    voice *= am

    # sub rumble
    sub = sub_amt * np.sin(2 * np.pi * (f0 * 0.5) * t)

    # exhaust noise: LOW-pass (moving average keeps lows)
    if noise_amt > 0:
        noise = rng.standard_normal(n)
        kernel = np.ones(220) / 220.0
        exhaust = np.convolve(noise, kernel, mode="same")
        exhaust /= np.max(np.abs(exhaust)) + 1e-9
        voice += exhaust * noise_amt

    sig = voice + sub
    sig /= np.max(np.abs(sig)) + 1e-9
    return sig * 0.8, n


def loopify(sig, file_n):
    """Crossfade the extra tail into the head; return exactly file_n samples."""
    head = sig[:XF].copy()
    tail = sig[file_n:file_n + XF].copy()
    w = np.linspace(0.0, 1.0, XF)
    out = sig[:file_n].copy()
    out[:XF] = tail * (1.0 - w) + head * w
    return out


def write_wav(path, mono):
    pcm = (np.clip(mono, -1, 1) * 32767).astype(np.int16)
    with wave.open(path, "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(SR)
        w.writeframes(pcm.tobytes())
    print("wrote", path, os.path.getsize(path), "bytes")


def env_adsr_like(n, attack=0.05, release=0.15):
    env = np.ones(n)
    a = int(SR * attack); r = int(SR * release)
    env[:a] = np.linspace(0, 1, a)
    env[-r:] = np.linspace(1, 0, r)
    return env


# ---------------- loops ----------------
def make_loop(path, duration, f0, chug, depth, noise):
    file_n = int(SR * duration)
    sig, _ = diesel_voice(duration, f0, chug, depth, noise, extra_len=XF)
    write_wav(path, loopify(sig, file_n))


make_loop(os.path.join(OUT_DIR, "01_engine_idle_loop.wav"), 8.0, 52.0, 11.0, 0.45, 0.05)
make_loop(os.path.join(OUT_DIR, "02_engine_move_loop.wav"), 8.0, 74.0, 16.5, 0.35, 0.09)

# ---------------- engine start (~4.2 s) ----------------
# 0-2.3s: starter motor - accelerating click train + rising whine
# 2.3-4.2s: engine catches, settles toward idle
DUR = 4.2
n = int(SR * DUR)
t = np.arange(n) / SR

sig = np.zeros(n)
catch = int(2.3 * SR)

# starter clicks: impulse train with accelerating rate 9 -> 22 Hz
click_idx = []
rate = 9.0
tt = 0.0
while tt < 2.3:
    click_idx.append(int(tt * SR))
    tt += 1.0 / rate
    rate = min(rate * 1.012, 22.0)
clicks = np.zeros(n)
for i in click_idx:
    if i + 60 < n:
        clicks[i:i + 60] += rng.standard_normal(60) * np.exp(-np.arange(60) / 12.0)
clicks = np.convolve(clicks, np.ones(8) / 8.0, mode="same")
clicks /= np.max(np.abs(clicks)) + 1e-9

# starter whine rising
wph = 2 * np.pi * np.cumsum(160.0 + 260.0 * np.clip(t / 2.3, 0, 1) ** 1.5) / SR
whine = (np.sin(wph) + 0.5 * np.sin(2 * wph)) * 0.08
whine[t > 2.3] = 0.0

# catch: short exhaust puff + engine rise
puff_len = int(0.4 * SR)
puff_t = np.arange(puff_len) / SR
puff = rng.standard_normal(puff_len)
puff = np.convolve(puff, np.ones(30) / 30.0, mode="same")
puff *= np.exp(-puff_t * 6.0)
sig[catch:catch + puff_len] += puff * 0.6

# after catch: idle-ish voice fading in
idle_part, _ = diesel_voice(DUR, 52.0, 11.0, 0.45, 0.05, extra_len=0)
post = np.clip((t - 2.05) / 1.2, 0, 1) ** 1.5  # ramp in after catch
sig += idle_part * post * 0.9

starter_part = (clicks * 0.5 + whine) * np.clip((2.35 - t) / 0.15, 0, 1)
sig += starter_part

sig *= env_adsr_like(n, attack=0.02, release=0.25)
sig /= np.max(np.abs(sig)) + 1e-9
write_wav(os.path.join(OUT_DIR, "03_engine_start.wav"), sig * 0.85)

# ---------------- engine stop (~2.4 s) ----------------
# RPM decay 52 -> 30 Hz, chug slows, amp decays, final clunk
DUR = 2.4
n = int(SR * DUR)
t = np.arange(n) / SR

f_inst = 52.0 * np.exp(-t * 0.55) + 30.0 * (1 - np.exp(-t * 0.55))
phase = 2 * np.pi * np.cumsum(f_inst) / SR
voice = np.zeros(n)
for k in range(1, 8):
    voice += np.sin(k * phase) / (k ** 1.2)
voice *= 0.20
chug_hz = 11.0 * np.exp(-t * 0.8) + 4.0
chug_phase = 2 * np.pi * np.cumsum(chug_hz) / SR
voice *= 1.0 - 0.45 * (0.5 + 0.5 * np.sin(chug_phase))
voice += 0.2 * np.sin(2 * np.pi * np.cumsum(f_inst * 0.5) / SR)

decay = np.exp(-t * 1.1)
sig = voice * decay

# final clunk near the end
clunk_t = int(2.05 * SR)
cl = np.zeros(n)
ct = np.arange(int(0.3 * SR)) / SR
cl[clunk_t:clunk_t + len(ct)] = (np.sin(2 * np.pi * 48 * ct) * np.exp(-ct * 18)
                                 + rng.standard_normal(len(ct)) * np.exp(-ct * 30) * 0.4)
cl /= np.max(np.abs(cl)) + 1e-9
sig += cl * 0.8

sig *= env_adsr_like(n, attack=0.01, release=0.05)
sig /= np.max(np.abs(sig)) + 1e-9
write_wav(os.path.join(OUT_DIR, "04_engine_stop.wav"), sig * 0.85)
