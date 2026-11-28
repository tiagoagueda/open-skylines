#!/usr/bin/env python3
"""Generates the base game's pack of European street blocks.

    python3 Tools/assets/europe_blocks.py [--list]

core.europe-blocks: buildings that make a street rather than stand alone in
it: corner buildings that front two streets, terrace houses (middle and end
units) whose side walls are party walls, semi-detached pairs, mid-rise
blocks with shops on the ground floor, and the corner and row ends of a
shopping street (the commercial zone). True 1:1 metric scale; the street
side faces +Z, every model is centred on its footprint.

How the game can place them today (Core/Zoning/PackBuildings.cs): one model
per plot, centred across the plot, set back from the street by the zone's
front setback, never wider than the plot less both side setbacks. So:

- Semi-detached houses are whole pairs on one plot (two homes, the shared
  wall in the middle). Halves on two plots would not meet while zones keep a
  side setback on both sides of every plot.
- Corner buildings and terrace end units come in two hands: the second
  street face (or the exposed gable) on the right (+X) or on the left (-X),
  so either corner of a block can take one. Which plot is a corner, and on
  which side, is up to the plot layout.
- Terrace middle units and mid-rise blocks have plain party walls on both
  sides, made to stand wall to wall in zones without a side setback.

Writes Assets/StreamingAssets/Packages/core.europe-blocks/ the same way as
the other generators: sizes measured from the model, the same bytes on every
run. Styles are drawn from across Europe; none copies a real building.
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
from europe_starter import REPO, write_metas, sills, door  # noqa: E402
from europe_city import asset_toml, recentre  # noqa: E402

# Colours this pack adds (only models that use them carry them).
lowpoly.MATERIALS.update({
    "render_blue": (0.62, 0.72, 0.80, 0.0, 0.9),
    "render_yellow": (0.92, 0.80, 0.48, 0.0, 0.9),
    "stone_base": (0.55, 0.53, 0.50, 0.0, 0.95),
    "pub_green": (0.10, 0.24, 0.17, 0.2, 0.6),
    "tile_azulejo": (0.55, 0.68, 0.82, 0.1, 0.4),
    # Shop signs: the game lights materials named fascia_* after dark while shops are open
    # (docs/SKY.md, "Lit windows"). By day they read as the painted boards they replace.
    "fascia_blue": (0.12, 0.30, 0.62, 0.2, 0.5),
    "fascia_green": (0.12, 0.30, 0.20, 0.3, 0.5),
})

PACK_ID = "core.europe-blocks"
PACK = dict(
    name="European street blocks",
    description="Corner buildings that front two streets, terrace houses, semi-detached pairs and mid-rise blocks with shops below, made to stand wall to wall along a street, at true scale.",
    comment="Corner buildings, terraces, semi-detached pairs and mid-rise blocks that make a street.",
    assets=[])
VERSION = "1.0.0"
SCRIPT = "Tools/assets/europe_blocks.py"

FLAT = 85.0          # gross floor area of a flat, as the game counts homes (BuildingGenerator.FlatArea)
SHOP_PER_JOB = 30.0  # floor area per shop job (BuildingGenerator.ShopAreaPerJob)


def block(id, name, description, type, storeys, households, jobs=0, visitors=0, zones=None, basement_levels=1, placement=None):
    """placement: where in a row it goes, left and right as seen from the street (middle,
    end-left, end-right, corner-left, corner-right; docs/ASSETS.md), or None for anywhere."""
    def wrap(fn):
        PACK["assets"].append(dict(
            placement=placement,
            id=id, name=name, description=description, type=type, zones=zones or [], storeys=storeys,
            households=households, jobs=jobs, visitors=visitors, basement_levels=basement_levels,
            depth_m=basement_levels * 3.5 + 1.5, footing=None, centred=False, icon=None, build=fn))
        return fn
    return wrap


def mixed_capacity(w, d, storeys, shop_floors=1):
    """Homes and jobs of a block with shops on its lowest floors and flats above."""
    floor = w * d
    return int((floor * (storeys - shop_floors)) // FLAT), round(floor * shop_floors / SHOP_PER_JOB)


# ---------------------------------------------------------------- shared pieces

def prism(m, mat, points, y0, y1):
    """An upright prism over a convex outline of (x, z) points."""
    n = len(points)
    p = [(x, y0, z) for x, z in points] + [(x, y1, z) for x, z in points]
    faces = [tuple(range(n)), tuple(range(n, 2 * n))] + [(i, (i + 1) % n, n + (i + 1) % n, n + i) for i in range(n)]
    m.solid(mat, p, faces)


def slab(m, mat, a, b, y0, y1, out, proud=0.06, back=0.02):
    """A thin panel on a wall running from a to b ((x, z) points); out is the wall's outward unit normal."""
    ox, oz = out
    pts = []
    for (x, z) in (a, b):
        pts.append((x - ox * back, z - oz * back))
    for (x, z) in (b, a):
        pts.append((x + ox * proud, z + oz * proud))
    prism(m, mat, pts, y0, y1)


def chamfered(hw, hd, c, s):
    """A rectangle with its front corner on side s (+1 right, -1 left) cut off by c metres."""
    if s > 0:
        return [(-hw, -hd), (hw, -hd), (hw, hd - c), (hw - c, hd), (-hw, hd)]
    return [(-hw, -hd), (hw, -hd), (hw, hd), (-hw + c, hd), (-hw, hd - c)]


