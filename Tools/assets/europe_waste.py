#!/usr/bin/env python3
"""Generates the base game's pack of waste facilities and bins.

    python3 Tools/assets/europe_waste.py [--root FOLDER] [--list]

core.europe-waste: where a European town's rubbish goes, at true size. The
facilities a waste service runs (type "service"): a landfill with its cells,
weighbridge, site office, leachate tank and gas flare; a household recycling
centre with skips below a raised drop-off deck; a materials recovery facility
that sorts and bales recycling; a transfer station where collection lorries
tip into bulk trailers; an open-air composting site; and the depot the refuse
lorries run from. And the bins in the street (type "prop"): side-loader
containers for four waste streams, underground containers, a wheelie bin, a
four-wheeled communal bin, a recycling litter bin, a clothes bank and a
hooklift container. The litter bin, bell-shaped recycling bins and builders'
skip already in core.europe-starter and core.europe-construction are not
repeated; the waste-to-energy plant is in core.europe-utilities.

Conventions, as the other packs: +Y up, the front (gate, entrance, the side
facing the street) towards +Z, the origin in the middle of the footprint on
the ground, true 1:1 metric scale. Bin colours are the common European ones:
green for glass, blue for paper and card, yellow for packaging (plastic and
metal), brown for food and garden waste, grey for what is left.

Writes Assets/StreamingAssets/Packages/core.europe-waste/ like the other
generators: sizes measured from the model, the same bytes on every run.
Original, generic designs; no real brands. MIT like the rest of the
repository.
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
    "bin_green": (0.10, 0.38, 0.20, 0.0, 0.55),
    "bin_blue": (0.08, 0.30, 0.64, 0.0, 0.55),
    "bin_yellow": (0.95, 0.76, 0.08, 0.0, 0.55),
    "bin_brown": (0.40, 0.24, 0.12, 0.0, 0.6),
    "bin_grey": (0.28, 0.29, 0.30, 0.0, 0.6),
    "waste": (0.38, 0.35, 0.30, 0.0, 0.95),
    "compost": (0.23, 0.16, 0.09, 0.0, 1.0),
    "liner_black": (0.07, 0.07, 0.08, 0.0, 0.7),
    "bale_paper": (0.56, 0.60, 0.68, 0.0, 0.9),
    "bale_plastic": (0.80, 0.83, 0.86, 0.0, 0.8),
    "bale_cans": (0.62, 0.60, 0.55, 0.5, 0.6),
    "cladding": (0.55, 0.60, 0.58, 0.4, 0.5),
    "roller_door": (0.42, 0.44, 0.46, 0.5, 0.5),
    "hazard": (0.92, 0.55, 0.08, 0.0, 0.5),
})

PACK_ID = "core.europe-waste"
PACK = dict(
    name="European waste facilities",
    description="A landfill, a household recycling centre, a materials recovery facility, a transfer station, a composting site and a refuse depot, with street containers, underground containers and bins for every waste stream.",
    comment="Waste: the facilities a waste service runs and the bins in the street.",
    assets=[])
VERSION = "1.0.0"
SCRIPT = "Tools/assets/europe_waste.py"

# Bin colours by waste stream (European practice).
STREAMS = [("bin_green", "glass"), ("bin_blue", "paper"), ("bin_yellow", "packaging"), ("bin_brown", "food and garden waste")]


def facility(id, name, description, storeys, jobs, depth_m, icon):
    """A waste facility: a "service" building the waste service runs (no zone grows it)."""
    def wrap(fn):
        PACK["assets"].append(dict(
            id=id, name=name, description=description, type="service", zones=[], storeys=storeys,
            households=0, jobs=jobs, visitors=0, basement_levels=0, depth_m=depth_m,
            footing=None, centred=False, icon=icon, build=fn))
        return fn
    return wrap


def prop(id, name, description, depth_m=0.3, icon="trash-2"):
    """A bin or container in the street."""
    def wrap(fn):
        PACK["assets"].append(dict(
            id=id, name=name, description=description, type="prop", zones=[], storeys=1,
            households=0, jobs=0, visitors=0, basement_levels=0, depth_m=depth_m,
            footing=None, centred=False, icon=icon, build=fn))
        return fn
    return wrap


# ---------------------------------------------------------------- parts

def fence(m, x0, x1, z0, z1, gate=(0.0, 0.0), h=2.0):
    """A mesh fence round a site on posts, with a gate gap on the front (+Z) side from gate[0] to gate[1]."""
    t = 0.04
    m.box("fence", x0, x1, 0, h, z0 - t, z0 + t)
    m.box("fence", x0 - t, x0 + t, 0, h, z0, z1)
    m.box("fence", x1 - t, x1 + t, 0, h, z0, z1)
    if gate[1] > gate[0]:
        m.box("fence", x0, gate[0], 0, h, z1 - t, z1 + t)
        m.box("fence", gate[1], x1, 0, h, z1 - t, z1 + t)
        for gx in gate:
            m.cbox("paint_grey", gx, z1, 0.2, 0.2, 0, h + 0.2)
    else:
        m.box("fence", x0, x1, 0, h, z1 - t, z1 + t)


def cabin(m, cx, cz, w, d, h=2.9, mat="paint_white", along="x"):
    """A steel site cabin: a box on blocks with a band of windows on its long front."""
    m.cbox(mat, cx, cz, w, d, 0.15, h)
    m.cbox("concrete_dark", cx, cz, w - 0.3, d - 0.3, 0, 0.15)
    if along == "x":
        m.box("window", cx - w / 2 + 0.6, cx + w / 2 - 0.6, 1.2, 2.2, cz + d / 2 - 0.02, cz + d / 2 + 0.04)
        m.box("door", cx + w / 2 - 1.5, cx + w / 2 - 0.6, 0.15, 2.3, cz + d / 2 - 0.02, cz + d / 2 + 0.05)
    else:
        m.box("window", cx + w / 2 - 0.02, cx + w / 2 + 0.04, 1.2, 2.2, cz - d / 2 + 0.6, cz + d / 2 - 0.6)
    m.cbox("paint_grey", cx, cz, w + 0.1, d + 0.1, h, h + 0.12)


def weighbridge(m, cx, cz, length=18.0, along="z"):
    """A road weighbridge: a steel-edged concrete deck slightly above the road, with yellow guard rails."""
    w = 3.4
    if along == "z":
        m.cbox("concrete_light", cx, cz, w, length, 0, 0.3)
        for sx in (-1, 1):
            m.cbox("bin_yellow", cx + sx * (w / 2 + 0.1), cz, 0.12, length, 0.3, 0.75)
            for k in range(4):
                m.cbox("bin_yellow", cx + sx * (w / 2 + 0.1), cz - length / 2 + 0.3 + k * (length - 0.6) / 3, 0.12, 0.12, 0, 0.75)
    else:
        m.cbox("concrete_light", cx, cz, length, w, 0, 0.3)
        for sz in (-1, 1):
            m.cbox("bin_yellow", cx, cz + sz * (w / 2 + 0.1), length, 0.12, 0.3, 0.75)


def skip_open(m, cx, cz, length, width, height, mat, fill="waste", along="z", fill_level=0.82):
    """An open container with tapered sides and its load showing inside: hooklift containers, skips."""
    inset = 0.15
    if along == "z":
        m.taper(mat, width - 0.2, width, 0, height, cz - length / 2 + 0.3, cz + length / 2 - 0.1, cz - length / 2, cz + length / 2, cx=cx)
        if fill:
            m.taper(fill, width - 2 * inset, width - 2 * inset - 0.4, height * fill_level, height + 0.01,
                    cz - length / 2 + inset, cz + length / 2 - inset, cz - length / 2 + inset + 0.3, cz + length / 2 - inset - 0.3, cx=cx)
    else:
        # Along X: the same taper turned, built from a box base and a lid of fill.
        m.box(mat, cx - length / 2, cx + length / 2, 0, height, cz - width / 2, cz + width / 2)
        if fill:
            m.box(fill, cx - length / 2 + inset, cx + length / 2 - inset, height * fill_level, height + 0.01, cz - width / 2 + inset, cz + width / 2 - inset)


def ramp(m, mat, x0, x1, z0, z1, h, up="+x"):
    """A wedge from the ground up to h: rising towards +x or -x."""
    if up == "+x":
        p = [(x0, 0, z0), (x1, 0, z0), (x1, 0, z1), (x0, 0, z1), (x1, h, z0), (x1, h, z1)]
    else:
        p = [(x1, 0, z0), (x0, 0, z0), (x0, 0, z1), (x1, 0, z1), (x0, h, z0), (x0, h, z1)]
    m.solid(mat, p, [(0, 1, 2, 3), (1, 4, 5, 2), (0, 1, 4), (3, 2, 5), (0, 4, 5, 3)])


def railing(m, x0, x1, z, y, h=1.1, mat="bin_yellow"):
    """A guard rail along X at height y, posts every 2 m."""
    m.box(mat, x0, x1, y + h - 0.05, y + h + 0.05, z - 0.04, z + 0.04)
    m.box(mat, x0, x1, y + h * 0.5 - 0.03, y + h * 0.5 + 0.03, z - 0.03, z + 0.03)
    n = max(1, int((x1 - x0) / 2.0))
    for k in range(n + 1):
        x = x0 + k * (x1 - x0) / n
        m.box(mat, x - 0.04, x + 0.04, y, y + h, z - 0.04, z + 0.04)


def shed(m, x0, x1, z0, z1, eaves, rise, walls="cladding", roof="zinc", plinth=2.5, along="x"):
    """An industrial shed: a concrete plinth, clad walls and a shallow pitched roof."""
    m.box("concrete", x0, x1, 0, plinth, z0, z1)
    m.box(walls, x0 + 0.05, x1 - 0.05, plinth, eaves, z0 + 0.05, z1 - 0.05)
    m.gable_roof(roof, x0 - 0.3, x1 + 0.3, z0 - 0.3, z1 + 0.3, eaves, rise, along=along)


def roller_doors(m, xs, z, width, height):
    """Roller shutter doors in a front wall at z (facing +Z)."""
    for x in xs:
        m.box("roller_door", x - width / 2, x + width / 2, 0, height, z - 0.05, z + 0.08)
        m.box("concrete_dark", x - width / 2 - 0.2, x + width / 2 + 0.2, height, height + 0.5, z - 0.05, z + 0.1)
        m.box("hazard", x - width / 2 - 0.25, x - width / 2 - 0.05, 0, 1.2, z + 0.05, z + 0.25)
        m.box("hazard", x + width / 2 + 0.05, x + width / 2 + 0.25, 0, 1.2, z + 0.05, z + 0.25)


def bales(m, x0, z0, cols, rows, layers, mat):
    """Stacked bales of recycling, 1.1 x 0.8 x 0.75 m, in a block from (x0, z0)."""
    for i in range(cols):
        for j in range(rows):
            for k in range(layers):
                x, z = x0 + i * 1.15, z0 + j * 0.85
                m.box(mat, x, x + 1.1, k * 0.76, k * 0.76 + 0.75, z, z + 0.8)


def tank(m, cx, cz, r, h, mat="concrete_light"):
    m.frustum(mat, cx, cz, r, r, 0, h, seg=16)
    m.frustum("paint_grey", cx, cz, r + 0.05, r * 0.2, h, h + r * 0.25, seg=16)


def office(m, cx, cz, w, d, storeys, mat="render_cream"):
    """A small flat-roofed office block, windows on its front (+Z) and sides."""
    h = storeys * 3.3
    m.cbox(mat, cx, cz, w, d, 0, h)
    m.cbox("concrete_dark", cx, cz, w + 0.2, d + 0.2, h, h + 0.3)
    for s in range(storeys):
        y = 1.0 + s * 3.3
        m.box("window", cx - w / 2 + 0.8, cx + w / 2 - 0.8, y, y + 1.5, cz + d / 2 - 0.02, cz + d / 2 + 0.05)
        m.box("window", cx + w / 2 - 0.02, cx + w / 2 + 0.05, y, y + 1.5, cz - d / 2 + 0.8, cz + d / 2 - 0.8)
        m.box("window", cx - w / 2 - 0.05, cx - w / 2 + 0.02, y, y + 1.5, cz - d / 2 + 0.8, cz + d / 2 - 0.8)
    m.box("door", cx - 0.6, cx + 0.6, 0, 2.3, cz + d / 2 - 0.02, cz + d / 2 + 0.08)


def canopy(m, x0, x1, z0, z1, h, roof="zinc", post="steel"):
    """An open-sided roof on posts."""
    for x in (x0 + 0.15, x1 - 0.15):
        for z in (z0 + 0.15, z1 - 0.15):
            m.cbox(post, x, z, 0.2, 0.2, 0, h)
    nx = int((x1 - x0) / 6)
    for k in range(1, nx):
        x = x0 + k * (x1 - x0) / nx
        for z in (z0 + 0.15, z1 - 0.15):
            m.cbox(post, x, z, 0.2, 0.2, 0, h)
    m.box(roof, x0 - 0.3, x1 + 0.3, h, h + 0.25, z0 - 0.3, z1 + 0.3)


def yard(m, x0, x1, z0, z1, mat="asphalt"):
    m.box(mat, x0, x1, 0, 0.05, z0, z1)


# ---------------------------------------------------------------- facilities

@facility("landfill", "Landfill",
          "A lined landfill: a capped and grassed cell, the active cell where lorries tip and a compactor spreads the waste, a weighbridge and site office at the gate, a leachate tank and a gas flare.",
          storeys=2, jobs=20, depth_m=10.0, icon="mountain")
def landfill(m):
    W, D = 96.0, 72.0
    x0, x1, z0, z1 = -W / 2, W / 2, -D / 2, D / 2
    fence(m, x0, x1, z0, z1, gate=(2.0, 12.0))
    # Haul road from the gate up to the active cell.
    yard(m, 2.0, 12.0, -4.0, z1, "asphalt")
    yard(m, 2.0, 26.0, -8.0, -4.0, "gravel")
    # The capped cell: a grassed mound over its liner.
    m.taper("liner_black", 42.0, 41.0, 0, 0.8, -34.0, -2.0, -33.6, -2.4, cx=-22.0)
    m.taper("grass", 40.0, 22.0, 0.8, 8.0, -33.5, -2.5, -26.0, -10.0, cx=-22.0)
    for k in range(3):  # gas wells on the cap
        m.cbox("paint_white", -28.0 + k * 6.0, -18.0, 0.3, 0.3, 4.0 + (k % 2), 7.0 + (k % 2) * 0.5)
    # The active cell: bunded, half filled, with the day's tipping face.
    m.taper("liner_black", 36.0, 35.0, 0, 1.4, -34.0, -8.0, -33.6, -8.4, cx=26.0)
    m.taper("waste", 33.0, 20.0, 1.4, 5.5, -33.0, -9.0, -27.0, -14.0, cx=26.0)
    m.taper("gravel", 6.0, 5.0, 0, 1.4, -10.0, -4.0, -9.0, -4.5, cx=19.0)  # ramp onto the cell
    # The compactor on the waste: a yellow machine with steel drum wheels.
    m.cbox("bin_yellow", 24.0, -20.0, 3.2, 5.0, 6.2, 8.0)
    m.cbox("window", 24.0, -19.0, 2.0, 1.6, 8.0, 9.2)
    m.cbox("bin_yellow", 24.0, -19.0, 2.2, 1.8, 9.2, 9.4)
    for dz in (-2.2, 2.2):
        m.tube("steel", (24.0 - 1.6, 6.6, -20.0 + dz), (24.0 + 1.6, 6.6, -20.0 + dz), 0.9, 0.9, seg=12)
    # Leachate tank and the landfill gas flare.
    tank(m, 40.0, 14.0, 4.0, 5.0)
    m.cbox("concrete", 40.0, 26.0, 4.0, 4.0, 0, 0.3)
    m.tube("steel", (40.0, 0.3, 26.0), (40.0, 7.6, 26.0), 0.45, 0.45, seg=12)
    m.tube("paint_black", (40.0, 7.6, 26.0), (40.0, 7.9, 26.0), 0.5, 0.5, seg=12)
    # Gate: weighbridge and its hut, the site office.
    weighbridge(m, 7.0, 24.0)
    cabin(m, 14.6, 26.0, 2.6, 4.0, along="z")
    cabin(m, -30.0, 28.0, 12.0, 3.0)
    cabin(m, -30.0, 24.6, 12.0, 3.0)
    yard(m, -38.0, -20.0, 18.0, 34.0, "gravel")
    # Wheel wash by the exit.
    m.cbox("concrete_dark", 7.0, 8.0, 4.2, 8.0, 0, 0.25)
    m.cbox("steel", 7.0 - 2.4, 8.0, 0.3, 8.0, 0, 1.2)
    m.cbox("steel", 7.0 + 2.4, 8.0, 0.3, 8.0, 0, 1.2)


@facility("recycling-centre", "Household recycling centre",
          "A drop-off site where people bring bulky and sorted waste by car: a raised deck to tip from, a row of open containers below it, a covered bay for paint and batteries, bottle and clothes banks and a site cabin.",
          storeys=1, jobs=8, depth_m=1.5, icon="recycle")
def recycling_centre(m):
    W, D = 48.0, 36.0
    x0, x1, z0, z1 = -W / 2, W / 2, -D / 2, D / 2
    yard(m, x0, x1, z0, z1)
    fence(m, x0, x1, z0, z1, gate=(-5.0, 5.0))
    # The raised deck people drive up onto, with ramps at both ends.
    deck = 1.8
    m.box("concrete", -14.0, 14.0, 0, deck, -6.0, 2.0)
    ramp(m, "concrete", -22.0, -14.0, -6.0, 2.0, deck, up="+x")
    ramp(m, "concrete", 14.0, 22.0, -6.0, 2.0, deck, up="-x")
    railing(m, -14.0, 14.0, -6.1, deck)
    # Containers below the deck, one per material.
    mats = ["bin_green", "bin_blue", "bin_yellow", "paint_grey", "bin_brown", "bin_green"]
    loads = ["bale_cans", "bale_paper", "bale_plastic", "waste", "compost", "timber"]
    for k in range(6):
        cx = -12.0 + k * 4.8
        skip_open(m, cx, -10.2, 7.0, 2.5, 1.7, mats[k], fill=loads[k])
    # Covered bay for hazardous household waste.
    canopy(m, -21.0, -12.0, 8.0, 14.0, 3.4)
    for k in range(4):
        m.cbox(["hazard", "red_paint", "bin_yellow", "paint_grey"][k], -19.5 + k * 2.2, 12.6, 1.6, 0.9, 0, 1.8)
    # Bottle banks and a clothes bank by the gate, and the site cabin.
    for k in range(3):
        bell(m, 9.0 + k * 1.9, 12.0, "bin_green")
    clothes_bank_body(m, 16.0, 12.5)
    cabin(m, 18.0, 6.0, 6.0, 2.6)
    # Lane markings on the deck.
    for k in range(6):
        m.box("paint_white", -12.0 + k * 4.8 - 0.06, -12.0 + k * 4.8 + 0.06, deck, deck + 0.01, -5.0, 1.0)


@facility("materials-recovery-facility", "Materials recovery facility",
          "A sorting plant for mixed recycling: a tipping hall and sorting shed with its conveyor, a two-storey office, and bales of paper, plastic and cans stacked in the yard for collection.",
          storeys=2, jobs=60, depth_m=2.0, icon="factory")
def mrf(m):
    W, D = 64.0, 48.0
    x0, x1, z0, z1 = -W / 2, W / 2, -D / 2, D / 2
    yard(m, x0, x1, z0, z1)
    fence(m, x0, x1, z0, z1, gate=(10.0, 22.0))
    # The main shed: tipping hall and sorting lines.
    shed(m, -26.0, 24.0, -22.0, 6.0, 12.0, 1.6)
    roller_doors(m, (-18.0, -8.0, 2.0), 6.0, 5.0, 6.0)
    # A conveyor gallery from the shed to the baler house.
    m.box("cladding", 24.0, 30.0, 6.0, 10.0, -14.0, -6.0)
    m.box("zinc", 23.8, 30.2, 10.0, 10.3, -14.2, -5.8)
    m.beam("cladding", (24.0, 9.0, -18.0), (12.0, 11.0, -18.0), 1.8)
    # Office annexe on the front corner.
    office(m, -21.0, 12.0, 10.0, 8.0, 2)
    # Bales in the yard: paper, plastic, cans.
    bales(m, -6.0, 14.0, 6, 3, 3, "bale_paper")
    bales(m, 2.0, 14.0, 5, 3, 2, "bale_plastic")
    bales(m, 9.0, 16.0, 4, 2, 2, "bale_cans")
    # A loading dock trailer.
    skip_open(m, 18.0, 15.0, 13.0, 2.5, 2.6, "paint_white", fill=None)
    weighbridge(m, 16.0, -6.0, along="z")


@facility("transfer-station", "Waste transfer station",
          "Where refuse lorries tip their loads to be pushed into big bulk trailers for the long haul to a landfill or plant: an open-fronted tipping hall with a push wall, a loading tunnel below it, a weighbridge and an office cabin.",
          storeys=2, jobs=25, depth_m=4.0, icon="warehouse")
def transfer_station(m):
    W, D = 48.0, 40.0
    x0, x1, z0, z1 = -W / 2, W / 2, -D / 2, D / 2
    yard(m, x0, x1, z0, z1)
    fence(m, x0, x1, z0, z1, gate=(-20.0, -10.0))
    # Tipping hall: walls on three sides, open to the front.
    hx0, hx1, hz0, hz1, eaves = -18.0, 18.0, -18.0, 4.0, 11.0
    m.box("concrete", hx0, hx1, 0, eaves, hz0, hz0 + 0.4)
    m.box("concrete", hx0, hx0 + 0.4, 0, eaves, hz0, hz1)
    m.box("concrete", hx1 - 0.4, hx1, 0, eaves, hz0, hz1)
    m.box("cladding", hx0, hx1, 6.0, eaves, hz1 - 0.3, hz1)   # front fascia over the opening
    m.gable_roof("zinc", hx0 - 0.3, hx1 + 0.3, hz0 - 0.3, hz1 + 0.3, eaves, 1.4, along="x")
    m.box("concrete_dark", hx0 + 0.4, hx1 - 0.4, 0, 0.1, hz0 + 0.4, hz1)
    # The push wall and the waste piled against it.
    m.box("concrete", hx0 + 0.4, hx1 - 0.4, 0, 3.5, -10.0, -9.4)
    m.taper("waste", 30.0, 22.0, 0.1, 3.0, -17.4, -10.0, -16.5, -12.5)
    # A bulk trailer in the loading tunnel along the right side.
    skip_open(m, 21.0, -6.0, 13.6, 2.55, 2.9, "paint_white", fill="waste")
    m.box("concrete", 19.2, 23.0, 3.6, 4.0, -14.0, 2.0)  # tunnel roof slab
    weighbridge(m, -15.0, 12.0)
    cabin(m, -8.0, 14.5, 6.0, 2.6)


@facility("composting-site", "Composting site",
          "An open-air composting pad for garden and food waste: long turned windrows, a shredder, a covered bay where the compost matures and a drainage lagoon.",
          storeys=1, jobs=12, depth_m=1.5, icon="sprout")
def composting(m):
    W, D = 64.0, 44.0
    x0, x1, z0, z1 = -W / 2, W / 2, -D / 2, D / 2
    m.box("concrete_dark", x0, x1, 0, 0.15, z0, z1)
    fence(m, x0, x1, z0, z1, gate=(18.0, 28.0))
    # Windrows: long triangular heaps along Z.
    for k in range(6):
        x = -28.0 + k * 6.0
        m.gable_roof("compost", x - 2.2, x + 2.2, -20.0, 6.0, 0.15, 2.6, along="z")
    # Maturation bay: an open roof over finished compost.
    canopy(m, 8.0, 30.0, -20.0, -6.0, 6.5)
    for k in range(3):
        x = 11.0 + k * 7.0
        m.frustum("compost", x, -13.0, 3.0, 0.6, 0.15, 3.2, seg=10)
    # Shredder with its hopper, and a heap of green waste waiting.
    m.cbox("bin_green", 12.0, 10.0, 3.0, 8.0, 0.15, 2.6)
    m.taper("steel", 2.6, 4.0, 2.6, 4.2, 4.0, 9.0, 3.6, 9.4, cx=12.0)
    m.frustum("leaf_dark", 20.0, 12.0, 4.5, 1.0, 0.15, 3.5, seg=10)
    # Drainage lagoon in the corner.
    m.box("liner_black", -30.0, -18.0, 0, 0.2, 10.0, 20.0)
    m.box("water_dark", -29.5, -18.5, 0.15, 0.22, 10.5, 19.5)
    cabin(m, 26.0, 18.0, 6.0, 2.6)


@facility("refuse-depot", "Refuse depot",
          "The depot the refuse lorries run from: a garage with six bays and a workshop, a wash bay, a fuel island, parking for the fleet and the crews' office.",
          storeys=2, jobs=90, depth_m=2.0, icon="truck")
def refuse_depot(m):
    W, D = 56.0, 44.0
    x0, x1, z0, z1 = -W / 2, W / 2, -D / 2, D / 2
    yard(m, x0, x1, z0, z1)
    fence(m, x0, x1, z0, z1, gate=(14.0, 24.0))
    # Garage and workshop along the back.
    shed(m, -26.0, 14.0, -21.0, -3.0, 7.5, 1.2, walls="cladding", plinth=2.0)
    roller_doors(m, [-22.0 + k * 6.0 for k in range(6)], -3.0, 4.4, 5.0)
    # Office for the crews.
    office(m, 20.0, -14.0, 12.0, 9.0, 2, mat="brick_red")
    # Wash bay and fuel island.
    canopy(m, 16.0, 26.0, -2.0, 6.0, 5.2)
    m.cbox("concrete_dark", 21.0, 2.0, 9.0, 7.0, 0, 0.1)
    canopy(m, 2.0, 10.0, 8.0, 12.0, 5.0, roof="paint_white")
    for k in range(2):
        m.cbox("paint_white", 4.5 + k * 3.0, 10.0, 0.8, 0.6, 0, 1.8)
    # Painted bays for the lorries in the yard.
    for k in range(9):
        x = -25.0 + k * 3.6
        m.box("paint_white", x - 0.06, x + 0.06, 0.05, 0.06, 6.0, 18.0)
    m.box("paint_white", -25.0, -25.0 + 8 * 3.6, 0.05, 0.06, 17.94, 18.06)


# ---------------------------------------------------------------- street bins

def bell(m, cx, cz, mat):
    """A bottle bank used on site: a round container with a lifting knob."""
    m.frustum(mat, cx, cz, 0.75, 0.62, 0.05, 1.25, seg=12)
    m.frustum(mat, cx, cz, 0.62, 0.2, 1.25, 1.55, seg=12)
    m.tube("steel", (cx, 1.55, cz), (cx, 1.8, cz), 0.06, 0.06, seg=8)
    m.frustum("steel", cx, cz, 0.16, 0.16, 1.8, 1.86, seg=8)


def side_loader(m, cx, cz, mat, w=1.5, d=1.8, h=1.65):
    """A side-loading street container: a body with a sloped lid, a dark slot on the front, a grey base and lid hinge."""
    m.box("bin_grey", cx - w / 2 + 0.05, cx + w / 2 - 0.05, 0, 0.12, cz - d / 2 + 0.05, cz + d / 2 - 0.05)
    m.box(mat, cx - w / 2, cx + w / 2, 0.12, h - 0.25, cz - d / 2, cz + d / 2)
    m.taper(mat, w, w - 0.04, h - 0.25, h, cz - d / 2, cz + d / 2, cz - d / 2 + 0.15, cz + d / 2 - 0.05, cx=cx)
    m.box("paint_black", cx - 0.35, cx + 0.35, h - 0.62, h - 0.42, cz + d / 2 - 0.02, cz + d / 2 + 0.03)
    m.box("bin_grey", cx - w / 2 - 0.02, cx + w / 2 + 0.02, 0.9, 0.98, cz - d / 2 - 0.03, cz - d / 2 + 0.05)  # pick-up bar


@prop("recycling-point", "Recycling point",
      "Four side-loading street containers in a row on a paved bay: green for glass, blue for paper, yellow for packaging and brown for food and garden waste.",
      icon="recycle")
def recycling_point(m):
    m.box("paving", -3.8, 3.8, 0, 0.08, -1.1, 1.1)
    for k, (mat, _) in enumerate(STREAMS):
        side_loader(m, -2.7 + k * 1.8, 0.0, mat, w=1.55, d=1.8, h=1.73)


@prop("underground-containers", "Underground containers",
      "Three underground waste containers under a paved platform: only their steel inlet columns show, colour-banded for glass, paper and packaging; the 3 m³ containers sit in concrete pits below.",
      depth_m=2.6, icon="trash-2")
def underground(m):
    m.box("paving", -3.1, 3.1, 0, 0.06, -1.3, 1.3)
    for k, (mat, _) in enumerate(STREAMS[:3]):
        cx = -2.0 + k * 2.0
        # Pit and container below the street (hidden like a basement).
        m.box("concrete", cx - 0.95, cx + 0.95, -2.6, 0.0, -1.2, 1.2)
        m.box("bin_grey", cx - 0.8, cx + 0.8, -2.45, -0.15, -1.05, 1.05)
        # The inlet column above: a steel drum with a coloured top and a dark flap.
        m.frustum("steel", cx, 0.0, 0.36, 0.36, 0.06, 1.0, seg=12)
        m.frustum(mat, cx, 0.0, 0.38, 0.38, 1.0, 1.1, seg=12)
        m.frustum(mat, cx, 0.0, 0.38, 0.12, 1.1, 1.18, seg=12)
        m.box("paint_black", cx - 0.17, cx + 0.17, 0.7, 0.92, 0.33, 0.39)


@prop("wheelie-bin", "Wheelie bin",
      "A 240-litre two-wheeled household bin, grey with a green lid, set out at the kerb on collection day.")
def wheelie_bin(m):
    # Wheels and axle at the back (-Z), the lid hinged there too.
    m.taper("bin_grey", 0.5, 0.58, 0.05, 0.98, -0.3, 0.3, -0.36, 0.36)
    m.box("bin_green", -0.3, 0.3, 0.98, 1.06, -0.39, 0.37)
    m.box("bin_grey", -0.26, 0.26, 0.9, 0.98, -0.42, -0.36)  # handle
    for sx in (-1, 1):
        m.wheel("tyre", sx * 0.26, 0.1, -0.32, 0.1, 0.05, seg=10)
    m.tube("steel", (-0.24, 0.1, -0.32), (0.24, 0.1, -0.32), 0.015, 0.015, seg=6)


@prop("communal-bin", "Communal bin",
      "An 1100-litre four-wheeled steel bin with a domed lid, for blocks of flats and shops.")
def communal_bin(m):
    m.taper("steel", 1.1, 1.26, 0.18, 1.2, -0.42, 0.42, -0.5, 0.5)
    m.gable_roof("bin_grey", -0.66, 0.66, -0.53, 0.53, 1.2, 0.18, along="x")
    for sx in (-1, 1):
        m.box("steel", sx * 0.63 - 0.03, sx * 0.63 + 0.03, 0.8, 1.0, -0.2, 0.2)  # lifting trunnions
        for sz in (-1, 1):
            m.cbox("steel", sx * 0.45, sz * 0.32, 0.06, 0.06, 0.1, 0.2)
            m.wheel("tyre", sx * 0.45, 0.09, sz * 0.32, 0.09, 0.05, seg=8)


@prop("litter-bin-dual", "Recycling litter bin",
      "A street litter bin in two halves under one rain hood: grey for general waste and yellow for bottles and cans.")
def litter_dual(m):
    m.box("paint_black", -0.5, 0.5, 0, 0.05, -0.2, 0.2)
    for sx, mat in ((-1, "bin_grey"), (1, "bin_yellow")):
        cx = sx * 0.23
        m.box(mat, cx - 0.21, cx + 0.21, 0.15, 0.92, -0.18, 0.18)
        m.box("paint_black", cx - 0.12, cx + 0.12, 0.72, 0.84, 0.17, 0.2)
    for sx in (-1, 1):
        m.box("paint_black", sx * 0.47 - 0.025, sx * 0.47 + 0.025, 0, 1.02, -0.025, 0.025)
    m.box("paint_black", -0.5, 0.5, 0.92, 1.08, -0.22, 0.22)  # hood


def clothes_bank_body(m, cx, cz):
    m.box("bin_grey", cx - 0.95, cx + 0.95, 0, 0.1, cz - 0.6, cz + 0.6)
    m.box("paint_white", cx - 0.9, cx + 0.9, 0.1, 1.9, cz - 0.55, cz + 0.55)
    m.gable_roof("paint_white", cx - 0.95, cx + 0.95, cz - 0.6, cz + 0.6, 1.9, 0.15, along="x")
    m.box("bin_grey", cx - 0.35, cx + 0.35, 1.25, 1.6, cz + 0.55, cz + 0.68)  # chute hopper
    m.box("bin_blue", cx - 0.9, cx + 0.9, 0.5, 0.75, cz + 0.55, cz + 0.57)    # band


@prop("clothes-bank", "Clothes bank",
      "A steel collection bank for clothes, shoes and household textiles, with a pull-down chute.", icon="shirt")
def clothes_bank(m):
    clothes_bank_body(m, 0.0, 0.0)


@prop("hooklift-container", "Hooklift container",
      "A 30 m³ open roll-on, roll-off container of the kind recycling centres fill with rubble, wood or green waste and lorries carry away on a hook.",
      icon="box")
def hooklift(m):
    L, W, H = 6.5, 2.5, 2.1
    skip_open(m, 0.0, 0.0, L, W, H, "bin_blue", fill="timber")
    # Hook frame at the front and rollers at the back.
    m.box("steel", -0.5, 0.5, 0.2, 2.0, L / 2 - 0.1, L / 2 + 0.15)
    m.tube("steel", (0, 1.75, L / 2 + 0.15), (0, 1.75, L / 2 + 0.45), 0.08, 0.08, seg=8)
    for sx in (-1, 1):
        m.wheel("steel", sx * 0.9, 0.15, -L / 2 + 0.2, 0.15, 0.2, seg=10)
        m.box("steel", sx * 0.95 - 0.08, sx * 0.95 + 0.08, 0, 0.12, -L / 2 + 0.3, L / 2 - 0.1)


# ---------------------------------------------------------------- writing

def centre(m):
    lo, hi = m.bounds()
    dx, dz = round((lo[0] + hi[0]) / 2, 4), round((lo[2] + hi[2]) / 2, 4)
    if abs(dx) < 1e-9 and abs(dz) < 1e-9:
        return
    for pos, _, _ in m.parts.values():
        pos[:] = [(round(x - dx, 4), y, round(z - dz, 4)) for x, y, z in pos]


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
category = ["buildings", "props"]
# Waste collection as a public service (docs/design/SERVICES.md "Garbage"); written by hand, not by this script.
services = ["services/waste.lua"]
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
        centre(m)
        lo, hi = m.bounds()
        if -lo[1] > a["depth_m"] + 1e-6:
            sys.exit(f"{a['id']}: reaches {-lo[1]:.2f} m down but depth_m is {a['depth_m']}")
        if a["type"] == "service":
            per = (hi[1] - max(0.0, lo[1])) / a["storeys"]
            if not 2.4 <= per <= 9.0:
                sys.exit(f"{a['id']}: {a['storeys']} storeys in {hi[1]:.1f} m is {per:.1f} m each")
        folder = os.path.join(assets_dir, a["id"])
        os.makedirs(folder, exist_ok=True)
        write_glb(m, os.path.join(folder, "model.glb"), a["id"])
        with open(os.path.join(folder, "asset.toml"), "w", encoding="utf-8", newline="\n") as f:
            f.write(asset_toml(a, lo, hi, SCRIPT))
        if listing:
            print(f"{a['id']:30} {a['type']:8} {hi[0]-lo[0]:6.2f} x {hi[2]-lo[2]:6.2f} m, {hi[1]:5.2f} up, {-lo[1]:4.2f} down  {m.triangles():5d} tris")
    write_metas(out)
    print(f"{len(PACK['assets'])} waste assets written to {os.path.relpath(out, REPO)}")


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--root", default=os.path.join(REPO, "Assets", "StreamingAssets", "Packages"),
                    help="folder the package folder is written into")
    ap.add_argument("--list", action="store_true", help="print each model's size and triangles")
    args = ap.parse_args()
    write_pack(os.path.join(args.root, PACK_ID), args.list)


if __name__ == "__main__":
    main()
