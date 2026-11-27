#!/usr/bin/env python3
"""Generates the base game's pack of European workplaces.

    python3 Tools/assets/europe_workplaces.py [--list] [--root FOLDER]

core.europe-workplaces: more places to work for the zones that grow them,
so shops, offices, industry and farms do not repeat on every plot:

- Commercial: a supermarket, a retail park unit, a petrol station and an EV
  charging hub, a small and a mid-rise hotel, a covered market, a garden
  centre, and a row of cafés and restaurants with flats above for town
  centres.
- Offices: a small office building, a mid-rise office block, a glass
  headquarters and a coworking conversion of an old brick warehouse.
- Industry: three warehouse sizes, a factory with two chimneys, a food
  plant, a quarry's crushing and screening plant, a concrete plant and a
  harbour-side warehouse block.
- Farms: a vineyard with its winery, an orchard with its packhouse, a dairy,
  an olive grove with its mill, and a range of polytunnels.

Every model is sized to grow on the plots the default ruleset's zones make
(core.rules/rulesets/default.lua): the generator runs the same test the game
does (Core/Zoning/PackBuildings.TryFit with BuildingGenerator.Parking) over
every plot size of each zone the model lists, and refuses to write a model
that fits none of them. That is why the farm models are compact yards:
farmland lets a building cover at most 5 % of its plot.

Chimneys and vents carry named anchor points for the planned smoke and
steam ([animation] and [animation-points] in asset.toml; docs/ASSETS.md,
"Asset animations", proposes [animation.points], which the game's TOML
reader cannot read: it takes one level of tables). The game does not read them yet.

Writes Assets/StreamingAssets/Packages/core.europe-workplaces/ the same way
as the other generators: true 1:1 metric scale, the street side facing +Z,
every model centred on its footprint, sizes measured from the model, the
same bytes on every run. No brands; none copies a real building. Original
work, MIT like the rest of the repository.
"""

import argparse
import math
import os
import shutil
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import lowpoly  # noqa: E402
from lowpoly import Mesh, write_glb  # noqa: E402
from europe_starter import REPO, num, write_metas, sills, door  # noqa: E402
from europe_city import asset_toml  # noqa: E402

# Colours this pack adds (only models that use them carry them).
lowpoly.MATERIALS.update({
    "polythene": (0.86, 0.89, 0.88, 0.0, 0.35),
    "cladding_green": (0.30, 0.42, 0.34, 0.3, 0.6),
    "cladding_cream": (0.84, 0.81, 0.72, 0.2, 0.6),
    "cladding_blue": (0.22, 0.34, 0.50, 0.3, 0.6),
    "aggregate": (0.62, 0.58, 0.52, 0.0, 1.0),
    "sand": (0.80, 0.70, 0.50, 0.0, 1.0),
    "earth": (0.36, 0.27, 0.19, 0.0, 1.0),
    "vine": (0.36, 0.50, 0.22, 0.0, 0.9),
    "silage": (0.52, 0.50, 0.24, 0.0, 1.0),
    "glass_dark": (0.20, 0.27, 0.32, 0.3, 0.1),
    "fruit_red": (0.70, 0.16, 0.12, 0.0, 0.7),
    "canopy_white": (0.93, 0.93, 0.91, 0.1, 0.5),
})

PACK_ID = "core.europe-workplaces"
PACK = dict(
    name="European workplaces",
    description="More shops, hotels, offices, industry and farms for the zones that grow them: supermarkets, a petrol station and an EV charging hub, warehouses, a factory with chimneys, a quarry, a dairy, a winery and more, at true scale.",
    comment="Shops, hotels, offices, industry and farms for the zones that grow them.",
    assets=[])
VERSION = "1.0.0"
SCRIPT = "Tools/assets/europe_workplaces.py"

FLAT = 85.0  # gross floor area of a flat, as the game counts homes (BuildingGenerator.FlatArea)


def work(id, name, description, type, storeys, jobs, visitors=0, households=0, zones=None, basement_levels=1, depth_m=None):
    def wrap(fn):
        PACK["assets"].append(dict(
            id=id, name=name, description=description, type=type, zones=zones or [], storeys=storeys,
            households=households, jobs=jobs, visitors=visitors, basement_levels=basement_levels,
            depth_m=depth_m if depth_m is not None else basement_levels * 3.5 + 1.5,
            footing=None, centred=False, icon=None, build=fn))
        return fn
    return wrap


# =============================================================================
# Will it grow? The default ruleset's zones and the game's fitting test.
# =============================================================================

# core.rules/rulesets/default.lua: max height, floor area ratio, site coverage,
# setbacks (front, side, rear), plot frontage and depth ranges, use shares
# (min, max), parking (per home, per 100 m2 of housing, shops, offices, industry).
ZONES = {
    "residential_low": dict(group="residential", h=10, far=0.6, cov=0.4, set=(5, 3, 6), plot=(12, 20, 25, 40),
                            uses=dict(housing=(0.85, 1), shops=(0, 0.15), offices=(0, 0.1)), park=(1.5, 0, 2, 1.5, 0)),
    "residential_medium": dict(group="residential", h=20, far=1.5, cov=0.6, set=(3, 0, 5), plot=(8, 16, 20, 35),
                               uses=dict(housing=(0.7, 1), shops=(0, 0.3), offices=(0, 0.15)), park=(1, 0, 2, 1.5, 0)),
    "residential_high": dict(group="residential", h=60, far=3.0, cov=0.5, set=(3, 5, 8), plot=(25, 50, 30, 50),
                             uses=dict(housing=(0.7, 1), shops=(0, 0.3), offices=(0, 0.2)), park=(1.2, 0, 2, 1.5, 0)),
    "mixed_centre": dict(group="mixed", h=35, far=3.0, cov=0.8, set=(0, 0, 4), plot=(8, 20, 15, 35),
                         uses=dict(housing=(0, 0.9), shops=(0, 0.6), offices=(0, 0.6)), park=(0.5, 0, 1, 1, 0)),
    "commercial": dict(group="commercial", h=25, far=2.0, cov=0.7, set=(3, 0, 3), plot=(15, 40, 25, 50),
                       uses=dict(shops=(0, 1), offices=(0, 1), housing=(0, 0.2)), park=(1, 0, 3, 2, 0)),
    "industrial_light": dict(group="industrial", h=20, far=1.0, cov=0.6, set=(10, 5, 5), plot=(30, 60, 40, 80),
                             uses=dict(industry=(0.6, 1), offices=(0, 0.3), shops=(0, 0.1)), park=(0, 0, 2, 1.5, 0.5)),
    "industrial_heavy": dict(group="industrial", h=45, far=0.8, cov=0.6, set=(15, 10, 10), plot=(50, 120, 60, 150),
                             uses=dict(industry=(0.9, 1), offices=(0, 0.1)), park=(0, 0, 0, 1.5, 0.3)),
    "agricultural": dict(group="agricultural", h=10, far=0.05, cov=0.05, set=(10, 10, 10), plot=(40, 100, 80, 200),
                         uses=dict(farming=(0.6, 1), housing=(0, 0.4)), park=(2, 0, 0, 0, 0)),
}
USE_OF = dict(residential="housing", commercial="shops", office="offices", industrial="industry", agricultural="farming")
MIN_USE_OF_ALLOWED = 0.25   # PackBuildings.MinUseOfAllowedArea
SURFACE_SPACE, BASEMENT_SPACE, PAVABLE, MAX_BASEMENTS = 25.0, 30.0, 0.6, 5  # BuildingGenerator


