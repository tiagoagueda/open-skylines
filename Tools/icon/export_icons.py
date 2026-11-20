#!/usr/bin/env python3
"""Export the OpenSkylines app icon from its SVG master to every desktop format.

Needs rsvg-convert (librsvg2-bin on Debian/Ubuntu, `brew install librsvg` on
macOS) and Pillow (`pip install pillow`). Run from the repository root:

    python3 Tools/icon/export_icons.py

Reads  Branding/Icon/icon.svg            (master, full-bleed rounded tile)
       Branding/Icon/icon-small.svg      (optional: used for 16-32 px if present)
Writes Branding/Icon/png/              plain PNGs, 16-1024 px
       Branding/Icon/linux/hicolor/     freedesktop icon theme layout
       Branding/Icon/windows/openskylines.ico
       Branding/Icon/macos/openskylines.icns  (tile inset to Apple's 824/1024 grid)
"""
import io, os, shutil, subprocess, sys
from PIL import Image

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..")
SRC = os.path.normpath(os.path.join(ROOT, "Branding", "Icon"))
MASTER = os.path.join(SRC, "icon.svg")
SMALL = os.path.join(SRC, "icon-small.svg")
NAME = "openskylines"

def render(size, svg=None):
    if svg is None:
        svg = SMALL if size <= 32 and os.path.exists(SMALL) else MASTER
    png = subprocess.run(["rsvg-convert", "-w", str(size), "-h", str(size), svg],
                         check=True, capture_output=True).stdout
    return Image.open(io.BytesIO(png)).convert("RGBA")

def mac(size):
    # macOS icons sit on a 1024 canvas with the tile at 824 px, centred.
    inner = round(size * 824 / 1024)
    canvas = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    off = (size - inner) // 2
    canvas.paste(render(inner, MASTER if inner > 32 else None), (off, off))
    return canvas

def out(*parts):
    p = os.path.join(SRC, *parts)
    os.makedirs(os.path.dirname(p), exist_ok=True)
    return p

def main():
    if not shutil.which("rsvg-convert"):
        sys.exit("rsvg-convert not found (install librsvg)")
    for s in (16, 24, 32, 48, 64, 128, 256, 512, 1024):
        render(s).save(out("png", f"icon-{s}.png"), optimize=True)
    for s in (16, 24, 32, 48, 64, 128, 256, 512):
        render(s).save(out("linux", "hicolor", f"{s}x{s}", "apps", f"{NAME}.png"), optimize=True)
    shutil.copyfile(MASTER, out("linux", "hicolor", "scalable", "apps", f"{NAME}.svg"))

    ico = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
    imgs = [render(s) for s in ico]
    imgs[-1].save(out("windows", f"{NAME}.ico"), format="ICO",
                  sizes=[(s, s) for s in ico], append_images=imgs[:-1])

    icns = [16, 32, 64, 128, 256, 512, 1024]
    imgs = [mac(s) for s in icns]
    imgs[-1].save(out("macos", f"{NAME}.icns"), format="ICNS", append_images=imgs[:-1])
    imgs[-1].save(out("macos", f"{NAME}-1024.png"), optimize=True)
    print("Icons written to", SRC)

if __name__ == "__main__":
    main()
