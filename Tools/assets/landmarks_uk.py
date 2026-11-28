#!/usr/bin/env python3
"""Generates the base game's landmarks of the United Kingdom.

    python3 Tools/assets/landmarks_uk.py [--list]

core.landmarks-uk: unique landmarks that stand for real structures in the
United Kingdom, each placeable once per map ([landmark] unique) and carrying
its real-world position ([location]), so a map made from that place puts it
where it stands. See docs/ASSETS.md, "Landmarks, real-world location and
broadcasting", and docs/LANDMARKS.md for the backlog (entry 37).

The first is Tower Bridge, London (#40), a combined bascule and suspension
bridge over the Thames by Sir Horace Jones and John Wolfe Barry, opened in
1894. Its figures, from the City of London's Tower Bridge pages, the ICE's
historic engineering record and the usual references (Britannica, Wikipedia):
about 244 m (800 ft) long between its shore abutments; two towers 65 m
(213 ft) high on piers in the river; a central span of 61 m (200 ft) between
the towers, closed by two bascule leaves that rise to about 86 degrees, with
8.6 m (28 ft) of headroom shut and 42.5 m (139 ft) open, under the two
high-level walkways that join the towers' upper storeys 44 m above high
water; side spans of 82.3 m (270 ft) from each tower to its shore abutment,
hung from curved lattice-girder chains; the towers clad in Cornish granite and
Portland stone over a steel frame, Victorian Gothic; the steelwork painted
blue and white since 1977 (the Queen's Silver Jubilee). It carries the A100,
two lanes, 20 mph (32 km/h), and footways on both sides. The 82.3 m side
spans are taken from the towers' centre lines, which puts the towers 18.3 m
along the road (61 + 2 x 18.3 + 2 x 73.2 = 244). High water is taken as
3.3 m above the sea (mean high water springs at Tower Pier is about 3.3 m
above Ordnance Datum), and the model is drawn in heights above the sea
([structure] datum = "sea"), so the game stands it on the map's sea level.

Position: the middle of the opening, where the two bascule ways of the road
meet in OpenStreetMap (ways 153173958 and 97440715, tagged bridge=movable,
bridge:movable=bascule), 51.5055166 N, 0.0753637 W. Axis: 202.8 degrees from
the north bank to the south (clockwise from north), the bearing of the whole
road over the bridge from Tower Hill to Tooley Street (ways 24951423 to
153173959) and of the bascule ways alike, within 0.1 degree of each other and
within 2 degrees of the long axis of the bridge's outline (way 378541210). The
outline is no guide to the length: it takes in the approaches. The issue asks
for the axis to be checked against the pier foundations in the elevation
data, as for Ponte 25 de Abril; that check is still to do (no elevation model
of the Thames bed was at hand), so the axis rests on OpenStreetMap alone.

The bascules are moving parts: two nodes, bascule+z (the north leaf, hinged
at the north tower and reaching south, +Z) and bascule-z (the south one), each
with its origin on its hinge at road level and its counterweighted tail behind
it, driven by "bridge" (how open the movable bridge is, #39), and the asset's
[movable] table makes the game run it as a movable bridge: ships taller than
the headroom ask it to open, the traffic across it waits at barriers. The
model is symmetric about the road's centre line, so it needs no mirroring for
the game's negated X (unlike the Ponte 25 de Abril).

What the sources do not give (the towers' plan, the chains' depth, the lamp
spacing) is drawn in the usual stylised way, true to scale. Original work, MIT
like the rest of the repository; no real drawings were copied. Writes
Assets/StreamingAssets/Packages/core.landmarks-uk/ the same way as
europe_city.py: true 1:1 metric scale, the same bytes on every run.
"""

import argparse
import math
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from lowpoly import Mesh  # noqa: E402
from europe_starter import REPO, num, quote  # noqa: E402
import europe_city  # noqa: E402

CITY_ASSET_TOML = europe_city.asset_toml

PACK_ID = "core.landmarks-uk"
PACK = dict(
    name="United Kingdom landmarks",
    description="Unique landmarks of the United Kingdom at true scale, each placed where it stands when a map is made from its real place.",
    comment="Unique landmarks of the United Kingdom, placed once per map, at their real place on real maps.",
    category='"buildings"',
    assets=[],
)

