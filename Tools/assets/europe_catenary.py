#!/usr/bin/env python3
"""Generates the base game's pack of overhead contact line supports.

    python3 Tools/assets/europe_catenary.py [--list]

core.europe-catenary: the masts, gantries and poles that carry the wires of
electrified railways, tramways and trolleybus routes, as they stand across
Europe: H-beam cantilever masts and portal gantries for 25 kV and 1.5/3 kV
railways, a tension mast with its balance weights, tram poles with bracket
arms, and trolleybus span-wire and bracket poles. Original, generic designs
at true size.

Conventions
-----------
- Wires run along X. The track (or road lane) the wires hang over lies on the
  +Z side of a single mast; a twin mast or a centre pole stands between two
  tracks; a gantry spans across the tracks along Z.
- Every model is centred on its bounds (the game's checks want the origin in
  the middle of the footprint), so a mast whose arm reaches over the track is
  NOT at the origin: ATTACH below gives, in model metres after centring, where
  the mast stands and where each wire is held. The game places a model so
  that its wire points sit over the track's centre line, then strings the
  wires from one support to the next (see the main thread's catenary view).
- Heights above the rail head or road surface: railway contact wire 5.5 m,
  messenger (catenary) wire 1.2 m above it at 6.7 m; tram contact wire 6.0 m;
  trolleybus twin wires 5.8 m, 0.6 m apart; trolleybus span wire 7.0 m.
- Foundations reach 2.0 to 2.5 m below ground and are drawn (a concrete
  block), as the underground view shows them.

Wire attachment points (model metres, after centring; x along the wires,
y up, z across):

    rail-cantilever-mast      mast (0, 0, -1.45); contact (0, 5.5, 1.55); messenger (0, 6.7, 1.55)
    rail-twin-cantilever-mast mast (0, 0, 0); contact (0, 5.5, -2.25), (0, 5.5, 2.25); messenger at 6.7 m over both
    rail-portal-2-track       masts (0, 0, -5.0), (0, 0, 5.0); contact (0, 5.5, -2.25), (0, 5.5, 2.25); messenger 6.7 m
    rail-portal-4-track       masts (0, 0, -10.0), (0, 0, 10.0); contact at z -6.75, -2.25, 2.25, 6.75, 5.5 m; messenger 6.7 m
    rail-tension-mast         mast (0, 0, 0.975); contact anchor (0, 5.5, 1.675); messenger anchor (0, 6.7, 1.675)
    tram-centre-pole          pole (0, 0, 0); contact (0, 6.0, -1.6), (0, 6.0, 1.6)
    tram-side-pole            pole (0, 0, -1.975); contact (0, 6.0, 2.025)
    trolleybus-span-pole      pole (0, 0, -0.125); span wire eye (0, 7.0, 0.475)
    trolleybus-bracket-pole   pole (0, 0, -2.275); twin wires (0, 5.8, 1.925), (0, 5.8, 2.525)

The same table is the module-level ATTACH dict, filled in from the models
themselves when the pack is written (so it can never drift from them), and
printed by --list.

Writes Assets/StreamingAssets/Packages/core.europe-catenary/ the same way as
the other generators: true 1:1 metric scale, sizes measured from the model,
the same bytes on every run. Original work, MIT like the rest of the repository.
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
    "galvanised": (0.66, 0.68, 0.69, 0.7, 0.45),
    "mast_paint": (0.30, 0.36, 0.33, 0.4, 0.5),
    "glass_insulator": (0.35, 0.55, 0.45, 0.2, 0.15),
    "weight_concrete": (0.58, 0.57, 0.54, 0.0, 0.9),
})

PACK_ID = "core.europe-catenary"
PACK = dict(
    name="European overhead contact lines",
    description="Masts, gantries and poles that carry the wires of electrified railways, tramways and trolleybus routes, at true size.",
    comment="Overhead contact line supports: railway masts and gantries, tram and trolleybus poles.",
    assets=[])
VERSION = "1.0.0"
SCRIPT = "Tools/assets/europe_catenary.py"

CONTACT_RAIL = 5.5
MESSENGER_RAIL = 6.7
CONTACT_TRAM = 6.0
TROLLEY_WIRES = 5.8
TROLLEY_SPAN = 7.0

# Filled in by write_pack: asset id -> {"mast": [...], "contact": [...], "messenger": [...], ...} in model metres after centring.
ATTACH = {}


def support(id, name, description, depth_m=2.5, icon="cable"):
    """Registers a builder: fn(m) draws it in natural coordinates and returns its attachment points (same coordinates)."""
    def wrap(fn):
        PACK["assets"].append(dict(
            id=id, name=name, description=description, type="utility", zones=[], storeys=1,
            households=0, jobs=0, visitors=0, basement_levels=0, depth_m=depth_m,
            footing=None, centred=False, icon=icon, build=fn))
        return fn
    return wrap


# ---------------------------------------------------------------- parts

def foundation(m, x, z, w, d, depth):
    m.box("concrete", x - w / 2, x + w / 2, -depth, 0.15, z - d / 2, z + d / 2)


def h_mast(m, x, z, height, mat="galvanised", depth=2.4):
    """An H-beam mast, flanges facing the track (along Z), on its foundation."""
    foundation(m, x, z, 0.8, 0.8, depth)
    w, d, t = 0.26, 0.24, 0.02
    m.box(mat, x - w / 2, x + w / 2, 0.15, height, z - d / 2, z - d / 2 + t)
    m.box(mat, x - w / 2, x + w / 2, 0.15, height, z + d / 2 - t, z + d / 2)
    m.box(mat, x - t / 2, x + t / 2, 0.15, height, z - d / 2, z + d / 2)
    m.box(mat, x - 0.18, x + 0.18, 0.15, 0.3, z - 0.18, z + 0.18)        # base plate


def round_pole(m, x, z, height, r0=0.11, r1=0.07, mat="mast_paint", depth=2.0):
    foundation(m, x, z, 0.7, 0.7, depth)
    m.frustum(mat, x, z, r0 * 1.6, r0 * 1.3, 0.15, 0.6, seg=10)          # base collar
    m.frustum(mat, x, z, r0, r1, 0.15, height, seg=10)
    m.frustum(mat, x, z, r1 * 1.4, r1 * 0.6, height, height + 0.12, seg=10)


def insulator(m, a, b, r=0.06):
    """A rod insulator between two points (the sheds drawn as a fatter tube)."""
    m.tube("glass_insulator", a, b, r, r, seg=8)


def cantilever(m, x, z0, z1, contact, messenger):
    """A railway cantilever from a mast face at z0 out to the wire over z1:
    stay tube to the messenger support, registration tube to the contact wire."""
    s = 1 if z1 > z0 else -1
    zi = z0 + s * 0.45
    insulator(m, (x, messenger + 0.35, z0), (x, messenger + 0.3, zi), 0.055)
    insulator(m, (x, contact + 0.25, z0), (x, contact + 0.22, zi), 0.055)
    m.tube("galvanised", (x, messenger + 0.3, zi), (x, messenger + 0.05, z1 + s * 0.15), 0.03, 0.03, seg=6)   # upper tube
    m.tube("galvanised", (x, contact + 0.22, zi), (x, contact + 0.2, z1 + s * 0.3), 0.03, 0.03, seg=6)         # registration tube
    m.tube("galvanised", (x, messenger + 0.05, z1), (x, contact + 0.2, z1 + s * 0.1), 0.02, 0.02, seg=6)      # dropper strut
    m.tube("galvanised", (x, contact + 0.2, z1 + s * 0.25), (x, contact + 0.02, z1), 0.015, 0.015, seg=6)    # steady arm
    m.box("galvanised", x - 0.08, x + 0.08, messenger - 0.04, messenger + 0.06, z1 - 0.06, z1 + 0.06)       # messenger clamp


def lattice_beam(m, z0, z1, y0, y1, x=0.0, w=0.5, bay=1.25):
    """A box-lattice girder from z0 to z1 between heights y0 and y1."""
    for dx in (-w / 2, w / 2):
        for y in (y0, y1):
            m.box("galvanised", x + dx - 0.04, x + dx + 0.04, y - 0.04, y + 0.04, z0, z1)
        n = max(1, int(abs(z1 - z0) // bay))
        for k in range(n):
            za = z0 + (z1 - z0) * k / n
            zb = z0 + (z1 - z0) * (k + 1) / n
            m.tube("galvanised", (x + dx, y0, za), (x + dx, y1, zb), 0.025, 0.025, seg=4)
            m.box("galvanised", x + dx - 0.025, x + dx + 0.025, y0, y1, za - 0.025, za + 0.025)
    for k in range(int(abs(z1 - z0) // bay) + 1):
        z = z0 + (z1 - z0) * k / max(1, int(abs(z1 - z0) // bay))
        m.box("galvanised", x - w / 2, x + w / 2, y1 - 0.03, y1 + 0.03, z - 0.03, z + 0.03)


def bracket_arm(m, z0, z1, y, x=0.0, rise=0.6):
    """A tubular bracket arm with its tie rod, from a pole face at z0 out to z1 at height y."""
    m.tube("mast_paint", (x, y, z0), (x, y, z1), 0.045, 0.035, seg=8)
    m.tube("mast_paint", (x, y + rise, z0), (x, y + 0.02, z0 + (z1 - z0) * 0.7), 0.018, 0.018, seg=6)


def hanger(m, x, z, y, wire_y, twin=None):
    """Insulated hanger from an arm at height y down to a contact wire at wire_y (twin: second wire z)."""
    for zz in ([z] if twin is None else [z, twin]):
        insulator(m, (x, y, zz), (x, y - 0.25, zz), 0.04)
        m.box("galvanised", x - 0.015, x + 0.015, wire_y + 0.03, y - 0.25, zz - 0.015, zz + 0.015)      # dropper
        m.box("galvanised", x - 0.2, x + 0.2, wire_y + 0.01, wire_y + 0.05, zz - 0.025, zz + 0.025)     # wire ear
    if twin is not None:
        m.box("galvanised", x - 0.02, x + 0.02, y - 0.27, y - 0.23, min(z, twin), max(z, twin))      # spacer bar


# ---------------------------------------------------------------- railway

@support("rail-cantilever-mast", "Railway cantilever mast",
         "An H-beam mast at the side of the track with a cantilever reaching 3 m over it: contact wire at 5.5 m, messenger wire at 6.7 m.")
def rail_cantilever(m):
    h_mast(m, 0.0, 0.0, 8.5)
    cantilever(m, 0.0, 0.14, 3.0, CONTACT_RAIL, MESSENGER_RAIL)
    return {"mast": [(0.0, 0.0, 0.0)], "contact": [(0.0, CONTACT_RAIL, 3.0)], "messenger": [(0.0, MESSENGER_RAIL, 3.0)]}


@support("rail-twin-cantilever-mast", "Railway twin cantilever mast",
         "An H-beam mast between two tracks 4.5 m apart, with a cantilever to each: contact wires at 5.5 m, messenger wires at 6.7 m.")
def rail_twin_cantilever(m):
    h_mast(m, 0.0, 0.0, 8.5)
    cantilever(m, 0.0, 0.14, 2.25, CONTACT_RAIL, MESSENGER_RAIL)
    cantilever(m, 0.0, -0.14, -2.25, CONTACT_RAIL, MESSENGER_RAIL)
    return {"mast": [(0.0, 0.0, 0.0)],
            "contact": [(0.0, CONTACT_RAIL, -2.25), (0.0, CONTACT_RAIL, 2.25)],
            "messenger": [(0.0, MESSENGER_RAIL, -2.25), (0.0, MESSENGER_RAIL, 2.25)]}


def portal(m, half_span, tracks):
    for z in (-half_span, half_span):
        h_mast(m, 0.0, z, 8.6)
    lattice_beam(m, -half_span, half_span, 7.8, 8.6)
    for z in tracks:
        # A drop tube from the girder to each track's wires, with its registration.
        m.tube("galvanised", (0.0, 7.8, z), (0.0, MESSENGER_RAIL + 0.3, z), 0.04, 0.04, seg=6)
        insulator(m, (0.0, MESSENGER_RAIL + 0.3, z), (0.0, MESSENGER_RAIL + 0.05, z), 0.05)
        m.box("galvanised", -0.08, 0.08, MESSENGER_RAIL - 0.04, MESSENGER_RAIL + 0.06, z - 0.06, z + 0.06)
        m.tube("galvanised", (0.0, MESSENGER_RAIL - 0.05, z), (0.0, CONTACT_RAIL + 0.15, z + 0.3), 0.02, 0.02, seg=6)
        m.tube("galvanised", (0.0, CONTACT_RAIL + 0.15, z + 0.3), (0.0, CONTACT_RAIL + 0.02, z), 0.015, 0.015, seg=6)
    return {"mast": [(0.0, 0.0, -half_span), (0.0, 0.0, half_span)],
            "contact": [(0.0, CONTACT_RAIL, z) for z in tracks],
            "messenger": [(0.0, MESSENGER_RAIL, z) for z in tracks]}


@support("rail-portal-2-track", "Railway portal over two tracks",
         "A lattice girder on two masts 10 m apart, spanning two tracks 4.5 m apart: contact wires at 5.5 m, messenger wires at 6.7 m.")
def rail_portal_2(m):
    return portal(m, 5.0, (-2.25, 2.25))


@support("rail-portal-4-track", "Railway portal over four tracks",
         "A lattice girder on two masts 20 m apart, spanning four tracks 4.5 m apart: contact wires at 5.5 m, messenger wires at 6.7 m.")
def rail_portal_4(m):
    return portal(m, 10.0, (-6.75, -2.25, 2.25, 6.75))


@support("rail-tension-mast", "Railway tension mast",
         "The mast where a wire section ends: the contact and messenger wires are anchored at 5.5 m and 6.7 m through a pulley to a stack of concrete balance weights that keeps them taut.", depth_m=3.0)
def rail_tension(m):
    h_mast(m, 0.0, 0.0, 9.0, depth=2.9)
    # The back-stay to the ground and the balance weights hanging behind the mast.
    m.tube("galvanised", (0.0, 8.6, -0.14), (0.0, 0.2, -2.4), 0.02, 0.02, seg=6)
    foundation(m, 0.0, -2.4, 0.5, 0.5, 1.5)
    m.frustum("galvanised", 0.0, -0.45, 0.28, 0.28, 7.8, 7.85, seg=12)
    m.tube("galvanised", (0.0, 7.85, -0.45), (0.0, 7.85, -0.2), 0.3, 0.3, seg=12)        # pulley wheel
    m.tube("galvanised", (0.0, 7.6, -0.45), (0.0, 3.6, -0.45), 0.012, 0.012, seg=4)
    for k in range(10):
        y = 1.6 + k * 0.2
        m.box("weight_concrete", -0.22, 0.22, y, y + 0.18, -0.6, -0.3)
    m.tube("galvanised", (0.0, 3.6, -0.45), (0.0, 1.6, -0.45), 0.02, 0.02, seg=4)
    for y in (CONTACT_RAIL, MESSENGER_RAIL):
        insulator(m, (0.0, y, 0.14), (0.0, y, 0.6), 0.05)
        m.box("galvanised", -0.06, 0.06, y - 0.06, y + 0.06, 0.6, 0.7)
    return {"mast": [(0.0, 0.0, 0.0)], "contact": [(0.0, CONTACT_RAIL, 0.7)], "messenger": [(0.0, MESSENGER_RAIL, 0.7)]}


# ---------------------------------------------------------------- tram

@support("tram-centre-pole", "Tram centre pole",
         "A tapered steel pole between two tram tracks with twin bracket arms: contact wires at 6.0 m, 1.6 m either side of the pole.", depth_m=2.1)
def tram_centre(m):
    round_pole(m, 0.0, 0.0, 7.6, r0=0.12, r1=0.08, depth=2.0)
    for s in (-1, 1):
        bracket_arm(m, s * 0.09, s * 1.9, 6.6)
        hanger(m, 0.0, s * 1.6, 6.6, CONTACT_TRAM)
    m.frustum("glass", 0.0, 0.0, 0.25, 0.18, 7.75, 8.05, seg=10)        # a lantern on top, as many city poles carry
    return {"mast": [(0.0, 0.0, 0.0)], "contact": [(0.0, CONTACT_TRAM, -1.6), (0.0, CONTACT_TRAM, 1.6)]}


@support("tram-side-pole", "Tram side pole",
         "A tapered steel pole at the kerb with a bracket arm reaching 4 m over the tram track: contact wire at 6.0 m.", depth_m=2.1)
def tram_side(m):
    round_pole(m, 0.0, 0.0, 7.4, r0=0.12, r1=0.08, depth=2.0)
    bracket_arm(m, 0.09, 4.3, 6.6)
    hanger(m, 0.0, 4.0, 6.6, CONTACT_TRAM)
    return {"mast": [(0.0, 0.0, 0.0)], "contact": [(0.0, CONTACT_TRAM, 4.0)]}


# ---------------------------------------------------------------- trolleybus

@support("trolleybus-span-pole", "Trolleybus span-wire pole",
         "A round steel pole at the kerb for a span wire strung across the street at 7.0 m, from which the trolleybus wires hang at 5.8 m.", depth_m=2.1)
def trolley_span(m):
    round_pole(m, 0.0, 0.0, 8.5, r0=0.13, r1=0.08, depth=2.0)
    m.frustum("galvanised", 0.0, 0.0, 0.12, 0.12, TROLLEY_SPAN - 0.08, TROLLEY_SPAN + 0.08, seg=10)   # span wire band
    m.box("galvanised", -0.03, 0.03, TROLLEY_SPAN - 0.03, TROLLEY_SPAN + 0.03, 0.08, 0.3)
    insulator(m, (0.0, TROLLEY_SPAN, 0.3), (0.0, TROLLEY_SPAN, 0.6), 0.04)
    return {"mast": [(0.0, 0.0, 0.0)], "span": [(0.0, TROLLEY_SPAN, 0.6)]}


@support("trolleybus-bracket-pole", "Trolleybus bracket pole",
         "A round steel pole at the kerb with a bracket arm reaching 4.5 m over the kerb lane: twin trolleybus wires at 5.8 m, 0.6 m apart.", depth_m=2.1)
def trolley_bracket(m):
    round_pole(m, 0.0, 0.0, 7.2, r0=0.13, r1=0.08, depth=2.0)
    bracket_arm(m, 0.09, 4.9, 6.4)
    hanger(m, 0.0, 4.2, 6.4, TROLLEY_WIRES, twin=4.8)
    return {"mast": [(0.0, 0.0, 0.0)], "wires": [(0.0, TROLLEY_WIRES, 4.2), (0.0, TROLLEY_WIRES, 4.8)]}


# ---------------------------------------------------------------- writing

def centre(m):
    """Moves the model across the ground so the middle of its bounds is on the origin; returns the shift."""
    lo, hi = m.bounds()
    dx, dz = round((lo[0] + hi[0]) / 2, 4), round((lo[2] + hi[2]) / 2, 4)
    for pos, _, _ in m.parts.values():
        pos[:] = [(round(x - dx, 4), y, round(z - dz, 4)) for x, y, z in pos]
    return dx, dz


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
category = "transport"
"""


