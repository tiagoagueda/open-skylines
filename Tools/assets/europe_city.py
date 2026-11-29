#!/usr/bin/env python3
"""Generates two base-game packs of European assets.

    python3 Tools/assets/europe_city.py [--list]

core.europe-city: more buildings for every zone (small to large), public
services, and more street furniture and trees, so a town does not look the
same on every street. Every growable model must grow on some plot of each
zone group it lists under the default ruleset: the script runs the game's
fit test over every plot size (growth(), with europe_workplaces.py's copy
of PackBuildings.TryFit) and refuses to write one that fits none, except
those in GROWS_NOWHERE.

core.europe-construction: what stands on a building site or a demolition
site: site cabins, a toilet, a skip, an excavator, a long-reach demolition
excavator, a concrete mixer lorry, pallets of bricks, a rebar stack, a
mobile crane and the slewing top of a tower crane. The game draws them on its building and demolition sites
(docs/ASSETS.md, "Building and demolition sites").

Writes Assets/StreamingAssets/Packages/<id>/ for each, the same way as
europe_starter.py: true 1:1 metric scale, sizes measured from the model,
the same bytes on every run. Styles are drawn from across Europe on purpose:
Mediterranean, Central European, Alpine, Nordic, British and Irish, Dutch and
Belgian, and the post-war and modern blocks found everywhere. None copies a
real building. Original work, MIT like the rest of the repository.
"""

import argparse
import os
import shutil
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from lowpoly import Mesh, write_glb  # noqa: E402
from asset_dates import date_lines  # noqa: E402
from europe_starter import REPO, num, quote, write_metas, sills, door  # noqa: E402

PACKS = {
    "core.europe-city": dict(
        name="European city assets",
        description="More homes, shops, offices, industry and farms for every zone, public services, and more street furniture and trees, in styles from across Europe, at true scale.",
        comment="More buildings for every zone, public services, street furniture and trees,\n# in styles from across Europe.",
        category='["buildings", "props"]',
        assets=[]),
    "core.europe-construction": dict(
        name="Building and demolition sites",
        description="Site cabins, plant and materials that stand on building and demolition sites, at true scale.",
        comment="What stands on building and demolition sites: cabins, plant and materials.",
        category='"props"',
        assets=[]),
}
VERSION = "1.0.0"
CITY, SITE = "core.europe-city", "core.europe-construction"


def asset(pack, id, name, description, type, storeys=1, households=0, jobs=0, visitors=0,
          zones=None, basement_levels=1, depth_m=None, footing=None, icon=None, centred_footing=False, recentre=False,
          footing_at=None):
    """Registers a builder in a pack. footing = (width, depth) of what is
    underground; None means the model's own rectangle. centred_footing puts
    the footing on the origin (masts, trees) instead of the model's middle;
    footing_at = (x, z) puts it there (the tower crane's mast)."""
    def wrap(fn):
        PACKS[pack]["assets"].append(dict(
            id=id, name=name, description=description, type=type, zones=zones or [], storeys=storeys,
            households=households, jobs=jobs, visitors=visitors, basement_levels=basement_levels,
            depth_m=depth_m if depth_m is not None else basement_levels * 3.5 + 1.5,
            footing=footing, icon=icon, centred=centred_footing, recentre=recentre, footing_at=footing_at, build=fn))
        return fn
    return wrap


def city(*a, **k):
    # Everything but masts and trees (which stand on their trunk) is centred on its footprint.
    k.setdefault("recentre", not k.get("centred_footing", False))
    return asset(CITY, *a, **k)


def site(*a, **k):
    k.setdefault("recentre", True)
    k.setdefault("basement_levels", 0)
    k.setdefault("depth_m", 0.3)
    return asset(SITE, *a, **k)


def all_sides(m, hw, hd, levels, width, height, spacing, **k):
    for side in ("front", "back", "left", "right"):
        m.windows("window", side, hw, hd, levels, width, height, spacing, **k)


def flat_top(m, w, d, top, mat="concrete_dark", parapet=0.6):
    m.cbox(mat, 0, 0, w + 0.2, d + 0.2, top, top + parapet)


# =============================================================================
# Homes
# =============================================================================

@city("semi-detached-houses", "Semi-detached houses",
      "Two family houses sharing a wall under one hipped roof, as in suburbs from Leeds to Lille.",
      "residential", storeys=2, households=2, zones=["residential"])
def semi_detached(m):
    w, d, st = 14.0, 9.0, 2.8
    hw, hd = w / 2, d / 2
    m.cbox("brick_red", 0, 0, w, d, 0.0, 2 * st)
    m.gable_roof("roof_red", -hw - 0.4, hw + 0.4, -hd - 0.4, hd + 0.4, 2 * st, 3.6, along="x", hip=3.0)
    for s in (-1, 1):
        c = s * 3.5
        m.box("render_cream", c - 1.4, c + 1.4, 0.0, 2 * st - 0.2, hd, hd + 0.7)  # bay
        for y in (0.8, st + 0.8):
            m.box("window", c - 1.0, c + 1.0, y, y + 1.4, hd + 0.68, hd + 0.74)
        door(m, "front", hw, hd, s * 6.0, 1.0, 2.2, "door")
        m.box("brick_red", s * 1.0 - 0.4, s * 1.0 + 0.4, 2 * st + 1.6, 2 * st + 4.0, -0.4, 0.4)
    m.windows("window", "back", hw, hd, sills(0, st, 2), 1.2, 1.3, 3.0, frame="trim_white")


@city("alpine-chalet", "Alpine chalet",
      "A timber house on a stone ground floor with wide eaves and balconies, as in the Alps from Savoy to Tyrol.",
      "residential", storeys=3, households=2, zones=["residential"])
def alpine_chalet(m):
    w, d, st = 12.0, 10.0, 2.8
    hw, hd = w / 2, d / 2
    m.cbox("render_grey", 0, 0, w, d, 0.0, st)
    m.cbox("timber", 0, 0, w, d, st, 2 * st + 0.4)
    m.gable_roof("timber_dark", -hw - 1.8, hw + 1.8, -hd - 1.2, hd + 1.2, 2 * st + 0.4, 3.4, along="z")
    m.cbox("timber", 0, 0, w - 0.2, 0.3, 2 * st + 0.4, 2 * st + 2.8)  # gable boards behind the roof
    for side in ("front", "back"):
        m.windows("window", side, hw, hd, [0.9, st + 0.8], 1.0, 1.2, 2.4, frame="trim_white", shutters="shutter_green")
        m.facade_box("timber_dark", side, hw, hd, -hw - 0.3, hw + 0.3, st + 0.0, st + 0.15, 1.4)
        m.facade_box("timber", side, hw, hd, -hw - 0.3, hw + 0.3, st + 0.15, st + 1.1, 1.4, back=-1.3)
    m.windows("window", "left", hw, hd, [st + 0.8], 1.0, 1.2, 3.0, shutters="shutter_green")
    door(m, "front", hw, hd, 3.6, 1.0, 2.2, "timber_dark")


@city("rowhouses-brick", "Brick row houses",
      "Six narrow post-war brick houses with big windows and front gardens, as in the Netherlands and Belgium.",
      "residential", storeys=3, households=6, zones=["residential"])
def rowhouses_brick(m):
    unit, d, st = 5.4, 10.0, 2.8
    w = 6 * unit
    hw, hd = w / 2, d / 2
    m.cbox("brick_brown", 0, 0, w, d, 0.0, 2 * st)
    m.gable_roof("roof_red", -hw, hw, -hd - 0.2, hd + 0.2, 2 * st, 3.2, along="x")
    for i in range(6):
        c = -hw + unit * (i + 0.5)
        m.box("window", c - 2.2, c + 0.8, 0.6, 2.5, hd - 0.02, hd + 0.06)
        m.box("window", c - 2.2, c + 2.2, st + 0.7, st + 2.2, hd - 0.02, hd + 0.06)
        m.box("door", c + 1.2, c + 2.2, 0.0, 2.3, hd - 0.02, hd + 0.06)
        m.box("window", c - 0.6, c + 0.6, 2 * st + 0.4, 2 * st + 1.4, hd + 0.0, hd + 1.0)  # dormer
        m.box("roof_red", c - 0.8, c + 0.8, 2 * st + 1.4, 2 * st + 1.6, hd - 0.2, hd + 1.1)
        m.box("window", c - 2.2, c + 2.2, 0.4, 2.5, -hd - 0.06, -hd + 0.02)
    for x in [(-hw + unit * k) for k in range(7)]:
        m.box("brick_brown", x - 0.12, x + 0.12, 0.0, 2 * st + 0.2, hd, hd + 0.2)


@city("georgian-townhouse", "Georgian townhouse",
      "A four-storey brick townhouse with tall sash windows and a fanlight door, as in Dublin, Bath and Edinburgh.",
      "residential", storeys=4, households=4, zones=["residential"])
def georgian_townhouse(m):
    w, d, st = 8.0, 14.0, 3.2
    hw, hd = w / 2, d / 2
    top = 4 * st
    m.cbox("brick_red", 0, 0, w, d, 0.0, top)
    m.cbox("render_cream", 0, 0, w + 0.02, d + 0.02, 0.0, 1.0)
    m.cbox("trim_white", 0, 0, w + 0.2, d + 0.2, top - 0.3, top + 0.8)
    m.gable_roof("slate", -hw, hw, -hd + 0.5, hd - 0.5, top + 0.8, 2.2, along="x")
    for x in (-hw + 0.4, hw - 0.4):
        m.box("brick_red", x - 0.4, x + 0.4, top + 0.8, top + 3.6, -1.5, 1.5)
    m.windows("window", "front", hw, hd, [1.4, st + 0.6, 2 * st + 0.7, 3 * st + 0.7], 1.1, 2.0, 2.4, margin=0.6, frame="trim_white")
    m.windows("window", "back", hw, hd, sills(0, st, 4), 1.1, 1.8, 2.4, margin=0.6, frame="trim_white")
    door(m, "front", hw, hd, -2.6, 1.1, 2.4, "blue_paint")
    m.facade_box("glass", "front", hw, hd, -3.15, -2.05, 2.45, 2.95, 0.06)  # fanlight


