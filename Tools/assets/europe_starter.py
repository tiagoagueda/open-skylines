#!/usr/bin/env python3
"""Generates the base game's starter pack of European assets, core.europe-starter.

    python3 Tools/assets/europe_starter.py [--out FOLDER]

Writes, for every asset, assets/<id>/model.glb and assets/<id>/asset.toml
into Assets/StreamingAssets/Packages/core.europe-starter (or FOLDER), plus the
package manifest. Sizes in asset.toml are measured from the generated model,
so they always match it. Everything is true 1:1 metric scale (docs/ASSETS.md).
Deterministic: the same script writes the same bytes every time.

Styles are drawn from across Europe on purpose: Mediterranean, Central
European, Nordic, British and Dutch, and the post-war blocks found everywhere.
Original work, MIT like the rest of the repository.
"""

import argparse
import hashlib
import os
import re
import shutil
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from lowpoly import Mesh, write_glb  # noqa: E402
from asset_dates import date_lines  # noqa: E402

PACKAGE_ID = "core.europe-starter"
PACKAGE_VERSION = "1.1.0"
REPO = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
DEFAULT_OUT = os.path.join(REPO, "Assets", "StreamingAssets", "Packages", PACKAGE_ID)

ASSETS = []


def asset(id, name, description, type, storeys=1, households=0, jobs=0, visitors=0,
          zones=None, basement_levels=1, depth_m=None, footing=None, transport=None):
    """Registers a builder. footing = (width, depth) of what is underground,
    centred; None means the model's own rectangle. transport = the
    [transport] table (parking_spaces, parking_levels, bus_bays, tram_bays, stop_bays)."""
    def wrap(fn):
        ASSETS.append(dict(id=id, name=name, description=description, type=type, zones=zones or [],
                           storeys=storeys, households=households, jobs=jobs, visitors=visitors,
                           basement_levels=basement_levels,
                           depth_m=depth_m if depth_m is not None else basement_levels * 3.5 + 1.5,
                           footing=footing, transport=transport, build=fn))
        return fn
    return wrap


def sills(ground, storey, count, sill=0.9):
    """Sill heights of a row of windows per storey, from the ground floor up."""
    return [ground + i * storey + sill for i in range(count)]


def door(m, side, hw, hd, centre, width=1.1, height=2.3, mat="door"):
    m.facade_box(mat, side, hw, hd, centre - width / 2, centre + width / 2, 0.0, height, 0.08)


# =============================================================================
# Street furniture and trees
# =============================================================================

@asset("street-lamp-heritage", "Heritage street lamp",
       "A cast-iron lantern on a fluted post, as in old town centres from Prague to Porto.",
       "prop", basement_levels=0, depth_m=1.0, footing=(0.6, 0.6))
def street_lamp_heritage(m):
    m.frustum("iron", 0, 0, 0.20, 0.13, 0.0, 0.6, seg=8)
    m.frustum("iron", 0, 0, 0.07, 0.055, 0.6, 3.6, seg=8)
    m.frustum("iron", 0, 0, 0.09, 0.09, 3.55, 3.7, seg=8)
    m.frustum("glass", 0, 0, 0.12, 0.22, 3.7, 4.2, seg=6)
    m.frustum("iron", 0, 0, 0.25, 0.0, 4.2, 4.5, seg=6)


@asset("street-lamp-column", "Street light column",
       "An 8 m steel column with an LED head reaching over the carriageway.",
       "prop", basement_levels=0, depth_m=1.5, footing=(0.7, 0.7))
def street_lamp_column(m):
    m.frustum("steel", 0, 0, 0.16, 0.16, 0.0, 0.4, seg=8)
    m.frustum("steel", 0, 0, 0.10, 0.065, 0.4, 7.8, seg=8)
    m.beam("steel", (0, 7.7, 0), (0, 8.0, 1.4), 0.07)
    m.box("aluminium", -0.16, 0.16, 7.9, 8.05, 1.2, 1.8)


@asset("park-bench", "Park bench",
       "A timber bench on cast-iron legs, seats three.",
       "prop", basement_levels=0, depth_m=0.3, footing=(1.8, 0.6))
def park_bench(m):
    for x in (-0.75, 0.75):
        m.box("iron", x - 0.03, x + 0.03, 0.0, 0.45, -0.28, 0.28)
        m.box("iron", x - 0.03, x + 0.03, 0.45, 0.85, -0.30, -0.24)
        m.box("iron", x - 0.03, x + 0.03, 0.6, 0.65, -0.28, 0.26)
    for z in (-0.18, 0.0, 0.18):
        m.box("timber", -0.9, 0.9, 0.45, 0.49, z - 0.075, z + 0.075)
    for y in (0.6, 0.75):
        m.box("timber", -0.9, 0.9, y, y + 0.1, -0.32, -0.28)


@asset("litter-bin", "Litter bin",
       "A 90-litre litter bin with a rain hood.",
       "prop", basement_levels=0, depth_m=0.3, footing=(0.6, 0.6))
def litter_bin(m):
    m.frustum("green_paint", 0, 0, 0.26, 0.28, 0.0, 0.82, seg=10)
    m.frustum("iron", 0, 0, 0.30, 0.18, 0.82, 0.95, seg=10)


@asset("bollard", "Bollard",
       "A cast-iron bollard that keeps cars off the pavement.",
       "prop", basement_levels=0, depth_m=0.6, footing=(0.4, 0.4))
def bollard(m):
    m.frustum("iron", 0, 0, 0.14, 0.11, 0.0, 0.85, seg=8)
    m.frustum("iron", 0, 0, 0.13, 0.13, 0.85, 0.92, seg=8)
    m.frustum("iron", 0, 0, 0.12, 0.0, 0.92, 1.02, seg=8)


@asset("bus-shelter", "Bus shelter",
       "A glass shelter with a bench and a timetable panel.",
       "prop", basement_levels=0, depth_m=0.6, transport=dict(stop_bays=1))
def bus_shelter(m):
    w, d = 4.0, 1.5
    for x in (-w / 2 + 0.05, w / 2 - 0.05):
        for z in (-d / 2 + 0.05, d / 2 - 0.15):
            m.box("aluminium", x - 0.05, x + 0.05, 0.0, 2.5, z - 0.05, z + 0.05)
    m.box("glass", -w / 2 + 0.1, w / 2 - 0.1, 0.1, 2.4, -d / 2 + 0.02, -d / 2 + 0.06)
    for x in (-w / 2 + 0.03, w / 2 - 0.07):
        m.box("glass", x, x + 0.04, 0.1, 2.4, -d / 2 + 0.1, d / 2 - 0.5)
    m.box("aluminium", -w / 2 - 0.1, w / 2 + 0.1, 2.5, 2.62, -d / 2 - 0.05, d / 2 + 0.1)
    m.box("timber", -1.2, 1.2, 0.45, 0.5, -d / 2 + 0.1, -d / 2 + 0.45)
    m.box("poster", w / 2 - 0.08, w / 2 - 0.04, 0.8, 2.2, -0.2, 0.4)


@asset("advertising-column", "Advertising column",
       "A round poster column, a fixture of Central European street corners.",
       "prop", basement_levels=0, depth_m=0.8)
def advertising_column(m):
    m.frustum("green_paint", 0, 0, 0.65, 0.65, 0.0, 0.3, seg=12)
    m.frustum("poster", 0, 0, 0.6, 0.6, 0.3, 2.9, seg=12)
    m.frustum("green_paint", 0, 0, 0.68, 0.68, 2.9, 3.05, seg=12)
    m.frustum("green_paint", 0, 0, 0.62, 0.08, 3.05, 3.5, seg=12)


@asset("pillar-box", "Pillar post box",
       "A round red post box, as on British and Irish streets.",
       "prop", basement_levels=0, depth_m=0.5, footing=(0.6, 0.6))
def pillar_box(m):
    m.frustum("red_paint", 0, 0, 0.30, 0.30, 0.0, 0.15, seg=12)
    m.frustum("red_paint", 0, 0, 0.26, 0.26, 0.15, 1.35, seg=12)
    m.frustum("red_paint", 0, 0, 0.30, 0.30, 1.35, 1.45, seg=12)
    m.frustum("red_paint", 0, 0, 0.29, 0.0, 1.45, 1.65, seg=12)
    m.box("iron", -0.12, 0.12, 1.1, 1.16, 0.2, 0.28)


@asset("cycle-stands", "Cycle stands",
       "Five steel hoops for locking bicycles, ten bikes in all.",
       "prop", basement_levels=0, depth_m=0.4, footing=(4.0, 0.9))