def shopfront(m, side, hw, hd, a0, a1, height, fascia="trim_white", awning=None):
    m.facade_box("glass", side, hw, hd, a0 + 0.3, a1 - 0.3, 0.3, height - 0.9, 0.06)
    m.facade_box(fascia, side, hw, hd, a0, a1, height - 0.8, height - 0.2, 0.12)
    if awning:
        m.facade_box(awning, side, hw, hd, a0 + 0.2, a1 - 0.2, height - 1.0, height - 0.85, 1.0)


def flat_roof(m, hw, hd, top, outline=None, mat="concrete_dark", parapet=0.8):
    if outline:
        prism(m, mat, [(x * (1 + 0.012), z * (1 + 0.012)) for x, z in outline], top, top + parapet)
    else:
        m.cbox(mat, 0, 0, 2 * hw + 0.2, 2 * hd + 0.2, top, top + parapet)


def half(side, hw, hd):
    """Half the length of a wall: the front and back run along X, the sides along Z."""
    return hw if side in ("front", "back") else hd


def street_side(s):
    return "right" if s > 0 else "left"


def other_side(s):
    return "left" if s > 0 else "right"


# =============================================================================
# Corner buildings: the second street on the right (s = +1) or on the left (s = -1)
# =============================================================================

def corner_block(s):
    """Six storeys over shops, the corner cut off at 45 degrees, as on the
    Ensanche of Barcelona, Lisbon's Avenidas Novas or a Haussmann crossroads."""
    def build(m):
        w, d, c = 18.0, 16.0, 3.5
        hw, hd = w / 2, d / 2
        ground, st, n = 4.2, 3.0, 5
        top = ground + n * st
        outline = chamfered(hw, hd, c, s)
        prism(m, "stone_base", outline, 0.0, ground)
        prism(m, "render_cream", [(x * 0.999, z * 0.999) for x, z in outline], ground, top)
        prism(m, "trim_white", [(x * 1.01, z * 1.01) for x, z in outline], ground - 0.2, ground + 0.1)  # string course
        flat_roof(m, hw, hd, top, outline, mat="trim_white", parapet=0.9)
        m.cbox("concrete_dark", -s * 2.0, -2.0, 5.0, 4.0, top, top + 2.6)  # lift and stair head
        # Two street faces: shops below, windows and balconies above, clear of the cut corner.
        # Along-wall ranges: front a = x; right face a = -z; left face a = z. The cut corner is at z = +hd.
        for side in ("front", street_side(s)):
            L = half(side, hw, hd)
            if side == "front":
                a0, a1 = (-L + 0.8, L - 0.8 - c) if s > 0 else (-L + 0.8 + c, L - 0.8)
            elif side == "right":
                a0, a1 = -L + 0.8 + c, L - 0.8
            else:
                a0, a1 = -L + 0.8, L - 0.8 - c
            shopfront(m, side, hw, hd, a0, a1, ground, awning="awning_green")
            m.windows("window", side, hw, hd, sills(ground, st, n), 1.2, 1.7, 2.7, margin=c + 0.8, frame="trim_white")
            for k in range(1, n):
                y = ground + k * st
                m.facade_box("iron", side, hw, hd, -L + c + 1.0, L - c - 1.0, y + 0.02, y + 0.12, 0.9)  # balcony slab
        # The cut corner: a door below, a stack of windows above.
        a, b = ((s * hw, hd - c), (s * (hw - c), hd))
        out = (s / math.sqrt(2), 1 / math.sqrt(2))
        def at(t):
            return (a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t)
        slab(m, "door", at(0.3), at(0.7), 0.0, 2.6, out, 0.08)
        slab(m, "glass", at(0.1), at(0.9), 2.8, ground - 0.9, out)
        for k in range(n):
            y = ground + k * st + 0.9
            slab(m, "window", at(0.25), at(0.75), y, y + 1.7, out)
        slab(m, "awning_green", at(0.0), at(1.0), ground - 1.0, ground - 0.85, out, proud=1.0)
        # Rear windows into the courtyard; the other side is a party wall.
        m.windows("window", "back", hw, hd, sills(ground, st, n), 1.0, 1.4, 3.2, margin=1.5)
    return build


def corner_shop(s):
    """A brick corner shop with three floors of flats above, its door on the corner."""
    def build(m):
        w, d = 10.0, 12.0
        hw, hd = w / 2, d / 2
        ground, st, n = 3.8, 2.9, 3
        top = ground + n * st
        m.cbox("brick_red", 0, 0, w, d, 0.0, top)
        m.cbox("trim_white", 0, 0, w + 0.24, d + 0.24, top, top + 0.5)
        m.cbox("concrete_dark", 0, 0, w, d, top + 0.5, top + 0.7)
        for side in ("front", street_side(s)):
            L = half(side, hw, hd)
            shopfront(m, side, hw, hd, -L + 0.3, L - 0.3, ground, fascia="fascia_blue", awning="awning_blue")
            m.windows("window", side, hw, hd, sills(ground, st, n), 1.1, 1.6, 2.4, margin=1.2, frame="trim_white")
        # The corner door, at an angle across the corner.
        a, b = (s * (hw - 1.4), hd + 0.01), (s * (hw + 0.01), hd - 1.4)
        slab(m, "door", a, b, 0.0, 2.5, (s / math.sqrt(2), 1 / math.sqrt(2)), 0.1)
        m.box("brick_red", s * 0.5 - 0.5, s * 0.5 + 0.5, top + 0.7, top + 1.8, -1.5, 1.5)  # chimney
        m.windows("window", "back", hw, hd, sills(ground, st, n), 1.0, 1.3, 3.0, margin=1.5)
    return build