@city("polykatoikia", "Mediterranean balcony block",
      "Six storeys of flats with deep balconies and awnings over a shop, the post-war block of Athens, Naples and Valencia.",
      "residential", storeys=6, households=12, jobs=4, zones=["residential", "mixed"])
def polykatoikia(m):
    w, d, st, n = 14.0, 18.0, 3.0, 6
    hw, hd = w / 2, d / 2
    top = n * st
    m.cbox("concrete_light", 0, 0, w, d, 0.0, top)
    m.box("glass", -hw + 0.6, hw - 0.6, 0.3, 2.8, hd - 0.02, hd + 0.06)
    for i in range(1, n):
        y = i * st
        m.box("concrete_light", -hw, hw, y - 0.1, y + 0.1, hd, hd + 1.6)
        m.box("trim_white", -hw, hw, y + 0.1, y + 1.0, hd + 1.5, hd + 1.6)
        m.box("window", -hw + 0.8, hw - 0.8, y + 0.3, y + 2.5, hd - 0.02, hd + 0.04)
        m.box("awning_green" if i % 2 else "awning_blue", -hw + 0.4, hw - 0.4, y + 2.3, y + 2.45, hd + 0.3, hd + 1.7)
    for side in ("left", "right", "back"):
        m.windows("window", side, hw, hd, sills(0, st, n)[1:], 1.0, 1.4, 3.2, shutters="trim_white")
    m.cbox("concrete_light", -3.0, -4.0, 4.0, 4.0, top, top + 2.6)  # stair head
    m.box("steel", 1.0, 4.0, top, top + 1.4, 2.0, 4.0)  # water heaters
    m.box("solar", 0.5, 5.0, top + 1.0, top + 1.1, -6.0, -1.0)


@city("point-tower", "Residential tower",
      "A ten-storey point block of flats around a lift core, a skyline marker of post-war estates.",
      "residential", storeys=10, households=40, zones=["residential"], basement_levels=2)
def point_tower(m):
    w, d, st, n = 22.0, 22.0, 2.9, 10
    hw, hd = w / 2, d / 2
    top = n * st
    m.cbox("concrete", 0, 0, w, d, 0.0, top)
    m.cbox("concrete_dark", 0, 0, 8.0, 6.0, top, top + 3.0)
    flat_top(m, w, d, top, parapet=0.8)
    all_sides(m, hw, hd, sills(0, st, n)[1:], 1.6, 1.4, 3.4, frame="concrete_light")
    for side in ("front", "back", "left", "right"):
        for i in range(1, n):
            m.facade_box("concrete_light", side, hw, hd, -hw + 1.0, -hw + 5.0, i * st - 0.1, i * st + 1.0, 1.2)
    door(m, "front", hw, hd, 0.0, 2.4, 2.6, "glass")
    m.facade_box("concrete_dark", "front", hw, hd, -2.5, 2.5, 2.7, 2.9, 2.0)


@city("timber-apartments", "Modern timber apartments",
      "Seven storeys of cross-laminated timber flats with larch cladding and recessed balconies, as now built from Oslo to Vienna.",
      "residential", storeys=7, households=24, jobs=6, zones=["residential"], basement_levels=1)
def timber_apartments(m):
    w, d, st, n = 24.0, 14.0, 3.1, 7
    hw, hd = w / 2, d / 2
    top = n * st
    m.cbox("concrete_dark", 0, 0, w, d, 0.0, st)
    m.cbox("timber", 0, 0, w, d, st, top)
    flat_top(m, w, d, top, mat="zinc", parapet=0.5)
    m.box("glass", -hw + 0.5, hw - 0.5, 0.3, 2.9, hd - 0.02, hd + 0.06)
    for i in range(1, n):
        y = i * st
        for c in (-8.0, 0.0, 8.0):
            m.facade_box("window", "front", hw, hd, c - 2.5, c + 2.5, y + 0.2, y + 2.6, 0.02, back=0.6)
            m.facade_box("glass", "front", hw, hd, c - 2.5, c + 2.5, y + 0.0, y + 1.0, 0.04)
    m.windows("window", "back", hw, hd, sills(0, st, n)[1:], 1.4, 1.8, 3.0)
    for side in ("left", "right"):
        m.windows("window", side, hw, hd, sills(0, st, n)[1:], 1.2, 1.8, 3.4)
    m.box("solar", -9.0, 9.0, top + 0.5, top + 0.7, -4.0, 4.0)


@city("haussmann-block", "Grand boulevard block",
      "A seven-storey stone apartment block with iron balconies and a mansard roof over shops, the boulevard building of Paris, Brussels and Madrid.",
      "residential", storeys=7, households=22, jobs=12, visitors=40, zones=["residential"], basement_levels=1)
def haussmann_block(m):
    w, d, ground, st = 26.0, 16.0, 4.4, 3.2
    hw, hd = w / 2, d / 2
    top = ground + 5 * st
    m.cbox("render_cream", 0, 0, w, d, 0.0, top)
    m.cbox("trim_white", 0, 0, w + 0.3, d + 0.3, ground - 0.3, ground)
    m.cbox("trim_white", 0, 0, w + 0.4, d + 0.4, top - 0.3, top)
    m.mansard("slate", -hw, hw, -hd, hd, top, 4.0, 1.8)
    m.windows("glass", "front", hw, hd, [0.3], 2.6, 3.4, 4.2, margin=1.2)
    for side in ("front", "back", "left", "right"):
        m.windows("window", side, hw, hd, sills(ground, st, 5, 0.3), 1.3, 2.3, 3.0, frame="trim_white")
    for y in (ground + st, ground + 4 * st):  # continuous balconies on the 2nd and 5th floors
        m.facade_box("trim_white", "front", hw, hd, -hw, hw, y - 0.1, y + 0.1, 0.9)
        m.facade_box("iron", "front", hw, hd, -hw, hw, y + 0.1, y + 1.1, 0.9, back=-0.85)
    m.windows("window", "front", hw, hd, [top + 1.0], 1.0, 1.4, 3.0, proud=1.0)


@city("courtyard-block", "Courtyard block",
      "A six-storey block of flats around a green courtyard, with shops on the corners, as in Barcelona, Berlin and Copenhagen.",
      "residential", storeys=6, households=60, jobs=14, visitors=40, zones=["residential"], basement_levels=1)
def courtyard_block(m):
    w, d, wing, st, n = 32.0, 32.0, 11.0, 3.1, 6
    hw, hd = w / 2, d / 2
    top = n * st
    ih = hw - wing
    for x0, x1, z0, z1 in ((-hw, hw, hd - wing, hd), (-hw, hw, -hd, -hd + wing), (-hw, -ih, -ih, ih), (ih, hw, -ih, ih)):
        m.box("render_ochre", x0, x1, 0.0, top, z0, z1)
        m.box("terracotta", x0 - 0.2, x1 + 0.2, top, top + 0.5, z0 - 0.2, z1 + 0.2)
    for side in ("front", "back", "left", "right"):
        m.windows("window", side, hw, hd, sills(0, st, n)[1:], 1.2, 1.8, 3.0, frame="trim_white", shutters="shutter_green")
        m.windows("glass", side, hw, hd, [0.3], 3.0, 2.6, 7.0, margin=2.0)
    m.box("leaf_green", -ih, ih, 0.0, 0.3, -ih, ih)  # courtyard garden
    for x, z in ((-2.2, -1.8), (2.0, 2.2)):
        m.frustum("bark", x, z, 0.25, 0.2, 0.0, 4.0, seg=6)
        m.ellipsoid("leaf_green", x, 6.0, z, 2.8, 2.6, 2.8, seg=8, rings=4)


# =============================================================================
# Shops and services to the public
# =============================================================================

@city("corner-cafe", "Corner café",
      "A café with a terrace awning on the ground floor and two small flats above.",
      "commercial", storeys=2, households=2, jobs=6, visitors=40, zones=["mixed"])
def corner_cafe(m):
    w, d, st = 10.0, 10.0, 3.4
    hw, hd = w / 2, d / 2
    m.cbox("render_ochre", 0, 0, w, d, 0.0, 2 * st)
    m.cbox("trim_white", 0, 0, w + 0.2, d + 0.2, 2 * st, 2 * st + 0.4)
    m.gable_roof("terracotta", -hw - 0.3, hw + 0.3, -hd - 0.3, hd + 0.3, 2 * st + 0.4, 2.4, along="x", hip=2.4)
    for side in ("front", "right"):
        m.facade_box("glass", side, hw, hd, -hw + 0.6, hw - 0.6, 0.3, 2.8, 0.06)
        m.facade_box("awning_red", side, hw, hd, -hw + 0.3, hw - 0.3, 2.9, 3.05, 2.4)
        m.windows("window", side, hw, hd, [st + 0.8], 1.1, 1.5, 2.8, shutters="shutter_green")
    for x in (-2.5, 0.5, 3.0):  # terrace tables
        m.frustum("aluminium", x, hd + 1.2, 0.4, 0.4, 0.72, 0.76, seg=8)
        m.frustum("aluminium", x, hd + 1.2, 0.04, 0.04, 0.0, 0.72, seg=6)


@city("kiosk", "Newspaper kiosk",
      "A small kiosk selling papers, tickets and snacks, a fixture of squares across Europe.",
      "prop", basement_levels=0, depth_m=1.0, icon="store")
def kiosk(m):
    m.frustum("green_paint", 0, 0, 1.6, 1.6, 0.0, 2.6, seg=8)
    m.frustum("glass", 0, 0, 1.62, 1.62, 1.0, 2.2, seg=8)
    m.frustum("green_paint", 0, 0, 1.9, 0.2, 2.6, 3.4, seg=8)
    m.frustum("green_paint", 0, 0, 0.12, 0.0, 3.4, 3.8, seg=8)


@city("petrol-station", "Petrol station",
      "Four pumps under a canopy and a small shop, with fuel tanks buried beneath the forecourt.",
      "commercial", storeys=1, jobs=8, visitors=12, zones=["commercial"], basement_levels=1, depth_m=4.0)
