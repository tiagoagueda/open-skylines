#!/usr/bin/env python3
"""Generates the base game's pack of utility works.

    python3 Tools/assets/europe_utilities.py [--list]

core.europe-utilities: a model for every utility facility the game builds
(Core/Utilities/UtilityCatalog.cs), so the network is drawn as real works
instead of boxes: grid connections, substations and transformer kiosks, a
solar farm, a waste-to-energy plant and a small hydro plant, the dispatched
plants (gas, coal, nuclear, biomass, large hydro), wind turbines on
land and at sea with their farms' substations (each turbine fills its site
across only: its rotor's span); water intakes,
wells, a desalination plant, reservoirs, a water tower and pumping
stations; wastewater treatment works, lift stations, storm outfalls,
retention basins and storm pumps. Also the lattice pylons of the 150 kV
and 220 kV lines, between core.europe-starter's 132 kV and 400 kV ones
(UtilityView stands them along the lines, see PYLON_CONDUCTORS).

Each model fills its facility's square footprint (UtilityCatalog's Size),
centred on the origin, its front (+Z) the side the facility's yaw points;
the asset id is the facility id with dashes (power.grid_hv is
power-grid-hv), which is how the game finds it (UtilityView). True 1:1
metric scale, sizes measured from the model, the same bytes on every run.
Original work, MIT like the rest of the repository; styles are generic
European, no real site is copied.
"""

import argparse
import math
import os
import shutil
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from lowpoly import Mesh, write_glb  # noqa: E402
from europe_starter import REPO, write_metas  # noqa: E402
from europe_starter import lattice_tower as pylon_tower  # noqa: E402  (the starter pack's pylons, same style)
from europe_city import asset_toml  # noqa: E402

PACK_ID = "core.europe-utilities"
PACK = dict(
    name="European utility works",
    description="Power, water, sewage and storm-water works for every utility facility in the game, each filling its site at true size.",
    comment="Utility works: a model for every facility of the utility networks.",
    assets=[])
VERSION = "1.0.0"
SCRIPT = "Tools/assets/europe_utilities.py"


def works(facility, name, description, size, jobs=0, basement_levels=0, depth_m=2.0, icon=None, rotor=False, parts=None):
    """Registers the model of a facility type: size is its square footprint (UtilityCatalog Size).
    A wind turbine (rotor=True) fills its size across only: the rotor's span; parts are its wind-driven nodes."""
    def wrap(fn):
        PACK["assets"].append(dict(
            id=facility.replace(".", "-").replace("_", "-"), facility=facility, name=name, description=description,
            type="utility", zones=[], storeys=1, households=0, jobs=jobs, visitors=0,
            basement_levels=basement_levels, depth_m=depth_m, footing=None, centred=True, icon=icon, size=size,
            rotor=rotor, parts=parts or [],
            build=lambda m, fn=fn, size=size: fn(m, size / 2)))
        return fn
    return wrap


def support(id, name, description, footing, depth_m):
    """Registers a line support (not a facility): it stands on its origin, its arms spread wider than its footing."""
    def wrap(fn):
        PACK["assets"].append(dict(
            id=id, facility=None, name=name, description=description,
            type="utility", zones=[], storeys=1, households=0, jobs=0, visitors=0,
            basement_levels=0, depth_m=depth_m, footing=footing, footing_at=None, centred=True, icon=None, size=None,
            rotor=False, parts=[], build=lambda m, fn=fn: fn(m)))
        return fn
    return wrap


# ---------------------------------------------------------------- helpers

def yard(m, h, mat="gravel", fence=True, gate=6.0, fence_h=2.4):
    """The site: a surface over the whole square, and a mesh fence along its edge with a gate in front."""
    m.box(mat, -h, h, 0.0, 0.08, -h, h)
    if not fence:
        return
    e = h - 0.05
    step = 3.0
    for side in range(4):
        for k in range(int(2 * e / step) + 1):
            t = -e + k * step
            x, z = [(t, -e), (e, t), (t, e), (-e, t)][side]
            if side == 2 and abs(t) < gate / 2:
                continue
            m.box("fence", x - 0.04, x + 0.04, 0.08, fence_h, z - 0.04, z + 0.04)
        for y in (fence_h - 0.06, 1.0, 0.25):
            if side in (0, 2):
                z = -e if side == 0 else e
                spans = [(-e, e)] if side == 0 else [(-e, -gate / 2), (gate / 2, e)]
                for a, b in spans:
                    m.box("fence", a, b, y - 0.03, y + 0.03, z - 0.02, z + 0.02)
            else:
                x = e if side == 1 else -e
                m.box("fence", x - 0.02, x + 0.02, y - 0.03, y + 0.03, -e, e)