# Extra tables per asset id: lights, the movable span, animation.
LIGHTS = {}
EXTRA = {}


def coord(v):
    """Degrees to the 7th decimal (about a centimetre), as OSM keeps them."""
    return repr(round(v, 7))


def landmark(id, name, description, real_name, location, structure=None, jobs=0, basement_levels=0, depth_m=8.0):
    def wrap(fn):
        PACK["assets"].append(dict(
            id=id, name=name, description=description, type="landmark", zones=[], storeys=1,
            households=0, jobs=jobs, visitors=0, basement_levels=basement_levels, depth_m=depth_m,
            footing=None, icon="landmark", centred=False, recentre=False, build=fn,
            real_name=real_name, location=location, structure=structure))
        return fn
    return wrap


# =============================================================================
# Tower Bridge
# =============================================================================

HW = 3.3                    # high water above the sea
CLOSED = 8.6                # headroom under the bascules, shut, above high water
OPEN = 42.5                 # headroom under the walkways, above high water
LEAF_DEPTH = 1.6            # the bascules' depth at the tips
ROAD = HW + CLOSED + LEAF_DEPTH   # the road's surface, 13.5 m above the sea
OPENING = 61.0              # between the towers
TOWER = 18.3                # each tower along the road
HALF = 122.0                # the abutments' outer faces from the middle
DECK_HALF = 9.0             # the deck's half width: two lanes and footways
TOWER_TOP = HW + 65.0       # the pinnacles
LEAF_ANGLE = 86.0

FACE = OPENING / 2          # the towers' inner faces, the bascules' hinges
TOWER_C = FACE + TOWER / 2  # the towers' centre lines
OUTER = FACE + TOWER        # the towers' outer faces
SHORE = HALF - 10.0         # the shore towers' inner faces

STONE = "render_cream"
STEEL = "blue_paint"
WHITE = "paint_white"
ROADWAY = "concrete_dark"


def gothic_tower(m, zc):
    """A main tower on its pier: four corner turrets with pyramid caps, the body
    between them above the road's archway, a steep roof."""
    # The pier: a long block across the river with pointed cutwaters up and down stream.
    pier_half_x, pier_half_z = 27.0, TOWER / 2 + 1.0
    m.box(STONE, -pier_half_x + 6, pier_half_x - 6, -6.0, HW + 1.2, zc - pier_half_z, zc + pier_half_z)
    for side in (-1, 1):
        x0 = side * (pier_half_x - 6)
        tip = side * pier_half_x
        pts = [(x0, -6.0, zc - pier_half_z), (x0, -6.0, zc + pier_half_z), (tip, -6.0, zc),
               (x0, HW + 1.2, zc - pier_half_z), (x0, HW + 1.2, zc + pier_half_z), (tip, HW + 1.2, zc)]
        m.solid(STONE, pts, [(0, 1, 2), (3, 4, 5), (0, 1, 4, 3), (1, 2, 5, 4), (2, 0, 3, 5)])

    base = HW + 1.2
    turret = 6.0
    tx = DECK_HALF + turret / 2 - 1.0           # turrets beside the road
    tz = TOWER / 2 - turret / 2                 # at the tower's corners
    body_top = TOWER_TOP - 14.0
    for sx in (-1, 1):
        for sz in (-1, 1):
            cx, cz = sx * tx, zc + sz * tz
            m.cbox(STONE, cx, cz, turret, turret, base, body_top + 4.0)
            m.frustum(STONE, cx, cz, turret * 0.55, 0.2, body_top + 4.0, TOWER_TOP, seg=4)
            # Slit windows up each turret's river face.
            face = cx + sx * turret / 2
            for k in range(6):
                y = ROAD + 6.0 + k * 6.0
                m.box("window", min(face, face + sx * 0.06), max(face, face + sx * 0.06), y, y + 2.6, cz - 0.5, cz + 0.5)
    # The walls between the turrets on the river sides, down to the pier.
    for sx in (-1, 1):
        x0 = sx * (tx + turret / 2 - 1.5)
        m.box(STONE, min(x0, sx * (tx + turret / 2)), max(x0, sx * (tx + turret / 2)), base, body_top, zc - tz, zc + tz)
    # The body over the archway, and its roof.
    arch_top = ROAD + 7.5
    m.box(STONE, -tx, tx, arch_top, body_top, zc - TOWER / 2 + 0.5, zc + TOWER / 2 - 0.5)
    m.frustum("slate", 0.0, zc, tx * 0.9, 1.0, body_top, body_top + 9.0, seg=4, rz0=(TOWER / 2) * 0.9, rz1=0.8)
    # The archway's pointed head over the road, both faces.
    for sz in (-1, 1):
        z = zc + sz * (TOWER / 2 - 0.3)
        m.solid(STONE, [(-7.5, arch_top, z - 0.3), (7.5, arch_top, z - 0.3), (0.0, arch_top - 3.0, z - 0.3),
                        (-7.5, arch_top, z + 0.3), (7.5, arch_top, z + 0.3), (0.0, arch_top - 3.0, z + 0.3)],
                [(0, 1, 2), (3, 4, 5), (0, 1, 4, 3), (1, 2, 5, 4), (2, 0, 3, 5)])
    # The fixed deck through the tower.
    deck(m, zc - TOWER / 2, zc + TOWER / 2)