def petrol_station(m):
    w, d = 30.0, 26.0
    hw, hd = w / 2, d / 2
    m.box("concrete_light", -hw, hw, 0.0, 0.1, -hd, hd)
    m.box("concrete_light", -hw + 2, hw - 2, 5.2, 6.2, -1.0, hd - 3.0)  # canopy
    m.box("red_paint", -hw + 1.9, hw - 1.9, 5.6, 6.0, -1.1, hd - 2.9)
    for x in (-8.0, 8.0):
        m.box("steel", x - 0.3, x + 0.3, 0.1, 5.2, 5.0, 5.6)
        for z in (2.0, 8.0):
            m.box("concrete", x - 2.0, x + 2.0, 0.1, 0.3, z - 0.8, z + 0.8)
            for dx in (-1.0, 1.0):
                m.box("paint_white", x + dx - 0.4, x + dx + 0.4, 0.3, 2.0, z - 0.3, z + 0.3)
    m.box("concrete_light", -10.0, 10.0, 0.0, 4.0, -hd + 1.0, -hd + 9.0)  # shop
    m.box("glass", -8.0, 8.0, 0.2, 3.0, -hd + 8.98, -hd + 9.06)
    m.box("red_paint", -10.1, 10.1, 3.4, 4.0, -hd + 0.9, -hd + 9.1)
    m.frustum("steel", hw - 1.0, hd - 1.0, 0.15, 0.15, 0.0, 6.0, seg=6)  # price pylon
    m.box("red_paint", hw - 1.6, hw - 0.4, 3.0, 7.0, hd - 1.15, hd - 0.85)


@city("market-hall", "Market hall",
      "A covered market of iron and glass over brick walls, with stalls inside, as in towns from Barcelona to Budapest.",
      "commercial", storeys=2, jobs=75, visitors=560, zones=["commercial"])
def market_hall(m):
    w, d, h = 38.0, 24.0, 8.0
    hw, hd = w / 2, d / 2
    m.cbox("brick_yellow", 0, 0, w, d, 0.0, h)
    m.gable_roof("zinc", -hw - 0.5, hw + 0.5, -hd - 0.5, hd + 0.5, h, 5.0, along="x")
    m.box("glass", -hw + 1.0, hw - 1.0, h + 3.0, h + 4.6, -2.5, 2.5)  # lantern
    m.gable_roof("zinc", -hw + 0.8, hw - 0.8, -3.0, 3.0, h + 4.6, 1.2, along="x")
    for side in ("front", "back"):
        m.windows("glass", side, hw, hd, [3.2], 2.4, 4.0, 4.0, margin=2.0)
        m.windows("door", side, hw, hd, [0.0], 2.4, 3.0, 8.0, margin=4.0, proud=0.1)
    for side in ("left", "right"):
        m.windows("glass", side, hw, hd, [3.2], 2.4, 4.0, 4.0, margin=2.0)
    m.facade_box("brick_yellow", "front", hw, hd, -5.0, 5.0, h, h + 4.0, 0.3)  # gable front
    m.facade_box("glass", "front", hw, hd, -2.0, 2.0, h + 0.5, h + 3.0, 0.36)


@city("department-store", "Department store",
      "Four floors of shopping behind a stone front with display windows, and two levels of stock rooms and parking below.",
      "commercial", storeys=4, jobs=120, visitors=900, zones=["commercial"], basement_levels=2)
def department_store(m):
    w, d, st, n = 36.0, 20.0, 4.5, 4
    hw, hd = w / 2, d / 2
    top = n * st
    m.cbox("render_cream", 0, 0, w, d, 0.0, top)
    flat_top(m, w, d, top, mat="trim_white", parapet=1.0)
    for side in ("front", "right", "left"):
        m.windows("glass", side, hw, hd, [0.5], 4.0, 3.4, 5.0, margin=1.5)
    for i in range(1, n):
        for side in ("front", "right", "left"):
            half = hw if side == "front" else hd  # each wall's own length
            m.facade_box("window", side, hw, hd, -half + 2.0, half - 2.0, i * st + 1.0, i * st + 3.6, 0.06)
            m.facade_box("render_cream", side, hw, hd, -half + 1.0, half - 1.0, i * st + 3.6, i * st + 4.5, 0.3)
    m.facade_box("awning_blue", "front", hw, hd, -8.0, 8.0, top - 3.0, top - 1.0, 0.3)  # name sign
    m.box("concrete_dark", -hw + 3.0, -hw + 10.0, 0.0, 4.0, -hd - 0.08, -hd + 0.02)  # deliveries
    m.cbox("aluminium", 10.0, -3.0, 14.0, 10.0, top + 1.0, top + 4.0)


@city("hotel", "City hotel",
      "A five-storey hotel of about 60 rooms with a glazed lobby and a canopy over the drop-off.",
      "commercial", storeys=5, jobs=25, visitors=110, zones=["commercial"], basement_levels=1)
def hotel(m):
    w, d, st, n = 30.0, 14.0, 3.1, 5
    hw, hd = w / 2, d / 2
    top = n * st + 1.4
    m.cbox("render_grey", 0, 0, w, d, 0.0, top)
    flat_top(m, w, d, top, parapet=0.8)
    m.box("glass", -hw + 1.0, hw - 1.0, 0.2, 4.2, hd - 0.02, hd + 0.08)
    m.box("concrete_dark", -6.0, 6.0, 4.0, 4.4, hd, hd + 3.0)
    for side in ("front", "back"):
        m.windows("window", side, hw, hd, [4.5 + 0.9 + i * st for i in range(n - 1)], 1.6, 1.6, 4.0, frame="concrete_light")
    for side in ("left", "right"):
        m.windows("window", side, hw, hd, [4.5 + 0.9 + i * st for i in range(n - 1)], 1.0, 1.6, 4.0)
    m.facade_box("awning_red", "left", hw, hd, -4.0, 4.0, top - 4.0, top - 1.0, 0.2)


# =============================================================================
# Offices
# =============================================================================

@city("office-villa", "Small office building",
      "A three-storey office building in a garden, for a practice, an agency or a small firm.",
      "office", storeys=3, jobs=45, visitors=10, zones=["commercial"])
def office_villa(m):
    w, d, st = 16.0, 12.0, 3.4
    hw, hd = w / 2, d / 2
    top = 3 * st
    m.cbox("render_cream", 0, 0, w, d, 0.0, top)
    m.gable_roof("slate", -hw - 0.5, hw + 0.5, -hd - 0.5, hd + 0.5, top, 3.2, along="x", hip=3.0)
    all_sides(m, hw, hd, sills(0, st, 3), 1.3, 1.8, 2.8, frame="trim_white")
    door(m, "front", hw, hd, 0.0, 1.8, 2.8, "glass")
    m.facade_box("trim_white", "front", hw, hd, -1.5, 1.5, 2.9, 3.1, 1.4)


@city("business-park-offices", "Business park offices",
      "A long four-storey office building with a glazed atrium, as on business parks at the edge of town.",
      "office", storeys=4, jobs=260, visitors=20, zones=["commercial"], basement_levels=1)
def business_park(m):
    w, d, st, n = 38.0, 18.0, 3.8, 4
    hw, hd = w / 2, d / 2
    top = n * st
    m.cbox("concrete_light", 0, 0, w, d, 0.0, top)
    flat_top(m, w, d, top, mat="aluminium", parapet=0.6)
    for i in range(n):
        y = i * st + 0.8
        for side in ("front", "back"):
            m.facade_box("glass", side, hw, hd, -hw + 0.8, hw - 0.8, y, y + 2.4, 0.08)
    m.box("glass", -5.0, 5.0, 0.0, top + 1.8, hd - 0.2, hd + 0.6)  # atrium
    m.cbox("aluminium", -11.0, 0.0, 10.0, 8.0, top + 0.6, top + 2.8)
    m.box("solar", 4.0, 17.0, top + 0.6, top + 0.8, -8.0, 8.0)


@city("office-tower", "Office tower",
      "A 23-storey glass office tower of about 1 400 workplaces, with three levels of parking below.",
      "office", storeys=23, jobs=1400, visitors=150, zones=["commercial", "mixed"], basement_levels=3)
def office_tower(m):
    w, d, st, n = 34.0, 30.0, 3.8, 23
    hw, hd = w / 2, d / 2
    top = n * st
    m.cbox("glass", 0, 0, w, d, 0.0, top)
    for i in range(1, n + 1):
        m.cbox("concrete_light", 0, 0, w + 0.1, d + 0.1, i * st - 0.35, i * st)
    for x in (-hw, -hw / 3, hw / 3, hw):
        for side in ("front", "back"):
            m.facade_box("aluminium", side, hw, hd, x - 0.15, x + 0.15, 0.0, top, 0.2)
    m.cbox("concrete_light", 0, 0, w - 8.0, d - 8.0, top, top + 5.0)  # plant crown
    m.cbox("aluminium", 0, 0, w - 6.0, d - 6.0, top + 5.0, top + 5.4)
    m.box("concrete_dark", -6.0, 6.0, 4.4, 4.8, hd, hd + 4.0)


# =============================================================================
# Industry and farming
# =============================================================================

@city("workshop", "Workshop and garage",
      "A small brick workshop with one roller door and a store and office upstairs: a car mechanic, a joiner or a print shop.",
      "industrial", storeys=2, jobs=8, zones=["industrial"])
def workshop(m):
    w, d, h = 14.0, 18.0, 6.0
    hw, hd = w / 2, d / 2
    m.cbox("brick_red", 0, 0, w, d, 0.0, h)
    m.gable_roof("zinc", -hw - 0.2, hw + 0.2, -hd - 0.2, hd + 0.2, h, 1.2, along="z")
    m.box("steel", -4.5, 0.5, 0.0, 3.8, hd - 0.02, hd + 0.08)
    door(m, "front", hw, hd, 3.5, 1.0, 2.2)
    m.facade_box("window", "front", hw, hd, 2.0, 5.0, 2.6, 3.6, 0.06)
    m.windows("window", "left", hw, hd, [2.2], 1.6, 1.4, 3.2)


@city("logistics-warehouse", "Logistics warehouse",
      "A large distribution shed with twelve loading docks along one side and a two-storey office at the corner.",
      "industrial", storeys=1, jobs=90, zones=["industrial"])