def cycle_stands(m):
    for i in range(5):
        x = -1.6 + i * 0.8
        for z in (-0.35, 0.35):
            m.box("steel", x - 0.03, x + 0.03, 0.0, 0.75, z - 0.03, z + 0.03)
        m.box("steel", x - 0.03, x + 0.03, 0.75, 0.81, -0.38, 0.38)


@asset("recycling-bins", "Recycling bins",
       "Three bell-shaped bins for glass, paper and plastic.",
       "prop", basement_levels=0, depth_m=0.3)
def recycling_bins(m):
    for i, mat in enumerate(("green_paint", "blue_paint", "yellow_paint")):
        x = -1.8 + i * 1.8
        m.frustum(mat, x, 0, 0.8, 0.6, 0.0, 1.5, seg=8)
        m.frustum(mat, x, 0, 0.6, 0.0, 1.5, 1.8, seg=8)
        m.frustum("iron", x, 0, 0.08, 0.08, 1.75, 2.0, seg=6)


@asset("tree-plane", "Plane tree",
       "A broad plane tree, the avenue tree of Paris, London and Madrid. About 16 m.",
       "prop", basement_levels=0, depth_m=1.5, footing=(3.0, 3.0))
def tree_plane(m):
    m.frustum("bark_plane", 0, 0, 0.35, 0.22, 0.0, 6.0, seg=7)
    m.beam("bark_plane", (0, 5.5, 0), (2.2, 8.5, 0.4), 0.25)
    m.beam("bark_plane", (0, 5.5, 0), (-1.8, 8.8, -0.6), 0.25)
    m.ellipsoid("leaf_green", 0, 10.5, 0, 5.5, 5.0, 5.0, seg=9, rings=5)
    m.ellipsoid("leaf_light", 2.6, 11.5, 1.2, 3.2, 3.2, 3.0)
    m.ellipsoid("leaf_light", -2.4, 12.2, -1.0, 3.0, 3.6, 3.2)


@asset("tree-cypress", "Italian cypress",
       "A slender Mediterranean cypress, about 12 m.",
       "prop", basement_levels=0, depth_m=1.2, footing=(1.5, 1.5))
def tree_cypress(m):
    m.frustum("bark", 0, 0, 0.18, 0.15, 0.0, 1.2, seg=6)
    m.ellipsoid("leaf_dark", 0, 6.6, 0, 1.3, 5.6, 1.3, seg=8, rings=6)


@asset("tree-stone-pine", "Stone pine",
       "An umbrella pine with a flat crown, common along Mediterranean coasts. About 13 m.",
       "prop", basement_levels=0, depth_m=1.5, footing=(3.0, 3.0))
def tree_stone_pine(m):
    m.beam("bark", (0, 0, 0), (0.6, 8.5, 0.2), 0.45)
    m.beam("bark", (0.5, 7.5, 0.15), (-2.0, 10.0, 0.5), 0.25)
    m.beam("bark", (0.5, 7.5, 0.15), (2.8, 10.2, -0.6), 0.25)
    m.ellipsoid("leaf_olive", 0.4, 11.0, 0.0, 6.0, 1.9, 5.5, seg=10, rings=4)
    m.ellipsoid("leaf_olive", -1.5, 11.4, 1.5, 3.0, 1.4, 3.0, seg=8, rings=4)


@asset("tree-birch", "Silver birch",
       "A white-barked birch, at home from Scotland to Finland. About 14 m.",
       "prop", basement_levels=0, depth_m=1.2, footing=(2.0, 2.0))
def tree_birch(m):
    m.frustum("bark_birch", 0, 0, 0.18, 0.08, 0.0, 9.0, seg=6)
    m.ellipsoid("leaf_light", 0, 9.0, 0, 2.6, 5.0, 2.6, seg=8, rings=5)
    m.ellipsoid("leaf_green", 0.8, 7.0, 0.5, 1.8, 2.4, 1.8)


@asset("tree-spruce", "Norway spruce",
       "A tall conical spruce of Nordic and Alpine forests. About 20 m.",
       "prop", basement_levels=0, depth_m=1.5, footing=(3.0, 3.0))
def tree_spruce(m):
    m.frustum("bark", 0, 0, 0.3, 0.2, 0.0, 2.5, seg=6)
    for y0, r, h in ((2.0, 3.2, 7.0), (6.0, 2.6, 6.5), (10.0, 1.9, 6.0), (14.0, 1.2, 6.0)):
        m.frustum("leaf_dark", 0, 0, r, 0.0, y0, y0 + h, seg=8)


# =============================================================================
# Homes
# =============================================================================

@asset("whitewashed-townhouse", "Whitewashed townhouse",
       "A two-storey Mediterranean house with a flat roof terrace and blue shutters.",
       "residential", storeys=2, households=1, zones=["residential", "mixed"])
def whitewashed_townhouse(m):
    w, d, st = 7.0, 12.0, 3.2
    hw, hd = w / 2, d / 2
    m.cbox("whitewash", 0, 0, w, d, 0.0, 2 * st)
    m.box("whitewash", -hw, hw, 2 * st, 2 * st + 0.9, -hd, hd)  # parapet
    m.box("whitewash", -hw + 0.3, -hw + 3.0, 2 * st, 2 * st + 2.6, -hd + 0.3, -hd + 3.0)  # stair housing
    m.box("terracotta", -hw + 0.2, -hw + 3.1, 2 * st + 2.6, 2 * st + 2.75, -hd + 0.2, -hd + 3.1)
    m.windows("window", "front", hw, hd, [st + 0.6], 1.0, 1.6, 2.6, frame="trim_white", shutters="shutter_blue")
    m.windows("window", "back", hw, hd, sills(0, st, 2), 1.0, 1.4, 2.6, shutters="shutter_blue")
    door(m, "front", hw, hd, -1.4, 1.2, 2.4, "shutter_blue")
    m.facade_box("window", "front", hw, hd, 0.6, 2.4, 0.9, 2.3, 0.06)
    m.facade_box("whitewash", "front", hw, hd, -1.8, 1.8, st + 0.0, st + 0.15, 0.9)  # balcony slab


@asset("mediterranean-apartments", "Mediterranean apartment block",
       "Five storeys in warm render under a terracotta hip roof, with balconies to the street.",
       "residential", storeys=5, households=14, zones=["residential", "mixed"])
def mediterranean_apartments(m):
    w, d, st, n = 18.0, 14.0, 3.0, 5
    hw, hd = w / 2, d / 2
    top = n * st
    m.cbox("render_ochre", 0, 0, w, d, 0.0, top)
    m.cbox("trim_white", 0, 0, w + 0.3, d + 0.3, top - 0.25, top)
    m.gable_roof("terracotta", -hw - 0.5, hw + 0.5, -hd - 0.5, hd + 0.5, top, 3.2, along="x", hip=4.0)
    m.windows("window", "front", hw, hd, sills(0, st, n), 1.2, 1.7, 3.0, frame="trim_white", shutters="shutter_green")
    m.windows("window", "back", hw, hd, sills(0, st, n), 1.0, 1.4, 3.0, frame="trim_white")
    for side in ("left", "right"):
        m.windows("window", side, hw, hd, sills(0, st, n), 1.0, 1.4, 4.0)
    for i in range(1, n):
        for c in (-5.5, 0.0, 5.5):
            m.facade_box("trim_white", "front", hw, hd, c - 1.6, c + 1.6, i * st - 0.05, i * st + 0.12, 1.2)
            m.facade_box("iron", "front", hw, hd, c - 1.6, c + 1.6, i * st + 0.12, i * st + 1.1, 1.2, back=-1.15)
    door(m, "front", hw, hd, 0.0, 1.6, 2.6)


@asset("steep-roof-house", "Detached house with steep roof",
       "A Central European family house: two storeys, a cellar and a steep tiled roof.",
       "residential", storeys=2, households=1, zones=["residential"])
def steep_roof_house(m):
    w, d, st = 10.0, 9.0, 2.9
    hw, hd = w / 2, d / 2
    m.cbox("render_cream", 0, 0, w, d, 0.0, 2 * st)
    m.cbox("concrete_dark", 0, 0, w + 0.1, d + 0.1, 0.0, 0.5)  # plinth
    m.gable_roof("roof_red", -hw - 0.6, hw + 0.6, -hd - 0.8, hd + 0.8, 2 * st, 4.6, along="x")
    m.windows("window", "front", hw, hd, sills(0, st, 2), 1.2, 1.4, 2.6, frame="trim_white", shutters="timber_dark")
    m.windows("window", "back", hw, hd, sills(0, st, 2), 1.2, 1.4, 2.6, frame="trim_white")
    for side in ("left", "right"):
        m.windows("window", side, hw, hd, sills(0, st, 2) + [2 * st + 0.8], 1.0, 1.2, 3.0, frame="trim_white")
    door(m, "front", hw, hd, 3.6)
    m.box("render_cream", 1.8, 2.8, 2 * st + 1.0, 2 * st + 5.2, -0.5, 0.5)  # chimney


