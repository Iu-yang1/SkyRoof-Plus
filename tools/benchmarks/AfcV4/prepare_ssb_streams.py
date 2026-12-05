"""Independent continuous speech clips for closed-loop SSB AFC replay.

Retain the original paired-corpus manifest and RNG unchanged. Export only
analytic baseband; C# applies continuous RF phase and delayed CAT readback.
"""
import argparse
import json
from pathlib import Path

import numpy as np
from prepare_ssb_corpus import read_audio, RATE

SECONDS = 4
COUNT = RATE * SECONDS


def prepare(root, output):
    output.mkdir(parents=True, exist_ok=True)
    speakers = sorted(p for p in root.iterdir() if p.is_dir() and p.name.isdigit())
    # Same held-out speaker partition as paired-corpus experiment.
    speakers = speakers[len(speakers) * 4 // 5:]
    rng = np.random.default_rng(20261205)
    manifest = []
    for speaker in speakers:
        used = 0
        for path in sorted(speaker.rglob("*.flac")):
            audio = read_audio(path)
            if audio is None or len(audio) < COUNT:
                continue
            start = int(rng.integers(0, len(audio) - COUNT + 1))
            clip = audio[start:start + COUNT]
            if np.mean(np.abs(clip) ** 2) < 1e-8:
                continue
            name = f"{speaker.name}-{used}.c64"
            clip.astype("<c8").tofile(output / name)
            manifest.append({"Speaker": int(speaker.name), "Path": name,
                             "Source": path.name, "Samples": COUNT})
            used += 1
            if used >= 2:
                break
    if len({entry["Speaker"] for entry in manifest}) != len(speakers):
        raise RuntimeError("Missing held-out speaker clips")
    (output / "manifest.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")
    print(f"Prepared {len(manifest)} continuous clips from {len(speakers)} held-out speakers")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("root", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    prepare(args.root, args.output)