def windows(m, cx, cz, w, d, ys, win_w=1.2, win_h=1.4, spacing=3.0, sides="fb", mat="window"):
    """Window strips on a box centred on (cx, cz): rows at heights ys (sills), on the chosen sides (f b l r)."""
    for side in sides:
        length = w if side in "fb" else d
        n = max(1, int((length - 1.0) // spacing))
        for i in range(n):
            t = -length / 2 + (length - (n - 1) * spacing) / 2 + i * spacing
            for y in ys:
                if side == "f":
                    m.box(mat, cx + t - win_w / 2, cx + t + win_w / 2, y, y + win_h, cz + d / 2, cz + d / 2 + 0.06)
                elif side == "b":
                    m.box(mat, cx + t - win_w / 2, cx + t + win_w / 2, y, y + win_h, cz - d / 2 - 0.06, cz - d / 2)
                elif side == "r":
                    m.box(mat, cx + w / 2, cx + w / 2 + 0.06, y, y + win_h, cz + t - win_w / 2, cz + t + win_w / 2)
                else:
                    m.box(mat, cx - w / 2 - 0.06, cx - w / 2, y, y + win_h, cz + t - win_w / 2, cz + t + win_w / 2)


def building(m, cx, cz, w, d, h, wall="concrete_light", roof="concrete_dark", rows=None, door_side="f", gable=False, roof_mat="roof_red"):
    """A plain works building: walls, a flat roof with a parapet (or a gable), windows and a door."""
    m.cbox(wall, cx, cz, w, d, 0.0, h)
    if gable:
        m.gable_roof(roof_mat, cx - w / 2 - 0.3, cx + w / 2 + 0.3, cz - d / 2 - 0.3, cz + d / 2 + 0.3, h, min(w, d) * 0.3, along="x" if w >= d else "z")
    else:
        m.cbox(roof, cx, cz, w + 0.2, d + 0.2, h, h + 0.4)
    if rows:
        windows(m, cx, cz, w, d, rows, sides="fblr")
    if door_side == "f":
        m.box("door", cx - 0.6, cx + 0.6, 0.0, 2.3, cz + d / 2, cz + d / 2 + 0.08)
    elif door_side == "r":
        m.box("door", cx + w / 2, cx + w / 2 + 0.08, 0.0, 2.3, cz - 0.6, cz + 0.6)


def kiosk(m, cx, cz, w, d, h, wall="concrete_light", doors=1, door_mat="steel"):
    m.cbox(wall, cx, cz, w, d, 0.0, h)
    m.cbox("concrete_dark", cx, cz, w + 0.16, d + 0.16, h, h + 0.15)
    for i in range(doors):
        x = cx + (i - (doors - 1) / 2) * (w / max(doors, 1))
        m.box(door_mat, x - 0.45, x + 0.45, 0.15, h - 0.35, cz + d / 2, cz + d / 2 + 0.04)


def tank(m, cx, cz, r, h, mat="concrete_light", roof="concrete_dark", cone=0.0, seg=20):
    m.frustum(mat, cx, cz, r, r, 0.0, h, seg=seg)
    if cone > 0:
        m.frustum(roof, cx, cz, r + 0.15, 0.0, h, h + cone, seg=seg)
    else:
        m.frustum(roof, cx, cz, r + 0.15, r + 0.15, h, h + 0.25, seg=seg)


def round_basin(m, cx, cz, r, wall_h=1.2, water="water", bridge=True, seg=24):
    """An open round tank (clarifier, thickener): a wall, water just below its top, a scraper bridge."""
    for i in range(seg):
        a0, a1 = 2 * math.pi * i / seg, 2 * math.pi * (i + 1) / seg
        p = [(cx + r * math.cos(a0), 0, cz + r * math.sin(a0)), (cx + r * math.cos(a1), 0, cz + r * math.sin(a1)),
             (cx + (r - 0.35) * math.cos(a1), 0, cz + (r - 0.35) * math.sin(a1)), (cx + (r - 0.35) * math.cos(a0), 0, cz + (r - 0.35) * math.sin(a0))]
        pts = p + [(x, wall_h, z) for x, _, z in p]
        m.solid("concrete", pts, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])
    m.frustum(water, cx, cz, r - 0.35, r - 0.35, 0.0, wall_h - 0.25, seg=seg)
    if bridge:
        m.box("steel", cx - 0.6, cx + 0.6, wall_h, wall_h + 0.9, cz - r, cz + r)
        m.frustum("concrete_dark", cx, cz, 1.0, 1.0, 0.0, wall_h + 1.0, seg=8)


def rect_basin(m, cx, cz, w, d, wall_h=1.3, water="water", walkways=0):
    """An open rectangular tank (aeration, settling, filter): walls, water, optional cross walkways."""
    t = 0.35
    m.box("concrete", cx - w / 2, cx + w / 2, 0.0, wall_h, cz - d / 2, cz - d / 2 + t)
    m.box("concrete", cx - w / 2, cx + w / 2, 0.0, wall_h, cz + d / 2 - t, cz + d / 2)
    m.box("concrete", cx - w / 2, cx - w / 2 + t, 0.0, wall_h, cz - d / 2, cz + d / 2)
    m.box("concrete", cx + w / 2 - t, cx + w / 2, 0.0, wall_h, cz - d / 2, cz + d / 2)
    m.box(water, cx - w / 2 + t, cx + w / 2 - t, 0.0, wall_h - 0.3, cz - d / 2 + t, cz + d / 2 - t)
    for k in range(walkways):
        x = cx - w / 2 + w * (k + 1) / (walkways + 1)
        m.box("steel", x - 0.6, x + 0.6, wall_h, wall_h + 0.1, cz - d / 2, cz + d / 2)
        m.box("concrete", x - 0.18, x + 0.18, 0.0, wall_h, cz - d / 2, cz + d / 2)


def pipe(m, a, b, r=0.3, mat="steel"):
    m.tube(mat, a, b, r, r, seg=8)


def transformer(m, cx, cz, s=1.0):
    """A power transformer on its plinth: tank, cooling radiators, bushings."""
    m.cbox("concrete", cx, cz, 6.0 * s, 8.0 * s, 0.0, 0.4)
    m.cbox("green_paint", cx, cz, 4.4 * s, 6.0 * s, 0.4, 3.6 * s)
    for z in (-1, 1):
        m.cbox("green_paint", cx, cz + z * 3.4 * s, 3.6 * s, 0.8 * s, 0.6, 3.0 * s)
    for bx in (-1.2, 0.0, 1.2):
        m.frustum("insulator", cx + bx * s, cz - 1.5 * s, 0.15, 0.1, 3.6 * s, 5.2 * s, seg=6)


def gantry(m, x0, x1, z, h=12.0):
    """A steel portal where overhead lines come in."""
    for x in (x0, x1):
        m.box("steel", x - 0.2, x + 0.2, 0.0, h, z - 0.2, z + 0.2)
    m.box("steel", x0 - 0.2, x1 + 0.2, h - 0.5, h, z - 0.25, z + 0.25)
    for k in range(3):
        x = x0 + (x1 - x0) * (k + 1) / 4
        m.frustum("insulator", x, z, 0.12, 0.08, h - 2.0, h - 0.5, seg=6)


def breaker(m, cx, cz):
    m.box("concrete", cx - 0.6, cx + 0.6, 0.0, 0.3, cz - 0.6, cz + 0.6)
    m.box("steel", cx - 0.1, cx + 0.1, 0.3, 3.0, cz - 0.1, cz + 0.1)
    m.frustum("insulator", cx, cz, 0.18, 0.12, 3.0, 4.6, seg=6)


# ================================================================= power

@works("power.grid_hv", "National grid connection", "A 60 kV switching yard where the town takes power from the national grid: gantries, breakers, two transformers and a control building, fenced.", 60.0, jobs=2, basement_levels=1, depth_m=4.5, icon="zap")
def grid_hv(m, h):
    yard(m, h)
    for z in (-12.0, 12.0):
        gantry(m, -20.0, 20.0, z, 16.0)
    for x in (-14.0, -7.0, 0.0, 7.0, 14.0):
        breaker(m, x, 0.0)
    transformer(m, -12.0, 20.0)
    transformer(m, 4.0, 20.0)
    building(m, 20.0, 18.0, 12.0, 10.0, 4.5, wall="brick_red", rows=[1.2])


@works("power.grid_mv", "Distribution feeder connection", "A small fenced switchgear building where a 15 kV feeder from the regional network comes in.", 12.0, depth_m=1.5, icon="zap")
def grid_mv(m, h):
    yard(m, h, gate=3.0)
    kiosk(m, 0.0, -1.0, 7.0, 4.0, 3.2, doors=3)


@works("power.substation", "Substation", "A 60/15 kV substation: two transformers of 20 MVA, the incoming gantry, switchgear and a control building, fenced.", 50.0, jobs=2, basement_levels=1, depth_m=4.5, icon="zap")
def substation(m, h):
    yard(m, h)
    gantry(m, -16.0, 16.0, -16.0, 14.0)
    for x in (-15.0, -7.5, 7.5, 15.0):
        breaker(m, x, -8.0)
    transformer(m, -8.0, 4.0)
    transformer(m, 8.0, 4.0)
    building(m, 0.0, 17.0, 20.0, 8.0, 4.2, wall="concrete_light", rows=[1.2])


# The national grid (issue #249): switching yards and substations at 150, 220 and 400 kV, scaled with the voltage:
# taller gantries, wider bays, bigger transformers. Each fills its site (UtilityCatalog Size).

def vhv_yard(m, h, gantry_h, bays, transformers, s, building_w, building_d, building_h=4.5):
    """A very-high-voltage yard: two rows of gantries over the busbars, a breaker per bay, the transformers and a control building."""
    yard(m, h)
    span = h - 6.0
    for z in (-h * 0.62, -h * 0.30):
        gantry(m, -span, span, z, gantry_h)
    for k in range(bays):
        x = -span + 2.0 + (2 * span - 4.0) * (k + 0.5) / bays
        breaker(m, x, -h * 0.46)
        breaker(m, x, -h * 0.14)
    for k in range(transformers):
        x = -span + 4.0 * s + (2 * span - 8.0 * s) * (k + 0.5) / transformers
        transformer(m, x, h * 0.18, s)
    building(m, h - building_w / 2 - 4.0, h - building_d / 2 - 4.0, building_w, building_d, building_h, wall="concrete_light", rows=[1.2])


@works("power.grid_150", "National grid connection, 150 kV", "A 150 kV switching yard where the national grid reaches the map: gantries, breakers, two transformers and a control building, fenced.", 70.0, jobs=2, basement_levels=1, depth_m=4.5, icon="zap")
def grid_150(m, h):
    vhv_yard(m, h, 18.0, 5, 2, 1.3, 14.0, 9.0)


@works("power.grid_220", "National grid connection, 220 kV", "A 220 kV switching yard where the national grid reaches the map: tall gantries, breakers, two transformers and a control building, fenced.", 90.0, jobs=3, basement_levels=1, depth_m=4.5, icon="zap")
def grid_220(m, h):
    vhv_yard(m, h, 22.0, 6, 2, 1.6, 16.0, 10.0)


@works("power.grid_400", "National grid connection, 400 kV", "A 400 kV switching yard where the national grid reaches the map: very tall gantries over wide bays, breakers, two large transformers and a control building, fenced.", 120.0, jobs=4, basement_levels=1, depth_m=4.5, icon="zap")
def grid_400(m, h):
    vhv_yard(m, h, 28.0, 6, 2, 2.0, 20.0, 12.0)


@works("power.substation_150", "Substation, 150/60 kV", "A 150/60 kV substation of the national grid: two transformers of 63 MVA, the incoming gantries, breakers and a control building, fenced.", 70.0, jobs=2, basement_levels=1, depth_m=4.5, icon="zap")
def substation_150(m, h):
    vhv_yard(m, h, 18.0, 4, 2, 1.3, 16.0, 8.0)


@works("power.substation_220", "Substation, 220/60 kV", "A 220/60 kV substation of the national grid: two transformers of 126 MVA, tall gantries, breakers and a control building, fenced.", 90.0, jobs=3, basement_levels=1, depth_m=4.5, icon="zap")
def substation_220(m, h):
    vhv_yard(m, h, 22.0, 5, 2, 1.6, 18.0, 9.0)


@works("power.substation_400", "Substation, 400/60 kV", "A 400/60 kV substation of the national grid: two transformers of 170 MVA, very tall gantries, breakers and a control building, fenced.", 110.0, jobs=3, basement_levels=1, depth_m=4.5, icon="zap")
def substation_400(m, h):
    vhv_yard(m, h, 28.0, 5, 2, 1.9, 20.0, 10.0)


@works("power.substation_400_220", "Autotransformer substation, 400/220 kV", "A 400/220 kV substation of the national grid: a bank of three single-phase autotransformers of 450 MVA, gantries at both voltages, breakers and a control building, fenced.", 120.0, jobs=4, basement_levels=1, depth_m=4.5, icon="zap")
def substation_400_220(m, h):
    vhv_yard(m, h, 28.0, 6, 3, 1.7, 20.0, 12.0)


@works("power.substation_400_150", "Autotransformer substation, 400/150 kV", "A 400/150 kV substation of the national grid: a bank of three single-phase autotransformers of 450 MVA, gantries at both voltages, breakers and a control building, fenced.", 120.0, jobs=4, basement_levels=1, depth_m=4.5, icon="zap")
def substation_400_150(m, h):
    vhv_yard(m, h, 28.0, 5, 3, 1.7, 20.0, 12.0)


# The pylons of the 150 and 220 kV lines (issue #249), in the style of core.europe-starter's 132 and 400 kV ones
# (europe_starter.lattice_tower): the line runs along Z, the crossarms reach along X, a double circuit of three
# conductors hanging from the insulators at the arms' ends, 3 m below each arm. As tall as
# OverheadSpans.SupportHeight gives the line (32 and 40 m). UtilityView hangs the wires where PYLON_CONDUCTORS
# says (across the line, above the ground); keep its table in step with these arms.
PYLON_ARMS = {
    "pylon-150kv": (31.0, 6.5, 1.2, [(20.0, 12.0), (24.5, 15.0), (29.0, 11.0)], 32.0),
    "pylon-220kv": (38.5, 8.0, 1.4, [(25.0, 17.0), (31.0, 21.0), (36.5, 15.0)], 40.0),
}
PYLON_CONDUCTORS = {k: [(round(span / 2 - 0.3, 2), ay - 3.0) for ay, span in arms]
                    for k, (_, _, _, arms, _) in PYLON_ARMS.items()}


def pylon(m, id):
    height, base, top, arms, peak = PYLON_ARMS[id]
    pylon_tower(m, height, base, top, arms)
    m.frustum("steel", 0, 0, 0.5, 0.0, height, peak, seg=4)                          # the earth wire's peak


@support("pylon-150kv", "Transmission pylon (150 kV)", "A 32 m lattice pylon for 150 kV transmission lines, two circuits of three conductors.", (7.0, 7.0), 3.5)
def pylon_150kv(m):
    pylon(m, "pylon-150kv")


@support("pylon-220kv", "Transmission pylon (220 kV)", "A 40 m lattice pylon for 220 kV transmission lines, two circuits of three conductors.", (8.5, 8.5), 3.5)
def pylon_220kv(m):
    pylon(m, "pylon-220kv")


@works("power.transformer", "Transformer kiosk", "A kiosk transformer stepping 15 kV down to the street's 400 V, on its slab.", 4.0, depth_m=1.2, icon="zap")
def transformer_kiosk(m, h):
    m.box("concrete", -h, h, 0.0, 0.1, -h, h)
    kiosk(m, 0.0, 0.0, 2.6, 2.0, 2.4, wall="concrete_light", doors=2)
    m.box("yellow_paint", -0.15, 0.15, 1.7, 2.0, 1.0, 1.06)


@works("power.solar", "Solar farm", "A 5 MW solar farm: rows of panels tilted to the sun, inverter cabins and a fence round the field.", 320.0, jobs=2, depth_m=1.5, icon="sun")
def solar(m, h):
    yard(m, h, mat="grass", gate=8.0)
    rows = 34
    span = 2 * h - 24.0
    tilt = math.radians(25.0)
    depth = 4.0
    for r in range(rows):
        z = -h + 14.0 + r * (2 * h - 28.0) / (rows - 1)
        x0, x1 = -span / 2, span / 2
        y0, y1 = 0.6, 0.6 + depth * math.sin(tilt)
        z0, z1 = z + depth * math.cos(tilt) / 2, z - depth * math.cos(tilt) / 2
        p = [(x0, y0, z0), (x1, y0, z0), (x1, y1, z1), (x0, y1, z1),
             (x0, y0 + 0.05, z0), (x1, y0 + 0.05, z0), (x1, y1 + 0.05, z1), (x0, y1 + 0.05, z1)]
        m.solid("solar", p, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])
        for k in range(7):
            x = x0 + (x1 - x0) * (k + 0.5) / 7
            m.box("steel", x - 0.05, x + 0.05, 0.0, y1, z1 - 0.05, z1 + 0.05)
    for x in (-60.0, 0.0, 60.0):
        kiosk(m, x, h - 10.0, 6.0, 2.5, 2.6, wall="concrete_light", doors=2)


