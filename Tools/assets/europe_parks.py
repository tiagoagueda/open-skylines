#!/usr/bin/env python3
"""Generates the base game's pack of parks, public space and park trees.

    python3 Tools/assets/europe_parks.py [--root FOLDER] [--list]

core.europe-parks: what a European town puts in its parks and squares. A
fenced playground, a fountain, a bandstand, sports grounds (a full-size
football pitch, a five-a-side cage, basketball and tennis courts, a skate
park), allotments, paving and steps for squares, a planter bench, park
railings and gates, a picnic table, a pond and a pond edge; and park trees
in their seasons: lime, horse chestnut and wild cherry in summer, autumn
and winter (the cherry also in blossom), silver birch in autumn and winter
(core.europe-starter has it in summer), a row of cypresses, an old umbrella
pine, an olive and two palms. And whole parks to place as public services
(services/parks.lua, issue #294): a small park, a town square and a large
town park, each one model. Original, generic designs at true size
(pitches and courts to the sports' own rules: FIFA 105 x 68 m, FIBA 28 x
15 m, ITF 23.77 x 10.97 m).

Conventions
-----------
- Every model is a prop (the props and trees menu), centred on its bounds,
  standing on y = 0; flat grounds are a few centimetres thick.
- Seasonal looks are separate models: tree-lime (summer), tree-lime-autumn,
  tree-lime-winter, and so on. The three share one branch skeleton, so a
  view that swaps them by season swaps the same tree.
- Moving parts (child nodes; see docs/ASSETS.md, "Moving parts"):
    swing      a swing seat hanging from its node's origin on the top bar:
               a pendulum about its X axis (the bar), about +-25 degrees.
    spin       the roundabout's platform: turns about its Y axis through
               its origin, a slow turn every 3 or 4 seconds while in use.
    gate-left  a park gate leaf hinged at its node's origin: turns about Y,
    gate-right 0 shut to 90 degrees open, both leaves swinging towards -z
               (into the park), open while the park is open. Each leaf
               runs from its hinge towards the middle of the gateway.
  The game does not move these yet (only wheel and door+z/door-z); they
  draw at rest until it does.

Writes Assets/StreamingAssets/Packages/core.europe-parks/ like the other
generators: true 1:1 metric scale, sizes measured from the model, the same
bytes on every run. Original work, MIT like the rest of the repository.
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
    # Leaves and bark through the seasons.
    "leaf_lime": (0.40, 0.56, 0.22, 0.0, 0.9),
    "leaf_chestnut": (0.20, 0.38, 0.15, 0.0, 0.9),
    "leaf_yellow": (0.86, 0.70, 0.18, 0.0, 0.9),
    "leaf_gold": (0.80, 0.56, 0.14, 0.0, 0.9),
    "leaf_orange": (0.78, 0.38, 0.10, 0.0, 0.9),
    "leaf_russet": (0.55, 0.26, 0.10, 0.0, 0.9),
    "leaf_red": (0.66, 0.16, 0.10, 0.0, 0.9),
    "leaf_silver": (0.50, 0.56, 0.42, 0.0, 0.85),
    "leaf_palm": (0.30, 0.46, 0.20, 0.0, 0.8),
    "blossom_pink": (0.95, 0.72, 0.80, 0.0, 0.85),
    "blossom_white": (0.95, 0.94, 0.90, 0.0, 0.85),
    "bark_grey": (0.40, 0.37, 0.33, 0.0, 0.95),
    "bark_cherry": (0.36, 0.22, 0.18, 0.0, 0.8),
    "bark_olive": (0.46, 0.43, 0.36, 0.0, 0.95),
    "bark_palm": (0.52, 0.43, 0.30, 0.0, 0.95),
    # Grounds.
    "grass_light": (0.46, 0.60, 0.30, 0.0, 0.95),
    "grass_dark": (0.32, 0.47, 0.22, 0.0, 0.95),
    "turf": (0.22, 0.52, 0.26, 0.0, 0.7),
    "line_white": (0.96, 0.96, 0.94, 0.0, 0.6),
    "court_blue": (0.18, 0.36, 0.56, 0.0, 0.7),
    "court_green": (0.22, 0.44, 0.32, 0.0, 0.7),
    "court_red": (0.62, 0.26, 0.20, 0.0, 0.75),
    "safety_red": (0.66, 0.22, 0.18, 0.0, 0.95),
    "safety_green": (0.28, 0.48, 0.28, 0.0, 0.95),
    "sand": (0.86, 0.78, 0.56, 0.0, 1.0),
    "soil": (0.34, 0.25, 0.17, 0.0, 1.0),
    "crop": (0.36, 0.58, 0.22, 0.0, 0.9),
    "skate_concrete": (0.74, 0.73, 0.70, 0.0, 0.8),
    "granite_light": (0.72, 0.70, 0.67, 0.0, 0.85),
    "granite_dark": (0.48, 0.47, 0.46, 0.0, 0.85),
    "limestone": (0.92, 0.90, 0.84, 0.0, 0.9),
    "basalt": (0.18, 0.18, 0.19, 0.0, 0.9),
    "stone": (0.66, 0.62, 0.55, 0.0, 0.9),
    "net": (0.20, 0.21, 0.22, 0.0, 0.8),
    "water_jet": (0.80, 0.90, 0.95, 0.1, 0.1),
    "reed": (0.46, 0.52, 0.26, 0.0, 0.9),
    "lily": (0.24, 0.46, 0.22, 0.0, 0.6),
    "park_iron": (0.10, 0.16, 0.12, 0.5, 0.5),
    "gilt": (0.80, 0.66, 0.30, 0.8, 0.3),
    "plastic_blue": (0.16, 0.42, 0.72, 0.0, 0.4),
    "plastic_yellow": (0.95, 0.76, 0.12, 0.0, 0.4),
    "plastic_red": (0.82, 0.18, 0.14, 0.0, 0.4),
    "plastic_orange": (0.92, 0.42, 0.10, 0.0, 0.4),
})

PACK_ID = "core.europe-parks"
PACK = dict(
    name="European parks and public space",
    description="Ready-made parks and a town square, playgrounds, fountains, a bandstand, sports grounds, allotments, paving for squares, railings and gates, ponds, and park trees in their seasons.",
    comment="Parks and public space: small and large parks, a town square, playground, fountain, bandstand, pitches and courts, allotments, plaza paving, railings, ponds, seasonal park trees.",
    assets=[])
VERSION = "1.0.0"
SCRIPT = "Tools/assets/europe_parks.py"


def prop(id, name, description, icon, depth_m=0.3, footing=None):
    """Registers a builder fn(m) for a prop: its footing (w, d) is the underground footprint, or the whole footprint when None."""
    def wrap(fn):
        PACK["assets"].append(dict(
            id=id, name=name, description=description, type="prop", zones=[], storeys=1,
            households=0, jobs=0, visitors=0, basement_levels=0, depth_m=depth_m,
            footing=footing, centred=True, icon=icon, build=fn))
        return fn
    return wrap


# ---------------------------------------------------------------- helpers

class Rand:
    """A small deterministic generator, so every run draws the same trees."""

    def __init__(self, seed):
        self.x = (seed * 2654435761) & 0x7FFFFFFF or 1

    def next(self):
        self.x = (self.x * 1103515245 + 12345) & 0x7FFFFFFF
        return self.x / 0x80000000

    def range(self, lo, hi):
        return lo + (hi - lo) * self.next()


def strip(m, mat, a, b, w, y0=0.0, y1=0.02):
    """A flat strip w wide from (x, z) point a to b: painted lines, paths, edging."""
    dx, dz = b[0] - a[0], b[1] - a[1]
    n = math.hypot(dx, dz)
    if n < 1e-6:
        return
    px, pz = -dz / n * w / 2, dx / n * w / 2
    pts = []
    for y in (y0, y1):
        pts += [(a[0] + px, y, a[1] + pz), (b[0] + px, y, b[1] + pz), (b[0] - px, y, b[1] - pz), (a[0] - px, y, a[1] - pz)]
    m.solid(mat, pts, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])


def ring_line(m, mat, cx, cz, r, w, y0, y1, a0=0.0, a1=2 * math.pi, seg=32):
    """A painted circle or arc of radius r, from angle a0 to a1 (radians, from +X towards +Z)."""
    for i in range(seg):
        t0 = a0 + (a1 - a0) * i / seg
        t1 = a0 + (a1 - a0) * (i + 1) / seg
        strip(m, mat, (cx + r * math.cos(t0), cz + r * math.sin(t0)), (cx + r * math.cos(t1), cz + r * math.sin(t1)), w, y0, y1)


def rect_line(m, mat, x0, x1, z0, z1, w, y0, y1):
    """A painted rectangle, its lines centred on the edges."""
    strip(m, mat, (x0 - w / 2, z0), (x1 + w / 2, z0), w, y0, y1)
    strip(m, mat, (x0 - w / 2, z1), (x1 + w / 2, z1), w, y0, y1)
    strip(m, mat, (x0, z0), (x0, z1), w, y0, y1)
    strip(m, mat, (x1, z0), (x1, z1), w, y0, y1)


def blade(m, mat, base, tip, width, droop=0.0):
    """A flat leaf blade from base to tip (a palm frond, a fern): a thin diamond, its far half drooping."""
    mid = ((base[0] + tip[0]) / 2, (base[1] + tip[1]) / 2 + droop * 0.3, (base[2] + tip[2]) / 2)
    tip = (tip[0], tip[1] - droop, tip[2])
    dx, dz = tip[0] - base[0], tip[2] - base[2]
    n = math.hypot(dx, dz) or 1.0
    px, pz = -dz / n * width / 2, dx / n * width / 2
    for a, b, wa, wb in ((base, mid, 0.15, 1.0), (mid, tip, 1.0, 0.05)):
        pts = []
        for dy in (0.0, -0.03):
            pts += [(a[0] + px * wa, a[1] + dy, a[2] + pz * wa), (b[0] + px * wb, b[1] + dy, b[2] + pz * wb),
                    (b[0] - px * wb, b[1] + dy, b[2] - pz * wb), (a[0] - px * wa, a[1] + dy, a[2] - pz * wa)]
        m.solid(mat, pts, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])


def bench(m, x, z, yaw_z=False, length=1.8):
    """A park bench, its length along X (or Z), seat 0.45 m, back on the -z (or -x) side."""
    def b(x0, x1, y0, y1, z0, z1, mat):
        if yaw_z:
            m.box(mat, x + z0, x + z1, y0, y1, z + x0, z + x1)
        else:
            m.box(mat, x + x0, x + x1, y0, y1, z + z0, z + z1)
    h = length / 2
    for sx in (-h + 0.1, h - 0.16):
        b(sx, sx + 0.06, 0.0, 0.45, -0.25, 0.22, "park_iron")
        b(sx, sx + 0.06, 0.45, 0.85, -0.25, -0.19, "park_iron")
    b(-h, h, 0.42, 0.47, -0.22, 0.24, "timber")
    b(-h, h, 0.55, 0.82, -0.25, -0.21, "timber")


def tree_skeleton(seed, trunk_h, trunk_r, limbs, limb_len, limb_rise, levels=3, spread=0.75, lean=0.0):
    """
    A branching tree: [(a, b, radius, level)] and the tips of the main
    limbs [(point, level)]. Level 0 is the trunk, 1 the main limbs, 2 and 3
    the branches and twigs a bare winter tree shows.
    """
    r = Rand(seed)
    segs = [((0.0, 0.0, 0.0), (lean, trunk_h, 0.0), trunk_r, 0)]
    tips = []

    def grow(a, direction, length, radius, level):
        b = (a[0] + direction[0] * length, a[1] + direction[1] * length, a[2] + direction[2] * length)
        segs.append((a, b, radius, level))
        tips.append((b, level))
        if level >= levels:
            return
        for k in range(2 if level < 2 else 3):
            yaw = r.range(0, 2 * math.pi)
            dx, dz = math.cos(yaw), math.sin(yaw)
            d = (direction[0] * 0.6 + dx * spread * 0.6, direction[1] * 0.7 + 0.25, direction[2] * 0.6 + dz * spread * 0.6)
            n = math.sqrt(sum(c * c for c in d))
            grow(b, (d[0] / n, d[1] / n, d[2] / n), length * r.range(0.5, 0.65), radius * 0.55, level + 1)

    top = (lean, trunk_h, 0.0)
    for i in range(limbs):
        yaw = 2 * math.pi * i / limbs + r.range(-0.3, 0.3)
        out = spread * r.range(0.8, 1.1)
        d = (math.cos(yaw) * out, limb_rise, math.sin(yaw) * out)
        n = math.sqrt(sum(c * c for c in d))
        start = (top[0] * r.range(0.7, 1.0), top[1] - r.range(0.0, trunk_h * 0.25), top[2])
        grow(start, (d[0] / n, d[1] / n, d[2] / n), limb_len * r.range(0.85, 1.15), trunk_r * 0.5, 1)
    return segs, tips


def draw_wood(m, segs, bark, max_level):
    for a, b, radius, level in segs:
        if level > max_level:
            continue
        if radius >= 0.06:
            m.tube(bark, a, b, radius, radius * 0.7, seg=6 if level < 2 else 5)
        else:
            m.beam(bark, a, b, max(0.03, radius * 1.4))


def crowns(m, tips, mats, size, flat=1.0, seed=1, level=2, extra=None):
    """Leaf masses on the branch ends of one level (and an optional central mass)."""
    r = Rand(seed)
    for i, (p, lv) in enumerate(tips):
        if lv != level:
            continue
        s = size * r.range(0.8, 1.15)
        m.ellipsoid(mats[i % len(mats)], p[0], p[1] + s * 0.25 * flat, p[2], s, s * flat, s, seg=8, rings=4)
    if extra:
        x, y, z, rx, ry, rz, mat = extra
        m.ellipsoid(mat, x, y, z, rx, ry, rz, seg=9, rings=5)


# The season each look's suffix is for (asset.toml's season); the look without one is the base, in summer.
SEASON_OF = {"-blossom": "spring", "-autumn": "autumn", "-winter": "winter"}


def seasonal(id, name, description, icon, footing, depth, seasons, base=None):
    """Registers one tree in several seasons: seasons = [(suffix, label, note, fn)]. Each look but the
    summer one is a variant (season, variant_of) of the base: this id, or another package's tree (base)."""
    for suffix, label, note, fn in seasons:
        prop(id + suffix, f"{name}{label}", f"{description}{note}", icon, depth, footing)(fn)
        if suffix:
            PACK["assets"][-1].update(season=SEASON_OF[suffix], variant_of=base or id)


