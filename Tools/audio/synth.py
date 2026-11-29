"""Synthesises every sound and music track of the base audio package.

Everything here is made from scratch (noise, sine waves, filters), so the
results are the project's own work, dedicated to the public domain (CC0) like
the rest of the generated content. No samples from anywhere else are used.

Usage, from the repository root (needs numpy and ffmpeg with libvorbis):

    python Tools/audio/synth.py            # everything
    python Tools/audio/synth.py ui music   # only some groups

Writes Ogg Vorbis files into Assets/StreamingAssets/Packages/core.audio.
The output is deterministic: each sound has its own random seed.

Loops are made seamless by building them only from circular operations
(filtering in the frequency domain, events that wrap around the end), so the
last sample runs straight into the first.
"""
import os
import subprocess
import sys
import tempfile
import wave

import numpy as np

RATE = 44100
OUT = os.path.join("Assets", "StreamingAssets", "Packages", "core.audio")


# ---------------------------------------------------------------------------- basics

def rng(name):
    return np.random.default_rng(abs(hash_name(name)))


def hash_name(name):
    h = 2166136261
    for c in name.encode():
        h = ((h ^ c) * 16777619) & 0xFFFFFFFF
    return h


def seconds(n):
    return int(round(n * RATE))


def timeline(n):
    return np.arange(n) / RATE


def spectrum_filter(x, response):
    """Filters x (1-D or channels x samples) circularly with a gain per frequency: response(freqs) -> gains."""
    n = x.shape[-1]
    f = np.fft.rfftfreq(n, 1.0 / RATE)
    return np.fft.irfft(np.fft.rfft(x, axis=-1) * response(f), n=n, axis=-1)


def lowpass(cut, order=2):
    return lambda f: 1.0 / np.sqrt(1.0 + (f / cut) ** (2 * order))


def highpass(cut, order=2):
    return lambda f: 1.0 / np.sqrt(1.0 + (cut / np.maximum(f, 1e-3)) ** (2 * order))


def bandpass(lo, hi, order=2):
    lp, hp = lowpass(hi, order), highpass(lo, order)
    return lambda f: lp(f) * hp(f)


def peak(centre, q):
    """Resonance around a frequency (a formant, a pipe)."""
    return lambda f: 1.0 / (1.0 + ((f - centre) / (centre / q)) ** 2)


def noise(r, n, colour="white"):
    x = r.standard_normal(n)
    if colour == "white":
        return x
    power = {"pink": 0.5, "brown": 1.0}[colour]
    y = spectrum_filter(x, lambda f: 1.0 / np.maximum(f, 20.0) ** power)
    return y / (np.std(y) + 1e-12)


def slow_random(r, n, hertz):
    """A smooth random curve around 0 (std 1) that changes about `hertz` times a second; periodic over n."""
    y = spectrum_filter(r.standard_normal(n), lowpass(hertz, 2))
    return y / (np.std(y) + 1e-12)


def envelope(n, attack, release, curve=3.0):
    """Attack in seconds then exponential decay over `release` seconds."""
    t = timeline(n)
    a = np.clip(t / max(attack, 1e-4), 0, 1)
    d = np.exp(-curve * np.maximum(t - attack, 0) / max(release, 1e-4))
    return a * d


