"""Prepare single continuous complex-audio clips for closed-loop SSB replay.

The production benchmark creates real IF, phase-continuous Doppler, receiver
CAT steps and AWGN itself. Never upload the speech samples as CI artifacts.
"""
import argparse
import json
from pathlib import Path

import numpy as np
from prepare_ssb_corpus import RATE, read_audio

COUNT = 4 * RATE


def prepare(root, output):
    output.mkdir(parents=True, exist_ok=True)
    rng = np.random.default_rng(20261205)
    manifest = []
    for speaker in sorted(root.iterdir(), key=lambda p: p.name):
        if not speaker.is_dir() or not speaker.name.isdigit():
            continue
        for path in sorted(speaker.rglob("*.flac")):
            audio = read_audio(path)
            if audio is None or len(audio) < COUNT:
                continue
            start = int(rng.integers(0, len(audio) - COUNT + 1))
            clip = audio[start:start + COUNT]
            if np.mean(np.abs(clip) ** 2) < 1e-8:
                continue
            name = f"{speaker.name}.cf32"
            clip.astype("<c8").tofile(output / name)
            manifest.append({"Speaker": int(speaker.name), "Path": name,
                             "Source": path.name, "StartSample": start,
                             "SampleRate": RATE, "Samples": COUNT})
            break
    if len(manifest) < 10:
        raise ValueError("Need at least ten distinct speakers with continuous clips")
    (output / "manifest.json").write_text(json.dumps(manifest, indent=2),
                                          encoding="utf-8")
    print(f"Prepared {len(manifest)} continuous four-second speech clips")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("root", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    prepare(args.root, args.output)