# ---------------------------------------------------------------- trees

# Lime (Tilia x europaea): a tall, dense oval crown; the commonest avenue and park tree of northern Europe. About 22 m.
LIME = tree_skeleton(11, 7.0, 0.42, 6, 6.5, 1.6, spread=0.55)


def lime(m, season):
    segs, tips = LIME
    draw_wood(m, segs, "bark_grey", 3 if season == "winter" else 1)
    if season == "summer":
        crowns(m, tips, ["leaf_lime", "leaf_green"], 3.0, 1.15, 12, extra=(0, 15.5, 0, 5.4, 7.2, 5.4, "leaf_green"))
    elif season == "autumn":
        crowns(m, tips, ["leaf_yellow", "leaf_gold"], 2.6, 1.1, 12, extra=(0, 15.5, 0, 4.8, 6.4, 4.8, "leaf_yellow"))


seasonal("tree-lime", "Lime tree", "A tall common lime with a dense oval crown, the avenue tree of northern Europe. About 22 m", "trees", (3.0, 3.0), 1.5, [
    ("", "", ", in summer leaf.", lambda m: lime(m, "summer")),
    ("-autumn", " in autumn", ", its leaves turned yellow.", lambda m: lime(m, "autumn")),
    ("-winter", " in winter", ", bare.", lambda m: lime(m, "winter")),
])

# Horse chestnut: a broad dome on heavy limbs, white flower candles in late spring. About 20 m.
CHESTNUT = tree_skeleton(23, 4.5, 0.55, 7, 7.0, 1.0, spread=0.85)


def chestnut(m, season):
    segs, tips = CHESTNUT
    draw_wood(m, segs, "bark_grey", 3 if season == "winter" else 1)
    if season == "summer":
        crowns(m, tips, ["leaf_chestnut", "leaf_dark"], 3.4, 0.85, 24, extra=(0, 12.0, 0, 7.5, 5.5, 7.5, "leaf_chestnut"))
        r = Rand(25)
        for i in range(22):  # flower candles on the outside of the crown
            a, e = r.range(0, 2 * math.pi), r.range(0.1, 1.1)
            x, z = math.cos(a) * 7.0 * math.cos(e), math.sin(a) * 7.0 * math.cos(e)
            y = 12.0 + 5.4 * math.sin(e)
            m.frustum("blossom_white", x, z, 0.28, 0.0, y, y + 0.8, seg=5)
    elif season == "autumn":
        crowns(m, tips, ["leaf_orange", "leaf_russet", "leaf_gold"], 3.0, 0.8, 24, extra=(0, 11.6, 0, 6.6, 4.8, 6.6, "leaf_russet"))


seasonal("tree-horse-chestnut", "Horse chestnut", "A broad horse chestnut on heavy limbs, the park and school-yard tree. About 20 m", "trees", (3.5, 3.5), 1.5, [
    ("", "", ", in leaf and in flower.", lambda m: chestnut(m, "summer")),
    ("-autumn", " in autumn", ", its leaves turned orange and brown.", lambda m: chestnut(m, "autumn")),
    ("-winter", " in winter", ", bare.", lambda m: chestnut(m, "winter")),
])

