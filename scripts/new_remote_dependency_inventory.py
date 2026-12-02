"""Record actual package metadata and upstream notices for Remote distributions."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import xml.etree.ElementTree as ET

NOTICE_RE = re.compile(r"^(license|licence|copying|notice|thirdpartynotices)", re.I)


def notices(source, target, package_id, license_file=None):
    if not source.is_dir():
        return []
    files = []
    for path in source.iterdir():
        if path.is_file() and NOTICE_RE.match(path.name):
            files.append(path)
    if license_file:
        candidate = (source / license_file).resolve()
        if candidate.is_relative_to(source.resolve()) and candidate.is_file():
            files.append(candidate)
    copied = []
    folder = target / package_id.replace("/", "_").replace("@", "")
    for path in sorted(set(files)):
        folder.mkdir(parents=True, exist_ok=True)
        destination = folder / path.name
        shutil.copyfile(path, destination)
        copied.append(destination.relative_to(target).as_posix())
    return copied


def nuget_inventory(root, cache, target):
    libraries = {}
    for deps in sorted(root.rglob("*.deps.json")):
        document = json.loads(deps.read_text(encoding="utf-8-sig"))
        for key, entry in document.get("libraries", {}).items():
            if entry.get("type") == "package":
                libraries[key] = entry.get("path", key.lower())
    rows = []
    for key, relative in sorted(libraries.items()):
        source = cache / relative
        nuspec = next(source.glob("*.nuspec"), None)
        row = {"package": key, "license": None, "licenseUrl": None, "source": None}
        license_file = None
        if nuspec:
            metadata = ET.parse(nuspec).getroot().find("{*}metadata")
            if metadata is not None:
                license_node = metadata.find("{*}license")
                if license_node is not None:
                    row["license"] = license_node.text
                    if license_node.get("type") == "file":
                        license_file = license_node.text
                row["licenseUrl"] = metadata.findtext("{*}licenseUrl")
                row["source"] = metadata.findtext("{*}projectUrl")
        row["notices"] = notices(source, target, "nuget-" + key, license_file)
        rows.append(row)
    return rows


def npm_inventory(web, target):
    lock = json.loads((web / "package-lock.json").read_text(encoding="utf-8"))
    rows = []
    for relative, entry in sorted(lock["packages"].items()):
        if not relative or entry.get("dev"):
            continue
        source = web / relative
        manifest = source / "package.json"
        if not manifest.is_file():
            continue
        package = json.loads(manifest.read_text(encoding="utf-8"))
        key = package["name"] + "/" + package["version"]
        rows.append(
            {
                "package": key,
                "license": package.get("license"),
                "source": package.get("repository"),
                "notices": notices(source, target, "npm-" + key),
            }
        )
    return rows


def binary_files(root):
    suffixes = {".dll", ".exe", ".so", ".pyd", ".dylib"}
    files = []
    for path in root.rglob("*"):
        if path.is_file() and path.suffix.lower() in suffixes:
            files.append(path)
    return sorted(files)


def file_digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def binary_inventory(package, repository):
    """Match shipped bytes to repository Vendor artifacts."""
    sources = {}
    for path in binary_files(repository / "Vendor"):
        digest = file_digest(path)
        relative = path.relative_to(repository).as_posix()
        sources.setdefault(digest, []).append(relative)
    rows = []
    for path in binary_files(package):
        digest = file_digest(path)
        matches = sources.get(digest, [])
        provenance = "exact-vendor-bytes"
        if not matches:
            provenance = "review-build-or-runtime-source"
        row = {
            "path": path.relative_to(package).as_posix(),
            "sha256": digest,
            "size": path.stat().st_size,
            "repositoryVendorMatches": matches,
            "provenance": provenance,
        }
        if path.name.lower() == "sdrplay_api.dll":
            row["redistributionReview"] = "vendor-version-specific-terms-required"
        rows.append(row)
    return rows


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("package", type=Path)
    parser.add_argument("web", type=Path)
    args = parser.parse_args()
    target = args.package / "licenses" / "runtime"
    target.mkdir(parents=True, exist_ok=True)
    cache = Path(os.environ.get("NUGET_PACKAGES", Path.home() / ".nuget" / "packages"))
    document = {
        "schema": 2,
        "scope": "managed/npm package metadata and shipped executable binary hashes",
        "binaries": binary_inventory(args.package, Path(__file__).resolve().parents[1]),
        "nuget": nuget_inventory(args.package, cache, target),
        "npm": npm_inventory(args.web, target),
    }
    if not document["nuget"] or not document["npm"]:
        raise ValueError("Runtime dependency inventory is empty")
    (target / "inventory.json").write_text(
        json.dumps(document, indent=2, ensure_ascii=False) + "\n", encoding="utf-8"
    )
    missing = [
        r["package"]
        for r in document["nuget"] + document["npm"]
        if not r.get("license") and not r.get("licenseUrl") and not r.get("notices")
    ]
    nuget_count = len(document["nuget"])
    npm_count = len(document["npm"])
    print(f"Inventoried {nuget_count} NuGet and {npm_count} npm package records.")
    if missing:
        print("Review missing license metadata: " + ", ".join(missing))


if __name__ == "__main__":
    main()