# A drawn solar plant (issue #42): the player lays out the field of panels (SolarPlantView draws them and the
# fence round it); this is its service building, on its 16 m site by the road the facility faces.
@works("power.solar_plant", "Solar plant service building", "The service building of a solar plant: the inverter and control room, the 15 kV transformer, the switchgear kiosk and the string combiner boxes, fenced.", 16.0, jobs=1, depth_m=1.5, icon="sun")
def solar_plant(m, h):
    yard(m, h, gate=4.0)
    m.box("concrete", -2.0, 2.0, 0.08, 0.1, -2.25, h - 0.05)                         # the track in from the gate
    building(m, -3.0, -4.5, 8.0, 4.5, 3.2, wall="concrete_light", rows=[1.2])       # inverters and control room
    for x in (-6.3, 0.2):                                                            # the inverters' cooling louvres
        m.box("steel", x - 0.5, x + 0.5, 0.4, 1.4, -2.25, -2.19)
    m.cbox("trim_white", -5.0, -5.0, 1.2, 1.0, 3.6, 4.2)                             # air conditioning on the roof
    transformer(m, 4.5, -4.0, 0.5)                                                   # 15 kV step-up transformer
    m.cbox("concrete_dark", 2.0, -4.0, 2.0, 0.6, 0.08, 0.14)                         # cable trench cover to it
    kiosk(m, 4.5, 3.5, 2.6, 2.0, 2.4, doors=1)                                       # 15 kV switchgear and meter, to the grid
    for x in (-7.0, -5.5, -4.0):                                                     # string combiner boxes, cables from the field
        m.box("steel", x - 0.05, x + 0.05, 0.0, 0.6, 2.45, 2.55)
        m.cbox("paint_grey", x, 2.5, 0.8, 0.4, 0.6, 1.5)


@works("power.waste_to_energy", "Waste-to-energy plant", "A 10 MW plant burning the town's waste: tipping hall, boiler house, flue-gas cleaning, a 70 m stack and air-cooled condensers.", 120.0, jobs=40, basement_levels=2, depth_m=12.0, icon="factory")
def waste_to_energy(m, h):
    yard(m, h, mat="concrete")
    m.cbox("concrete_light", -10.0, 0.0, 60.0, 40.0, 0.0, 24.0)          # boiler house
    m.cbox("zinc", -10.0, 0.0, 60.4, 40.4, 24.0, 26.0)
    m.cbox("concrete", -10.0, 30.0, 40.0, 18.0, 0.0, 14.0)               # tipping hall, lorries enter in front
    for x in (-24.0, -14.0, -4.0, 6.0):
        m.box("steel", x - 3.5, x + 3.5, 0.0, 6.0, 39.0, 39.1)
    windows(m, -10.0, 0.0, 60.0, 40.0, [6.0, 14.0], win_w=4.0, win_h=3.0, spacing=8.0, sides="fbl")
    m.cbox("steel", 32.0, -10.0, 18.0, 16.0, 0.0, 16.0)                  # flue-gas cleaning
    m.cbox("concrete_dark", 32.0, 22.0, 20.0, 30.0, 8.0, 18.0)           # air-cooled condenser deck
    for x in (25.0, 32.0, 39.0):
        for z in (12.0, 22.0, 32.0):
            m.box("steel", x - 0.3, x + 0.3, 0.0, 8.0, z - 0.3, z + 0.3)
    m.frustum("trim_white", 45.0, -38.0, 3.0, 2.4, 0.0, 62.0, seg=16)   # stack
    m.frustum("red_paint", 45.0, -38.0, 2.45, 2.35, 62.0, 66.0, seg=16)
    m.frustum("trim_white", 45.0, -38.0, 2.35, 2.3, 66.0, 70.0, seg=16)
    pipe(m, (40.0, 14.0, -12.0), (45.0, 14.0, -36.0), r=1.2)
    building(m, -45.0, -42.0, 20.0, 14.0, 7.0, rows=[1.2, 4.2])


@works("power.small_hydro", "Small hydro plant", "A 2 MW run-of-river powerhouse: the penstock coming down to it, the turbine hall and the tailrace back to the river.", 30.0, jobs=2, basement_levels=2, depth_m=8.0, icon="waves")
def small_hydro(m, h):
    yard(m, h, mat="concrete", gate=4.0)
    building(m, 0.0, -2.0, 14.0, 10.0, 8.0, wall="render_cream", rows=[1.5, 4.5], gable=True)
    pipe(m, (0.0, 1.2, -h + 0.5), (0.0, 1.2, -7.0), r=1.0)
    m.box("concrete", -h + 0.5, -3.5, 0.0, 1.5, h - 7.0, h - 0.5)          # tailrace walls
    m.box("concrete", 3.5, h - 0.5, 0.0, 1.5, h - 7.0, h - 0.5)
    m.box("water", -3.5, 3.5, 0.0, 0.9, 3.0, h - 0.3)
    m.cbox("concrete", 0.0, 3.4, 7.0, 0.8, 0.0, 1.5)


# Dispatched power plants (issue #247): gas, coal, nuclear, biomass and large hydro, sized for a town's 60 kV
# and 15 kV networks. Each has its switchyard with the step-up transformer and the gantry its line leaves from.

def switchyard(m, cx, cz, w=24.0, s=1.0):
    """A plant's switchyard: the step-up transformer, a breaker bay and the outgoing gantry, on gravel."""
    m.cbox("gravel", cx, cz, w, w * 0.8, 0.08, 0.12)
    transformer(m, cx - w / 4, cz, s=s)
    breaker(m, cx + w / 8, cz)
    gantry(m, cx - w / 2 + 1.0, cx + w / 2 - 1.0, cz - w * 0.3, h=12.0 * s)


def cooling_tower(m, cx, cz, r, height):
    """A natural-draught cooling tower: the hyperbolic shell narrowing to its throat and flaring at the top, on legs."""
    throat = height * 0.75
    m.frustum("concrete_light", cx, cz, r, r * 0.62, 3.0, throat, seg=24)
    m.frustum("concrete_light", cx, cz, r * 0.62, r * 0.68, throat, height, seg=24)
    m.frustum("water", cx, cz, r * 0.98, r * 0.98, 0.0, 1.0, seg=24)        # the pond under it
    for k in range(12):
        a = 2 * math.pi * k / 12
        m.cbox("concrete", cx + r * 0.95 * math.cos(a), cz + r * 0.95 * math.sin(a), 0.8, 0.8, 0.0, 3.0)


@works("power.gas_ccgt", "Combined-cycle gas plant", "A 50 MW combined-cycle plant: the gas turbine and steam turbine hall, the heat-recovery boiler and its 50 m stack, air-cooled condensers on their deck, the gas receiving station and the switchyard.", 160.0, jobs=25, basement_levels=1, depth_m=6.0, icon="flame")
def gas_ccgt(m, h):
    yard(m, h, mat="concrete", gate=10.0)
    building(m, -22.0, -8.0, 56.0, 28.0, 22.0, wall="paint_grey", roof="concrete_dark", rows=[3.0, 12.0])   # turbine hall
    m.cbox("steel", 22.0, -8.0, 16.0, 30.0, 0.0, 30.0)                                  # heat-recovery steam generator
    m.cbox("paint_grey", 22.0, -8.0, 16.6, 30.6, 30.0, 31.0)
    pipe(m, (6.0, 12.0, -8.0), (14.0, 12.0, -8.0), r=2.5, mat="paint_grey")          # exhaust duct from the gas turbine
    m.frustum("steel", 40.0, -8.0, 3.2, 2.8, 0.0, 50.0, seg=16)                         # stack
    m.frustum("red_paint", 40.0, -8.0, 2.85, 2.8, 46.0, 48.0, seg=16)
    m.cbox("concrete_dark", -5.0, 48.0, 70.0, 26.0, 18.0, 20.0)                         # air-cooled condenser deck
    for x in range(-35, 31, 13):
        for z in (40.0, 56.0):
            m.box("steel", x - 0.4, x + 0.4, 0.0, 18.0, z - 0.4, z + 0.4)
    for x in (-30.0, -17.0, -4.0, 9.0, 22.0):
        for z in (42.0, 54.0):
            m.frustum("paint_grey", x, z, 4.5, 4.5, 20.0, 23.0, seg=12)                 # fan stacks
    for x in (-62.0, -56.0):                                                            # gas receiving station
        pipe(m, (x, 1.2, -h + 1.0), (x, 1.2, -50.0), r=0.5, mat="yellow_paint")
    m.cbox("concrete_light", -59.0, -46.0, 12.0, 8.0, 0.0, 4.0)
    switchyard(m, 50.0, 52.0, w=30.0)
    building(m, -60.0, 60.0, 22.0, 14.0, 8.0, rows=[1.2, 4.8])                         # control and offices