# Silver birch: slender white trunk, drooping twigs. The summer look is core.europe-starter/tree-birch.
BIRCH = tree_skeleton(37, 6.5, 0.18, 5, 4.0, 2.2, spread=0.45)


def birch(m, season):
    segs, tips = BIRCH
    draw_wood(m, segs, "bark_birch", 3 if season == "winter" else 1)
    m.frustum("bark_birch", 0, 0, 0.12, 0.05, 6.0, 12.5, seg=6)  # the leader
    if season == "autumn":
        crowns(m, tips, ["leaf_yellow", "leaf_gold"], 1.7, 1.4, 38, extra=(0, 10.0, 0, 2.4, 3.6, 2.4, "leaf_yellow"))


seasonal("tree-birch", "Silver birch", "A white-barked silver birch. About 13 m", "trees", (2.0, 2.0), 1.2, [
    ("-autumn", " in autumn", ", its leaves turned gold (in summer: core.europe-starter's Silver birch).", lambda m: birch(m, "autumn")),
    ("-winter", " in winter", ", bare, its white bark showing.", lambda m: birch(m, "winter")),
], base="core.europe-starter/tree-birch")

# Wild cherry: a spreading vase-shaped crown; pink blossom in spring, red in autumn. About 9 m.
CHERRY = tree_skeleton(41, 1.8, 0.24, 5, 3.0, 1.2, spread=0.9)


def cherry(m, season):
    segs, tips = CHERRY
    draw_wood(m, segs, "bark_cherry", 3 if season == "winter" else 2)
    looks = {"blossom": (["blossom_pink", "blossom_white", "blossom_pink"], 1.15),
             "summer": (["leaf_green", "leaf_light"], 1.25),
             "autumn": (["leaf_red", "leaf_orange", "leaf_red"], 1.1)}
    if season in looks:
        mats, size = looks[season]
        crowns(m, tips, mats, size, 0.75, 42, level=3)


seasonal("tree-cherry", "Ornamental cherry", "A spreading ornamental cherry, planted along streets and in parks for its spring blossom. About 8 m tall and as wide", "flower-2", (2.0, 2.0), 1.2, [
    ("-blossom", " in blossom", ", covered in pink blossom in spring.", lambda m: cherry(m, "blossom")),
    ("", "", ", in summer leaf.", lambda m: cherry(m, "summer")),
    ("-autumn", " in autumn", ", its leaves turned red.", lambda m: cherry(m, "autumn")),
    ("-winter", " in winter", ", bare.", lambda m: cherry(m, "winter")),
])


@prop("tree-cypress-row", "Row of cypresses",
      "Three tall Italian cypresses 4 m apart, as they line cemetery walks and country drives in the south. About 16 m.",
      "tree-pine", 1.2, (10.0, 1.6))
def cypress_row(m):
    for i, (x, h) in enumerate(((-4.0, 15.5), (0.0, 16.5), (4.0, 15.0))):
        m.frustum("bark", x, 0, 0.2, 0.16, 0.0, 1.0, seg=6)
        m.ellipsoid("leaf_dark", x, h / 2 + 0.6, 0, 1.35, h / 2 - 0.4, 1.35, seg=8, rings=6)
        m.ellipsoid("leaf_chestnut", x + 0.3, h * 0.35, 0.2, 1.1, h * 0.2, 1.0, seg=6, rings=4)


@prop("tree-umbrella-pine-old", "Old umbrella pine",
      "A centuries-old umbrella pine on two leaning trunks, its flat crown 20 m across, the landmark of a Mediterranean park. About 18 m.",
      "tree-pine", 2.0, (4.0, 4.0))
def umbrella_pine_old(m):
    for (tx, tz), top in (((-0.6, 0.2), (-3.5, 13.0, 1.0)), ((0.6, -0.2), (3.0, 14.0, -1.5))):
        m.tube("bark", (tx, 0, tz), top, 0.55, 0.32, seg=7)
        for k, (dx, dz) in enumerate(((-3.0, 2.0), (3.0, 1.0), (0.5, -3.2))):
            m.tube("bark", top, (top[0] + dx, top[1] + 2.0, top[2] + dz), 0.24, 0.12, seg=5)
    r = Rand(51)
    for i in range(7):
        a = 2 * math.pi * i / 7
        x, z = math.cos(a) * 5.5, math.sin(a) * 5.0
        m.ellipsoid("leaf_olive", x, 15.6 + r.range(-0.4, 0.4), z, 4.2, 1.6, 4.0, seg=9, rings=4)
    m.ellipsoid("leaf_olive", 0, 16.3, 0, 6.5, 1.9, 6.0, seg=10, rings=4)


@prop("tree-olive", "Olive tree",
      "A gnarled old olive with a silvery crown, in Mediterranean squares and gardens. About 6 m.",
      "trees", 1.2, (2.0, 2.0))
def olive(m):
    m.tube("bark_olive", (0, 0, 0), (0.3, 1.2, 0.1), 0.45, 0.38, seg=7)
    for top in ((-1.4, 2.8, 0.6), (1.5, 3.0, -0.4), (0.2, 3.2, 1.4), (0.5, 2.9, -1.3)):
        m.tube("bark_olive", (0.3, 1.1, 0.1), top, 0.22, 0.12, seg=6)
    r = Rand(61)
    for (x, y, z) in ((-1.8, 4.0, 0.8), (1.9, 4.2, -0.5), (0.2, 4.6, 1.8), (0.7, 4.1, -1.8), (0.0, 5.0, 0.0)):
        m.ellipsoid("leaf_silver", x, y, z, 1.6 * r.range(0.9, 1.1), 1.1, 1.5 * r.range(0.9, 1.1), seg=8, rings=4)


def palm_crown(m, top, fronds, length, mat, droop, seed, width):
    r = Rand(seed)
    for i in range(fronds):
        a = 2 * math.pi * i / fronds + r.range(-0.15, 0.15)
        rise = r.range(-0.2, 0.5)
        tip = (top[0] + math.cos(a) * length, top[1] + rise * length * 0.5, top[2] + math.sin(a) * length)
        blade(m, mat, top, tip, width, droop * r.range(0.8, 1.2))


@prop("tree-date-palm", "Canary date palm",
      "A stout palm with a thick trunk and a great crown of arching fronds, on southern promenades and squares. About 12 m.",
      "trees", 1.5, (2.5, 2.5))
def date_palm(m):
    for k in range(5):  # a trunk of stacked, slightly swelling bands (old leaf bases)
        y0, y1 = k * 2.0, (k + 1) * 2.0
        m.frustum("bark_palm", 0, 0, 0.45 + 0.03 * (k % 2), 0.42 + 0.03 * ((k + 1) % 2), y0, y1, seg=8)
    m.ellipsoid("bark_palm", 0, 10.3, 0, 0.75, 0.6, 0.75, seg=8, rings=4)
    palm_crown(m, (0, 10.6, 0), 18, 4.6, "leaf_palm", 1.6, 71, 0.9)
    palm_crown(m, (0, 11.0, 0), 9, 3.4, "leaf_green", 0.4, 72, 0.7)


@prop("tree-fan-palm", "Fan palm",
      "A tall, slender fan palm with a small round head, lining seafront avenues. About 15 m.",
      "trees", 1.2, (1.5, 1.5))
def fan_palm(m):
    m.frustum("bark_palm", 0, 0, 0.32, 0.22, 0.0, 13.5, seg=7)
    m.ellipsoid("leaf_russet", 0, 12.8, 0, 0.6, 1.2, 0.6, seg=7, rings=4)  # the skirt of dead fronds
    r = Rand(81)
    for i in range(12):
        a = 2 * math.pi * i / 12
        stem_end = (math.cos(a) * 1.4, 14.2 + r.range(-0.2, 0.4), math.sin(a) * 1.4)
        m.beam("bark_palm", (0, 13.6, 0), stem_end, 0.06)
        fan_tip = (math.cos(a) * 2.7, stem_end[1] - 0.1, math.sin(a) * 2.7)
        blade(m, "leaf_palm", stem_end, fan_tip, 1.5, 0.6)


# ---------------------------------------------------------------- play and sport

@prop("playground", "Playground",
      "A fenced children's playground on a safety surface: a two-seat swing, a roundabout, a slide, a climbing frame, a sandpit and benches for the parents. 20 x 15 m.",
      "baby", 0.4)