def warehouse(m):
    w, d, h = 90.0, 60.0, 12.0
    hw, hd = w / 2, d / 2
    m.cbox("paint_grey", 0, 0, w, d, 0.0, h)
    m.cbox("aluminium", 0, 0, w + 0.2, d + 0.2, h, h + 0.8)
    for i in range(12):
        x = -hw + 12.0 + i * 5.5
        m.box("concrete_dark", x - 1.5, x + 1.5, 0.0, 3.2, hd - 0.02, hd + 0.1)
        m.box("rubber", x - 1.7, x + 1.7, 1.0, 3.6, hd + 0.1, hd + 0.6)
    m.box("concrete_light", hw - 16.0, hw, 0.0, 8.0, hd - 10.0, hd + 0.2)
    m.facade_box("glass", "front", hw, hd, hw - 15.5, hw - 0.5, 1.0, 7.0, 0.3)
    m.box("blue_paint", -hw - 0.1, -hw + 30.0, h - 2.0, h + 0.8, hd - 0.1, hd + 0.15)


@city("sawtooth-factory", "Sawtooth-roofed factory",
      "A brick factory hall under north-light sawtooth roofs with a tall chimney, the classic industrial building of Europe.",
      "industrial", storeys=2, jobs=160, zones=["industrial"])
def sawtooth_factory(m):
    w, d, h = 48.0, 36.0, 8.0
    hw, hd = w / 2, d / 2
    m.cbox("brick_red", 0, 0, w, d, 0.0, h)
    bays = 6
    bay = d / bays
    for i in range(bays):
        z0 = -hd + i * bay
        m.solid("zinc", [(-hw, h, z0), (hw, h, z0), (hw, h, z0 + bay), (-hw, h, z0 + bay), (-hw, h + 3.0, z0 + bay), (hw, h + 3.0, z0 + bay)],
                [(0, 1, 2, 3), (0, 1, 5, 4), (3, 2, 5, 4), (0, 3, 4), (1, 2, 5)])
        m.box("glass", -hw + 0.2, hw - 0.2, h + 0.1, h + 2.8, z0 + bay - 0.12, z0 + bay - 0.04)
    for side in ("front", "back", "left", "right"):
        m.windows("window", side, hw, hd, [2.0], 2.0, 3.6, 4.0, margin=2.0)
    m.box("concrete_dark", -hw + 4.0, -hw + 9.0, 0.0, 4.5, hd - 0.02, hd + 0.1)
    m.frustum("brick_brown", hw - 4.0, -hd + 4.0, 1.4, 0.9, 0.0, 34.0, seg=10)
    m.frustum("iron", hw - 4.0, -hd + 4.0, 1.0, 1.0, 34.0, 34.6, seg=10)


@city("grain-silos", "Grain silos",
      "Four concrete silos with an elevator tower, at a feed mill or grain store.",
      "industrial", storeys=3, jobs=12, zones=["industrial"], basement_levels=1)
def grain_silos(m):
    for x in (-4.5, 4.5):
        for z in (-4.5, 4.5):
            m.frustum("concrete_light", x, z, 4.2, 4.2, 0.0, 26.0, seg=14)
            m.frustum("concrete", x, z, 4.3, 0.6, 26.0, 27.5, seg=14)
    m.box("concrete_light", -2.5, 2.5, 0.0, 33.0, 8.0, 13.0)
    m.box("zinc", -2.8, 2.8, 33.0, 34.0, 7.7, 13.3)
    m.beam("steel", (0, 30.0, 8.0), (0, 27.5, 0.0), 1.2)
    m.box("concrete_dark", -2.0, 2.0, 0.0, 4.0, 12.98, 13.06)


@city("farmhouse", "Farmhouse",
      "A whitewashed farmhouse with a tiled roof, a yard wall and a barn wing, as across rural southern and central Europe.",
      "agricultural", storeys=2, households=1, jobs=3, zones=["agricultural"])
def farmhouse(m):
    m.box("whitewash", -9.0, 3.0, 0.0, 5.8, -4.0, 4.0)
    m.gable_roof("terracotta", -9.4, 3.4, -4.4, 4.4, 5.8, 2.6, along="x")
    m.box("render_cream", 3.0, 11.0, 0.0, 5.0, -4.0, 4.0)  # barn wing
    m.gable_roof("terracotta", 2.8, 11.4, -4.4, 4.4, 5.0, 2.4, along="x")
    m.box("timber_dark", 5.0, 9.0, 0.0, 3.8, 3.98, 4.06)
    for x in (-7.0, -4.0, -1.0):
        m.box("window", x - 0.5, x + 0.5, 0.9, 2.1, 3.98, 4.06)
        m.box("window", x - 0.5, x + 0.5, 3.6, 4.8, 3.98, 4.06)
    m.box("door", 0.6, 1.8, 0.0, 2.3, 3.98, 4.06)
    m.box("whitewash", -11.0, 11.0, 0.0, 1.8, 11.8, 12.2)  # yard wall
    for x in (-11.0, 10.8):
        m.box("whitewash", x, x + 0.2, 0.0, 1.8, 4.0, 12.0)


@city("timber-barn", "Timber barn",
      "A large timber-clad barn for hay and machinery.",
      "agricultural", storeys=1, jobs=2, zones=["agricultural"])
def timber_barn(m):
    w, d, h = 24.0, 14.0, 6.0
    hw, hd = w / 2, d / 2
    m.cbox("timber_dark", 0, 0, w, d, 0.0, h)
    m.gable_roof("zinc", -hw - 0.5, hw + 0.5, -hd - 0.6, hd + 0.6, h, 4.0, along="x")
    m.box("timber", -3.0, 3.0, 0.0, 4.8, hd - 0.02, hd + 0.1)
    m.box("timber", -hw - 0.08, -hw + 0.02, 0.0, 4.8, -3.0, 3.0)


@city("glasshouse", "Glasshouse",
      "A Venlo-type glasshouse of sawtooth glass roofs for vegetables and flowers, as in the Netherlands and Almería.",
      "agricultural", storeys=1, jobs=6, zones=["agricultural"], basement_levels=1, depth_m=2.5)
def glasshouse(m):
    w, d, h = 24.0, 20.0, 5.5
    hw, hd = w / 2, d / 2
    m.cbox("glass", 0, 0, w, d, 0.0, h)
    bays = 6
    bay = w / bays
    for i in range(bays):
        x0 = -hw + i * bay
        m.gable_roof("glass", x0, x0 + bay, -hd, hd, h, 0.9, along="z")
    for x in [(-hw + i * 8.0) for i in range(4)]:
        m.box("aluminium", x - 0.05, x + 0.05, 0.0, h, hd - 0.02, hd + 0.04)
    m.box("concrete_light", -hw - 6.0, -hw, 0.0, 4.0, -6.0, 6.0)  # packing shed


# =============================================================================
# Public services
# =============================================================================

@city("primary-school", "Primary school",
      "A two-storey school of about 300 pupils with classrooms along a corridor, a hall and a playground.",
      "service", storeys=2, jobs=30, visitors=300)
def primary_school(m):
    m.box("brick_yellow", -24.0, 24.0, 0.0, 7.4, -6.0, 6.0)
    flat_top(m, 48.0, 12.0, 7.4, parapet=0.5)
    m.box("brick_yellow", 8.0, 24.0, 0.0, 8.0, -18.0, -6.0)  # hall
    m.box("concrete_dark", 7.9, 24.1, 8.0, 8.5, -18.1, -5.9)
    for side in ("front", "back"):
        m.windows("window", side, 24.0, 6.0, [1.0, 4.6], 2.6, 2.2, 3.2, frame="yellow_paint")
    door(m, "front", 24.0, 6.0, 0.0, 2.4, 2.6, "glass")
    m.box("asphalt", -24.0, 6.0, 0.0, 0.04, -20.0, -7.0)  # playground
    m.box("paint_white", -18.0, -2.0, 0.04, 0.05, -14.0, -13.9)


@city("kindergarten", "Kindergarten",
      "A single-storey nursery for about 80 children, with a garden and a sandpit.",
      "service", storeys=1, jobs=14, visitors=80)
def kindergarten(m):
    w, d, h = 26.0, 14.0, 3.8
    hw, hd = w / 2, d / 2
    m.cbox("render_sage", 0, 0, w, d, 0.0, h)
    m.gable_roof("roof_red", -hw - 0.6, hw + 0.6, -hd - 0.6, hd + 0.6, h, 2.2, along="x")
    m.windows("window", "front", hw, hd, [0.6], 1.8, 2.0, 3.2, frame="yellow_paint")
    m.windows("glass", "back", hw, hd, [0.1], 2.4, 2.6, 3.2)
    door(m, "front", hw, hd, 0.0, 1.6, 2.4, "red_paint")
    m.box("timber", -8.0, -4.0, 0.0, 0.3, -hd - 5.0, -hd - 1.0)  # sandpit
    m.box("yellow_paint", 3.0, 3.2, 0.0, 2.2, -hd - 4.0, -hd - 2.0)


@city("health-centre", "Health centre",
      "A local health centre with family doctors, nurses and a pharmacy.",
      "service", storeys=2, jobs=40, visitors=60)
def health_centre(m):
    w, d, st = 30.0, 16.0, 3.6
    hw, hd = w / 2, d / 2
    m.cbox("paint_white", 0, 0, w, d, 0.0, 2 * st)
    flat_top(m, w, d, 2 * st, mat="concrete_light", parapet=0.5)
    all_sides(m, hw, hd, sills(0, st, 2), 1.6, 1.6, 3.0)
    door(m, "front", hw, hd, 0.0, 2.4, 2.6, "glass")
    m.facade_box("green_paint", "front", hw, hd, -0.5, 0.5, 4.6, 6.6, 0.15)  # cross sign
    m.facade_box("green_paint", "front", hw, hd, -1.0, 1.0, 5.1, 6.1, 0.15)
    m.facade_box("concrete_light", "front", hw, hd, -4.0, 4.0, 2.9, 3.1, 2.0)


@city("hospital", "District hospital",
      "A seven-storey hospital of about 350 beds with a lower clinic wing, a helipad and an emergency entrance.",
      "service", storeys=7, jobs=1600, visitors=350, basement_levels=2)
