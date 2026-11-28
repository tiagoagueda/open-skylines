#!/usr/bin/env python3
"""Generates the base game's Portuguese landmarks pack.

    python3 Tools/assets/landmarks_portugal.py [--list]

core.landmarks-portugal: unique, hand-made-in-script landmarks that stand for
real structures. Each is placeable once per map ([landmark] unique), carries
its real-world position ([location]) so a map made from that place puts it
where it stands, and, for transmitters, its TV, radio and mobile services
([broadcast]). See docs/ASSETS.md, "Landmarks, real-world location and
broadcasting".

The first two are the big Altice (formerly Portugal Telecom) transmitter
towers, which look alike apart from their height, so one generator draws
both from the measurements of each:

- Monsanto, Lisbon (Centro Emissor de Monsanto, Parque Florestal de
  Monsanto): the 1993 design is 106 m from foundation to top, a concrete
  shaft of about 62 m, a 20 m triangulated steel tower for the VHF
  antennas and a 20 m steel mast carrying a 1.65 m sleeve around the UHF
  antennas; a steel section for the FM antennas was added later between the
  shaft and the VHF tower, bringing it to about 120 m (Consulgeo project
  record; radiomap.eu). Ground about 187 m above sea level. The often quoted
  177 m belongs to the Gaia tower below.
- Monte da Virgem, Vila Nova de Gaia (Porto): 177 m, a 126 m reinforced
  concrete shaft and a 51 m steel mast; viewing room 104 m above the ground;
  built 1993-1995 (ISEP, Open House Porto, Altice Labs). Ground about 208 m.

The third is Lisbon's suspension bridge over the Tagus, the Ponte 25 de
Abril (opened 1966 as Ponte Salazar; David B. Steinman's office designed it,
and the American Bridge Company built it): a 1012.88 m main span and two side
spans of 483.42 m, 2277.64 m between its ends, towers 190.47 m above the
river and 70 m of navigation clearance under a Warren stiffening truss
10.67 m deep and 21 m wide. The motorway (A2, three lanes each way) runs on
the upper deck; in 1999 a second pair of main cables, laid above the first,
was added to carry a double-track electrified railway (Iberian gauge, 25 kV)
on a lower deck inside the truss. Its towers are portal frames of two legs,
braced between horizontal struts. Each side span ends at a red cable bent on
the river's edge (the OSM coastline), from whose saddles the cables drop into
their anchorages: in Lisbon two wedge-shaped blocks behind Pilar 7 (OSM way
485215117, the pier with the visitor centre's lift and viewing platform, where
the deck ends), past Avenida da India; in Almada a block on the cliff whose top
carries the road onto land and into whose river face the railway runs through
the double-track portal of the Pragal tunnel (OSM ways 22282352 and 26739991,
which start where the bridge's rail ways end), 10 m under the road. The deck
is not level: 70 m of clearance under the truss at mid-span puts the road at
81 m there, while the Copernicus GLO-30 clifftop it lands on in Almada is at
68 to 74 m, so the road follows a vertical curve falling to 72 m at each end
(under 2%), which the north viaduct carries on down. The Almada bent stands
20 m short of the side span's end (970 m, not 990 m from mid-span): at 30 m a
cell the elevation data already has the cliff there, 40 m up, and the flat
strip at the water's edge is where the bent can stand clear of it. Both the
bridge and the viaduct are drawn in heights above sea level and say so
([structure] datum = "sea"), so the game stands them on the sea level, not on
the river bed or the hillside under their origins. Position: the middle of the main
span, between the two tower foundations as the Copernicus GLO-30 elevation
model shows them in the river (caisson tops about 2 m above the water,
1015 m apart at its 8 m cells against the real 1012.88 m), bearing 170.2
degrees from the Lisbon tower to the Almada one. The OSM road (way 10073105)
is no guide to the axis: it includes the curving Alcântara viaduct. Outline
OSM way 485215103.

The fourth is that viaduct, the bridge's Lisbon approach, as a landmark of its
own placed with the bridge: its axis midway between the two carriageways of
OSM ways 10073105 and 22286596, about 900 m from Pilar 7 to the hillside,
curving north-east; the motorway on a concrete deck and, since 1999, the
railway beneath it in a red Warren truss between twin concrete columns
(street views from Rua Primeiro de Maio). The road leaves the bridge at its
level and fall and lands at 47.5 m, the GLO-30 level of the motorway for
400 m beyond the viaduct's end. Its piers' spacing is an estimate.

What the sources do not give (shaft diameters, the shape of the equipment
head, the order of the platforms) is drawn in the usual stylised way, true
to scale. Original work, MIT like the rest of the repository; no real
drawings were copied. Writes Assets/StreamingAssets/Packages/<id>/ the same
way as europe_city.py: true 1:1 metric scale, sizes measured from the model,
the same bytes on every run.
"""

import argparse
import bisect
import math
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from lowpoly import Mesh, write_glb  # noqa: E402
from europe_starter import REPO, num, quote, write_metas  # noqa: E402
import europe_city  # noqa: E402

CITY_ASSET_TOML = europe_city.asset_toml

PACK_ID = "core.landmarks-portugal"
VERSION = "1.0.0"
PACK = dict(
    name="Portuguese landmarks",
    description="Unique landmarks of Portugal at true scale, each placed where it stands when a map is made from its real place.",
    comment="Unique landmarks of Portugal, placed once per map, at their real place on real maps.",
    category='"buildings"',
    assets=[],
)


def coord(v):
    """Degrees to the 7th decimal (about a centimetre), as OSM keeps them."""
    return repr(round(v, 7))


def landmark(id, name, description, real_name, location, broadcast=None, storeys=1, jobs=0, visitors=0,
             basement_levels=1, depth_m=None, icon="landmark", structure=None):
    def wrap(fn):
        PACK["assets"].append(dict(
            id=id, name=name, description=description, type="landmark", zones=[], storeys=storeys,
            households=0, jobs=jobs, visitors=visitors, basement_levels=basement_levels,
            depth_m=depth_m if depth_m is not None else basement_levels * 3.5 + 1.5,
            footing=None, icon=icon, centred=False, recentre=False, build=fn,
            real_name=real_name, location=location, broadcast=broadcast, structure=structure))
        return fn
    return wrap


# =============================================================================
# The transmitter tower generator
# =============================================================================

def lattice(m, mat, sides, y0, y1, r0, r1, bays, leg=0.35, brace=0.14, start=0.0):
    """A steel lattice tower from y0 to y1: `sides` legs on a circle of radius
    r0 at the bottom and r1 at the top, with a horizontal ring and one
    diagonal per face in each bay. start turns the first leg (radians)."""
    def corner(i, y):
        t = (y - y0) / (y1 - y0)
        r = r0 + (r1 - r0) * t
        a = start + 2 * math.pi * i / sides
        return (r * math.cos(a), y, r * math.sin(a))

    for i in range(sides):
        m.beam(mat, corner(i, y0), corner(i, y1), leg)
    for b in range(bays + 1):
        y = y0 + (y1 - y0) * b / bays
        for i in range(sides):
            m.beam(mat, corner(i, y), corner(i + 1, y), brace)
    for b in range(bays):
        ya = y0 + (y1 - y0) * b / bays
        yb = y0 + (y1 - y0) * (b + 1) / bays
        for i in range(sides):
            if b % 2 == 0:
                m.beam(mat, corner(i, ya), corner(i + 1, yb), brace)
            else:
                m.beam(mat, corner(i + 1, ya), corner(i, yb), brace)


