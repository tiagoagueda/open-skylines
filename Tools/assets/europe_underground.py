#!/usr/bin/env python3
"""Generates the base game's pack of underground utility fittings.

    python3 Tools/assets/europe_underground.py [--list]

core.europe-underground: what lies under a European street, at true size and
true depth: a precast sewer manhole, a storm-drain inspection chamber, a road
gully, water valve chambers and covers, a gas valve pit, fire hydrants above
and below ground, a cable joint bay and a telecom chamber, plus 1 m sections
of the pipes and ducts that run between them. Original, generic designs.

Conventions
-----------
Chambers, covers and hydrants (type "prop"):
- y = 0 is the finished street surface. Covers and frames sit 0.02 m proud
  of it (a frame's lip; also what tells the checks the model is not wholly
  buried); everything else of the chamber is drawn below ground, to its true
  depth, which [underground] depth_m covers.
- The origin is the middle of the model's bounds. Pipe stubs through a
  chamber's walls run along Z, like the pipe sections, so a chamber placed
  with its +Z along a pipe line lines up with it.
- The road gully's kerb runs along X with the carriageway on its +Z side.

Pipe and duct sections (type "prop": the game has no hidden asset type, so
they will be offered in the props menu until it filters them out):
- Exactly 1 m long, from z = -0.5 to z = +0.5, the same section all the way
  (no sockets or collars), so the game can stretch a section along Z to any
  length (scale z by the length in metres) without visible distortion.
- y = 0 is the underside of the pipe (or of the duct bank); its axis is at
  PIPES[id]["axis_m"]. To lay a pipe whose axis is at depth d below the
  surface, put the model's origin at y = -(d + axis_m), rotate +Z along the
  line and scale z by the length.
- PIPES also gives each section's nominal and outside diameters.
- The chambers' pipe stubs sit at the depths in WATER, GAS, SEWER, STORM,
  POWER and FIBRE below, so sections laid at those depths meet them.

Writes Assets/StreamingAssets/Packages/core.europe-underground/ the same way
as the other generators: true 1:1 metric scale, sizes measured from the
model, the same bytes on every run. Original work, MIT like the rest of the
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
    "cast_iron": (0.17, 0.17, 0.18, 0.6, 0.6),
    "ductile_blue": (0.18, 0.32, 0.60, 0.3, 0.5),
    "pe_yellow": (0.93, 0.76, 0.10, 0.0, 0.55),
    "duct_red": (0.70, 0.14, 0.10, 0.0, 0.6),
    "duct_green": (0.20, 0.50, 0.26, 0.0, 0.6),
    "duct_orange": (0.92, 0.45, 0.10, 0.0, 0.6),
    "composite": (0.26, 0.28, 0.28, 0.0, 0.8),
    "hydrant_red": (0.74, 0.08, 0.06, 0.2, 0.45),
})

PACK_ID = "core.europe-underground"
PACK = dict(
    name="European underground fittings",
    description="Manholes, gullies, valve chambers, hydrants, cable and telecom pits, and 1 m sections of the pipes and ducts under a European street, at true size and depth.",
    comment="Underground utility fittings: chambers, covers, hydrants, and pipe and duct sections.",
    assets=[])
VERSION = "1.0.0"
SCRIPT = "Tools/assets/europe_underground.py"
LIP = 0.02          # covers and frames stand this far proud of the street

# Depth below the street of each line where it passes through its chambers (m): the axis
# of a pipe, the underside of the power duct bank. The game lays the sections at these.
WATER = 1.2         # water main axis: valve chamber, valve surface box, both hydrants
GAS = 0.8           # gas main axis: gas valve pit
SEWER = 2.75        # sewer axis at the manhole's channel
STORM = 1.5         # storm drain axis: inspection chamber
POWER = 0.81        # underside of the power duct bank: cable pull pit
FIBRE = 0.6         # fibre duct axis: telecom chamber

# Pipe sections: id -> nominal diameter (mm), outside diameter and axis height (m) in the model.
PIPES = {}


def asset(id, name, description, depth_m, icon="layers", pipe=None):
    def wrap(fn):
        PACK["assets"].append(dict(
            id=id, name=name, description=description, type="prop", zones=[], storeys=1,
            households=0, jobs=0, visitors=0, basement_levels=0, depth_m=depth_m,
            footing=None, centred=False, icon=icon, build=fn))
        if pipe:
            PIPES[id] = pipe
        return fn
    return wrap


# ---------------------------------------------------------------- parts

def ring(m, mat, cx, cz, r_in, r_out, y0, y1, seg=16):
    """A vertical hollow cylinder (precast ring, pot, frame), drawn as seg wall blocks so its inside shows."""
    for i in range(seg):
        a0, a1 = 2 * math.pi * i / seg, 2 * math.pi * (i + 1) / seg
        p = [(cx + r * math.cos(a), y, cz + r * math.sin(a)) for y in (y0, y1) for r, a in ((r_in, a0), (r_out, a0), (r_out, a1), (r_in, a1))]
        m.solid(mat, p, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])


def pipe_z(m, mat, x, y, z0, z1, r_out, r_in=None, seg=16):
    """A pipe along Z with its axis at (x, y): solid if r_in is None, else hollow (the bore shows at the ends)."""
    if r_in is None:
        m.tube(mat, (x, y, z0), (x, y, z1), r_out, r_out, seg=seg)
        return
    for i in range(seg):
        a0, a1 = 2 * math.pi * i / seg, 2 * math.pi * (i + 1) / seg   # vertices on the axes: full diameter
        p = [(x + r * math.cos(a), y + r * math.sin(a), z) for z in (z0, z1) for r, a in ((r_in, a0), (r_out, a0), (r_out, a1), (r_in, a1))]
        m.solid(mat, p, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])


def box_chamber(m, w, d, depth, wall=0.12, base=0.15, mat="concrete", top=-0.12):
    """An open rectangular chamber, w (x) by d (z) inside, floor at -depth, walls up to `top`."""
    hw, hd = w / 2, d / 2
    m.box(mat, -hw - wall, hw + wall, -depth - base, -depth, -hd - wall, hd + wall)
    m.box(mat, -hw - wall, -hw, -depth, top, -hd - wall, hd + wall)
    m.box(mat, hw, hw + wall, -depth, top, -hd - wall, hd + wall)
    m.box(mat, -hw, hw, -depth, top, -hd - wall, -hd)
    m.box(mat, -hw, hw, -depth, top, hd, hd + wall)


def roof_slab(m, w, d, ow, od, wall=0.12, y0=-0.3, y1=-0.12, mat="concrete"):
    """A chamber roof slab with a rectangular opening ow by od."""
    hw, hd = w / 2 + wall, d / 2 + wall
    m.box(mat, -hw, hw, y0, y1, -hd, -od / 2)
    m.box(mat, -hw, hw, y0, y1, od / 2, hd)
    m.box(mat, -hw, -ow / 2, y0, y1, -od / 2, od / 2)
    m.box(mat, ow / 2, hw, y0, y1, -od / 2, od / 2)


def square_cover(m, w, d, cx=0.0, cz=0.0, mat="cast_iron", frame=0.08, y_frame=-0.12, mark=None, split=False):
    """A square cover w by d in a cast iron frame; its top LIP proud. mark: material of a painted band; split: two leaves."""
    m.box("iron", cx - w / 2 - frame, cx + w / 2 + frame, y_frame, LIP, cz - d / 2 - frame, cz - d / 2)
    m.box("iron", cx - w / 2 - frame, cx + w / 2 + frame, y_frame, LIP, cz + d / 2, cz + d / 2 + frame)
    m.box("iron", cx - w / 2 - frame, cx - w / 2, y_frame, LIP, cz - d / 2, cz + d / 2)
    m.box("iron", cx + w / 2, cx + w / 2 + frame, y_frame, LIP, cz - d / 2, cz + d / 2)
    if split:
        for s in (-1, 1):
            m.box(mat, cx - w / 2 + 0.005, cx + w / 2 - 0.005, -0.06, LIP - 0.002, cz + (0.005 if s > 0 else -d / 2 + 0.005), cz + (d / 2 - 0.005 if s > 0 else -0.005))
    else:
        m.box(mat, cx - w / 2 + 0.005, cx + w / 2 - 0.005, -0.06, LIP - 0.002, cz - d / 2 + 0.005, cz + d / 2 - 0.005)
    if mark:
        m.box(mark, cx - w / 2 + 0.03, cx + w / 2 - 0.03, LIP - 0.002, LIP, cz - 0.04, cz + 0.04)
    for k in (-1, 1):   # lifting keyholes
        m.box("paint_black", cx + k * w * 0.3 - 0.02, cx + k * w * 0.3 + 0.02, LIP - 0.004, LIP + 0.0005, cz - 0.008, cz + 0.008)


def round_cover(m, r, frame_r, cx=0.0, cz=0.0, y_frame=-0.12, mat="cast_iron"):
    ring(m, "iron", cx, cz, r, frame_r, y_frame, LIP, seg=16)
    m.frustum(mat, cx, cz, r - 0.005, r - 0.005, -0.06, LIP - 0.002, seg=16)
    for k in range(-2, 3):   # the raised grid pattern, flush with the top
        m.box("iron", cx - r * 0.7, cx + r * 0.7, LIP - 0.004, LIP, cz + k * r * 0.3 - 0.01, cz + k * r * 0.3 + 0.01)


def step_irons(m, z_wall, y_top, y_bottom, x=0.0, s=1, spacing=0.3):
    """U-shaped step irons on the wall face at z_wall, standing out 0.125 m towards s * Z."""
    y = y_top
    z_out = z_wall + s * 0.125
    while y > y_bottom:
        m.box("iron", x - 0.15, x + 0.15, y - 0.015, y + 0.015, min(z_out, z_out - s * 0.03), max(z_out, z_out - s * 0.03))
        for dx in (-0.14, 0.14):
            m.box("iron", x + dx - 0.012, x + dx + 0.012, y - 0.012, y + 0.012, min(z_wall, z_out), max(z_wall, z_out))
        y -= spacing


def gate_valve(m, x, y, z, r_pipe, mat="ductile_blue", spindle_to=None):
    """A gate valve on a pipe along Z with its axis at y: flanged body, bonnet and spindle cap."""
    for dz in (-0.16, 0.16):
        m.tube(mat, (x, y, z + dz - 0.015), (x, y, z + dz + 0.015), r_pipe + 0.06, r_pipe + 0.06, seg=12)
    m.ellipsoid(mat, x, y, z, r_pipe + 0.05, r_pipe + 0.07, 0.15, seg=10, rings=5)
    m.frustum(mat, x, z, r_pipe * 0.8, r_pipe * 0.55, y, y + r_pipe + 0.25, seg=10, rz0=0.09, rz1=0.07)
    m.frustum(mat, x, z, 0.05, 0.05, y + r_pipe + 0.25, y + r_pipe + 0.29, seg=8)
    top = y + r_pipe + 0.33 if spindle_to is None else spindle_to
    m.box("steel", x - 0.015, x + 0.015, y + r_pipe + 0.29, top, z - 0.015, z + 0.015)
    m.box("steel", x - 0.03, x + 0.03, top - 0.06, top, z - 0.03, z + 0.03)        # square cap


# ---------------------------------------------------------------- chambers

@asset("sewer-manhole", "Sewer manhole",
       "A precast concrete manhole on a sewer: 1.2 m rings to 3 m deep, a benched channel and step irons, under a 0.6 m cast iron cover.", depth_m=3.3, icon="waves")
def sewer_manhole(m):
    m.frustum("concrete", 0.0, 0.0, 0.75, 0.75, -3.15, -2.95, seg=16)          # base slab
    for y0, y1 in ((-2.95, -1.95), (-1.95, -0.95), (-0.95, -0.5)):
        ring(m, "concrete", 0.0, 0.0, 0.5, 0.6, y0, y1)
    # Benching each side of a half-round channel along Z, and the sewer stubs through the wall.
    m.box("concrete_dark", -0.5, -0.17, -2.95, -2.6, -0.42, 0.42)
    m.box("concrete_dark", 0.17, 0.5, -2.95, -2.6, -0.42, 0.42)
    m.box("water_dark", -0.17, 0.17, -2.95, -2.82, -0.5, 0.5)
    for z0, z1 in ((-0.9, -0.48), (0.48, 0.9)):
        pipe_z(m, "concrete", 0.0, -SEWER, z0, z1, 0.2, 0.15)
    ring(m, "concrete", 0.0, 0.0, 0.31, 0.75, -0.5, -0.3)                      # cover slab
    ring(m, "concrete", 0.0, 0.0, 0.31, 0.42, -0.3, -0.12)                     # adjusting ring
    round_cover(m, 0.3, 0.42)
    step_irons(m, -0.5, -0.7, -2.5, s=1)


@asset("storm-inspection-chamber", "Storm drain inspection chamber",
       "A square concrete chamber 1 m across and 1.8 m deep on a DN400 storm drain, under a 0.6 m square cast iron cover.", depth_m=2.1, icon="cloud-rain")
def storm_chamber(m):
    box_chamber(m, 1.0, 1.0, 1.8, top=-0.3)
    roof_slab(m, 1.0, 1.0, 0.6, 0.6)
    m.box("concrete", -0.42, 0.42, -0.12 - 0.04, -0.12, -0.42, -0.3)        # bedding of the frame
    m.box("concrete", -0.42, 0.42, -0.16, -0.12, 0.3, 0.42)
    for z0, z1 in ((-0.95, -0.5), (0.5, 0.95)):
        pipe_z(m, "concrete", 0.0, -STORM, z0, z1, 0.26, 0.2)
    m.box("concrete_dark", -0.5, 0.5, -1.8, -1.72, -0.5, 0.5)                  # sump floor
    m.box("water_dark", -0.5, 0.5, -1.72, -1.66, -0.5, 0.5)
    square_cover(m, 0.6, 0.6)
    step_irons(m, -0.5, -0.5, -1.5, s=1)


@asset("road-gully", "Road gully",
       "A kerb inlet and gutter grate over a 450 mm gully pot with its water trap and a DN150 outlet towards the sewer; the kerb runs along X with the road on its +Z side.", depth_m=1.3, icon="cloud-rain")
def road_gully(m):
    # The kerb inlet unit, 1 m long, with its throat towards the road.
    m.box("concrete_light", -0.5, 0.5, -0.25, 0.12, -0.3, -0.15)
    m.box("concrete_light", -0.5, -0.3, -0.25, 0.12, -0.15, 0.0)
    m.box("concrete_light", 0.3, 0.5, -0.25, 0.12, -0.15, 0.0)
    m.box("concrete_light", -0.3, 0.3, 0.08, 0.12, -0.15, 0.0)
    m.box("paint_black", -0.3, 0.3, -0.12, 0.08, -0.15, -0.12)
    # The gutter grate in its frame, bars across the flow.
    m.box("iron", -0.32, 0.32, -0.1, LIP, 0.0, 0.03)
    m.box("iron", -0.32, 0.32, -0.1, LIP, 0.47, 0.5)
    m.box("iron", -0.32, -0.29, -0.1, LIP, 0.03, 0.47)
    m.box("iron", 0.29, 0.32, -0.1, LIP, 0.03, 0.47)
    for k in range(9):
        x = -0.26 + k * 0.065
        m.box("cast_iron", x - 0.012, x + 0.012, -0.06, LIP - 0.002, 0.03, 0.47)
    m.box("paint_black", -0.29, 0.29, -0.15, -0.1, 0.03, 0.47)
    # The pot below: precast ring, trap water, outlet.
    ring(m, "concrete", 0.0, 0.25, 0.225, 0.28, -1.15, -0.15)
    m.frustum("concrete", 0.0, 0.25, 0.28, 0.28, -1.25, -1.15, seg=16)
    m.frustum("water_dark", 0.0, 0.25, 0.225, 0.225, -1.15, -0.62, seg=16)
    m.box("concrete", -0.32, 0.32, -0.15, -0.1, 0.0, 0.5)
    pipe_z(m, "concrete", 0.0, -0.72, 0.5, 0.9, 0.09, 0.075)


@asset("water-valve-chamber", "Water valve chamber",
       "A concrete chamber 1 m by 1.2 m, 1.5 m deep, holding a gate valve on a DN150 water main, under a 0.6 m square cover.", depth_m=1.8, icon="droplet")
def water_valve_chamber(m):
    box_chamber(m, 1.0, 1.2, 1.5, top=-0.3)
    roof_slab(m, 1.0, 1.2, 0.6, 0.6)
    pipe_z(m, "ductile_blue", 0.0, -WATER, -0.85, -0.16, 0.085)
    pipe_z(m, "ductile_blue", 0.0, -WATER, 0.16, 0.85, 0.085)
    gate_valve(m, 0.0, -WATER, 0.0, 0.085)
    for z in (-0.4, 0.4):   # pipe supports
        m.box("concrete_dark", -0.15, 0.15, -1.5, -WATER - 0.085, z - 0.08, z + 0.08)
    square_cover(m, 0.6, 0.6)
    step_irons(m, -0.6, -0.55, -1.2, s=1)


@asset("water-valve-cover", "Water valve surface box",
       "The small cast iron surface box over a buried valve on a water main: a spindle tube down to the valve key on a DN150 main 1.2 m below.", depth_m=1.4, icon="droplet")
def water_valve_cover(m):
    m.box("iron", -0.13, 0.13, -0.2, LIP, -0.16, 0.16)
    m.box("ductile_blue", -0.1, 0.1, -0.04, LIP + 0.002, -0.13, 0.13)
    m.box("sign_white", -0.05, 0.05, LIP + 0.002, LIP + 0.003, -0.02, 0.02)           # the "W" plate
    m.frustum("composite", 0.0, 0.0, 0.08, 0.08, -0.75, -0.2, seg=10)                  # guide tube
    m.frustum("composite", 0.0, 0.0, 0.12, 0.08, -0.85, -0.75, seg=10)
    pipe_z(m, "ductile_blue", 0.0, -WATER, -0.5, -0.16, 0.085)
    pipe_z(m, "ductile_blue", 0.0, -WATER, 0.16, 0.5, 0.085)
    gate_valve(m, 0.0, -WATER, 0.0, 0.085, spindle_to=-0.65)


@asset("gas-valve-pit", "Gas valve pit",
       "A small precast pit over a valve on a DN125 polyethylene gas main, with a yellow-marked cover and a yellow marker post at the kerb giving its offset.", depth_m=1.3, icon="flame")
def gas_valve_pit(m):
    box_chamber(m, 0.45, 0.45, 1.0, wall=0.08, base=0.1, top=-0.12)
    pipe_z(m, "pe_yellow", 0.0, -GAS, -0.5, -0.14, 0.0625, 0.051)
    pipe_z(m, "pe_yellow", 0.0, -GAS, 0.14, 0.5, 0.0625, 0.051)
    gate_valve(m, 0.0, -GAS, 0.0, 0.0625, mat="yellow_paint", spindle_to=-0.2)
    square_cover(m, 0.4, 0.4, frame=0.06, mark="yellow_paint")
    # The marker post: yellow, with a plate giving size and offset.
    m.box("concrete", 0.62, 0.88, -0.45, -0.05, -0.13, 0.13)
    m.box("yellow_paint", 0.71, 0.79, -0.4, 1.0, -0.04, 0.04)
    m.box("sign_yellow", 0.7, 0.8, 0.7, 0.95, -0.12, 0.12)
    m.box("paint_black", 0.699, 0.801, 0.8, 0.84, -0.09, 0.09)


@asset("fire-hydrant-pillar", "Fire hydrant pillar",
       "A red pillar hydrant 0.9 m tall with two hose outlets, on a riser and duckfoot bend from a DN150 water main 1.2 m below.", depth_m=1.6, icon="droplet")
def hydrant_pillar(m):
    m.frustum("hydrant_red", 0.0, 0.0, 0.17, 0.17, -0.05, 0.06, seg=12)                # ground flange
    m.frustum("hydrant_red", 0.0, 0.0, 0.11, 0.1, 0.06, 0.72, seg=12)
    m.frustum("hydrant_red", 0.0, 0.0, 0.13, 0.13, 0.62, 0.68, seg=12)
    m.frustum("hydrant_red", 0.0, 0.0, 0.14, 0.09, 0.72, 0.84, seg=12)                 # cap
    m.frustum("paint_silver", 0.0, 0.0, 0.03, 0.025, 0.84, 0.9, seg=5)                 # operating nut
    for s in (-1, 1):
        m.tube("hydrant_red", (s * 0.09, 0.5, 0.0), (s * 0.18, 0.5, 0.0), 0.05, 0.05, seg=10)
        m.tube("paint_silver", (s * 0.18, 0.5, 0.0), (s * 0.22, 0.5, 0.0), 0.055, 0.055, seg=10)
    m.tube("hydrant_red", (0.0, 0.42, 0.09), (0.0, 0.42, 0.2), 0.065, 0.065, seg=10)
    m.tube("paint_silver", (0.0, 0.42, 0.2), (0.0, 0.42, 0.24), 0.075, 0.075, seg=10)
    # Below: riser, duckfoot bend on its thrust block, and a branch from the main.
    m.frustum("ductile_blue", 0.0, 0.0, 0.085, 0.085, -1.12, -0.05, seg=12)
    m.ellipsoid("ductile_blue", 0.0, -WATER, 0.0, 0.11, 0.11, 0.11, seg=10, rings=5)
    m.box("concrete", -0.2, 0.2, -1.5, -1.25, -0.25, 0.2)
    pipe_z(m, "ductile_blue", 0.0, -WATER, -0.75, 0.0, 0.085)
    m.box("gravel", -0.25, 0.25, -1.25, -0.9, -0.2, 0.2)                                # drainage stones


@asset("hydrant-underground", "Underground hydrant",
       "The oval cast iron cover of an underground hydrant, the hydrant head 0.3 m below it on a DN150 main 1.2 m down, and its marker plate on a post giving the offset.", depth_m=1.6, icon="droplet")
def hydrant_underground(m):
    m.frustum("iron", 0.0, 0.0, 0.22, 0.22, -0.18, LIP, seg=14, rz0=0.16, rz1=0.16)
    m.frustum("cast_iron", 0.0, 0.0, 0.19, 0.19, -0.04, LIP + 0.002, seg=14, rz0=0.13, rz1=0.13)
    m.box("hydrant_red", -0.08, 0.08, LIP + 0.002, LIP + 0.003, -0.01, 0.01)
    m.frustum("ductile_blue", 0.0, 0.0, 0.065, 0.06, -0.4, -0.25, seg=10)              # claw head
    m.frustum("paint_silver", 0.0, 0.0, 0.07, 0.07, -0.27, -0.24, seg=10)
    m.frustum("ductile_blue", 0.0, 0.0, 0.085, 0.085, -1.12, -0.4, seg=12)
    m.ellipsoid("ductile_blue", 0.0, -WATER, 0.0, 0.11, 0.11, 0.11, seg=10, rings=5)
    m.box("concrete", -0.2, 0.2, -1.5, -1.25, -0.25, 0.2)
    pipe_z(m, "ductile_blue", 0.0, -WATER, -0.75, 0.0, 0.085)
    m.box("gravel", -0.25, 0.25, -1.25, -0.9, -0.2, 0.2)
    # The marker post with its red-bordered white plate.
    m.box("concrete", 0.7, 0.9, -0.5, -0.05, -0.1, 0.1)
    m.frustum("paint_silver", 0.8, 0.0, 0.03, 0.03, -0.45, 1.25, seg=8)
    m.box("sign_red", 0.835, 0.845, 0.95, 1.25, -0.13, 0.13)
    m.box("sign_white", 0.845, 0.85, 0.965, 1.235, -0.115, 0.115)
    m.box("paint_black", 0.85, 0.852, 1.08, 1.12, -0.09, 0.09)


@asset("cable-joint-bay", "Cable pull pit",
       "A precast pull pit 1.5 m by 0.8 m and 1 m deep where power cables in four red ducts are pulled through and jointed, under two composite cover leaves.", depth_m=1.3, icon="zap")
def cable_pit(m):
    box_chamber(m, 0.8, 1.5, 1.0, wall=0.1, base=0.12, top=-0.1)
    for dx in (-0.0925, 0.0925):
        for y in (-POWER + 0.0625, -POWER + 0.2475):
            pipe_z(m, "duct_red", dx, y, -0.95, -0.75, 0.0625, 0.054, seg=12)
            pipe_z(m, "duct_red", dx, y, 0.75, 0.95, 0.0625, 0.054, seg=12)
    m.tube("paint_black", (-0.1, -0.75, -0.75), (-0.1, -0.75, 0.75), 0.03, 0.03, seg=8)   # cable through
    m.tube("paint_black", (0.1, -0.55, -0.75), (-0.05, -0.85, 0.0), 0.03, 0.03, seg=8)
    m.tube("paint_black", (-0.05, -0.85, 0.0), (0.1, -0.55, 0.75), 0.03, 0.03, seg=8)
    m.tube("paint_black", (-0.05, -0.85, -0.3), (-0.05, -0.85, 0.3), 0.07, 0.07, seg=10)  # joint shell
    m.box("iron", -0.5, 0.5, -0.1, LIP, -0.85, -0.75)
    m.box("iron", -0.5, 0.5, -0.1, LIP, 0.75, 0.85)
    m.box("iron", -0.5, -0.4, -0.1, LIP, -0.75, 0.75)
    m.box("iron", 0.4, 0.5, -0.1, LIP, -0.75, 0.75)
    for z0, z1 in ((-0.745, -0.005), (0.005, 0.745)):
        m.box("composite", -0.395, 0.395, -0.06, LIP - 0.002, z0, z1)
        m.box("sign_yellow", -0.06, 0.06, LIP - 0.002, LIP, (z0 + z1) / 2 - 0.06, (z0 + z1) / 2 + 0.06)   # warning flash


@asset("telecom-chamber", "Telecom chamber",
       "A precast telecom chamber 1.2 m by 0.6 m and 0.9 m deep where fibre ducts meet a splice closure, under two cast iron cover leaves.", depth_m=1.2, icon="cable")
def telecom_chamber(m):
    box_chamber(m, 0.6, 1.2, 0.9, wall=0.1, base=0.1, top=-0.1)
    for dx in (-0.12, 0.0, 0.12):
        pipe_z(m, "duct_green", dx, -FIBRE, -0.8, -0.6, 0.055, 0.047, seg=12)
        pipe_z(m, "duct_green", dx, -FIBRE, 0.6, 0.8, 0.055, 0.047, seg=12)
    m.tube("duct_orange", (0.2, -0.45, -0.25), (0.2, -0.45, 0.25), 0.09, 0.09, seg=12)   # splice closure on its bracket
    m.ellipsoid("duct_orange", 0.2, -0.45, 0.25, 0.09, 0.09, 0.06, seg=12, rings=4)
    m.box("steel", 0.29, 0.3, -0.55, -0.35, -0.2, 0.2)
    for dx in (-0.12, 0.0, 0.12):
        m.tube("paint_black", (dx, -0.6, -0.6), (0.2, -0.45, -0.25), 0.012, 0.012, seg=6)
        m.tube("paint_black", (dx, -0.6, 0.6), (0.2, -0.45, 0.28), 0.012, 0.012, seg=6)
    square_cover(m, 0.6, 1.2, frame=0.08, y_frame=-0.1, split=True)


# ---------------------------------------------------------------- pipe sections

def section(id, name, what, dn, od, icon):
    desc = (f"One metre of {what} (DN{dn}, {od * 1000:.0f} mm outside), lying along Z on its underside; "
            "stretch it along Z to lay a run of any length.")
    return asset(id, name, desc, depth_m=0.3, icon=icon, pipe={"dn_mm": dn, "outside_m": od, "axis_m": round(od / 2, 4)})


def lay(m, mat, od, wall):
    pipe_z(m, mat, 0.0, od / 2, -0.5, 0.5, od / 2, od / 2 - wall, seg=20)


@section("water-main-dn150", "Water main DN150", "ductile iron water main with its blue coating", 150, 0.17, "droplet")
def water_main(m):
    lay(m, "ductile_blue", 0.17, 0.011)


@section("gas-main-dn125", "Gas main DN125", "yellow polyethylene gas main", 125, 0.125, "flame")
def gas_main(m):
    lay(m, "pe_yellow", 0.125, 0.0114)


@section("sewer-dn300", "Sewer pipe DN300", "concrete sewer pipe", 300, 0.4, "waves")
def sewer_300(m):
    lay(m, "concrete", 0.4, 0.05)


@section("sewer-dn600", "Sewer pipe DN600", "concrete sewer pipe", 600, 0.75, "waves")
def sewer_600(m):
    lay(m, "concrete", 0.75, 0.075)


@section("storm-dn400", "Storm drain DN400", "concrete storm drain", 400, 0.52, "cloud-rain")
def storm_400(m):
    lay(m, "concrete", 0.52, 0.06)


@asset("power-duct-bank", "Power cable duct bank",
       "One metre of a duct bank of four red 125 mm power cable ducts, two by two in a spacer, lying along Z on its underside; stretch it along Z to lay a run of any length.",
       depth_m=0.3, icon="zap", pipe={"dn_mm": 125, "outside_m": 0.31, "axis_m": 0.155})
def duct_bank(m):
    for dx in (-0.0925, 0.0925):
        for y in (0.0625, 0.2475):
            pipe_z(m, "duct_red", dx, y, -0.5, 0.5, 0.0625, 0.054, seg=16)
    for y0, y1 in ((0.0, 0.01), (0.145, 0.165), (0.3, 0.31)):
        m.box("composite", -0.18, 0.18, y0, y1, -0.03, 0.03)
    for x in (-0.175, 0.0, 0.175):
        m.box("composite", x - 0.005, x + 0.005, 0.0, 0.31, -0.03, 0.03)


@asset("fibre-duct", "Fibre duct",
       "One metre of a green 110 mm telecom duct carrying four orange fibre microducts, lying along Z on its underside; stretch it along Z to lay a run of any length.",
       depth_m=0.3, icon="cable", pipe={"dn_mm": 100, "outside_m": 0.11, "axis_m": 0.055})
def fibre_duct(m):
    lay(m, "duct_green", 0.11, 0.0053)
    for dx, dy in ((-0.022, 0.033), (0.022, 0.033), (-0.022, 0.077), (0.022, 0.077)):
        pipe_z(m, "duct_orange", dx, dy, -0.5, 0.5, 0.02, 0.014, seg=12)


# ---------------------------------------------------------------- writing

def centre(m):
    lo, hi = m.bounds()
    dx, dz = round((lo[0] + hi[0]) / 2, 4), round((lo[2] + hi[2]) / 2, 4)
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
kind = ["assets"]
category = "props"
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
        folder = os.path.join(assets_dir, a["id"])
        os.makedirs(folder, exist_ok=True)
        write_glb(m, os.path.join(folder, "model.glb"), a["id"])
        with open(os.path.join(folder, "asset.toml"), "w", encoding="utf-8", newline="\n") as f:
            f.write(asset_toml(a, lo, hi, SCRIPT))
        if listing:
            print(f"{a['id']:26} {hi[0]-lo[0]:5.2f} x {hi[2]-lo[2]:5.2f} m, {hi[1]:5.2f} up, {-lo[1]:5.2f} down  {m.triangles():5d} tris"
                  + (f"  pipe {PIPES[a['id']]}" if a["id"] in PIPES else ""))
    write_metas(out)
    print(f"{len(PACK['assets'])} fittings written to {os.path.relpath(out, REPO)}")


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--root", default=os.path.join(REPO, "Assets", "StreamingAssets", "Packages"),
                    help="folder the package folder is written into")
    ap.add_argument("--list", action="store_true", help="print each model's size and triangles")
    args = ap.parse_args()
    write_pack(os.path.join(args.root, PACK_ID), args.list)


if __name__ == "__main__":
    main()