def corner_pub(s):
    """A corner pub in dark green with two floors of flats under a slate roof."""
    def build(m):
        w, d = 11.0, 13.0
        hw, hd = w / 2, d / 2
        ground, st = 4.0, 2.9
        top = ground + 2 * st
        m.cbox("pub_green", 0, 0, w, d, 0.0, ground)
        m.cbox("render_cream", 0, 0, w, d, ground, top)
        m.cbox("trim_white", 0, 0, w + 0.2, d + 0.2, top - 0.1, top + 0.25)
        m.gable_roof("slate", -hw - 0.3, hw + 0.3, -hd - 0.3, hd + 0.3, top + 0.25, 3.2, along="x", hip=3.0)
        for side in ("front", street_side(s)):
            L = half(side, hw, hd)
            m.facade_box("glass", side, hw, hd, -L + 0.9, L - 0.9, 0.6, ground - 1.3, 0.06)
            m.facade_box("yellow_paint", side, hw, hd, -L + 0.4, L - 0.4, ground - 0.9, ground - 0.3, 0.14)  # sign board
            m.windows("window", side, hw, hd, sills(ground, st, 2), 1.1, 1.5, 2.6, margin=1.0, frame="trim_white")
        door(m, "front", hw, hd, s * (hw - 1.2), 1.2, 2.4, "door")
        # Hanging sign on its bracket at the corner.
        m.box("iron", s * hw - 0.05, s * hw + 0.05, ground + 0.6, ground + 0.7, hd - 0.05, hd + 1.0)
        m.box("pub_green", s * hw - 0.04, s * hw + 0.04, ground - 0.4, ground + 0.55, hd + 0.2, hd + 0.95)
        for x in (-hw + 1.0, hw - 1.0):
            m.box("brick_red", x - 0.4, x + 0.4, top + 1.6, top + 3.8, -0.8, 0.8)
        m.windows("window", "back", hw, hd, sills(ground, st, 2), 1.0, 1.3, 3.0, margin=1.5)
    return build


for _s, _hand in ((1, "right"), (-1, "left")):
    block(f"corner-block-{_hand}", f"Corner block ({_hand}-hand corner)",
          f"Six storeys of flats over shops, the corner cut off at 45 degrees, as on the city blocks of Barcelona or Lisbon. The second street is on the {_hand}.",
          "residential", storeys=6, households=mixed_capacity(18, 16, 6)[0], jobs=mixed_capacity(18, 16, 6)[1],
          visitors=60, zones=["mixed"], placement=f"corner-{_hand}")(corner_block(_s))
    block(f"corner-shop-{_hand}", f"Corner shop with flats ({_hand}-hand corner)",
          f"A brick corner shop with its door on the corner and three floors of flats above. The second street is on the {_hand}.",
          "residential", storeys=4, households=mixed_capacity(10, 12, 4)[0], jobs=mixed_capacity(10, 12, 4)[1],
          visitors=20, zones=["residential", "mixed"], placement=f"corner-{_hand}")(corner_shop(_s))
    block(f"corner-pub-{_hand}", f"Corner pub ({_hand}-hand corner)",
          f"A pub in dark green on the corner, with flats on the two floors above under a slate roof. The second street is on the {_hand}.",
          "commercial", storeys=3, households=3, jobs=8, visitors=60, zones=["mixed"], placement=f"corner-{_hand}")(corner_pub(_s))


# =============================================================================
# Shopping streets (the commercial zone): a corner and the ends of a row.
# Type commercial with no flats, so they grow only in "commercial": a town
# centre (mixed) lets shops take at most 60 % of a building, and the
# commercial zone lets homes take at most 20 %, so no model can be both.
# =============================================================================

def bays(a0, a1, width=5.0):
    """Splits a run of wall into shop bays about width metres wide."""
    n = max(1, round((a1 - a0) / width))
    step = (a1 - a0) / n
    return [(a0 + i * step, a0 + (i + 1) * step) for i in range(n)]


def gable_wall(m, mat, x, out, hd, y, rise, thick=0.25):
    """A triangle of wall under a pitched roof whose ridge runs along X, on the end at x; out is +1 or -1."""
    xo, xi = x + out * 0.02, x - out * thick
    p = [(xo, y, -hd), (xo, y, hd), (xo, y + rise, 0.0), (xi, y, -hd), (xi, y, hd), (xi, y + rise, 0.0)]
    m.solid(mat, p, [(0, 1, 2), (3, 4, 5), (0, 1, 4, 3), (1, 2, 5, 4), (2, 0, 3, 5)])