def hospital(m):
    w, d, st, n = 70.0, 20.0, 3.8, 7
    hw, hd = w / 2, d / 2
    top = n * st
    m.cbox("paint_white", 0, 0, w, d, 0.0, top)
    flat_top(m, w, d, top, mat="concrete_light", parapet=0.6)
    for side in ("front", "back"):
        m.windows("window", side, hw, hd, sills(0, st, n), 2.0, 1.6, 3.4)
    m.box("concrete_light", -hw, hw, 0.0, 2 * st, -hd - 30.0, -hd)  # clinic wing
    for y in (1.0, st + 1.0):  # windows on the wing's own walls: its back and both ends
        for x in [(-hw + 2.0 + i * 3.4) for i in range(20)]:
            m.box("window", x, x + 2.0, y, y + 1.6, -hd - 30.06, -hd - 29.98)
        for z in [(-hd - 28.0 + i * 3.4) for i in range(8)]:
            for x0, x1 in ((-hw - 0.06, -hw + 0.02), (hw - 0.02, hw + 0.06)):
                m.box("window", x0, x1, y, y + 1.6, z, z + 2.0)
    m.frustum("concrete", -20.0, 0.0, 8.0, 8.0, top, top + 1.2, seg=12)  # helipad
    m.frustum("paint_white", -20.0, 0.0, 6.0, 6.0, top + 1.2, top + 1.25, seg=12)
    m.box("concrete_dark", 20.0, 32.0, 4.0, 4.4, hd, hd + 8.0)  # ambulance canopy
    m.facade_box("red_paint", "front", hw, hd, -24.0, -16.0, 4.6, 6.0, 0.2)


@city("fire-station", "Fire station",
      "A fire station with four engine bays, crew quarters and a drill tower.",
      "service", storeys=3, jobs=40)
def fire_station(m):
    w, d, h = 28.0, 20.0, 8.0
    hw, hd = w / 2, d / 2
    m.cbox("brick_red", 0, 0, w, d, 0.0, h)
    flat_top(m, w, d, h, parapet=0.5)
    for i in range(4):
        x = -hw + 4.0 + i * 5.0
        m.box("red_paint", x - 2.0, x + 2.0, 0.0, 4.5, hd - 0.02, hd + 0.08)
    m.windows("window", "front", hw, hd, [5.6], 1.4, 1.6, 2.4, margin=1.0)
    m.box("concrete_light", hw - 7.0, hw - 1.0, 0.0, 19.0, -hd + 1.0, -hd + 7.0)  # drill tower
    for y in (3.0, 7.0, 11.0, 15.0):  # on the drill tower's outer face
        m.box("window", hw - 1.02, hw - 0.94, y, y + 2.0, -hd + 3.3, -hd + 4.7)


@city("police-station", "Police station",
      "A three-storey police station with a public desk and a secure yard behind.",
      "service", storeys=3, jobs=70, visitors=10, basement_levels=1)
def police_station(m):
    w, d, st = 28.0, 16.0, 3.4
    hw, hd = w / 2, d / 2
    top = 3 * st
    m.cbox("render_grey", 0, 0, w, d, 0.0, top)
    flat_top(m, w, d, top, parapet=0.6)
    all_sides(m, hw, hd, sills(0, st, 3), 1.4, 1.6, 2.8, frame="concrete_light")
    door(m, "front", hw, hd, 0.0, 2.4, 2.6, "glass")
    m.facade_box("blue_paint", "front", hw, hd, -4.0, 4.0, 2.8, 3.3, 0.3)
    for x in (-hw, hw):
        m.box("concrete_light", x - 0.2, x + 0.2, 0.0, 2.6, -hd - 14.0, -hd)  # yard wall
    m.box("concrete_light", -hw, hw, 0.0, 2.6, -hd - 14.2, -hd - 14.0)


@city("town-hall", "Town hall",
      "A three-storey town hall around a council chamber, with a clock tower over the entrance.",
      "service", storeys=4, jobs=120, visitors=80, basement_levels=1)
def town_hall(m):
    w, d, st = 36.0, 22.0, 4.2
    hw, hd = w / 2, d / 2
    top = 3 * st
    m.cbox("render_cream", 0, 0, w, d, 0.0, top)
    m.cbox("trim_white", 0, 0, w + 0.4, d + 0.4, top - 0.4, top)
    m.gable_roof("roof_red", -hw - 0.4, hw + 0.4, -hd - 0.4, hd + 0.4, top, 5.0, along="x", hip=5.0)
    all_sides(m, hw, hd, sills(0, st, 3, 1.0), 1.4, 2.4, 3.2, frame="trim_white")
    m.box("render_cream", -3.5, 3.5, 0.0, top + 9.0, hd - 3.0, hd + 1.0)  # tower
    m.box("paint_white", -1.4, 1.4, top + 4.0, top + 6.8, hd + 0.98, hd + 1.08)  # clock face
    m.pyramid_roof("copper_green", -3.9, 3.9, hd - 3.4, hd + 1.4, top + 9.0, 4.0)
    m.box("door", -1.5, 1.5, 0.0, 3.6, hd + 0.98, hd + 1.08)


@city("public-library", "Public library",
      "A modern two-storey library with a glass reading room on the street.",
      "service", storeys=2, jobs=18, visitors=200)
def public_library(m):
    w, d, st = 30.0, 20.0, 4.4
    hw, hd = w / 2, d / 2
    m.cbox("brick_yellow", 0, 0, w, d, 0.0, 2 * st)
    flat_top(m, w, d, 2 * st, mat="zinc", parapet=0.4)
    m.box("glass", -hw + 1.0, hw - 6.0, 0.0, 2 * st - 0.6, hd - 0.1, hd + 4.0)
    m.box("zinc", -hw + 0.8, hw - 5.8, 2 * st - 0.6, 2 * st - 0.2, hd - 0.1, hd + 4.2)
    m.windows("window", "back", hw, hd, [1.0, st + 1.0], 1.2, 2.6, 3.0)
    door(m, "right", hw, hd, 0.0, 2.0, 2.6, "glass")


@city("parish-church", "Parish church",
      "A stone church with a nave of about 300 seats and a bell tower with a spire.",
      "landmark", storeys=1, jobs=2, visitors=300, basement_levels=1, depth_m=3.0)
def parish_church(m):
    m.box("render_grey", -8.0, 8.0, 0.0, 12.0, -16.0, 12.0)
    m.gable_roof("slate", -8.6, 8.6, -16.2, 12.2, 12.0, 7.0, along="z")
    m.box("render_grey", -6.0, 6.0, 0.0, 8.0, -24.0, -16.0)  # choir
    m.gable_roof("slate", -6.4, 6.4, -24.2, -16.0, 8.0, 5.0, along="z")
    m.box("render_grey", -3.5, 3.5, 0.0, 28.0, 12.0, 19.0)  # tower
    m.pyramid_roof("copper_green", -3.8, 3.8, 11.7, 19.3, 28.0, 14.0)
    for x0, x1 in ((-8.06, -7.98), (7.98, 8.06)):  # tall nave windows along both sides
        for z in [(-14.0 + i * 4.5) for i in range(6)]:
            m.box("glass", x0, x1, 3.0, 9.0, z, z + 1.4)
    m.box("door", -1.2, 1.2, 0.0, 4.0, 18.98, 19.06)
    m.box("glass", -1.0, 1.0, 20.0, 23.0, 18.98, 19.06)


@city("sports-hall", "Sports hall",
      "A sports hall for handball, basketball and volleyball with seats for about 500.",
      "service", storeys=2, jobs=10, visitors=500)
def sports_hall(m):
    w, d, h = 46.0, 30.0, 11.0
    hw, hd = w / 2, d / 2
    m.cbox("aluminium", 0, 0, w, d, 0.0, h)
    m.cbox("paint_grey", 0, 0, w + 0.2, d + 0.2, h, h + 1.2)
    m.facade_box("glass", "front", hw, hd, -hw + 1.0, hw - 1.0, 0.2, 3.2, 0.06)
    m.facade_box("glass", "front", hw, hd, -hw + 1.0, hw - 1.0, h - 3.0, h - 0.6, 0.06)
    m.facade_box("glass", "back", hw, hd, -hw + 1.0, hw - 1.0, h - 3.0, h - 0.6, 0.06)
    m.box("blue_paint", -12.0, 12.0, 4.0, 6.0, hd - 0.02, hd + 0.2)
    door(m, "front", hw, hd, 0.0, 3.0, 2.6, "glass")


# =============================================================================
# Street furniture, play and trees
# =============================================================================

@city("fountain", "Fountain",
      "A round stone fountain with a basin and a central column, for a square or a park.",
      "prop", basement_levels=0, depth_m=1.5, icon="droplet")
def fountain(m):
    m.frustum("render_grey", 0, 0, 4.0, 4.0, 0.0, 0.6, seg=16)
    m.frustum("glass", 0, 0, 3.7, 3.7, 0.6, 0.62, seg=16)
    m.frustum("render_grey", 0, 0, 0.5, 0.4, 0.6, 2.2, seg=8)
    m.frustum("render_grey", 0, 0, 1.4, 0.6, 2.2, 2.5, seg=10)
    m.frustum("glass", 0, 0, 0.12, 0.05, 2.5, 3.4, seg=6)


@city("playground", "Playground",
      "A small playground with a swing, a slide and a climbing frame on safety surfacing.",
      "prop", basement_levels=0, depth_m=0.6, icon="smile")
def playground(m):
    m.box("rubber", -7.0, 7.0, 0.0, 0.05, -5.0, 5.0)
    for x in (-5.5, -2.5):  # swing frame
        m.beam("steel", (x, 0.05, -1.0), (x, 2.4, 0.0), 0.08)
        m.beam("steel", (x, 0.05, 1.0), (x, 2.4, 0.0), 0.08)
    m.box("steel", -5.6, -2.4, 2.35, 2.45, -0.05, 0.05)
    for x in (-4.6, -3.4):
        m.box("rubber", x - 0.25, x + 0.25, 0.45, 0.5, -0.12, 0.12)
    m.box("timber", 1.0, 3.0, 0.0, 1.5, -1.0, 1.0)  # slide tower
    m.box("red_paint", 1.0, 3.0, 1.5, 2.6, -1.0, -0.9)
    m.solid("yellow_paint", [(3.0, 1.5, -0.4), (3.0, 1.5, 0.4), (6.0, 0.3, -0.4), (6.0, 0.3, 0.4),
                             (3.0, 1.6, -0.4), (3.0, 1.6, 0.4), (6.0, 0.4, -0.4), (6.0, 0.4, 0.4)],
            [(0, 1, 3, 2), (4, 5, 7, 6), (0, 1, 5, 4), (2, 3, 7, 6), (0, 2, 6, 4), (1, 3, 7, 5)])
    m.box("timber", -1.0, 1.0, 0.0, 0.25, 2.5, 4.0)  # sandbox
    m.box("blue_paint", -6.0, -2.0, 0.0, 1.2, 3.0, 3.2)  # climbing frame
    for x in (-6.0, -4.0, -2.0):
        m.box("blue_paint", x - 0.05, x + 0.05, 0.0, 1.8, 2.5, 3.7)