def panels(m, mat, sides, y0, y1, r, rows, width=0.5, thick=0.25, start=0.0):
    """Antenna panels (FM or VHF dipole panels) on each face of a lattice section."""
    for k in range(rows):
        ya = y0 + (y1 - y0) * (k + 0.15) / rows
        yb = y0 + (y1 - y0) * (k + 0.85) / rows
        for i in range(sides):
            a = start + 2 * math.pi * (i + 0.5) / sides
            # The middle of a face is cos(pi/sides) of the corner radius out.
            d = r * math.cos(math.pi / sides) + thick / 2 + 0.05
            cx, cz = d * math.cos(a), d * math.sin(a)
            tx, tz = -math.sin(a) * width, math.cos(a) * width
            m.solid(mat, [(cx - tx - math.cos(a) * thick / 2, ya, cz - tz - math.sin(a) * thick / 2),
                          (cx + tx - math.cos(a) * thick / 2, ya, cz + tz - math.sin(a) * thick / 2),
                          (cx + tx + math.cos(a) * thick / 2, ya, cz + tz + math.sin(a) * thick / 2),
                          (cx - tx + math.cos(a) * thick / 2, ya, cz - tz + math.sin(a) * thick / 2),
                          (cx - tx - math.cos(a) * thick / 2, yb, cz - tz - math.sin(a) * thick / 2),
                          (cx + tx - math.cos(a) * thick / 2, yb, cz + tz - math.sin(a) * thick / 2),
                          (cx + tx + math.cos(a) * thick / 2, yb, cz + tz + math.sin(a) * thick / 2),
                          (cx - tx + math.cos(a) * thick / 2, yb, cz - tz + math.sin(a) * thick / 2)],
                    [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])


def dishes(m, y, r, count, size, start=0.3):
    """Microwave link dishes (drums with a white radome face) around a radius at height y."""
    for i in range(count):
        a = start + 2 * math.pi * i / count
        ca, sa = math.cos(a), math.sin(a)
        back = (r * ca, y, r * sa)
        face = ((r + size * 0.45) * ca, y, (r + size * 0.45) * sa)
        m.tube("paint_grey", back, face, size / 2 * 0.95, size / 2, seg=12)
        m.tube("trim_white", face, ((r + size * 0.5) * ca, y, (r + size * 0.5) * sa), size / 2, size / 2 * 0.9, seg=12)


def banded(m, y0, y1, r, bands, seg=12):
    """A cylinder in alternate aviation red and white bands, red at both ends."""
    for k in range(bands):
        ya = y0 + (y1 - y0) * k / bands
        yb = y0 + (y1 - y0) * (k + 1) / bands
        m.frustum("red_paint" if k % 2 == 0 else "trim_white", 0, 0, r, r, ya, yb, seg=seg)


def transmitter_tower(m, t):
    """Draws a transmitter tower from a dict of measurements (metres).

    Bottom to top: the transmitter hall around the foot, the concrete shaft
    (tapering), the equipment head (stacked drums with platforms and link
    dishes) at the top of the concrete, the steel sections (FM, VHF), then the
    mast carrying the UHF sleeve, its aviation light and lightning rod."""
    # Transmitter hall: a low two-storey block the shaft rises through.
    hw, hd, hh = t["hall"]
    m.cbox("concrete_light", 0, 0, hw, hd, 0.0, hh)
    m.cbox("concrete", 0, 0, hw + 0.4, hd + 0.4, hh, hh + 0.6)  # parapet
    for side in ("front", "back"):
        m.windows("window", side, hw / 2, hd / 2, [1.0, 1.0 + hh / 2], 2.2, 1.4, 4.0, margin=2.0)
    m.facade_box("door", "front", hw / 2, hd / 2, -1.5, 1.5, 0.0, 2.8, 0.08)
    m.cbox("steel", -hw / 4, -hd / 4, 4.0, 3.0, hh + 0.6, hh + 2.4)  # cooling plant on the roof

    # Concrete shaft.
    shaft_top = t["shaft_top"]
    r0, r1 = t["shaft_r"]
    m.frustum("concrete", 0, 0, r0, r1, 0.0, shaft_top, seg=20)

    # Equipment head: drums (y0, y1, radius) and thin platforms (y, radius).
    for y0, y1, r, mat in t["drums"]:
        m.frustum(mat, 0, 0, r, r, y0, y1, seg=20)
    for y0, y1, r in t.get("glazing", []):  # bands of windows, just proud of their drum
        m.frustum("glass", 0, 0, r, r, y0, y1, seg=20)
    for y, r in t["platforms"]:
        m.frustum("concrete_dark", 0, 0, r, r, y - 0.35, y, seg=20)
        m.frustum("steel", 0, 0, r, r, y, y + 1.1, seg=20)  # railing, drawn solid at this distance
        m.frustum("concrete_dark", 0, 0, r - 0.08, r - 0.08, y, y + 1.0, seg=20)
    for y, r, n, size in t["dishes"]:
        dishes(m, y, r, n, size)

    # Steel sections: (sides, y0, y1, r0, r1, bays, panel rows or 0).
    for sides, y0, y1, ra, rb, bays, rows in t["steel"]:
        lattice(m, "steel", sides, y0, y1, ra, rb, bays)
        if rows:
            panels(m, "paint_grey", sides, y0, y1, min(ra, rb), rows)

    # Mast and UHF sleeve to the top.
    my0, my1, mr = t["mast"]
    m.frustum("steel", 0, 0, mr, mr, my0, my1, seg=12)
    uy0, uy1, ur = t["uhf"]
    banded(m, uy0, uy1, ur, t["bands"])
    top = t["height"]
    m.frustum("red_paint", 0, 0, 0.35, 0.35, uy1, top - 1.2, seg=8)  # aviation light housing
    m.frustum("steel", 0, 0, 0.05, 0.0, top - 1.2, top, seg=6)  # lightning rod


# Ranges are game-design values for open ground, cut to the radio horizon by
# the game (BroadcastSpec.EffectiveRangeKm). Channel counts: Portugal's free
# DTT is one national multiplex; the big FM stations of each city; the three
# mobile operators share the main towers.
MONSANTO = dict(
    height=120.0, hall=(36.0, 20.0, 8.0),
    shaft_top=62.0, shaft_r=(4.2, 3.0),
    drums=[(50.0, 58.0, 5.6, "concrete_light"), (58.0, 62.0, 4.6, "concrete")],
    glazing=[(52.0, 56.5, 5.65)],
    platforms=[(50.0, 7.0), (58.0, 6.0), (62.0, 5.0)],
    dishes=[(46.0, 3.0, 4, 2.4), (60.0, 4.6, 3, 1.8)],
    steel=[(4, 62.0, 76.0, 2.4, 2.1, 4, 3),   # FM section, added later (14 m)
           (3, 76.0, 96.0, 2.2, 1.3, 6, 4)],  # VHF tower (20 m)
    mast=(96.0, 100.0, 0.5),
    uhf=(100.0, 117.0, 0.825),                # 1.65 m sleeve round the UHF antennas
    bands=5,
)

MONTE_DA_VIRGEM = dict(
    height=177.0, hall=(44.0, 24.0, 9.0),
    shaft_top=126.0, shaft_r=(6.5, 4.0),
    drums=[(96.0, 101.0, 9.0, "concrete"), (101.0, 108.0, 10.5, "concrete_light"),
           (108.0, 112.0, 9.0, "concrete"), (116.0, 126.0, 6.0, "concrete_light")],
    glazing=[(102.5, 106.5, 10.55)],          # the viewing room, 104 m up
    platforms=[(101.0, 12.0), (112.0, 10.0), (116.0, 7.5), (126.0, 6.0)],
    dishes=[(90.0, 4.6, 5, 3.0), (120.0, 6.0, 4, 2.4)],
    steel=[(3, 126.0, 150.0, 2.6, 1.6, 7, 5)],
    mast=(150.0, 152.0, 0.6),
    uhf=(152.0, 174.0, 0.9),
    bands=7,
)


@landmark("monsanto-telecom-tower", "Monsanto telecommunications tower",
          "The transmitter tower in Lisbon's Monsanto forest park: a concrete shaft with its equipment head, then steel sections for the FM and VHF antennas and the UHF sleeve on top. It broadcasts digital TV and radio to Greater Lisbon and carries mobile and microwave links.",
          "Torre de Telecomunicações de Monsanto",
          dict(latitude=38.7272065, longitude=-9.1890835, elevation_m=187.0, osm="node/1165292664"),
          broadcast=dict(antenna_height_m=116.0, tv_range_km=60.0, tv_channels=1,
                         radio_range_km=70.0, radio_stations=10, mobile_range_km=6.0, mobile_operators=3),
          storeys=2, jobs=25, basement_levels=1, depth_m=8.0)