def deck(m, z0, z1, girders=True):
    """The road and footways between z0 and z1, on blue girders."""
    m.box(ROADWAY, -DECK_HALF + 2.5, DECK_HALF - 2.5, ROAD - 0.35, ROAD, z0, z1)
    m.box("concrete_light", -DECK_HALF, -DECK_HALF + 2.5, ROAD - 0.35, ROAD + 0.15, z0, z1)
    m.box("concrete_light", DECK_HALF - 2.5, DECK_HALF, ROAD - 0.35, ROAD + 0.15, z0, z1)
    if girders:
        for x in (-DECK_HALF + 0.4, -3.0, 3.0, DECK_HALF - 0.4):
            m.box(STEEL, x - 0.3, x + 0.3, ROAD - LEAF_DEPTH, ROAD - 0.35, z0, z1)


def parapet(m, z0, z1):
    for s in (-1, 1):
        x = s * (DECK_HALF - 0.1)
        m.box(STEEL, x - 0.1, x + 0.1, ROAD + 1.0, ROAD + 1.15, z0, z1)
        n = max(1, int(abs(z1 - z0) / 2.5))
        for k in range(n + 1):
            z = z0 + (z1 - z0) * k / n
            m.box(STEEL, x - 0.08, x + 0.08, ROAD + 0.15, ROAD + 1.0, z - 0.08, z + 0.08)


def lattice_girder(m, a0, a1, b0, b1, panels, chord=0.35, web=0.15, mat=STEEL, web_mat=WHITE):
    """A lattice girder between a bottom chord a0-a1 and a top chord b0-b1 (points), Warren webbing."""
    def lerp(p, q, t):
        return tuple(p[i] + (q[i] - p[i]) * t for i in range(3))
    m.beam(mat, a0, a1, chord)
    m.beam(mat, b0, b1, chord)
    for k in range(panels):
        t0, t1 = k / panels, (k + 1) / panels
        lo0, lo1, hi0, hi1 = lerp(a0, a1, t0), lerp(a0, a1, t1), lerp(b0, b1, t0), lerp(b0, b1, t1)
        m.beam(web_mat, lo0, hi1 if k % 2 == 0 else hi0, web)
        m.beam(web_mat, lo0 if k % 2 == 0 else lo1, hi1, web)
        m.beam(mat, lo0, hi0, web)


def walkways(m):
    """The two high-level walkways between the towers' upper storeys: lattice girders, floor and roof."""
    under = HW + OPEN
    depth = 3.4
    for s in (-1, 1):
        for x in (s * 5.0, s * 8.0):
            lattice_girder(m, (x, under, -FACE), (x, under, FACE), (x, under + depth, -FACE), (x, under + depth, FACE), 20)
        lo, hi = min(s * 5.0, s * 8.0), max(s * 5.0, s * 8.0)
        m.box(STEEL, lo, hi, under - 0.3, under, -FACE, FACE)
        m.box("glass", lo + 0.2, hi - 0.2, under + depth - 0.05, under + depth + 0.05, -FACE, FACE)
    # The ties across between the walkways at the towers.
    for z in (-FACE + 1.0, FACE - 1.0):
        m.box(STEEL, -8.0, 8.0, under + depth - 0.6, under + depth, z - 0.4, z + 0.4)