def playground(m):
    W, D = 20.0, 15.0
    m.box("safety_green", -W / 2, W / 2, 0.0, 0.03, -D / 2, D / 2)
    m.box("safety_red", -9.0, -1.0, 0.03, 0.05, -6.5, -0.5)   # under the swings
    m.box("safety_red", 1.5, 8.5, 0.03, 0.05, -6.5, -0.5)     # under the roundabout and slide
    # Fence: posts every 2 m and two rails, a gate gap on the +z side.
    for x0, z0, x1, z1 in ((-W / 2, -D / 2, W / 2, -D / 2), (-W / 2, -D / 2, -W / 2, D / 2), (W / 2, -D / 2, W / 2, D / 2),
                           (-W / 2, D / 2, -1.0, D / 2), (1.0, D / 2, W / 2, D / 2)):
        n = max(1, int(round(math.hypot(x1 - x0, z1 - z0) / 2.0)))
        for i in range(n + 1):
            x, z = x0 + (x1 - x0) * i / n, z0 + (z1 - z0) * i / n
            m.box("park_iron", x - 0.04, x + 0.04, 0.0, 1.0, z - 0.04, z + 0.04)
        for y in (0.25, 0.95):
            m.beam("park_iron", (x0, y, z0), (x1, y, z1), 0.04)
    # Swing set: A-frames at both ends, a top bar along X at 2.4 m, two swings.
    for x in (-8.5, -1.5):
        for dz in (-1.0, 1.0):
            m.beam("timber", (x, 0.0, -3.5 + dz), (x, 2.4, -3.5), 0.12)
    m.tube("steel", (-8.6, 2.4, -3.5), (-1.4, 2.4, -3.5), 0.06, 0.06, seg=8)
    for x in (-6.5, -3.5):
        s = m.child("swing", (x, 2.4, -3.5))
        for dx in (-0.22, 0.22):
            s.beam("steel", (dx, 0.0, 0.0), (dx, -1.95, 0.0), 0.025)
        s.box("plastic_red", -0.25, 0.25, -2.02, -1.95, -0.12, 0.12)
    # Roundabout: a fixed hub, the turning platform as a child.
    m.frustum("steel", 3.5, -3.5, 0.15, 0.12, 0.0, 0.3, seg=8)
    rb = m.child("spin", (3.5, 0.0, -3.5))
    rb.frustum("plastic_yellow", 0, 0, 1.0, 1.0, 0.28, 0.4, seg=12)
    for i in range(4):
        a = math.pi / 4 + i * math.pi / 2
        x, z = math.cos(a) * 0.75, math.sin(a) * 0.75
        rb.beam("steel", (x, 0.4, z), (x * 0.3, 1.0, z * 0.3), 0.04)
    rb.frustum("steel", 0, 0, 0.3, 0.3, 0.95, 1.02, seg=8)
    # Slide: a ladder up to a platform at 1.5 m, the chute down towards +x.
    m.box("timber", 5.6, 6.8, 1.45, 1.55, -5.5, -4.3)
    for x, z in ((5.6, -5.5), (6.8, -5.5), (5.6, -4.3), (6.8, -4.3)):
        m.box("timber", x - 0.06, x + 0.06, 0.0, 2.4, z - 0.06, z + 0.06)
    m.box("plastic_blue", 5.55, 6.85, 2.3, 2.45, -5.55, -4.25)  # roof
    for y in (0.3, 0.7, 1.1):
        m.box("timber", 5.65, 6.75, y, y + 0.05, -5.75, -5.6)
    pts = [(6.8, 1.5, -5.15), (9.6, 0.25, -5.15), (9.6, 0.25, -4.65), (6.8, 1.5, -4.65),
           (6.8, 1.6, -5.2), (9.6, 0.35, -5.2), (9.6, 0.35, -4.6), (6.8, 1.6, -4.6)]
    m.solid("plastic_yellow", pts, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])
    # Climbing frame: a cube of bars 2 m on a side.
    x0, z0 = 2.0, 2.0
    for x in (x0, x0 + 2.0):
        for z in (z0, z0 + 2.0):
            m.beam("plastic_blue", (x, 0, z), (x, 2.0, z), 0.08)
    for y in (0.7, 1.4, 2.0):
        for (a, b) in (((x0, z0), (x0 + 2, z0)), ((x0, z0 + 2), (x0 + 2, z0 + 2)), ((x0, z0), (x0, z0 + 2)), ((x0 + 2, z0), (x0 + 2, z0 + 2))):
            m.beam("plastic_blue", (a[0], y, a[1]), (b[0], y, b[1]), 0.05)
    # Sandpit with a timber edge.
    m.box("sand", -7.5, -3.5, 0.0, 0.18, 1.5, 5.0)
    for (a0, a1, b0, b1) in ((-7.7, -3.3, 1.3, 1.5), (-7.7, -3.3, 5.0, 5.2), (-7.7, -7.5, 1.3, 5.2), (-3.5, -3.3, 1.3, 5.2)):
        m.box("timber", a0, a1, 0.0, 0.3, b0, b1)
    bench(m, 6.5, 6.6)
    bench(m, -0.2, 6.6)


# Living animations (docs/ASSETS.md, "Animation keys in asset.toml"): the
# fountain's jet runs in opening hours from the nozzle on its upper bowl.
ANIMATION = {
    "fountain": '\n[animation]\nliving = ["water:jet:hours"]\n\n[animation-points]\njet = [0.0, 2.6, 0.0]\n',
    "town-square": '\n[animation]\nliving = ["water:jet:hours"]\n\n[animation-points]\njet = [0.0, 2.6, 0.0]\n',
}


@prop("fountain", "Fountain",
      "A round stone fountain with a tiered centre and a jet of water, the heart of a square or a park. 8 m across.",
      "droplets", 0.8)
def fountain(m):
    # The basin: a stone rim (a ring of blocks, 0.62 m high, 0.35 m thick) round water standing 0.45 m deep.
    m.frustum("stone", 0, 0, 3.75, 3.75, 0.0, 0.05, seg=16)
    m.frustum("water", 0, 0, 3.7, 3.7, 0.05, 0.45, seg=16)
    ring_line(m, "stone", 0, 0, 3.82, 0.36, 0.0, 0.62, seg=16)
    m.frustum("stone", 0, 0, 0.6, 0.45, 0.0, 1.4, seg=8)
    m.frustum("stone", 0, 0, 0.4, 1.4, 1.4, 1.75, seg=12)
    m.frustum("water", 0, 0, 1.3, 1.3, 1.7, 1.72, seg=12)
    m.frustum("stone", 0, 0, 0.3, 0.2, 1.75, 2.4, seg=8)
    m.frustum("stone", 0, 0, 0.18, 0.7, 2.4, 2.6, seg=8)
    m.tube("water_jet", (0, 2.6, 0), (0, 4.4, 0), 0.08, 0.03, seg=6)
    for i in range(8):  # water falling from the upper bowl into the basin
        a = 2 * math.pi * (i + 0.5) / 8
        m.tube("water_jet", (math.cos(a) * 1.35, 1.72, math.sin(a) * 1.35), (math.cos(a) * 1.75, 0.46, math.sin(a) * 1.75), 0.05, 0.08, seg=5)


@prop("bandstand", "Bandstand",
      "An octagonal Victorian-style bandstand on a raised plinth, with slender iron columns, a railing and a pointed roof. 9 m across.",
      "music", 1.0)
def bandstand(m):
    R = 4.5
    m.frustum("stone", 0, 0, R, R, 0.0, 1.0, seg=8)
    m.frustum("timber", 0, 0, R - 0.1, R - 0.1, 1.0, 1.06, seg=8)
    for k in range(3):  # steps on the +z side
        m.box("stone", -1.2, 1.2, 0.0, 1.0 - k * 0.33, R - 0.2, R + 0.35 + k * 0.35)
    cols = []
    for i in range(8):
        a = 2 * math.pi * (i + 0.5) / 8
        x, z = math.cos(a) * (R - 0.35), math.sin(a) * (R - 0.35)
        cols.append((x, z))
        m.tube("park_iron", (x, 1.0, z), (x, 4.0, z), 0.08, 0.07, seg=6)
    for i in range(8):
        (x0, z0), (x1, z1) = cols[i], cols[(i + 1) % 8]
        m.beam("park_iron", (x0, 4.0, z0), (x1, 4.0, z1), 0.12)
        if i != 1:  # the entrance faces +z
            m.beam("park_iron", (x0, 1.9, z0), (x1, 1.9, z1), 0.05)
            for k in range(1, 5):
                t = k / 5
                x, z = x0 + (x1 - x0) * t, z0 + (z1 - z0) * t
                m.beam("park_iron", (x, 1.06, z), (x, 1.9, z), 0.03)
    m.frustum("green_paint", 0, 0, R + 0.6, R + 0.6, 4.0, 4.3, seg=8)
    m.frustum("green_paint", 0, 0, R + 0.5, 0.0, 4.3, 6.8, seg=8)
    m.frustum("gilt", 0, 0, 0.12, 0.0, 6.6, 7.6, seg=6)


def goal(m, x, z, facing, width=7.32, height=2.44, depth=2.0):
    """A goal on the line at x, facing along +x (facing=1) or -x (-1): posts, crossbar and a sloping net frame."""
    for dz in (-width / 2, width / 2):
        m.box("line_white", x - 0.06, x + 0.06, 0.0, height, z + dz - 0.06, z + dz + 0.06)
        m.beam("steel", (x, height, z + dz), (x - facing * depth, 0.0, z + dz), 0.04)
    m.box("line_white", x - 0.06, x + 0.06, height - 0.12, height, z - width / 2, z + width / 2)
    m.beam("steel", (x - facing * depth, 0.02, z - width / 2), (x - facing * depth, 0.02, z + width / 2), 0.04)