@asset("nordic-wooden-house", "Nordic wooden house",
       "A Falu-red timber house with white trim, seen across Sweden and Norway.",
       "residential", storeys=2, households=1, zones=["residential"])
def nordic_wooden_house(m):
    w, d = 9.0, 7.0
    hw, hd = w / 2, d / 2
    m.cbox("concrete_dark", 0, 0, w + 0.1, d + 0.1, 0.0, 0.6)
    m.cbox("falu_red", 0, 0, w, d, 0.6, 4.4)
    for x in (-hw, hw):
        m.box("trim_white", x - 0.08, x + 0.08, 0.6, 4.4, -hd - 0.08, hd + 0.08)
    m.gable_roof("slate", -hw - 0.5, hw + 0.5, -hd - 0.6, hd + 0.6, 4.4, 3.4, along="x")
    m.windows("window", "front", hw, hd, [1.5], 1.0, 1.3, 2.4, frame="trim_white")
    m.windows("window", "back", hw, hd, [1.5], 1.0, 1.3, 2.4, frame="trim_white")
    for side in ("left", "right"):
        m.windows("window", side, hw, hd, [1.5, 4.6], 0.9, 1.1, 3.0, frame="trim_white")
    door(m, "front", hw, hd, 0.0, 1.0, 2.2, "trim_white")
    m.facade_box("trim_white", "front", hw, hd, -1.5, 1.5, 0.0, 0.6, 1.6)  # porch step


@asset("terraced-houses", "Terraced houses",
       "A row of four brick terraced houses with bay windows and chimneys, as across Britain and Ireland.",
       "residential", storeys=2, households=4, zones=["residential", "mixed"])
def terraced_houses(m):
    unit, d, st = 5.0, 9.0, 2.8
    w = 4 * unit
    hw, hd = w / 2, d / 2
    m.cbox("brick_red", 0, 0, w, d, 0.0, 2 * st)
    m.gable_roof("slate", -hw, hw, -hd - 0.3, hd + 0.3, 2 * st, 3.0, along="x")
    for i in range(4):
        c = -hw + unit * (i + 0.5)
        # Bay window over two storeys, on the left of each house.
        bx = c - 0.9
        m.box("brick_red", bx - 1.1, bx + 1.1, 0.0, 2 * st - 0.3, hd, hd + 0.8)
        m.box("slate", bx - 1.2, bx + 1.2, 2 * st - 0.3, 2 * st - 0.1, hd - 0.1, hd + 0.9)
        for y in (0.8, st + 0.8):
            m.box("window", bx - 0.8, bx + 0.8, y, y + 1.4, hd + 0.78, hd + 0.84)
            m.box("trim_white", bx - 0.85, bx + 0.85, y - 0.12, y, hd + 0.78, hd + 0.88)
        m.box("door", c + 1.0, c + 2.0, 0.0, 2.3, hd - 0.02, hd + 0.06)
        m.box("trim_white", c + 0.95, c + 2.05, 2.3, 2.45, hd - 0.02, hd + 0.1)
        m.box("window", c - 1.4, c + 1.4, 0.9, 2.2, -hd - 0.06, -hd + 0.02)
        m.box("window", c - 1.4, c + 1.4, st + 0.9, st + 2.1, -hd - 0.06, -hd + 0.02)
    for x in (-hw, -unit, unit, hw):
        x0 = max(-hw, x - 0.5)
        x1 = min(hw, x + 0.5)
        m.box("brick_red", x0, x1, 2 * st + 1.5, 2 * st + 4.0, -0.4, 0.4)
        for px in (x0 + 0.2, x1 - 0.2):
            m.frustum("terracotta", px, 0, 0.1, 0.09, 2 * st + 4.0, 2 * st + 4.4, seg=6)


@asset("canal-house", "Canal house",
       "A narrow, tall Dutch brick house with a stepped gable and big windows.",
       "residential", storeys=4, households=3, zones=["residential", "mixed"])
def canal_house(m):
    w, d, st, n = 6.0, 14.0, 3.2, 4
    hw, hd = w / 2, d / 2
    top = n * st
    m.cbox("brick_brown", 0, 0, w, d, 0.0, top)
    m.gable_roof("slate", -hw, hw, -hd, hd - 0.3, top, 4.6, along="z")
    # Stepped gable on the street front: each step narrower and higher.
    steps = [(3.0, 1.2), (2.25, 1.2), (1.5, 1.2), (0.75, 1.0)]
    y = top
    for half, h in steps:
        m.box("brick_brown", -half, half, y, y + h, hd - 0.4, hd)
        m.box("trim_white", -half - 0.05, half + 0.05, y + h - 0.1, y + h, hd - 0.45, hd + 0.05)
        y += h
    m.windows("window", "front", hw, hd, [0.6] + sills(st, st, n - 1, 0.6), 1.3, 2.2, 2.0, margin=0.5, frame="trim_white")
    m.windows("window", "back", hw, hd, sills(0, st, n), 1.3, 2.0, 2.0, margin=0.5, frame="trim_white")
    m.facade_box("window", "front", hw, hd, -0.6, 0.6, top + 1.0, top + 2.4, 0.06)
    m.facade_box("timber_dark", "front", hw, hd, -0.1, 0.1, top + 3.0, top + 3.6, 0.9)  # hoisting beam


@asset("perimeter-block", "Perimeter block apartments",
       "A 19th-century city block corner: shops on the ground floor, four storeys of flats and a mansard roof, from Vienna to Budapest.",
       "residential", storeys=5, households=16, jobs=8, visitors=30, zones=["residential", "mixed"])
def perimeter_block(m):
    w, d, ground, st = 22.0, 15.0, 4.2, 3.4
    hw, hd = w / 2, d / 2
    top = ground + 4 * st
    m.cbox("render_grey", 0, 0, w, d, 0.0, ground)
    m.cbox("render_cream", 0, 0, w, d, ground, top)
    m.cbox("trim_white", 0, 0, w + 0.4, d + 0.4, ground - 0.3, ground)
    m.cbox("trim_white", 0, 0, w + 0.5, d + 0.5, top - 0.4, top)
    m.mansard("zinc", -hw, hw, -hd, hd, top, 3.6, 1.6)
    for side in ("front", "back", "left", "right"):
        m.windows("window", side, hw, hd, sills(ground, st, 4, 0.8), 1.2, 2.0, 2.8, frame="trim_white")
    for side in ("front", "right"):
        m.windows("glass", side, hw, hd, [0.4], 2.4, 3.0, 3.6, margin=1.5)
    m.windows("window", "front", hw, hd, [top + 1.0], 1.0, 1.3, 3.6, proud=0.9)  # dormers
    door(m, "back", hw, hd, 0.0, 1.8, 3.2)


@asset("nordic-apartments", "Nordic apartment block",
       "A modern four-storey block with timber cladding and glazed balconies.",
       "residential", storeys=4, households=20, zones=["residential", "mixed"])
def nordic_apartments(m):
    w, d, st, n = 30.0, 12.0, 3.0, 4
    hw, hd = w / 2, d / 2
    top = n * st
    m.cbox("concrete_light", 0, 0, w, d, 0.0, top)
    m.cbox("concrete_light", 0, 0, w, d, top, top + 0.6)
    for x0 in (-hw, -hw + 12.0, hw - 6.0):
        m.box("timber", x0, x0 + 6.0, 0.4, top, hd - 0.02, hd + 0.08)
    m.windows("window", "front", hw, hd, sills(0, st, n), 1.4, 1.8, 3.0, proud=0.1)
    m.windows("window", "back", hw, hd, sills(0, st, n), 1.4, 1.8, 3.0)
    for i in range(1, n):
        for c in (-9.0, 0.0, 9.0):
            m.facade_box("concrete_light", "back", hw, hd, c - 2.0, c + 2.0, i * st - 0.1, i * st + 0.1, 1.8)
            m.facade_box("glass", "back", hw, hd, c - 2.0, c + 2.0, i * st + 0.1, i * st + 1.1, 1.8, back=-1.74)
    m.box("solar", -10.0, 10.0, top + 0.6, top + 0.8, -3.0, 3.0)
    door(m, "front", hw, hd, -3.0, 1.8, 2.4, "glass")


@asset("slab-block", "Post-war slab block",
       "A nine-storey prefabricated slab of the kind built across Europe from the 1950s to the 1980s.",
       "residential", storeys=9, households=60, zones=["residential"])