def monsanto(m):
    transmitter_tower(m, MONSANTO)


@landmark("monte-da-virgem-telecom-tower", "Monte da Virgem telecommunications tower",
          "The tallest structure in Portugal, on the Monte da Virgem hill in Gaia, across the Douro from Porto: a 126 m concrete shaft with a viewing room 104 m up, and a 51 m steel mast. It broadcasts digital TV and radio to the north of Portugal and carries mobile and microwave links.",
          "Torre de Telecomunicações do Monte da Virgem",
          dict(latitude=41.11326, longitude=-8.59838, elevation_m=208.0, osm="way/522174962"),
          broadcast=dict(antenna_height_m=172.0, tv_range_km=80.0, tv_channels=1,
                         radio_range_km=90.0, radio_stations=10, mobile_range_km=6.0, mobile_operators=3),
          storeys=2, jobs=20, visitors=40, basement_levels=2, depth_m=12.0)
def monte_da_virgem(m):
    transmitter_tower(m, MONTE_DA_VIRGEM)


# =============================================================================
# Ponte 25 de Abril
# =============================================================================

def prism(m, mat, p0, p1, w0, d0, w1, d1):
    """A tapered vertical box from p0 (centre of the base) to p1 (centre of the
    top), w across x and d along z at each end: a tower leg that leans."""
    (x0, y0, z0), (x1, y1, z1) = p0, p1
    pts = [(x0 - w0 / 2, y0, z0 - d0 / 2), (x0 + w0 / 2, y0, z0 - d0 / 2), (x0 + w0 / 2, y0, z0 + d0 / 2), (x0 - w0 / 2, y0, z0 + d0 / 2),
           (x1 - w1 / 2, y1, z1 - d1 / 2), (x1 + w1 / 2, y1, z1 - d1 / 2), (x1 + w1 / 2, y1, z1 + d1 / 2), (x1 - w1 / 2, y1, z1 + d1 / 2)]
    m.solid(mat, pts, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])


BRIDGE = dict(
    main=1012.88, side=483.42, total=2277.64,
    tower_top=190.47, clearance=70.0, truss_depth=10.67,
    end_road=72.0,          # road level at the Almada end, where it meets the clifftop (GLO-30: 68 to 74 m)
    truss_x=11.0,           # the two stiffening trusses, 22 m apart (21 m deck plus chords)
    cable_x=12.2,           # main cables over the tower legs
    saddle=189.0,           # cable at the top of each tower
    sag_low=84.5,           # the cable's lowest point, mid-span, just above the road
    side_sag=9.0,           # side-span cables between tower and cable bent
    bent_north=-990.0,      # the red cable bent ending the Lisbon side span, on the quay's edge (OSM coastline)
    bent_south=970.0,       # the Almada one: the side span ends at 990, but there the 30 m elevation data
                            # already has the cliff, 40 m up; this is the flat strip at the water's edge
    bent_rise=8.2,          # the cables over the bents, this far above the road
    north_end=-1198.0,      # the deck's north end, over Pilar 7 (OSM way 485215117), where the viaduct starts
    pier_6=-1075.0,         # the concrete pier on the Lisbon quay, between the bent and Pilar 7
    north_anchor=(29.5, 35.5, -1222.0),   # where the cables go into the Lisbon anchorage blocks
    south_face=1060.0,      # the river face of the Almada anchorage: the truss ends there, the railway goes in
    south_anchor_x=19.0,    # where the cables go into that face, 6 m under the road
    south_end=1138.82,      # the deck's south end, on the anchorage at the top of the cliff
    gantries=(-869.0, -218.0, 170.0, 446.0, 775.0, 1130.0),   # lane-control gantries (OSM man_made=gantry)
    panel=12.66,            # truss panels and hanger spacing
)


def road_y(z):
    """The road's level at z: a vertical curve, highest at mid-span (70 m of clearance
    under the truss) and falling to the clifftop's level at the Almada end, the same
    the other way; about 2% at the ends, which the north viaduct carries on down."""
    b = BRIDGE
    mid = b["clearance"] + b["truss_depth"] + 0.6
    return mid - (mid - b["end_road"]) * (z / b["south_end"]) ** 2


def road_fall(z):
    """How fast the road falls going north at z, metres per metre."""
    b = BRIDGE
    mid = b["clearance"] + b["truss_depth"] + 0.6
    return -2 * (mid - b["end_road"]) * z / b["south_end"] ** 2


RAIL_UNDER_ROAD = BRIDGE["truss_depth"] + 0.6 - 1.4   # the rails, this far under the road all the way


def cable_y(z):
    """Height of the original main cables at z (0 at mid-span), from bent to bent."""
    b = BRIDGE
    t = b["main"] / 2
    az = abs(z)
    if az <= t:
        return b["sag_low"] + (b["saddle"] - b["sag_low"]) * (az / t) ** 2
    bent = b["bent_north"] if z < 0 else b["bent_south"]
    u = (az - t) / (abs(bent) - t)
    return b["saddle"] + (road_y(bent) + b["bent_rise"] - b["saddle"]) * u - 4 * b["side_sag"] * u * (1 - u)


def span(m, mat, x0, x1, z0, z1, lo, hi):
    """A box from z0 to z1 whose bottom and top follow lo(z) and hi(z); plain numbers
    are level. Decks, chords and rails on a road that rises and falls."""
    def at(v, z):
        return v(z) if callable(v) else v
    pts = [(x0, at(lo, z0), z0), (x1, at(lo, z0), z0), (x1, at(lo, z1), z1), (x0, at(lo, z1), z1),
           (x0, at(hi, z0), z0), (x1, at(hi, z0), z0), (x1, at(hi, z1), z1), (x0, at(hi, z1), z1)]
    m.solid(mat, pts, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])


def run(m, mat, x0, x1, cuts, lo, hi):
    """span() from each cut to the next: one long member following a curve."""
    for za, zb in zip(cuts, cuts[1:]):
        span(m, mat, x0, x1, za, zb, lo, hi)


def above_road(d):
    """The level d metres above the road (below it when negative), as a function of z."""
    return lambda z: road_y(z) + d


# Lights each model declares for the game ([lights]): asset id -> [(kind, x, y, z)].
LIGHTS = {}


def to_game_axes(m, light_id):
    """The bridge and viaduct are drawn in real-world axes, +X a right angle clockwise from
    +Z (the side of the southbound carriageway). The game turns glTF into Unity's axes by
    negating X (and its light points with it), so mirror the model, its normals, its
    triangles' winding and its lights before writing them, to stand the right way round."""
    for pos, nor, idx in m.parts.values():
        pos[:] = [(round(-x, 4) + 0.0, y, z) for x, y, z in pos]
        nor[:] = [(-a + 0.0, b, c) for a, b, c in nor]
        for i in range(0, len(idx), 3):
            idx[i + 1], idx[i + 2] = idx[i + 2], idx[i + 1]
    pts = LIGHTS.get(light_id, [])
    pts[:] = [(k, round(-x, 2) + 0.0, y, z) for k, x, y, z in pts]


def wedge(m, mat, x0, x1, z0, z1, y0, top0, top1):
    """A block from y0 up to a top sloping from top0 at z0 to top1 at z1: an anchorage."""
    pts = [(x0, y0, z0), (x1, y0, z0), (x1, y0, z1), (x0, y0, z1),
           (x0, top0, z0), (x1, top0, z0), (x1, top1, z1), (x0, top1, z1)]
    m.solid(mat, pts, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])


def lane_gantry(m, z, road, tx):
    """A lane-control gantry across both carriageways: an arrow or cross over each lane, both ways."""
    for s in (-1, 1):
        m.beam("paint_grey", (s * (tx + 0.2), road, z), (s * (tx + 0.2), road + 7.2, z), 0.35)
    m.box("paint_grey", -tx - 0.2, tx + 0.2, road + 6.6, road + 7.4, z - 0.3, z + 0.3)
    for face in (-1, 1):
        for lane in (2.3, 5.75, 9.2):
            for s in (-1, 1):
                x = s * lane
                m.box("sign_black", x - 0.55, x + 0.55, road + 5.6, road + 6.6, z + face * 0.3, z + face * 0.45)
                m.box("sign_green", x - 0.25, x + 0.25, road + 5.85, road + 6.35, z + face * 0.45, z + face * 0.5)


