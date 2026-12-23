"""Verify SkyRoof's deterministic input, decoded rows, and both native estimator revisions.

0.18.0 ports WSJT-X beta13's Q65 receiver; SNR/DT are not bitwise interchangeable
with 0.17.x. The two measured profiles come from the comparison artifact of PR
270 run 51249502810. They catch packaging/ABI/numeric regressions, not absolute
accuracy; the separate jt9 WAV oracles in CI check receiver accuracy.
"""

import json
import math
from pathlib import Path
import sys

MESSAGE = "CQ K1ABC FN42"
# Small cross-run float allowance, not the difference between codec versions.
FIELDS = (("FrequencyHz", 0.25), ("DtSeconds", 0.002), ("SnrDb", 0.1))


def verify(path, side, pins):
    rows = json.loads(Path(path).read_text(encoding="utf-8-sig"))
    if sorted(row["Mode"] for row in rows) != sorted(pins):
        raise ValueError(f"{side}: missing, duplicate, or unexpected Q65 mode")
    for row in rows:
        mode = row["Mode"]
        pin = pins[mode]
        if row["PcmSha256"] != pin["pcm"]:
            raise ValueError(f"{side} {mode}: changed PCM SHA-256")
        decoded = row["Rows"]
        if len(decoded) != 1 or decoded[0]["Text"] != MESSAGE:
            raise ValueError(f"{side} {mode}: incorrect payload or row count")
        for (field, tolerance), expected in zip(FIELDS, pin[side], strict=True):
            value = decoded[0][field]
            if not math.isfinite(value) or abs(value - expected) > tolerance:
                raise ValueError(
                    f"{side} {mode}: {field} {value} vs {expected} (+/-{tolerance})"
                )
        print(
            f"{side} {mode}: PCM, text, frequency, DT and SNR passed; "
            f"median {row['MedianDecodeMs']:.1f} ms, CPU {row['CpuMs']:.1f} ms, "
            f"working set {row['WorkingSetBytes']} bytes"
        )


if __name__ == "__main__":
    reference = json.loads(
        Path(__file__).with_name("q65-reference-018.json").read_text()
    )
    verify(sys.argv[1], "previous", reference)
    verify(sys.argv[2], "candidate", reference)