@prop("football-pitch", "Football pitch",
      "A full-size grass football pitch, 105 x 68 m within its lines, with goals and a run-off, mown in stripes.",
      "trophy", 0.3)
def football_pitch(m):
    L, W, run = 105.0, 68.0, 3.0
    hl, hw = L / 2, W / 2
    m.box("grass_dark", -hl - run, hl + run, 0.0, 0.02, -hw - run, hw + run)
    for i in range(0, 19, 2):  # mown stripes
        x0 = -hl + i * L / 19
        m.box("grass_light", x0, x0 + L / 19, 0.02, 0.025, -hw, hw)
    y0, y1, w = 0.025, 0.035, 0.12
    rect_line(m, "line_white", -hl, hl, -hw, hw, w, y0, y1)
    strip(m, "line_white", (0, -hw), (0, hw), w, y0, y1)
    ring_line(m, "line_white", 0, 0, 9.15, w, y0, y1)
    m.frustum("line_white", 0, 0, 0.15, 0.15, y0, y1, seg=8)
    for s in (-1, 1):
        x = s * hl
        rect_line(m, "line_white", min(x, x - s * 16.5), max(x, x - s * 16.5), -20.16, 20.16, w, y0, y1)
        rect_line(m, "line_white", min(x, x - s * 5.5), max(x, x - s * 5.5), -9.16, 9.16, w, y0, y1)
        m.frustum("line_white", x - s * 11.0, 0, 0.15, 0.15, y0, y1, seg=8)
        a = math.acos(5.5 / 9.15)  # the arc outside the penalty area
        mid = math.pi if s > 0 else 0.0
        ring_line(m, "line_white", x - s * 11.0, 0, 9.15, w, y0, y1, mid - a, mid + a, 12)
        goal(m, x, 0, s)
        for dz in (-hw, hw):  # corner flags
            m.box("plastic_yellow", x - 0.03, x + 0.03, 0.0, 1.5, dz - 0.03, dz + 0.03)


@prop("five-a-side-pitch", "Five-a-side pitch",
      "A small artificial-turf pitch in a fenced cage, 40 x 20 m, for five-a-side football in a neighbourhood park.",
      "trophy", 0.4)
def five_a_side(m):
    L, W = 40.0, 20.0
    hl, hw = L / 2, W / 2
    m.box("turf", -hl - 1, hl + 1, 0.0, 0.03, -hw - 1, hw + 1)
    y0, y1, w = 0.03, 0.04, 0.08
    rect_line(m, "line_white", -hl + 0.5, hl - 0.5, -hw + 0.5, hw - 0.5, w, y0, y1)
    strip(m, "line_white", (0, -hw + 0.5), (0, hw - 0.5), w, y0, y1)
    ring_line(m, "line_white", 0, 0, 3.0, w, y0, y1, seg=20)
    for s in (-1, 1):
        ring_line(m, "line_white", s * (hl - 0.5), 0, 6.0, w, y0, y1, (math.pi / 2 if s > 0 else -math.pi / 2), (3 * math.pi / 2 if s > 0 else math.pi / 2), 14)
        goal(m, s * (hl - 0.5), 0, s, 3.0, 2.0, 1.0)
    # The cage: posts every 2.5 m, 4 m high behind the goals and 3 m along the sides, rails and mesh bands.
    for x0, z0, x1, z1, h in ((-hl - 1, -hw - 1, hl + 1, -hw - 1, 3.0), (-hl - 1, hw + 1, hl + 1, hw + 1, 3.0),
                              (-hl - 1, -hw - 1, -hl - 1, hw + 1, 4.0), (hl + 1, -hw - 1, hl + 1, hw + 1, 4.0)):
        n = max(1, int(round(math.hypot(x1 - x0, z1 - z0) / 2.5)))
        for i in range(n + 1):
            x, z = x0 + (x1 - x0) * i / n, z0 + (z1 - z0) * i / n
            m.box("fence", x - 0.04, x + 0.04, 0.0, h, z - 0.04, z + 0.04)
        for y in (1.0, 2.0, h):
            m.beam("fence", (x0, y, z0), (x1, y, z1), 0.04)
        m.beam("green_paint", (x0, 0.5, z0), (x1, 0.5, z1), 0.9)  # kick board


@prop("basketball-court", "Basketball court",
      "An outdoor basketball court, 28 x 15 m within its lines, with keys, three-point arcs and two hoops.",
      "target", 0.3)
def basketball_court(m):
    L, W, run = 28.0, 15.0, 2.0
    hl, hw = L / 2, W / 2
    m.box("court_green", -hl - run, hl + run, 0.0, 0.03, -hw - run, hw + run)
    m.box("court_blue", -hl, hl, 0.03, 0.035, -hw, hw)
    y0, y1, w = 0.035, 0.045, 0.05
    rect_line(m, "line_white", -hl, hl, -hw, hw, w, y0, y1)
    strip(m, "line_white", (0, -hw), (0, hw), w, y0, y1)
    ring_line(m, "line_white", 0, 0, 1.8, w, y0, y1, seg=20)
    for s in (-1, 1):
        x = s * hl
        m.box("court_red", min(x, x - s * 5.8), max(x, x - s * 5.8), 0.035, 0.04, -2.45, 2.45)
        rect_line(m, "line_white", min(x, x - s * 5.8), max(x, x - s * 5.8), -2.45, 2.45, w, y0, y1)
        # The free-throw circle's half towards the middle of the court.
        if s < 0:
            ring_line(m, "line_white", x - s * 5.8, 0, 1.8, w, y0, y1, -math.pi / 2, math.pi / 2, 12)
        else:
            ring_line(m, "line_white", x - s * 5.8, 0, 1.8, w, y0, y1, math.pi / 2, 3 * math.pi / 2, 12)
        # Three-point line: 6.75 m from the rim, straight 6.6 m out from the middle near the baseline.
        rim_x = x - s * 1.575
        a = math.asin(6.6 / 6.75)
        mid = math.pi if s > 0 else 0.0
        ring_line(m, "line_white", rim_x, 0, 6.75, w, y0, y1, mid - a, mid + a, 24)
        for dz in (-6.6, 6.6):
            strip(m, "line_white", (x, dz), (rim_x - s * 6.75 * math.cos(a), dz), w, y0, y1)
        # Hoop: a padded pole behind the line, an arm, the backboard 1.2 m in, the rim at 3.05 m.
        px = x + s * 1.0
        m.box("park_iron", px - 0.1, px + 0.1, 0.0, 3.4, -0.1, 0.1)
        m.box("park_iron", min(px, x - s * 1.2), max(px, x - s * 1.2), 3.25, 3.4, -0.08, 0.08)
        bx = x - s * 1.2
        m.box("line_white", bx - 0.03, bx + 0.03, 2.9, 3.95, -0.9, 0.9)
        m.box("plastic_red", bx - s * 0.04 - 0.01, bx - s * 0.04 + 0.01, 3.05, 3.5, -0.3, 0.3)
        ring_line(m, "plastic_orange", rim_x, 0, 0.23, 0.03, 3.03, 3.06, seg=12)


@prop("tennis-court", "Tennis court",
      "A hard tennis court, 23.77 x 10.97 m within its doubles lines, with its run-off, net and a 3 m wire fence.",
      "target", 0.3)