@city("picnic-table", "Picnic table",
      "A timber picnic table with fixed benches, seats six.",
      "prop", basement_levels=0, depth_m=0.3, icon="utensils")
def picnic_table(m):
    m.box("timber", -1.0, 1.0, 0.72, 0.78, -0.4, 0.4)
    for z in (-0.75, 0.75):
        m.box("timber", -1.0, 1.0, 0.42, 0.46, z - 0.15, z + 0.15)
    for x in (-0.8, 0.8):
        m.beam("timber", (x, 0.0, -0.9), (x, 0.74, 0.0), 0.08)
        m.beam("timber", (x, 0.0, 0.9), (x, 0.74, 0.0), 0.08)


@city("planter", "Street planter",
      "A concrete planter box with shrubs, used to green a square or calm traffic.",
      "prop", basement_levels=0, depth_m=0.3, icon="flower")
def planter(m):
    m.box("concrete", -1.0, 1.0, 0.0, 0.6, -0.5, 0.5)
    m.box("bark", -0.9, 0.9, 0.6, 0.62, -0.4, 0.4)
    for x in (-0.5, 0.5):
        m.ellipsoid("leaf_green", x, 1.0, 0.0, 0.5, 0.45, 0.4, seg=7, rings=4)


@city("traffic-signal", "Traffic signal",
      "A three-aspect traffic light on a post with a push button for pedestrians.",
      "prop", basement_levels=0, depth_m=1.0, footing=(0.6, 0.6), centred_footing=True, icon="traffic-cone")
def traffic_signal(m):
    m.frustum("iron", 0, 0, 0.08, 0.07, 0.0, 3.6, seg=8)
    m.box("iron", -0.18, 0.18, 2.4, 3.5, 0.08, 0.36)
    for y, mat in ((3.25, "red_paint"), (2.95, "yellow_paint"), (2.65, "green_paint")):
        m.frustum(mat, 0, 0.37, 0.1, 0.1, y - 0.1, y + 0.1, seg=8)
    m.box("yellow_paint", -0.08, 0.08, 1.0, 1.3, 0.07, 0.17)


@city("statue", "Statue on a plinth",
      "A bronze figure on a stone plinth, for the middle of a square.",
      "prop", basement_levels=0, depth_m=1.5, icon="landmark")
def statue(m):
    m.box("render_grey", -1.5, 1.5, 0.0, 0.4, -1.5, 1.5)
    m.box("render_grey", -1.0, 1.0, 0.4, 2.8, -1.0, 1.0)
    m.box("render_grey", -1.2, 1.2, 2.8, 3.1, -1.2, 1.2)
    m.frustum("copper_green", 0, 0, 0.35, 0.3, 3.1, 4.1, seg=8)
    m.frustum("copper_green", 0, 0, 0.32, 0.22, 4.1, 4.9, seg=8)
    m.ellipsoid("copper_green", 0, 5.1, 0, 0.16, 0.2, 0.16, seg=8, rings=4)
    m.beam("copper_green", (0.25, 4.7, 0), (0.6, 5.5, 0.2), 0.12)


@city("hedge", "Hedge",
      "A clipped hedge, 4 m long, to line a garden or a car park.",
      "prop", basement_levels=0, depth_m=0.5, icon="fence")
def hedge(m):
    m.box("leaf_dark", -2.0, 2.0, 0.0, 1.4, -0.4, 0.4)


@city("tree-oak", "English oak",
      "A broad oak of parks and fields across Europe. About 20 m.",
      "prop", basement_levels=0, depth_m=2.0, footing=(3.0, 3.0), centred_footing=True, icon="trees")
def tree_oak(m):
    m.frustum("bark", 0, 0, 0.5, 0.35, 0.0, 5.0, seg=8)
    m.beam("bark", (0, 4.5, 0), (3.0, 8.0, 0.5), 0.35)
    m.beam("bark", (0, 4.5, 0), (-2.8, 8.5, -0.8), 0.35)
    m.ellipsoid("leaf_dark", 0, 12.0, 0, 7.5, 7.0, 7.0, seg=10, rings=5)
    m.ellipsoid("leaf_green", 3.5, 13.5, 1.5, 4.0, 4.0, 4.0)
    m.ellipsoid("leaf_green", -3.5, 14.0, -1.5, 4.0, 4.5, 4.0)


@city("tree-lime", "Lime tree",
      "A tall, rounded lime (linden), the avenue and village-square tree of Central Europe. About 18 m.",
      "prop", basement_levels=0, depth_m=1.5, footing=(3.0, 3.0), centred_footing=True, icon="trees")
def tree_lime(m):
    m.frustum("bark", 0, 0, 0.35, 0.22, 0.0, 7.0, seg=7)
    m.ellipsoid("leaf_green", 0, 12.0, 0, 4.6, 6.2, 4.6, seg=9, rings=6)
    m.ellipsoid("leaf_light", 1.2, 14.0, 0.8, 2.6, 3.2, 2.6)


@city("tree-olive", "Olive tree",
      "A gnarled olive tree of Mediterranean groves and squares. About 6 m.",
      "prop", basement_levels=0, depth_m=1.2, footing=(2.0, 2.0), centred_footing=True, icon="trees")
def tree_olive(m):
    m.beam("bark", (0, 0, 0), (0.4, 1.8, 0.2), 0.45)
    m.beam("bark", (0.4, 1.6, 0.2), (1.5, 3.2, 0.3), 0.25)
    m.beam("bark", (0.4, 1.6, 0.2), (-1.0, 3.0, -0.4), 0.25)
    m.ellipsoid("leaf_olive", 0.2, 4.2, 0, 3.0, 1.8, 2.8, seg=9, rings=4)
    m.ellipsoid("leaf_olive", 1.6, 4.0, 0.6, 1.6, 1.4, 1.6, seg=7, rings=4)


@city("tree-palm", "Canary Island date palm",
      "A tall palm with a crown of fronds, planted along Mediterranean promenades. About 14 m.",
      "prop", basement_levels=0, depth_m=1.5, footing=(2.0, 2.0), centred_footing=True, icon="palmtree")
def tree_palm(m):
    m.frustum("bark_plane", 0, 0, 0.45, 0.4, 0.0, 11.0, seg=8)
    m.ellipsoid("bark_plane", 0, 11.2, 0, 0.7, 0.8, 0.7, seg=8, rings=4)
    import math
    for i in range(10):
        a = 2 * math.pi * i / 10
        tip = (4.5 * math.cos(a), 10.6 + (0.6 if i % 2 else 0.0), 4.5 * math.sin(a))
        m.beam("leaf_green", (0, 11.8, 0), (tip[0] * 0.5, 13.4, tip[2] * 0.5), 0.35)
        m.beam("leaf_green", (tip[0] * 0.5, 13.4, tip[2] * 0.5), tip, 0.3)


@city("tree-poplar", "Lombardy poplar",
      "A column-shaped poplar lining country roads and canals. About 25 m.",
      "prop", basement_levels=0, depth_m=1.5, footing=(2.0, 2.0), centred_footing=True, icon="tree-pine")
def tree_poplar(m):
    m.frustum("bark", 0, 0, 0.3, 0.2, 0.0, 3.0, seg=6)
    m.ellipsoid("leaf_green", 0, 14.0, 0, 2.2, 11.0, 2.2, seg=8, rings=7)


# =============================================================================
# Building and demolition sites (core.europe-construction)
# =============================================================================

@site("site-cabin", "Site cabin",
      "A steel site office and welfare cabin, 6 m long, on blocks.",
      "prop", icon="container")
def site_cabin(m):
    m.box("concrete", -2.9, 2.9, 0.0, 0.15, -1.1, 1.1)
    m.box("paint_white", -3.0, 3.0, 0.15, 2.75, -1.2, 1.2)
    m.box("blue_paint", -3.05, 3.05, 2.75, 2.85, -1.25, 1.25)
    for x in (-1.6, 1.6):
        m.box("window", x - 0.6, x + 0.6, 1.1, 2.0, 1.18, 1.24)
    m.box("door", -0.45, 0.45, 0.15, 2.2, 1.18, 1.24)
    m.box("steel", -0.6, 0.6, 0.0, 0.15, 1.2, 1.8)


@site("site-toilet", "Portable toilet",
      "A portable toilet cabin.",
      "prop", icon="container")
def site_toilet(m):
    m.box("blue_paint", -0.6, 0.6, 0.0, 2.3, -0.6, 0.6)
    m.box("paint_white", -0.62, 0.62, 2.3, 2.45, -0.62, 0.62)
    m.box("door", -0.45, 0.45, 0.1, 2.1, 0.6, 0.64)


@site("skip", "Builders' skip",
      "An open 8 m³ skip for rubble and waste.",
      "prop", icon="trash-2")
def skip(m):
    m.taper("yellow_paint", 1.7, 1.8, 0.0, 1.6, -1.1, 1.1, -1.9, 1.9)
    m.box("gravel", -0.8, 0.8, 1.45, 1.55, -1.7, 1.7)


@site("excavator", "Tracked excavator",
      "A 20-tonne tracked excavator with its arm and bucket lowered.",
      "prop", icon="shovel")