def slab_block(m):
    w, d, st, n = 48.0, 12.0, 2.8, 9
    hw, hd = w / 2, d / 2
    top = n * st
    m.cbox("concrete", 0, 0, w, d, 0.0, top)
    m.cbox("concrete_dark", 0, 0, w + 0.2, d + 0.2, top, top + 0.5)
    for x in (-12.0, 12.0):
        m.cbox("concrete_dark", x, 0, 5.0, 4.0, top, top + 2.8)  # lift machine rooms
    for side in ("front", "back"):
        m.windows("window", side, hw, hd, sills(0, st, n), 1.5, 1.4, 3.0, frame="concrete_light")
    for x in (-hw, -hw + 16, -hw + 32, hw):
        m.box("concrete_dark", x - 0.1, x + 0.1, 0.0, top, hd - 0.02, hd + 0.12)
    for c in (-12.0, 12.0):
        door(m, "front", hw, hd, c, 2.0, 2.5, "glass")
        m.facade_box("concrete_dark", "front", hw, hd, c - 1.8, c + 1.8, 2.6, 2.8, 1.5)


# =============================================================================
# Shops, offices and work
# =============================================================================

@asset("high-street-shops", "High-street shops",
       "Three shops with awnings and two floors of flats above, a typical European high street.",
       "commercial", storeys=3, households=4, jobs=24, visitors=60, zones=["commercial", "mixed"])
def high_street_shops(m):
    w, d, ground, st = 18.0, 14.0, 4.2, 3.2
    hw, hd = w / 2, d / 2
    top = ground + 2 * st
    for i, (wall, awning) in enumerate((("brick_yellow", "awning_red"), ("render_pink", "awning_green"), ("render_sage", "awning_blue"))):
        x0 = -hw + i * 6.0
        h = top + (0.6 if i == 1 else 0.0)
        m.box(wall, x0, x0 + 6.0, 0.0, h, -hd, hd)
        m.box("trim_white", x0, x0 + 6.0, h, h + 0.4, -hd, hd)
        m.box("glass", x0 + 0.5, x0 + 5.5, 0.3, 3.4, hd - 0.02, hd + 0.06)
        m.box("trim_white", x0 + 0.3, x0 + 5.7, 3.4, 3.9, hd - 0.02, hd + 0.12)
        m.box(awning, x0 + 0.4, x0 + 5.6, 2.85, 3.0, hd + 0.1, hd + 1.6)
        for c in (x0 + 1.5, x0 + 4.5):
            for y in (ground + 0.8, ground + st + 0.8):
                m.box("window", c - 0.6, c + 0.6, y, y + 1.6, hd - 0.02, hd + 0.06)
                m.box("window", c - 0.6, c + 0.6, y, y + 1.6, -hd - 0.06, -hd + 0.02)
    m.box("door", -0.5, 0.5, 0.0, 2.3, -hd - 0.06, -hd + 0.02)


@asset("neighbourhood-supermarket", "Neighbourhood supermarket",
       "A single-storey supermarket with a glazed front and a canopy over the entrance.",
       "commercial", storeys=1, jobs=30, visitors=200, zones=["commercial", "mixed"])
def neighbourhood_supermarket(m):
    w, d, h = 40.0, 30.0, 6.0
    hw, hd = w / 2, d / 2
    m.cbox("concrete_light", 0, 0, w, d, 0.0, h)
    m.cbox("aluminium", 0, 0, w + 0.2, d + 0.2, h, h + 0.6)
    m.box("glass", -16.0, 16.0, 0.2, 3.6, hd - 0.02, hd + 0.08)
    m.box("concrete_dark", -18.0, 18.0, 3.8, 4.2, hd, hd + 3.0)  # canopy
    for x in (-17.5, -6.0, 6.0, 17.5):
        m.box("steel", x - 0.1, x + 0.1, 0.0, 3.8, hd + 2.7, hd + 2.9)
    m.box("awning_green", -8.0, 8.0, 4.4, 5.6, hd - 0.02, hd + 0.15)  # sign band
    m.box("concrete_dark", -hw + 4.0, -hw + 10.0, 0.0, 4.2, -hd - 0.06, -hd + 0.02)  # loading door
    m.box("concrete", 6.0, 14.0, h + 0.6, h + 2.0, -10.0, -4.0)  # roof plant


@asset("office-block", "Small office block",
       "Six storeys of offices with ribbon windows and a two-level underground car park.",
       "office", storeys=6, jobs=200, visitors=20, zones=["commercial", "mixed"], basement_levels=2)
def office_block(m):
    w, d, st, n = 24.0, 18.0, 3.6, 6
    hw, hd = w / 2, d / 2
    top = n * st
    m.cbox("concrete_light", 0, 0, w, d, 0.0, top)
    for i in range(n):
        y = i * st + 0.9
        for side in ("front", "back"):
            m.facade_box("glass", side, hw, hd, -hw + 0.6, hw - 0.6, y, y + 2.1, 0.08)
        for side in ("left", "right"):
            m.facade_box("glass", side, hw, hd, -hd + 0.6, hd - 0.6, y, y + 2.1, 0.08)
    m.cbox("concrete_dark", 0, 0, w + 0.3, d + 0.3, top, top + 0.8)
    m.cbox("aluminium", 3.0, -2.0, 8.0, 6.0, top + 0.8, top + 3.0)  # plant room
    m.box("concrete_dark", -hw + 2.0, -hw + 7.0, 0.0, 2.6, hd - 0.02, hd + 0.08)  # car park ramp door


@asset("light-industrial-unit", "Light industrial unit",
       "A steel-clad workshop with roller doors, for small manufacturing and trades.",
       "industrial", storeys=1, jobs=25, zones=["industrial"])
def light_industrial_unit(m):
    w, d, h = 30.0, 20.0, 7.0
    hw, hd = w / 2, d / 2
    m.cbox("steel", 0, 0, w, d, 0.0, h)
    m.gable_roof("zinc", -hw - 0.3, hw + 0.3, -hd - 0.3, hd + 0.3, h, 1.6, along="x")
    for x in (0.0, 9.0):
        m.box("concrete_dark", x - 2.5, x + 2.5, 0.0, 5.0, hd - 0.02, hd + 0.1)
    m.facade_box("window", "front", hw, hd, -hw + 1.5, -hw + 9.0, 3.5, 4.5, 0.06)  # office strip
    door(m, "front", hw, hd, -hw + 5.0, 1.0, 2.2)


# =============================================================================
# Parking and buses
# =============================================================================
# Bays follow common European practice: 2.5 x 5.0 m at 90 degrees off a 6.0 m
# two-way aisle, 2.9 m between garage decks, 3.0 m between basement levels.

BAY_W, BAY_L, AISLE = 2.5, 5.0, 6.0


def bay_lines(m, x0, x1, z_kerb, z_end, y):
    """White lines between 90-degree bays from x0 to x1, the row running from z_kerb to z_end."""
    n = int(round((x1 - x0) / BAY_W))
    za, zb = min(z_kerb, z_end), max(z_kerb, z_end)
    for i in range(n + 1):
        x = x0 + i * BAY_W
        m.box("paint_white", x - 0.06, x + 0.06, y, y + 0.01, za, zb)


def parking_sign(m, x, z, h=3.0):
    """The blue square P sign on a post (the P itself is left to the texture-free imagination)."""
    m.frustum("steel", x, z, 0.04, 0.04, 0.0, h, seg=6)
    m.box("blue_paint", x - 0.3, x + 0.3, h - 0.6, h, z - 0.03, z + 0.03)
    m.box("paint_white", x - 0.12, x + 0.12, h - 0.5, h - 0.1, z + 0.03, z + 0.04)


@asset("surface-car-park", "Surface car park",
       "Twenty-four bays either side of a two-way aisle, with a pay machine and lighting.",
       "transport", basement_levels=0, depth_m=1.0,
       transport=dict(parking_spaces=24, parking_levels=1))
def surface_car_park(m):
    # The aisle runs back from the entrance at the front (+Z); twelve bays each side.
    rows = 12
    w = 2 * BAY_L + AISLE + 2.0          # 18 m with a 1 m verge each side
    d = rows * BAY_W + 1.0               # 31 m with a verge at the back
    hw, hd = w / 2, d / 2
    m.box("asphalt", -hw, hw, 0.0, 0.05, -hd, hd)
    m.box("concrete_light", -hw, -hw + 1.0, 0.0, 0.15, -hd, hd)          # verges with kerbs
    m.box("concrete_light", hw - 1.0, hw, 0.0, 0.15, -hd, hd)
    m.box("concrete_light", -hw + 1.0, hw - 1.0, 0.0, 0.15, -hd, -hd + 1.0)
    z0, z1 = -hd + 1.0, hd
    for side in (-1, 1):
        kerb = side * (AISLE / 2 + BAY_L)
        end = side * (AISLE / 2)
        for i in range(rows + 1):
            z = z0 + i * BAY_W
            m.box("paint_white", min(kerb, end), max(kerb, end), 0.05, 0.06, z - 0.06, z + 0.06)
        # Wheel stops.
        for i in range(rows):
            z = z0 + (i + 0.5) * BAY_W
            k = kerb - side * 0.6
            m.box("concrete", min(k, k - side * 0.15), max(k, k - side * 0.15), 0.05, 0.17, z - 0.8, z + 0.8)
    # Pay machine, lamp columns and the sign at the entrance.
    m.box("paint_grey", -hw + 0.3, -hw + 0.8, 0.15, 1.75, hd - 6.0, hd - 5.6)
    for z in (-hd + 8.0, hd - 10.0):
        for x in (-hw + 0.5, hw - 0.5):
            m.frustum("steel", x, z, 0.08, 0.06, 0.15, 6.0, seg=6)
            m.box("aluminium", x - 0.15, x + 0.15, 5.9, 6.05, z - 0.3, z + 0.3)
    parking_sign(m, hw - 0.5, hd - 0.5)