def tennis_court(m):
    L, W = 23.77, 10.97
    hl, hw = L / 2, W / 2
    OL, OW = 36.57 / 2, 18.29 / 2
    m.box("court_green", -OL, OL, 0.0, 0.03, -OW, OW)
    m.box("court_blue", -hl, hl, 0.03, 0.035, -hw, hw)
    y0, y1, w = 0.035, 0.045, 0.05
    rect_line(m, "line_white", -hl, hl, -hw, hw, w, y0, y1)
    sw = 8.23 / 2
    for dz in (-sw, sw):
        strip(m, "line_white", (-hl, dz), (hl, dz), w, y0, y1)
    for x in (-6.40, 6.40):
        strip(m, "line_white", (x, -sw), (x, sw), w, y0, y1)
    strip(m, "line_white", (-6.40, 0), (6.40, 0), w, y0, y1)
    for x in (-hl, hl):
        strip(m, "line_white", (x, -0.05), (x - (0.1 if x > 0 else -0.1), -0.05), w, y0, y1)
    # Net across the middle: posts 0.914 m outside the doubles lines, 1.07 m high, 0.914 m at the centre.
    for dz in (-hw - 0.914, hw + 0.914):
        m.box("park_iron", -0.05, 0.05, 0.0, 1.07, dz - 0.05, dz + 0.05)
    pts = [(-0.01, 0.05, -hw - 0.914), (-0.01, 0.05, hw + 0.914), (-0.01, 1.07, hw + 0.914), (-0.01, 0.914, 0.0), (-0.01, 1.07, -hw - 0.914)]
    m.solid("net", pts + [(p[0] + 0.02, p[1], p[2]) for p in pts], [(0, 1, 2, 3, 4), (5, 6, 7, 8, 9), (0, 1, 6, 5), (1, 2, 7, 6), (2, 3, 8, 7), (3, 4, 9, 8), (4, 0, 5, 9)])
    strip(m, "line_white", (0, -hw - 0.9), (0, 0), 0.03, 0.88, 0.94)
    # Fence: posts every 3 m, 3 m high, three rails.
    for x0, z0, x1, z1 in ((-OL, -OW, OL, -OW), (-OL, OW, OL, OW), (-OL, -OW, -OL, OW), (OL, -OW, OL, OW)):
        n = max(1, int(round(math.hypot(x1 - x0, z1 - z0) / 3.0)))
        for i in range(n + 1):
            x, z = x0 + (x1 - x0) * i / n, z0 + (z1 - z0) * i / n
            m.box("park_iron", x - 0.04, x + 0.04, 0.0, 3.0, z - 0.04, z + 0.04)
        for y in (0.1, 1.5, 3.0):
            m.beam("park_iron", (x0, y, z0), (x1, y, z1), 0.04)


@prop("skate-park", "Skate park",
      "A concrete skate park: two quarter pipes facing each other, a funbox, a pyramid, a ledge and a grind rail. 30 x 20 m.",
      "trophy", 0.5)
def skate_park(m):
    W, D = 30.0, 20.0
    m.box("skate_concrete", -W / 2, W / 2, 0.0, 0.05, -D / 2, D / 2)
    # Quarter pipes along each short end: a curve of 1.8 m radius in eight facets, a deck and a coping.
    R, steps = 1.8, 8
    for s in (-1, 1):
        x_wall = s * (W / 2 - 1.5)
        for k in range(steps):
            a0, a1 = math.pi / 2 * k / steps, math.pi / 2 * (k + 1) / steps
            # A concave arc about a centre R out from the wall and R up: at angle a it is R(1 - sin a) out and R(1 - cos a) up.
            o0, h0 = R - R * math.sin(a0), R - R * math.cos(a0)
            o1, h1 = R - R * math.sin(a1), R - R * math.cos(a1)
            xa, xb = x_wall - s * o0, x_wall - s * o1
            pts = [(xa, 0.05, -7.0), (xb, 0.05, -7.0), (xb, 0.05, 7.0), (xa, 0.05, 7.0),
                   (xa, 0.05 + h0, -7.0), (xb, 0.05 + h1, -7.0), (xb, 0.05 + h1, 7.0), (xa, 0.05 + h0, 7.0)]
            m.solid("skate_concrete", pts, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])
        m.box("skate_concrete", min(x_wall, x_wall + s * 1.5), max(x_wall, x_wall + s * 1.5), 0.05, 0.05 + R, -7.0, 7.0)
        m.box("steel", x_wall - 0.05, x_wall + 0.05, R, R + 0.1, -7.0, 7.0)
        m.beam("steel", (x_wall + s * 1.4, R + 1.0, -7.0), (x_wall + s * 1.4, R + 1.0, 7.0), 0.05)
        for dz in (-7.0, 0.0, 7.0):
            m.beam("steel", (x_wall + s * 1.4, R + 0.05, dz), (x_wall + s * 1.4, R + 1.0, dz), 0.05)
    # Funbox: a flat box 0.6 m high with ramps on both sides.
    m.box("skate_concrete", -2.0, 2.0, 0.05, 0.65, -6.0, -2.0)
    for s in (-1, 1):
        x0 = s * 2.0
        pts = [(x0, 0.05, -6.0), (x0 + s * 2.4, 0.05, -6.0), (x0 + s * 2.4, 0.05, -2.0), (x0, 0.05, -2.0), (x0, 0.65, -6.0), (x0, 0.65, -2.0)]
        m.solid("skate_concrete", pts, [(0, 1, 2, 3), (0, 3, 5, 4), (1, 2, 5, 4), (0, 1, 4), (3, 2, 5)])
    m.box("steel", -2.0, 2.0, 0.65, 0.7, -2.05, -1.95)
    # Pyramid: a truncated pyramid 0.7 m high.
    m.taper("skate_concrete", 5.0, 1.6, 0.05, 0.75, 1.5, 6.5, 3.2, 4.8)
    # Ledge and a grind rail.
    m.box("granite_light", -5.0, 1.0, 0.05, 0.45, 5.0, 5.8)
    m.box("steel", -5.0, 1.0, 0.45, 0.5, 5.0, 5.08)
    m.beam("steel", (3.5, 0.45, -8.0), (9.5, 0.45, -8.0), 0.06)
    for x in (3.8, 6.5, 9.2):
        m.beam("steel", (x, 0.05, -8.0), (x, 0.45, -8.0), 0.06)


@prop("allotments", "Allotments",
      "Six allotment plots of 250 m² each on grass paths, with vegetable beds, sheds, water butts, bean poles, a compost bin and a small greenhouse, behind a hedge.",
      "sprout", 0.4)
def allotments(m):
    P, Q, path = 10.0, 25.0, 1.5
    W, D = 3 * P + 4 * path, 2 * Q + 3 * path
    m.box("grass", -W / 2, W / 2, 0.0, 0.02, -D / 2, D / 2)
    r = Rand(91)
    for row in range(2):
        for col in range(3):
            x0 = -W / 2 + path + col * (P + path)
            z0 = -D / 2 + path + row * (Q + path)
            # Beds across the plot, alternating soil and crops.
            for k in range(9):
                z = z0 + 4.0 + k * 2.2
                m.box("soil", x0 + 0.5, x0 + P - 0.5, 0.0, 0.12, z, z + 1.4)
                if (k + col + row) % 3 != 0:
                    for j in range(4):
                        x = x0 + 1.0 + j * 2.1
                        m.box("crop", x, x + 1.7, 0.12, 0.12 + r.range(0.15, 0.4), z + 0.2, z + 1.2)
            idx = row * 3 + col
            if idx in (0, 2, 4):  # a shed with a pent roof
                m.box("timber", x0 + 0.5, x0 + 2.5, 0.0, 2.1, z0 + 0.5, z0 + 3.0)
                m.taper("green_paint", 2.3, 2.3, 2.1, 2.35, z0 + 0.35, z0 + 3.15, z0 + 0.35, z0 + 3.15, cx=x0 + 1.5)
                m.box("door", x0 + 2.5, x0 + 2.52, 0.0, 1.9, z0 + 1.2, z0 + 2.0)
            if idx == 3:  # a small greenhouse
                m.box("glass", x0 + 0.5, x0 + 3.0, 0.0, 2.0, z0 + 0.5, z0 + 3.0)
                m.gable_roof("glass", x0 + 0.5, x0 + 3.0, z0 + 0.5, z0 + 3.0, 2.0, 0.6, along="z")
            m.frustum("green_paint", x0 + P - 1.2, z0 + 1.2, 0.35, 0.35, 0.0, 0.9, seg=8)  # water butt
            if idx in (1, 5):  # bean poles in a row of wigwams
                for j in range(3):
                    cx, cz = x0 + 4.0 + j * 1.6, z0 + 1.6
                    for i in range(4):
                        a = math.pi / 4 + i * math.pi / 2
                        m.beam("timber", (cx + math.cos(a) * 0.5, 0.0, cz + math.sin(a) * 0.5), (cx, 2.2, cz), 0.03)
                    m.ellipsoid("crop", cx, 1.2, cz, 0.45, 0.9, 0.45, seg=6, rings=4)
            if idx == 4:  # compost bin
                m.box("timber_dark", x0 + P - 2.2, x0 + P - 0.6, 0.0, 1.0, z0 + Q - 2.0, z0 + Q - 0.5)
    # Hedge round the outside with a gap for the gate on +z.
    for x0, z0, x1, z1 in ((-W / 2, -D / 2, W / 2, -D / 2), (-W / 2, -D / 2, -W / 2, D / 2), (W / 2, -D / 2, W / 2, D / 2),
                           (-W / 2, D / 2, -1.5, D / 2), (1.5, D / 2, W / 2, D / 2)):
        strip(m, "leaf_dark", (x0, z0), (x1, z1), 0.8, 0.0, 1.6)
    m.box("park_iron", -1.5, 1.5, 0.0, 1.2, D / 2 - 0.03, D / 2 + 0.03)


# ---------------------------------------------------------------- squares

@prop("plaza-paving-granite", "Granite paving",
      "A 10 x 10 m piece of square paving in light and dark granite slabs, laid in courses. Lay several to pave a square.",
      "layout-grid", 0.3)