def fits(a, w, d, h, zone, frontage, depth):
    """PackBuildings.TryFit and BuildingGenerator.Parking for one plot."""
    front, side, rear = zone["set"]
    if w > frontage - 2 * side + 0.01 or d > depth - front - rear + 0.01 or h > zone["h"] + 0.01:
        return False
    area = frontage * depth
    footprint = w * d
    if footprint > zone["cov"] * area + 0.01:
        return False
    floor = footprint * max(1, a["storeys"])
    allowed = zone["far"] * area
    if floor > allowed + 0.01 or floor < allowed * MIN_USE_OF_ALLOWED:
        return False
    main = USE_OF[a["type"]]
    shares = dict.fromkeys(("housing", "shops", "offices", "industry", "farming"), 0.0)
    if main == "housing":
        other = min(footprint, floor * 0.5) if a["jobs"] > 0 else 0.0
        shares["housing"] = floor - other
        shares["shops" if "shops" in zone["uses"] else "offices"] += other
    else:
        housing = min(floor * 0.9, a["households"] * FLAT) if a["households"] > 0 else 0.0
        shares["housing"] = housing
        shares[main] += floor - housing
    for use, value in shares.items():
        lo, hi = zone["uses"].get(use, (0.0, 0.0))
        if value / floor < lo - 0.001 or value / floor > hi + 0.001:
            return False
    per_home, p_housing, p_shops, p_offices, p_industry = zone["park"]
    required = math.ceil(per_home * a["households"] + (p_housing * shares["housing"] + p_shops * shares["shops"] +
                                                       p_offices * shares["offices"] + p_industry * shares["industry"]) / 100 - 0.001)
    pavable = max(0.0, area - footprint - front * frontage) * PAVABLE
    surface = min(required, int(pavable // SURFACE_SPACE))
    under = required - surface
    per_level = int(footprint * 0.85 // BASEMENT_SPACE)
    levels = 1 if under <= 0 else (MAX_BASEMENTS + 1 if per_level <= 0 else math.ceil(under / per_level))
    levels = max(max(1, a["basement_levels"]), levels)
    underground = per_level * MAX_BASEMENTS if levels > MAX_BASEMENTS else max(0, under)
    return surface + underground >= required


def fit_share(a, w, d, h):
    """For each zone of the model's groups, the share of plot sizes (1 m steps) it grows on."""
    result = {}
    for zid, zone in ZONES.items():
        if zone["group"] not in a["zones"]:
            continue
        f0, f1, d0, d1 = zone["plot"]
        total = ok = 0
        for frontage in range(f0, f1 + 1):
            for depth in range(d0, d1 + 1):
                total += 1
                ok += fits(a, w, d, h, zone, frontage, depth)
        result[zid] = ok / total
    return result


# =============================================================================
# Shared parts
# =============================================================================

def point(m, name, p):
    """A named anchor point (smoke, steam) in model space, moved with the model when it is centred."""
    if not hasattr(m, "anchors"):
        m.anchors = {}
    m.anchors[name] = tuple(float(c) for c in p)


def chimney(m, name, x, z, r0, r1, h, mat="brick_brown", cap="iron"):
    m.frustum(mat, x, z, r0, r1, 0.0, h, seg=10)
    m.frustum(cap, x, z, r1 + 0.1, r1 + 0.1, h, h + 0.6, seg=10)
    point(m, name, (x, h + 0.6, z))


def flat_roof(m, w, d, top, mat="concrete_dark", parapet=0.6):
    m.cbox(mat, 0, 0, w + 0.2, d + 0.2, top, top + parapet)


def roller_doors(m, hw, hd, xs, width=4.0, height=4.5, mat="paint_grey", side="front"):
    for x in xs:
        m.facade_box(mat, side, hw, hd, x - width / 2, x + width / 2, 0.0, height, 0.08)


def loading_docks(m, hw, hd, xs, mat="concrete_dark"):
    for x in xs:
        m.box(mat, x - 1.5, x + 1.5, 0.0, 3.2, hd - 0.02, hd + 0.1)
        m.box("rubber", x - 1.7, x + 1.7, 1.0, 3.6, hd + 0.1, hd + 0.5)


def sign_panel(m, x0, x1, y0, y1, z, mat="sign_blue"):
    """A plain sign panel on a front at z (no brands: colour only)."""
    m.box(mat, x0, x1, y0, y1, z, z + 0.12)


def parked_cars(m, x0, z0, count, dx=2.6, mats=("paint_grey", "red_paint", "paint_white", "blue_paint", "paint_black")):
    """A row of low boxes for parked cars, noses towards -Z, along +X from (x0, z0)."""
    for i in range(count):
        x = x0 + i * dx
        mat = mats[(i * 7 + 3) % len(mats)]
        m.box(mat, x - 0.9, x + 0.9, 0.15, 1.1, z0 - 2.2, z0 + 2.2)
        m.box("window", x - 0.8, x + 0.8, 1.1, 1.45, z0 - 1.0, z0 + 0.9)


def parking_lines(m, x0, x1, z0, z1, every=2.6):
    m.box("asphalt", x0, x1, 0.0, 0.05, z0, z1)
    x = x0 + every
    while x < x1 - 0.1:
        m.box("paint_white", x - 0.06, x + 0.06, 0.05, 0.07, z0 + 0.3, z0 + 5.0)
        x += every


def tree(m, x, z, h=6.0, crown=2.2, mat="leaf_green"):
    m.frustum("bark", x, z, 0.18, 0.14, 0.0, h * 0.45, seg=6)
    m.ellipsoid(mat, x, h * 0.62, z, crown, h * 0.32, crown, seg=7, rings=4)


def gable_shed(m, w, d, h, rise, wall, roof, along="x"):
    hw, hd = w / 2, d / 2
    m.cbox(wall, 0, 0, w, d, 0.0, h)
    m.gable_roof(roof, -hw - 0.3, hw + 0.3, -hd - 0.3, hd + 0.3, h, rise, along=along)


# =============================================================================
# Commercial
# =============================================================================

@work("supermarket", "Supermarket",
      "A single-storey neighbourhood supermarket of about 700 m² of shop floor, a glazed front with a canopy, trolley bays and a delivery dock at the back.",
      "commercial", storeys=1, jobs=35, visitors=700, zones=["commercial"])
def supermarket(m):
    w, d, h = 30.0, 24.0, 6.5
    hw, hd = w / 2, d / 2
    m.cbox("cladding_cream", 0, 0, w, d, 0.0, h)
    m.cbox("aluminium", 0, 0, w + 0.3, d + 0.3, h, h + 0.9)
    m.facade_box("glass", "front", hw, hd, -hw + 2.0, hw - 10.0, 0.0, 4.2, 0.08)
    m.box("canopy_white", -hw, hw - 8.0, 4.4, 4.8, hd, hd + 3.0)          # entrance canopy
    for x in (-hw + 1.0, -hw + 11.0, hw - 9.0):
        m.box("steel", x - 0.12, x + 0.12, 0.0, 4.4, hd + 2.7, hd + 2.9)
    sign_panel(m, -7.0, 3.0, 4.9, 6.3, hd, "sign_green")
    m.box("canopy_white", hw - 7.5, hw - 1.0, 0.0, 2.4, hd + 0.5, hd + 3.0)  # trolley shelter
    for x in (-10.0, -4.0):
        m.box("concrete_dark", x - 1.5, x + 1.5, 0.0, 3.2, -hd - 0.1, -hd + 0.02)
        m.box("rubber", x - 1.7, x + 1.7, 1.0, 3.6, -hd - 0.5, -hd - 0.1)
    m.box("paint_grey", 5.0, 11.0, h + 0.9, h + 2.0, -5.0, 1.0)           # plant on the roof
    m.box("solar", -hw + 2.0, 2.0, h + 0.9, h + 1.1, -hd + 2.0, hd - 4.0)


@work("retail-park-unit", "Retail park unit",
      "A big steel shed split into two stores, for DIY, furniture or electricals, each with its own glazed entrance and sign.",
      "commercial", storeys=1, jobs=30, visitors=500, zones=["commercial"])
def retail_park_unit(m):
    w, d, h = 36.0, 24.0, 8.0
    hw, hd = w / 2, d / 2
    m.cbox("cladding_blue", -hw / 2, 0, hw, d, 0.0, h)
    m.cbox("paint_grey", hw / 2, 0, hw, d, 0.0, h)
    m.cbox("aluminium", 0, 0, w + 0.3, d + 0.3, h, h + 0.8)
    for cx, sign in ((-hw / 2, "sign_yellow"), (hw / 2, "sign_red")):
        m.box("glass", cx - 4.0, cx + 4.0, 0.0, 4.5, hd - 0.02, hd + 0.08)
        m.box("canopy_white", cx - 5.0, cx + 5.0, 4.6, 5.0, hd, hd + 2.0)
        sign_panel(m, cx - 6.0, cx + 6.0, 5.5, 7.4, hd, sign)
    for x in (-hw + 3.0, hw - 3.0):
        m.box("paint_grey", x - 2.0, x + 2.0, 0.0, 4.5, -hd - 0.08, -hd + 0.02)   # goods-in doors at the back
    m.box("steel", -0.1, 0.1, 0.0, h + 0.8, -hd - 0.05, hd + 0.05)                 # the split


@work("service-station", "Service station",
      "A roadside service station: six pumps under a long canopy, a shop with a café, air and water and a car wash, without a brand.",
      "commercial", storeys=1, jobs=10, visitors=20, zones=["commercial"], depth_m=4.5)
def service_station(m):
    w, d = 28.0, 22.0
    hw, hd = w / 2, d / 2
    m.box("concrete_light", -hw, hw, 0.0, 0.08, -hd, hd)
    m.box("canopy_white", -hw + 1.0, hw - 5.0, 5.4, 6.3, -1.5, hd - 1.5)    # canopy
    m.box("sign_green", -hw + 0.9, hw - 4.9, 5.7, 6.1, -1.6, hd - 1.4)
    for x in (-8.5, -2.0, 4.5):
        m.box("steel", x - 0.25, x + 0.25, 0.08, 5.4, 4.0, 4.5)
        for z in (1.5, 7.5):
            m.box("concrete", x - 1.6, x + 1.6, 0.08, 0.25, z - 0.7, z + 0.7)
            m.box("paint_white", x - 0.4, x + 0.4, 0.25, 1.9, z - 0.3, z + 0.3)
    m.box("cladding_cream", -hw + 1.0, hw - 7.0, 0.0, 4.2, -hd + 0.5, -hd + 8.5)   # shop and café
    m.box("glass", -hw + 2.0, hw - 9.0, 0.3, 3.0, -hd + 8.48, -hd + 8.56)
    m.box("sign_green", -hw + 0.9, hw - 6.9, 3.6, 4.2, -hd + 0.4, -hd + 8.6)
    m.box("paint_grey", hw - 6.0, hw - 0.5, 0.0, 4.0, -hd + 0.5, -hd + 9.0)   # car wash
    m.box("rubber", hw - 5.6, hw - 0.9, 0.3, 3.6, -hd + 9.0, -hd + 9.1)
    m.frustum("steel", hw - 2.5, hd - 1.0, 0.15, 0.15, 0.0, 6.5, seg=6)     # price pylon
    m.box("sign_green", hw - 3.2, hw - 1.8, 3.5, 7.5, hd - 1.15, hd - 0.85)


@work("ev-charging-hub", "EV charging hub",
      "Twelve fast-charging bays under a solar roof, with a small lounge and toilets for drivers waiting for their cars to charge.",
      "commercial", storeys=1, jobs=4, visitors=24, zones=["commercial"], depth_m=3.0)
def ev_hub(m):
    w, d = 30.0, 20.0
    hw, hd = w / 2, d / 2
    m.box("asphalt", -hw, hw, 0.0, 0.06, -hd, hd)
    for row, z0 in ((0, -hd + 1.0), (1, 1.0)):
        m.box("solar", -hw + 1.0, hw - 9.0, 4.4, 4.6, z0, z0 + 8.0)       # solar canopies
        m.box("steel", -hw + 1.0, hw - 9.0, 4.2, 4.4, z0 + 3.9, z0 + 4.1)
        for i in range(6):
            x = -hw + 2.8 + i * 3.2
            m.box("paint_white", x - 0.05, x + 0.05, 0.06, 0.08, z0 + 0.5, z0 + 5.5)
            m.box("paint_teal", x + 0.9, x + 1.5, 0.06, 1.8, z0 + 6.4, z0 + 6.8)    # charger
            if i % 2 == 0:
                m.box("steel", x + 0.4, x + 0.6, 0.06, 4.2, z0 + 3.9, z0 + 4.1)   # canopy post
    m.box("cladding_green", hw - 8.0, hw - 1.0, 0.0, 3.4, -hd + 2.0, hd - 2.0)   # lounge
    m.box("glass", hw - 8.08, hw - 7.98, 0.3, 2.8, -hd + 3.0, hd - 3.0)
    m.box("solar", hw - 8.5, hw - 0.5, 3.4, 3.6, -hd + 1.5, hd - 1.5)
    m.frustum("steel", hw - 1.0, hd - 0.8, 0.12, 0.12, 0.0, 5.0, seg=6)
    m.box("sign_blue", hw - 1.7, hw - 0.3, 3.0, 5.0, hd - 0.95, hd - 0.65)


@work("hotel-small", "Small hotel",
      "A four-storey hotel of about 40 rooms in cream render with a glazed lobby and a canopy over the door.",
      "commercial", storeys=4, jobs=18, visitors=80, zones=["commercial"])
def hotel_small(m):
    w, d, st, n = 20.0, 14.0, 3.2, 4
    hw, hd = w / 2, d / 2
    top = n * st
    m.cbox("render_cream", 0, 0, w, d, 0.0, top)
    flat_roof(m, w, d, top, mat="concrete_light", parapet=0.5)
    for side in ("front", "back", "left", "right"):
        m.windows("window", side, hw, hd, sills(0, st, n)[1:], 1.4, 1.5, 2.8, margin=1.4, frame="trim_white")
    m.facade_box("glass", "front", hw, hd, -6.0, 6.0, 0.0, 2.8, 0.08)
    m.box("paint_navy", -3.0, 3.0, 2.9, 3.2, hd, hd + 2.5)                   # canopy
    sign_panel(m, -4.0, 4.0, top - 1.1, top - 0.3, hd, "sign_blue")
    m.box("paint_grey", -4.0, 4.0, top + 0.5, top + 2.0, -4.0, 0.0)


@work("hotel-midrise", "Mid-rise hotel",
      "A five-storey city hotel of about 110 rooms with a restaurant on the ground floor, ribbon windows and a roof terrace.",
      "commercial", storeys=5, jobs=45, visitors=220, zones=["commercial"], basement_levels=2)
def hotel_midrise(m):
    w, d, st, n = 30.0, 15.0, 3.3, 5
    hw, hd = w / 2, d / 2
    top = n * st
    m.cbox("concrete_light", 0, 0, w, d, 0.0, top)
    for i in range(1, n):
        y = i * st + 0.9
        for side in ("front", "back"):
            m.facade_box("glass_dark", side, hw, hd, -hw + 0.8, hw - 0.8, y, y + 1.6, 0.06)
    m.facade_box("glass", "front", hw, hd, -hw + 1.0, hw - 1.0, 0.0, 3.0, 0.08)
    m.box("paint_black", -hw, hw, 3.0, 3.3, hd, hd + 1.8)
    sign_panel(m, -6.0, 6.0, top + 0.6, top + 2.0, hd - 0.6, "sign_red")
    flat_roof(m, w, d, top, mat="concrete_dark", parapet=1.1)
    m.box("canopy_white", -hw + 2.0, -hw + 10.0, top + 2.4, top + 2.6, -hd + 2.0, hd - 2.0)   # roof terrace shade
    m.box("paint_grey", 6.0, 14.0, top, top + 2.2, -5.0, 3.0)


@work("cafe-row", "Row of cafés and restaurants",
      "Three small cafés and restaurants side by side under awnings, with tables out front and three flats above, for town centres.",
      "commercial", storeys=2, jobs=15, visitors=120, households=3, zones=["mixed"])
def cafe_row(m):
    unit = 4.85
    w, d, st = 3 * unit, 12.0, 3.6
    hw, hd = w / 2, d / 2
    walls = ("render_ochre", "render_pink", "render_cream", "render_sage")
    awnings = ("awning_red", "awning_green", "awning_blue", "awning_red")
    for i in range(3):
        x0 = -hw + i * unit
        m.box(walls[i], x0, x0 + unit, 0.0, 2 * st, -hd, hd)
        m.box("glass", x0 + 0.5, x0 + 4.5, 0.2, 2.8, hd - 0.02, hd + 0.06)
        m.box("door", x0 + 3.6, x0 + 4.5, 0.0, 2.6, hd + 0.06, hd + 0.1)
        m.solid(awnings[i], [(x0 + 0.2, 3.1, hd), (x0 + 4.8, 3.1, hd), (x0 + 4.8, 2.5, hd + 2.2), (x0 + 0.2, 2.5, hd + 2.2),
                             (x0 + 0.2, 3.15, hd), (x0 + 4.8, 3.15, hd)],
                [(0, 1, 2, 3), (0, 1, 5, 4), (4, 5, 2, 3), (0, 3, 4), (1, 2, 5)])
        for k in range(2):                                                 # flats above
            m.box("window", x0 + 0.8 + k * 2.2, x0 + 2.0 + k * 2.2, st + 0.9, st + 2.5, hd - 0.02, hd + 0.06)
        for tx in (x0 + 1.4, x0 + 3.6):                                  # tables out front
            m.frustum("steel", tx, hd + 1.6, 0.4, 0.4, 0.72, 0.76, seg=8)
            m.box("steel", tx - 0.03, tx + 0.03, 0.0, 0.72, hd + 1.57, hd + 1.63)
    m.gable_roof("terracotta", -hw - 0.15, hw + 0.15, -hd - 0.4, hd + 0.4, 2 * st, 2.2, along="x")
    m.windows("window", "back", hw, hd, [st + 0.9], 1.2, 1.5, 2.5, margin=1.0)


@work("covered-market", "Covered market",
      "A modern covered market under a shell roof of folded concrete, open at the ends, with stalls for fruit, fish and meat.",
      "commercial", storeys=1, jobs=60, visitors=700, zones=["commercial"])
def covered_market(m):
    w, d, h = 36.0, 30.0, 6.0
    hw, hd = w / 2, d / 2
    m.box("paving", -hw, hw, 0.0, 0.1, -hd, hd)
    # Folded plate roof: five bays of V-shaped plates across the depth.
    bays = 5
    bay = w / bays
    for i in range(bays):
        x0 = -hw + i * bay
        xm = x0 + bay / 2
        for a, b in ((x0, xm), (xm, x0 + bay)):
            ya = h + 2.4 if a == x0 else h
            yb = h + 2.4 if b == x0 + bay else h
            m.solid("concrete_light", [(a, ya, -hd), (b, yb, -hd), (b, yb, hd), (a, ya, hd),
                                       (a, ya + 0.25, -hd), (b, yb + 0.25, -hd), (b, yb + 0.25, hd), (a, ya + 0.25, hd)],
                    [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])
        m.box("concrete", xm - 0.3, xm + 0.3, 0.0, h, -hd + 0.5, -hd + 1.1)
        m.box("concrete", xm - 0.3, xm + 0.3, 0.0, h, hd - 1.1, hd - 0.5)
    for side_x in (-hw, hw):
        m.box("glass", side_x - 0.06, side_x + 0.06, 0.1, h, -hd, hd)
    for i in range(4):                                                     # stall rows
        x = -hw + 5.0 + i * 8.5
        for z in (-8.0, 0.0, 8.0):
            m.box("timber", x - 1.4, x + 1.4, 0.0, 0.9, z - 2.5, z + 2.5)
            m.box(("awning_red", "awning_green", "awning_blue")[(i + int(z)) % 3], x - 1.5, x + 1.5, 2.3, 2.4, z - 2.6, z + 2.6)
    sign_panel(m, -5.0, 5.0, h - 1.2, h - 0.2, hd - 0.2, "sign_yellow")


@work("garden-centre", "Garden centre",
      "A garden centre: a glazed sales hall, a covered plant area and rows of shrubs and trees outside.",
      "commercial", storeys=1, jobs=25, visitors=300, zones=["commercial"])
def garden_centre(m):
    w, d = 36.0, 28.0
    hw, hd = w / 2, d / 2
    m.box("gravel", -hw, hw, 0.0, 0.05, -hd, hd)
    m.box("glass", -hw, 2.0, 0.0, 5.0, -hd, 2.0)                           # glazed sales hall
    for x0 in [(-hw + i * 4.0) for i in range(5)]:
        m.gable_roof("glass", x0, x0 + 4.0, -hd, 2.0, 5.0, 1.0, along="z")
    m.box("timber_dark", -hw, 2.0, 0.0, 1.0, 1.9, 2.1)
    m.box("door", -8.0, -6.0, 0.0, 2.6, 2.0, 2.12)
    m.box("canopy_white", 4.0, hw, 3.8, 4.0, -hd, 2.0)                     # covered plant area
    for x in (4.2, 10.0, hw - 0.2):
        for z in (-hd + 0.2, -4.0, 1.8):
            m.box("steel", x - 0.08, x + 0.08, 0.0, 3.8, z - 0.08, z + 0.08)
    for i in range(6):                                                      # benches of plants
        x = 6.0 + i * 2.0
        m.box("timber", x - 0.6, x + 0.6, 0.0, 0.8, -hd + 2.0, 0.0)
        m.box("leaf_light", x - 0.55, x + 0.55, 0.8, 1.2, -hd + 2.0, 0.0)
    for x in range(-15, 16, 5):                                             # shrubs and young trees outside
        tree(m, float(x), 7.0, h=3.0, crown=1.0, mat="leaf_light" if x % 2 else "leaf_green")
        m.ellipsoid("leaf_dark", float(x) + 2.0, 0.6, 10.5, 0.9, 0.6, 0.9, seg=6, rings=3)
    sign_panel(m, -6.0, 2.0, 5.2, 6.4, 2.05, "sign_green")


# =============================================================================
# Offices
# =============================================================================

@work("office-small", "Small office building",
      "A three-storey office building in red brick with large windows, for an accountant, an architect or a few start-ups.",
      "office", storeys=3, jobs=40, visitors=10, zones=["commercial"])
def office_small(m):
    w, d, st, n = 16.0, 12.0, 3.4, 3
    hw, hd = w / 2, d / 2
    top = n * st
    m.cbox("brick_red", 0, 0, w, d, 0.0, top)
    flat_roof(m, w, d, top, mat="zinc", parapet=0.4)
    for side in ("front", "back", "left", "right"):
        m.windows("window", side, hw, hd, sills(0, st, n), 1.6, 1.9, 2.4, margin=1.0, frame="concrete_light")
    door(m, "front", hw, hd, 0.0, 1.8, 2.6, mat="glass")
    m.box("concrete_light", -1.6, 1.6, 2.7, 2.9, hd, hd + 1.2)


@work("office-midrise", "Mid-rise office block",
      "A six-storey office block of about 300 workplaces with bands of windows, a stone base and two levels of parking below.",
      "office", storeys=6, jobs=300, visitors=40, zones=["commercial"], basement_levels=2)
def office_midrise(m):
    w, d, st, n = 28.0, 18.0, 3.5, 6
    hw, hd = w / 2, d / 2
    top = n * st
    m.cbox("render_grey", 0, 0, w, d, 0.0, top)
    m.cbox("concrete", 0, 0, w + 0.2, d + 0.2, 0.0, st)
    for i in range(n):
        y = i * st + 0.9
        for side in ("front", "back"):
            m.facade_box("window", side, hw, hd, -hw + 1.0, hw - 1.0, y, y + 1.8, 0.06)
        for side in ("left", "right"):
            m.facade_box("window", side, hw, hd, -hd + 1.0, hd - 1.0, y, y + 1.8, 0.06)
    m.facade_box("glass", "front", hw, hd, -3.0, 3.0, 0.0, 3.0, 0.15)
    flat_roof(m, w, d, top, mat="aluminium", parapet=0.8)
    m.box("paint_grey", -6.0, 4.0, top, top + 2.2, -4.0, 4.0)               # plant room


@work("office-headquarters", "Glass headquarters",
      "A four-storey headquarters of glass and white fins around a planted atrium, with a cantilevered entrance and bike parking.",
      "office", storeys=4, jobs=420, visitors=60, zones=["commercial"], basement_levels=2)
def office_hq(m):
    w, d, st, n = 34.0, 22.0, 4.0, 4
    hw, hd = w / 2, d / 2
    top = n * st
    m.cbox("glass", 0, 0, w, d, 0.0, top)
    for i in range(1, n + 1):
        m.cbox("canopy_white", 0, 0, w + 0.6, d + 0.6, i * st - 0.35, i * st)
    x = -hw
    while x <= hw + 0.01:                                                    # white fins
        for side in ("front", "back"):
            m.facade_box("canopy_white", side, hw, hd, x - 0.08, x + 0.08, 0.0, top, 0.5)
        x += 2.0
    m.cbox("glass_dark", 0, 0, 10.0, 8.0, top, top + 1.2)                    # atrium roof light
    m.ellipsoid("leaf_green", 0.0, top - 2.0, 0.0, 3.0, 1.6, 2.6, seg=8, rings=4)
    m.box("canopy_white", -6.0, 6.0, 4.0, 4.4, hd, hd + 3.0)                 # cantilevered entrance
    for i in range(8):                                                       # bike stands
        x = hw - 2.0 - i * 1.0
        m.box("steel", x - 0.03, x + 0.03, 0.0, 0.8, hd + 0.8, hd + 1.6)   # (within the canopy's depth)
    sign_panel(m, -hw + 1.0, -hw + 7.0, 0.4, 1.2, hd + 1.8, "sign_back")


@work("coworking-warehouse", "Coworking in an old warehouse",
      "A three-storey brick warehouse turned into shared offices: steel-framed windows, a glass extension on the roof and a café at the door.",
      "office", storeys=3, jobs=110, visitors=30, zones=["commercial"])
def coworking(m):
    w, d, st, n = 20.0, 16.0, 3.8, 3
    hw, hd = w / 2, d / 2
    top = n * st
    m.cbox("brick_brown", 0, 0, w, d, 0.0, top)
    for side in ("front", "back", "left", "right"):
        m.windows("glass_dark", side, hw, hd, sills(0, st, n), 2.4, 2.4, 3.4, margin=1.2, frame="iron")
    for x in (-hw, hw):
        m.box("brick_red", x - 0.25, x + 0.25, 0.0, top + 0.6, -hd - 0.1, hd + 0.1)   # pilasters
    m.cbox("brick_red", 0, 0, w + 0.3, d + 0.3, top, top + 0.6)                         # cornice
    m.box("glass", -hw + 2.0, 2.0, top + 0.6, top + 3.2, -hd + 2.0, hd - 2.0)            # roof extension
    m.box("iron", -hw + 1.9, 2.1, top + 3.2, top + 3.4, -hd + 1.9, hd - 1.9)
    m.box("iron", 1.0, 1.3, top - 3.0, top + 0.6, hd + 0.2, hd + 1.4)                   # old hoist beam
    m.box("awning_green", -6.0, -1.0, 2.7, 2.9, hd, hd + 2.0)
    door(m, "front", hw, hd, -3.5, 2.0, 2.6, mat="glass")


# =============================================================================
# Industry
# =============================================================================

def warehouse(w, d, h, docks, wall, office_side=1):
    def build(m):
        hw, hd = w / 2, d / 2
        m.cbox(wall, 0, 0, w, d, 0.0, h)
        m.cbox("aluminium", 0, 0, w + 0.2, d + 0.2, h, h + 0.6)
        step = (w - 12.0) / max(1, docks - 1) if docks > 1 else 0.0
        loading_docks(m, hw, hd, [-hw + 6.0 + i * step for i in range(docks)] if docks > 1 else [0.0])
        ox = office_side * (hw - 6.0)
        m.box("concrete_light", ox - 6.0, ox + 6.0, 0.0, 6.5, -hd - 0.2, -hd + 6.0)   # office at the back corner
        m.facade_box("glass", "back", hw, hd, -ox - 5.5, -ox + 5.5, 1.0, 5.8, 0.25)
        m.box("blue_paint", -hw - 0.1, -hw + w * 0.35, h - 1.6, h + 0.6, hd - 0.1, hd + 0.15)   # coloured band
        for x in range(int(-hw) + 4, int(hw) - 3, 8):
            m.box("glass", x - 1.0, x + 1.0, h + 0.6, h + 0.75, -hd + 3.0, hd - 3.0)       # roof lights
    return build


work("warehouse-small", "Small warehouse",
     "A 30 m steel-clad warehouse with two loading docks and an office at the corner, for a builders' merchant or a parcel depot.",
     "industrial", storeys=1, jobs=14, zones=["industrial"])(warehouse(30.0, 24.0, 8.0, 2, "cladding_green"))
work("warehouse-medium", "Medium warehouse",
     "A 48 m warehouse with five loading docks, racking inside and a two-storey office, the common shed of every business park.",
     "industrial", storeys=1, jobs=40, zones=["industrial"])(warehouse(48.0, 36.0, 11.0, 5, "paint_grey", office_side=-1))
work("warehouse-large", "Distribution warehouse",
     "A 72 m regional distribution centre with nine loading docks and a high-bay store for pallets.",
     "industrial", storeys=1, jobs=110, zones=["industrial"])(warehouse(72.0, 50.0, 14.0, 9, "cladding_cream"))


@work("factory-chimneys", "Factory with chimneys",
      "A brick and steel manufacturing hall with a boiler house and two tall chimneys, the works of a textile, paper or ceramics firm.",
      "industrial", storeys=2, jobs=220, zones=["industrial"], basement_levels=1)
def factory(m):
    w, d, h = 52.0, 38.0, 12.0
    hw, hd = w / 2, d / 2
    m.cbox("brick_red", 0, 0, w, d, 0.0, h)
    for x0 in [(-hw + i * 8.0) for i in range(int(w // 8))]:
        m.gable_roof("zinc", x0, x0 + 8.0, -hd - 0.3, hd + 0.3, h, 2.2, along="z")
    for side in ("front", "back"):
        m.windows("window", side, hw, hd, [1.5, 6.5], 2.4, 3.6, 4.0, margin=2.0)
    for side in ("left", "right"):
        m.windows("window", side, hw, hd, [1.5, 6.5], 2.4, 3.6, 4.0, margin=2.0)
    roller_doors(m, hw, hd, [-14.0, 14.0], width=5.0, height=5.0)
    m.box("concrete", hw - 14.0, hw - 2.0, h, h + 6.0, -hd + 2.0, -hd + 12.0)   # boiler house on the roof line
    m.box("window", hw - 13.0, hw - 3.0, h + 2.0, h + 4.5, -hd + 1.96, -hd + 2.04)
    chimney(m, "chimney-1", hw - 6.0, -hd + 7.0, 1.6, 1.0, 38.0)
    chimney(m, "chimney-2", hw - 11.0, -hd + 7.0, 1.3, 0.8, 32.0)
    m.box("steel", hw - 10.0, hw - 7.0, h + 4.0, h + 5.0, -hd + 6.5, -hd + 7.5)   # flue between them
    for i in range(3):                                                         # silos at the side
        z = -6.0 + i * 6.0
        m.frustum("aluminium", -hw - 3.0, z, 2.2, 2.2, 1.5, 12.0, seg=10)
        m.frustum("aluminium", -hw - 3.0, z, 2.2, 0.5, 12.0, 13.5, seg=10)
        m.frustum("steel", -hw - 3.0, z, 0.6, 2.2, 0.0, 1.5, seg=10)


@work("food-plant", "Food processing plant",
      "A white-clad food factory with a cold store, steam vents, milk or juice silos and a tanker bay, for a dairy, brewery or cannery.",
      "industrial", storeys=2, jobs=160, zones=["industrial"])
def food_plant(m):
    w, d, h = 48.0, 34.0, 11.0
    hw, hd = w / 2, d / 2
    m.cbox("canopy_white", -4.0, 0, w - 8.0, d, 0.0, h)
    m.cbox("aluminium", -4.0, 0, w - 7.8, d + 0.2, h, h + 0.6)
    m.box("cladding_blue", hw - 10.0, hw, 0.0, 13.0, -hd, 2.0)            # cold store
    m.box("aluminium", hw - 10.1, hw + 0.1, 13.0, 13.4, -hd - 0.1, 2.1)
    m.facade_box("window", "front", hw, hd, -hw + 2.0, hw - 14.0, 7.0, 9.0, 0.06)
    loading_docks(m, hw, hd, [-16.0, -10.0, -4.0])
    for i in range(4):                                                     # stainless silos
        x = hw - 8.5 + (i % 2) * 5.0
        z = 6.0 + (i // 2) * 5.0
        m.frustum("paint_silver", x, z, 2.0, 2.0, 0.0, 14.0, seg=12)
        m.frustum("paint_silver", x, z, 2.0, 0.4, 14.0, 15.2, seg=12)
    m.box("concrete_dark", hw - 11.0, hw - 1.0, 0.0, 0.2, 2.5, hd)          # tanker bay
    for k, x in enumerate((-14.0, -2.0)):                                   # steam vents
        m.frustum("steel", x, -6.0, 0.5, 0.5, h + 0.6, h + 4.0, seg=8)
        point(m, f"vent-{k + 1}", (x, h + 4.0, -6.0))
    m.box("paint_grey", -20.0, -8.0, h + 0.6, h + 2.6, 2.0, 10.0)


@work("quarry-plant", "Quarry crushing plant",
      "The works of a gravel and stone quarry: a primary crusher, screens on a steel frame, long conveyors, stockpiles of graded stone and a weighbridge.",
      "industrial", storeys=1, jobs=30, zones=["industrial"], basement_levels=1)
def quarry(m):
    w, d = 80.0, 60.0
    hw, hd = w / 2, d / 2
    m.box("aggregate", -hw, hw, 0.0, 0.1, -hd, hd)
    m.box("concrete", -30.0, -18.0, 0.0, 8.0, -24.0, -12.0)                 # primary crusher
    m.taper("iron", 10.0, 6.0, 8.0, 11.0, -24.0, -12.0, -22.0, -14.0, cx=-24.0)
    m.box("steel", -8.0, 4.0, 0.0, 14.0, -8.0, 2.0)                         # screen house
    m.box("paint_orange", -8.5, 4.5, 10.0, 16.0, -8.5, 2.5)
    m.beam("paint_grey", (-20.0, 7.0, -14.0), (-6.0, 15.0, -4.0), 1.2)       # conveyors
    for k, (tx, tz) in enumerate(((22.0, -16.0), (26.0, 4.0), (18.0, 20.0))):
        m.beam("paint_grey", (2.0, 13.0, -3.0), (tx, 11.0, tz), 1.0)
        m.frustum(("aggregate", "sand", "gravel")[k], tx, tz, 9.0, 0.6, 0.0, 10.5, seg=12)   # stockpiles
    m.box("concrete_light", -hw + 2.0, -hw + 14.0, 0.0, 3.2, hd - 10.0, hd - 2.0)   # office and lab
    m.box("window", -hw + 3.0, -hw + 13.0, 1.0, 2.4, hd - 2.02, hd - 1.94)
    m.box("concrete_dark", -hw + 16.0, -hw + 34.0, 0.0, 0.3, hd - 8.0, hd - 4.0)   # weighbridge
    m.box("yellow_paint", 30.0, 34.0, 0.0, 3.2, -hd + 4.0, -hd + 10.0)      # wheel loader
    m.box("iron", 33.5, 36.5, 0.5, 2.2, -hd + 4.0, -hd + 10.0)


@work("concrete-plant", "Concrete plant",
      "A ready-mixed concrete plant: a batching tower, cement silos, aggregate bins fed by a conveyor, and mixer lorries loading.",
      "industrial", storeys=1, jobs=16, zones=["industrial"])
def concrete_plant(m):
    w, d = 42.0, 36.0
    hw, hd = w / 2, d / 2
    m.box("concrete_dark", -hw, hw, 0.0, 0.1, -hd, hd)
    m.box("paint_grey", -4.0, 4.0, 0.0, 22.0, -6.0, 2.0)                    # batching tower
    m.box("yellow_paint", -4.3, 4.3, 22.0, 24.0, -6.3, 2.3)
    m.box("window", -3.0, 3.0, 6.0, 8.0, 1.98, 2.06)
    for i in range(3):                                                      # cement silos
        x = -14.0 + i * 5.0
        m.frustum("paint_silver", x, -8.0, 2.0, 2.0, 6.0, 22.0, seg=10)
        m.frustum("paint_silver", x, -8.0, 0.4, 2.0, 3.0, 6.0, seg=10)
        for dx in (-1.4, 1.4):
            m.box("steel", x + dx - 0.1, x + dx + 0.1, 0.0, 6.0, -8.1, -7.9)
    for k in range(4):                                                      # aggregate bins
        x = 6.0 + k * 3.8
        m.box("concrete", x, x + 3.6, 0.0, 4.0, 8.0, 14.0)
        m.box(("aggregate", "sand", "gravel", "aggregate")[k], x + 0.2, x + 3.4, 4.0, 4.6, 8.2, 13.8)
    m.beam("paint_grey", (10.0, 4.5, 8.0), (2.0, 20.0, -2.0), 1.0)
    for z in (6.0, 12.0):                                                   # mixer lorries waiting
        m.box("paint_orange", -14.0, -11.6, 0.4, 3.2, z - 4.5, z - 2.0)
        m.tube("paint_white", (-12.8, 2.0, z - 2.0), (-12.8, 3.0, z + 3.5), 1.2, 0.8, seg=10)
        m.box("paint_grey", -13.9, -11.7, 0.4, 1.0, z - 4.5, z + 4.0)
    m.box("cladding_cream", hw - 10.0, hw - 1.0, 0.0, 3.0, hd - 8.0, hd - 1.0)   # office cabin


@work("harbour-warehouses", "Harbour-side warehouses",
      "A four-storey brick warehouse block of a working harbour, with loading doors on every floor, hoists under the gables and a crane on the quay.",
      "industrial", storeys=4, jobs=70, zones=["industrial"])
def harbour_block(m):
    w, d, st, n = 40.0, 24.0, 4.5, 4
    hw, hd = w / 2, d / 2
    top = n * st
    bays = 4
    bay = w / bays
    for i in range(bays):
        x0 = -hw + i * bay
        xm = x0 + bay / 2
        m.box(("brick_red", "brick_brown")[i % 2], x0, x0 + bay, 0.0, top, -hd, hd)
        m.gable_roof("slate", x0, x0 + bay, -hd - 0.2, hd + 0.2, top, 2.5, along="z")
        for y in sills(0, st, n):
            m.box("timber_dark", xm - 1.1, xm + 1.1, y - 0.9, y + 2.0, hd - 0.02, hd + 0.1)    # loading doors
            for dx in (-3.2, 3.2):
                m.box("window", xm + dx - 0.6, xm + dx + 0.6, y, y + 1.4, hd - 0.02, hd + 0.06)
        m.box("iron", xm - 0.12, xm + 0.12, top + 0.6, top + 0.9, hd, hd + 1.6)           # hoist beam
        m.box("iron", xm - 0.02, xm + 0.02, top - 3.0, top + 0.6, hd + 1.5, hd + 1.54)
        m.windows("window", "back", hw, hd, sills(0, st, n), 1.2, 1.4, 3.2, margin=1.5)
    m.box("concrete", -hw, hw, 0.0, 0.4, hd, hd + 6.0)                     # quay
    m.box("yellow_paint", hw - 6.0, hw - 4.0, 0.4, 14.0, hd + 2.0, hd + 4.0)   # quay crane
    m.beam("yellow_paint", (hw - 5.0, 14.0, hd + 3.0), (hw - 5.0, 18.0, hd - 8.0), 0.6)
    m.box("iron", hw - 5.05, hw - 4.95, 9.0, 17.6, hd - 7.95, hd - 7.85)


# =============================================================================
# Farms
# =============================================================================

def vine_rows(m, x0, x1, z0, z1, every=2.2):
    z = z0
    while z <= z1 + 0.01:
        m.box("earth", x0, x1, 0.0, 0.06, z - 0.5, z + 0.5)
        m.box("vine", x0, x1, 0.4, 1.5, z - 0.25, z + 0.25)
        x = x0
        while x <= x1 + 0.01:
            m.box("timber", x - 0.05, x + 0.05, 0.0, 1.7, z - 0.05, z + 0.05)
            x += 5.0
        z += every


def fruit_trees(m, x0, x1, z0, z1, every=4.0, mat="leaf_green", fruit=None, h=3.6):
    z = z0
    row = 0
    while z <= z1 + 0.01:
        x = x0 + (every / 2 if row % 2 else 0.0)
        while x <= x1 + 0.01:
            tree(m, x, z, h=h, crown=1.3, mat=mat)
            if fruit:
                m.box(fruit, x - 0.6, x + 0.6, h * 0.55, h * 0.6, z + 1.1, z + 1.25)
            x += every
        z += every
        row += 1


@work("vineyard-winery", "Vineyard and winery",
      "A family winery in whitewashed stone with a cellar door and a terrace, its vines in rows running up to the yard.",
      "agricultural", storeys=1, jobs=12, visitors=30, zones=["agricultural"], basement_levels=1)
def vineyard(m):
    m.box("whitewash", -12.0, 6.0, 0.0, 5.2, -9.0, -1.0)                   # winery and cellar
    m.gable_roof("terracotta", -12.4, 6.4, -9.4, -0.6, 5.2, 2.2, along="x")
    m.box("timber_dark", -4.0, -1.0, 0.0, 3.2, -1.02, -0.94)               # cellar doors
    for x in (-10.0, 2.0, 4.0):
        m.box("window", x - 0.5, x + 0.5, 1.2, 2.4, -1.02, -0.96)
    m.box("render_cream", 6.0, 12.0, 0.0, 4.0, -9.0, -3.0)                 # tasting room
    m.gable_roof("terracotta", 5.8, 12.2, -9.3, -2.7, 4.0, 1.4, along="z")
    m.box("glass", 6.5, 11.5, 0.4, 3.0, -2.98, -2.92)
    m.box("timber", 6.0, 12.0, 0.0, 0.3, -2.9, 1.0)                        # terrace
    m.box("canopy_white", 6.0, 12.0, 2.8, 2.9, -2.9, 1.0)
    m.box("steel", -12.0, -9.0, 0.0, 4.5, -12.0, -9.0)                     # fermentation tank yard
    for x in (-11.0, -10.0):
        m.frustum("paint_silver", x, -10.5, 0.45, 0.45, 0.0, 4.2, seg=8)
    vine_rows(m, -12.0, 12.0, 3.0, 13.0)


@work("orchard-packhouse", "Orchard and packhouse",
      "An apple and pear farm: a packhouse with a cold store, bins stacked in the yard and the first rows of fruit trees.",
      "agricultural", storeys=1, jobs=14, zones=["agricultural"])
def orchard(m):
    gable_shed(m, 20.0, 10.0, 6.0, 2.0, "cladding_green", "zinc")
    m.box("cladding_cream", 10.0, 16.0, 0.0, 6.5, -5.0, 5.0)              # cold store
    m.box("aluminium", 9.9, 16.1, 6.5, 6.8, -5.1, 5.1)
    roller_doors(m, 10.0, 5.0, [-4.0, 4.0], width=3.6, height=4.0)
    for i in range(6):                                                    # fruit bins
        x = -9.0 + (i % 3) * 1.4
        y = (i // 3) * 0.8
        m.box("timber", x - 0.6, x + 0.6, y, y + 0.75, 7.0, 8.2)
    fruit_trees(m, -10.0, 15.0, 10.0, 14.0, every=4.5, fruit="fruit_red")


@work("dairy-farm", "Dairy farm",
      "A dairy with a free-stall cow barn, a milking parlour, a silage clamp and a round slurry store.",
      "agricultural", storeys=1, jobs=6, households=1, zones=["agricultural"])
def dairy(m):
    w, d, h = 22.0, 12.0, 4.0
    hw, hd = w / 2, d / 2
    m.cbox("concrete_light", 0, 0, w, d, 0.0, 1.4)                        # barn: low walls, open sides
    m.box("timber_dark", -hw, hw, 1.4, h, -hd, -hd + 0.2)
    m.box("timber_dark", -hw, hw, 1.4, h, hd - 0.2, hd)
    for x in range(int(-hw), int(hw) + 1, 5):
        m.box("steel", x - 0.15, x + 0.15, 1.4, h, -hd + 0.2, hd - 0.2)
    m.gable_roof("cladding_green", -hw - 0.4, hw + 0.4, -hd - 0.6, hd + 0.6, h, 2.8, along="x")
    m.box("polythene", -hw - 0.1, hw + 0.1, h + 2.6, h + 2.85, -0.4, 0.4)   # ridge vent
    m.box("whitewash", hw, hw + 6.0, 0.0, 3.4, -hd, -hd + 7.0)             # milking parlour and dairy
    m.gable_roof("roof_red", hw - 0.2, hw + 6.2, -hd - 0.2, -hd + 7.2, 3.4, 1.4, along="z")
    m.box("concrete", -hw, -hw + 9.0, 0.0, 2.0, hd + 1.5, hd + 5.0)        # silage clamp
    m.box("silage", -hw + 0.4, -hw + 8.6, 0.0, 2.4, hd + 1.8, hd + 4.7)
    m.box("tyre", -hw + 0.4, -hw + 8.6, 2.4, 2.55, hd + 1.8, hd + 4.7)
    m.frustum("concrete", hw + 3.0, hd + 2.5, 3.0, 3.0, 0.0, 2.8, seg=14)  # slurry store
    m.frustum("water_dark", hw + 3.0, hd + 2.5, 2.85, 2.85, 2.4, 2.6, seg=14)
    m.box("render_cream", -2.0, 6.0, 0.0, 5.4, hd + 1.5, hd + 6.5)          # farmhouse
    m.gable_roof("roof_red", -2.3, 6.3, hd + 1.2, hd + 6.8, 5.4, 2.0, along="x")
    m.box("window", 0.0, 1.0, 3.2, 4.4, hd + 6.5, hd + 6.56)
    m.box("door", 3.0, 4.0, 0.0, 2.2, hd + 6.5, hd + 6.56)


@work("olive-mill", "Olive grove and mill",
      "An olive mill in stone with a press hall, oil store and shop, among the first rows of old olive trees.",
      "agricultural", storeys=1, jobs=10, visitors=15, zones=["agricultural"])
def olive_mill(m):
    m.box("render_ochre", -10.0, 6.0, 0.0, 6.0, -8.0, 0.0)                 # press hall
    m.gable_roof("terracotta", -10.3, 6.3, -8.4, 0.4, 6.0, 2.0, along="x")
    m.box("whitewash", 6.0, 11.0, 0.0, 4.2, -8.0, -2.0)                    # shop
    m.gable_roof("terracotta", 5.8, 11.2, -8.3, -1.7, 4.2, 1.4, along="z")
    m.box("timber_dark", -3.0, 0.0, 0.0, 3.4, -0.02, 0.06)
    m.box("window", 7.0, 10.0, 0.4, 2.6, -2.02, -1.96)
    chimney(m, "chimney", -8.0, -6.0, 0.6, 0.45, 9.0, mat="whitewash", cap="terracotta")
    for i in range(3):                                                     # oil tanks
        m.frustum("paint_silver", -12.0, -6.5 + i * 2.4, 0.9, 0.9, 0.0, 3.6, seg=8)
    olives = [(-10.0, 4.0), (-4.0, 4.5), (2.0, 4.0), (8.0, 4.5), (-7.0, 9.5), (-1.0, 10.0), (5.0, 9.5), (11.0, 10.0)]
    for x, z in olives:
        m.frustum("bark", x, z, 0.35, 0.25, 0.0, 1.6, seg=6)
        m.ellipsoid("leaf_olive", x, 2.6, z, 2.2, 1.3, 2.2, seg=7, rings=4)


@work("polytunnels", "Polytunnel range",
      "A range of plastic tunnels for strawberries, salads and flowers, with a packing shed and water tank.",
      "agricultural", storeys=1, jobs=12, zones=["agricultural"])
def polytunnels(m):
    span, length, h = 8.0, 20.0, 4.0
    tunnels = 3
    for i in range(tunnels):
        cx = -12.0 + i * (span + 0.5)
        segs = 8
        pts = []
        for k in range(segs + 1):
            a = math.pi * k / segs
            pts.append((cx - math.cos(a) * span / 2, math.sin(a) * h))
        for k in range(segs):
            (xa, ya), (xb, yb) = pts[k], pts[k + 1]
            m.solid("polythene", [(xa, ya, -length / 2), (xb, yb, -length / 2), (xb, yb, length / 2), (xa, ya, length / 2),
                                  (xa + 0.02, ya + 0.02, -length / 2), (xb + 0.02, yb + 0.02, length / 2)],
                    [(0, 1, 2, 3), (0, 1, 5, 4), (0, 3, 4), (1, 2, 5), (4, 5, 2, 3)])
        m.solid("polythene", [(p[0], p[1], length / 2) for p in pts] + [(cx, 0.0, length / 2)],
                [tuple(range(segs + 1))])
        m.box("door", cx - 0.8, cx + 0.8, 0.0, 2.2, length / 2 + 0.02, length / 2 + 0.08)
    gable_shed_at(m, 15.0, 2.0, 8.0, 10.0, 4.0, 1.4, "cladding_cream", "zinc")
    m.frustum("blue_paint", 15.0, -6.5, 2.0, 2.0, 0.0, 3.0, seg=12)


def gable_shed_at(m, cx, cz, w, d, h, rise, wall, roof):
    m.cbox(wall, cx, cz, w, d, 0.0, h)
    m.gable_roof(roof, cx - w / 2 - 0.3, cx + w / 2 + 0.3, cz - d / 2 - 0.3, cz + d / 2 + 0.3, h, rise, along="z")


# =============================================================================
# Writing
# =============================================================================

def centre(m):
    """Moves the model so the middle of its footprint is on the origin; returns the shift."""
    lo, hi = m.bounds()
    dx, dz = (lo[0] + hi[0]) / 2, (lo[2] + hi[2]) / 2
    for pos, _, _ in m.parts.values():
        pos[:] = [(round(x - dx, 4), y, round(z - dz, 4)) for x, y, z in pos]
    if hasattr(m, "anchors"):
        m.anchors = {k: (x - dx, y, z - dz) for k, (x, y, z) in m.anchors.items()}
    return dx, dz


def animation_toml(m):
    """The planned [animation] keys: smoke at chimneys, steam at vents (docs/ASSETS.md).
    The points go in a one-level [animation-points] table: the game's TOML
    reader (Core/Modding/TomlLite) takes one level of tables, not the dotted
    [animation.points] of the proposal."""
    points = getattr(m, "anchors", {})
    if not points:
        return ""
    living = [("smoke:" if name.startswith("chimney") else "steam:") + name for name in sorted(points)]
    lines = ["[animation]", "living = [" + ", ".join(f'"{x}"' for x in living) + "]", "", "[animation-points]"]
    lines += [f'{name} = [{num(x)}, {num(y)}, {num(z)}]' for name, (x, y, z) in sorted(points.items())]
    return "\n".join(lines) + "\n"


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
    # Build and test everything before writing anything.
    built, refused = [], []
    for a in PACK["assets"]:
        m = Mesh()
        a["build"](m)
        centre(m)
        lo, hi = m.bounds()
        w, d, h = hi[0] - lo[0], hi[2] - lo[2], hi[1] - max(0.0, lo[1])
        share = fit_share(a, w, d, h)
        for group in a["zones"]:
            if not any(v > 0 for z, v in share.items() if ZONES[z]["group"] == group):
                refused.append(f"{a['id']}: {w:.1f} x {d:.1f} x {h:.1f} m, {a['storeys']} storeys, "
                               f"fits no plot of the '{group}' zones under the default rules")
        built.append((a, m, lo, hi, share))
    if refused:
        sys.exit(chr(10).join(refused))

    for entry in sorted(os.listdir(assets_dir)):
        base = entry[:-5] if entry.endswith(".meta") else entry
        if base not in wanted:
            path = os.path.join(assets_dir, entry)
            shutil.rmtree(path) if os.path.isdir(path) else os.remove(path)
    with open(os.path.join(out, "manifest.toml"), "w", encoding="utf-8", newline="\n") as f:
        f.write(manifest())
    for a, m, lo, hi, share in built:
        folder = os.path.join(assets_dir, a["id"])
        os.makedirs(folder, exist_ok=True)
        write_glb(m, os.path.join(folder, "model.glb"), a["id"])
        text = asset_toml(a, lo, hi, SCRIPT)
        extra = animation_toml(m)
        with open(os.path.join(folder, "asset.toml"), "w", encoding="utf-8", newline="\n") as f:
            f.write(text + ("\n" + extra if extra else ""))
        if listing:
            fit = " ".join(f"{z}:{v:.0%}" for z, v in share.items() if v > 0)
            print(f"{a['id']:26} {a['type']:12} {hi[0]-lo[0]:5.1f} x {hi[2]-lo[2]:5.1f} x {hi[1]-max(0, lo[1]):5.1f} m  "
                  f"{a['jobs']:4d} jobs {m.triangles():5d} tris  grows in {fit}")
    write_metas(out)
    print(f"{len(PACK['assets'])} workplaces written to {os.path.relpath(out, REPO)}")


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--root", default=os.path.join(REPO, "Assets", "StreamingAssets", "Packages"),
                    help="folder the package folder is written into")
    ap.add_argument("--list", action="store_true", help="print each building's size, jobs, triangles and where it grows")
    args = ap.parse_args()
    write_pack(os.path.join(args.root, PACK_ID), args.list)


if __name__ == "__main__":
    main()