def excavator(m):
    for x in (-1.1, 1.1):
        m.box("rubber", x - 0.3, x + 0.3, 0.0, 0.9, -2.3, 2.3)
    m.box("paint_grey", -0.8, 0.8, 0.9, 1.2, -0.8, 0.8)
    m.box("yellow_paint", -1.4, 1.4, 1.2, 2.2, -1.8, 1.0)  # body and counterweight
    m.box("yellow_paint", 0.2, 1.3, 2.2, 3.1, 0.0, 1.0)  # cab
    m.box("window", 0.25, 1.32, 2.4, 3.0, 0.98, 1.04)
    m.beam("yellow_paint", (-0.4, 1.8, 0.8), (-0.4, 4.4, 3.6), 0.45)  # boom
    m.beam("yellow_paint", (-0.4, 4.4, 3.6), (-0.4, 1.0, 5.6), 0.32)  # stick
    m.taper("iron", 0.9, 0.9, 0.0, 1.0, 5.2, 6.2, 5.2, 5.8, cx=-0.4)  # bucket


@site("demolition-excavator", "Long-reach demolition excavator",
      "A heavy excavator with a 20 m demolition arm and a crusher jaw, for taking buildings down floor by floor.",
      "prop", icon="hammer")
def demolition_excavator(m):
    for x in (-1.5, 1.5):
        m.box("rubber", x - 0.4, x + 0.4, 0.0, 1.1, -2.8, 2.8)
    m.box("paint_grey", -1.0, 1.0, 1.1, 1.4, -1.0, 1.0)
    m.box("yellow_paint", -1.6, 1.6, 1.4, 2.6, -2.4, 1.2)
    m.box("yellow_paint", 0.3, 1.5, 2.6, 3.6, 0.0, 1.2)
    m.box("window", 0.35, 1.52, 2.8, 3.4, 1.18, 1.24)
    m.beam("yellow_paint", (-0.5, 2.2, 1.0), (-0.5, 15.0, 6.0), 0.6)
    m.beam("yellow_paint", (-0.5, 15.0, 6.0), (-0.5, 21.0, 8.0), 0.45)
    m.beam("yellow_paint", (-0.5, 21.0, 8.0), (-0.5, 17.0, 9.5), 0.4)
    m.taper("iron", 0.6, 0.9, 15.4, 17.0, 9.0, 10.2, 9.2, 9.9, cx=-0.5)  # crusher


@site("mixer-lorry", "Concrete mixer lorry",
      "A four-axle lorry with a 9 m³ mixer drum.",
      "prop", icon="truck")
def mixer_lorry(m):
    for z in (-3.6, -2.2, 1.2, 2.6):
        for x in (-1.05, 1.05):
            m.wheel("tyre", x, 0.5, z, 0.5, 0.4)
    m.box("paint_grey", -1.0, 1.0, 0.7, 1.1, -4.5, 3.4)
    m.box("paint_orange", -1.25, 1.25, 0.9, 3.3, 2.0, 4.5)  # cab
    m.box("window", -1.1, 1.1, 2.2, 3.0, 4.48, 4.54)
    m.tube("paint_white", (0, 1.9, 1.6), (0, 3.0, -4.3), 1.2, 0.8, seg=12)
    m.box("paint_grey", -0.3, 0.3, 1.1, 2.0, -4.6, -4.0)


@site("brick-pallets", "Pallets of bricks",
      "Four pallets of bricks and blocks ready for the bricklayers.",
      "prop", icon="boxes")
def brick_pallets(m):
    for i, (x, z) in enumerate(((-0.6, -0.6), (0.6, -0.6), (-0.6, 0.6), (0.6, 0.6))):
        m.box("timber", x - 0.55, x + 0.55, 0.0, 0.15, z - 0.55, z + 0.55)
        m.box("brick_red" if i % 2 == 0 else "concrete_light", x - 0.5, x + 0.5, 0.15, 1.05, z - 0.5, z + 0.5)


@site("rebar-stack", "Rebar and formwork",
      "Bundles of reinforcing bars on timber bearers, with stacked formwork panels.",
      "prop", icon="layers")
def rebar_stack(m):
    for z in (-2.5, 0.0, 2.5):
        m.box("timber", -1.0, 1.0, 0.0, 0.12, z - 0.1, z + 0.1)
    for x in (-0.6, 0.0, 0.6):
        m.box("iron", x - 0.2, x + 0.2, 0.12, 0.42, -3.0, 3.0)
    m.box("yellow_paint", 1.4, 2.4, 0.0, 1.2, -1.25, 1.25)


@site("mobile-crane", "Mobile crane",
      "A four-axle all-terrain crane with its telescopic boom raised, for small buildings that need no tower crane.",
      "prop", icon="construction")
def mobile_crane(m):
    for z in (-3.5, -2.0, 1.5, 3.0):
        for x in (-1.1, 1.1):
            m.wheel("tyre", x, 0.6, z, 0.6, 0.5)
    m.box("yellow_paint", -1.25, 1.25, 0.8, 1.8, -5.5, 5.5)
    m.box("paint_grey", 0.2, 1.25, 1.8, 3.1, 4.0, 5.5)  # driving cab
    for x in (-2.6, 2.6):  # outriggers
        for z in (-4.8, 4.0):
            m.box("paint_grey", min(x, 0.0), max(x, 0.0), 0.9, 1.2, z - 0.2, z + 0.2)
            m.box("paint_grey", x - 0.3, x + 0.3, 0.0, 0.9, z - 0.3, z + 0.3)
    m.box("yellow_paint", -1.0, 1.0, 1.8, 3.0, -3.5, 0.0)  # superstructure
    m.beam("yellow_paint", (0, 2.6, -1.0), (0, 22.0, 9.0), 0.9)
    m.beam("iron", (0, 22.0, 9.0), (0, 6.0, 9.0), 0.04)  # hook rope
    m.box("iron", -0.25, 0.25, 5.5, 6.0, 8.75, 9.25)


# The tower crane is only its slewing top: the game draws the lattice mast
# under it to the height the building needs (BuildingMeshBuilder.AddSite) and
# stands this model on the mast's top. Its parts are named nodes the game
# moves itself (BuildingPresenter.DrawCranes), declared with the `use` driver
# so that anything else drawing the model shows it at rest:
#   slewing   the whole top, about the mast's axis (its node's origin)
#   carriage  (inside slewing) the trolley, running along the jib (+Z)
#   rope      (inside carriage) the hoist ropes, modelled 1 m long down from
#             the node's origin: the game stretches them to the hook's depth
#   hook      (inside carriage) the hook block, at the ropes' foot
# The points say where the mast's axis is, where the trolley is drawn and how
# far out along the jib it may run.
CRANE_AXIS_Z = -18.0   # the mast's axis, so the model's bounds are centred on the origin
CRANE_JIB = 51.0       # jib tip from the axis
CRANE_CHORD = 3.2      # the jib's bottom chords above the mast's top
CRANE_TROLLEY = 20.0   # where the trolley is drawn, out from the axis
CRANE_RUN = 48.0       # the furthest the trolley runs out

ANIMATION_CRANE = (
    '\n[animation]\nparts = ["slewing:use", "carriage:use", "rope:use", "hook:use"]\n'
    '\n[animation-points]\n'
    f'mast = [0.0, 0.0, {num(CRANE_AXIS_Z)}]\n'
    f'trolley = [0.0, {num(CRANE_CHORD)}, {num(CRANE_AXIS_Z + CRANE_TROLLEY)}]\n'
    f'jib-tip = [0.0, {num(CRANE_CHORD)}, {num(CRANE_AXIS_Z + CRANE_RUN)}]\n')


@site("tower-crane", "Tower crane",
      "The slewing top of a tower crane: a 50 m lattice jib, the counter-jib with its concrete counterweights, the tower head, the driver's cab, and the trolley and hook.",
      "prop", icon="construction", recentre=False, footing=(2.0, 2.0), footing_at=(0.0, CRANE_AXIS_Z))
def tower_crane(m):
    s = m.child("slewing", (0.0, 0.0, CRANE_AXIS_Z))
    y0, h = CRANE_CHORD, 1.8                                                # jib chords: bottom, height
    s.frustum("paint_grey", 0.0, 0.0, 1.3, 1.3, 0.0, 0.6, seg=12)          # slewing ring
    s.box("yellow_paint", -1.3, 1.3, 0.6, 2.0, -2.0, 2.0)                  # slewing platform
    s.box("yellow_paint", -1.1, 1.1, 2.0, y0 + h, -2.0, 1.2)               # jib heel
    # The driver's cab beside the mast, on the crane's right (glTF -X).
    s.box("paint_white", -2.9, -1.3, 0.8, 3.0, 0.4, 2.4)
    s.box("glass", -2.85, -1.35, 1.8, 2.8, 2.4, 2.45)
    s.box("glass", -2.95, -2.9, 1.8, 2.8, 0.6, 2.2)
    # The jib: a triangular lattice, two bottom chords (the trolley's rails) and a top chord.
    for x in (-0.9, 0.9):
        s.beam("yellow_paint", (x, y0, 1.2), (x, y0, CRANE_JIB), 0.22)
    s.beam("yellow_paint", (0.0, y0 + h, 1.2), (0.0, y0 + h, CRANE_JIB - 1.5), 0.22)
    z = 1.2
    while z + 3.0 <= CRANE_JIB - 1.0:
        for x in (-0.9, 0.9):
            s.beam("yellow_paint", (x, y0, z), (0.0, y0 + h, z + 1.5), 0.12)
            s.beam("yellow_paint", (0.0, y0 + h, z + 1.5), (x, y0, z + 3.0), 0.12)
        s.beam("yellow_paint", (-0.9, y0, z + 3.0), (0.9, y0, z + 3.0), 0.1)
        z += 3.0
    s.taper("yellow_paint", 2.0, 0.4, y0 - 0.1, y0 + h, CRANE_JIB - 1.5, CRANE_JIB, CRANE_JIB - 1.5, CRANE_JIB - 1.2)  # jib nose
    # The tower head over the axis, and the pendants down to the jib and the counter-jib.
    apex = y0 + h + 9.0
    s.taper("yellow_paint", 2.2, 0.5, y0 + h, apex, -1.6, 1.6, -0.25, 0.25)
    s.box("red_paint", -0.2, 0.2, apex, apex + 0.3, -0.2, 0.2)             # obstruction light
    for zt in (20.0, 36.0):
        s.beam("steel", (0.0, apex - 0.2, 0.2), (0.0, y0 + h, zt), 0.08)
    for x in (-0.9, 0.9):
        s.beam("steel", (x * 0.2, apex - 0.2, -0.2), (x, y0 + 0.7, -14.0), 0.08)
    # The counter-jib: two girders with a walkway and handrails, the hoist winch and the counterweights.
    for x in (-0.9, 0.9):
        s.box("yellow_paint", x - 0.12, x + 0.12, y0, y0 + 0.7, -15.0, -2.0)
        s.beam("steel", (x * 1.1, y0 + 1.6, -15.0), (x * 1.1, y0 + 1.6, -2.0), 0.05)
        for zp in (-14.8, -10.5, -6.3, -2.2):
            s.box("steel", x * 1.1 - 0.03, x * 1.1 + 0.03, y0 + 0.7, y0 + 1.6, zp - 0.03, zp + 0.03)
    s.box("steel", -0.8, 0.8, y0 + 0.62, y0 + 0.7, -15.0, -2.0)            # walkway
    s.box("paint_grey", -0.7, 0.7, y0 + 0.7, y0 + 1.7, -8.4, -6.4)          # hoist winch
    s.tube("iron", (-0.6, y0 + 1.2, -5.6), (0.6, y0 + 1.2, -5.6), 0.45, 0.45, seg=10)  # rope drum
    for i in range(4):
        z0 = -14.8 + i * 0.95
        s.box("concrete", -1.2, 1.2, y0 - 2.2, y0 + 0.6, z0, z0 + 0.9)    # counterweight blocks
    # The trolley on the jib's bottom chords, with its ropes and the hook block.
    c = s.child("carriage", (0.0, y0, CRANE_TROLLEY))
    c.box("yellow_paint", -1.1, 1.1, -0.6, -0.11, -1.0, 1.0)
    for x in (-0.9, 0.9):
        c.box("paint_grey", x - 0.1, x + 0.1, -0.3, -0.11, -0.8, 0.8)      # wheels on the chords
    r = c.child("rope", (0.0, -0.6, 0.0))
    for x in (-0.25, 0.25):
        r.box("iron", x - 0.025, x + 0.025, -1.0, 0.0, -0.025, 0.025)
    k = c.child("hook", (0.0, -1.6, 0.0))
    k.box("yellow_paint", -0.4, 0.4, -0.7, 0.0, -0.2, 0.2)                 # hook block
    k.box("paint_black", -0.41, 0.41, -0.45, -0.3, -0.21, 0.21)
    k.box("iron", -0.06, 0.06, -1.1, -0.7, -0.06, 0.06)                   # the hook
    k.box("iron", -0.06, 0.06, -1.15, -1.05, -0.06, 0.3)