def plaza_granite(m):
    m.box("granite_dark", -5.0, 5.0, 0.0, 0.06, -5.0, 5.0)
    for row in range(10):
        z = -5.0 + row
        off = 0.0 if row % 2 == 0 else 1.0
        x = -5.0 - off
        k = 0
        while x < 5.0:
            x0, x1 = max(-5.0, x), min(5.0, x + 2.0)
            mat = "granite_light" if (k + row) % 3 else "stone"
            m.box(mat, x0 + 0.01, x1 - 0.01, 0.06, 0.08, z + 0.01, z + 0.99)
            x += 2.0
            k += 1


@prop("plaza-paving-wave", "Wave pavement",
      "A 10 x 10 m piece of hand-laid stone pavement, white limestone with black basalt waves, in the manner of Portuguese squares and promenades.",
      "layout-grid", 0.3)
def plaza_wave(m):
    m.box("limestone", -5.0, 5.0, 0.0, 0.06, -5.0, 5.0)
    # Two black waves crossing the piece along X; they meet the next piece's waves at the edges.
    for zc in (-2.5, 2.5):
        n = 40
        for i in range(n):
            x0, x1 = -5.0 + 10.0 * i / n, -5.0 + 10.0 * (i + 1) / n
            z0 = zc + 1.1 * math.sin(2 * math.pi * x0 / 10.0)
            z1 = zc + 1.1 * math.sin(2 * math.pi * x1 / 10.0)
            pts = []
            for y in (0.06, 0.07):  # cut square across X, so the waves stop exactly at the tile's edges
                pts += [(x0, y, z0 - 0.5), (x1, y, z1 - 0.5), (x1, y, z1 + 0.5), (x0, y, z0 + 0.5)]
            m.solid("basalt", pts, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])


@prop("plaza-steps", "Plaza steps",
      "A 10 m flight of three granite steps between two levels of a square, 0.45 m in all.",
      "layout-grid", 0.4)
def plaza_steps(m):
    for k in range(3):
        m.box("granite_light", -5.0, 5.0, 0.0, 0.15 * (k + 1), -0.6 + 0.4 * k, 1.0)
        m.box("granite_dark", -5.0, 5.0, 0.15 * (k + 1) - 0.02, 0.15 * (k + 1), -0.6 + 0.4 * k, -0.6 + 0.4 * k + 0.05)


@prop("plaza-planter-bench", "Planter bench",
      "A square concrete planter with a young lime tree, timber seats along two sides. 3 x 3 m.",
      "leaf", 0.6, (3.0, 3.0))
def planter_bench(m):
    m.box("concrete_light", -1.5, 1.5, 0.0, 0.45, -1.5, 1.5)
    m.box("soil", -1.3, 1.3, 0.45, 0.47, -1.3, 1.3)
    m.box("timber", -1.6, 1.6, 0.45, 0.5, 1.1, 1.7)
    m.box("timber", 1.1, 1.7, 0.45, 0.5, -1.6, 1.6)
    m.frustum("bark_grey", 0, 0, 0.12, 0.08, 0.47, 3.2, seg=6)
    m.ellipsoid("leaf_lime", 0, 4.4, 0, 1.6, 2.0, 1.6, seg=8, rings=5)
    m.ellipsoid("leaf_green", 0.5, 3.7, 0.3, 1.0, 1.1, 1.0)


# ---------------------------------------------------------------- edges and furniture

@prop("park-railing", "Park railing",
      "A 10 m length of park railing: iron bars with spear tops on a stone plinth, between posts with ball finials. 1.8 m high.",
      "fence", 0.6)
def park_railing(m):
    m.box("stone", -5.0, 5.0, 0.0, 0.3, -0.2, 0.2)
    for x in (-5.0, -2.5, 0.0, 2.5, 5.0):
        x = max(-4.9, min(4.9, x))
        m.box("park_iron", x - 0.08, x + 0.08, 0.3, 1.9, -0.08, 0.08)
        m.ellipsoid("park_iron", x, 1.98, 0, 0.09, 0.09, 0.09, seg=6, rings=4)
    for y in (0.4, 1.6):
        m.box("park_iron", -5.0, 5.0, y, y + 0.04, -0.02, 0.02)
    n = 80
    for i in range(n):
        x = -4.9 + 9.8 * (i + 0.5) / n
        m.box("park_iron", x - 0.012, x + 0.012, 0.3, 1.72, -0.012, 0.012)
        m.frustum("park_iron", x, 0, 0.03, 0.0, 1.72, 1.82, seg=4)


@prop("park-gate", "Park gates",
      "A pair of iron park gates between stone piers, 4 m wide, open in the day and locked at night.",
      "fence", 1.0, (5.6, 0.8))
def park_gate(m):
    for x in (-2.35, 2.35):
        m.box("stone", x - 0.35, x + 0.35, 0.0, 2.6, -0.35, 0.35)
        m.box("stone", x - 0.42, x + 0.42, 2.6, 2.75, -0.42, 0.42)
        m.ellipsoid("stone", x, 2.95, 0, 0.22, 0.22, 0.22, seg=8, rings=4)
    for name, hinge, sign in (("gate-left", -2.0, 1), ("gate-right", 2.0, -1)):
        g = m.child(name, (hinge, 0.0, 0.0))
        w = 2.0 * sign  # the leaf runs from the hinge towards the middle
        lo, hi = (0.0, w) if sign > 0 else (w, 0.0)
        for y in (0.15, 1.0, 2.0):
            g.box("park_iron", lo, hi, y, y + 0.05, -0.025, 0.025)
        for k in range(15):
            x = w * (k + 0.5) / 15
            g.box("park_iron", x - 0.012, x + 0.012, 0.1, 2.15 + 0.15 * math.sin(math.pi * (k + 0.5) / 15), -0.012, 0.012)
        g.box("park_iron", -0.04, 0.04, 0.05, 2.25, -0.04, 0.04)  # the hinge stile
        g.box("gilt", w - sign * 0.3 - 0.06, w - sign * 0.3 + 0.06, 1.0, 1.2, -0.04, 0.04)


@prop("picnic-table", "Picnic table",
      "A timber picnic table with its benches joined on, for six.",
      "utensils", 0.3)
def picnic_table(m):
    m.box("timber", -0.9, 0.9, 0.72, 0.77, -0.38, 0.38)
    for z in (-0.68, 0.68):
        m.box("timber", -0.9, 0.9, 0.42, 0.46, z - 0.14, z + 0.14)
    for x in (-0.7, 0.7):
        for s in (-1, 1):
            m.beam("timber_dark", (x, 0.0, s * 0.72), (x, 0.74, s * 0.1), 0.07)
        m.box("timber_dark", x - 0.04, x + 0.04, 0.36, 0.42, -0.8, 0.8)


def pond_dressing(m, r, points):
    """Reeds and lily pads at the given (x, z, kind) points."""
    for x, z, kind in points:
        if kind == "reed":
            for k in range(5):
                a = 2 * math.pi * k / 5 + r.range(0, 1)
                d = r.range(0.0, 0.35)
                m.beam("reed", (x + math.cos(a) * d, 0.0, z + math.sin(a) * d),
                       (x + math.cos(a) * (d + 0.2), r.range(1.0, 1.7), z + math.sin(a) * (d + 0.2)), 0.04)
        else:
            m.frustum("lily", x, z, 0.35, 0.35, 0.09, 0.1, seg=7)


@prop("pond", "Park pond",
      "An oval park pond 18 x 12 m with a stone edge, reeds at one end and water lilies.",
      "waves", 1.2)
def pond(m):
    RX, RZ = 9.0, 6.0
    seg = 28
    m.frustum("water_dark", 0, 0, RX - 0.5, RX - 0.5, 0.0, 0.08, seg=seg, rz0=RZ - 0.5, rz1=RZ - 0.5)
    for i in range(seg):  # stone edge blocks round the rim
        a0, a1 = 2 * math.pi * i / seg, 2 * math.pi * (i + 1) / seg
        rx, rz = RX - 0.32, RZ - 0.32  # the blocks' outer edge on the 18 x 12 m oval
        strip(m, "stone", (rx * math.cos(a0), rz * math.sin(a0)), (rx * math.cos(a1), rz * math.sin(a1)), 0.6, 0.0, 0.2)
    r = Rand(101)
    pts = [(-6.5 + r.range(-0.5, 0.5), -2.0 + i * 1.0, "reed") for i in range(5)] + \
          [(-5.0, 3.0, "reed"), (-4.2, -4.0, "reed")] + \
          [(r.range(-3.0, 5.5), r.range(-3.5, 3.5), "lily") for i in range(9)]
    pond_dressing(m, r, pts)


@prop("pond-edge", "Pond edge",
      "A 6 m straight stretch of pond or canal edge: a stone kerb, a strip of water and a clump of reeds. Lay several to edge a larger water.",
      "waves", 0.8)
