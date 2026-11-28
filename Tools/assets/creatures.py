#!/usr/bin/env python3
"""Generates the base game's pack of disaster creatures, core.creatures.

    python3 Tools/assets/creatures.py [--root FOLDER] [--list]

The giant monsters of god mode's unrealistic disaster (issue #356,
docs/design/DISASTERS.md "Giant-monster attack"). The game's own creature,
an original design of this repository, not taken from any film, book or
game:

- **The Lodomar** ("creature-lodomar"; from the Portuguese "lodo", mud, and
  "mar", the sea): a beast of estuary mud that rises from the sea or a
  river mouth. It walks on four pillar legs, low and heavy like a heap of
  wet ground. Its back is a ridge of grey basalt columns, with moss and
  barnacles on the flanks; its head is broad and flat, with a wide mouth,
  four drooping barbels and three pale eyes in a row across the brow that
  glow at night. A short tail drags a fan of plates.

Conventions
-----------
- The creature faces +Z and stands with its feet on y = 0, the origin
  between its feet. It is symmetric across X (the game mirrors glTF's X).
- Its legs move as people's do (docs/ASSETS.md, Moving parts): the front
  legs are "arm-l" and "arm-r" pivoting at the shoulder, the hind legs
  "leg-l" and "leg-r" pivoting at the hip; the game swings them about X as
  it walks, so each front leg swings with the hind leg on the other side (a
  walking trot). The game scales the stride to the creature's size.
- Type "prop", with an id starting "creature-": the catalog keeps such
  props out of the props menu (they are not placed by hand); the disaster
  draws them (Presentation/Disasters/MonsterPresenter.cs).

Writes the package the same way as the other generators: true 1:1 metric
scale, sizes measured from the model, the same bytes on every run.
Original work, MIT like the rest of the repository.
"""

import argparse
import math
import os
import shutil
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import lowpoly  # noqa: E402
from lowpoly import Mesh, write_glb  # noqa: E402
from europe_starter import REPO, write_metas  # noqa: E402
from europe_city import asset_toml  # noqa: E402

lowpoly.MATERIALS.update({
    "lodomar_mud": (0.31, 0.27, 0.19, 0.0, 0.95),
    "lodomar_belly": (0.47, 0.42, 0.31, 0.0, 0.9),
    "lodomar_basalt": (0.22, 0.23, 0.25, 0.0, 0.8),
    "lodomar_moss": (0.24, 0.38, 0.27, 0.0, 0.95),
    "lodomar_barnacle": (0.78, 0.76, 0.70, 0.0, 0.8),
    "lodomar_mouth": (0.20, 0.08, 0.08, 0.0, 0.7),
    "lodomar_claw": (0.14, 0.13, 0.12, 0.2, 0.5),
    # "light_" materials glow at night in the game (docs/ASSETS.md): its eyes.
    "light_lodomar_eye": (0.86, 0.95, 0.62, 0.0, 0.3),
})

PACK_ID = "core.creatures"
PACK = dict(
    name="Creatures",
    description="The game's own giant creature for god mode's monster attack: the Lodomar, a beast of estuary mud with a ridge of basalt columns.",
    comment="Creatures: the giant monsters of god mode's unrealistic disaster (issue #356), drawn by the disaster, not placed by hand.",
    assets=[])
VERSION = "1.0.0"
SCRIPT = "Tools/assets/creatures.py"


def creature(id, name, description):
    """Registers a builder fn(m) drawing one creature (see the conventions above)."""
    def wrap(fn):
        PACK["assets"].append(dict(
            id=id, name=name, description=description, type="prop", zones=[], storeys=1,
            households=0, jobs=0, visitors=0, basement_levels=0, depth_m=0.3,
            footing=(0.3, 0.3), centred=True, icon=None, build=fn))
        return fn
    return wrap


# The Lodomar's proportions, metres.
BODY_Y = 22.0          # the middle of its body above the ground
BODY_R = (13.0, 11.0, 34.0)
SHOULDER = (11.0, 19.0, 20.0)   # front legs' pivot (x either side, y, z)
HIP = (11.0, 19.0, -21.0)       # hind legs' pivot


def pillar_leg(m, length, r_top, r_foot):
    """A leg hanging from its pivot at the origin: a thick column, a splayed foot and three claws forward."""
    knee = -0.55 * length
    m.tube("lodomar_mud", (0.0, 0.0, 0.0), (0.0, knee, 0.6), r_top, r_top * 0.85, seg=10)
    m.tube("lodomar_mud", (0.0, knee, 0.6), (0.0, -length + 1.6, 0.0), r_top * 0.85, r_foot, seg=10)
    m.frustum("lodomar_belly", 0.0, 0.3, r_foot * 1.35, r_foot * 1.05, -length, -length + 1.8, seg=10)
    for i in (-1, 0, 1):
        x = i * r_foot * 0.7
        m.beam("lodomar_claw", (x, -length + 0.9, r_foot * 0.9), (x * 1.15, -length + 0.55, r_foot * 1.9), 1.0)
    # A barnacle crust on the outside of the upper leg (symmetric, so both sides match).
    for x in (-1, 1):
        m.frustum("lodomar_barnacle", x * r_top * 0.8, 0.0, 0.9, 0.5, knee + 1.0, knee + 2.4, seg=6)