# =============================================================================
# Writing
# =============================================================================

def footprint(a, lo, hi):
    if not a["footing"]:
        return [(lo[0], lo[2]), (hi[0], lo[2]), (hi[0], hi[2]), (lo[0], hi[2])]
    fw, fd = a["footing"]
    cx, cz = a.get("footing_at") or ((0.0, 0.0) if a["centred"] else ((lo[0] + hi[0]) / 2, (lo[2] + hi[2]) / 2))
    return [(cx - fw / 2, cz - fd / 2), (cx + fw / 2, cz - fd / 2), (cx + fw / 2, cz + fd / 2), (cx - fw / 2, cz + fd / 2)]


# Living animations (docs/ASSETS.md, "Animation keys in asset.toml"): the
# fountain's jet runs in opening hours from the top of its column.
ANIMATION = {
    "fountain": '\n[animation]\nliving = ["water:jet:hours"]\n\n[animation-points]\njet = [0.0, 2.5, 0.0]\n',
}
# The tower crane's moving parts and points (see tower_crane above).
ANIMATION["tower-crane"] = ANIMATION_CRANE


def asset_toml(a, lo, hi, script):
    width, depth, height = hi[0] - lo[0], hi[2] - lo[2], hi[1] - max(0.0, lo[1])
    lines = [
        "# OpenSkylines asset. Lengths in metres, model axes (+Y up, front faces +Z). See docs/ASSETS.md.",
        f"# Generated by {script}: change the script, not this file.",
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
    ] + ([f"icon = {quote(a['icon'])}"] if a["icon"] else []) + (
        # Offered by the props menu whatever its type (issue #618).
        ["props_menu = true"] if a.get("props_menu") else []
    ) + (
        [f"season = {quote(a['season'])}", f"variant_of = {quote(a['variant_of'])}"] if a.get("variant_of") else []
    ) + date_lines(a["id"]) + [
        "",
        "[capacity]",
        f"households = {a['households']}",
        f"jobs = {a['jobs']}",
        f"visitors = {a['visitors']}",
        "",
        "[underground]",
        f"basement_levels = {a['basement_levels']}",
        f"depth_m = {num(a['depth_m'])}",
        "footprint = [" + ", ".join(f"[{num(x)}, {num(z)}]" for x, z in footprint(a, lo, hi)) + "]",
        "",
    ]
    return "\n".join(lines)


def manifest(pack_id, pack):
    return f"""# {pack['comment']}
# Generated by Tools/assets/europe_city.py; see docs/ASSETS.md.
id = "{pack_id}"
name = "{pack['name']}"
description = "{pack['description']}"
author = "OpenSkylines"
version = "{VERSION}"
game = ">=0.1"
kind = ["assets"]
category = {pack['category']}
"""


def recentre(m):
    """Moves a model across the ground so the middle of its bounds is on the
    origin (plant with an arm out front sits on its plot like a building)."""
    lo, hi = m.bounds()
    dx, dz = (lo[0] + hi[0]) / 2, (lo[2] + hi[2]) / 2
    for pos, _, _ in m.parts.values():
        pos[:] = [(round(x - dx, 4), y, round(z - dz, 4)) for x, y, z in pos]


# Growables the default ruleset has no zone for yet, and why. Everything else
# must grow on some plot of every zone group it lists (issue #30).
GROWS_NOWHERE = {
    "office-tower": "no zone of the default rules allows a mainly office building over 25 m; "
                    "it waits for a high-rise business zone",
}


def growth(a, w, d, h):
    """For each default-ruleset zone of the model's groups, the share of plot
    sizes it grows on: the game's own test (PackBuildings.TryFit with parking),
    as europe_workplaces.py runs it, over every plot size in 1 m steps, plus
    in zones of attached buildings the plot cut to the model's own width."""
    from europe_workplaces import ZONES, fits  # here: that module imports this one
    result = {}
    for zid, zone in ZONES.items():
        if zone["group"] not in a["zones"]:
            continue
        f0, f1, d0, d1 = zone["plot"]
        frontages = list(range(f0, f1 + 1))
        if zone["set"][1] < 0.5 and w <= f1:
            frontages.append(w)  # Plots.FrontageFor cuts attached plots to the models' widths
        total = ok = 0
        for frontage in frontages:
            for depth in range(d0, d1 + 1):
                total += 1
                ok += fits(a, w, d, h, zone, frontage, depth)
        result[zid] = ok / total
    return result


def refuse_what_never_grows(pack):
    """Stops before writing when a growable model fits no plot of a zone group it lists."""
    from europe_workplaces import ZONES
    refused = []
    for a in pack["assets"]:
        if a["type"] not in ("residential", "commercial", "office", "industrial", "agricultural") or a["id"] in GROWS_NOWHERE:
            continue
        m = Mesh()
        a["build"](m)
        if a["recentre"]:
            recentre(m)
        lo, hi = m.bounds()
        w, d, h = hi[0] - lo[0], hi[2] - lo[2], hi[1] - max(0.0, lo[1])
        share = growth(a, w, d, h)
        for group in a["zones"]:
            if not any(v > 0 for z, v in share.items() if ZONES[z]["group"] == group):
                refused.append(f"{a['id']}: {w:.1f} x {d:.1f} x {h:.1f} m, {a['storeys']} storeys, "
                               f"fits no plot of the '{group}' zones under the default rules")
    if refused:
        sys.exit("\n".join(refused))


def write_pack(pack_id, pack, out, listing):
    assets_dir = os.path.join(out, "assets")
    os.makedirs(assets_dir, exist_ok=True)
    wanted = {a["id"] for a in pack["assets"]}
    if len(wanted) != len(pack["assets"]):
        sys.exit(f"{pack_id}: duplicate asset ids")
    refuse_what_never_grows(pack)
    for entry in sorted(os.listdir(assets_dir)):
        base = entry[:-5] if entry.endswith(".meta") else entry
        if base not in wanted:
            path = os.path.join(assets_dir, entry)
            shutil.rmtree(path) if os.path.isdir(path) else os.remove(path)
    with open(os.path.join(out, "manifest.toml"), "w", encoding="utf-8", newline="\n") as f:
        f.write(manifest(pack_id, pack))
    for a in pack["assets"]:
        m = Mesh()
        a["build"](m)
        if a["recentre"]:
            recentre(m)
        lo, hi = m.bounds()
        folder = os.path.join(assets_dir, a["id"])
        os.makedirs(folder, exist_ok=True)
        write_glb(m, os.path.join(folder, "model.glb"), a["id"])
        with open(os.path.join(folder, "asset.toml"), "w", encoding="utf-8", newline="\n") as f:
            f.write(asset_toml(a, lo, hi, "Tools/assets/europe_city.py") + ANIMATION.get(a["id"], ""))
        if listing:
            grows = ""
            if a["zones"]:
                share = growth(a, hi[0] - lo[0], hi[2] - lo[2], hi[1] - max(0, lo[1]))
                grows = "  grows in " + (" ".join(f"{z}:{v:.0%}" for z, v in share.items() if v > 0) or "nothing")
            print(f"{a['id']:28} {hi[0]-lo[0]:6.2f} x {hi[2]-lo[2]:6.2f} x {hi[1]-max(0, lo[1]):6.2f} m  {m.triangles():6d} tris{grows}")
    write_metas(out)
    print(f"{len(pack['assets'])} assets written to {os.path.relpath(out, REPO)}")


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--root", default=os.path.join(REPO, "Assets", "StreamingAssets", "Packages"),
                    help="folder the package folders are written into")
    ap.add_argument("--list", action="store_true", help="print each asset's size and triangles")
    args = ap.parse_args()
    for pack_id, pack in PACKS.items():
        write_pack(pack_id, pack, os.path.join(args.root, pack_id), args.list)


if __name__ == "__main__":
    main()