def ponte_25_de_abril(m):
    b = BRIDGE
    lights = LIGHTS.setdefault("ponte-25-de-abril", [])
    lights.clear()
    half_main = b["main"] / 2
    z_n, z_face, z_s = b["north_end"], b["south_face"], b["south_end"]
    bents = (b["bent_north"], b["bent_south"])
    tx, cx = b["truss_x"], b["cable_x"]
    R = above_road
    top, bottom, rail = R(-0.6), R(-0.6 - b["truss_depth"]), R(-RAIL_UNDER_ROAD)

    # Panel points of the trusses, and the cuts long members are drawn between (every
    # second panel point; the road's curve is a millimetre off a chord that long).
    nodes = [k * b["panel"] for k in range(math.ceil(z_n / b["panel"]), math.floor(z_face / b["panel"]) + 1)]
    nodes = [z_n] + [z for z in nodes if z_n + 2.0 < z < z_face - 2.0] + [z_face]
    cuts = nodes[::2] + ([] if len(nodes) % 2 else [nodes[-1]])
    on_land = [z_face + (z_s - z_face) * k / 4 for k in range(5)]
    deck_cuts = cuts + on_land[1:]

    # Towers: caisson caps in the river, two leaning legs, a strut under the deck, then
    # struts from just over the road to the top with an X in every panel between them.
    def leg_x(y):
        return 15.0 + (cx - 15.0) * (y - 4.0) / (b["tower_top"] - 4.0)

    for zt in (-half_main, half_main):
        m.cbox("concrete", 0, zt, 46.0, 24.0, -8.0, 4.0)
        for s in (-1, 1):
            prism(m, "bridge_red", (s * 15.0, 4.0, zt), (s * cx, b["tower_top"], zt), 7.0, 10.0, 4.2, 6.0)
            # Aviation obstruction lights: on top of each leg and on its outer face half way up.
            m.cbox("beacon_red", s * cx, zt, 1.0, 1.0, b["tower_top"], b["tower_top"] + 1.2)
            lights.append(("beacon", s * cx, b["tower_top"] + 0.6, zt))
            ym = 126.0
            xo = s * (leg_x(ym) + 2.5)
            m.box("beacon_red", xo - 0.5, xo + 0.5, ym, ym + 1.0, zt - 0.5, zt + 0.5)
            lights.append(("beacon", xo, ym + 0.5, zt))
        struts = [bottom(zt) - 7.0, road_y(zt) + 15.0, 126.0, 156.0, b["tower_top"] - 6.0]
        for y in struts:
            w = leg_x(y)
            m.box("bridge_red", -w, w, y, y + 4.5, zt - 2.5, zt + 2.5)
        for ya, yb in zip(struts[1:], struts[2:]):
            wa, wb = leg_x(ya + 4.5), leg_x(yb)
            for s in (-1, 1):
                m.beam("bridge_red", (s * wa, ya + 4.5, zt), (-s * wb, yb, zt), 1.4)
        for s in (-1, 1):
            m.cbox("paint_grey", s * cx, zt, 3.0, 8.0, b["tower_top"] - 1.5, b["tower_top"])  # cable saddles

    # Cable bents at the river's edge, where the side spans end: slender red portals on
    # concrete footings, carrying the truss on a strut under it and the cables on saddles
    # over the road, from which the cables drop to their anchorages.
    foot = 3.0
    for zb in bents:
        saddle = road_y(zb) + b["bent_rise"]
        head = saddle - 1.0

        def bent_x(y):
            return 14.5 + (13.0 - 14.5) * (y - foot) / (head - foot)

        for s in (-1, 1):
            m.cbox("concrete", s * 14.5, zb, 6.0, 7.0, -4.0, foot)
            prism(m, "bridge_red", (s * 14.5, foot, zb), (s * 13.0, head, zb), 3.4, 4.6, 2.0, 3.0)
            m.cbox("paint_grey", s * cx, zb, 2.4, 5.0, head, saddle + 1.9)
        under = bottom(zb)
        for y0, y1 in ((34.0, 36.5), (under - 3.0, under), (head - 2.0, head)):
            w = bent_x(y1)
            m.box("bridge_red", -w, w, y0, y1, zb - 1.4, zb + 1.4)
        for s in (-1, 1):
            m.beam("bridge_red", (s * bent_x(36.5), 36.5, zb), (-s * bent_x(under - 3.0), under - 3.0, zb), 1.0)

    # Main cables: the 1966 pair and, laid above them in 1999, the second pair, from bent
    # to bent over the towers, then straight down from the bents into the anchorages.
    steps = 90
    zs = [bents[0] + (bents[1] - bents[0]) * k / steps for k in range(steps + 1)]
    zs = sorted(set([round(z, 3) for z in zs] + [-half_main, half_main]))
    south_anchor = (b["south_anchor_x"], road_y(z_face) - 6.0, z_face)
    for lift in (0.0, 1.9):
        for s in (-1, 1):
            for za, zb in zip(zs, zs[1:]):
                m.tube("bridge_red", (s * cx, cable_y(za) + lift, za), (s * cx, cable_y(zb) + lift, zb), 0.33, 0.33, seg=6)
            for zb, (ax, ay, az) in zip(bents, (b["north_anchor"], south_anchor)):
                m.tube("bridge_red", (s * cx, road_y(zb) + b["bent_rise"] + lift, zb), (s * ax, ay + lift, az), 0.33, 0.33, seg=6)

    # Hangers, a pair of ropes at every panel point of the suspended spans.
    for k in range(math.ceil(bents[0] / b["panel"]), math.floor(bents[1] / b["panel"]) + 1):
        z = k * b["panel"]
        if min(abs(abs(z) - half_main), abs(z - bents[0]), abs(z - bents[1])) < b["panel"] * 0.6:
            continue
        for s in (-1, 1):
            m.beam("paint_grey", (s * cx, cable_y(z), z), (s * tx, top(z), z), 0.12)

    # Stiffening trusses: chords, verticals and Warren diagonals, from Pilar 7 in Lisbon to
    # the face of the Almada anchorage.
    for s in (-1, 1):
        x = s * tx
        run(m, "bridge_red", x - 0.5, x + 0.5, cuts, R(-1.6), top)
        run(m, "bridge_red", x - 0.5, x + 0.5, cuts, bottom, R(-0.6 - b["truss_depth"] + 1.0))
    for i, z in enumerate(nodes):
        for s in (-1, 1):
            x = s * tx
            m.beam("bridge_red", (x, bottom(z) + 1.0, z), (x, top(z) - 1.0, z), 0.45)
            if i + 1 < len(nodes):
                za, zb = (z, nodes[i + 1]) if i % 2 == 0 else (nodes[i + 1], z)
                m.beam("bridge_red", (x, bottom(za) + 1.0, za), (x, top(zb) - 1.0, zb), 0.55)
        if i % 2 == 0:
            m.box("bridge_red", -tx, tx, bottom(z), bottom(z) + 0.8, z - 0.4, z + 0.4)  # floor beams under the railway

    # Upper deck: the motorway, three lanes each way, a steel guardrail between the
    # carriageways, red railings at the edges, lane marks.
    run(m, "asphalt", -tx - 0.6, tx + 0.6, deck_cuts, top, R(0.0))
    run(m, "paint_silver", -0.3, 0.3, deck_cuts, R(0.0), R(0.35))
    run(m, "paint_silver", -0.12, 0.12, deck_cuts, R(0.35), R(0.8))
    for s in (-1, 1):
        xr = s * (tx + 0.4)
        run(m, "bridge_red", xr - 0.08, xr + 0.08, deck_cuts, R(1.0), R(1.15))   # top rail
        run(m, "bridge_red", xr - 0.06, xr + 0.06, deck_cuts, R(0.5), R(0.58))   # middle rail
        z = z_n
        while z <= z_s:
            m.box("bridge_red", xr - 0.07, xr + 0.07, road_y(z), road_y(z) + 1.15, z - 0.07, z + 0.07)
            z += 5.0
        for lane in (4.05, 7.5):
            x = s * lane
            z = z_n + 2.0
            while z + 4.5 < z_s:
                span(m, "paint_white", x - 0.08, x + 0.08, z, z + 4.5, R(0.0), R(0.02))
                z += 12.0
        for edge in (0.75, 10.9):
            x = s * edge
            run(m, "paint_white", x - 0.08, x + 0.08, deck_cuts, R(0.0), R(0.02))

    # Street lamps: a tall post at each edge every 50 m, staggered from side to side,
    # with one arm reaching over the carriageway to its lamp (none through a bent's strut).
    post_h, reach = 12.0, 2.6
    for s in (-1, 1):
        xp = s * (tx + 0.1)
        z = z_n + (12.5 if s < 0 else 37.5)
        while z < z_s:
            if min(abs(z - zb) for zb in bents) > 3.0:
                y = road_y(z)
                m.frustum("paint_grey", xp, z, 0.16, 0.11, y, y + post_h, seg=8)
                m.beam("paint_grey", (xp, y + post_h, z), (xp - s * reach, y + post_h + 0.9, z), 0.12)
                xh = xp - s * (reach + 0.35)
                m.box("paint_grey", xh - 0.45, xh + 0.45, y + post_h + 0.75, y + post_h + 1.0, z - 0.2, z + 0.2)
                m.box("light_warm", xh - 0.4, xh + 0.4, y + post_h + 0.65, y + post_h + 0.75, z - 0.16, z + 0.16)
                lights.append(("warm", xh, y + post_h + 0.6, z))
            z += 50.0

    for z in b["gantries"]:
        lane_gantry(m, z, road_y(z), tx)

    # Lower deck: the double-track railway inside the truss, Iberian gauge, with its
    # catenary, from Pilar 7 into the tunnel in the Almada anchorage.
    gallery = z_face + 45.0
    rail_cuts = cuts + [gallery]
    run(m, "concrete_dark", -6.2, 6.2, cuts, R(-0.6 - b["truss_depth"] + 0.8), rail)
    span(m, "concrete_dark", -4.6, 4.6, z_face, gallery, R(-0.6 - b["truss_depth"] + 0.8), rail)
    gauge = 1.668 + 0.07
    for track in (-2.1, 2.1):
        for r in (-1, 1):
            x = track + r * gauge / 2
            run(m, "steel", x - 0.04, x + 0.04, rail_cuts, rail, R(-RAIL_UNDER_ROAD + 0.17))
        for wire in (5.5, 6.6):
            run(m, "iron", track - 0.03, track + 0.03, rail_cuts, R(-RAIL_UNDER_ROAD + wire), R(-RAIL_UNDER_ROAD + wire + 0.06))
    z = z_n + 25.0
    while z < z_face:
        y = rail(z)
        for s in (-1, 1):
            m.beam("paint_grey", (s * 6.0, y, z), (s * 6.0, y + 7.4, z), 0.22)
        m.beam("paint_grey", (-6.0, y + 7.4, z), (6.0, y + 7.4, z), 0.22)
        z += 50.0

    # Lisbon: Pilar 6 on the quay; Pilar 7 past Avenida da India, twin concrete walls under
    # the end of the deck with the glass lift and the viewing platform of its visitor
    # centre; behind it, the anchorage: a low central block and, either side, the two
    # wedge-shaped blocks the cables run into.
    zp = b["pier_6"]
    for s in (-1, 1):
        m.cbox("concrete", s * tx, zp, 3.0, 4.0, -2.0, bottom(zp))
    m.box("concrete", -tx - 1.5, tx + 1.5, bottom(zp) - 3.0, bottom(zp), zp - 2.0, zp + 2.0)
    under = bottom(z_n)
    for s in (-1, 1):
        m.box("concrete_light", *sorted((s * 10.5, s * 14.5)), -2.0, under, z_n - 6.0, z_n + 6.0)
    m.box("concrete_light", -14.5, 14.5, under - 4.0, under, z_n - 6.0, z_n + 6.0)
    m.box("concrete_light", -14.5, 14.5, 28.0, 31.0, z_n - 5.0, z_n + 5.0)
    m.box("glass", 14.5, 20.0, 0.0, under - 3.0, z_n + 6.0, z_n + 12.0)                # the lift
    m.box("paint_grey", 14.5, 20.0, under - 3.0, under - 2.4, z_n + 6.0, z_n + 12.0)
    m.box("concrete_light", 14.5, 22.0, under - 5.0, under - 4.6, z_n - 5.0, z_n + 6.0)  # the viewing platform
    m.box("glass", 21.8, 22.0, under - 4.6, under - 3.4, z_n - 5.0, z_n + 6.0)
    m.box("glass", 14.5, 22.0, under - 4.6, under - 3.4, z_n - 5.0, z_n - 4.8)
    m.box("concrete_light", -19.5, 19.5, -2.0, 20.0, -1239.0, z_n - 6.0)
    ax, ay, az = b["north_anchor"]
    for s in (-1, 1):
        wedge(m, "concrete_light", *sorted((s * 20.0, s * 39.0)), -1215.0, -1259.0, -2.0, 38.0, 24.0)
        m.cbox("concrete", s * ax, az, 6.0, 8.0, ay - 3.0, ay + 3.0)   # where the cables go in

    # Almada: the anchorage on the cliff, a block as wide as two decks whose top carries
    # the road onto land. The railway runs into its river face through the portal of the
    # Pragal tunnel (OSM Tunel do Pragal), one bore for both tracks, 10 m under the road.
    bore, crown = 4.6, 7.2          # the bore's half width, and its height over the rails
    crown_y = R(-RAIL_UNDER_ROAD + crown)
    for s in (-1, 1):
        span(m, "concrete_light", *sorted((s * bore, s * 40.0)), z_face, z_s, -10.0, top)
        wedge(m, "concrete_light", *sorted((s * 13.0, s * 40.0)), z_face - 14.0, z_face, -10.0, 46.0, 56.0)
        m.cbox("concrete", s * south_anchor[0], z_face - 1.5, 4.0, 3.0, south_anchor[1] - 3.0, south_anchor[1] + 3.0)  # where the cables go in
        span(m, "concrete_light", *sorted((s * 39.6, s * 40.0)), z_face, z_s, top, R(0.5))        # parapets
        m.box("concrete_light", *sorted((s * (tx + 0.6), s * 40.0)), top(z_face), top(z_face) + 1.1, z_face, z_face + 0.4)
        span(m, "concrete_dark", *sorted((s * (bore - 0.1), s * bore)), z_face, gallery, rail, crown_y)   # sooty lining
    span(m, "concrete_light", -bore, bore, z_face, z_s, -10.0, R(-0.6 - b["truss_depth"] + 0.8))
    span(m, "concrete_light", -bore, bore, z_face, z_s, crown_y, top)
    span(m, "concrete_dark", -bore, bore, z_face, gallery, R(-RAIL_UNDER_ROAD + crown - 0.1), crown_y)
    m.box("paint_black", -bore, bore, rail(gallery), crown_y(gallery), gallery, gallery + 0.3)       # darkness beyond
    span(m, "concrete_light", -bore, bore, gallery + 0.3, z_s, rail, crown_y)
    # The portal's frame, proud of the face: jambs, a lintel, and haunches that round the bore's corners.
    y0, y1 = rail(z_face) - 0.6, crown_y(z_face)
    m.box("concrete", -bore - 1.4, bore + 1.4, y1, y1 + 1.8, z_face - 1.2, z_face)
    for s in (-1, 1):
        m.box("concrete", *sorted((s * bore, s * (bore + 1.4))), y0, y1, z_face - 1.2, z_face)
        corner = [(s * bore, y1), (s * (bore - 1.6), y1), (s * bore, y1 - 1.6)]
        m.solid("concrete", [(x, y, z_face - 1.2) for x, y in corner] + [(x, y, z_face + 3.0) for x, y in corner],
                [(0, 1, 2), (3, 4, 5), (0, 1, 4, 3), (1, 2, 5, 4), (2, 0, 3, 5)])