def build_all():
    """Builds every model, centred; fills ATTACH. Returns [(asset, mesh)]."""
    built = []
    for a in PACK["assets"]:
        m = Mesh()
        points = a["build"](m)
        dx, dz = centre(m)
        ATTACH[a["id"]] = {k: [(round(x - dx, 3), round(y, 3), round(z - dz, 3)) for x, y, z in v] for k, v in points.items()}
        built.append((a, m))
    return built


def write_pack(out, listing):
    assets_dir = os.path.join(out, "assets")
    os.makedirs(assets_dir, exist_ok=True)
    wanted = {a["id"] for a in PACK["assets"]}
    if len(wanted) != len(PACK["assets"]):
        sys.exit(f"{PACK_ID}: duplicate asset ids")
    for entry in sorted(os.listdir(assets_dir)):
        base = entry[:-5] if entry.endswith(".meta") else entry
        if base not in wanted:
            path = os.path.join(assets_dir, entry)
            shutil.rmtree(path) if os.path.isdir(path) else os.remove(path)
    with open(os.path.join(out, "manifest.toml"), "w", encoding="utf-8", newline="\n") as f:
        f.write(manifest())
    for a, m in build_all():
        lo, hi = m.bounds()
        folder = os.path.join(assets_dir, a["id"])
        os.makedirs(folder, exist_ok=True)
        write_glb(m, os.path.join(folder, "model.glb"), a["id"])
        with open(os.path.join(folder, "asset.toml"), "w", encoding="utf-8", newline="\n") as f:
            f.write(asset_toml(a, lo, hi, SCRIPT))
        if listing:
            print(f"{a['id']:26} {hi[0]-lo[0]:5.2f} x {hi[2]-lo[2]:6.2f} x {hi[1]-max(0, lo[1]):5.2f} m  below {lo[1]:5.2f}  {m.triangles():5d} tris")
            for k, v in ATTACH[a["id"]].items():
                print(f"    {k:10} {v}")
    write_metas(out)
    print(f"{len(PACK['assets'])} supports written to {os.path.relpath(out, REPO)}")


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--root", default=os.path.join(REPO, "Assets", "StreamingAssets", "Packages"),
                    help="folder the package folder is written into")
    ap.add_argument("--list", action="store_true", help="print each model's size, triangles and wire points")
    args = ap.parse_args()
    write_pack(os.path.join(args.root, PACK_ID), args.list)


if __name__ == "__main__":
    main()