@works("power.gas_peaker", "Gas turbine peaking plant", "A 20 MW peaking plant that starts in minutes: two aero-derivative gas turbines in their acoustic enclosures, their exhaust stacks, the gas station and the transformer.", 60.0, jobs=3, depth_m=3.0, icon="flame")
def gas_peaker(m, h):
    yard(m, h, mat="concrete", gate=6.0)
    for x in (-10.0, 10.0):
        m.cbox("paint_grey", x, 2.0, 8.0, 18.0, 0.0, 7.0)                              # turbine enclosure
        m.cbox("paint_grey", x, 14.0, 6.0, 6.0, 0.0, 9.0)                              # air intake filter house
        m.cbox("steel", x, -11.0, 5.0, 5.0, 0.0, 6.0)                                   # exhaust silencer
        m.frustum("steel", x, -11.0, 2.0, 1.8, 6.0, 22.0, seg=12)                       # stack
    pipe(m, (-h + 1.0, 1.0, 22.0), (-14.0, 1.0, 22.0), r=0.3, mat="yellow_paint")
    transformer(m, 21.0, 20.0, s=0.8)
    kiosk(m, -22.0, -22.0, 8.0, 6.0, 3.5)


@works("power.coal", "Coal-fired power plant", "A 50 MW coal-fired plant by the water: the coal yard with its heaps and conveyor, the boiler house, the turbine hall, flue-gas cleaning, a 100 m chimney, a cooling tower and the switchyard.", 220.0, jobs=60, basement_levels=1, depth_m=8.0, icon="factory")
def coal(m, h):
    yard(m, h, mat="concrete", gate=12.0)
    for x, z, r, ht in ((-70.0, 60.0, 22.0, 12.0), (-30.0, 70.0, 18.0, 10.0), (-75.0, 15.0, 16.0, 9.0)):
        m.frustum("asphalt", x, z, r, 3.0, 0.08, ht, seg=14)                          # coal heaps
    m.beam("paint_grey", (-45.0, 2.0, 45.0), (-20.0, 34.0, -10.0), 2.5)                # conveyor up to the bunkers
    building(m, -10.0, -25.0, 36.0, 30.0, 48.0, wall="concrete_light", rows=[4.0, 20.0, 36.0])   # boiler house
    building(m, 28.0, -25.0, 34.0, 26.0, 24.0, wall="brick_red", rows=[3.0, 13.0])     # turbine hall
    m.cbox("steel", -10.0, -60.0, 26.0, 16.0, 0.0, 22.0)                                # precipitator and desulphurisation
    m.frustum("concrete_light", -10.0, -85.0, 5.0, 3.4, 0.0, 100.0, seg=16)            # chimney
    m.frustum("red_paint", -10.0, -85.0, 3.5, 3.4, 92.0, 96.0, seg=16)
    pipe(m, (-10.0, 16.0, -68.0), (-10.0, 16.0, -80.0), r=2.2)
    cooling_tower(m, 65.0, 50.0, 30.0, 60.0)
    switchyard(m, 75.0, -70.0, w=34.0)
    building(m, 70.0, -25.0, 24.0, 16.0, 9.0, rows=[1.2, 5.0])                         # control and offices


@works("power.nuclear", "Small modular reactor", "A 60 MW small modular reactor by the water: the round containment building, the reactor auxiliary and turbine halls, mechanical-draught cooling towers, a double security fence and the switchyard.", 200.0, jobs=90, basement_levels=3, depth_m=25.0, icon="zap")
def nuclear(m, h):
    yard(m, h, mat="grass", gate=10.0, fence_h=3.5)
    e = h - 12.0                                                                        # the inner security fence
    for (x0, x1, z0, z1) in ((-e, e, -e, -e + 0.1), (-e, e, e - 0.1, e), (-e, -e + 0.1, -e, e), (e - 0.1, e, -e, e)):
        m.box("fence", x0, x1, 0.0, 3.0, z0, z1)
    m.cbox("concrete", 0.0, 0.0, 2 * e - 4.0, 2 * e - 4.0, 0.08, 0.12)
    m.frustum("concrete_light", -20.0, -15.0, 16.0, 16.0, 0.0, 36.0, seg=24)           # containment
    m.ellipsoid("concrete_light", -20.0, 36.0, -15.0, 16.0, 11.0, 16.0, seg=24, rings=8)
    building(m, -20.0, 14.0, 34.0, 20.0, 20.0, rows=[3.0, 11.0])                       # reactor auxiliary building
    building(m, 20.0, -15.0, 30.0, 26.0, 22.0, wall="paint_grey", rows=[3.0, 12.0])     # turbine hall
    for z in (-60.0, -46.0):                                                            # mechanical-draught cooling towers
        m.cbox("concrete", 20.0, z, 60.0, 12.0, 0.0, 14.0)
        for x in (-2.0, 13.0, 28.0, 43.0):
            m.frustum("concrete_light", x, z, 4.6, 4.2, 14.0, 18.0, seg=12)
    switchyard(m, 55.0, 30.0, w=30.0)
    building(m, -55.0, 55.0, 24.0, 16.0, 10.0, rows=[1.2, 5.5])                        # offices and visitors
    kiosk(m, 0.0, h - 18.0, 8.0, 5.0, 3.5)                                              # gatehouse


@works("power.biomass", "Biomass power plant", "A 10 MW plant burning forest residues and wood chips: the log yard, the chip store and conveyor, the boiler house, its 55 m chimney, air-cooled condensers and the switchyard.", 110.0, jobs=20, basement_levels=1, depth_m=6.0, icon="trees")
def biomass(m, h):
    yard(m, h, mat="concrete", gate=10.0)
    for z in (24.0, 32.0, 40.0):                                                        # stacks of logs
        m.cbox("timber", -38.0, z, 22.0, 5.0, 0.08, 4.0)
    m.cbox("timber", -10.0, 30.0, 30.0, 24.0, 0.0, 12.0)                               # chip store
    m.cbox("zinc", -10.0, 30.0, 31.0, 25.0, 12.0, 13.0)
    m.beam("paint_grey", (-10.0, 6.0, 18.0), (2.0, 22.0, 2.0), 2.0)                    # conveyor to the boiler
    building(m, 8.0, -8.0, 26.0, 20.0, 30.0, wall="render_cream", rows=[3.0, 14.0, 24.0])  # boiler house
    building(m, -22.0, -14.0, 22.0, 16.0, 14.0, wall="paint_grey", rows=[3.0, 9.0])     # turbine hall
    m.cbox("steel", 30.0, -10.0, 10.0, 12.0, 0.0, 14.0)                                 # flue-gas filters
    m.frustum("concrete_light", 40.0, -30.0, 2.4, 1.8, 0.0, 55.0, seg=14)              # chimney
    m.cbox("concrete_dark", 30.0, 30.0, 28.0, 20.0, 12.0, 14.0)                         # air-cooled condenser deck
    for x in (20.0, 40.0):
        for z in (22.0, 38.0):
            m.box("steel", x - 0.3, x + 0.3, 0.0, 12.0, z - 0.3, z + 0.3)
    switchyard(m, -36.0, -40.0, w=22.0, s=0.8)


@works("power.large_hydro", "Hydroelectric power station", "The 40 MW powerhouse of a hydro scheme at the foot of a dam: three penstocks coming down to the turbine hall, the tailrace back to the river and the switchyard on the deck.", 70.0, jobs=6, basement_levels=3, depth_m=20.0, icon="waves")
def large_hydro(m, h):
    yard(m, h, mat="concrete", gate=6.0)
    building(m, 0.0, -6.0, 46.0, 20.0, 18.0, wall="concrete_light", rows=[2.0, 9.0])   # turbine hall
    for x in (-14.0, 0.0, 14.0):                                                        # penstocks from the dam
        m.tube("steel", (x, 14.0, -h + 3.0), (x, 3.0, -16.0), 2.2, 2.2, seg=12)
        m.cbox("concrete", x, -h + 3.0, 6.0, 5.0, 0.0, 14.0)                            # anchor blocks
    m.box("concrete", -h + 0.5, -26.0, 0.0, 3.0, 4.0, h - 0.5)                          # tailrace walls
    m.box("concrete", 26.0, h - 0.5, 0.0, 3.0, 4.0, h - 0.5)
    m.box("water", -26.0, 26.0, 0.0, 1.2, 6.0, h - 0.3)
    m.cbox("concrete_dark", 0.0, 10.0, 52.0, 8.0, 3.0, 4.0)                             # the deck over the draft tubes
    transformer(m, -16.0, 10.0, s=0.9)
    transformer(m, 16.0, 10.0, s=0.9)
    gantry(m, -24.0, 24.0, 14.5, h=14.0)


# Storage (issue #248): a battery park and a pumped-storage station, charging from cheap surplus and giving it back.

@works("power.battery", "Battery storage", "A 20 MW, 40 MWh battery park: rows of lithium-ion containers with their cooling units, the inverter skids, the 15 kV transformer and switchgear, fenced.", 40.0, jobs=1, depth_m=1.5, icon="battery-charging")
def battery(m, h):
    yard(m, h, gate=5.0)
    for x in (-8.0, 6.0):
        for z in (-14.0, -10.0, -6.0, -2.0, 2.0, 6.0):
            m.cbox("concrete", x, z, 12.6, 2.8, 0.08, 0.35)                              # the plinth
            m.cbox("paint_grey", x, z, 12.2, 2.44, 0.35, 3.25)                          # a battery container
            for k in (-4.0, 0.0, 4.0):
                m.cbox("trim_white", x + k, z, 1.4, 1.6, 3.25, 3.75)                    # its cooling units
    for z in (-12.0, -4.0, 4.0):
        m.cbox("concrete", 15.5, z, 3.2, 3.2, 0.08, 0.3)
        m.cbox("trim_white", 15.5, z, 2.6, 2.6, 0.3, 2.6)                               # inverter skids
    transformer(m, 15.0, 13.0, s=0.6)
    kiosk(m, -10.0, 14.0, 7.0, 4.0, 3.2, doors=2)                                       # 15 kV switchgear