def chain_y(u):
    """The side spans' chain, from high on the main tower (u = 0) down to the shore tower (u = 1), sagging."""
    top, low, sag = HW + 40.0, ROAD + 9.0, 7.0
    return top + (low - top) * u - sag * 4 * u * (1 - u)


def side_span(m, s):
    """One side span (s = -1 north, +1 south): its deck, the curved lattice chains, hangers, lamps."""
    z0, z1 = s * OUTER, s * SHORE
    deck(m, min(z0, z1), max(z0, z1))
    parapet(m, min(z0, z1), max(z0, z1))
    n = 16
    for x in (-(DECK_HALF + 0.4), DECK_HALF + 0.4):
        pts = [(x, chain_y(k / n), z0 + (z1 - z0) * k / n) for k in range(n + 1)]
        for k in range(n):
            a, b = pts[k], pts[k + 1]
            lattice_girder(m, (a[0], a[1] - 2.2, a[2]), (b[0], b[1] - 2.2, b[2]), a, b, 1, chord=0.4, web=0.16)
        # Hangers from the chain down to the deck's edge.
        for k in range(1, n):
            p = pts[k]
            if p[1] - 2.2 > ROAD + 1.0:
                m.beam(WHITE, (p[0], p[1] - 2.2, p[2]), (p[0], ROAD, p[2]), 0.12)
    for k in range(5):
        z = z0 + (z1 - z0) * (k + 0.5) / 5
        lamp(m, -(DECK_HALF - 0.4), z)
        lamp(m, DECK_HALF - 0.4, z)


def lamp(m, x, z):
    m.box(STEEL, x - 0.1, x + 0.1, ROAD + 0.15, ROAD + 4.4, z - 0.1, z + 0.1)
    m.box("light_warm", x - 0.25, x + 0.25, ROAD + 4.4, ROAD + 4.9, z - 0.25, z + 0.25)
    LIGHTS.setdefault("tower-bridge", []).append(("warm", round(x, 2) + 0.0, round(ROAD + 4.65, 2), round(z, 2) + 0.0))


def shore_tower(m, s):
    """The small tower on each abutment where the chains come down."""
    z0, z1 = s * SHORE, s * HALF
    zc = (z0 + z1) / 2
    for x in (-(DECK_HALF + 2.0), DECK_HALF + 2.0):
        m.cbox(STONE, x, zc, 4.0, 10.0, -2.0, ROAD + 14.0)
        m.frustum("slate", x, zc, 2.4, 0.2, ROAD + 14.0, ROAD + 19.0, seg=4, rz0=5.5, rz1=0.3)
    deck(m, min(z0, z1), max(z0, z1), girders=False)
    m.box(STONE, -DECK_HALF, DECK_HALF, -2.0, ROAD - 0.35, min(z0, z1), max(z0, z1))
    for x in (-(DECK_HALF - 0.4), DECK_HALF - 0.4):
        lamp(m, x, zc)


