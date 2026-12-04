"""Real speech -> suppressed-carrier 48 kHz IF pairs (LibriSpeech CC BY 4.0).

Speaker groups are retained. Noise and CFO are generated deterministically.
No samples are uploaded by the workflow; only evaluation JSON is retained.
"""
import argparse
import json
import math
from pathlib import Path

import numpy as np
from scipy import signal
import soundfile as sf

RATE = 48000
COUNT = 36000
HOP = 12000


def read_audio(path):
    audio, source_rate = sf.read(path, dtype="float64", always_2d=True)
    audio = audio.mean(axis=1)
    divisor = math.gcd(source_rate, RATE)
    audio = signal.resample_poly(audio, RATE // divisor, source_rate // divisor)
    if len(audio) < COUNT + HOP:
        return None
    sos = signal.butter(5, [300, 2700], fs=RATE, btype="bandpass", output="sos")
    audio = signal.sosfiltfilt(sos, audio)
    return signal.hilbert(audio)


def pair_if(analytic, start, offset, snr, axis, rng):
    segment = analytic[start:start + COUNT + HOP]
    t = np.arange(len(segment)) / RATE
    base = segment.real
    if np.mean(base * base) < 1e-8:
        return None
    result = []
    for begin, delta in [(0, 0), (HOP, offset)]:
        z = segment[begin:begin + COUNT]
        if axis < 0:
            z = np.conj(z)
        carrier = np.exp(2j * np.pi * (12000 + delta) * t[begin:begin + COUNT])
        pcm = np.real(z * carrier)
        # SNR refers to a 2400-Hz noise bandwidth in real sampled IF.
        noise = np.sqrt(np.mean(pcm * pcm) * (RATE / 2 / 2400) / 10 ** (snr / 10))
        result.append((pcm + rng.normal(0, noise, COUNT)).astype("<f4"))
    return np.concatenate(result)


def prepare(root, output):
    output.mkdir(parents=True, exist_ok=True)
    rng = np.random.default_rng(20261204)
    manifest = []
    for speaker in sorted(root.iterdir(), key=lambda p: p.name):
        if not speaker.is_dir() or not speaker.name.isdigit():
            continue
        used = 0
        for path in sorted(speaker.rglob("*.flac")):
            audio = read_audio(path)
            if audio is None:
                continue
            for index, snr in enumerate([-5, 5, 15, 25]):
                max_start = len(audio) - COUNT - HOP
                start = int(rng.integers(0, max_start + 1))
                offset = float(rng.uniform(-60, 60))
                axis = -1 if index % 2 else 1
                pair = pair_if(audio, start, offset, snr, axis, rng)
                if pair is None:
                    continue
                name = f"{speaker.name}-{used}-{index}.f32"
                pair.tofile(output / name)
                manifest.append({"Speaker": int(speaker.name), "Path": name,
                                 "OffsetHz": offset, "EpochDeltaSeconds": HOP / RATE,
                                 "SnrDb2400": snr, "Axis": axis,
                                 "Source": path.name})
            used += 1
            if used >= 4:
                break
    (output / "manifest.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")
    print(f"Prepared {len(manifest)} pairs from {len({p['Speaker'] for p in manifest})} speakers")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("root", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    prepare(args.root, args.output)