def corner_shops(s):
    """Four storeys on a street corner: shops all round the ground floor and
    round the cut corner, offices and stockrooms above, a raised parapet
    over the corner, as at the crossroads of a Victorian or Belle Epoque high street."""
    def build(m):
        w, d, c = 16.0, 15.0, 3.0
        hw, hd = w / 2, d / 2
        ground, st, n = 4.5, 3.4, 3
        top = ground + n * st
        outline = chamfered(hw, hd, c, s)
        prism(m, "render_grey", outline, 0.0, ground)
        prism(m, "brick_yellow", [(x * 0.999, z * 0.999) for x, z in outline], ground, top)
        prism(m, "trim_white", [(x * 1.01, z * 1.01) for x, z in outline], ground - 0.15, ground + 0.15)  # string course
        prism(m, "trim_white", [(x * 1.012, z * 1.012) for x, z in outline], top - 0.3, top)               # cornice
        flat_roof(m, hw, hd, top, outline, mat="concrete_dark", parapet=0.8)
        m.cbox("concrete_dark", -s * 3.0, -3.0, 4.0, 4.0, top, top + 2.6)  # lift and stair head
        # Two street faces, shops in bays all along them; office windows above, clear of the cut corner.
        # Along-wall ranges: front a = x; right face a = -z; left face a = z. The cut corner is at z = +hd.
        for side in ("front", street_side(s)):
            L = half(side, hw, hd)
            if side == "front":
                a0, a1 = (-L + 0.4, L - 0.3 - c) if s > 0 else (-L + 0.3 + c, L - 0.4)
            elif side == "right":
                a0, a1 = -L + 0.3 + c, L - 0.6
            else:
                a0, a1 = -L + 0.6, L - 0.3 - c
            for b0, b1 in bays(a0, a1):
                shopfront(m, side, hw, hd, b0 + 0.1, b1 - 0.1, ground, fascia="paint_navy", awning="awning_red")
            m.windows("window", side, hw, hd, sills(ground, st, n), 1.6, 1.8, 2.6, margin=c + 0.6, frame="trim_white")
        # The cut corner: the corner shop's door under glass, a window on each floor, a raised parapet.
        a, b = ((s * hw, hd - c), (s * (hw - c), hd))
        out = (s / math.sqrt(2), 1 / math.sqrt(2))
        def at(t):
            return (a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t)
        slab(m, "door", at(0.25), at(0.75), 0.0, 2.7, out, 0.08)
        slab(m, "glass", at(0.08), at(0.92), 2.9, ground - 0.9, out)
        slab(m, "paint_navy", at(0.0), at(1.0), ground - 0.8, ground - 0.2, out, proud=0.12)
        for k in range(n):
            y = ground + k * st + 0.9
            slab(m, "window", at(0.2), at(0.8), y, y + 1.8, out)
        slab(m, "trim_white", at(0.0), at(1.0), top, top + 2.2, out, proud=0.1, back=0.3)  # raised corner parapet
        # Deliveries and stockroom windows at the back; the other side is a party wall.
        m.facade_box("paint_grey", "back", hw, hd, -s * 4.5 - 1.6, -s * 4.5 + 1.6, 0.0, 3.2, 0.08)  # loading door
        door(m, "back", hw, hd, s * 3.0, 1.0, 2.3, "door")
        m.windows("window", "back", hw, hd, sills(ground, st, n), 1.0, 1.2, 3.2, margin=1.5)
    return build


def shopfront_end(end):
    """The last unit of a row of shops: a shopfront below, two floors of offices and
    a slate roof above, the open end a windowed gable and the other a party wall."""
    def build(m):
        w, d = 9.0, 14.0
        hw, hd = w / 2, d / 2
        ground, st, n = 4.2, 3.2, 2
        top = ground + n * st
        rise = 3.0
        gable = "right" if end > 0 else "left"
        m.cbox("brick_red", 0, 0, w, d, 0.0, top)
        m.gable_roof("slate", -hw, hw, -hd - 0.3, hd + 0.3, top, rise, along="x")
        gable_wall(m, "brick_red", end * hw, end, hd, top, rise)
        m.cbox("trim_white", 0, hd - 0.05, w + 0.1, 0.3, top - 0.3, top)  # eaves board
        # The street front: the shop on the open side, the door to the offices by the party wall.
        if end > 0:
            shop, stair = (-hw + 2.0, hw - 0.3), -hw + 1.0
        else:
            shop, stair = (-hw + 0.3, hw - 2.0), hw - 1.0
        shopfront(m, "front", hw, hd, shop[0], shop[1], ground, fascia="fascia_green", awning="awning_green")
        door(m, "front", hw, hd, end * (hw - 1.6), 1.2, 2.6, "door")
        door(m, "front", hw, hd, stair, 1.0, 2.5, "timber_dark")
        m.windows("window", "front", hw, hd, sills(ground, st, n), 1.3, 1.7, 2.6, margin=1.0, frame="trim_white")
        # The gable: the shop window turns the corner, office windows above, one in the loft.
        # Along-wall ranges: right face a = -z; left face a = z. The street is at z = +hd.
        g0, g1 = (-hd + 0.3, -hd + 4.0) if end > 0 else (hd - 4.0, hd - 0.3)
        m.facade_box("glass", gable, hw, hd, g0, g1, 0.3, ground - 0.9, 0.06)
        m.facade_box("fascia_green", gable, hw, hd, g0 - 0.1, g1 + 0.1, ground - 0.8, ground - 0.2, 0.12)  # the sign turns the corner
        m.facade_box("stone_base", gable, hw, hd, -hd, hd, 0.0, 0.3, 0.08)  # plinth
        m.windows("window", gable, hw, hd, sills(ground, st, n), 1.1, 1.5, 3.0, margin=1.5, frame="trim_white")
        m.facade_box("window", gable, hw, hd, -0.6, 0.6, top + 0.4, top + 1.5, 0.06)
        # A chimney on the party wall; stockroom windows and a back door to the yard.
        m.box("brick_red", -end * (hw - 0.3) - 0.3, -end * (hw - 0.3) + 0.3, top + 1.2, top + 3.6, -0.6, 0.6)
        door(m, "back", hw, hd, end * 2.0, 1.0, 2.3, "door")
        m.windows("window", "back", hw, hd, sills(ground, st, n), 1.0, 1.3, 2.6, margin=1.2)
    return build