def leaf(m, toward):
    """One bascule leaf, drawn about its hinge (the node's origin, on the road at the tower's face),
    reaching `toward` (+1 along +Z, -1 along -Z) to the middle, its counterweighted tail behind it."""
    reach = FACE - 0.05
    z0, z1 = sorted((0.0, toward * reach))
    m.box(ROADWAY, -DECK_HALF + 2.5, DECK_HALF - 2.5, -0.35, 0.0, z0, z1)
    m.box("concrete_light", -DECK_HALF, -DECK_HALF + 2.5, -0.35, 0.15, z0, z1)
    m.box("concrete_light", DECK_HALF - 2.5, DECK_HALF, -0.35, 0.15, z0, z1)
    # Four main girders, deeper at the hinge (2.5 m) than at the tip.
    for x in (-DECK_HALF + 0.4, -3.0, 3.0, DECK_HALF - 0.4):
        hinge, tip = (0.0, toward * reach)
        pts = [(x - 0.3, -0.35, hinge), (x + 0.3, -0.35, hinge), (x + 0.3, -0.35, tip), (x - 0.3, -0.35, tip),
               (x - 0.3, -2.5, hinge), (x + 0.3, -2.5, hinge), (x + 0.3, -LEAF_DEPTH, tip), (x - 0.3, -LEAF_DEPTH, tip)]
        m.solid(STEEL, pts, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])
    # The parapets, rising with it.
    for s in (-1, 1):
        x = s * (DECK_HALF - 0.1)
        m.box(STEEL, x - 0.1, x + 0.1, 1.0, 1.15, z0, z1)
        for k in range(13):
            z = toward * reach * k / 12
            m.box(STEEL, x - 0.08, x + 0.08, 0.15, 1.0, z - 0.08, z + 0.08)
    # The tail and its counterweight, inside the tower's pier chamber.
    t0, t1 = sorted((0.0, -toward * 8.0))
    m.box(STEEL, -DECK_HALF + 0.5, DECK_HALF - 0.5, -2.5, -0.35, t0, t1)
    w0, w1 = sorted((-toward * 5.0, -toward * 8.0))
    m.box("iron", -DECK_HALF + 1.0, DECK_HALF - 1.0, -6.5, -2.5, w0, w1)


@landmark(
    "tower-bridge", "Tower Bridge",
    "London's bascule and suspension bridge over the Thames by the Tower of London, opened in 1894: two Victorian Gothic "
    "towers 65 m high on piers in the river, their stone over a steel frame; between them two bascule leaves that rise "
    "to let ships through, under the high-level walkways 44 m above high water; side spans hung from curved lattice "
    "chains to the shore towers. The steelwork is painted blue and white. It carries two lanes at 20 mph and footways.",
    "Tower Bridge",
    dict(latitude=51.5055166, longitude=-0.0753637, heading_deg=202.8, elevation_m=0.0, osm="way/378541210"),
    structure=dict(road_speed_kmh=32, datum="sea"),
    jobs=40,
)
def tower_bridge(m):
    for s in (-1, 1):
        gothic_tower(m, s * TOWER_C)
        side_span(m, s)
        shore_tower(m, s)
    walkways(m)
    # The two bascules, each a moving part about its hinge (docs/ASSETS.md, "Moving parts"; #39).
    leaf(m.child("bascule+z", (0.0, ROAD, -FACE)), +1)
    leaf(m.child("bascule-z", (0.0, ROAD, FACE)), -1)


EXTRA["tower-bridge"] = "\n".join([
    "[movable]",
    'kind = "bascule"',
    f"span_m = {num(OPENING)}",
    f"width_m = {num(2 * DECK_HALF)}",
    f"closed_clearance_m = {num(CLOSED)}",
    f"open_clearance_m = {num(OPEN)}",
    f"motion = {num(LEAF_ANGLE)}",
    "warning_s = 120",
    "raise_s = 90",
    "lower_s = 90",
    f"centre = [0.0, {num(ROAD)}, 0.0]",
    "",
    "[animation]",
    'parts = ["bascule+z:bridge", "bascule-z:bridge"]',
    'degradation = ["ageing"]',
    "",
    # Its tourism role (#418), beside the road it carries ([structure]): the
    # Tower Bridge Exhibition (the towers, the glass-floored high-level
    # walkways, the Victorian engine rooms), open every day 09:30 to 18:00,
    # about 800,000 visitors a year; a ticket of about 16 euros (GBP 13.40).
    # Its draw is the landmark guess from its size ("auto").
    "[attraction]",
    'kind = "landmark"',
    'points = "auto"',
    "capacity = 3000",
    "open = 9.5",
    "close = 18",
    'days = "daily"',
    "ticket = 16",
    "stay = 90",
    "outdoor = false",
    "",
    # The exhibition's gift shop, in the south tower (#418: a business inside,
    # let by the City of London's Bridge House Estates, a municipal owner).
    "[commerce]",
    'kinds = ["shop"]',
    "floor_area_m2 = [120]",
    'owner = "municipal"',
    "",
])

