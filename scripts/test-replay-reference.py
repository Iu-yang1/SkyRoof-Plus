"""Independent link-layer reference evidence for CAMRAS observations.

Zero packets means unverified coverage, not evidence of a working decoder.
"""

import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import urllib.request

import numpy as np


CASES = (
    ("10736394", "ASRTU-1"),
    ("10736393", "ASRTU-1"),
    ("12389865", "Geoscan-1"),
    ("12389866", "Geoscan-1"),
)


QUETZAL_REFERENCE_HEX = (
    "404040404040604040404040406103F002026600515545545A414C31030C1B0000000153"
    "965353000000000044B95302BB0995000F09DA53E103AFDE00EDDD000200000044000000"
    "00101F1F668C83800080008000252315B61314242514B3110C0000000F000003CD000000"
    "0A183C1E32461E0101013C041E1E01051E010301030055564720612047756174656D616C"
    "612C205349207365207075646F"
)


def download(url, destination):
    with urllib.request.urlopen(url, timeout=60) as response:
        with destination.open("wb") as out:
            while chunk := response.read(1024 * 1024):
                out.write(chunk)


def read_kiss(path):
    if not path.exists():
        return []
    frames = []
    for frame in path.read_bytes().split(b"\xc0"):
        if len(frame) <= 1 or (frame[0] & 15) != 0:
            continue
        payload = bytearray()
        escaped = False
        for byte in frame[1:]:
            if escaped:
                if byte not in (0xDC, 0xDD):
                    raise ValueError("Invalid KISS escape")
                payload.append(0xC0 if byte == 0xDC else 0xDB)
                escaped = False
            elif byte == 0xDB:
                escaped = True
            else:
                payload.append(byte)
        if escaped:
            raise ValueError("Truncated KISS escape")
        frames.append(payload.hex().upper())
    return frames


def signal_stats(path):
    iq = np.memmap(path, mode="r", dtype="<i2").reshape(-1, 2)
    rows = []
    for start in range(0, len(iq), 30 * 48000):
        raw = iq[start : start + 48000]
        block = np.asarray(raw, dtype=np.float32) / 32768
        complex_block = block[:, 0] + 1j * block[:, 1]
        spectrum = np.abs(np.fft.fftshift(np.fft.fft(complex_block))) ** 2
        freq = np.fft.fftshift(np.fft.fftfreq(len(block), 1 / 48000))
        rows.append(
            {
                "seconds": start / 48000,
                "rms": float(np.sqrt(np.mean(np.abs(complex_block) ** 2))),
                "dcI": float(np.mean(block[:, 0])),
                "dcQ": float(np.mean(block[:, 1])),
                "peakHz": float(freq[np.argmax(spectrum)]),
                "railFraction": float(np.mean((raw == -32768) | (raw == 32767))),
                "nearRailFraction": float(np.mean(np.abs(block) >= 0.98)),
            }
        )
    return rows


def observation_info(oid, folder):
    url = f"https://network.satnogs.org/api/observations/{oid}/"
    try:
        with urllib.request.urlopen(url, timeout=20) as response:
            info = json.load(response)
        metadata_path = folder / "observation.json"
        metadata_path.write_text(json.dumps(info, indent=2), encoding="utf-8")
    except (OSError, ValueError) as error:
        (folder / "observation-error.txt").write_text(str(error), encoding="utf-8")


def verify(oid, name, args):
    folder = args.destination / oid
    folder.mkdir(parents=True, exist_ok=True)
    source = folder / "source.raw"
    url = f"https://data.camras.nl/satnogs/iq_{oid}.raw"
    download(url, source)
    try:
        if source.stat().st_size < 1000000 or source.stat().st_size % 4:
            raise ValueError("Invalid CS16 recording length")
        with source.open("rb") as stream:
            digest = hashlib.file_digest(stream, "sha256").hexdigest()
        result = {
            "observation": oid,
            "satellite": name,
            "url": url,
            "bytes": source.stat().st_size,
            "sha256": digest,
            "reference": "gr-satellites 5.9.0",
            "sampleRate": 48000,
            "signal": signal_stats(source),
        }
        observation_info(oid, folder)
        output = folder / "reference.kiss"
        output.unlink(missing_ok=True)
        command = [
            "gr_satellites",
            str(args.satyaml / f"{name}.yml"),
            "--rawint16",
            str(source),
            "--iq",
            "--samp_rate",
            "48000",
            "--kiss_out",
            str(output),
            "--hexdump",
        ]
        with (folder / "decoder.log").open("w", encoding="utf-8") as log:
            process = subprocess.run(
                command,
                stdout=log,
                stderr=subprocess.STDOUT,
                check=False,
                timeout=600,
            )
        frames = read_kiss(output)
        result.update(
            exitCode=process.returncode,
            referencePackets=len(frames),
            referenceHex=sorted(set(frames)),
        )
        return result
    finally:
        source.unlink(missing_ok=True)


def verify_control(args):
    output = args.destination / "positive-control.kiss"
    output.unlink(missing_ok=True)
    command = [
        "gr_satellites",
        str(args.satyaml / "Quetzal-1.yml"),
        "--wavfile",
        str(args.positive_audio),
        "--samp_rate",
        "48000",
        "--kiss_out",
        str(output),
        "--hexdump",
    ]
    log_path = args.destination / "positive-control.log"
    with log_path.open("w", encoding="utf-8") as log:
        subprocess.run(
            command,
            stdout=log,
            stderr=subprocess.STDOUT,
            check=True,
            timeout=60,
        )
    if QUETZAL_REFERENCE_HEX not in read_kiss(output):
        raise ValueError("Independent reference failed known-positive Quetzal control")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--satyaml", type=Path, required=True)
    parser.add_argument("--destination", type=Path, required=True)
    parser.add_argument("--positive-audio", type=Path, required=True)
    args = parser.parse_args()
    args.destination.mkdir(parents=True, exist_ok=True)
    verify_control(args)
    results = []
    for oid, name in CASES:
        try:
            results.append(verify(oid, name, args))
        except (OSError, ValueError, subprocess.TimeoutExpired) as error:
            results.append({"observation": oid, "satellite": name, "error": str(error)})
    print(json.dumps(results, indent=2))
    report = args.destination / "reference.json"
    report.write_text(json.dumps(results, indent=2), encoding="utf-8")
    return int(any("error" in result or result["exitCode"] != 0 for result in results))


if __name__ == "__main__":
    raise SystemExit(main())