def shop_terrace_end(end):
    """The last house of a terrace with a shop on the ground floor and three
    floors of flats above, its open end a windowed gable, end = -1/+1 the left/right one."""
    def build(m):
        w, d = 6.5, 10.0
        hw, hd = w / 2, d / 2
        ground, st, n = 4.0, 2.9, 3
        top = ground + n * st
        rise = 2.8
        gable = "right" if end > 0 else "left"
        m.cbox("render_cream", 0, 0, w, d, 0.0, ground)
        m.cbox("brick_brown", 0, 0, w * 0.999, d * 0.999, ground, top)
        m.cbox("trim_white", 0, 0, w + 0.1, d + 0.1, ground - 0.15, ground + 0.1)  # string course
        m.gable_roof("slate", -hw, hw, -hd - 0.3, hd + 0.3, top, rise, along="x")
        gable_wall(m, "brick_brown", end * hw, end, hd, top, rise)
        # The street front: the shop on the open side, the door to the flats by the party wall.
        shop, stair = ((-hw + 1.6, hw - 0.3), -hw + 0.8) if end > 0 else ((-hw + 0.3, hw - 1.6), hw - 0.8)
        shopfront(m, "front", hw, hd, shop[0], shop[1], ground, fascia="red_paint", awning="awning_red")
        door(m, "front", hw, hd, end * (hw - 1.3), 1.1, 2.5, "door")
        door(m, "front", hw, hd, stair, 0.9, 2.4, "timber_dark")
        m.windows("window", "front", hw, hd, sills(ground, st, n), 1.1, 1.6, 2.4, margin=0.9, frame="trim_white")
        # The gable: the shop window turns the corner, the flats' windows above, one in the loft.
        # Along-wall ranges: right face a = -z; left face a = z. The street is at z = +hd.
        g0, g1 = (-hd + 0.3, -hd + 3.0) if end > 0 else (hd - 3.0, hd - 0.3)
        m.facade_box("glass", gable, hw, hd, g0, g1, 0.3, ground - 0.9, 0.06)
        m.facade_box("red_paint", gable, hw, hd, g0 - 0.1, g1 + 0.1, ground - 0.8, ground - 0.2, 0.12)
        m.windows("window", gable, hw, hd, sills(ground, st, n), 0.9, 1.3, 3.0, margin=1.8, frame="trim_white")
        m.facade_box("window", gable, hw, hd, -0.5, 0.5, top + 0.4, top + 1.4, 0.06)
        # A chimney stack on the party wall; windows and a yard door at the back.
        m.box("brick_brown", -end * (hw - 0.3) - 0.3, -end * (hw - 0.3) + 0.3, top + 1.2, top + 3.4, -0.6, 0.6)
        door(m, "back", hw, hd, end * 1.5, 1.0, 2.3, "door")
        m.windows("window", "back", hw, hd, sills(ground, st, n), 1.0, 1.3, 2.4, margin=1.0)
    return build


for _s, _hand in ((1, "right"), (-1, "left")):
    # Four storeys with a shop on one: homes take 3/4 of the floor, within both a
    # town centre's 90 % and the residential terraces' 70 % (PackBuildings.TryFit).
    block(f"shop-terrace-end-{_hand}", f"Terrace end with a shop ({_hand} gable)",
          f"The last house of a terrace, a shop on the ground floor and three floors of flats above, windows in its {_hand} gable.",
          "residential", storeys=4, households=mixed_capacity(6.5, 10, 4)[0], jobs=mixed_capacity(6.5, 10, 4)[1],
          visitors=15, zones=["residential", "mixed"], placement=f"end-{_hand}")(shop_terrace_end(_s))
    block(f"corner-shops-{_hand}", f"Corner shops ({_hand}-hand corner)",
          f"Four storeys of offices and stockrooms over shops that turn the corner of two shopping streets, the corner cut off. The second street is on the {_hand}.",
          "commercial", storeys=4, households=0, jobs=30, visitors=90, zones=["commercial"], placement=f"corner-{_hand}")(corner_shops(_s))
    block(f"shopfront-end-{_hand}", f"Shop at the end of a row ({_hand} gable)",
          f"The last shop of a shopping street, with offices on the two floors above and windows in its {_hand} gable.",
          "commercial", storeys=3, households=0, jobs=12, visitors=30, zones=["commercial"], placement=f"end-{_hand}")(shopfront_end(_s))