@works("power.pumped_storage", "Pumped-storage hydro station", "A 40 MW pumped-storage station: two reversible pump-turbines in their hall, the penstocks from the upper reservoir, the surge tower, the tailrace to the lower reservoir and the switchyard.", 70.0, jobs=6, basement_levels=3, depth_m=25.0, icon="waves")
def pumped_storage(m, h):
    yard(m, h, mat="concrete", gate=6.0)
    building(m, 0.0, -4.0, 40.0, 22.0, 20.0, wall="concrete_light", rows=[2.0, 10.0])   # pump-turbine hall
    for x in (-9.0, 9.0):                                                               # penstocks from the upper reservoir
        m.tube("steel", (x, 16.0, -h + 3.0), (x, 3.0, -15.0), 2.6, 2.6, seg=12)
        m.cbox("concrete", x, -h + 3.0, 7.0, 5.0, 0.0, 16.0)                            # anchor blocks
    m.frustum("concrete", -24.0, -24.0, 5.0, 4.4, 0.0, 26.0, seg=16)                   # surge tower
    m.frustum("concrete_dark", -24.0, -24.0, 4.6, 4.6, 26.0, 27.0, seg=16)
    m.box("concrete", -h + 0.5, -22.0, 0.0, 3.0, 8.0, h - 0.5)                          # tailrace walls
    m.box("concrete", 22.0, h - 0.5, 0.0, 3.0, 8.0, h - 0.5)
    m.box("water", -22.0, 22.0, 0.0, 1.2, 10.0, h - 0.3)
    m.cbox("concrete_dark", 0.0, 12.0, 46.0, 6.0, 3.0, 4.0)                             # the deck over the draft tubes
    transformer(m, -12.0, 12.0, s=0.9)
    transformer(m, 12.0, 12.0, s=0.9)
    gantry(m, -20.0, 20.0, 16.0, h=14.0)


# ================================================================= water

# Wind farms (issue #43): turbines placed one by one, their substation. The rotor faces +Z with one blade up;
# the game turns the nacelle and rotor into the wind and spins the rotor by the wind at its hub (WindParts).

def wind_turbine(m, hub, radius, tower_r0, tower_r1, nacelle, offshore):
    """A three-bladed turbine: tower to the hub, the nacelle (node "nacelle") and the rotor (node "rotor") turning about +Z."""
    base = 0.0
    if offshore:
        m.frustum("concrete_dark", 0.0, 0.0, tower_r0 + 0.6, tower_r0 + 0.6, -8.0, 0.0, seg=16)       # the monopile, into the sea bed
        m.frustum("yellow_paint", 0.0, 0.0, tower_r0 + 0.6, tower_r0 + 0.6, 0.0, 14.0, seg=16)        # the transition piece
        m.frustum("steel", 0.0, 0.0, 5.5, 5.5, 14.0, 14.4, seg=16)                                     # its working platform
        m.box("yellow_paint", tower_r0 + 0.4, tower_r0 + 1.2, 0.0, 14.0, -0.6, 0.6)                    # the boat landing
        base = 14.4
    m.frustum("trim_white", 0.0, 0.0, tower_r0, tower_r1, base, hub - nacelle[2] / 2, seg=16)
    w, h, back, front = nacelle
    n = m.child("nacelle", (0.0, hub, 0.0))
    n.box("trim_white", -w / 2, w / 2, -h / 2, h / 2, back, front)
    r = m.child("rotor", (0.0, hub, front + 1.5))
    r.ellipsoid("trim_white", 0.0, 0.0, 0.6, 1.8, 1.8, 2.4, seg=12, rings=6)                             # the spinner
    for k in range(3):
        a = math.pi / 2 + k * 2 * math.pi / 3
        d = (math.cos(a), math.sin(a), 0.0)
        r.tube("trim_white", (d[0] * 1.6, d[1] * 1.6, 0.0), (d[0] * radius, d[1] * radius, 0.0), radius * 0.03, 0.2, seg=6)


@works("power.wind_turbine", "Wind turbine", "A 3 MW onshore wind turbine: an 80 m tower on its foundation, the nacelle and a 100 m three-bladed rotor that turns into the wind, with the crane pad at its foot.", 86.8, depth_m=3.5, icon="wind", rotor=True, parts=["rotor:wind", "nacelle:wind"])
def wind_turbine_onshore(m, h):
    m.box("gravel", -9.0, 9.0, 0.0, 0.08, -9.0, 9.0)                                                    # the crane pad over the foundation
    m.cbox("concrete", 0.0, 0.0, 6.0, 6.0, 0.0, 0.4)
    wind_turbine(m, 80.0, 50.0, 2.2, 1.4, (3.6, 3.8, -6.0, 3.5), False)
    m.box("door", -0.6, 0.6, 0.4, 2.6, 2.05, 2.2)


@works("power.wind_turbine_offshore", "Offshore wind turbine", "An 8 MW offshore wind turbine on a monopile: the yellow transition piece with its boat landing, a 110 m tower and a 164 m rotor that turns into the wind.", 142.2, depth_m=8.0, icon="wind", rotor=True, parts=["rotor:wind", "nacelle:wind"])
def wind_turbine_offshore(m, h):
    wind_turbine(m, 110.0, 82.0, 3.2, 2.2, (5.0, 5.0, -9.0, 5.0), True)


@works("power.wind_substation", "Wind farm substation", "The service building of a wind farm: the 30 kV switchgear where the array cables come in, a 30/60 kV transformer of 60 MVA, the outgoing gantry and the control and maintenance building, fenced.", 40.0, jobs=1, basement_levels=1, depth_m=4.5, icon="wind")
def wind_substation(m, h):
    yard(m, h)
    gantry(m, -12.0, 12.0, -14.0, 14.0)
    for x in (-8.0, 0.0, 8.0):
        breaker(m, x, -7.0)
    transformer(m, -6.0, 4.0, 1.1)
    building(m, 9.0, 8.0, 12.0, 14.0, 4.5, wall="concrete_light", rows=[1.2])


@works("power.wind_substation_mv", "Small wind farm substation", "The service building of a small wind farm: a 30/15 kV transformer of 20 MVA and the switchgear and control building, fenced.", 25.0, jobs=1, basement_levels=1, depth_m=3.0, icon="wind")
def wind_substation_mv(m, h):
    yard(m, h, gate=4.0)
    transformer(m, -4.5, -2.0, 0.8)
    building(m, 5.5, 2.0, 7.0, 12.0, 3.8, wall="concrete_light", rows=[1.2])


@works("water.bulk_connection", "Bulk water connection", "The meter and valve house where the town takes drinking water from the regional supplier.", 10.0, depth_m=2.5, icon="droplet")
def bulk_connection(m, h):
    yard(m, h, gate=3.0)
    building(m, 0.0, -1.5, 5.0, 4.0, 3.0, wall="brick_red", gable=True)
    for x in (-3.0, 3.0):
        m.box("concrete_dark", x - 0.7, x + 0.7, 0.08, 0.16, 2.5, 3.9)


@works("water.river_works", "River intake and treatment works", "Drinking water from the river: the intake, settling tanks, the filter house, chemical tanks and the clear-water tank.", 120.0, jobs=12, basement_levels=1, depth_m=6.0, icon="droplet")
def river_works(m, h):
    yard(m, h)
    m.cbox("concrete", 0.0, h - 4.0, 30.0, 6.0, 0.0, 5.0)                  # intake on the river side
    for x in (-10.0, 0.0, 10.0):
        m.box("steel", x - 3.0, x + 3.0, 0.5, 4.5, h - 0.9, h - 0.85)
    for x in (-36.0, -12.0, 12.0, 36.0):
        rect_basin(m, x, 25.0, 20.0, 34.0, walkways=1)                        # settling
    building(m, -20.0, -25.0, 50.0, 20.0, 9.0, rows=[1.5, 5.0])             # filters
    for x in (24.0, 32.0, 40.0):
        tank(m, x, -20.0, 3.0, 8.0, mat="trim_white", cone=1.0, seg=14)       # chemicals
    m.cbox("grass", 25.0, -45.0, 40.0, 22.0, 0.0, 3.0)                       # clear-water tank, grassed over
    building(m, -45.0, -48.0, 16.0, 12.0, 6.0, wall="render_cream", rows=[1.2, 3.8])
    pipe(m, (0.0, 0.8, h - 7.0), (0.0, 0.8, 8.0), r=0.8)


@works("water.river_intake", "River intake", "Raw water from the river: the intake structure with its screens on the bank and the low-lift pump house that sends it to the treatment works.", 30.0, jobs=1, basement_levels=1, depth_m=6.0, icon="droplet")
def river_intake(m, h):
    yard(m, h, gate=4.0)
    m.cbox("concrete", 0.0, h - 3.0, 22.0, 6.0, 0.0, 4.0)                   # intake on the river side
    for x in (-6.0, 0.0, 6.0):
        m.box("steel", x - 2.0, x + 2.0, 0.5, 3.5, h - 0.1, h - 0.05)       # screens
    building(m, 0.0, -4.0, 12.0, 9.0, 6.0, wall="brick_red", rows=[2.5], gable=True)
    pipe(m, (0.0, 0.6, h - 6.0), (0.0, 0.6, 0.5), r=0.5, mat="steel")
    pipe(m, (-6.0, 0.6, -4.0), (-h + 0.4, 0.6, -4.0), r=0.5, mat="steel")


@works("water.lake_intake", "Lake intake tower", "Raw water drawn from several depths of a lake or reservoir: a concrete intake tower on its access bridge and the pump house on the shore.", 20.0, jobs=1, basement_levels=1, depth_m=12.0, icon="droplet")
def lake_intake(m, h):
    yard(m, h, mat="grass", gate=3.0)
    m.frustum("concrete", 0.0, h - 4.0, 3.2, 2.8, 0.0, 9.0, seg=14)        # tower at the water's edge
    m.frustum("concrete_dark", 0.0, h - 4.0, 3.6, 3.6, 9.0, 9.5, seg=14)
    m.box("concrete_light", -0.9, 0.9, 6.0, 6.4, -2.0, h - 6.8)             # access bridge
    building(m, 0.0, -5.0, 8.0, 6.0, 4.5, wall="concrete_light", rows=[2.0], gable=True)
    pipe(m, (-4.0, 0.5, -5.0), (-h + 0.4, 0.5, -5.0), r=0.4, mat="steel")