def pond_edge(m):
    m.box("water_dark", -3.0, 3.0, 0.0, 0.08, -1.2, 1.5)
    m.box("stone", -3.0, 3.0, 0.0, 0.25, -1.5, -1.0)
    r = Rand(111)
    pond_dressing(m, r, [(-2.0, -0.5, "reed"), (-1.2, -0.6, "reed"), (1.9, -0.5, "reed"), (0.4, 0.6, "lily"), (1.4, 1.0, "lily")])


# ---------------------------------------------------------------- whole parks and squares
#
# Ready-made parks and a square, each one piece: the public service types of
# services/parks.lua (issue #294, docs/design/SERVICES.md) place these. Their
# trees are simple park trees drawn into the model (not separate tree props),
# so they count as the park's green space through the service, not as tree
# cover.

def park_tree(m, x, z, height, crown, mat="leaf_green"):
    """A simple park tree: a trunk and one oval crown, `height` tall and `crown` m across."""
    m.tube("bark_grey", (x, 0.0, z), (x, height * 0.5, z), 0.22, 0.16, seg=6)
    m.ellipsoid(mat, x, height * 0.62, z, crown / 2, height * 0.38, crown / 2, seg=8, rings=4)


def lawn(m, mat, w, d):
    m.box(mat, -w / 2, w / 2, 0.0, 0.04, -d / 2, d / 2)


@prop("pocket-park", "Small park",
      "A small neighbourhood park, 30 x 30 m: a lawn crossed by two gravel paths, a round flower bed where they meet, four shade trees and benches.",
      "leaf", 0.3)
def pocket_park(m):
    S = 30.0
    lawn(m, "grass_light", S, S)
    strip(m, "gravel", (-S / 2, 0.0), (S / 2, 0.0), 2.4, 0.04, 0.06)
    strip(m, "gravel", (0.0, -S / 2), (0.0, S / 2), 2.4, 0.04, 0.06)
    m.frustum("gravel", 0, 0, 3.6, 3.6, 0.04, 0.06, seg=16)
    m.frustum("soil", 0, 0, 2.4, 2.4, 0.06, 0.2, seg=16)
    r = Rand(301)
    for i in range(10):  # flowers in the bed
        a = 2 * math.pi * i / 10
        m.ellipsoid("blossom_pink" if i % 2 else "leaf_red", math.cos(a) * 1.6, 0.3, math.sin(a) * 1.6, 0.35, 0.18, 0.35, seg=6, rings=3)
    for sx in (-1, 1):
        for sz in (-1, 1):
            park_tree(m, sx * 8.0 + r.range(-1.0, 1.0), sz * 8.0 + r.range(-1.0, 1.0), r.range(9.0, 11.0), r.range(6.5, 8.0))
    bench(m, -5.0, 2.2)
    bench(m, 5.0, 2.2)
    bench(m, 2.2, -5.0, yaw_z=True)
    bench(m, -2.2, 5.0, yaw_z=True)


@prop("town-square", "Town square",
      "A paved town square, 40 x 30 m: granite slabs, a stone fountain in the middle, trees in stone planters at the corners and benches round it.",
      "layout-grid", 0.8)
def town_square(m):
    W, D = 40.0, 30.0
    m.box("granite_dark", -W / 2, W / 2, 0.0, 0.06, -D / 2, D / 2)
    for row in range(int(D / 2)):
        z = -D / 2 + row * 2.0
        off = 0.0 if row % 2 == 0 else 1.5
        x = -W / 2 - off
        k = 0
        while x < W / 2:
            x0, x1 = max(-W / 2, x), min(W / 2, x + 3.0)
            mat = "granite_light" if (k + row) % 3 else "stone"
            m.box(mat, x0 + 0.02, x1 - 0.02, 0.06, 0.08, z + 0.02, z + 1.98)
            x += 3.0
            k += 1
    fountain(m)
    for sx in (-1, 1):
        for sz in (-1, 1):
            x, z = sx * 15.0, sz * 10.0
            m.cbox("stone", x, z, 3.0, 3.0, 0.0, 0.6)
            m.cbox("soil", x, z, 2.6, 2.6, 0.6, 0.65)
            park_tree(m, x, z, 8.0, 5.0)
            bench(m, x - sx * 3.5, z, yaw_z=True)
    for x in (-6.0, 6.0):
        bench(m, x, -6.5)
        bench(m, x, 6.5)


@prop("town-park", "Town park",
      "A large town park, 120 x 90 m: open lawns, a gravel walk round it and across, an oval pond with reeds, groves of shade trees and benches along the paths.",
      "leaf", 0.3)
def town_park(m):
    W, D = 120.0, 90.0
    lawn(m, "grass_dark", W, D)
    m.box("grass_light", -W / 2 + 6.0, W / 2 - 6.0, 0.04, 0.05, -D / 2 + 6.0, D / 2 - 6.0)
    # The walk: a loop 8 m inside the edge, and a path across from corner to corner.
    loop = [(-W / 2 + 8, -D / 2 + 8), (W / 2 - 8, -D / 2 + 8), (W / 2 - 8, D / 2 - 8), (-W / 2 + 8, D / 2 - 8)]
    for i in range(4):
        strip(m, "gravel", loop[i], loop[(i + 1) % 4], 3.0, 0.05, 0.07)
    strip(m, "gravel", loop[0], loop[2], 3.0, 0.05, 0.07)
    # The pond, off the diagonal on the -x, +z side.
    px, pz, RX, RZ = -22.0, 18.0, 14.0, 9.0
    m.frustum("stone", px, pz, RX, RX, 0.0, 0.15, seg=28, rz0=RZ, rz1=RZ)
    m.frustum("water_dark", px, pz, RX - 0.6, RX - 0.6, 0.15, 0.18, seg=28, rz0=RZ - 0.6, rz1=RZ - 0.6)
    r = Rand(311)
    pond_dressing(m, r, [(px - 10.0, pz + r.range(-2, 2), "reed") for _ in range(4)] +
                  [(px + r.range(-6, 8), pz + r.range(-5, 5), "lily") for _ in range(10)])
    # Groves: trees on a jittered grid, kept off the paths and the pond.
    trees = 0
    for gx in range(-5, 6):
        for gz in range(-4, 5):
            x, z = gx * 10.0 + r.range(-3, 3), gz * 9.0 + r.range(-3, 3)
            if abs(x) > W / 2 - 4 or abs(z) > D / 2 - 4:
                continue
            if abs(abs(x) - (W / 2 - 8)) < 4 or abs(abs(z) - (D / 2 - 8)) < 4:
                continue  # the loop
            if abs(z - x * (D - 16) / (W - 16)) < 5:
                continue  # the path across
            if ((x - px) / (RX + 4)) ** 2 + ((z - pz) / (RZ + 4)) ** 2 < 1:
                continue
            if r.next() < 0.45:
                continue  # open lawn
            mat = ("leaf_green", "leaf_lime", "leaf_chestnut")[trees % 3]
            park_tree(m, x, z, r.range(10.0, 15.0), r.range(7.0, 10.0), mat)
            trees += 1
    for x in (-36.0, -12.0, 12.0, 36.0):
        bench(m, x, -D / 2 + 10.2)
        bench(m, x, D / 2 - 10.2)


# ---------------------------------------------------------------- writing

def centre(m):
    """Moves the model across the ground so the middle of its bounds is on the origin, children too; returns the shift."""
    lo, hi = m.bounds()
    dx, dz = round((lo[0] + hi[0]) / 2, 4), round((lo[2] + hi[2]) / 2, 4)
    for pos, _, _ in m.parts.values():
        pos[:] = [(round(x - dx, 4), y, round(z - dz, 4)) for x, y, z in pos]
    m.children[:] = [(name, (round(o[0] - dx, 4), o[1], round(o[2] - dz, 4)), c) for name, o, c in m.children]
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
api = "1"
kind = ["assets", "lua"]
category = "props"
# Parks, squares and playgrounds as public services (docs/design/SERVICES.md); written by hand, not by this script.
services = ["services/parks.lua"]
"""


def build_all():
    built = []
    for a in PACK["assets"]:
        m = Mesh()
        a["build"](m)
        centre(m)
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
            f.write(asset_toml(a, lo, hi, SCRIPT) + ANIMATION.get(a["id"], ""))
        if listing:
            moving = ", ".join(sorted({n for n, _, _ in m.children}))
            print(f"{a['id']:26} {hi[0]-lo[0]:6.2f} x {hi[2]-lo[2]:6.2f} x {hi[1]-max(0, lo[1]):5.2f} m  {m.triangles():6d} tris  {moving}")
    write_metas(out)
    print(f"{len(PACK['assets'])} assets written to {os.path.relpath(out, REPO)}")


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--root", default=os.path.join(REPO, "Assets", "StreamingAssets", "Packages"),
                    help="folder the package folder is written into")
    ap.add_argument("--list", action="store_true", help="print each model's size, triangles and moving parts")
    args = ap.parse_args()
    write_pack(os.path.join(args.root, PACK_ID), args.list)


if __name__ == "__main__":
    main()