# =============================================================================
# Terraces: party walls on both sides; end units show one gable
# =============================================================================

def brick_terrace(end=0):
    """A two-storey brick terrace house with a bay window and a slate roof; end = -1/+1 shows the left/right gable."""
    def build(m):
        w, d, st = 6.5 if end else 5.5, 10.0, 2.8
        hw, hd = w / 2, d / 2
        top = 2 * st
        m.cbox("brick_red", 0, 0, w, d, 0.0, top)
        m.gable_roof("slate", -hw, hw, -hd - 0.3, hd + 0.3, top, 3.2, along="x")
        m.box("render_cream", -hw + 0.5, -hw + 2.9, 0.0, st - 0.1, hd, hd + 0.8)  # bay
        m.box("window", -hw + 0.7, -hw + 2.7, 0.8, 2.4, hd + 0.78, hd + 0.84)
        m.box("slate", -hw + 0.4, -hw + 3.0, st - 0.1, st + 0.1, hd - 0.1, hd + 0.9)
        door(m, "front", hw, hd, hw - 1.5, 1.0, 2.3, "blue_paint")
        m.box("window", -hw + 0.9, -hw + 2.5, st + 0.8, st + 2.2, hd - 0.02, hd + 0.06)
        m.box("window", hw - 2.1, hw - 0.9, st + 0.8, st + 2.2, hd - 0.02, hd + 0.06)
        m.windows("window", "back", hw, hd, sills(0, st, 2), 1.1, 1.3, 2.4, margin=1.0)
        # Chimney stacks on the party walls (on the gable of an end unit).
        for x in (-hw + 0.3, hw - 0.3):
            m.box("brick_red", x - 0.3, x + 0.3, top + 1.8, top + 4.0, -0.6, 0.6)
        if end:
            side = "right" if end > 0 else "left"
            m.windows("window", side, hw, hd, [st + 0.9], 0.9, 1.1, 3.0, margin=3.0)
            m.facade_box("brick_brown", side, hw, hd, -hd, hd, 0.0, 0.5, 0.08)  # plinth
    return build


def flemish_terrace(end=0):
    """A narrow three-storey brick house with a stepped gable facing the street, as in Bruges, Ghent and Amsterdam."""
    def build(m):
        w, d, st = 6.5 if end else 6.0, 11.0, 3.0
        hw, hd = w / 2, d / 2
        top = 3 * st
        rise = 4.5
        m.cbox("brick_brown", 0, 0, w, d, 0.0, top)
        m.gable_roof("roof_red", -hw, hw, -hd, hd - 0.4, top, rise, along="z")
        # The stepped gable: a wall a little proud of the roof, in steps.
        steps = 4
        for i in range(steps):
            x = hw - i * hw / steps
            y0, y1 = top + i * rise / steps, top + (i + 1) * rise / steps
            m.box("brick_brown", -x, x, y0, y1, hd - 0.4, hd)
            m.box("trim_white", -x - 0.05, x + 0.05, y1 - 0.12, y1, hd - 0.45, hd + 0.05)
        m.box("window", -0.5, 0.5, top + 1.2, top + 2.4, hd - 0.02, hd + 0.04)  # loft window
        m.windows("window", "front", hw, hd, sills(0, st, 3)[1:], 1.0, 1.8, 2.0, margin=1.0, frame="trim_white")
        m.facade_box("glass", "front", hw, hd, -hw + 0.6, hw - 2.0, 0.6, 2.6, 0.06)
        door(m, "front", hw, hd, hw - 1.2, 1.0, 2.4, "green_paint")
        m.windows("window", "back", hw, hd, sills(0, st, 3), 1.0, 1.5, 2.2, margin=1.0)
        if end:
            side = "right" if end > 0 else "left"
            m.windows("window", side, hw, hd, sills(0, st, 3), 0.8, 1.2, 3.2, margin=2.5)
    return build


def lisbon_terrace(m):
    """A narrow three-storey house in pink render with an azulejo-tiled ground floor, iron balconies and a flat roof, as in old Lisbon and Porto."""
    w, d, st = 5.0, 12.0, 3.1
    hw, hd = w / 2, d / 2
    top = 3 * st
    m.cbox("render_pink", 0, 0, w, d, 0.0, top)
    m.facade_box("tile_azulejo", "front", hw, hd, -hw, hw, 0.0, st - 0.2, 0.03)
    m.cbox("trim_white", 0, 0, w + 0.2, d + 0.2, top, top + 0.6)
    m.cbox("terracotta", 0, -1.5, w, d - 3.0, top + 0.6, top + 0.8)
    door(m, "front", hw, hd, -1.0, 1.1, 2.6, "timber_dark")
    m.box("window", 0.4, 1.6, 0.9, 2.5, hd - 0.02, hd + 0.06)
    for k in (1, 2):
        y = k * st
        for x0, x1 in ((-2.0, -0.7), (0.4, 1.7)):
            m.box("window", x0, x1, y + 0.1, y + 2.3, hd - 0.02, hd + 0.06)
            m.box("trim_white", x0 - 0.1, x1 + 0.1, y + 0.0, y + 0.1, hd, hd + 0.5)       # balcony slab
            m.box("iron", x0 - 0.1, x1 + 0.1, y + 0.9, y + 1.0, hd + 0.4, hd + 0.5)        # rail
    m.windows("window", "back", hw, hd, sills(0, st, 3), 0.9, 1.4, 2.2, margin=0.8)


