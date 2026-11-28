#!/usr/bin/env python3
"""Builds a package repository index (index.json, format 1) from a folder of .osmod files.

Usage:
    python Tools/modding/build_index.py <folder> [--name "My packages"] [--base-url https://host/path/] [--pin-keys]
                                        [--homepage id=https://...]

Every <id>-<version>.osmod in <folder> becomes a version of its package. The
fields the game needs before downloading (game range, api, kind, category,
dependencies, conflicts) are copied from each file's manifest.toml; the
SHA-256 and size are computed here. Package name, description and author come
from the newest version. Without --base-url the download addresses are the
file names, relative to wherever index.json is served, so the folder can be
uploaded as it is. --pin-keys records the fingerprint of each signed
package's key (signature.toml), so the game refuses a file signed otherwise.

The format is described in docs/MODDING.md ("Repositories"). Writes
<folder>/index.json. Python 3.11 or later (tomllib).
"""

import argparse
import hashlib
import json
import pathlib
import sys
import tomllib
import zipfile


def read_package(path):
    with zipfile.ZipFile(path) as z:
        manifest = tomllib.loads(z.read("manifest.toml").decode("utf-8-sig"))
        key = None
        if "signature.toml" in z.namelist():
            signature = tomllib.loads(z.read("signature.toml").decode("utf-8-sig"))
            if isinstance(signature.get("key"), str):
                # The fingerprint is the SHA-256 of the key's text form (ModPublicKey.Fingerprint).
                key = hashlib.sha256(signature["key"].encode("utf-8")).hexdigest()
    data = path.read_bytes()
    return manifest, hashlib.sha256(data).hexdigest(), len(data), key


INT_MAX = 2**31 - 1


def _number(text):
    """An int the way the game reads one (int.TryParse, NumberStyles.None): ASCII digits only, 32-bit."""
    if not text or not all("0" <= ch <= "9" for ch in text):
        return None
    value = int(text)
    return value if value <= INT_MAX else None


def version_key(text):
    """The sort key of a version, ordered as the game's SemVersion.CompareTo
    orders them; None when the game would not read it as a version.
    Build metadata after '+' is ignored, "1.2" reads as 1.2.0, and pre-release
    identifiers compare one by one: numbers by value and before words, words
    by their characters, and a shorter list first (so beta.2 < beta.10 < beta.10.1)."""
    if not isinstance(text, str) or not text.strip():
        return None
    core = text.strip().split("+", 1)[0]
    core, dash, pre = core.partition("-")
    if dash and not pre:
        return None
    parts = core.split(".")
    numbers = [_number(p) for p in parts]
    if not 1 <= len(parts) <= 3 or None in numbers:
        return None
    numbers += [0] * (3 - len(numbers))
    identifiers = tuple((0, n, "") if n is not None else (1, 0, p)
                        for p, n in ((p, _number(p)) for p in pre.split("."))) if pre else ()
    # A release sorts after its pre-releases.
    return (numbers[0], numbers[1], numbers[2], not pre, identifiers)


def as_list(value):
    if value is None:
        return []
    return [value] if isinstance(value, str) else list(value)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("folder", type=pathlib.Path)
    parser.add_argument("--name", default="Open Skylines packages")
    parser.add_argument("--base-url", default="")
    parser.add_argument("--pin-keys", action="store_true")
    parser.add_argument("--homepage", action="append", default=[], help="id=https://... (repeatable)")
    args = parser.parse_args()

    homepages = dict(h.split("=", 1) for h in args.homepage)
    packages = {}
    for path in sorted(args.folder.glob("*.osmod")):
        try:
            manifest, sha, size, key = read_package(path)
        except (KeyError, zipfile.BadZipFile, tomllib.TOMLDecodeError) as e:
            print(f"skipped {path.name}: {e}", file=sys.stderr)
            continue
        pid, version = manifest.get("id"), manifest.get("version")
        if not pid or not version or path.name != f"{pid}-{version}.osmod":
            print(f"skipped {path.name}: name it <id>-<version>.osmod after its manifest", file=sys.stderr)
            continue
        if version_key(version) is None:
            # One bad file must not stop the whole index.
            print(f"skipped {path.name}: version {version!r} is not major.minor.patch[-pre][+build]", file=sys.stderr)
            continue
        entry = {"version": version, "url": args.base_url + path.name, "sha256": sha, "size": size}
        for field in ("game", "api"):
            if field in manifest:
                entry[field] = manifest[field]
        if "kind" in manifest:
            entry["kind"] = as_list(manifest["kind"])
        for table in ("dependencies", "conflicts"):
            if manifest.get(table):
                entry[table] = manifest[table]
        if key and args.pin_keys:
            entry["key"] = key
        packages.setdefault(pid, []).append((manifest, entry))

    out = []
    for pid in sorted(packages):
        versions = sorted(packages[pid], key=lambda v: version_key(v[1]["version"]), reverse=True)
        newest = versions[0][0]
        package = {"id": pid, "name": newest.get("name", pid)}
        for field in ("description", "author"):
            if newest.get(field):
                package[field] = newest[field]
        if newest.get("category"):
            package["category"] = as_list(newest["category"])
        if pid in homepages:
            package["homepage"] = homepages[pid]
        package["versions"] = [v[1] for v in versions]
        out.append(package)

    index = {"format": 1, "name": args.name, "packages": out}
    target = args.folder / "index.json"
    target.write_text(json.dumps(index, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"wrote {target} with {len(out)} packages")


if __name__ == "__main__":
    main()
