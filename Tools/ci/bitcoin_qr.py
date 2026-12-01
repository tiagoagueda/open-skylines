#!/usr/bin/env python3
"""Writes docs/images/donate-bitcoin*.svg, the QR code of the Bitcoin address (issue #822).

    python3 Tools/ci/bitcoin_qr.py            # rewrite every variant
    python3 Tools/ci/bitcoin_qr.py --check    # exit 1 if one is out of date

The modules come from Donations.BitcoinQr, the same rows the game draws on the
Credits page, so no variant can encode another address. Each variant is the code
with the four-module quiet zone and a ground and a module colour; the colours
are the ones DonationsTests measures the contrast of.

  donate-bitcoin.svg        dark modules on white: what a light page shows.
  donate-bitcoin-dark.svg   dark modules on soft off-white: for a dark page,
                            where #fff would glare. Still dark on light, since
                            many wallet apps and cameras read only that way.

Nothing here decides which variant a page shows: FUNDING.md picks.

Standard library only.
"""

import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
DONATIONS = os.path.join(REPO, "Assets", "OpenSkylines", "Core", "Licences", "Donations.cs")
IMAGES = os.path.join(REPO, "docs", "images")

QUIET = 4
# The two grounds. Both keep dark modules on a light ground: an inverted code
# may not scan, so the dark page only loses the glare, not the contrast.
LIGHT = "#ffffff"
DARK = "#f2f2f2"

# The module rows of Donations.BitcoinQr: "#######..#.####..#.#####..#######",
VARIANT = re.compile(r'"([#.]{9,})"')
# BitcoinUri = "bitcoin:" + BitcoinAddress;
URI = re.compile(r"BitcoinUri\s*=\s*\"([^\"]+)\"\s*\+\s*BitcoinAddress")


def modules():
    """The code's rows, read from Donations.cs, and the payment link's text."""
    with open(DONATIONS, encoding="utf-8") as f:
        text = f.read()
    rows = VARIANT.findall(text)
    if not rows:
        sys.exit(f"no QR rows found in {DONATIONS}")
    width = len(rows[0])
    if len(rows) != width or not all(set(r) <= {"#", "."} for r in rows):
        sys.exit(f"the QR rows in {DONATIONS} are not a square of # and .")
    uri = URI.search(text)
    if not uri:
        sys.exit(f"no BitcoinUri in {DONATIONS}")
    address = re.search(r'BitcoinAddress\s*=\s*"([^"]+)"', text)
    if not address:
        sys.exit(f"no BitcoinAddress in {DONATIONS}")
    return rows, uri.group(1) + address.group(1)


def run(y, x, w):
    """One horizontal run of dark modules, at column x, row y, w modules wide."""
    return f"M{x} {y}h{w}v1h-{w}z"


def runs(row):
    """The dark runs of one row as (start column, length)."""
    found = []
    x = 0
    while x < len(row):
        if row[x] == ".":
            x += 1
            continue
        start = x
        while x < len(row) and row[x] == "#":
            x += 1
        found.append((start, x - start))
    return found


def svg(rows, uri, ground):
    """One variant: the same modules, on the given ground."""
    n = len(rows)
    side = n + 2 * QUIET
    parts = [
        '<svg xmlns="http://www.w3.org/2000/svg" '
        f'viewBox="0 0 {side} {side}" width="{side * 6}" height="{side * 6}" '
        'shape-rendering="crispEdges">',
        f"<title>{uri}</title>",
        f'<rect width="{side}" height="{side}" fill="{ground}"/>',
    ]
    dark = []
    for y, row in enumerate(rows):
        d = "".join(run(y + QUIET, start + QUIET, length) for start, length in runs(row))
        if d:
            dark.append(f'<path fill="#000000" d="{d}"/>')
    parts.append("".join(dark))
    parts.append("</svg>")
    return "".join(parts) + "\n"


def main(argv):
    rows, uri = modules()
    wanted = {
        "donate-bitcoin.svg": svg(rows, uri, LIGHT),
        "donate-bitcoin-dark.svg": svg(rows, uri, DARK),
    }
    stale = []
    for name, text in wanted.items():
        path = os.path.join(IMAGES, name)
        current = ""
        if os.path.isfile(path):
            with open(path, encoding="utf-8", newline="") as f:
                current = f.read().replace("\r\n", "\n")
        if current != text:
            stale.append(name)
            if "--check" not in argv:
                with open(path, "w", encoding="utf-8", newline="\n") as f:
                    f.write(text)
    if "--check" in argv:
        if stale:
            print("docs/images is out of date: " + ", ".join(stale) +
                  "; run python3 Tools/ci/bitcoin_qr.py and commit the result")
            return 1
        print("docs/images matches Donations.BitcoinQr")
        return 0
    print("wrote " + ", ".join(wanted) if not stale else "rewrote " + ", ".join(stale))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))