def fade(x, fin=0.003, fout=0.01):
    n = x.shape[-1]
    a, b = min(seconds(fin), n // 2), min(seconds(fout), n // 2)
    w = np.ones(n)
    if a:
        w[:a] = np.linspace(0, 1, a)
    if b:
        w[-b:] = np.linspace(1, 0, b)
    return x * w


def sine(freq, t, phase=0.0):
    return np.sin(2 * np.pi * freq * t + phase)


def glide(f0, f1, n, shape=1.0):
    """Phase of a sine gliding from f0 to f1 over n samples."""
    k = np.linspace(0, 1, n) ** shape
    freq = f0 + (f1 - f0) * k
    return 2 * np.pi * np.cumsum(freq) / RATE


def add_wrapped(target, sound, at):
    """Adds `sound` (channels x samples) into the loop `target` starting at sample `at`, wrapping round the end."""
    n = target.shape[-1]
    idx = (at + np.arange(sound.shape[-1])) % n
    np.add.at(target, (slice(None), idx), sound) if target.ndim == 2 else np.add.at(target, idx, sound)


def pan(mono, position):
    """Equal-power stereo from mono; position -1 (left) to 1 (right), a number or a curve."""
    a = (np.asarray(position) + 1) * np.pi / 4
    return np.vstack([mono * np.cos(a), mono * np.sin(a)])


def reverb(x, length, decay, wet, r, circular=False, brightness=4000.0):
    """Convolution with a decaying noise tail. x is channels x samples."""
    x = np.atleast_2d(x)
    n_ir = seconds(length)
    tails = []
    for ch in range(x.shape[0]):
        ir = r.standard_normal(n_ir) * np.exp(-6.9 * timeline(n_ir) / decay)
        ir = spectrum_filter(ir, lowpass(brightness, 1))
        ir /= np.sqrt(np.sum(ir ** 2)) + 1e-12
        tails.append(ir)
    if circular:
        n = x.shape[-1]
        out = np.empty_like(x)
        for ch in range(x.shape[0]):
            ir = np.zeros(n)
            ir[: min(n_ir, n)] = tails[ch][: min(n_ir, n)]
            out[ch] = np.fft.irfft(np.fft.rfft(x[ch]) * np.fft.rfft(ir), n=n)
    else:
        n = x.shape[-1] + n_ir
        size = 1 << int(np.ceil(np.log2(n)))
        out = np.empty((x.shape[0], n))
        for ch in range(x.shape[0]):
            out[ch] = np.fft.irfft(np.fft.rfft(x[ch], size) * np.fft.rfft(tails[ch], size), n=size)[:n]
        x = np.pad(x, ((0, 0), (0, n_ir)))
    return x * (1 - wet) + out * wet


def normalise(x, peak_db=-1.0, rms_db=None):
    x = np.asarray(x, dtype=np.float64)
    if rms_db is not None:
        rms = np.sqrt(np.mean(x ** 2)) + 1e-12
        x = x * (10 ** (rms_db / 20) / rms)
    p = np.max(np.abs(x)) + 1e-12
    limit = 10 ** (peak_db / 20)
    if p > limit:
        x = soft_limit(x, limit) if rms_db is not None else x * (limit / p)
    return x


def soft_limit(x, limit):
    return limit * np.tanh(x / limit)


# ---------------------------------------------------------------------------- output

# Sounds this script can make that the package takes from elsewhere instead
# (Kenney's interface sounds, field recordings: see the package's CREDITS.md).
# They are still synthesised, to keep every seed the same, but not written.
REPLACED = {
    "sounds/ui/click-1.ogg", "sounds/ui/click-2.ogg", "sounds/ui/click-3.ogg", "sounds/ui/hover.ogg", "sounds/ui/slider.ogg",
    "sounds/ui/toggle-on.ogg", "sounds/ui/toggle-off.ogg", "sounds/ui/select.ogg", "sounds/ui/open.ogg", "sounds/ui/close.ogg",
    "sounds/ui/error.ogg", "sounds/ui/notify-info.ogg", "sounds/ui/notify-notable.ogg",
    "ambience/water.ogg", "ambience/birds.ogg", "ambience/insects.ogg",
}


def write(path, x, quality=4):
    """Writes x (mono 1-D or channels x samples, -1..1) as Ogg Vorbis at OUT/path."""
    if path in REPLACED:
        return
    x = np.atleast_2d(np.asarray(x, dtype=np.float64))
    pcm = (np.clip(x, -1, 1) * 32767).astype("<i2").T.copy()
    full = os.path.join(OUT, path)
    os.makedirs(os.path.dirname(full), exist_ok=True)
    with tempfile.TemporaryDirectory() as tmp:
        wav = os.path.join(tmp, "x.wav")
        with wave.open(wav, "wb") as w:
            w.setnchannels(x.shape[0])
            w.setsampwidth(2)
            w.setframerate(RATE)
            w.writeframes(pcm.tobytes())
        subprocess.run(["ffmpeg", "-v", "error", "-y", "-i", wav, "-c:a", "libvorbis", "-q:a", str(quality),
                        "-map_metadata", "-1", "-fflags", "+bitexact", "-flags:a", "+bitexact", full], check=True)
    print(f"  {path}  {x.shape[-1] / RATE:.1f} s")


# ---------------------------------------------------------------------------- instruments

def mallet(freq, duration, r=None, brightness=1.0, partials=((1.0, 1.0, 1.0), (3.93, 0.35, 2.4), (9.2, 0.12, 5.0))):
    """A struck bar (marimba, glockenspiel): a few inharmonic partials that die away, higher ones faster."""
    n = seconds(duration)
    t = timeline(n)
    out = np.zeros(n)
    for ratio, amp, speed in partials:
        f = freq * ratio
        if f > RATE * 0.45:
            continue
        out += amp * (brightness if ratio > 1 else 1.0) * sine(f, t) * np.exp(-speed * 6.0 * t / duration)
    out *= np.clip(t / 0.0015, 0, 1)
    return out


def tick(freq, duration, r, noise_amount=0.5):
    n = seconds(duration)
    t = timeline(n)
    body = sine(freq, t) * np.exp(-t / (duration / 5))
    click = spectrum_filter(r.standard_normal(n), bandpass(freq * 0.8, freq * 3)) * np.exp(-t / 0.0015)
    return fade(body + noise_amount * click / (np.max(np.abs(click)) + 1e-9), 0.0005, 0.003)


def chord(*voices):
    n = max(len(v) for _, v in voices)
    out = np.zeros(n)
    for start, v in voices:
        s = seconds(start)
        m = min(len(v), n - s)
        if m > 0:
            out[s:s + m] += v[:m]
    return out


def sequence(parts, total=None):
    """parts: list of (start seconds, mono signal)."""
    end = max(seconds(s) + len(v) for s, v in parts)
    out = np.zeros(total and seconds(total) or end)
    for s, v in parts:
        i = seconds(s)
        m = min(len(v), len(out) - i)
        out[i:i + m] += v[:m]
    return out


# ---------------------------------------------------------------------------- interface

def make_ui():
    print("interface")
    for i, f in enumerate([1750, 1900, 2080]):
        r = rng(f"click{i}")
        x = chord((0, mallet(f, 0.06, r, brightness=0.6) * 0.7), (0, tick(f * 1.6, 0.012, r, 0.8) * 0.4))
        write(f"sounds/ui/click-{i + 1}.ogg", normalise(fade(x), -6))

    r = rng("hover")
    write("sounds/ui/hover.ogg", normalise(tick(3200, 0.02, r, 0.4), -14))

    r = rng("slider")
    write("sounds/ui/slider.ogg", normalise(tick(2600, 0.014, r, 0.3), -12))

    on = sequence([(0, mallet(1319, 0.12)), (0.055, mallet(1760, 0.18))])
    write("sounds/ui/toggle-on.ogg", normalise(fade(on), -6))
    off = sequence([(0, mallet(1760, 0.12)), (0.055, mallet(1319, 0.18))])
    write("sounds/ui/toggle-off.ogg", normalise(fade(off), -7))

    write("sounds/ui/select.ogg", normalise(fade(chord((0, mallet(1175, 0.2)), (0.01, 0.4 * mallet(1760, 0.16)))), -7))

    for name, up in (("open", True), ("close", False)):
        r = rng(name)
        n = seconds(0.32)
        t = timeline(n)
        lo, hi = (500, 3500) if up else (3500, 500)
        x = r.standard_normal(n)
        # A sweep made of three overlapping bands fading into one another.
        bands = [spectrum_filter(x, peak(lo + (hi - lo) * k, 3)) for k in (0.0, 0.5, 1.0)]
        k = t / t[-1]
        swoosh = bands[0] * np.clip(1 - 2 * k, 0, 1) + bands[1] * (1 - np.abs(2 * k - 1)) + bands[2] * np.clip(2 * k - 1, 0, 1)
        swoosh *= np.sin(np.pi * k) ** 2
        swoosh /= np.max(np.abs(swoosh)) + 1e-9
        bell = mallet(1568 if up else 1047, 0.3, brightness=0.5)
        x = chord((0, 0.35 * swoosh), (0.12 if up else 0.0, 0.5 * bell))
        write(f"sounds/ui/{name}.ogg", normalise(fade(x), -8))

    write("sounds/ui/notify-info.ogg", normalise(fade(mallet(1047, 0.5, brightness=0.5)), -8))
    write("sounds/ui/notify-notable.ogg", normalise(fade(sequence([(0, mallet(784, 0.4)), (0.12, mallet(1047, 0.6))])), -6))
    warn = sequence([(0, mallet(440, 0.35, partials=((1, 1, 1), (2.0, 0.3, 2), (3.0, 0.15, 3)))),
                     (0.16, mallet(330, 0.5, partials=((1, 1, 1), (2.0, 0.3, 2), (3.0, 0.15, 3))))])
    write("sounds/ui/notify-warning.ogg", normalise(fade(warn), -4))
    pulses = []
    for i in range(3):
        tone = chord((0, mallet(660, 0.22, partials=((1, 1, 0.8), (2, 0.4, 1.5), (3, 0.2, 2)))),
                     (0, mallet(880, 0.22, partials=((1, 1, 0.8), (2, 0.4, 1.5)))))
        pulses.append((i * 0.17, tone))
    write("sounds/ui/notify-critical.ogg", normalise(fade(sequence(pulses)), -3))

    r = rng("error")
    t = timeline(seconds(0.09))
    thud = spectrum_filter(np.sign(sine(170, t)) * np.exp(-t / 0.03), lowpass(900, 2))
    write("sounds/ui/error.ogg", normalise(fade(sequence([(0, thud), (0.11, thud)])), -6))


# ---------------------------------------------------------------------------- city actions

def make_city():
    print("city")
    for v in range(2):
        r = rng(f"road{v}")
        n = seconds(0.9)
        t = timeline(n)
        gravel = spectrum_filter(r.standard_normal(n), bandpass(400, 4000)) * envelope(n, 0.01, 0.55, 4)
        grains = np.zeros(n)
        for _ in range(60):
            at = int(r.uniform(0, 0.5) * RATE)
            g = tick(r.uniform(1500, 5000), 0.01, r, 1.0) * r.uniform(0.2, 1)
            grains[at:at + len(g)] += g[: n - at]
        thump = sine(62 + 10 * v, t) * np.exp(-t / 0.09) + 0.5 * sine(110, t) * np.exp(-t / 0.05)
        compactor = spectrum_filter(r.standard_normal(n), lowpass(300, 2)) * np.exp(-((t - 0.35) / 0.12) ** 2)
        x = 0.5 * gravel / np.max(np.abs(gravel)) + 0.25 * grains + 0.9 * thump + 0.4 * compactor / (np.max(np.abs(compactor)) + 1e-9)
        x = reverb(x, 0.6, 0.4, 0.15, r)[0]
        write(f"sounds/city/road-build-{v + 1}.ogg", normalise(fade(x, 0.001, 0.05), -2))

    r = rng("bulldoze")
    n = seconds(1.4)
    x = np.zeros(n)
    for _ in range(14):
        at = int(r.uniform(0, 0.9) * RATE)
        m = seconds(0.35)
        hit = spectrum_filter(r.standard_normal(m), lowpass(r.uniform(900, 2500), 2)) * envelope(m, 0.002, 0.25, 5)
        hit += 0.6 * sine(r.uniform(50, 90), timeline(m)) * np.exp(-timeline(m) / 0.08)
        x[at:at + m] += r.uniform(0.3, 1.0) * hit[: n - at]
    rumble = spectrum_filter(r.standard_normal(n), lowpass(160, 2)) * envelope(n, 0.05, 1.0, 3)
    x += 2.0 * rumble / (np.max(np.abs(rumble)) + 1e-9)
    write("sounds/city/bulldoze.ogg", normalise(fade(reverb(x, 0.8, 0.5, 0.2, r)[0], 0.001, 0.08), -2))

    for v in range(2):
        r = rng(f"terraform{v}")
        n = seconds(0.6)
        t = timeline(n)
        dirt = spectrum_filter(r.standard_normal(n), bandpass(250, 2200)) * envelope(n, 0.03, 0.4, 4)
        scrape = spectrum_filter(r.standard_normal(n), bandpass(1500, 5000)) * np.exp(-((t - 0.08) / 0.05) ** 2)
        x = dirt / np.max(np.abs(dirt)) + 0.3 * scrape / (np.max(np.abs(scrape)) + 1e-9) + 0.4 * sine(80, t) * np.exp(-t / 0.06)
        write(f"sounds/city/terraform-{v + 1}.ogg", normalise(fade(x, 0.002, 0.05), -4))


# ---------------------------------------------------------------------------- the other build actions

def make_actions():
    """One short sound for each kind of building work besides roads, demolition and terraforming."""
    print("build actions")

    # Zoning and areas: a brush of paint on a plan.
    r = rng("zone")
    n = seconds(0.28)
    t = timeline(n)
    brush = spectrum_filter(r.standard_normal(n), bandpass(900, 4200, 1)) * np.sin(np.pi * t / t[-1]) ** 2
    pop = np.sin(glide(520, 760, n)) * np.exp(-t / 0.05)
    x = 0.5 * brush / np.max(np.abs(brush)) + 0.5 * pop
    write("sounds/city/zone.ogg", normalise(fade(x, 0.004, 0.04), -8))

    # Anything built: two hammer blows on timber.
    r = rng("build")
    blows = []
    for k, at in enumerate((0.0, 0.17)):
        m = seconds(0.2)
        tt = timeline(m)
        knock = spectrum_filter(r.standard_normal(m), bandpass(500, 2600)) * np.exp(-tt / 0.012)
        body = sine(190 + 25 * k, tt) * np.exp(-tt / 0.04) + 0.5 * sine(470, tt) * np.exp(-tt / 0.025)
        blows.append((at, 0.7 * knock / np.max(np.abs(knock)) + body))
    write("sounds/city/build.ogg", normalise(fade(reverb(sequence(blows), 0.5, 0.35, 0.15, r)[0], 0.001, 0.05), -4))

    # A public service opens: a thud, then two warm notes going up.
    r = rng("service")
    tt = timeline(seconds(0.25))
    thud = sine(75, tt) * np.exp(-tt / 0.05)
    x = sequence([(0, thud), (0.06, 0.6 * mallet(587, 0.4, brightness=0.5)), (0.17, 0.6 * mallet(880, 0.55, brightness=0.5))])
    write("sounds/city/service.ogg", normalise(fade(reverb(x, 0.6, 0.4, 0.18, r)[0], 0.001, 0.08), -5))

    # Utilities: a length of pipe laid down, and a spanner on it.
    r = rng("utility")
    pipe = mallet(310, 0.45, partials=((1.0, 1.0, 1.2), (2.76, 0.6, 2.0), (5.4, 0.3, 3.5)))
    spanner = mallet(1480, 0.18, partials=((1.0, 0.6, 2.0), (2.76, 0.3, 4.0)))
    x = sequence([(0, pipe), (0.2, 0.5 * spanner), (0.29, 0.35 * spanner)])
    write("sounds/city/utility.ogg", normalise(fade(reverb(x, 0.5, 0.35, 0.15, r)[0], 0.001, 0.06), -6))

    # Transit: the two soft notes before a stop is called.
    r = rng("transit")
    x = sequence([(0, mallet(784, 0.45, brightness=0.35)), (0.19, mallet(659, 0.65, brightness=0.35))])
    write("sounds/city/transit.ogg", normalise(fade(reverb(x, 0.7, 0.5, 0.2, r)[0], 0.002, 0.1), -6))

    # Something taken away that is no building: a soft falling pop.
    r = rng("remove")
    n = seconds(0.22)
    t = timeline(n)
    drop = np.sin(glide(640, 220, n)) * np.exp(-t / 0.07)
    grit = spectrum_filter(r.standard_normal(n), bandpass(300, 1800)) * np.exp(-t / 0.05)
    x = drop + 0.35 * grit / np.max(np.abs(grit))
    write("sounds/city/remove.ogg", normalise(fade(x, 0.002, 0.04), -7))


# ---------------------------------------------------------------------------- sirens and bells

def siren_tone(freq):
    """A siren's horn speaker following a frequency curve (Hz per sample) round a loop."""
    # Stretched a little so a whole number of cycles fits: the loop's end runs into its start.
    cycles = np.sum(freq) / RATE
    phase = 2 * np.pi * np.cumsum(freq * (np.round(cycles) / cycles)) / RATE
    x = sum(np.sin(k * phase) / k ** 1.4 for k in range(1, 6))
    return spectrum_filter(x, bandpass(400, 3800, 1))


def make_alerts():
    print("sirens and bells")
    # Two tones, high and low, half a second each: the siren of most of the world's emergency vehicles.
    n = seconds(2.0)
    t = timeline(n)
    step = 0.5 + 0.5 * np.tanh(np.sin(2 * np.pi * t / 1.0) * 14)
    two = siren_tone(450 + 150 * step)
    write("sounds/alerts/siren.ogg", normalise(two, -6, rms_db=-16))

    # A wail, sweeping up and down: the police's.
    n = seconds(4.0)
    t = timeline(n)
    wail = siren_tone(620 + 680 * (0.5 - 0.5 * np.cos(2 * np.pi * t / 4.0)))
    write("sounds/alerts/siren-wail.ogg", normalise(wail, -6, rms_db=-16))

    # A level crossing's bell, struck two and a half times a second.
    r = rng("crossing-bell")
    n = seconds(2.0)
    x = np.zeros(n)
    strike = mallet(988, 1.1, partials=((1.0, 1.0, 1.0), (2.4, 0.55, 1.5), (3.9, 0.3, 2.2), (6.1, 0.15, 3.5)))
    for k in range(5):
        add_wrapped(x, strike * (1.0 if k % 2 == 0 else 0.85), int(k * 0.4 * RATE))
    x = reverb(x, 0.4, 0.3, 0.1, r, circular=True)
    write("sounds/alerts/crossing-bell.ogg", normalise(x, -4, rms_db=-18))


# ---------------------------------------------------------------------------- ambience loops

LOOP = 32.0


def stereo_noise(r, n, colour, spread=0.6):
    """Two partly independent noises, for width."""
    common = noise(r, n, colour)
    return np.vstack([common * (1 - spread) + noise(r, n, colour) * spread,
                      common * (1 - spread) + noise(r, n, colour) * spread])


def make_wind():
    r = rng("wind")
    n = seconds(LOOP)
    base = stereo_noise(r, n, "pink", 0.8)
    # Three colours of wind mixed by the strength of the gusts: stronger gusts are brighter.
    soft = spectrum_filter(base, bandpass(80, 500, 1))
    mid = spectrum_filter(base, bandpass(150, 1200, 1))
    hard = spectrum_filter(base, bandpass(300, 2600, 1))
    gust = 0.5 + 0.5 * np.tanh(slow_random(r, n, 0.12) * 0.9)
    whistle_curve = np.clip(slow_random(r, n, 0.05), 0, None)
    whistle = spectrum_filter(base, peak(720, 30)) * whistle_curve * 0.6
    x = soft * (1 - gust) + mid * gust * 0.9 + hard * gust ** 3 * 0.8 + whistle
    x *= 0.55 + 0.45 * gust
    write("ambience/wind.ogg", normalise(x, -2, rms_db=-18))


def make_sea():
    r = rng("sea")
    n = seconds(LOOP)
    t = timeline(n)
    bed = spectrum_filter(stereo_noise(r, n, "pink", 0.7), bandpass(60, 2500, 1))
    x = bed * 0.35
    # Waves: a swell of low noise rising to a crash of bright foam, then the wash running back.
    times = np.sort(r.uniform(0, LOOP, 5))
    for k, at in enumerate(times):
        m = seconds(r.uniform(6, 9))
        tt = timeline(m)
        crest = r.uniform(0.35, 0.5) * tt[-1]
        swell = np.exp(-((tt - crest) / (crest * 0.6)) ** 2)
        wash = np.where(tt > crest, np.exp(-(tt - crest) / r.uniform(1.2, 2.2)), 0) * (tt > crest)
        foam = spectrum_filter(r.standard_normal((2, m)), bandpass(700, 9000, 1))
        body = spectrum_filter(r.standard_normal((2, m)), bandpass(80, 900, 1))
        wave_ = body * swell * 0.8 + foam * (wash * 0.9 + swell ** 6 * 0.4)
        wave_ *= r.uniform(0.6, 1.0)
        wave_ = wave_ * np.vstack([np.full(m, 1 + 0.3 * r.uniform(-1, 1)), np.full(m, 1 + 0.3 * r.uniform(-1, 1))])
        add_wrapped(x, wave_ / (np.std(wave_) + 1e-9) * 0.5, seconds(at))
    write("ambience/sea.ogg", normalise(x, -2, rms_db=-17))


def make_water():
    r = rng("water")
    n = seconds(LOOP)
    x = spectrum_filter(stereo_noise(r, n, "pink", 0.8), bandpass(150, 3500, 1)) * 0.5
    # Babble: hundreds of tiny resonant bubbles, each a short rising tone.
    for _ in range(1800):
        m = seconds(r.uniform(0.015, 0.05))
        f0 = r.uniform(300, 1600)
        ph = glide(f0, f0 * r.uniform(1.2, 1.8), m, 0.7)
        b = np.sin(ph) * envelope(m, 0.002, m / RATE, 4)
        add_wrapped(x, pan(b * r.uniform(0.05, 0.25), r.uniform(-0.8, 0.8)), int(r.uniform(0, n)))
    x = reverb(x, 0.5, 0.35, 0.25, r, circular=True)
    write("ambience/water.ogg", normalise(x, -2, rms_db=-19))


def bird_phrase(r, kind=None):
    """A short song: notes made of fast pitch sweeps with a little vibrato."""
    kind = kind if kind is not None else r.integers(0, 4)
    parts = []
    t0 = 0.0
    base = r.uniform(2500, 4500)
    count = r.integers(3, 9)
    for i in range(count):
        dur = r.uniform(0.04, 0.14) if kind != 2 else 0.06
        m = seconds(dur)
        if kind == 0:      # falling whistles
            f0, f1 = base * r.uniform(1.0, 1.3), base * r.uniform(0.6, 0.85)
        elif kind == 1:    # rising and falling chips
            f0, f1 = base * 0.8, base * (1.3 if i % 2 else 0.9)
        elif kind == 2:    # trill on one pitch
            f0 = f1 = base * (1 + 0.05 * (i % 2))
        else:              # wandering song
            f0, f1 = base * r.uniform(0.7, 1.3), base * r.uniform(0.7, 1.3)
        ph = glide(f0, f1, m, r.uniform(0.5, 2)) + 0.3 * np.sin(2 * np.pi * r.uniform(30, 70) * timeline(m))
        note = (np.sin(ph) + 0.15 * np.sin(2 * ph)) * np.sin(np.pi * np.linspace(0, 1, m)) ** 1.5
        parts.append((t0, note))
        t0 += dur + (r.uniform(0.02, 0.08) if kind != 2 else 0.015)
    return sequence(parts)


def make_birds():
    r = rng("birds")
    n = seconds(LOOP)
    leaves = spectrum_filter(stereo_noise(r, n, "pink", 0.9), bandpass(1500, 9000, 1))
    leaves *= 0.4 + 0.6 * np.clip(0.5 + 0.5 * slow_random(r, n, 0.2), 0, 1)
    x = leaves * 0.25
    for _ in range(70):
        song = bird_phrase(r)
        distance = r.uniform(0.15, 1.0)
        song = spectrum_filter(song, lowpass(9000 - 5000 * (1 - distance), 1)) * distance
        add_wrapped(x, pan(song * 0.5, r.uniform(-0.9, 0.9)), int(r.uniform(0, n)))
    x = reverb(x, 1.2, 0.8, 0.2, r, circular=True, brightness=6000)
    write("ambience/birds.ogg", normalise(x, -2, rms_db=-21))
    for v in range(3):
        rr = rng(f"bird-detail{v}")
        song = np.concatenate([bird_phrase(rr, v), np.zeros(seconds(0.1)), bird_phrase(rr, v)])
        write(f"ambience/birds-detail-{v + 1}.ogg", normalise(fade(reverb(song, 0.8, 0.6, 0.15, rr)[0], 0.002, 0.1), -3))


def make_insects():
    r = rng("insects")
    n = seconds(LOOP)
    t = timeline(n)
    air = spectrum_filter(stereo_noise(r, n, "pink", 0.9), bandpass(100, 1500, 1)) * 0.15
    x = air.copy()
    for k in range(9):
        f = r.uniform(3800, 5200)
        rate = r.uniform(2.2, 3.5)      # chirps per second
        pulses = r.integers(2, 5)
        phase = r.uniform(0, 1)
        # One chirp = a few 15 ms pulses; the chirp rate is made periodic over the loop.
        cycles = max(1, round(rate * LOOP))
        pos = (t * cycles / LOOP + phase) % 1.0 / (cycles / LOOP)   # seconds since this chirp began
        gate = np.zeros(n)
        for p in range(pulses):
            s = p * 0.033
            gate += np.clip(1 - np.abs((pos - s - 0.008) / 0.008), 0, 1)
        cricket = sine(f, t) * gate * r.uniform(0.15, 0.4)
        x += pan(cricket, r.uniform(-0.9, 0.9))
    x = reverb(x, 1.0, 0.7, 0.3, r, circular=True, brightness=7000)
    write("ambience/insects.ogg", normalise(x, -2, rms_db=-22))
    r = rng("frog")
    croaks = []
    for i in range(3):
        m = seconds(0.25)
        tt = timeline(m)
        buzz = np.sign(sine(r.uniform(90, 120), tt)) * (0.5 + 0.5 * sine(r.uniform(18, 24), tt))
        croaks.append((i * 0.32, spectrum_filter(buzz, bandpass(200, 1400)) * np.sin(np.pi * tt / tt[-1])))
    write("ambience/insects-detail.ogg", normalise(fade(sequence(croaks)), -4))


VOWELS = [(730, 1090, 2440), (270, 2290, 3010), (530, 1840, 2480), (570, 840, 2410), (300, 870, 2240), (660, 1720, 2410), (440, 1020, 2240)]


def voice(r, n):
    """One far-away voice: a buzzing throat through mouth resonances that change every syllable."""
    t = timeline(n)
    female = r.uniform() < 0.5
    f0 = (r.uniform(170, 240) if female else r.uniform(95, 140)) * (1 + 0.12 * slow_random(r, n, 1.5))
    phase = 2 * np.pi * np.cumsum(f0) / RATE
    buzz = sum(np.sin(k * phase) / k for k in range(1, 30) if k * f0.max() < 6000)
    # Talking in bursts with pauses, about five syllables a second.
    talk = np.clip(slow_random(r, n, 0.4) + 0.3, 0, None)
    syll = np.clip(np.sin(2 * np.pi * np.cumsum(4.5 + slow_random(r, n, 1)) / RATE), 0, None)
    amp = np.clip(talk, 0, 1) * syll
    # Vowel per syllable, applied frame by frame.
    hop, size = 512, 2048
    frames = (n - size) // hop
    out = np.zeros(n)
    window = np.hanning(size)
    freqs = np.fft.rfftfreq(size, 1 / RATE)
    vowel = VOWELS[r.integers(len(VOWELS))]
    scale = 1.15 if female else 1.0
    for i in range(frames):
        s = i * hop
        if i % int(RATE / hop / 4.5) == 0:
            vowel = VOWELS[r.integers(len(VOWELS))]
        shape = sum(g / (1 + ((freqs - fm * scale) / (fm * scale / q)) ** 2) for fm, g, q in zip(vowel, (1, 0.6, 0.3), (8, 10, 12)))
        seg = np.fft.irfft(np.fft.rfft(buzz[s:s + size] * window) * shape, n=size)
        out[s:s + size] += seg
    return out * amp


def make_crowd():
    r = rng("crowd")
    n = seconds(LOOP)
    x = np.zeros((2, n))
    for k in range(26):
        v = voice(r, n)
        v = np.roll(v, int(r.uniform(0, n)))
        v = spectrum_filter(v, lowpass(r.uniform(1800, 3500), 1)) * r.uniform(0.3, 1.0)
        x += pan(v, r.uniform(-0.9, 0.9))
    steps = np.zeros((2, n))
    for _ in range(int(LOOP * 6)):
        m = seconds(0.03)
        st = spectrum_filter(r.standard_normal(m), bandpass(300, 3000)) * envelope(m, 0.001, 0.03, 5)
        add_wrapped(steps, pan(st * r.uniform(0.02, 0.08), r.uniform(-1, 1)), int(r.uniform(0, n)))
    x = x / (np.std(x) + 1e-9) + steps / (np.std(steps) + 1e-9) * 0.25
    x = reverb(x, 1.4, 1.0, 0.45, r, circular=True, brightness=3500)
    write("ambience/crowd.ogg", normalise(x, -2, rms_db=-20))


def car_pass(r, duration, closeness):
    """A car passing by: tyre roar and engine, louder and higher as it comes, lower as it goes."""
    m = seconds(duration)
    t = timeline(m)
    centre = duration / 2
    speed = r.uniform(10, 18)
    d = np.sqrt(((t - centre) * speed) ** 2 + (8 / closeness) ** 2)
    loud = 1 / d
    loud /= loud.max()
    approach = -np.tanh((t - centre) * speed / 15)
    doppler = 1 + 0.06 * approach
    tyre = spectrum_filter(r.standard_normal(m), bandpass(200, 2500, 1))
    rumble = spectrum_filter(r.standard_normal(m), lowpass(220, 2))
    f_engine = r.uniform(35, 60) * doppler
    engine = np.zeros(m)
    phase = 2 * np.pi * np.cumsum(f_engine) / RATE
    for k in range(1, 8):
        engine += np.sin(k * phase) / k
    engine = spectrum_filter(engine, lowpass(600, 2))
    car = tyre / np.std(tyre) * 0.6 + rumble / np.std(rumble) * 0.5 + engine / np.std(engine) * 0.35
    car = spectrum_filter(car * loud, lowpass(1500 + 6000 * closeness, 1))
    direction = r.choice([-1, 1])
    return pan(car * loud.max(), direction * np.clip((t - centre) * speed / 25, -0.9, 0.9))


def make_traffic():
    r = rng("traffic")
    n = seconds(LOOP)
    hum = spectrum_filter(stereo_noise(r, n, "brown", 0.6), bandpass(40, 900, 1))
    hum *= 0.8 + 0.2 * slow_random(r, n, 0.1)
    x = hum / np.std(hum) * 0.35
    for _ in range(34):
        car = car_pass(r, r.uniform(4, 7), r.uniform(0.15, 1.0))
        add_wrapped(x, car * r.uniform(0.3, 0.8), int(r.uniform(0, n)))
    x = reverb(x, 1.0, 0.7, 0.2, r, circular=True)
    write("ambience/traffic.ogg", normalise(x, -2, rms_db=-18))
    for v, (f1, f2) in enumerate(((415, 520), (350, 440))):
        rr = rng(f"horn{v}")
        m = seconds(0.42 if v == 0 else 0.25)
        tt = timeline(m)
        horn = sum(np.sign(sine(f, tt)) for f in (f1, f2))
        horn = spectrum_filter(horn, bandpass(300, 3000, 1)) * np.clip(tt / 0.01, 0, 1)
        if v == 1:
            horn = np.concatenate([horn, np.zeros(seconds(0.08)), horn])
        write(f"ambience/traffic-detail-{v + 1}.ogg", normalise(fade(reverb(horn, 0.8, 0.6, 0.3, rr)[0], 0.002, 0.15), -4))


def clank(r, freq):
    """A metal hit: inharmonic partials ringing down."""
    m = seconds(1.2)
    t = timeline(m)
    x = np.zeros(m)
    for ratio in (1, 2.76, 5.4, 8.93, 13.3):
        x += sine(freq * ratio * r.uniform(0.98, 1.02), t) * np.exp(-t * r.uniform(3, 9) * ratio ** 0.5) / ratio ** 0.7
    hit = spectrum_filter(r.standard_normal(m), highpass(1500)) * np.exp(-t / 0.004)
    return x + 0.3 * hit


def make_industry():
    r = rng("industry")
    n = seconds(LOOP)
    t = timeline(n)
    mains = 50.0
    hum = sum(sine(mains * k * (1 + 0.0004 * k), t) / k ** 1.3 for k in range(1, 9))
    hum = hum * (0.85 + 0.15 * slow_random(r, n, 0.3))
    whirr = spectrum_filter(stereo_noise(r, n, "pink", 0.5), bandpass(200, 3000, 1))
    whirr *= 0.7 + 0.3 * np.sin(2 * np.pi * round(LOOP * 0.7) * t / LOOP)
    x = pan(hum / np.std(hum) * 0.4, 0) + whirr / np.std(whirr) * 0.3
    beat = LOOP / round(LOOP / 1.35)
    k = 0
    while k * beat < LOOP:
        c = clank(r, r.uniform(180, 260)) * r.uniform(0.15, 0.4)
        add_wrapped(x, pan(c, r.uniform(-0.6, 0.6)), seconds(k * beat + r.uniform(0, 0.05)))
        k += 1
    for _ in range(4):
        m = seconds(r.uniform(0.8, 1.6))
        hiss = spectrum_filter(r.standard_normal(m), highpass(2500)) * np.sin(np.pi * np.linspace(0, 1, m)) ** 0.5
        add_wrapped(x, pan(hiss * 0.3, r.uniform(-0.8, 0.8)), int(r.uniform(0, n)))
    x = reverb(x, 1.5, 1.2, 0.35, r, circular=True, brightness=5000)
    write("ambience/industry.ogg", normalise(x, -2, rms_db=-19))
    rr = rng("industry-detail")
    write("ambience/industry-detail.ogg", normalise(fade(reverb(clank(rr, 140) + 0.6 * clank(rr, 205), 1.2, 1.0, 0.35, rr)[0], 0.001, 0.2), -3))


def gull(r):
    parts = []
    t0 = 0.0
    for _ in range(r.integers(2, 5)):
        m = seconds(r.uniform(0.18, 0.3))
        ph = glide(r.uniform(1600, 2000), r.uniform(900, 1200), m, 0.6)
        call = sum(np.sin(k * ph) * (0.7 ** k) for k in range(1, 6))
        call *= np.sin(np.pi * np.linspace(0, 1, m)) ** 0.6
        parts.append((t0, spectrum_filter(call, bandpass(700, 6000))))
        t0 += m / RATE + r.uniform(0.05, 0.12)
    return sequence(parts)


def make_sea_details():
    for v in range(2):
        r = rng(f"gull{v}")
        write(f"ambience/sea-detail-{v + 1}.ogg", normalise(fade(reverb(gull(r), 1.0, 0.8, 0.25, r)[0], 0.002, 0.2), -4))


def make_water_details():
    for v in range(2):
        r = rng(f"plop{v}")
        m = seconds(0.35)
        t = timeline(m)
        ph = glide(r.uniform(250, 350), r.uniform(800, 1100), m, 0.4)
        plop = np.sin(ph) * np.exp(-t / 0.05)
        splash = spectrum_filter(r.standard_normal(m), bandpass(1500, 8000)) * np.exp(-t / 0.08)
        write(f"ambience/water-detail-{v + 1}.ogg", normalise(fade(plop + 0.2 * splash), -5))


def make_rain():
    r = rng("rain")
    n = seconds(LOOP)
    hiss = spectrum_filter(stereo_noise(r, n, "pink", 0.9), bandpass(400, 9000, 1))
    hiss *= 0.85 + 0.15 * slow_random(r, n, 0.3)
    x = hiss / np.std(hiss) * 0.5
    # Drops on roofs, leaves and puddles: thousands of tiny clicks and plinks.
    for _ in range(int(LOOP * 220)):
        m = seconds(r.uniform(0.004, 0.02))
        tt = timeline(m)
        if r.uniform() < 0.15:
            drop = np.sin(glide(r.uniform(900, 2500), r.uniform(1500, 4000), m)) * np.exp(-tt / 0.004)
        else:
            drop = r.standard_normal(m) * np.exp(-tt / 0.002)
        add_wrapped(x, pan(drop * r.uniform(0.02, 0.15), r.uniform(-1, 1)), int(r.uniform(0, n)))
    gutter = spectrum_filter(stereo_noise(r, n, "brown", 0.5), bandpass(80, 600, 1))
    x += gutter / np.std(gutter) * 0.25
    x = reverb(x, 0.8, 0.6, 0.2, r, circular=True, brightness=7000)
    write("ambience/rain.ogg", normalise(x, -2, rms_db=-19))
    for v in range(2):
        rr = rng(f"thunder{v}")
        m = seconds(7.0)
        tt = timeline(m)
        crack = spectrum_filter(rr.standard_normal(m), bandpass(200, 4000, 1)) * np.exp(-tt / 0.15) * (0.6 if v == 0 else 0.15)
        rumble = spectrum_filter(rr.standard_normal(m), lowpass(140, 2))
        rumble *= (0.5 + 0.5 * np.abs(slow_random(rr, m, 3))) * np.clip(tt / 0.3, 0, 1) * np.exp(-tt / 2.2)
        x = crack / (np.std(crack[: seconds(0.3)]) + 1e-9) * 0.2 + rumble / (np.std(rumble) + 1e-9)
        x = reverb(x, 2.5, 2.0, 0.4, rr, brightness=2500)
        write(f"ambience/rain-detail-{v + 1}.ogg", normalise(fade(x, 0.002, 1.0), -2))


def make_ambience():
    print("ambience")
    make_wind()
    make_sea()
    make_sea_details()
    make_water()
    make_water_details()
    make_birds()
    make_insects()
    make_crowd()
    make_traffic()
    make_industry()
    make_rain()


# ---------------------------------------------------------------------------- music

NOTE_NAMES = {"C": 0, "C#": 1, "Db": 1, "D": 2, "D#": 3, "Eb": 3, "E": 4, "F": 5, "F#": 6, "Gb": 6, "G": 7,
              "G#": 8, "Ab": 8, "A": 9, "A#": 10, "Bb": 10, "B": 11}


def midi(name, octave):
    return 12 * (octave + 1) + NOTE_NAMES[name]


def hz(m):
    return 440.0 * 2 ** ((m - 69) / 12)


def piano(freq, duration, velocity, r):
    """A soft piano-like tone: slightly stretched harmonics, the high ones fading first."""
    tail = 1.5
    m = seconds(duration + tail)
    t = timeline(m)
    x = np.zeros(m)
    b = 0.0003
    for k in range(1, 14):
        f = freq * k * np.sqrt(1 + b * k * k)
        if f > 12000:
            break
        amp = (velocity ** (0.5 + 0.1 * k)) / k ** 1.25
        decay = 0.6 + 0.35 * k
        x += amp * np.sin(2 * np.pi * f * t + r.uniform(0, 6.28)) * np.exp(-decay * t * (220 / max(freq, 110)) ** 0.3)
    hammer = spectrum_filter(r.standard_normal(m), bandpass(freq, 4000)) * np.exp(-t / 0.006) * 0.02 * velocity
    release = np.clip(1 - (t - duration) / 0.4, 0, 1)
    return (x + hammer) * np.clip(t / 0.002, 0, 1) * release


def pad_voice(freq, duration, r, brightness=1.0):
    """A warm sustained chord voice: soft harmonics, two copies slightly out of tune for width."""
    m = seconds(duration)
    t = timeline(m)
    out = np.zeros((2, m))
    for side, cents in ((0, -5), (1, 5)):
        f = freq * 2 ** (cents / 1200)
        voice_ = np.zeros(m)
        for k in range(1, 9):
            if f * k > 8000:
                break
            voice_ += np.sin(2 * np.pi * f * k * t + r.uniform(0, 6.28)) * (brightness ** (k - 1)) / k ** 1.6
        out[side] = voice_
    shape = np.minimum(np.clip(t / 1.8, 0, 1), np.clip((duration - t) / 1.8, 0, 1))
    vibrato = 1 + 0.08 * np.sin(2 * np.pi * r.uniform(0.15, 0.3) * t)
    return out * shape * vibrato


def bass_note(freq, duration, r):
    m = seconds(duration + 0.3)
    t = timeline(m)
    x = np.sin(2 * np.pi * freq * t) + 0.3 * np.sin(4 * np.pi * freq * t) + 0.1 * np.sin(6 * np.pi * freq * t)
    env = np.clip(t / 0.01, 0, 1) * np.exp(-t / (duration * 0.9 + 0.2)) * np.clip(1 - (t - duration) / 0.3, 0, 1)
    return x * env


def kick(r):
    m = seconds(0.4)
    t = timeline(m)
    return np.sin(glide(110, 45, m, 0.3)) * np.exp(-t / 0.12)


def shaker(r, accent):
    m = seconds(0.08)
    t = timeline(m)
    return spectrum_filter(r.standard_normal(m), bandpass(5000, 12000)) * np.exp(-t / 0.02) * accent


def place(track, sound, start, position=0.0):
    """Adds a mono (panned) or stereo sound into the stereo track at `start` seconds."""
    s = seconds(start)
    if sound.ndim == 1:
        sound = pan(sound, position)
    m = min(sound.shape[1], track.shape[1] - s)
    if m > 0:
        track[:, s:s + m] += sound[:, :m]


CHORD_SHAPES = {"maj7": (0, 4, 7, 11), "m7": (0, 3, 7, 10), "7": (0, 4, 7, 10), "m9": (0, 3, 7, 10, 14),
                "maj9": (0, 4, 7, 11, 14), "6": (0, 4, 7, 9), "sus2": (0, 2, 7, 12), "sus4": (0, 5, 7, 10),
                "add9": (0, 4, 7, 14), "m": (0, 3, 7, 12)}


def melody_phrase(r, scale, chord_tones, beats, start_note):
    """Notes (beat, length in beats, midi note, velocity) for one phrase, stepping mostly by scale steps."""
    notes = []
    note = start_note
    beat = 0.0
    while beat < beats - 1:
        strong = beat == int(beat)
        if r.uniform() < (0.75 if strong else 0.35):
            step = r.choice([-2, -1, -1, 0, 1, 1, 2, 3, -3])
            idx = min(range(len(scale)), key=lambda i: abs(scale[i] - note))
            idx = int(np.clip(idx + step, 0, len(scale) - 1))
            candidate = scale[idx]
            if strong and r.uniform() < 0.6:
                candidate = min(chord_tones, key=lambda c: abs(c - candidate))
            note = candidate
            length = r.choice([0.5, 1, 1, 1.5, 2]) if strong else 0.5
            notes.append((beat, length, note, r.uniform(0.45, 0.8)))
            beat += length
        else:
            beat += 0.5
    return notes


def make_track(path, title, seed, tempo, key, mode, progression, bars_per_chord, rounds, drums, melody_octave, arp):
    r = rng(seed)
    beat = 60.0 / tempo
    bar = 4 * beat
    root = midi(key, 3)
    steps = {"major": (0, 2, 4, 5, 7, 9, 11), "dorian": (0, 2, 3, 5, 7, 9, 10), "minor": (0, 2, 3, 5, 7, 8, 10)}[mode]
    scale = [root + 12 * o + s for o in range(-1, 4) for s in steps]
    chords = progression * rounds
    total = len(chords) * bars_per_chord * bar + 6
    track = np.zeros((2, seconds(total)))
    phrase_cache = {}
    for i, (degree_root, shape) in enumerate(chords):
        start = i * bars_per_chord * bar
        length = bars_per_chord * bar
        base = root + degree_root
        tones = [base + s for s in CHORD_SHAPES[shape]]
        section = i // len(progression)
        # Pad: the chord, held, overlapping the next a little.
        for k, note in enumerate(tones):
            place(track, pad_voice(hz(note), length + 1.6, r, 0.55) * (0.10 if k else 0.13), start)
        # Bass.
        if section > 0 or rounds == 1:
            for b in range(bars_per_chord):
                place(track, bass_note(hz(base - 12), bar * 0.95, r) * 0.22, start + b * bar)
                if drums:
                    place(track, bass_note(hz(base - 12 + 7), beat * 0.9, r) * 0.12, start + b * bar + 2.5 * beat)
        # Arpeggio of the chord in eighths.
        if arp and section > 0:
            pattern = [0, 1, 2, 3, 2, 1, 2, 3] if len(tones) >= 4 else [0, 1, 2, 1] * 2
            for b in range(bars_per_chord):
                for e in range(8):
                    n = tones[pattern[e] % len(tones)] + 12
                    v = 0.25 + (0.1 if e % 2 == 0 else 0)
                    place(track, piano(hz(n), beat * 0.45, v, r) * 0.25, start + b * bar + e * beat / 2, 0.35 * np.sin(e))
        # Melody: phrases repeat with small changes, and rest every fourth chord.
        if section > 0 and (i % 4) != 3:
            chord_tones = [t + 12 * o for t in tones for o in (1, 2) if melody_octave * 12 - 7 < t + 12 * o - root < melody_octave * 12 + 14]
            key_ = (i % len(progression), section % 2)
            if key_ not in phrase_cache or r.uniform() < 0.3:
                phrase_cache[key_] = melody_phrase(r, scale, chord_tones or tones, 4 * bars_per_chord, root + 12 * melody_octave + 4)
            for (b0, lb, note, vel) in phrase_cache[key_]:
                place(track, piano(hz(note), lb * beat, vel, r) * 0.32, start + b0 * beat, r.uniform(-0.25, 0.25))
        # Soft drums from the second round.
        if drums and section > 0:
            for b in range(bars_per_chord):
                t0 = start + b * bar
                place(track, kick(r) * 0.35, t0)
                place(track, kick(r) * 0.25, t0 + 2 * beat)
                for s in range(16):
                    place(track, shaker(r, 0.05 if s % 4 else 0.09), t0 + s * beat / 4 + r.uniform(0, 0.008), 0.4)
    track = reverb(track, 3.5, 2.8, 0.32, r, brightness=5000)
    track = spectrum_filter(track, highpass(35, 2))
    n = track.shape[1]
    t = timeline(n)
    end = total + 1.0
    track *= np.clip(t / 1.5, 0, 1) * np.clip((end - t) / 5.0, 0, 1)
    track = track[:, : seconds(end + 0.5)]
    write(path, normalise(track, -1.5, rms_db=-19), quality=5)
    return title


MUSIC = [
    # path, title, seed, tempo, key, mode, progression (semitones above the key, chord shape), bars per chord, rounds, drums, melody octave, arpeggio
    ("music/harbour-morning.ogg", "Harbour morning", "harbour", 72, "D", "major",
     [(0, "maj9"), (7, "add9"), (9, "m7"), (5, "maj7")], 2, 5, False, 1, False),
    ("music/long-avenue.ogg", "Long avenue", "avenue", 86, "A", "dorian",
     [(0, "m9"), (5, "7"), (8, "maj7"), (10, "6")], 2, 5, True, 1, True),
    ("music/lights-at-dusk.ogg", "Lights at dusk", "dusk", 64, "Eb", "major",
     [(0, "maj7"), (9, "m7"), (5, "maj9"), (7, "sus4")], 2, 4, False, 1, True),
]


def make_music():
    print("music")
    for entry in MUSIC:
        make_track(*entry)


GROUPS = {"ui": make_ui, "city": make_city, "ambience": make_ambience, "music": make_music, "rain": make_rain,
          "actions": make_actions, "alerts": make_alerts}


def main(args):
    if not os.path.isdir(OUT):
        sys.exit(f"Run from the repository root: {OUT} not found")
    for name in args or list(GROUPS):
        GROUPS[name]()


if __name__ == "__main__":
    main(sys.argv[1:])