@landmark("ponte-25-de-abril", "25 de Abril Bridge",
          "Lisbon's suspension bridge over the Tagus, from Alcântara to Almada: a 1013 m main span between red towers 190 m high, 70 m above the river. The motorway runs on the upper deck, three lanes each way; the double-track electrified railway to the south bank runs on the lower deck inside the truss, carried since 1999 by a second pair of main cables, and goes straight into the Pragal tunnel in the Almada anchorage. Red bents at each river's edge turn the cables down into their anchorages; in Lisbon the deck ends on Pilar 7, where the north viaduct takes over.",
          "Ponte 25 de Abril",
          dict(latitude=38.6894977, longitude=-9.1770581, heading_deg=170.2, elevation_m=0.0, osm="way/485215103"),
          storeys=1, jobs=30, basement_levels=0, depth_m=11.0, icon="landmark",
          # Road: limited to 70 km/h with 40 km/h recommended (OSM way 10073105 tags the 40 as
          # minspeed; it is advisory). Rail: 60 km/h across the bridge (the Diretorio da Rede 2024
          # refers to specific regulations for it and gives no figure; 60 from local knowledge).
          structure=dict(road_speed_kmh=70, road_advisory_speed_kmh=40, rail_speed_kmh=60, datum="sea"))
def ponte(m):
    ponte_25_de_abril(m)
    to_game_axes(m, "ponte-25-de-abril")


