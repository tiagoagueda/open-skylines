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
braced between horizontal struts. The Alcântara approach viaduct beyond the
north anchorage is not part of the model. Position: the middle of the main
span, between the two tower foundations as the Copernicus GLO-30 elevation
model shows them in the river (caisson tops about 2 m above the water,
1015 m apart at its 8 m cells against the real 1012.88 m), bearing 170.2
degrees from the Lisbon tower to the Almada one. The OSM road (way 10073105)
is no guide to the axis: it includes the curving Alcântara viaduct. Outline
OSM way 485215103.

What the sources do not give (shaft diameters, the shape of the equipment
head, the order of the platforms) is drawn in the usual stylised way, true
to scale. Original work, MIT like the rest of the repository; no real
drawings were copied. Writes Assets/StreamingAssets/Packages/<id>/ the same
way as europe_city.py: true 1:1 metric scale, sizes measured from the model,
the same bytes on every run.
"""

import argparse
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
    truss_x=11.0,           # the two stiffening trusses, 22 m apart (21 m deck plus chords)
    cable_x=12.2,           # main cables over the tower legs
    saddle=189.0,           # cable at the top of each tower
    sag_low=84.5,           # the cable's lowest point, mid-span, just above the road
    side_sag=9.0,           # side-span cables between tower and anchorage
    anchor_z=980.0, anchor_y=87.0,   # where the cables enter their housings beside the road
    panel=12.66,            # truss panels and hanger spacing
)


def cable_y(z):
    """Height of the original main cables at z (0 at mid-span)."""
    b = BRIDGE
    t = b["main"] / 2
    az = abs(z)
    if az <= t:
        return b["sag_low"] + (b["saddle"] - b["sag_low"]) * (az / t) ** 2
    u = (az - t) / (b["anchor_z"] - t)
    return b["saddle"] + (b["anchor_y"] - b["saddle"]) * u - 4 * b["side_sag"] * u * (1 - u)


# Lights each model declares for the game ([lights]): asset id -> [(kind, x, y, z)].
LIGHTS = {}


def ponte_25_de_abril(m):
    b = BRIDGE
    lights = LIGHTS.setdefault("ponte-25-de-abril", [])
    lights.clear()
    half_main, half_total = b["main"] / 2, b["total"] / 2
    bottom = b["clearance"]
    top = bottom + b["truss_depth"]
    road = top + 0.6
    tx, cx = b["truss_x"], b["cable_x"]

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
        struts = [bottom - 7.0, road + 15.0, 126.0, 156.0, b["tower_top"] - 6.0]
        for y in struts:
            w = leg_x(y)
            m.box("bridge_red", -w, w, y, y + 4.5, zt - 2.5, zt + 2.5)
        for ya, yb in zip(struts[1:], struts[2:]):
            wa, wb = leg_x(ya + 4.5), leg_x(yb)
            for s in (-1, 1):
                m.beam("bridge_red", (s * wa, ya + 4.5, zt), (-s * wb, yb, zt), 1.4)
        for s in (-1, 1):
            m.cbox("paint_grey", s * cx, zt, 3.0, 8.0, b["tower_top"] - 1.5, b["tower_top"])  # cable saddles

    # Anchorages: concrete under the deck; the cables come down beside the road into red
    # housings with an arch for each, joined by a portal beam over the carriageway.
    for sz in (-1, 1):
        z0, z1 = sz * (b["anchor_z"] - 6.0), sz * (b["anchor_z"] + 60.0)
        m.box("concrete", -24.0, 24.0, -2.0, bottom - 1.0, min(z0, z1), max(z0, z1))
        h0, h1 = sz * (b["anchor_z"] - 4.0), sz * (b["anchor_z"] + 14.0)
        for s in (-1, 1):
            xa, xb = sorted((s * (tx + 0.8), s * (tx + 4.4)))
            m.box("bridge_red", xa, xb, road - 0.5, road + 11.0, min(h0, h1), max(h0, h1))
            m.box("paint_black", xa - 0.02, xb + 0.02, road, road + 6.0, sz * b["anchor_z"] - 1.8, sz * b["anchor_z"] + 1.8)  # the arch
        zb = sz * (b["anchor_z"] + 5.0)
        m.box("bridge_red", -tx - 4.4, tx + 4.4, road + 9.0, road + 11.0, zb - 1.2, zb + 1.2)

    # Main cables: the 1966 pair and, laid above them in 1999, the second pair.
    steps = 90
    for lift in (0.0, 1.9):
        for s in (-1, 1):
            zs = [-b["anchor_z"] + 2 * b["anchor_z"] * k / steps for k in range(steps + 1)]
            zs = sorted(set([round(z, 3) for z in zs] + [-half_main, half_main]))
            for za, zb in zip(zs, zs[1:]):
                m.tube("bridge_red", (s * cx, cable_y(za) + lift, za), (s * cx, cable_y(zb) + lift, zb), 0.33, 0.33, seg=6)

    # Hangers, a pair of ropes at every panel point of the suspended spans.
    n = int(b["anchor_z"] // b["panel"])
    for k in range(-n + 1, n):
        z = k * b["panel"]
        if abs(abs(z) - half_main) < b["panel"] * 0.6:
            continue
        for s in (-1, 1):
            m.beam("paint_grey", (s * cx, cable_y(z), z), (s * tx, top, z), 0.12)

    # Stiffening trusses: chords, verticals and Warren diagonals, end to end.
    for s in (-1, 1):
        x = s * tx
        m.box("bridge_red", x - 0.5, x + 0.5, top - 1.0, top, -half_total, half_total)
        m.box("bridge_red", x - 0.5, x + 0.5, bottom, bottom + 1.0, -half_total, half_total)
    panels = int(b["total"] // b["panel"])
    z0 = -panels * b["panel"] / 2
    for k in range(panels + 1):
        z = z0 + k * b["panel"]
        for s in (-1, 1):
            x = s * tx
            m.beam("bridge_red", (x, bottom + 1.0, z), (x, top - 1.0, z), 0.45)
            if k < panels:
                za, zb = (z, z + b["panel"]) if k % 2 == 0 else (z + b["panel"], z)
                m.beam("bridge_red", (x, bottom + 1.0, za), (x, top - 1.0, zb), 0.55)
        if k % 2 == 0:
            m.box("bridge_red", -tx, tx, bottom, bottom + 0.8, z - 0.4, z + 0.4)  # floor beams under the railway

    # Upper deck: the motorway, three lanes each way, a steel guardrail between the
    # carriageways, red railings at the edges, lane marks.
    m.box("asphalt", -tx - 0.6, tx + 0.6, top, road, -half_total, half_total)
    m.box("paint_silver", -0.3, 0.3, road, road + 0.35, -half_total, half_total)
    m.box("paint_silver", -0.12, 0.12, road + 0.35, road + 0.8, -half_total, half_total)
    for s in (-1, 1):
        xr = s * (tx + 0.4)
        m.box("bridge_red", xr - 0.08, xr + 0.08, road + 1.0, road + 1.15, -half_total, half_total)   # top rail
        m.box("bridge_red", xr - 0.06, xr + 0.06, road + 0.5, road + 0.58, -half_total, half_total)   # middle rail
        z = -half_total
        while z <= half_total:
            m.box("bridge_red", xr - 0.07, xr + 0.07, road, road + 1.15, z - 0.07, z + 0.07)
            z += 5.0
        for lane in (4.05, 7.5):
            x = s * lane
            z = -half_total + 2.0
            while z + 4.5 < half_total:
                m.box("paint_white", x - 0.08, x + 0.08, road, road + 0.02, z, z + 4.5)
                z += 12.0
        for edge in (0.75, 10.9):
            x = s * edge
            m.box("paint_white", x - 0.08, x + 0.08, road, road + 0.02, -half_total, half_total)

    # Street lamps: a tall post at each edge every 50 m, staggered from side to side,
    # with one arm reaching over the carriageway to its lamp.
    post_h, reach = 12.0, 2.6
    for s in (-1, 1):
        xp = s * (tx + 0.1)
        z = -half_total + (12.5 if s < 0 else 37.5)
        while z < half_total:
            m.frustum("paint_grey", xp, z, 0.16, 0.11, road, road + post_h, seg=8)
            m.beam("paint_grey", (xp, road + post_h, z), (xp - s * reach, road + post_h + 0.9, z), 0.12)
            xh = xp - s * (reach + 0.35)
            m.box("paint_grey", xh - 0.45, xh + 0.45, road + post_h + 0.75, road + post_h + 1.0, z - 0.2, z + 0.2)
            m.box("light_warm", xh - 0.4, xh + 0.4, road + post_h + 0.65, road + post_h + 0.75, z - 0.16, z + 0.16)
            lights.append(("warm", xh, road + post_h + 0.6, z))
            z += 50.0

    # Lane-control gantries every 400 m: an arrow or cross over each lane, both ways.
    z = -half_total + 150.0
    while z < half_total - 100.0:
        for s in (-1, 1):
            m.beam("paint_grey", (s * (tx + 0.2), road, z), (s * (tx + 0.2), road + 7.2, z), 0.35)
        m.box("paint_grey", -tx - 0.2, tx + 0.2, road + 6.6, road + 7.4, z - 0.3, z + 0.3)
        for face in (-1, 1):
            for lane in (2.3, 5.75, 9.2):
                for s in (-1, 1):
                    x = s * lane
                    m.box("sign_black", x - 0.55, x + 0.55, road + 5.6, road + 6.6, z + face * 0.3, z + face * 0.45)
                    m.box("sign_green", x - 0.25, x + 0.25, road + 5.85, road + 6.35, z + face * 0.45, z + face * 0.5)
        z += 400.0

    # Lower deck: the double-track railway inside the truss, Iberian gauge, with its catenary.
    rail = bottom + 1.4
    m.box("concrete_dark", -6.2, 6.2, bottom + 0.8, rail, -half_total, half_total)
    gauge = 1.668 + 0.07
    for track in (-2.1, 2.1):
        for r in (-1, 1):
            x = track + r * gauge / 2
            m.box("steel", x - 0.04, x + 0.04, rail, rail + 0.17, -half_total, half_total)
        m.box("iron", track - 0.03, track + 0.03, rail + 5.5, rail + 5.56, -half_total, half_total)
        m.box("iron", track - 0.03, track + 0.03, rail + 6.6, rail + 6.66, -half_total, half_total)
    z = -half_total + 25.0
    while z < half_total:
        for s in (-1, 1):
            m.beam("paint_grey", (s * 6.0, rail, z), (s * 6.0, rail + 7.4, z), 0.22)
        m.beam("paint_grey", (-6.0, rail + 7.4, z), (6.0, rail + 7.4, z), 0.22)
        z += 50.0

    # Approach piers between each anchorage and the bridge's end.
    for sz in (-1, 1):
        for zp in (b["anchor_z"] + 70.0, b["anchor_z"] + 120.0):
            if zp < half_total:
                for s in (-1, 1):
                    m.cbox("concrete", s * tx, sz * zp, 3.0, 4.0, -2.0, bottom)
                m.box("concrete", -tx, tx, bottom - 3.0, bottom, sz * zp - 2.0, sz * zp + 2.0)


@landmark("ponte-25-de-abril", "25 de Abril Bridge",
          "Lisbon's suspension bridge over the Tagus, from Alcântara to Almada: a 1013 m main span between red towers 190 m high, 70 m above the river. The motorway runs on the upper deck, three lanes each way; the double-track electrified railway to the south bank runs on the lower deck inside the truss, carried since 1999 by a second pair of main cables.",
          "Ponte 25 de Abril",
          dict(latitude=38.6894977, longitude=-9.1770581, heading_deg=170.2, elevation_m=0.0, osm="way/485215103"),
          storeys=1, jobs=30, basement_levels=0, depth_m=8.0, icon="landmark",
          # Road: limited to 70 km/h with 40 km/h recommended (OSM way 10073105 tags the 40 as
          # minspeed; it is advisory). Rail: 60 km/h across the bridge (the Diretorio da Rede 2024
          # refers to specific regulations for it and gives no figure; 60 from local knowledge).
          structure=dict(road_speed_kmh=70, road_advisory_speed_kmh=40, rail_speed_kmh=60))
def ponte(m):
    ponte_25_de_abril(m)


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
        lines.append("")
    pts = LIGHTS.get(a["id"])
    if pts:
        lines.append("[lights]")
        for kind in ("warm", "beacon"):
            of = [p for p in pts if p[0] == kind]
            if of:
                lines.append(f"{kind} = [" + ", ".join(f"[{num(x)}, {num(y)}, {num(z)}]" for _, x, y, z in of) + "]")
        lines.append("")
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
