#!/usr/bin/env python3
"""List or remove fully merged SkyRoof branches; never rewrite branch history."""

import argparse
import json
import subprocess

REPO = "Iu-yang1/SkyRoof-Plus"


def read(*args):
    return subprocess.check_output(args, text=True, encoding="utf-8").strip()


def check_git(*args):
    result = subprocess.run(["git", *args], stdout=subprocess.DEVNULL)
    if result.returncode not in (0, 1):
        result.check_returncode()
    return result.returncode == 0


def pages(endpoint):
    return [
        item
        for page in json.loads(read("gh", "api", "--paginate", "--slurp", endpoint))
        for item in page
    ]


def select(branches, default, active, git_check=check_git):
    retained = active | {default, "gh-pages"}
    default_sha = branches[default]["commit"]["sha"]
    workflow_revisions = [
        branches[name]["commit"]["sha"] for name in sorted(retained & branches.keys())
    ]
    for name, branch in sorted(branches.items()):
        sha = branch["commit"]["sha"]
        if name in retained or branch["protected"]:
            continue
        if not git_check("merge-base", "--is-ancestor", sha, default_sha):
            continue
        if any(
            git_check("grep", "-F", "-q", "-e", name, revision, "--", ".github/workflows")
            for revision in workflow_revisions
        ):
            continue
        yield name, sha


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--apply",
        action="store_true",
        help="Delete the listed remote refs with exact-SHA leases",
    )
    args = parser.parse_args()
    slug = REPO.lower()
    allowed = {
        f"https://github.com/{slug}",
        f"git@github.com:{slug}",
        f"ssh://git@github.com/{slug}",
    }
    for options in ((), ("--push",)):
        url = (
            read("git", "remote", "get-url", *options, "origin")
            .lower()
            .removesuffix(".git")
        )
        if url not in allowed:
            raise SystemExit(f"origin must be {REPO}: {url}")
    subprocess.run(
        ["git", "fetch", "--prune", "origin", "+refs/heads/*:refs/remotes/origin/*"],
        check=True,
    )
    default = json.loads(read("gh", "api", f"repos/{REPO}"))["default_branch"]
    branches = {
        item["name"]: item for item in pages(f"repos/{REPO}/branches?per_page=100")
    }
    active = set()
    for pr in pages(f"repos/{REPO}/pulls?state=open&per_page=100"):
        for side in ("head", "base"):
            ref = pr[side]
            if (ref.get("repo") or {}).get("full_name", "").lower() == slug:
                active.add(ref["ref"])
    candidates = list(select(branches, default, active))
    print(
        f"{len(branches)} remote branches; {len(candidates)} fully merged, unreferenced candidates"
    )
    for name, sha in candidates:
        print(f"{sha}  {name}")
    if not args.apply:
        print("Dry run only. Re-run with --apply to delete these eligible remote branches.")
        return
    for name, sha in candidates:
        ref = f"refs/heads/{name}"
        subprocess.run(
            ["git", "push", f"--force-with-lease={ref}:{sha}", "origin", f":{ref}"],
            check=True,
        )


if __name__ == "__main__":
    main()