def basalt_column(m, x, z, base_y, height, r):
    """A hexagonal basalt column standing out of the back, flat topped."""
    m.frustum("lodomar_basalt", x, z, r, r * 0.92, base_y, base_y + height, seg=6)


def back_height(z):
    """Height of the top of the body at z (the ellipsoid's top surface)."""
    rx, ry, rz = BODY_R
    t = max(0.0, 1.0 - (z / rz) ** 2)
    return BODY_Y + ry * math.sqrt(t)


@creature("creature-lodomar", "Lodomar",
          "A beast of estuary mud the height of a tower block, with a ridge of basalt columns on its back. God mode's monster attack.")
def lodomar(m):
    rx, ry, rz = BODY_R
    # The body: a long heap of mud, a paler belly, a hump over the shoulders.
    m.ellipsoid("lodomar_mud", 0.0, BODY_Y, 0.0, rx, ry, rz, seg=14, rings=8)
    m.ellipsoid("lodomar_belly", 0.0, BODY_Y - 5.0, 1.0, rx * 0.82, ry * 0.62, rz * 0.9, seg=12, rings=6)
    m.ellipsoid("lodomar_mud", 0.0, BODY_Y + 4.0, 14.0, rx * 0.85, ry * 0.85, 15.0, seg=12, rings=6)

    # The ridge: basalt columns down the spine, tallest over the shoulders, and a lower row either side.
    for i in range(9):
        z = 24.0 - i * 6.0
        top = back_height(z) - 2.5
        h = 11.0 - abs(i - 2) * 1.0
        basalt_column(m, 0.0, z, top, max(4.0, h), 2.2)
    for i in range(7):
        z = 20.0 - i * 6.5 - 3.0
        top = back_height(z) - 4.5
        for side in (-1, 1):
            basalt_column(m, side * 5.5, z, top, 5.5 - abs(i - 2) * 0.4, 1.6)

    # Moss on the shoulders and haunches, barnacles down the flanks.
    for side in (-1, 1):
        m.ellipsoid("lodomar_moss", side * 8.5, BODY_Y + 6.5, 12.0, 4.5, 2.0, 7.0, seg=8, rings=4)
        m.ellipsoid("lodomar_moss", side * 8.0, BODY_Y + 5.0, -17.0, 4.0, 2.0, 6.0, seg=8, rings=4)
        for j, (z, y) in enumerate(((6.0, BODY_Y + 1.0), (-4.0, BODY_Y - 1.0), (-11.0, BODY_Y + 2.5), (0.0, BODY_Y + 4.0))):
            x = side * (rx * math.sqrt(max(0.0, 1.0 - (z / rz) ** 2 - ((y - BODY_Y) / ry) ** 2)) - 0.4)
            m.frustum("lodomar_barnacle", x, z, 1.3 - j * 0.15, 0.7, y - 0.6, y + 0.9, seg=6)

    # The neck and the head: broad and flat, low in front of the shoulders.
    m.tube("lodomar_mud", (0.0, BODY_Y + 2.0, 26.0), (0.0, 19.0, 40.0), 9.0, 7.0, seg=12)
    head_z, head_y = 45.0, 18.0
    m.ellipsoid("lodomar_mud", 0.0, head_y + 1.5, head_z, 9.5, 4.5, 9.0, seg=12, rings=6)        # the skull
    m.ellipsoid("lodomar_belly", 0.0, head_y - 2.5, head_z + 0.5, 9.0, 2.6, 8.5, seg=12, rings=5)  # the jaw
    m.box("lodomar_mouth", -7.0, 7.0, head_y - 1.2, head_y - 0.2, head_z + 2.0, head_z + 8.8)      # the mouth's line
    # Three eyes in a row across the brow.
    for x in (-4.2, 0.0, 4.2):
        m.ellipsoid("light_lodomar_eye", x, head_y + 4.0 - abs(x) * 0.12, head_z + 6.2 - abs(x) * 0.25, 1.1, 0.9, 0.8, seg=8, rings=4)
    # A low brow of basalt over the eyes.
    m.box("lodomar_basalt", -6.5, 6.5, head_y + 4.8, head_y + 6.0, head_z + 3.0, head_z + 5.6)
    # Four barbels drooping from the corners of the mouth.
    for side in (-1, 1):
        for k, (x0, z0, x1, y1, z1) in enumerate(((8.2, head_z + 4.0, 11.5, 6.0, head_z + 9.0),
                                                   (6.0, head_z + 7.0, 7.0, 4.0, head_z + 13.0))):
            mid = (side * (x0 + x1) / 2 + side * 0.8, head_y - 4.5, (z0 + z1) / 2)
            m.tube("lodomar_mud", (side * x0, head_y - 2.0, z0), mid, 0.9 - k * 0.15, 0.7, seg=6)
            m.tube("lodomar_mud", mid, (side * x1, y1, z1), 0.7, 0.25, seg=6)

    # The tail: three tapering lengths down to the ground and a fan of plates at its end.
    tail = [(0.0, BODY_Y - 1.0, -30.0), (0.0, 14.0, -44.0), (0.0, 8.0, -56.0), (0.0, 3.5, -66.0)]
    radii = [8.0, 5.5, 3.5, 1.8]
    for a, b, r0, r1 in zip(tail, tail[1:], radii, radii[1:]):
        m.tube("lodomar_mud", a, b, r0, r1, seg=10)
    for side in (-1, 0, 1):
        m.taper("lodomar_basalt", 1.2, 0.4, 3.5, 7.5, -67.0, -63.0, -68.5 + abs(side), -66.0 + abs(side), cx=side * 2.5, cx1=side * 4.5)
    for i in range(3):
        z = -40.0 - i * 8.0
        y = 16.5 - i * 4.0
        basalt_column(m, 0.0, z, y - 1.5, 4.0 - i * 0.8, 1.4)

    # The legs, pivoting at the shoulders and the hips.
    sx, sy, sz = SHOULDER
    hx, hy, hz = HIP
    for side, name in ((1, "arm-l"), (-1, "arm-r")):
        pillar_leg(m.child(name, (side * sx, sy, sz)), sy, 5.6, 4.6)
    for side, name in ((1, "leg-l"), (-1, "leg-r")):
        pillar_leg(m.child(name, (side * hx, hy, hz)), hy, 6.2, 5.0)