@asset("multi-storey-car-park", "Multi-storey car park",
       "Five parking levels of 56 bays each, open sides for ventilation, a stair and lift tower and ramps at the back.",
       "transport", storeys=4, jobs=2, basement_levels=1, depth_m=2.5,
       transport=dict(parking_spaces=280, parking_levels=5))
def multi_storey_car_park(m):
    # Two 16 m modules (bay, aisle, bay) side by side; 14 bays per row between
    # the 6 m turning aisles at each end. Ground, three decks and the roof.
    w, d, deck, slab = 32.0, 48.0, 2.9, 0.3
    hw, hd = w / 2, d / 2
    m.box("asphalt", -hw, hw, 0.0, 0.05, -hd, hd)
    levels = 4
    for i in range(1, levels + 1):
        y = i * deck
        m.cbox("concrete", 0, 0, w, d, y - slab, y)
    for i in range(levels + 1):
        y = i * deck
        top = y + 0.05 if i == 0 else y
        for cx in (-hw / 2, hw / 2):
            for side in (-1, 1):
                kerb = cx + side * (AISLE / 2 + BAY_L)
                end = cx + side * AISLE / 2
                for j in range(15):
                    z = -hd + 6.0 + j * BAY_W
                    m.box("paint_white", min(kerb, end), max(kerb, end), top, top + 0.01, z - 0.06, z + 0.06)
        # Parapets on every deck above the ground, with the open band above them.
        if i > 0:
            pa = y + 1.1
            m.box("concrete_light", -hw, hw, y, pa, hd - 0.25, hd)
            m.box("concrete_light", -hw, hw, y, pa, -hd, -hd + 0.25)
            m.box("concrete_light", -hw, -hw + 0.25, y, pa, -hd, hd)
            m.box("concrete_light", hw - 0.25, hw, y, pa, -hd, hd)
    # Columns on a 16 x 7.5 m grid.
    for x in (-hw + 0.3, 0.0, hw - 0.3):
        for k in range(7):
            z = -hd + 0.3 + k * (d - 0.6) / 6
            m.box("concrete", x - 0.25, x + 0.25, 0.0, levels * deck, z - 0.25, z + 0.25)
    # Ramps in the back turning aisle, one per deck, alternating sides.
    for i in range(levels):
        y0, y1 = i * deck, (i + 1) * deck - slab
        x0 = -hw + 2.0 if i % 2 == 0 else 2.0
        m.solid("concrete_dark",
                [(x0, y0, -hd + 0.5), (x0 + 12.0, y0, -hd + 0.5), (x0 + 12.0, y1, -hd + 0.5), (x0, y1, -hd + 0.5),
                 (x0, y0, -hd + 5.5), (x0 + 12.0, y0, -hd + 5.5)],
                [(0, 1, 2, 3), (0, 4, 5, 1), (3, 2, 5, 4), (0, 3, 4), (1, 5, 2)])
    # Stair and lift tower at the front corner, rising above the roof.
    m.box("brick_red", hw - 6.0, hw + 0.0, 0.0, levels * deck + 3.0, hd - 6.0, hd + 0.0)
    m.box("glass", hw - 5.0, hw - 1.0, 0.0, levels * deck + 2.5, hd + 0.0, hd + 0.06)
    m.box("concrete_dark", hw - 6.2, hw + 0.2, levels * deck + 3.0, levels * deck + 3.3, hd - 6.2, hd + 0.2)
    # Entrance with a barrier and the sign over it.
    m.box("concrete_dark", -hw / 2 - 3.0, -hw / 2 + 3.0, 2.2, 2.6, hd - 0.1, hd + 0.3)
    m.box("yellow_paint", -hw / 2 - 2.5, -hw / 2 + 0.5, 0.95, 1.05, hd + 0.4, hd + 0.5)
    m.box("paint_grey", -hw / 2 + 0.6, -hw / 2 + 1.0, 0.0, 1.2, hd + 0.3, hd + 0.7)
    m.box("blue_paint", -hw / 2 - 1.0, -hw / 2 + 1.0, 2.7, 3.9, hd + 0.0, hd + 0.08)
    # Lamps on the roof deck.
    for x in (-hw / 2, hw / 2):
        for z in (-hd / 2, hd / 2):
            m.frustum("steel", x, z, 0.08, 0.06, levels * deck, levels * deck + 5.0, seg=6)
            m.box("aluminium", x - 0.15, x + 0.15, levels * deck + 4.9, levels * deck + 5.05, z - 0.3, z + 0.3)


@asset("underground-car-park", "Underground car park",
       "Two basement levels of 76 bays under a paved square: a covered ramp, a stair and lift kiosk and ventilation grilles show above ground.",
       "transport", jobs=2, basement_levels=2, depth_m=7.5,
       transport=dict(parking_spaces=152, parking_levels=2))
def underground_car_park(m):
    # 40 x 50 m below ground: two 16 m modules and an 8 m band for the ramp
    # and cores; four rows of 19 bays on each level.
    w, d = 40.0, 50.0
    hw, hd = w / 2, d / 2
    m.box("paving", -hw, hw, 0.0, 0.1, -hd, hd)
    # The ramp: a 4 m wide covered slot falling 3 m (12 %) towards the back.
    rx0, rx1 = hw - 6.5, hw - 1.5
    m.solid("asphalt",
            [(rx0, 0.0, hd), (rx1, 0.0, hd), (rx1, -3.0, hd - 25.0), (rx0, -3.0, hd - 25.0),
             (rx0, -3.3, hd), (rx1, -3.3, hd)],
            [(0, 1, 2, 3), (4, 5, 1, 0), (3, 2, 5, 4), (0, 3, 4), (1, 5, 2)])
    for x in (rx0 - 0.3, rx1):
        m.box("concrete", x, x + 0.3, -3.0, 1.1, hd - 25.0, hd)
    m.box("concrete_dark", rx0 - 0.3, rx1 + 0.3, 2.8, 3.1, hd - 12.0, hd)       # canopy over the mouth
    for x in (rx0 - 0.15, rx1 + 0.15):
        m.box("steel", x - 0.1, x + 0.1, 0.1, 2.8, hd - 0.4, hd - 0.2)
    m.box("yellow_paint", rx0 - 0.3, rx1 + 0.3, 2.3, 2.45, hd - 0.15, hd)        # height bar, 2.1 m clear
    # Stair and lift kiosk.
    m.box("glass", -hw + 3.0, -hw + 8.0, 0.1, 3.0, hd - 9.0, hd - 4.0)
    m.box("concrete_dark", -hw + 2.8, -hw + 8.2, 3.0, 3.3, hd - 9.2, hd - 3.8)
    m.box("blue_paint", -hw + 4.5, -hw + 6.5, 3.3, 4.3, hd - 4.0, hd - 3.92)
    # Ventilation grilles and trees on the square.
    for z in (-hd + 6.0, 0.0):
        m.box("iron", -4.0, 4.0, 0.1, 0.6, z - 1.0, z + 1.0)
    for x, z in ((-12.0, -12.0), (-12.0, 8.0), (6.0, -16.0), (6.0, 14.0)):
        m.frustum("bark", x, z, 0.18, 0.12, 0.1, 3.0, seg=6)
        m.ellipsoid("leaf_green", x, 4.5, z, 2.2, 2.0, 2.2, seg=8, rings=4)
    parking_sign(m, hw - 0.6, hd - 0.4)


@asset("bus-depot", "Bus depot",
       "A depot for forty buses: a parking shed for thirty, ten bays in the yard, a maintenance hall with pits, fuel and charging, and the drivers' building.",
       "transport", storeys=1, jobs=120, basement_levels=1, depth_m=3.5,
       transport=dict(bus_bays=40))
