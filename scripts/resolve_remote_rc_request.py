"""Resolve an explicit Remote RC request against the immutable master event."""

import json
import os
from pathlib import Path
import re
import subprocess

REQUEST = "deploy/remote/rc-request.json"
TAG = re.compile(r"(?:remote-v1\.7-rc\.[1-9][0-9]*|v\.2\.[0-9]+\.[0-9]+)")
SHA = re.compile(r"[0-9a-f]{40}")


def resolve(event, ref, sha, before, manual_tag, manual_sha):
    if ref != "refs/heads/master":
        return None
    if event == "workflow_dispatch":
        if not manual_tag:
            return None
        tag = manual_tag
        if manual_sha != sha:
            raise ValueError("Requested source revision differs from event revision")
    elif event == "push":
        if not Path(REQUEST).is_file():
            return None
        if not SHA.fullmatch(before) or before == "0" * 40:
            raise ValueError("Cannot establish previous master revision")
        changed = subprocess.check_output(
            ["git", "diff", "--name-only", before, sha, "--", REQUEST], text=True
        ).splitlines()
        if REQUEST not in changed:
            return None
        tag = json.loads(Path(REQUEST).read_text(encoding="utf-8"))["tag"]
    else:
        return None
    if not isinstance(tag, str) or not TAG.fullmatch(tag) or not SHA.fullmatch(sha):
        raise ValueError("Invalid Remote RC tag or source revision")
    return tag, sha


def main():
    request = resolve(
        os.environ["GITHUB_EVENT_NAME"],
        os.environ["GITHUB_REF"],
        os.environ["GITHUB_SHA"],
        os.environ.get("BEFORE", ""),
        os.environ.get("MANUAL_TAG", ""),
        os.environ.get("MANUAL_SHA", ""),
    )
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
        if request:
            tag, sha = request
            output.write(f"publish=true\ntag={tag}\nsha={sha}\n")
        else:
            output.write("publish=false\n")


if __name__ == "__main__":
    main()