for _end, _hand in ((1, "right"), (-1, "left")):
    block(f"terrace-brick-end-{_hand}", f"Brick terrace house, end of row ({_hand} gable)",
          f"The last house of a brick terrace, with a bay window, a slate roof and windows in its {_hand} gable.",
          "residential", storeys=2, households=1, zones=["residential", "mixed"], placement=f"end-{_hand}")(brick_terrace(_end))
    block(f"terrace-flemish-end-{_hand}", f"Flemish gabled house, end of row ({_hand} side)",
          f"The last house of a row of narrow brick houses with stepped gables to the street, its {_hand} side windowed.",
          "residential", storeys=3, households=1, zones=["residential", "mixed"], placement=f"end-{_hand}")(flemish_terrace(_end))
block("terrace-brick-middle", "Brick terrace house",
      "A two-storey brick terrace house with a bay window and a slate roof, party walls on both sides, as in British and Irish towns.",
      "residential", storeys=2, households=1, zones=["residential", "mixed"], placement="middle")(brick_terrace(0))
block("terrace-flemish-middle", "Flemish gabled house",
      "A narrow three-storey brick house with a stepped gable to the street, party walls on both sides, as in Bruges, Ghent and Amsterdam.",
      "residential", storeys=3, households=1, zones=["residential", "mixed"], placement="middle")(flemish_terrace(0))
block("terrace-lisbon", "Lisbon tiled house",
      "A narrow three-storey house in pink render with an azulejo-tiled ground floor and iron balconies, party walls on both sides.",
      "residential", storeys=3, households=2, zones=["residential", "mixed"], placement="middle")(lisbon_terrace)


# =============================================================================
# Semi-detached pairs: two homes on one plot, the shared wall in the middle
# =============================================================================

@block("semi-detached-1930s", "1930s semi-detached pair",
       "Two white-rendered houses with bay windows under one hipped tiled roof, the inter-war suburb from London to Brussels.",
       "residential", storeys=2, households=2, zones=["residential"])
def semi_1930s(m):
    w, d, st = 12.0, 8.5, 2.8
    hw, hd = w / 2, d / 2
    top = 2 * st
    m.cbox("brick_red", 0, 0, w, d, 0.0, 0.9)
    m.cbox("whitewash", 0, 0, w, d, 0.9, top)
    m.gable_roof("roof_red", -hw - 0.4, hw + 0.4, -hd - 0.4, hd + 0.4, top, 3.4, along="x", hip=3.2)
    m.box("brick_red", -0.4, 0.4, top + 1.8, top + 4.2, -0.5, 0.5)  # shared chimney on the party wall
    for s in (-1, 1):
        c = s * 2.6
        # A canted bay rising both floors under its own little hip.
        prism(m, "whitewash", [(c - 1.4, hd), (c + 1.4, hd), (c + 1.0, hd + 0.8), (c - 1.0, hd + 0.8)], 0.0, top - 0.2)
        for y in (0.9, st + 0.8):
            m.box("window", c - 0.9, c + 0.9, y, y + 1.4, hd + 0.78, hd + 0.84)
        m.box("roof_red", c - 1.5, c + 1.5, top - 0.2, top, hd - 0.1, hd + 0.95)
        door(m, "front", hw, hd, s * 5.0, 1.0, 2.2, "green_paint")
        m.box("roof_red", s * 5.0 - 0.9, s * 5.0 + 0.9, 2.4, 2.55, hd, hd + 1.0)  # porch hood
        m.windows("window", "left" if s < 0 else "right", hw, hd, [st + 0.9], 0.8, 1.0, 3.0, margin=2.5)
    m.windows("window", "back", hw, hd, sills(0, st, 2), 1.2, 1.3, 3.0, margin=1.0)


@block("semi-detached-mediterranean", "Mediterranean semi-detached pair",
       "Two whitewashed houses with green shutters, first-floor balconies and a low terracotta roof, as along the coasts of Portugal, Spain and Italy.",
       "residential", storeys=2, households=2, zones=["residential"])