def bus_depot(m):
    w, d = 72.0, 80.0
    hw, hd = w / 2, d / 2
    m.box("asphalt", -hw, hw, 0.0, 0.05, -hd, hd)
    # Parking shed: ten lanes of 3.5 m, three buses deep (13.5 m each).
    sx0, sx1, sz0, sz1 = -hw + 2.0, -hw + 40.0, -hd + 2.0, -hd + 46.0
    for x in (sx0, sx1):
        for k in range(6):
            z = sz0 + k * (sz1 - sz0) / 5
            m.box("steel", x - 0.2, x + 0.2, 0.0, 6.0, z - 0.2, z + 0.2)
    m.box("steel", sx0 - 0.2, sx1 + 0.2, 5.8, 6.0, sz0 - 0.2, sz1 + 0.2)
    m.gable_roof("zinc", sx0 - 0.5, sx1 + 0.5, sz0 - 0.5, sz1 + 0.5, 6.0, 1.5, along="z")
    m.box("steel", sx0 - 0.2, sx1 + 0.2, 0.0, 6.0, sz0 - 0.2, sz0)             # closed back wall
    for i in range(11):
        x = sx0 + 1.5 + i * 3.5
        m.box("paint_white", x - 0.06, x + 0.06, 0.05, 0.06, sz0 + 0.5, sz1)
    # Maintenance hall with roller doors to the yard.
    mx0, mx1, mz0, mz1 = hw - 28.0, hw - 2.0, -hd + 2.0, -hd + 40.0
    m.box("render_grey", mx0, mx1, 0.0, 9.0, mz0, mz1)
    m.gable_roof("zinc", mx0 - 0.3, mx1 + 0.3, mz0 - 0.3, mz1 + 0.3, 9.0, 1.2, along="z")
    for x in (mx0 + 5.0, mx0 + 13.0, mx0 + 21.0):
        m.box("concrete_dark", x - 2.5, x + 2.5, 0.0, 5.0, mz1 - 0.02, mz1 + 0.1)
    m.box("window", mx0 + 1.0, mx1 - 1.0, 6.0, 7.5, mz1 - 0.02, mz1 + 0.06)
    # Drivers' building: two storeys of offices, a canteen and changing rooms.
    m.box("render_cream", hw - 22.0, hw - 2.0, 0.0, 7.0, hd - 14.0, hd - 2.0)
    m.box("concrete_dark", hw - 22.2, hw - 1.8, 7.0, 7.4, hd - 14.2, hd - 1.8)
    for y in (1.0, 4.5):
        m.box("window", hw - 21.0, hw - 3.0, y, y + 1.5, hd - 2.02, hd - 1.94)
    m.box("door", hw - 13.0, hw - 11.0, 0.0, 2.4, hd - 1.98, hd - 1.9)
    # Ten bays in the yard, 3.5 x 15 m, along the front.
    for i in range(11):
        x = -hw + 4.0 + i * 3.5
        m.box("paint_white", x - 0.06, x + 0.06, 0.05, 0.06, hd - 18.0, hd - 3.0)
    # Fuel island with a canopy and two chargers, in the yard on the way in.
    fz = 12.0
    m.box("concrete", -6.0, 6.0, 0.0, 0.2, fz - 2.0, fz + 2.0)
    for x in (-4.0, 4.0):
        m.box("steel", x - 0.2, x + 0.2, 0.2, 5.0, fz - 0.2, fz + 0.2)
    m.box("paint_white", -7.0, 7.0, 5.0, 5.6, fz - 3.5, fz + 3.5)
    for x in (-2.0, 2.0):
        m.box("paint_grey", x - 0.4, x + 0.4, 0.2, 2.0, fz - 0.4, fz + 0.4)
    # Fence and gate posts.
    for x in (-hw, hw):
        m.box("steel", x - 0.03, x + 0.03, 0.0, 2.0, -hd, hd)
    m.box("steel", -hw, hw, 0.0, 2.0, -hd, -hd + 0.06)
    m.box("steel", -hw, -10.0, 0.0, 2.0, hd - 0.06, hd)
    m.box("steel", 10.0, hw - 24.0, 0.0, 2.0, hd - 0.06, hd)


@asset("tram-depot", "Tram depot",
       "A depot for twelve trams: a six-road shed two trams deep, a workshop road with a pit and a lifting bay, the traction substation that feeds the lines' wires, and the crew building, with the track fan and its wires at the gate.",
       "transport", storeys=1, jobs=90, basement_levels=1, depth_m=3.0,
       transport=dict(tram_bays=12))
def tram_depot(m):
    w, d = 44.0, 76.0
    hw, hd = w / 2, d / 2
    gauge = 1.435
    m.box("concrete", -hw, hw, 0.0, 0.05, -hd, hd)
    # Six shed roads at 4.5 m, two 30 m trams deep, and the workshop road beside them.
    roads = [-hw + 4.0 + i * 4.5 for i in range(7)]
    shed_z0, shed_z1 = -hd + 2.0, -hd + 66.0
    for x in roads:
        for rail in (-gauge / 2, gauge / 2):
            m.box("steel", x + rail - 0.04, x + rail + 0.04, 0.05, 0.2, shed_z0, hd)
    # The shed: steel frame, brick walls, a sawtooth of roof lights.
    sx0, sx1 = roads[0] - 2.5, roads[5] + 2.25
    for x in (sx0, sx1):
        m.box("brick_red", x - 0.25, x + 0.25, 0.0, 7.5, shed_z0, shed_z1)
    m.box("brick_red", sx0, sx1, 0.0, 7.5, shed_z0 - 0.3, shed_z0)                # back wall
    for k in range(8):
        z0 = shed_z0 + k * 8.0
        m.solid("zinc",
                [(sx0, 7.5, z0), (sx1, 7.5, z0), (sx1, 7.5, z0 + 8.0), (sx0, 7.5, z0 + 8.0),
                 (sx0, 10.0, z0 + 8.0), (sx1, 10.0, z0 + 8.0)],
                [(0, 1, 2, 3), (3, 2, 5, 4), (0, 4, 5, 1), (0, 3, 4), (1, 5, 2)])
        m.box("glass", sx0, sx1, 7.6, 9.9, z0 + 7.9, z0 + 8.0)
    # Gate columns between the roads at the front, doors open.
    for i in range(7):
        x = sx0 + i * (sx1 - sx0) / 6
        m.box("brick_red", x - 0.4, x + 0.4, 0.0, 7.5, shed_z1 - 0.6, shed_z1)
    m.box("brick_red", sx0, sx1, 6.0, 7.5, shed_z1 - 0.6, shed_z1)
    # Workshop road: a lower hall with a pit and a lifting bay, roller door.
    wx = roads[6]
    m.box("render_grey", wx - 2.5, hw - 0.5, 0.0, 8.5, shed_z0, shed_z0 + 40.0)
    m.gable_roof("zinc", wx - 2.8, hw - 0.2, shed_z0 - 0.3, shed_z0 + 40.3, 8.5, 1.0, along="z")
    m.box("concrete_dark", wx - 1.8, wx + 1.8, 0.0, 5.5, shed_z0 + 39.98, shed_z0 + 40.1)
    m.box("yellow_paint", wx - 0.7, wx + 0.7, 0.05, 0.07, shed_z0 + 4.0, shed_z0 + 36.0)  # the pit's edge
    # Traction substation: a brick kiosk with its louvres and a feeder cable mast.
    tx, tz = hw - 4.0, shed_z0 + 46.0
    m.box("brick_brown", tx - 3.0, tx + 3.0, 0.0, 4.0, tz - 3.5, tz + 3.5)
    m.box("concrete_dark", tx - 3.2, tx + 3.2, 4.0, 4.3, tz - 3.7, tz + 3.7)
    for z in (tz - 2.0, tz, tz + 2.0):
        m.box("iron", tx - 3.05, tx - 3.0, 1.0, 3.0, z - 0.6, z + 0.6)
    m.box("yellow_paint", tx - 3.06, tx - 3.0, 3.2, 3.6, tz - 0.3, tz + 0.3)      # danger plate
    # Crew building: offices, canteen, changing rooms, at the gate.
    m.box("render_cream", hw - 9.0, hw - 0.5, 0.0, 6.5, hd - 12.0, hd - 1.5)
    m.box("concrete_dark", hw - 9.2, hw - 0.3, 6.5, 6.8, hd - 12.2, hd - 1.3)
    for y in (1.0, 4.0):
        m.box("window", hw - 8.5, hw - 1.0, y, y + 1.4, hd - 1.52, hd - 1.44)
    m.box("door", hw - 5.5, hw - 4.0, 0.0, 2.3, hd - 1.48, hd - 1.4)
    # Overhead wire over every road in the yard: portal masts and the contact wires at 5.8 m.
    for z in (shed_z1 + 1.5, hd - 0.5):
        for x in (sx0 - 0.6, wx + 2.6):
            m.frustum("green_paint", x, z, 0.16, 0.12, 0.0, 7.2, seg=8)
        m.box("green_paint", sx0 - 0.6, wx + 2.6, 6.9, 7.1, z - 0.08, z + 0.08)
    for x in roads:
        m.box("iron", x - 0.02, x + 0.02, 5.78, 5.82, shed_z0, hd)
    # Fence along the sides.
    for x in (-hw, hw):
        m.box("steel", x - 0.03, x + 0.03, 0.0, 2.0, -hd, hd - 13.0)