# =============================================================================
# The north viaduct (Viaduto de acesso norte)
# =============================================================================

# The axis, midway between the two carriageways of OSM ways 10073105 and 22286596, in the
# bridge's own axes (metres; +Z towards Almada): straight from Pilar 7, then curving
# north-east up the side of the Alcantara valley. The railway's ways (26739898, 22281159,
# 1161702514/5) keep under it to the end.
VIADUCT_ID = "ponte-25-de-abril-viaduto-norte"
VIADUCT_AXIS = [(0.0, -1198.0), (0.0, -1276.0), (-2.0, -1350.0), (-9.7, -1426.5), (-24.0, -1502.0),
                (-44.6, -1576.0), (-71.0, -1645.0), (-100.0, -1715.5), (-136.5, -1780.0), (-171.0, -1847.5),
                (-204.0, -1915.0), (-238.5, -1983.0), (-252.5, -2008.0), (-269.0, -2045.5), (-281.0, -2083.0)]
VIADUCT = dict(
    end_road=47.5,      # the motorway's level where the viaduct lands (GLO-30: 46 to 48 m for 400 m beyond it)
    span=70.0,          # about how far apart its piers stand
    column_t=9.5,       # the twin columns, either side of the railway truss
    truss_t=6.5,        # the railway truss's two sides
    panel=10.0,
)


def viaduct_axis():
    """The axis smoothed by corner cutting, and the distance along it at each point."""
    pts = VIADUCT_AXIS
    for _ in range(4):
        cut = [pts[0]]
        for a, c in zip(pts, pts[1:]):
            cut.append((0.75 * a[0] + 0.25 * c[0], 0.75 * a[1] + 0.25 * c[1]))
            cut.append((0.25 * a[0] + 0.75 * c[0], 0.25 * a[1] + 0.75 * c[1]))
        cut.append(pts[-1])
        pts = cut
    along = [0.0]
    for a, c in zip(pts, pts[1:]):
        along.append(along[-1] + math.hypot(c[0] - a[0], c[1] - a[1]))
    return pts, along


def viaduct_origin():
    """The middle of the viaduct's ground plan, in the bridge's axes: its model's origin."""
    pts, _ = viaduct_axis()
    xs, zs = [p[0] for p in pts], [p[1] for p in pts]
    return round((min(xs) + max(xs)) / 2, 1), round((min(zs) + max(zs)) / 2, 1)


def offset_location(loc, x, z):
    """The latitude and longitude of the point (x, z) of a located model (heading_deg turns
    +Z from north; +X is a right angle clockwise from it), as the map importer projects them."""
    h = math.radians(loc["heading_deg"])
    east = x * math.cos(h) + z * math.sin(h)
    north = -x * math.sin(h) + z * math.cos(h)
    lat = loc["latitude"] + north / 111320.0
    lon = loc["longitude"] + east / (111320.0 * math.cos(math.radians(lat)))
    return round(lat, 7), round(lon, 7)


PONTE_LOCATION = dict(latitude=38.6894977, longitude=-9.1770581, heading_deg=170.2)
VIADUCT_LAT, VIADUCT_LON = offset_location(PONTE_LOCATION, *viaduct_origin())