@works("water.reservoir_intake", "Reservoir intake tower", "Drinking water drawn from a dam's reservoir: a tall concrete tower with offtake gates every few metres of depth, its access bridge, the gate house on top and the control house on the shore.", 20.0, jobs=1, basement_levels=1, depth_m=30.0, icon="droplet")
def reservoir_intake(m, h):
    yard(m, h, mat="grass", gate=3.0)
    m.frustum("concrete", 0.0, h - 4.5, 3.6, 3.0, 0.0, 14.0, seg=16)        # the tower, standing out in the water
    for y in (2.0, 5.5, 9.0):                                                # offtake gates at several depths
        m.box("steel", -1.0, 1.0, y, y + 1.4, h - 1.5, h - 1.1)
    m.frustum("concrete_dark", 0.0, h - 4.5, 4.0, 4.0, 14.0, 14.6, seg=16)
    m.box("concrete_light", -2.2, 2.2, 14.6, 17.2, h - 6.7, h - 2.3)        # gate house on top
    m.box("concrete_dark", -2.5, 2.5, 17.2, 17.6, h - 7.0, h - 2.0)
    m.box("concrete_light", -0.9, 0.9, 13.4, 13.9, -3.0, h - 7.6)           # access bridge at the crest
    building(m, 0.0, -6.0, 7.0, 5.0, 4.0, wall="concrete_light", rows=[2.0], gable=True)
    pipe(m, (-3.5, 0.5, -6.0), (-h + 0.4, 0.5, -6.0), r=0.5, mat="steel")


@works("water.treatment_works", "Water treatment works", "Raw water made drinkable: the inlet works, flocculation and settling tanks, the filter house, chemical tanks, the clear-water tank and the pumps that send it into the mains.", 130.0, jobs=10, basement_levels=1, depth_m=6.0, icon="droplet")
def treatment_works(m, h):
    yard(m, h)
    pipe(m, (-h + 0.4, 0.8, 0.0), (-50.0, 0.8, 0.0), r=0.8)                 # raw water in
    for x in (-38.0, -14.0, 10.0):
        rect_basin(m, x, 30.0, 20.0, 36.0, walkways=1)                        # flocculation and settling
    building(m, -15.0, -22.0, 50.0, 20.0, 9.0, rows=[1.5, 5.0])             # filters
    for x in (24.0, 32.0, 40.0):
        tank(m, x, 30.0, 3.0, 8.0, mat="trim_white", cone=1.0, seg=14)        # chemicals
    m.cbox("grass", 35.0, -25.0, 30.0, 30.0, 0.0, 3.0)                       # clear-water tank, grassed over
    building(m, 52.0, 0.0, 10.0, 10.0, 6.0, wall="brick_red", rows=[2.5], gable=True)   # treated-water pumps
    pipe(m, (57.0, 0.8, 0.0), (h - 0.4, 0.8, 0.0), r=0.8, mat="blue_paint")  # treated water out
    building(m, -45.0, -52.0, 16.0, 12.0, 6.0, wall="render_cream", rows=[1.2, 3.8])


@works("water.well", "Borehole well", "A wellhead house over a borehole and its pump, with a fence.", 10.0, depth_m=30.0, icon="droplet")
def well(m, h):
    yard(m, h, mat="grass", gate=2.0)
    building(m, 0.0, 0.0, 3.2, 3.2, 2.6, wall="concrete_light", gable=True, roof_mat="roof_red")


@works("water.wellfield", "Well field", "Four boreholes in their wellhead houses, piped to a central chlorination and pumping building.", 90.0, jobs=2, depth_m=30.0, icon="droplet")
def wellfield(m, h):
    yard(m, h, mat="grass")
    centre = (0.0, 0.0)
    building(m, centre[0], centre[1], 12.0, 8.0, 5.0, wall="brick_red", rows=[1.5], gable=True)
    for x, z in ((-30.0, -30.0), (30.0, -30.0), (-30.0, 30.0), (30.0, 30.0)):
        building(m, x, z, 3.2, 3.2, 2.6, wall="concrete_light", gable=True, door_side=None)
        pipe(m, (x * 0.9, 0.3, z * 0.9), (x * 0.25, 0.3, z * 0.15), r=0.15)


@works("water.desalination", "Desalination plant", "A 100 L/s reverse-osmosis plant: sea-water intake, pre-treatment tanks, the membrane hall and the product-water tank.", 100.0, jobs=15, basement_levels=1, depth_m=5.0, icon="droplet")
def desalination(m, h):
    yard(m, h)
    building(m, -10.0, -5.0, 60.0, 25.0, 12.0, wall="trim_white", rows=[1.5, 6.0])
    for x in (-30.0, -18.0, -6.0, 6.0):
        tank(m, x, 25.0, 4.0, 9.0, mat="concrete_light", seg=16)
    tank(m, 32.0, -28.0, 10.0, 8.0, mat="concrete_light", seg=24)
    for x in (-38.0, -32.0):
        pipe(m, (x, 0.6, h - 0.5), (x, 0.6, 12.0), r=0.7)
    building(m, 34.0, 25.0, 16.0, 12.0, 6.0, wall="render_cream", rows=[1.2, 3.8])


@works("water.reservoir", "Service reservoir", "A 5 000 m³ concrete reservoir, grassed over, with its valve house and vents.", 40.0, depth_m=6.0, icon="droplet")
def reservoir(m, h):
    yard(m, h, mat="grass")
    m.cbox("concrete", 0.0, -2.0, 34.0, 30.0, 0.0, 3.6)
    m.cbox("grass", 0.0, -2.0, 34.2, 30.2, 3.6, 3.9)
    for x in (-8.0, 8.0):
        m.frustum("steel", x, -2.0, 0.4, 0.4, 3.9, 4.8, seg=8)
        m.frustum("steel", x, -2.0, 0.6, 0.6, 4.8, 5.0, seg=8)
    building(m, 0.0, 15.0, 6.0, 4.0, 3.2, wall="brick_red", gable=True)


@works("water.tower", "Water tower", "A 1 000 m³ concrete water tower on its column, about 35 m tall.", 16.0, depth_m=6.0, icon="droplet")
def water_tower(m, h):
    yard(m, h, mat="grass", gate=3.0)
    m.frustum("concrete", 0, 0, 2.8, 2.2, 0.0, 24.0, seg=12)
    m.frustum("concrete", 0, 0, 2.2, 7.0, 24.0, 28.0, seg=12)
    m.frustum("concrete_light", 0, 0, 7.0, 7.0, 28.0, 33.0, seg=12)
    m.frustum("concrete_dark", 0, 0, 7.3, 7.3, 33.0, 33.4, seg=12)
    m.frustum("concrete_dark", 0, 0, 7.0, 0.9, 33.4, 35.2, seg=12)
    m.box("door", -0.6, 0.6, 0.0, 2.4, 2.5, 3.0)


@works("water.pump", "Pumping station", "A brick pumping station lifting drinking water to the reservoirs, with its pipework, fenced.", 12.0, jobs=1, basement_levels=1, depth_m=6.0, icon="droplet")
def water_pump(m, h):
    yard(m, h, gate=3.0)
    building(m, 0.0, -1.0, 8.0, 6.0, 4.5, wall="brick_red", rows=[2.0], gable=True)
    pipe(m, (-h + 0.4, 0.5, -1.0), (-4.0, 0.5, -1.0), r=0.35, mat="blue_paint")
    pipe(m, (4.0, 0.5, -1.0), (h - 0.4, 0.5, -1.0), r=0.35, mat="blue_paint")


# ================================================================= sewage

@works("sewage.connection", "Interceptor connection", "The chamber where the town's sewers join the regional interceptor, with its meter kiosk and vent.", 10.0, depth_m=6.0, icon="waves")
def sewage_connection(m, h):
    yard(m, h, gate=3.0)
    m.cbox("concrete", 0.0, 0.0, 4.0, 4.0, 0.08, 0.35)
    m.cbox("steel", 0.0, 0.0, 1.0, 1.0, 0.35, 0.4)
    kiosk(m, 3.0, -3.0, 2.0, 1.6, 2.2)
    m.frustum("steel", -3.5, -3.5, 0.15, 0.15, 0.0, 4.0, seg=6)


@works("sewage.treatment_small", "Wastewater treatment works", "A 50 L/s treatment works: inlet screens, aeration tanks, two round clarifiers, a sludge thickener and the control building.", 110.0, jobs=8, basement_levels=1, depth_m=6.0, icon="waves")
def treatment_small(m, h):
    yard(m, h)
    building(m, -38.0, 40.0, 16.0, 10.0, 6.0, rows=[1.2, 3.6])              # inlet works
    for z in (-6.0, 14.0):
        rect_basin(m, -16.0, z, 40.0, 14.0, walkways=2)                      # aeration
    round_basin(m, 25.0, 25.0, 12.0)
    round_basin(m, 25.0, -12.0, 12.0)
    round_basin(m, -36.0, -36.0, 6.0, wall_h=2.5, water="water_dark", bridge=False)
    building(m, 20.0, -42.0, 18.0, 10.0, 5.0, wall="render_cream", rows=[1.2])


@works("sewage.treatment_large", "Large wastewater treatment works", "A 400 L/s treatment works: inlet works, eight aeration lanes, six clarifiers, two sludge digesters, a gas holder and buildings.", 280.0, jobs=30, basement_levels=1, depth_m=8.0, icon="waves")
def treatment_large(m, h):
    yard(m, h)
    building(m, -100.0, 110.0, 40.0, 20.0, 8.0, rows=[1.2, 4.5])
    for k in range(4):
        rect_basin(m, -60.0 + k * 0.0, 70.0 - k * 26.0, 100.0, 22.0, walkways=3)
    for i, (x, z) in enumerate(((50.0, 90.0), (90.0, 90.0), (50.0, 50.0), (90.0, 50.0), (50.0, 10.0), (90.0, 10.0))):
        round_basin(m, x, z, 16.0)
    for x in (-60.0, -30.0):
        tank(m, x, -70.0, 12.0, 20.0, mat="concrete_light", cone=4.0, seg=20)    # digesters
    m.frustum("zinc", 10.0, -75.0, 12.0, 12.0, 0.0, 8.0, seg=20)                   # gas holder
    m.ellipsoid("zinc", 10.0, 8.0, -75.0, 12.0, 6.0, 12.0, seg=16, rings=6)
    building(m, 70.0, -60.0, 50.0, 24.0, 10.0, rows=[1.5, 5.5])
    building(m, -100.0, -110.0, 30.0, 16.0, 6.0, wall="render_cream", rows=[1.2, 3.8])