@asset("bus-stop-pole", "Bus stop",
       "A stop without a shelter: a pole with the stop flag and a timetable case.",
       "prop", basement_levels=0, depth_m=0.8, footing=(0.6, 0.6), transport=dict(stop_bays=1))
def bus_stop_pole(m):
    m.frustum("concrete", 0, 0, 0.25, 0.25, 0.0, 0.05, seg=8)
    m.frustum("aluminium", 0, 0, 0.04, 0.04, 0.0, 3.0, seg=8)
    m.box("yellow_paint", -0.03, 0.03, 2.4, 3.0, 0.04, 0.54)          # the stop flag
    m.box("paint_white", -0.04, 0.04, 2.5, 2.9, 0.1, 0.48)
    m.box("aluminium", -0.06, 0.06, 1.2, 1.8, -0.25, 0.25)           # timetable case
    m.box("poster", 0.06, 0.07, 1.25, 1.75, -0.22, 0.22)
    m.frustum("green_paint", 0, -0.35, 0.18, 0.2, 0.0, 0.8, seg=8)  # litter bin on the pole's foot


# =============================================================================
# Utilities
# =============================================================================

def lattice_tower(m, height, base, top_w, arms):
    """A steel lattice mast: four legs, horizontal bracing and cross-arms along X."""
    def leg_at(y):
        t = y / height
        return base / 2 + (top_w / 2 - base / 2) * t

    for sx in (-1, 1):
        for sz in (-1, 1):
            m.beam("steel", (sx * base / 2, 0.0, sz * base / 2), (sx * top_w / 2, height, sz * top_w / 2), 0.25)
    y = 0.0
    step = height / 8
    while y < height - 0.1:
        a, b = leg_at(y), leg_at(y + step)
        for sz in (-1, 1):
            m.beam("steel", (-a, y, sz * a), (b, y + step, sz * b), 0.12)
        for sx in (-1, 1):
            m.beam("steel", (sx * a, y, -a), (sx * b, y + step, b), 0.12)
        y += step
        m.beam("steel", (-b, y, -b), (b, y, -b), 0.12)
        m.beam("steel", (-b, y, b), (b, y, b), 0.12)
    for ay, span in arms:
        r = leg_at(ay)
        for sz in (-1, 1):
            m.beam("steel", (-span / 2, ay, sz * r), (span / 2, ay, sz * r), 0.2)
            m.beam("steel", (-span / 2, ay, sz * r), (-r, ay + 2.0, sz * r), 0.12)
            m.beam("steel", (span / 2, ay, sz * r), (r, ay + 2.0, sz * r), 0.12)
        for x in (-span / 2 + 0.3, span / 2 - 0.3):
            m.frustum("glass", x, 0, 0.15, 0.15, ay - 3.0, ay, seg=6)


@asset("pylon-400kv", "Transmission pylon (400 kV)",
       "A 48 m lattice pylon for the national very-high-voltage grid, three circuits a side.",
       "utility", basement_levels=0, depth_m=4.0, footing=(10.0, 10.0))
def pylon_400kv(m):
    lattice_tower(m, 46.0, 9.0, 1.6, [(30.0, 22.0), (37.0, 26.0), (44.0, 20.0)])
    m.frustum("steel", 0, 0, 0.6, 0.0, 46.0, 48.0, seg=4)


@asset("pylon-132kv", "Transmission pylon (132 kV)",
       "A 28 m lattice pylon for high-voltage lines between towns.",
       "utility", basement_levels=0, depth_m=3.0, footing=(6.0, 6.0))
def pylon_132kv(m):
    lattice_tower(m, 27.0, 5.0, 1.0, [(18.0, 10.0), (23.0, 12.0)])
    m.frustum("steel", 0, 0, 0.4, 0.0, 27.0, 28.0, seg=4)


@asset("distribution-pole", "Distribution pole",
       "A 10 m timber pole carrying medium- or low-voltage wires along a street.",
       "utility", basement_levels=0, depth_m=1.8, footing=(0.6, 0.6))
def distribution_pole(m):
    m.frustum("timber_dark", 0, 0, 0.15, 0.11, 0.0, 10.0, seg=7)
    m.box("timber_dark", -1.1, 1.1, 9.3, 9.45, -0.06, 0.06)
    for x in (-0.95, 0.0, 0.95):
        y0 = 10.0 if x == 0.0 else 9.45
        m.frustum("insulator", x, 0, 0.06, 0.04, y0, y0 + 0.25, seg=6)


@asset("compact-substation", "Compact substation",
       "A kiosk substation that steps medium voltage down to the street's low voltage.",
       "utility", basement_levels=0, depth_m=1.0)
def compact_substation(m):
    w, d = 2.8, 2.2
    hw, hd = w / 2, d / 2
    m.cbox("concrete_light", 0, 0, w, d, 0.0, 2.3)
    m.cbox("concrete_dark", 0, 0, w + 0.2, d + 0.2, 2.3, 2.5)
    for c in (-0.7, 0.7):
        m.facade_box("steel", "front", hw, hd, c - 0.55, c + 0.55, 0.2, 2.0, 0.04)
    m.facade_box("yellow_paint", "front", hw, hd, -0.15, 0.15, 1.6, 1.9, 0.06)


@asset("substation", "Substation",
       "A fenced high-to-medium-voltage substation: two transformers, a steel gantry and a control building.",
       "utility", storeys=1, jobs=2, basement_levels=1, depth_m=4.5)
def substation(m):
    w, d = 40.0, 30.0
    hw, hd = w / 2, d / 2
    m.box("gravel", -hw, hw, 0.0, 0.1, -hd, hd)
    fence_h = 2.4
    for x in (-hw, hw):
        m.box("steel", x - 0.03, x + 0.03, 0.1, fence_h, -hd, hd)
    for z in (-hd, hd):
        m.box("steel", -hw, hw, 0.1, fence_h, z - 0.03, z + 0.03)
    # Control building with cable basement.
    m.box("brick_red", -hw + 2.0, -hw + 12.0, 0.0, 4.0, -hd + 2.0, -hd + 8.0)
    m.box("concrete_dark", -hw + 1.8, -hw + 12.2, 4.0, 4.3, -hd + 1.8, -hd + 8.2)
    m.box("door", -hw + 6.0, -hw + 7.2, 0.0, 2.4, -hd + 7.98, -hd + 8.06)
    # Transformers with cooling fins.
    for x in (-2.0, 10.0):
        m.box("concrete", x - 3.0, x + 3.0, 0.0, 0.4, -4.0, 4.0)
        m.box("green_paint", x - 2.2, x + 2.2, 0.4, 3.6, -3.0, 3.0)
        for z in (-3.4, 3.4):
            m.box("green_paint", x - 1.8, x + 1.8, 0.6, 3.0, z - 0.4, z + 0.4)
        for bx in (-1.2, 0.0, 1.2):
            m.frustum("insulator", x + bx, -1.5, 0.15, 0.1, 3.6, 5.2, seg=6)
    # Steel gantry where the lines come in.
    for x in (-8.0, 16.0):
        for z in (6.0, 12.0):
            m.box("steel", x - 0.2, x + 0.2, 0.0, 12.0, z - 0.2, z + 0.2)
        m.box("steel", x - 0.25, x + 0.25, 11.5, 12.0, 6.0, 12.0)
    for z in (6.0, 12.0):
        m.box("steel", -8.2, 16.2, 11.5, 12.0, z - 0.25, z + 0.25)


@asset("water-tower", "Water tower",
       "A 42 m concrete water tower that keeps the mains under pressure.",
       "utility", storeys=1, basement_levels=0, depth_m=4.0, footing=(12.0, 12.0))
def water_tower(m):
    m.frustum("concrete", 0, 0, 3.4, 2.6, 0.0, 29.0, seg=12)
    m.frustum("concrete", 0, 0, 2.6, 8.0, 29.0, 33.0, seg=12)
    m.frustum("concrete_light", 0, 0, 8.0, 8.0, 33.0, 39.0, seg=12)
    m.frustum("concrete_dark", 0, 0, 8.3, 8.3, 39.0, 39.4, seg=12)
    m.frustum("concrete_dark", 0, 0, 8.0, 1.0, 39.4, 41.6, seg=12)
    m.frustum("steel", 0, 0, 0.6, 0.6, 41.6, 42.0, seg=8)
    m.box("door", -0.6, 0.6, 0.0, 2.4, 2.8, 3.5)