def viaduto_norte(m):
    v, b = VIADUCT, BRIDGE
    lights = LIGHTS.setdefault(VIADUCT_ID, [])
    lights.clear()
    pts, along = viaduct_axis()
    length = along[-1]
    # The road leaves the bridge at its level and fall there, and steepens a little to land
    # on the hillside: about 2% growing to 3%.
    road0, fall0 = road_y(b["north_end"]), road_fall(b["north_end"])
    bend = (road0 - fall0 * length - v["end_road"]) / length ** 2
    rail_dy = -RAIL_UNDER_ROAD                        # the railway as far under the road as on the bridge
    bottom_dy = rail_dy - 1.4                         # bottom of the railway truss
    top_dy = -1.0                                     # its top chord, under the deck slab

    def yr(s):
        return road0 - fall0 * s - bend * s * s

    def at(s):
        """Point and unit direction of the axis s metres from Pilar 7."""
        s = min(max(s, 0.0), length)
        i = max(1, min(len(along) - 1, bisect.bisect_left(along, s)))
        (x0, z0), (x1, z1) = pts[i - 1], pts[i]
        seg = along[i] - along[i - 1]
        u = (s - along[i - 1]) / seg if seg > 0 else 0.0
        return x0 + (x1 - x0) * u, z0 + (z1 - z0) * u, (x1 - x0) / seg, (z1 - z0) / seg

    def p(s, t, dy, absolute=False):
        """The point t metres across the axis (+ to the bridge's +X side) and dy above the road."""
        x, z, dx, dz = at(s)
        return (x - t * dz, dy if absolute else yr(s) + dy, z + t * dx)

    def ribbon(mat, s0, s1, t0, t1, y0, y1, absolute=False):
        pts8 = [p(s0, t0, y0, absolute), p(s0, t1, y0, absolute), p(s1, t1, y0, absolute), p(s1, t0, y0, absolute),
                p(s0, t0, y1, absolute), p(s0, t1, y1, absolute), p(s1, t1, y1, absolute), p(s1, t0, y1, absolute)]
        m.solid(mat, pts8, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])

    steps = max(1, round(length / 6.0))
    cuts = [length * k / steps for k in range(steps + 1)]
    gauge = 1.668 + 0.07
    tt = v["truss_t"]
    for s0, s1 in zip(cuts, cuts[1:]):
        # The motorway: a concrete box girder with a wide deck slab, parapets, the
        # guardrail between the carriageways, edge lines.
        ribbon("concrete_light", s0, s1, -12.6, 12.6, -1.0, -0.55)
        ribbon("concrete_light", s0, s1, -5.6, 5.6, -2.8, -1.0)
        ribbon("asphalt", s0, s1, -11.8, 11.8, -0.6, 0.0)
        for s in (-1, 1):
            ribbon("concrete_light", s0, s1, *sorted((s * 11.8, s * 12.6)), -0.6, 1.0)
            for edge in (0.75, 10.9):
                ribbon("paint_white", s0, s1, s * edge - 0.08, s * edge + 0.08, 0.0, 0.02)
        ribbon("paint_silver", s0, s1, -0.3, 0.3, 0.0, 0.35)
        ribbon("paint_silver", s0, s1, -0.12, 0.12, 0.35, 0.8)
        # The railway: a red Warren truss slung under the deck, its tracks and catenary.
        for s in (-1, 1):
            ribbon("bridge_red", s0, s1, s * tt - 0.5, s * tt + 0.5, top_dy - 1.0, top_dy)
            ribbon("bridge_red", s0, s1, s * tt - 0.5, s * tt + 0.5, bottom_dy, bottom_dy + 1.0)
        ribbon("concrete_dark", s0, s1, -tt + 0.5, tt - 0.5, bottom_dy + 0.8, rail_dy)
        for track in (-2.1, 2.1):
            for r in (-1, 1):
                x = track + r * gauge / 2
                ribbon("steel", s0, s1, x - 0.04, x + 0.04, rail_dy, rail_dy + 0.17)
            for h in (5.5, 6.6):
                ribbon("iron", s0, s1, track - 0.03, track + 0.03, rail_dy + h, rail_dy + h + 0.06)

    for lane in (4.05, 7.5):
        for s in (-1, 1):
            d = 2.0
            while d + 4.5 < length:
                ribbon("paint_white", d, d + 4.5, s * lane - 0.08, s * lane + 0.08, 0.0, 0.02)
                d += 12.0

    panels = max(1, round(length / v["panel"]))
    nodes = [length * k / panels for k in range(panels + 1)]
    for i, s_ in enumerate(nodes):
        for s in (-1, 1):
            m.beam("bridge_red", p(s_, s * tt, bottom_dy + 1.0), p(s_, s * tt, top_dy - 1.0), 0.4)
            if i + 1 < len(nodes):
                a, c = (s_, nodes[i + 1]) if i % 2 == 0 else (nodes[i + 1], s_)
                m.beam("bridge_red", p(a, s * tt, bottom_dy + 1.0), p(c, s * tt, top_dy - 1.0), 0.5)
        if i % 2 == 0:
            ribbon("bridge_red", s_ - 0.35, s_ + 0.35, -tt, tt, bottom_dy, bottom_dy + 0.8)
    d = 25.0
    while d < length:
        for s in (-1, 1):
            m.beam("paint_grey", p(d, s * 5.9, rail_dy), p(d, s * 5.9, rail_dy + 6.9), 0.22)
        m.beam("paint_grey", p(d, -5.9, rail_dy + 6.9), p(d, 5.9, rail_dy + 6.9), 0.22)
        d += 50.0

    # Piers: twin concrete columns, tapering as they rise, either side of the railway truss
    # to under the deck slab, with a cross beam that carries the truss.
    spans = max(2, round(length / v["span"]))
    ct = v["column_t"]
    for k in range(1, spans):
        sp = length * k / spans
        for s in (-1, 1):
            base = [p(sp + ds * 3.0, s * ct + dt * 2.0, -6.0, True) for ds, dt in ((-1, -1), (-1, 1), (1, 1), (1, -1))]
            head = [p(sp + ds * 2.4, s * ct + dt * 1.5, yr(sp) - 1.0, True) for ds, dt in ((-1, -1), (-1, 1), (1, 1), (1, -1))]
            m.solid("concrete_light", base + head, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])
        ribbon("concrete_light", sp - 2.0, sp + 2.0, -ct - 1.6, ct + 1.6, bottom_dy - 2.2, bottom_dy)
    # The abutment where the motorway reaches the hillside.
    ribbon("concrete_light", length - 3.0, length + 3.0, -13.0, 13.0, -6.0, yr(length) - 0.6, True)

    # Street lamps every 50 m, staggered, as on the bridge; and the lane-control gantry
    # just past Pilar 7 (OSM way 1042075143).
    for s in (-1, 1):
        d = 12.5 if s < 0 else 37.5
        while d < length - 5.0:
            x, y, z = p(d, s * 11.4, 0.0)
            m.frustum("paint_grey", x, z, 0.16, 0.11, y, y + 12.0, seg=8)
            m.beam("paint_grey", (x, y + 12.0, z), p(d, s * (11.4 - 2.6), 12.9), 0.12)
            m.beam("paint_grey", p(d, s * (11.4 - 2.5), 12.87), p(d, s * (11.4 - 3.4), 12.87), 0.3)
            m.beam("light_warm", p(d, s * (11.4 - 2.55), 12.68), p(d, s * (11.4 - 3.35), 12.68), 0.2)
            lights.append(("warm",) + p(d, s * (11.4 - 2.95), 12.6))
            d += 50.0
    lane_gantry(m, -1214.0, yr(b["north_end"] - (-1214.0)), b["truss_x"])

    # From the bridge's axes to the viaduct's own, centred on its ground plan.
    ox, oz = viaduct_origin()
    for pos, _, _ in m.parts.values():
        pos[:] = [(round(x - ox, 4), y, round(z - oz, 4)) for x, y, z in pos]
    lights[:] = [(k, round(x - ox, 2), round(y, 2), round(z - oz, 2)) for k, x, y, z in lights]


@landmark(VIADUCT_ID, "25 de Abril Bridge North Viaduct",
          "The Lisbon approach to the 25 de Abril Bridge: nearly a kilometre from Pilar 7, where the bridge's deck ends, over Alcântara and up the side of the valley, curving to the north-east. The motorway runs on a concrete deck, three lanes each way; since 1999 the railway hangs beneath it in a red steel truss, carried between twin concrete columns up to 65 m tall. Placed with the bridge, it meets its deck at Pilar 7.",
          "Viaduto de acesso norte da Ponte 25 de Abril",
          dict(latitude=VIADUCT_LAT, longitude=VIADUCT_LON, heading_deg=170.2, elevation_m=0.0, osm="way/485215103"),
          storeys=1, jobs=10, basement_levels=0, depth_m=8.0, icon="landmark",
          structure=dict(road_speed_kmh=70, rail_speed_kmh=60, datum="sea"))
def viaduto(m):
    viaduto_norte(m)
    to_game_axes(m, VIADUCT_ID)


# =============================================================================
# What the bridge and the viaduct carry (#591, [deck-*]) and keep clear (#571, [clearance])
# =============================================================================

# Extra asset.toml tables per asset id, written after [lights].
TABLES = {}


def rows(points):
    """A TOML list of number rows."""
    return "[" + ", ".join("[" + ", ".join(num(v) for v in p) + "]" for p in points) + "]"


def deck_table(name, line, **keys):
    """A [deck-<name>] table: the keys in order, then the running surface's line in model axes."""
    out = [f"[deck-{name}]"]
    for key, value in keys.items():
        if isinstance(value, str):
            out.append(f"{key} = {quote(value)}")
        elif isinstance(value, (list, tuple)):
            out.append(f"{key} = [" + ", ".join(quote(v) if isinstance(v, str) else str(v) for v in value) + "]")
        else:
            out.append(f"{key} = {value}")
    out.append(f"line = {rows(line)}")
    return "\n".join(out) + "\n"


# The motorway (A2, three lanes each way, 70 km/h, 40 advised) on the upper deck and the
# Linha do Sul (double track, Iberian gauge, 25 kV 50 Hz, 60 km/h) on the lower one: the
# limits are [structure]'s. Lanes as the model's markings, about 3.4 m.
MOTORWAY = dict(network="road", preset="core.motorway", lanes=[3, 3], lane_width_m=3.4)
LINHA_DO_SUL = dict(network="rail", rail="heavy", tracks=2, electrification="overhead", power="25kV 50Hz", gauge_mm=1668)


