"""Turns downloaded field recordings into the seamless ambience loops of core.audio.

The recordings themselves are not kept in the repository; CREDITS.md in the
package names each one with its author, source page and licence. To rebuild:
download the files listed in RECORDINGS into one folder, then run, from the
repository root (needs numpy and ffmpeg with libvorbis):

    python Tools/audio/loop_recordings.py <folder with the downloads>

Each loop is a stretch of the recording, the quietest-varying one of its
length unless a start is given, with its end crossfaded into its start so it
repeats without a seam.
"""
import os
import subprocess
import sys

import numpy as np

sys.path.insert(0, os.path.dirname(__file__))
from synth import OUT, RATE, spectrum_filter, highpass, write  # noqa: E402

# output, source file, loop seconds, start seconds (None: pick the steadiest stretch), high-pass Hz, loudness dB RMS
RECORDINGS = [
    ("ambience/water-river.ogg", "433589_jackthemurray_stream-river-water-up-close.wav", 40, None, 80, -20),
    ("ambience/birds-dawn.ogg", "Dawn_chorus_at_Glencairnie_big_bungalow_Craigmore_DM.ogg", 45, None, 250, -21),
    ("ambience/birds-breeze.ogg", "Gentle_breeze_and_birds_singing.ogg", 28, 1.0, 150, -21),
    ("ambience/insects-pond.ogg", "Nature_sounds_ambience_in_a_Dordogne_pond.ogg", 45, None, 120, -22),
]

FADE = 3.0


def decode(path):
    raw = subprocess.run(["ffmpeg", "-v", "error", "-i", path, "-f", "f32le", "-ac", "2", "-ar", str(RATE), "-"],
                         check=True, capture_output=True).stdout
    return np.frombuffer(raw, dtype="<f4").reshape(-1, 2).T.astype(np.float64)


def steadiest(x, length):
    """Start (in samples) of the stretch whose loudness varies least, so no loud event sits in the loop."""
    hop = RATE // 2
    frames = np.sqrt(np.array([np.mean(x[:, i:i + hop] ** 2) for i in range(0, x.shape[1] - hop, hop)]) + 1e-12)
    db = 20 * np.log10(frames)
    window = int((length + FADE) * 2)
    best, best_score = 0, None
    for s in range(0, len(db) - window):
        w = db[s:s + window]
        score = np.std(w) + 0.5 * max(0, np.max(w) - np.median(w) - 6)
        if best_score is None or score < best_score:
            best, best_score = s, score
    return best * hop


def make_loop(x, length):
    n, f = int(length * RATE), int(FADE * RATE)
    seg = x[:, : n + f]
    out = seg[:, :n].copy()
    k = np.linspace(0, np.pi / 2, f)
    out[:, :f] = seg[:, :f] * np.sin(k) + seg[:, n:n + f] * np.cos(k)
    return out


def main(folder):
    for output, source, length, start, hp, rms in RECORDINGS:
        x = decode(os.path.join(folder, source))
        if x.shape[1] < (length + FADE) * RATE:
            sys.exit(f"{source} is shorter than {length + FADE} s")
        s = int(start * RATE) if start is not None else steadiest(x, length)
        loop = make_loop(x[:, s:], length)
        loop = spectrum_filter(loop, highpass(hp, 2))
        gain = 10 ** (rms / 20) / (np.sqrt(np.mean(loop ** 2)) + 1e-12)
        loop = np.clip(loop * gain, -0.98, 0.98)
        write(output, loop, quality=4)
        print(f"    from {source} at {s / RATE:.1f} s")


if __name__ == "__main__":
    if len(sys.argv) != 2 or not os.path.isdir(OUT):
        sys.exit(__doc__)
    main(sys.argv[1])