# What keeps clear of it (#571, [clearance]): the two river towers on their
# piers and the two shore towers are solid; under the deck (its underside at
# the bascules' closed headroom above high water) a quay building may stand
# with the building clearance, and a bridge over it keeps clear of the
# high-level walkways (the deck's depth reaches over them).
UNDERSIDE = HW + CLOSED
EXTRA["tower-bridge"] += "\n".join([
    "[clearance]",
    "solids = [" + ", ".join(
        f"[0.0, {num(s * TOWER_C)}, 21.0, {num(TOWER / 2 + 1.0)}, {num(TOWER_TOP)}]" for s in (-1, 1)) + ", " + ", ".join(
        f"[0.0, {num(s * (SHORE + HALF) / 2)}, {num(DECK_HALF + 4.0)}, {num((HALF - SHORE) / 2)}, {num(ROAD + 14.0)}]" for s in (-1, 1)) + "]",
    f"deck = [[{num(-HALF)}, {num(UNDERSIDE)}], [{num(HALF)}, {num(UNDERSIDE)}]]",
    f"deck_half_width_m = {num(DECK_HALF)}",
    "deck_x = 0.0",
    f"deck_depth_m = {num(HW + OPEN + 4.0 - UNDERSIDE)}",
    "",
])

# What it carries by itself (#591, [deck-*]): the road, a lane each way at 20 mph
# ([structure]) with its footways, from one abutment to the other at the road's level.
# The high-level walkways are reached only by the towers' lifts and stairs (the
# exhibition), so they join no path network and are not declared.
EXTRA["tower-bridge"] += "\n".join([
    "",
    "[deck-road]",
    'network = "road"',
    'preset = "core.local-street"',
    f"line = [[0.0, {num(ROAD)}, {num(-HALF)}], [0.0, {num(ROAD)}, {num(HALF)}]]",
    "",
])


# =============================================================================
# Writing
# =============================================================================

def asset_toml(a, lo, hi):
    text = CITY_ASSET_TOML(a, lo, hi, "Tools/assets/landmarks_uk.py")
    loc = a["location"]
    lines = [
        "[landmark]",
        "unique = true",
        f"real_name = {quote(a['real_name'])}",
        "",
        "[location]",
        f"latitude = {coord(loc['latitude'])}",
        f"longitude = {coord(loc['longitude'])}",
    ]
    if "heading_deg" in loc:
        lines.append(f"heading_deg = {num(loc['heading_deg'])}")
    if "elevation_m" in loc:
        lines.append(f"elevation_m = {num(loc['elevation_m'])}")
    if "osm" in loc:
        lines.append(f"osm = {quote(loc['osm'])}")
    lines.append("")
    st = a.get("structure")
    if st:
        lines.append("[structure]")
        for key in ("road_speed_kmh", "road_advisory_speed_kmh", "rail_speed_kmh"):
            if key in st:
                lines.append(f"{key} = {st[key]}")
        if "datum" in st:
            lines.append(f"datum = {quote(st['datum'])}")
        lines.append("")
    pts = LIGHTS.get(a["id"])
    if pts:
        lines.append("[lights]")
        for kind in ("warm", "beacon"):
            of = [p for p in pts if p[0] == kind]
            if of:
                lines.append(f"{kind} = [" + ", ".join(f"[{num(x)}, {num(y)}, {num(z)}]" for _, x, y, z in of) + "]")
        lines.append("")
    return text + "\n" + "\n".join(lines) + EXTRA.get(a["id"], "")


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--root", default=os.path.join(REPO, "Assets", "StreamingAssets", "Packages"),
                    help="folder the package folder is written into")
    ap.add_argument("--list", action="store_true", help="print each asset's size and triangles")
    args = ap.parse_args()
    out = os.path.join(args.root, PACK_ID)
    # Lamps are collected while the models are built: start afresh for each run.
    LIGHTS.clear()
    europe_city.asset_toml = lambda a, lo, hi, script: asset_toml(a, lo, hi)
    try:
        europe_city.write_pack(PACK_ID, PACK, out, args.list)
    finally:
        europe_city.asset_toml = CITY_ASSET_TOML
    manifest = os.path.join(out, "manifest.toml")
    with open(manifest, encoding="utf-8") as f:
        text = f.read().replace("europe_city.py", "landmarks_uk.py")
    with open(manifest, "w", encoding="utf-8", newline="\n") as f:
        f.write(text)


if __name__ == "__main__":
    main()