def ponte_tables():
    """The bridge's decks and clearance, in the model's (mirrored) axes: everything here
    lies on x = 0 or is symmetric about it, so the mirror changes nothing but is kept."""
    b = BRIDGE
    z_n, z_face, z_s = b["north_end"], b["south_face"], b["south_end"]
    half_main = b["main"] / 2
    under = b["truss_depth"] + 0.6                    # the truss's bottom chord, this far under the road
    # The road's vertical curve is a parabola: its ends and the middle give it exactly. The
    # railway runs from Pilar 7 into the Pragal tunnel in the Almada anchorage (its gallery,
    # 45 m in), 34 m short of the road's end there, so the two ends are not one place.
    gallery = z_face + 45.0
    road = [(0.0, road_y(z), z) for z in (z_n, 0.0, z_s)]
    rail = [(0.0, road_y(z) - RAIL_UNDER_ROAD, z) for z in (z_n, 0.0, gallery)]
    text = deck_table("motorway", road, **MOTORWAY) + "\n" + deck_table("railway", rail, **LINHA_DO_SUL)

    def mirrored(x):
        return -x + 0.0

    # Solids: the two towers on their caissons, the cable bents, Pilar 6, Pilar 7 with its
    # lift, the two anchorages. Boxes [x, z, half_x, half_z, top].
    solids = [(0.0, zt, 23.0, 12.0, b["tower_top"]) for zt in (-half_main, half_main)]
    solids += [(0.0, zb, 17.5, 3.5, road_y(zb) + b["bent_rise"] + 1.9) for zb in (b["bent_north"], b["bent_south"])]
    solids.append((0.0, b["pier_6"], b["truss_x"] + 1.5, 2.0, road_y(b["pier_6"]) - under))
    solids.append((0.0, z_n, 14.5, 6.0, road_y(z_n)))
    solids.append((mirrored(18.25), z_n + 3.5, 3.75, 8.5, road_y(z_n) - under - 2.4))    # the lift and viewing platform
    solids.append((0.0, (-1259.0 + z_n - 6.0) / 2, 39.0, (z_n - 6.0 + 1259.0) / 2, 38.0))  # the Lisbon anchorage
    solids.append((0.0, (z_face - 14.0 + z_s) / 2, 40.0, (z_s - z_face + 14.0) / 2, road_y(z_face) + 0.5))  # Almada's
    # The deck's underside (the truss's bottom chord) from Pilar 7 to the Almada anchorage, every
    # 50 m or so; its depth reaches over the road's traffic and gantries.
    steps = round((z_face - z_n) / 50.0)
    deck = [(z_n + (z_face - z_n) * k / steps, road_y(z_n + (z_face - z_n) * k / steps) - under) for k in range(steps + 1)]
    text += "\n".join([
        "",
        "[clearance]",
        f"solids = {rows(solids)}",
        f"deck = {rows(deck)}",
        f"deck_half_width_m = {num(b['cable_x'])}",
        "deck_x = 0.0",
        f"deck_depth_m = {num(under + 7.4)}",
        "",
    ])
    TABLES["ponte-25-de-abril"] = text


def viaduct_road():
    """The viaduct's axis (bridge axes), its length, and the road's level s metres from Pilar 7,
    as viaduto_norte draws them."""
    v, b = VIADUCT, BRIDGE
    pts, along = viaduct_axis()
    length = along[-1]
    road0, fall0 = road_y(b["north_end"]), road_fall(b["north_end"])
    bend = (road0 - fall0 * length - v["end_road"]) / length ** 2

    def at(s):
        s = min(max(s, 0.0), length)
        i = max(1, min(len(along) - 1, bisect.bisect_left(along, s)))
        (x0, z0), (x1, z1) = pts[i - 1], pts[i]
        seg = along[i] - along[i - 1]
        u = (s - along[i - 1]) / seg if seg > 0 else 0.0
        return x0 + (x1 - x0) * u, z0 + (z1 - z0) * u, (x1 - x0) / seg, (z1 - z0) / seg

    return length, at, lambda s: road0 - fall0 * s - bend * s * s


def viaduct_tables():
    """The viaduct's decks and clearance in its model's axes: centred on its ground plan, x mirrored
    as the game draws glTF (the viaduct curves to the bridge's -X, so the mirror matters here)."""
    v = VIADUCT
    length, at, yr = viaduct_road()
    ox, oz = viaduct_origin()
    under = RAIL_UNDER_ROAD + 1.4                      # the railway truss's bottom chord under the road

    def model(x, y, z):
        return (-(x - ox) + 0.0, y, z - oz)

    def on_axis(s, dy):
        x, z, _, _ = at(s)
        return model(x, yr(s) + dy, z)

    # Points every 75 m or so along the curve (the Bezier pieces through them keep within a few
    # centimetres of the drawn axis). The railway ends 15 m before the road lands on the hillside
    # (it carries on to Campolide on a viaduct of its own), so its end and the road's are apart.
    # Under the road there it would be some 9 m inside the hillside: the game cuts a deck's end
    # back to where its line meets the map's terrain (StructureDeck.TrimToGround), so on a real
    # map of Lisbon the railway ends at the ground, for a cutting or tunnel built on from it.
    n = round(length / 75.0)
    road = [on_axis(length * k / n, 0.0) for k in range(n + 1)]
    rail_end = length - 15.0
    rail = [on_axis(rail_end * k / n, -RAIL_UNDER_ROAD) for k in range(n + 1)]
    text = deck_table("motorway", road, **MOTORWAY) + "\n" + deck_table("railway", rail, **LINHA_DO_SUL)

    # Solids: each pier (its twin columns and cross beam) as the box round it, and the abutment.
    def box(s, half_along, half_across, top):
        x, z, dx, dz = at(s)
        hx = abs(dz) * half_across + abs(dx) * half_along
        hz = abs(dx) * half_across + abs(dz) * half_along
        mx, _, mz = model(x, 0.0, z)
        return (mx, mz, hx, hz, top)

    spans = max(2, round(length / v["span"]))
    solids = [box(length * k / spans, 3.0, v["column_t"] + 2.0, yr(length * k / spans) - 1.0) for k in range(1, spans)]
    solids.append(box(length, 3.0, 13.0, yr(length) - 0.6))
    # The deck's underside (the railway truss's bottom chord) along the curve, every 30 m or so, to
    # 30 m short of where the road lands: there the deck is at the ground, and a road built on from
    # its end (at the deck's level, inside the deck's depth) must not be taken for one passing under.
    covered = length - 30.0
    m = round(covered / 30.0)
    deck = []
    for k in range(m + 1):
        x, y, z = on_axis(covered * k / m, -under)
        deck.append((x, z, y))
    text += "\n".join([
        "",
        "[clearance]",
        f"solids = {rows(solids)}",
        f"deck = {rows(deck)}",
        "deck_half_width_m = 12.6",
        "deck_x = 0.0",
        f"deck_depth_m = {num(under + 7.4)}",
        "",
    ])
    TABLES[VIADUCT_ID] = text


ponte_tables()
viaduct_tables()


# =============================================================================
# Writing
# =============================================================================

def asset_toml(a, lo, hi):
    text = CITY_ASSET_TOML(a, lo, hi, "Tools/assets/landmarks_portugal.py")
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
    b = a["broadcast"]
    if b:
        lines.append("[broadcast]")
        for key in ("antenna_height_m", "tv_range_km", "tv_erp_kw", "tv_channels", "radio_range_km", "radio_erp_kw",
                    "radio_stations", "mobile_range_km", "mobile_erp_kw", "mobile_operators"):
            if key in b:
                v = b[key]
                lines.append(f"{key} = {v if isinstance(v, int) else num(v)}")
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
    extra = TABLES.get(a["id"])
    if extra:
        lines.append(extra)
    return text + "\n" + "\n".join(lines)


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--root", default=os.path.join(REPO, "Assets", "StreamingAssets", "Packages"),
                    help="folder the package folder is written into")
    ap.add_argument("--list", action="store_true", help="print each asset's size and triangles")
    args = ap.parse_args()
    out = os.path.join(args.root, PACK_ID)
    # Same folder handling and manifest as the city packs; only the asset.toml gains tables.
    europe_city.asset_toml = lambda a, lo, hi, script: asset_toml(a, lo, hi)
    try:
        europe_city.write_pack(PACK_ID, PACK, out, args.list)
    finally:
        europe_city.asset_toml = CITY_ASSET_TOML
    manifest = os.path.join(out, "manifest.toml")
    with open(manifest, encoding="utf-8") as f:
        text = f.read().replace("europe_city.py", "landmarks_portugal.py")
    with open(manifest, "w", encoding="utf-8", newline="\n") as f:
        f.write(text)


if __name__ == "__main__":
    main()
