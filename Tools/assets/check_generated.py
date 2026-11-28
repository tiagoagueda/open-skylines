#!/usr/bin/env python3
"""Checks that the asset generators are byte-stable (issue #440).

    python3 Tools/assets/check_generated.py [--keep] [--only europe_city ...]

Copies Tools/assets and Assets/StreamingAssets/Packages into a temporary
folder, runs every generator there (each writes next to its own copy, so the
repository is never touched), and lists every package file the run changed,
added or removed. Exits 1 when there is one: either a generator is not
byte-stable, or a generator change was committed without its regenerated
output. Line endings of text files are ignored, as git ignores them
(.gitattributes pins them to LF).

--keep leaves the temporary copy for a look (its path is printed); --only
runs just the named generators, --skip all but them.
"""

import argparse
import os
import shutil
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
PACKAGES = os.path.join("Assets", "StreamingAssets", "Packages")

def generators():
    """Every script here with a main (each writes its own packages), so a new generator is checked too."""
    found = []
    for name in sorted(os.listdir(HERE)):
        if name.endswith(".py") and name != os.path.basename(__file__):
            with open(os.path.join(HERE, name), encoding="utf-8") as f:
                if "if __name__ == \"__main__\":" in f.read():
                    found.append(name[:-3])
    return found

BINARY = (".glb", ".png", ".jpg", ".ogg", ".wav", ".bytes")


def files_under(root):
    found = {}
    for folder, dirs, names in os.walk(root):
        dirs.sort()
        for name in sorted(names):
            path = os.path.join(folder, name)
            found[os.path.relpath(path, root).replace(os.sep, "/")] = path
    return found


def content(path):
    with open(path, "rb") as f:
        data = f.read()
    return data if path.lower().endswith(BINARY) else data.replace(b"\r\n", b"\n")


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--keep", action="store_true", help="keep the temporary copy")
    ap.add_argument("--only", nargs="+", metavar="NAME", help="generators to run (default: all)")
    ap.add_argument("--skip", nargs="+", metavar="NAME", default=[], help="generators not to run")
    args = ap.parse_args()

    every = generators()
    names = [n for n in (args.only or every) if n not in args.skip]
    unknown = [n for n in list(names) + args.skip if n not in every]
    if unknown:
        sys.exit(f"not a generator: {', '.join(unknown)}")

    work = tempfile.mkdtemp(prefix="openskylines-assets-")
    try:
        shutil.copytree(HERE, os.path.join(work, "Tools", "assets"), ignore=shutil.ignore_patterns("__pycache__"))
        shutil.copytree(os.path.join(REPO, PACKAGES), os.path.join(work, PACKAGES))
        for name in names:
            script = os.path.join(work, "Tools", "assets", name + ".py")
            run = subprocess.run([sys.executable, script], cwd=work, capture_output=True, text=True)
            if run.returncode != 0:
                print(f"{name} failed:\n{run.stdout}{run.stderr}", file=sys.stderr)
                return 2
            print(f"ran {name}")

        before = files_under(os.path.join(REPO, PACKAGES))
        after = files_under(os.path.join(work, PACKAGES))
        changed = sorted(p for p in before.keys() & after.keys() if content(before[p]) != content(after[p]))
        added = sorted(after.keys() - before.keys())
        removed = sorted(before.keys() - after.keys())
        for label, paths in (("changed", changed), ("added", added), ("removed", removed)):
            for p in paths:
                print(f"{label}: {PACKAGES.replace(os.sep, '/')}/{p}")
        total = len(changed) + len(added) + len(removed)
        if total:
            print(f"{total} package files differ from what the generators write: regenerate and commit them, "
                  "or make the generator byte-stable (docs/ASSETS.md).")
            return 1
        print("The generators reproduce every package file byte for byte.")
        return 0
    finally:
        if args.keep:
            print(f"kept {work}")
        else:
            shutil.rmtree(work, ignore_errors=True)


if __name__ == "__main__":
    sys.exit(main())