def manifest():
    return f"""# {PACK['comment']}
# Generated by {SCRIPT}; see docs/ASSETS.md.
id = "{PACK_ID}"
name = "{PACK['name']}"
description = "{PACK['description']}"
author = "OpenSkylines"
version = "{VERSION}"
game = ">=0.1"
kind = ["assets"]
category = "props"
"""


def build_all():
    built = []
    for a in PACK["assets"]:
        m = Mesh()
        a["build"](m)
        built.append((a, m))
    return built


def write_pack(out, listing):
    assets_dir = os.path.join(out, "assets")
    os.makedirs(assets_dir, exist_ok=True)
    wanted = {a["id"] for a in PACK["assets"]}
    if len(wanted) != len(PACK["assets"]):
        sys.exit(f"{PACK_ID}: duplicate asset ids")
    for a in PACK["assets"]:
        if not a["id"].startswith("creature-"):
            sys.exit(f"{a['id']}: a creature's id starts with creature-, so it stays out of the props menu")
    for entry in sorted(os.listdir(assets_dir)):
        base = entry[:-5] if entry.endswith(".meta") else entry
        if base not in wanted:
            path = os.path.join(assets_dir, entry)
            shutil.rmtree(path) if os.path.isdir(path) else os.remove(path)
    with open(os.path.join(out, "manifest.toml"), "w", encoding="utf-8", newline="\n") as f:
        f.write(manifest())
    for a, m in build_all():
        lo, hi = m.bounds()
        if lo[1] < -0.01:
            sys.exit(f"{a['id']}: reaches {lo[1]:.2f} m below the ground")
        folder = os.path.join(assets_dir, a["id"])
        os.makedirs(folder, exist_ok=True)
        write_glb(m, os.path.join(folder, "model.glb"), a["id"])
        with open(os.path.join(folder, "asset.toml"), "w", encoding="utf-8", newline="\n") as f:
            f.write(asset_toml(a, lo, hi, SCRIPT))
        if listing:
            moving = ", ".join(sorted({n for n, _, _ in m.children}))
            print(f"{a['id']:24} {hi[0]-lo[0]:6.2f} x {hi[2]-lo[2]:6.2f} x {hi[1]-max(0, lo[1]):6.2f} m  {m.triangles():6d} tris  {moving}")
    write_metas(out)
    print(f"{len(PACK['assets'])} creatures written to {os.path.relpath(out, REPO)}")


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--root", default=os.path.join(REPO, "Assets", "StreamingAssets", "Packages"),
                    help="folder the package folder is written into")
    ap.add_argument("--list", action="store_true", help="print each creature's size, triangles and moving parts")
    args = ap.parse_args()
    write_pack(os.path.join(args.root, PACK_ID), args.list)


if __name__ == "__main__":
    main()