@works("sewage.lift", "Sewage lift station", "A kiosk over the wet well where pumps lift sewage up to the next gravity sewer.", 8.0, basement_levels=1, depth_m=6.0, icon="waves")
def sewage_lift(m, h):
    yard(m, h, gate=2.0)
    kiosk(m, 0.0, -1.5, 3.2, 2.4, 2.6, doors=2)
    m.cbox("concrete", 0.0, 2.0, 2.6, 2.6, 0.08, 0.3)
    m.cbox("steel", 0.0, 2.0, 1.2, 1.2, 0.3, 0.34)


# ================================================================= storm

@works("storm.outfall", "Storm outfall", "A concrete headwall where the storm drains run out into the river or the sea, with a flap valve and an apron.", 6.0, depth_m=3.0, icon="waves")
def outfall(m, h):
    m.box("concrete", -h, h, 0.0, 0.25, -h, h)                               # apron
    m.box("concrete", -h, h, 0.0, 2.6, -h, -h + 1.0)                         # headwall
    m.box("concrete", -h, -h + 0.6, 0.0, 1.6, -h, 0.0)                       # wing walls
    m.box("concrete", h - 0.6, h, 0.0, 1.6, -h, 0.0)
    m.frustum("concrete_dark", 0.0, -h + 1.0, 0.75, 0.75, 0.3, 0.32, seg=14)
    m.tube("concrete_dark", (0.0, 1.05, -h + 0.9), (0.0, 1.05, -h + 1.25), 0.75, 0.75, seg=14)
    m.tube("iron", (0.0, 1.05, -h + 1.25), (0.0, 1.05, -h + 1.35), 0.8, 0.8, seg=14)


@works("storm.basin", "Stormwater retention basin", "A 20 000 m³ open basin that holds storm water back in heavy rain: embankments, a shallow pond, the inlet and the throttled outlet.", 90.0, depth_m=4.0, icon="cloud-rain")
def storm_basin(m, h):
    yard(m, h, mat="grass")
    e = h - 6.0
    for a, b, c, d in ((-e, e, -e, -e + 4.0), (-e, e, e - 4.0, e), (-e, -e + 4.0, -e, e), (e - 4.0, e, -e, e)):
        m.box("grass", a, b, 0.08, 1.4, c, d)
    m.box("water", -e + 4.0, e - 4.0, 0.0, 0.6, -e + 4.0, e - 4.0)
    m.cbox("concrete", 0.0, e - 2.0, 6.0, 4.4, 0.0, 1.8)                     # inlet
    m.cbox("concrete", 0.0, -e + 2.0, 4.0, 4.4, 0.0, 2.2)                    # outlet with its throttle
    m.cbox("steel", 0.0, -e + 2.0, 1.2, 1.2, 2.2, 2.6)


@works("storm.pump", "Stormwater pumping station", "A pumping station that lifts storm water where it cannot fall to an outfall: screens, the pump hall and its outlet.", 14.0, jobs=1, basement_levels=2, depth_m=9.0, icon="cloud-rain")
def storm_pump(m, h):
    yard(m, h, gate=3.0)
    building(m, 0.0, -1.5, 10.0, 7.0, 5.5, rows=[2.5])
    m.cbox("concrete", 0.0, 4.5, 6.0, 3.0, 0.08, 1.0)
    for x in (-2.0, 0.0, 2.0):
        m.box("steel", x - 0.05, x + 0.05, 1.0, 2.2, 3.2, 5.8)
    pipe(m, (-h + 0.4, 1.0, -1.5), (-5.0, 1.0, -1.5), r=0.5, mat="concrete_dark")


# ================================================================= gas, fibre, district heating

@works("gas.city_gate", "Gas city gate station", "Where gas from the national pipeline enters the town: filters, heaters, the pressure regulators in yellow pipework, the odorant tank and a vent stack.", 30.0, jobs=1, basement_levels=0, depth_m=2.5, icon="flame")
def gas_city_gate(m, h):
    yard(m, h, gate=4.0)
    building(m, -8.0, -9.0, 10.0, 7.0, 4.0, wall="brick_red", rows=[1.5])         # control and meter house
    for z in (-2.0, 3.0):                                                          # the regulator runs
        pipe(m, (-h + 1.0, 1.1, z), (h - 1.0, 1.1, z), r=0.25, mat="yellow_paint")
        for x in (-3.0, 2.0, 7.0):
            m.cbox("yellow_paint", x, z, 1.4, 1.0, 0.0, 2.2)                        # valves and regulators
    for x in (-4.0, 0.0):                                                          # filter vessels
        m.frustum("paint_grey", x, 9.0, 0.8, 0.8, 0.0, 3.2, seg=12)
    m.frustum("steel", 8.0, 9.0, 1.1, 1.1, 0.0, 2.2, seg=12)                       # odorant tank
    m.frustum("steel", 12.0, -11.0, 0.25, 0.2, 0.0, 9.0, seg=8)                    # vent stack


@works("gas.well", "Natural gas well", "A gas well on a field under the town: the wellhead's stack of valves on its concrete cellar, a separator and dehydration skid, the pressure regulators feeding the mains, a control hut and a flare stack.", 30.0, jobs=1, basement_levels=0, depth_m=3.0, icon="flame")
def gas_well(m, h):
    yard(m, h, mat="concrete", gate=4.0)
    m.cbox("concrete_dark", -6.0, -5.0, 5.0, 5.0, 0.0, 0.3)                        # the well cellar's slab
    m.frustum("red_paint", -6.0, -5.0, 0.45, 0.45, 0.3, 1.6, seg=12)               # the wellhead's master valves
    m.cbox("red_paint", -6.0, -5.0, 1.6, 0.5, 1.6, 2.1)                            # the wing valves
    m.frustum("red_paint", -6.0, -5.0, 0.3, 0.3, 2.1, 3.4, seg=12)                 # the swab valve and cap
    pipe(m, (-5.2, 1.85, -5.0), (3.0, 1.85, -5.0), r=0.15, mat="paint_grey")        # flow line to the separator
    for z in (-6.0, -3.5):                                                         # separator and glycol contactor on their saddles
        m.cbox("paint_grey", 5.0, z, 4.5, 0.4, 0.0, 0.8)
        pipe(m, (2.5, 1.5, z), (7.5, 1.5, z), r=0.8, mat="paint_grey")
    for x in (2.0, 6.0):                                                           # pressure regulators feeding the mains
        m.cbox("yellow_paint", x, 4.0, 1.4, 1.0, 0.0, 2.0)
    pipe(m, (1.0, 1.0, 4.0), (h - 1.0, 1.0, 4.0), r=0.2, mat="yellow_paint")       # to the gas mains
    building(m, -8.0, 8.0, 7.0, 5.0, 3.2, wall="concrete_light", rows=[1.2])       # control and meter hut
    m.frustum("steel", 11.5, -11.0, 0.3, 0.2, 0.0, 12.0, seg=8)                    # flare stack


@works("gas.regulator", "Gas pressure regulating station", "A district regulating station between the 20 bar pipeline and the 4 bar mains: a fenced kiosk with its filters, two regulator runs and the meter, the yellow pipework in and out, and a vent.", 8.0, depth_m=1.5, icon="flame")
def gas_regulator(m, h):
    yard(m, h, mat="concrete", gate=2.0, fence_h=2.0)
    m.cbox("concrete_light", 0.0, -1.2, 4.0, 2.4, 0.0, 2.4)                         # the regulator kiosk
    m.cbox("concrete_dark", 0.0, -1.2, 4.2, 2.6, 2.4, 2.6)                          # its roof
    m.box("door", -1.6, -0.4, 0.0, 2.0, -0.02, 0.04)                                # doors to the two runs
    m.box("door", 0.4, 1.6, 0.0, 2.0, -0.02, 0.04)
    pipe(m, (-h + 0.3, 0.8, 1.6), (h - 0.3, 0.8, 1.6), r=0.12, mat="yellow_paint")   # in from the pipeline, out to the mains
    for x in (-2.2, 2.2):                                                           # isolating valves either side
        m.cbox("yellow_paint", x, 1.6, 0.5, 0.5, 0.0, 1.2)
    m.frustum("steel", 2.6, -2.8, 0.08, 0.06, 0.0, 3.6, seg=6)                     # vent


@works("fibre.exchange", "Telephone and fibre exchange", "A two-storey exchange where the operators' backbone reaches the town: racks of optical line terminals, batteries and a standby generator.", 20.0, jobs=3, basement_levels=1, depth_m=4.5, icon="globe")
def fibre_exchange(m, h):
    yard(m, h, mat="concrete", gate=4.0)
    building(m, 0.0, -2.0, 14.0, 10.0, 7.5, wall="brick_brown", rows=[1.5, 4.8])
    m.cbox("paint_grey", 5.5, 6.5, 5.0, 2.4, 0.0, 2.6)                             # standby generator container
    for x in (-6.0, -3.0, 0.0):                                                    # cable chamber covers
        m.cbox("concrete_dark", x, 7.0, 1.2, 0.8, 0.08, 0.12)
    m.frustum("steel", -7.5, 7.5, 0.15, 0.1, 0.0, 9.5, seg=6)                      # radio mast


@works("copper.exchange", "Telephone exchange", "The telephone exchange of a district: a brick building of switch rooms, first electromechanical, later digital, where every telephone pair in the streets ends on the main distribution frame.", 20.0, jobs=4, basement_levels=1, depth_m=4.5, icon="utility-pole")
def copper_exchange(m, h):
    yard(m, h, mat="concrete", gate=4.0)
    building(m, 0.0, -1.5, 16.0, 11.0, 9.0, wall="brick_red", rows=[1.5, 5.0])
    m.cbox("concrete_dark", 0.0, -1.5, 16.4, 11.4, 9.0, 9.4)                       # flat roof parapet
    for x in (-5.0, -2.0, 1.0, 4.0):                                               # cable chamber covers
        m.cbox("concrete_dark", x, 7.0, 1.2, 0.8, 0.08, 0.12)
    m.cbox("paint_grey", 6.5, 6.5, 3.0, 2.0, 0.0, 2.2)                             # battery and rectifier hut