def semi_mediterranean(m):
    w, d, st = 12.0, 9.0, 3.0
    hw, hd = w / 2, d / 2
    top = 2 * st
    m.cbox("whitewash", 0, 0, w, d, 0.0, top)
    m.cbox("render_ochre", 0, 0, w + 0.04, d + 0.04, 0.0, 0.5)
    m.gable_roof("terracotta", -hw - 0.5, hw + 0.5, -hd - 0.5, hd + 0.5, top, 1.8, along="x", hip=1.8)
    m.box("whitewash", -0.15, 0.15, 0.0, 1.2, hd, hd + 1.6)  # low garden wall between the two halves
    for s in (-1, 1):
        door(m, "front", hw, hd, s * 1.6, 1.0, 2.3, "timber")
        m.box("window", s * 3.8 - 0.6, s * 3.8 + 0.6, 0.9, 2.3, hd - 0.02, hd + 0.06)
        m.box("shutter_green", s * 3.8 - 1.25, s * 3.8 - 0.65, 0.9, 2.3, hd, hd + 0.08)
        m.box("shutter_green", s * 3.8 + 0.65, s * 3.8 + 1.25, 0.9, 2.3, hd, hd + 0.08)
        m.box("window", s * 3.0 - 0.8, s * 3.0 + 0.8, st + 0.1, st + 2.3, hd - 0.02, hd + 0.06)
        m.box("whitewash", s * 3.0 - 1.4, s * 3.0 + 1.4, st - 0.1, st + 0.1, hd, hd + 1.0)   # balcony
        m.box("iron", s * 3.0 - 1.4, s * 3.0 + 1.4, st + 0.9, st + 1.0, hd + 0.9, hd + 1.0)
        m.box("whitewash", s * 4.6 - 0.4, s * 4.6 + 0.4, top + 0.8, top + 2.4, -0.4, 0.4)  # chimney
    m.windows("window", "back", hw, hd, sills(0, st, 2), 1.0, 1.3, 3.0, margin=1.2, shutters="shutter_green")


# =============================================================================
# Mid-rise blocks: shops below, flats above, party walls both sides
# =============================================================================

def midrise(w, wall, awning, balcony):
    def build(m):
        d = 14.0
        hw, hd = w / 2, d / 2
        ground, st, n = 4.2, 3.0, 4
        top = ground + n * st
        m.cbox("stone_base", 0, 0, w, d, 0.0, ground)
        m.cbox(wall, 0, 0, w, d, ground, top)
        m.cbox("trim_white", 0, 0, w + 0.3, d + 0.3, top - 0.2, top + 0.3)
        m.cbox("concrete_dark", 0, 0, w, d, top + 0.3, top + 1.0)
        m.cbox("concrete_dark", 0, -2.0, 4.0, 4.0, top + 1.0, top + 3.0)  # stair head
        bays = int(w // 6)
        width = w / bays
        for i in range(bays):
            a0 = -hw + i * width
            shopfront(m, "front", hw, hd, a0 + 0.2, a0 + width - 0.2, ground, awning=awning)
        m.windows("window", "front", hw, hd, sills(ground, st, n), 1.3, 1.7, 3.0, margin=1.2, frame="trim_white")
        if balcony:
            for k in range(1, n):
                y = ground + k * st
                m.facade_box("trim_white", "front", hw, hd, -hw + 1.5, hw - 1.5, y - 0.1, y + 0.05, 1.0)
                m.facade_box("iron", "front", hw, hd, -hw + 1.5, hw - 1.5, y + 0.85, y + 0.95, 1.0)
        m.windows("window", "back", hw, hd, sills(ground, st, n), 1.1, 1.4, 3.0, margin=1.2)
    return build


block("midrise-shops-12", "Mid-rise block with shops, 12 m",
      "Four floors of flats over two shops, ochre render and iron balconies, made to stand wall to wall along a high street.",
      "residential", storeys=5, households=mixed_capacity(12, 14, 5)[0], jobs=mixed_capacity(12, 14, 5)[1],
      visitors=40, zones=["mixed", "residential"])(midrise(12.0, "render_ochre", "awning_red", True))
block("midrise-shops-18", "Mid-rise block with shops, 18 m",
      "Four floors of flats over three shops in yellow brick, a plain post-war street block from Copenhagen to Milan.",
      "residential", storeys=5, households=mixed_capacity(18, 14, 5)[0], jobs=mixed_capacity(18, 14, 5)[1],
      visitors=60, zones=["mixed", "residential"])(midrise(18.0, "brick_yellow", "awning_blue", False))


# ---------------------------------------------------------------- writing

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
category = "buildings"
"""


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
    for a in PACK["assets"]:
        m = Mesh()
        a["build"](m)
        recentre(m)
        lo, hi = m.bounds()
        folder = os.path.join(assets_dir, a["id"])
        os.makedirs(folder, exist_ok=True)
        write_glb(m, os.path.join(folder, "model.glb"), a["id"])
        with open(os.path.join(folder, "asset.toml"), "w", encoding="utf-8", newline="\n") as f:
            text = asset_toml(a, lo, hi, SCRIPT)
            if a["placement"]:
                # A top-level key: before the first table.
                cut = text.index("\n[") + 1
                text = text[:cut] + f'placement = "{a["placement"]}"\n' + text[cut:]
            f.write(text)
        if listing:
            print(f"{a['id']:32} {a['type']:12} {hi[0]-lo[0]:5.1f} x {hi[2]-lo[2]:5.1f} x {hi[1]-max(0, lo[1]):5.1f} m  "
                  f"{a['households']:3d} homes {a['jobs']:3d} jobs  {m.triangles():5d} tris  {','.join(a['zones'])}")
    write_metas(out)
    print(f"{len(PACK['assets'])} buildings written to {os.path.relpath(out, REPO)}")


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--root", default=os.path.join(REPO, "Assets", "StreamingAssets", "Packages"),
                    help="folder the package folder is written into")
    ap.add_argument("--list", action="store_true", help="print each building's size, homes, jobs and triangles")
    args = ap.parse_args()
    write_pack(os.path.join(args.root, PACK_ID), args.list)


if __name__ == "__main__":
    main()