@asset("pumping-station", "Water pumping station",
       "A small brick pumping station over a deep pump well, feeding the drinking water network.",
       "utility", storeys=1, jobs=2, basement_levels=1, depth_m=8.0)
def pumping_station(m):
    w, d, h = 14.0, 10.0, 5.5
    hw, hd = w / 2, d / 2
    m.cbox("brick_red", 0, 0, w, d, 0.0, h)
    m.gable_roof("roof_red", -hw - 0.4, hw + 0.4, -hd - 0.4, hd + 0.4, h, 3.0, along="x")
    m.windows("window", "front", hw, hd, [2.2], 1.2, 2.4, 3.0, frame="trim_white")
    m.windows("window", "back", hw, hd, [2.2], 1.2, 2.4, 3.0, frame="trim_white")
    door(m, "left", hw, hd, 0.0, 2.4, 3.2, "blue_paint")


# =============================================================================
# Writing
# =============================================================================

def num(v):
    # + 0.0 after rounding: a tiny negative must not print as -0.0, since its
    # sign can depend on the last bit of math.cos on this machine (issue #440).
    v = round(v, 2) + 0.0
    s = repr(float(v))
    return s


def quote(s):
    return '"' + s.replace("\\", "\\\\").replace('"', '\\"') + '"'


# Pictograms (Lucide icon names) the game's prop menu shows; see docs/ASSETS.md.
ICONS = {
    "street-lamp-heritage": "lamp", "street-lamp-column": "lamp-floor", "park-bench": "armchair",
    "litter-bin": "trash-2", "bollard": "cylinder", "bus-shelter": "bus", "advertising-column": "megaphone",
    "pillar-box": "mail", "cycle-stands": "bike", "recycling-bins": "recycle", "bus-stop-pole": "signpost",
    "tree-plane": "trees", "tree-cypress": "tree-pine", "tree-stone-pine": "trees", "tree-birch": "trees",
    "tree-spruce": "tree-pine",
}


def asset_toml(a, lo, hi):
    width = hi[0] - lo[0]
    depth = hi[2] - lo[2]
    height = hi[1] - max(0.0, lo[1])
    if a["footing"]:
        fw, fd = a["footing"]
        cx, cz = (lo[0] + hi[0]) / 2, (lo[2] + hi[2]) / 2
        if a["type"] == "prop" or a["id"].startswith(("pylon", "distribution", "water-tower")):
            cx, cz = 0.0, 0.0  # masts and trees stand on their origin, whatever they spread over
        fp = [(cx - fw / 2, cz - fd / 2), (cx + fw / 2, cz - fd / 2), (cx + fw / 2, cz + fd / 2), (cx - fw / 2, cz + fd / 2)]
    else:
        fp = [(lo[0], lo[2]), (hi[0], lo[2]), (hi[0], hi[2]), (lo[0], hi[2])]
    lines = [
        "# OpenSkylines asset. Lengths in metres, model axes (+Y up, front faces +Z). See docs/ASSETS.md.",
        "# Generated by Tools/assets/europe_starter.py: change the script, not this file.",
        f"id = {quote(a['id'])}",
        f"name = {quote(a['name'])}",
        f"description = {quote(a['description'])}",
        f"type = {quote(a['type'])}",
        "zones = [" + ", ".join(quote(z) for z in a["zones"]) + "]",
        'model = "model.glb"',
        'model_units = "m"',
        f"width_m = {num(width)}",
        f"depth_m = {num(depth)}",
        f"height_m = {num(height)}",
        f"storeys = {a['storeys']}",
    ] + ([f"icon = {quote(ICONS[a['id']])}"] if a["id"] in ICONS else []) + date_lines(a["id"]) + [
        "",
        "[capacity]",
        f"households = {a['households']}",
        f"jobs = {a['jobs']}",
        f"visitors = {a['visitors']}",
        "",
        "[underground]",
        f"basement_levels = {a['basement_levels']}",
        f"depth_m = {num(a['depth_m'])}",
        "footprint = [" + ", ".join(f"[{num(x)}, {num(z)}]" for x, z in fp) + "]",
        "",
    ]
    if a["transport"]:
        lines.append("[transport]")
        for key in ("parking_spaces", "parking_levels", "bus_bays", "tram_bays", "stop_bays"):
            if key in a["transport"]:
                lines.append(f"{key} = {a['transport'][key]}")
        lines.append("")
    return "\n".join(lines)


MANIFEST = f"""# The base game's starter set of buildings, street furniture, trees,
# car parks, bus and tram depots, stops and utility structures, in styles from
# across Europe. Generated by
# Tools/assets/europe_starter.py; see docs/ASSETS.md.
id = "{PACKAGE_ID}"
name = "European starter assets"
description = "Homes, shops, offices, street furniture, trees, car parks, bus and tram depots, stops, and utility structures in styles from across Europe, at true scale."
author = "OpenSkylines"
version = "{PACKAGE_VERSION}"
game = ">=0.1"
kind = ["assets"]
category = ["buildings", "props", "transport"]
"""


META = """fileFormatVersion: 2
guid: {guid}
{folder}DefaultImporter:
  externalObjects: {{}}
  userData: 
  assetBundleName: 
  assetBundleVariant: 
"""


def write_metas(out):
    """Unity .meta files for everything under Assets/, with GUIDs derived from
    the path so they never change between runs. The game skips .meta files
    when it packs or reads a package."""
    assets_root = os.path.join(REPO, "Assets")
    if not os.path.abspath(out).startswith(assets_root + os.sep):
        return
    paths = [out]
    for root, dirs, files in os.walk(out):
        dirs.sort()
        paths += [os.path.join(root, d) for d in dirs]
        paths += [os.path.join(root, f) for f in sorted(files) if not f.endswith(".meta")]
    for path in paths:
        rel = os.path.relpath(path, REPO).replace(os.sep, "/")
        meta = path + ".meta"
        old = None
        if os.path.exists(meta):
            with open(meta, encoding="utf-8", newline="") as f:
                old = f.read()
        # Keep the GUID a .meta already has: files added by hand inside a
        # generated package (services/*.lua) got theirs from Unity, and
        # deriving a new one on every run only churned them (issue #440).
        # Nothing refers to StreamingAssets files by GUID, so either is fine.
        found = re.search(r"^guid: ([0-9a-f]{32})\s*$", old or "", re.MULTILINE)
        guid = found.group(1) if found else hashlib.md5(("openskylines:" + rel).encode("utf-8")).hexdigest()
        folder = "folderAsset: yes\n" if os.path.isdir(path) else ""
        text = META.format(guid=guid, folder=folder)
        if text != old:
            with open(meta, "w", encoding="utf-8", newline="\n") as f:
                f.write(text)


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--out", default=DEFAULT_OUT)
    ap.add_argument("--list", action="store_true", help="print each asset's size and triangles")
    args = ap.parse_args()

    assets_dir = os.path.join(args.out, "assets")
    os.makedirs(assets_dir, exist_ok=True)
    wanted = {a["id"] for a in ASSETS}
    if len(wanted) != len(ASSETS):
        sys.exit("duplicate asset ids")
    # Remove assets that no longer exist in the script (and their .meta files).
    for entry in sorted(os.listdir(assets_dir)):
        base = entry[:-5] if entry.endswith(".meta") else entry
        if base not in wanted:
            path = os.path.join(assets_dir, entry)
            shutil.rmtree(path) if os.path.isdir(path) else os.remove(path)

    with open(os.path.join(args.out, "manifest.toml"), "w", encoding="utf-8", newline="\n") as f:
        f.write(MANIFEST)

    for a in ASSETS:
        m = Mesh()
        a["build"](m)
        lo, hi = m.bounds()
        folder = os.path.join(assets_dir, a["id"])
        os.makedirs(folder, exist_ok=True)
        write_glb(m, os.path.join(folder, "model.glb"), a["id"])
        with open(os.path.join(folder, "asset.toml"), "w", encoding="utf-8", newline="\n") as f:
            f.write(asset_toml(a, lo, hi))
        if args.list:
            print(f"{a['id']:28} {hi[0]-lo[0]:6.2f} x {hi[2]-lo[2]:6.2f} x {hi[1]-max(0, lo[1]):6.2f} m  {m.triangles():6d} tris")
    write_metas(args.out)
    print(f"{len(ASSETS)} assets written to {os.path.relpath(args.out, REPO)}")


if __name__ == "__main__":
    main()