@works("coax.headend", "Cable television headend", "The headend of a cable television network: an equipment building where the channels come in by satellite dish and over the air, and go out on the coaxial cable to the streets.", 20.0, jobs=3, basement_levels=0, depth_m=2.0, icon="tv")
def coax_headend(m, h):
    yard(m, h, mat="concrete", gate=4.0)
    building(m, -2.5, -3.0, 11.0, 8.0, 5.5, wall="concrete_light", rows=[1.5])
    m.cbox("concrete_dark", -2.5, -3.0, 11.4, 8.4, 5.5, 5.8)                       # flat roof parapet
    for x, z in ((5.5, -5.5), (5.5, 0.5), (-5.0, 5.5)):                            # receiving dishes on their posts
        m.frustum("steel", x, z, 0.15, 0.12, 0.0, 2.6, seg=6)
        m.frustum("trim_white", x, z, 0.35, 1.9, 2.6, 3.3, seg=12)
    m.frustum("steel", 2.0, 6.5, 0.12, 0.08, 0.0, 12.0, seg=6)                     # mast for the channels off the air
    m.cbox("concrete_dark", 0.0, 7.6, 1.2, 0.8, 0.08, 0.12)                        # cable chamber cover


def lattice_tower(m, height, base, top, mat="steel", bands=0):
    """A four-legged steel lattice tower, legs leaning in from base to top, braced every eighth of its height;
    with bands, the top part painted in that many red and white aviation bands."""
    steps = 8
    for sx in (-1, 1):
        for sz in (-1, 1):
            pipe(m, (sx * base / 2, 0.0, sz * base / 2), (sx * top / 2, height, sz * top / 2), r=0.12, mat=mat)
    for k in range(1, steps + 1):
        t = k / steps
        w = base + (top - base) * t
        y = height * t
        paint = mat if bands == 0 or k <= steps - bands else ("red_paint" if (steps - k) % 2 == 0 else "trim_white")
        for (a, b) in (((-1, -1), (1, -1)), ((1, -1), (1, 1)), ((1, 1), (-1, 1)), ((-1, 1), (-1, -1))):
            pipe(m, (a[0] * w / 2, y, a[1] * w / 2), (b[0] * w / 2, y, b[1] * w / 2), r=0.06, mat=paint)


@works("radio.tv_transmitter", "Television transmitter", "A broadcasting station on high ground: a 56 m lattice mast with red and white bands and the antenna cylinder at its top, and the transmitter house at its foot.", 20.0, jobs=1, basement_levels=0, depth_m=2.0, icon="monitor")
def radio_tv_transmitter(m, h):
    yard(m, h, gate=4.0)
    lattice_tower(m, 56.0, 6.0, 1.6, bands=4)
    m.frustum("red_paint", 0.0, 0.0, 0.7, 0.6, 56.0, 60.0, seg=8)                  # the antenna cylinder at the top
    m.frustum("trim_white", 0.0, 0.0, 0.08, 0.05, 60.0, 63.0, seg=6)
    building(m, -5.5, 6.0, 7.0, 5.0, 3.5, wall="concrete_light", rows=[1.2])        # transmitter house


@works("radio.cell_mast", "Mobile phone mast", "A 30 m steel monopole carrying the operators' antennas in three sectors, with the equipment cabinets and a small fence around its foot.", 8.0, jobs=0, basement_levels=0, depth_m=2.0, icon="megaphone")
def radio_cell_mast(m, h):
    yard(m, h, gate=2.0, fence_h=2.0)
    m.frustum("paint_grey", 0.0, 0.0, 0.55, 0.3, 0.0, 30.0, seg=10)                # the monopole
    for k, (x, z) in enumerate(((0.0, 0.9), (0.78, -0.45), (-0.78, -0.45))):       # three sectors of antennas
        m.cbox("trim_white", x, z, 0.35, 0.35, 26.0, 28.6)
        m.cbox("trim_white", x * 0.9, z * 0.9, 0.3, 0.3, 22.5, 24.0)
    m.cbox("steel", 0.0, 0.0, 2.2, 2.2, 28.7, 28.85)                               # antenna frame
    m.cbox("paint_grey", -2.0, 2.0, 1.6, 0.8, 0.0, 1.8)                            # equipment cabinets
    m.cbox("paint_grey", 0.0, 2.0, 1.6, 0.8, 0.0, 1.8)


@works("radio.small_cell", "Small cell", "A 4G and 5G small cell on a lamppost-like pole: the radio and its antenna in a slim shroud, serving a few hundred metres around it.", 2.0, jobs=0, basement_levels=0, depth_m=1.0, icon="megaphone")
def radio_small_cell(m, h):
    m.box("concrete", -h, h, 0.0, 0.08, -h, h)
    m.frustum("paint_grey", 0.0, 0.0, 0.12, 0.09, 0.0, 9.0, seg=8)                 # the pole
    m.frustum("paint_grey", 0.0, 0.0, 0.18, 0.18, 7.0, 8.6, seg=10)                # the shroud with the radio
    m.cbox("paint_grey", 0.0, 0.25, 0.35, 0.25, 0.4, 1.4)                           # cabinet at the foot


@works("heat.boiler_plant", "District heating boiler plant", "A 30 MW gas-fired plant heating the town's water: the boiler house, a 35 m chimney, the heat store tank and the pumps that send it round.", 40.0, jobs=4, basement_levels=1, depth_m=5.0, icon="heater")
def heat_boiler_plant(m, h):
    yard(m, h, mat="concrete")
    building(m, -4.0, -4.0, 22.0, 14.0, 12.0, wall="concrete_light", rows=[2.0, 7.0])
    m.frustum("trim_white", 12.0, -12.0, 1.6, 1.2, 0.0, 35.0, seg=14)              # chimney
    m.frustum("red_paint", 12.0, -12.0, 1.25, 1.2, 31.0, 33.0, seg=14)
    tank(m, 11.0, 9.0, 5.5, 18.0, mat="steel", roof="paint_grey")                  # heat store
    pipe(m, (-h + 0.5, 1.0, 14.0), (5.0, 1.0, 14.0), r=0.4, mat="paint_grey")       # flow and return to town
    pipe(m, (-h + 0.5, 1.0, 16.0), (5.0, 1.0, 16.0), r=0.4, mat="paint_grey")


@works("heat.biomass_plant", "Biomass heating plant", "A 10 MW plant burning wood chips from the region's forests: the chip store, the boiler house, its chimney and the heat store.", 50.0, jobs=6, basement_levels=1, depth_m=5.0, icon="trees")
def heat_biomass_plant(m, h):
    yard(m, h, mat="concrete")
    m.cbox("timber", -12.0, 8.0, 22.0, 18.0, 0.0, 9.0)                             # chip store
    m.cbox("zinc", -12.0, 8.0, 23.0, 19.0, 9.0, 10.0)
    m.cbox("timber_dark", -12.0, 17.2, 10.0, 0.4, 0.0, 6.5)                        # lorry door, to the street
    m.cbox("timber_dark", -12.0, 8.0, 14.0, 10.0, 0.08, 3.0)                       # chips inside the open side
    building(m, 10.0, -6.0, 18.0, 14.0, 13.0, wall="render_cream", rows=[2.0, 8.0])
    m.frustum("concrete_light", 20.0, -18.0, 1.5, 1.1, 0.0, 32.0, seg=14)          # chimney
    tank(m, 16.0, 14.0, 4.5, 15.0, mat="steel", roof="paint_grey")                 # heat store
    pipe(m, (-2.0, 3.0, 8.0), (2.0, 3.0, -2.0), r=0.6, mat="paint_grey")            # chip conveyor


@works("heat.waste_heat_exchanger", "Waste heat exchanger", "Plate heat exchangers and pumps in a small hall, taking the heat a power plant or the factories next door would throw away into the town's district heating.", 20.0, jobs=0, basement_levels=1, depth_m=4.0, icon="heater")
def heat_waste_heat_exchanger(m, h):
    yard(m, h, mat="concrete", gate=4.0)
    building(m, -2.0, -2.0, 12.0, 9.0, 6.0, wall="concrete_light", rows=[2.5])                  # exchanger hall
    for k in range(3):                                                             # plate exchangers in the yard
        m.cbox("paint_grey", 5.5, -5.5 + k * 2.6, 1.6, 1.0, 0.0, 2.4)
        m.cbox("steel", 5.5, -5.5 + k * 2.6, 1.8, 0.2, 0.0, 2.6)
    pipe(m, (-h + 0.5, 1.2, -6.0), (-8.0, 1.2, -6.0), r=0.35, mat="red_paint")     # hot side, from the plant
    pipe(m, (-h + 0.5, 1.2, -4.5), (-8.0, 1.2, -4.5), r=0.35, mat="paint_grey")
    pipe(m, (4.0, 1.0, 5.0), (h - 0.5, 1.0, 5.0), r=0.3, mat="paint_grey")           # flow and return to town
    pipe(m, (4.0, 1.0, 6.5), (h - 0.5, 1.0, 6.5), r=0.3, mat="paint_grey")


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
        lo, hi = m.bounds()
        if a["size"] is not None and (abs((hi[0] - lo[0]) - a["size"]) > 0.05 or (not a["rotor"] and abs((hi[2] - lo[2]) - a["size"]) > 0.05)):
            sys.exit(f"{a['id']}: model is {hi[0]-lo[0]:.2f} x {hi[2]-lo[2]:.2f} m, its site is {a['size']} m square")
        folder = os.path.join(assets_dir, a["id"])
        os.makedirs(folder, exist_ok=True)
        write_glb(m, os.path.join(folder, "model.glb"), a["id"])
        with open(os.path.join(folder, "asset.toml"), "w", encoding="utf-8", newline="\n") as f:
            f.write(asset_toml(a, lo, hi, SCRIPT))
            if a["parts"]:
                parts = ", ".join(f'"{p}"' for p in a["parts"])
                f.write(f"\n[animation]\nparts = [{parts}]\n")
        if listing:
            print(f"{a['id']:26} {hi[0]-lo[0]:6.1f} x {hi[2]-lo[2]:6.1f} x {hi[1]-max(0, lo[1]):5.1f} m  {m.triangles():6d} tris")
    if listing:
        for k, wires in PYLON_CONDUCTORS.items():
            print(f"{k:26} conductors (across, up) " + ", ".join(f"({x:g}, {y:g})" for x, y in wires) + " m, both sides")
    write_metas(out)
    print(f"{len(PACK['assets'])} works written to {os.path.relpath(out, REPO)}")


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--root", default=os.path.join(REPO, "Assets", "StreamingAssets", "Packages"),
                    help="folder the package folder is written into")
    ap.add_argument("--list", action="store_true", help="print each model's size and triangles")
    args = ap.parse_args()
    write_pack(os.path.join(args.root, PACK_ID), args.list)


if __name__ == "__main__":
    main()
