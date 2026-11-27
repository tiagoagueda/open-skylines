#!/usr/bin/env python3
"""Generates the base game's pack of generic European landmarks.

    python3 Tools/assets/europe_landmarks.py [--root FOLDER] [--list]

core.europe-landmarks: the great buildings a European town or city grows up
around, as original, generic designs any map can use: a gothic cathedral, a
romanesque church, a castle on its rock, a stretch of town walls with a gate,
a baroque palace with its court and parterre, a lighthouse on a headland, a
clock tower, a triumphal arch, a 30,000-seat football stadium, an opera
house, a town hall with its belfry on the market square, a tower windmill, a
ruined abbey and a war memorial. None copies a real building; proportions
and sizes are those of the European types they stand for (a cathedral of
about 110 m with 90 m spires, a palace front of 90 m, a stadium bowl of
about 200 x 160 m around a 105 x 68 m pitch).

They are landmarks placed by hand, not unique: a city may have two
churches or two gates, so none carries a [landmark] table or a real-world
location (those belong to landmarks that stand for one real building, as in
core.landmarks-portugal).

Moving parts (child nodes, see docs/ASSETS.md "Moving parts"):

    windmill  "rotor"  the sails: turn about the node's own Z axis (the
                       windshaft, pointing out of the cap towards +Z), by the
                       wind; stopped in a calm. Their origin is the hub.

Writes Assets/StreamingAssets/Packages/core.europe-landmarks/ the same way as
the other generators: true 1:1 metric scale, every model centred on its
footprint, sizes measured from the model, the same bytes on every run.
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
from europe_starter import REPO, write_metas  # noqa: E402
from europe_city import asset_toml  # noqa: E402

lowpoly.MATERIALS.update({
    "limestone": (0.84, 0.81, 0.72, 0.0, 0.9),
    "limestone_dark": (0.62, 0.59, 0.52, 0.0, 0.95),
    "granite": (0.55, 0.54, 0.52, 0.0, 0.9),
    "sandstone": (0.80, 0.64, 0.46, 0.0, 0.9),
    "rock": (0.46, 0.44, 0.40, 0.0, 1.0),
    "moss": (0.36, 0.44, 0.24, 0.0, 1.0),
    "lead": (0.42, 0.45, 0.48, 0.5, 0.6),
    "gilt": (0.86, 0.68, 0.24, 0.9, 0.3),
    "bronze": (0.34, 0.27, 0.16, 0.8, 0.45),
    "stained_glass": (0.22, 0.24, 0.42, 0.2, 0.15),
    "seat_blue": (0.10, 0.28, 0.62, 0.0, 0.6),
    "seat_white": (0.88, 0.88, 0.86, 0.0, 0.6),
    "pitch_white": (0.96, 0.96, 0.94, 0.0, 0.8),
    "sail_cloth": (0.86, 0.82, 0.72, 0.0, 0.95),
    "clock_face": (0.95, 0.94, 0.88, 0.0, 0.5),
    "lantern_glass": (0.88, 0.86, 0.62, 0.3, 0.1),
    "opening": (0.06, 0.06, 0.07, 0.0, 1.0),
})

PACK_ID = "core.europe-landmarks"
PACK = dict(
    name="European landmarks",
    description="Cathedrals, castles, palaces, gates, a stadium, an opera house and other great buildings of European towns, as original designs at true size.",
    comment="Generic European landmarks placed by hand: churches, castles, gates, palaces, a stadium, an opera house and more.",
    assets=[])
VERSION = "1.0.0"
SCRIPT = "Tools/assets/europe_landmarks.py"


def landmark(id, name, description, storeys=1, jobs=0, visitors=0, basement_levels=0, depth_m=None, icon="landmark"):
    def wrap(fn):
        PACK["assets"].append(dict(
            id=id, name=name, description=description, type="landmark", zones=[], storeys=storeys,
            households=0, jobs=jobs, visitors=visitors, basement_levels=basement_levels,
            depth_m=depth_m if depth_m is not None else basement_levels * 3.5 + 1.5,
            footing=None, centred=False, icon=icon, build=fn))
        return fn
    return wrap


# =============================================================================
# Parts
# =============================================================================

def merlons(m, mat, a0, a1, fixed, y, along="x", thick=1.0, size=0.9, gap=0.9, height=1.0):
    """Crenellations on a wall top: merlons from a0 to a1 along X (at z = fixed) or Z (at x = fixed)."""
    n = max(1, int((a1 - a0 + gap) // (size + gap)))
    span = n * size + (n - 1) * gap
    start = (a0 + a1) / 2 - span / 2
    for i in range(n):
        c0 = start + i * (size + gap)
        if along == "x":
            m.box(mat, c0, c0 + size, y, y + height, fixed - thick / 2, fixed + thick / 2)
        else:
            m.box(mat, fixed - thick / 2, fixed + thick / 2, y, y + height, c0, c0 + size)


def ring_merlons(m, mat, cx, cz, r, y, count=10, size=0.9, height=1.0):
    for i in range(count):
        a = 2 * math.pi * (i + 0.5) / count
        m.cbox(mat, cx + r * math.cos(a), cz + r * math.sin(a), size, size, y, y + height)


def round_tower(m, mat, cx, cz, r, y0, y1, roof=None, roof_rise=0.0, seg=12, crenel=None):
    """A round tower; roof is a material for a conical roof, crenel one for a crenellated top."""
    m.frustum(mat, cx, cz, r, r * 0.96, y0, y1, seg=seg)
    if roof:
        m.frustum(roof, cx, cz, r + 0.5, 0.0, y1, y1 + roof_rise, seg=seg)
    if crenel:
        m.frustum(crenel, cx, cz, r + 0.3, r + 0.3, y1, y1 + 0.5, seg=seg)
        ring_merlons(m, crenel, cx, cz, r, y1 + 0.5, count=max(6, int(2 * math.pi * r / 1.9)))


def spire(m, mat, cx, cz, r, y0, rise, seg=8, finial="gilt"):
    m.frustum(mat, cx, cz, r, 0.0, y0, y0 + rise, seg=seg)
    if finial:
        m.tube(finial, (cx, y0 + rise - 0.4, cz), (cx, y0 + rise + 1.6, cz), 0.12, 0.12, 6)
        m.box(finial, cx - 0.6, cx + 0.6, y0 + rise + 0.9, y0 + rise + 1.1, cz - 0.08, cz + 0.08)


def disc(m, mat, centre, normal, r, depth=0.12, seg=16):
    """A flat round plate (clock face, rose window) facing along a unit axis."""
    a = centre
    b = (centre[0] + normal[0] * depth, centre[1] + normal[1] * depth, centre[2] + normal[2] * depth)
    m.tube(mat, a, b, r, r, seg)


def clock_faces(m, cx, cz, half, y, r):
    """A clock on each side of a square tower, the hands at ten past ten."""
    for nx, nz in ((0, 1), (0, -1), (1, 0), (-1, 0)):
        c = (cx + nx * half, y, cz + nz * half)
        disc(m, "gilt", c, (nx, 0, nz), r + 0.25, 0.1)
        disc(m, "clock_face", c, (nx, 0, nz), r, 0.18)
        tip = 0.22
        for ang, length in ((math.radians(60), r * 0.55), (math.radians(-60), r * 0.85)):
            # In the face's plane: "up" is +Y, "across" is perpendicular to the normal.
            ax, az = (nz, -nx) if (nx, nz) != (0, 0) else (1, 0)
            ex = c[0] + nx * tip + ax * math.sin(ang) * length
            ey = c[1] + math.cos(ang) * length
            ez = c[2] + nz * tip + az * math.sin(ang) * length
            m.beam("iron", (c[0] + nx * tip, c[1], c[2] + nz * tip), (ex, ey, ez), 0.14)


def lancets(m, mat, side_x, z0, z1, y0, y1, count, width=1.2, proud=0.08):
    """Tall pointed windows on a wall along Z at x = side_x (its sign: which way it faces)."""
    s = 1 if side_x > 0 else -1
    step = (z1 - z0) / count
    for i in range(count):
        z = z0 + (i + 0.5) * step
        xa, xb = sorted((side_x - s * 0.05, side_x + s * proud))
        m.box(mat, xa, xb, y0, y1, z - width / 2, z + width / 2)
        # The pointed head: a small wedge above the window.
        m.solid(mat, [(side_x - 0.05, y1, z - width / 2), (side_x - 0.05, y1, z + width / 2), (side_x - 0.05, y1 + width * 0.8, z),
                      (side_x + s * proud, y1, z - width / 2), (side_x + s * proud, y1, z + width / 2), (side_x + s * proud, y1 + width * 0.8, z)],
                [(0, 1, 2), (3, 4, 5), (0, 1, 4, 3), (1, 2, 5, 4), (2, 0, 3, 5)])


def pointed_opening(m, mat, cx, z, width, y0, y1, proud=0.1, facing=1):
    """A pointed doorway or window on a wall facing +Z (facing=1) or -Z (-1) at z."""
    za, zb = (z - 0.05, z + proud) if facing > 0 else (z - proud, z + 0.05)
    m.box(mat, cx - width / 2, cx + width / 2, y0, y1, za, zb)
    m.solid(mat, [(cx - width / 2, y1, za), (cx + width / 2, y1, za), (cx, y1 + width * 0.75, za),
                  (cx - width / 2, y1, zb), (cx + width / 2, y1, zb), (cx, y1 + width * 0.75, zb)],
            [(0, 1, 2), (3, 4, 5), (0, 1, 4, 3), (1, 2, 5, 4), (2, 0, 3, 5)])


def round_opening(m, mat, cx, z, width, y0, y1, proud=0.1, facing=1, seg=8):
    """A round-arched opening on a wall facing +Z or -Z: a box with a half disc on top."""
    za, zb = (z - 0.05, z + proud) if facing > 0 else (z - proud, z + 0.05)
    m.box(mat, cx - width / 2, cx + width / 2, y0, y1, za, zb)
    r = width / 2
    pts = []
    for zz in (za, zb):
        for i in range(seg + 1):
            a = math.pi * i / seg
            pts.append((cx + r * math.cos(a), y1 + r * math.sin(a), zz))
    n = seg + 1
    faces = [tuple(range(n)), tuple(range(n, 2 * n))] + [(i, i + 1, n + i + 1, n + i) for i in range(seg)] + [(0, n - 1, 2 * n - 1, n)]
    m.solid(mat, pts, faces)


def gable_end(m, mat, x0, x1, z, y, rise, thick=0.6):
    """A triangular gable wall across X at z, from height y up by rise."""
    m.solid(mat, [(x0, y, z - thick / 2), (x1, y, z - thick / 2), ((x0 + x1) / 2, y + rise, z - thick / 2),
                  (x0, y, z + thick / 2), (x1, y, z + thick / 2), ((x0 + x1) / 2, y + rise, z + thick / 2)],
            [(0, 1, 2), (3, 4, 5), (0, 1, 4, 3), (1, 2, 5, 4), (2, 0, 3, 5)])


def lean_to(m, mat, x_low, x_high, y_low, y_high, z0, z1):
    """A mono-pitch roof from a low eave at x_low up to x_high (aisle roofs)."""
    m.solid(mat, [(x_low, y_low, z0), (x_high, y_low, z0), (x_high, y_high, z0),
                  (x_low, y_low, z1), (x_high, y_low, z1), (x_high, y_high, z1)],
            [(0, 1, 2), (3, 4, 5), (0, 1, 4, 3), (1, 2, 5, 4), (2, 0, 3, 5)])


def column(m, mat, x, z, r, y0, y1, cap="limestone"):
    m.cbox(cap, x, z, r * 2.6, r * 2.6, y0, y0 + 0.4)
    m.frustum(mat, x, z, r, r * 0.88, y0 + 0.4, y1 - 0.5, seg=10)
    m.cbox(cap, x, z, r * 2.6, r * 2.6, y1 - 0.5, y1)


def facade_rows(m, mat, side, half_w, half_d, sills, width, height, spacing, margin=2.0, proud=0.08):
    m.windows(mat, side, half_w, half_d, sills, width, height, spacing, margin=margin, proud=proud, frame="limestone")


def ground_plate(m, mat, x0, x1, z0, z1, y=0.0, thick=0.08):
    m.box(mat, x0, x1, y, y + thick, z0, z1)


def boulder(m, mat, cx, cz, r, h, y0=0.0, seed=0):
    """A rough rock: an irregular low frustum, deterministic from the seed."""
    rz = r * (0.75 + 0.1 * (seed % 3))
    m.frustum(mat, cx, cz, r, r * 0.55, y0, y0 + h, seg=7, rz0=rz, rz1=rz * 0.5)


# =============================================================================
# Churches
# =============================================================================

@landmark("gothic-cathedral", "Gothic cathedral",
          "A great gothic cathedral of about 110 m: a 30 m high nave with aisles and flying buttresses, a transept, "
          "an apse with its ambulatory, and a west front with a rose window between two towers with 90 m spires.",
          storeys=1, jobs=25, visitors=2000, basement_levels=1, depth_m=5.0, icon="landmark")
def gothic_cathedral(m):
    stone, roof = "limestone", "lead"
    west, east = 44.0, -44.0
    # Nave and aisles.
    m.box(stone, -7.0, 7.0, 0.0, 30.0, east, west)
    m.gable_roof(roof, -7.6, 7.6, east, west, 30.0, 11.0, along="z")
    for s in (-1, 1):
        x_in, x_out = s * 7.0, s * 15.0
        m.box(stone, min(x_in, x_out), max(x_in, x_out), 0.0, 16.0, east + 2.0, west)
        lean_to(m, roof, x_out + s * 0.4, x_in, 16.0, 21.0, east + 2.0, west)
        lancets(m, "stained_glass", x_out, east + 4.0, west - 2.0, 4.0, 12.0, 10, width=1.6)
        lancets(m, "stained_glass", s * 7.0, east + 4.0, west - 2.0, 21.5, 27.0, 10, width=1.8)
        # Flying buttresses: a pier outside each bay, a sloping arch up to the nave wall.
        for i in range(10):
            z = east + 4.0 + i * (west - 2.0 - east - 4.0) / 9
            if -13.0 < z < 3.0:
                continue  # the transept
            m.cbox(stone, s * 16.2, z, 2.0, 1.6, 0.0, 22.0)
            m.frustum(stone, s * 16.2, z, 0.8, 0.0, 22.0, 25.5, seg=4)
            m.beam(stone, (s * 16.0, 20.5, z), (s * 7.4, 26.0, z), 0.9)
    # Transept.
    m.box(stone, -24.0, 24.0, 0.0, 30.0, -13.0, 3.0)
    m.gable_roof(roof, -24.4, 24.4, -13.4, 3.4, 30.0, 11.0, along="x")
    for s in (-1, 1):
        disc(m, "stained_glass", (s * 24.0, 21.0, -5.0), (s, 0, 0), 4.0, 0.15, seg=16)
        xa, xb = sorted((s * 23.95, s * 24.12))
        m.box("door", xa, xb, 0.0, 7.0, -7.0, -3.0)
    # Crossing spire (fleche).
    m.cbox(roof, 0.0, -5.0, 6.0, 6.0, 41.0, 46.0)
    spire(m, roof, 0.0, -5.0, 3.2, 46.0, 16.0, seg=8)
    # Apse and ambulatory.
    m.frustum(stone, 0.0, east, 7.0, 7.0, 0.0, 30.0, seg=10)
    m.frustum(roof, 0.0, east, 7.6, 0.0, 30.0, 39.0, seg=10)
    m.frustum(stone, 0.0, east - 1.0, 13.0, 13.0, 0.0, 15.0, seg=12)
    m.frustum(roof, 0.0, east - 1.0, 13.4, 7.0, 15.0, 20.0, seg=12)
    for i in range(7):
        a = math.pi + math.pi * (i + 0.5) / 7
        m.cbox(stone, 14.0 * math.cos(a), east - 1.0 + 14.0 * math.sin(a), 1.6, 1.6, 0.0, 19.0)
    # West front: towers, gable, rose, portals.
    tw = 11.0
    for s in (-1, 1):
        x0, x1 = (4.0, 4.0 + tw) if s > 0 else (-4.0 - tw, -4.0)
        xc = (x0 + x1) / 2
        m.box(stone, x0, x1, 0.0, 62.0, west - 1.0, west + 10.0)
        for y in (20.0, 40.0, 61.0):
            m.box("limestone_dark", x0 - 0.3, x1 + 0.3, y, y + 1.0, west - 1.3, west + 10.3)  # string courses
        for y in (44.0,):
            pointed_opening(m, "opening", xc, west + 10.0, 3.0, y, y + 10.0)
        for cx, cz in ((x0 + 0.6, west - 0.4), (x1 - 0.6, west - 0.4), (x0 + 0.6, west + 9.4), (x1 - 0.6, west + 9.4)):
            m.frustum(stone, cx, cz, 0.9, 0.0, 62.0, 67.0, seg=4)
        m.frustum(stone, xc, west + 4.5, 4.2, 4.2, 62.0, 66.0, seg=8)
        spire(m, stone, xc, west + 4.5, 4.4, 66.0, 25.0, seg=8)
        pointed_opening(m, "door", xc, west + 10.0, 3.6, 0.0, 6.0, proud=0.25)
    m.box(stone, -4.0, 4.0, 0.0, 36.0, west - 1.0, west + 8.0)
    gable_end(m, stone, -4.0, 4.0, west + 6.0, 36.0, 6.0, thick=2.0)
    disc(m, "stained_glass", (0.0, 25.0, west + 8.0), (0, 0, 1), 3.4, 0.2, seg=16)
    disc(m, "limestone_dark", (0.0, 25.0, west + 7.9), (0, 0, 1), 3.9, 0.2, seg=16)
    pointed_opening(m, "door", 0.0, west + 8.0, 4.6, 0.0, 8.0, proud=0.25)
    m.box("limestone_dark", -15.0, 15.0, 15.0, 16.2, west + 7.8, west + 10.4)  # gallery of kings
    # Close in the faces of the front between the towers and the gable.
    m.box(stone, -15.0, 15.0, 0.0, 15.0, west - 1.0, west + 8.0)


@landmark("romanesque-church", "Romanesque church",
          "A small romanesque church of rough stone: a nave with low aisles, a round apse, round-arched windows and a "
          "square bell tower with a pyramid roof, as found in villages and old town quarters.",
          storeys=1, jobs=2, visitors=250, basement_levels=0, depth_m=2.0, icon="landmark")
def romanesque_church(m):
    stone, roof = "sandstone", "terracotta"
    m.box(stone, -6.0, 6.0, 0.0, 13.0, -12.0, 18.0)
    m.gable_roof(roof, -6.5, 6.5, -12.0, 18.4, 13.0, 4.5, along="z")
    for s in (-1, 1):
        m.box(stone, min(s * 6.0, s * 10.0), max(s * 6.0, s * 10.0), 0.0, 7.0, -10.0, 18.0)
        lean_to(m, roof, s * 10.4, s * 6.0, 7.0, 9.5, -10.0, 18.0)
        for i in range(5):
            z = -7.0 + i * 5.5
            for x in (s * 10.0, s * 6.0):
                y0 = 3.0 if abs(x) > 8 else 9.5
                m.box("window", x - 0.06, x + 0.06, y0, y0 + 1.6, z - 0.35, z + 0.35)
                m.tube("window", (x - 0.06, y0 + 1.6, z), (x + 0.06, y0 + 1.6, z), 0.35, 0.35, 6)
        # Lombard band under the eaves.
        for i in range(14):
            z = -11.0 + i * 2.1
            m.box("limestone_dark", s * 6.0 - 0.12, s * 6.0 + 0.12, 12.2, 12.6, z, z + 1.2)
    # Apse.
    m.frustum(stone, 0.0, -12.0, 5.5, 5.5, 0.0, 10.0, seg=12)
    m.frustum(roof, 0.0, -12.0, 6.0, 0.0, 10.0, 13.0, seg=12)
    for i in range(3):
        a = math.pi + math.pi * (i + 1) / 4
        x, z = 5.6 * math.cos(a), -12.0 + 5.6 * math.sin(a)
        m.cbox("window", x, z, 0.5, 0.5, 4.0, 6.2)
    # West front: portal with tympanum, a small rose.
    m.box("limestone_dark", -2.6, 2.6, 0.0, 5.6, 18.0, 18.6)
    round_opening(m, "door", 0.0, 18.6, 3.0, 0.0, 3.6, proud=0.15)
    disc(m, "window", (0.0, 9.0, 18.0), (0, 0, 1), 1.2, 0.2, seg=12)
    gable_end(m, stone, -6.0, 6.0, 17.8, 13.0, 4.5, thick=0.5)
    # Bell tower beside the front.
    m.box(stone, 10.0, 16.0, 0.0, 26.0, 10.0, 16.0)
    for y in (17.0, 21.5):
        for (x0, x1, z0, z1) in ((12.2, 13.8, 15.95, 16.1), (12.2, 13.8, 9.9, 10.05), (15.95, 16.1, 12.2, 13.8), (9.9, 10.05, 12.2, 13.8)):
            m.box("opening", x0, x1, y, y + 3.0, z0, z1)
    m.pyramid_roof(roof, 9.7, 16.3, 9.7, 16.3, 26.0, 6.5)
    m.tube("iron", (13.0, 32.3, 13.0), (13.0, 34.0, 13.0), 0.08, 0.08, 6)
    m.box("iron", 12.4, 13.6, 33.3, 33.45, 12.95, 13.05)


@landmark("ruined-abbey", "Ruined abbey",
          "The roofless ruin of a medieval abbey church: broken nave walls with empty lancet windows, a west gable, "
          "the stumps of the crossing tower and fragments of the cloister arcade, standing in grass.",
          storeys=1, jobs=2, visitors=150, basement_levels=0, depth_m=2.0, icon="landmark")
def ruined_abbey(m):
    stone, moss = "limestone_dark", "moss"
    ground_plate(m, "grass", -14.0, 30.0, -32.0, 26.0, thick=0.06)
    heights = [12.0, 11.5, 9.0, 12.5, 6.0, 0.0, 10.5, 12.0, 8.0, 12.0]
    for s in (-1, 1):
        x = s * 9.0
        for i, h in enumerate(heights if s < 0 else list(reversed(heights))):
            z = -18.0 + i * 4.0
            if h > 0:
                m.box(stone, x - 0.7, x + 0.7, 0.0, h, z - 0.8, z + 0.8)  # pier
                m.box(moss, x - 0.72, x + 0.72, h, h + 0.15, z - 0.82, z + 0.82)
            if i < len(heights) - 1:
                low = 2.0 if (i + (s > 0)) % 3 else 4.5
                m.box(stone, x - 0.6, x + 0.6, 0.0, low, z + 0.8, z + 3.2)  # sill wall below an empty window
                m.box(moss, x - 0.62, x + 0.62, low, low + 0.1, z + 0.8, z + 3.2)
    # West gable with its great empty window.
    for x0, x1 in ((-9.7, -2.5), (2.5, 9.7)):
        m.box(stone, x0, x1, 0.0, 15.0, 20.0, 21.4)
    m.box(stone, -2.5, 2.5, 0.0, 1.5, 20.0, 21.4)
    m.box(stone, -2.5, 2.5, 13.0, 15.0, 20.0, 21.4)
    gable_end(m, stone, -9.7, 9.7, 20.7, 15.0, 6.5, thick=1.4)
    m.box(moss, -9.7, -2.5, 15.0, 15.15, 20.0, 21.4)
    # East end: one side of the gable left standing.
    m.box(stone, -9.7, -3.0, 0.0, 14.0, -21.4, -20.0)
    m.box(stone, -3.0, 0.5, 0.0, 9.0, -21.4, -20.0)
    m.box(stone, 4.0, 9.7, 0.0, 5.0, -21.4, -20.0)
    # Crossing tower: four broken piers and an arch fragment.
    for (x, z, h) in ((-4.0, -6.0, 18.0), (4.0, -6.0, 14.0), (-4.0, -14.0, 9.0), (4.0, -14.0, 16.5)):
        m.cbox(stone, x, z, 2.4, 2.4, 0.0, h)
        m.cbox(moss, x, z, 2.45, 2.45, h, h + 0.15)
    m.box(stone, -5.2, 5.2, 12.0, 14.0, -6.8, -5.2)
    # Cloister arcade on the south side, half fallen.
    for i in range(9):
        for (x, z) in ((11.0 + i * 2.2, 10.0), (11.0 + i * 2.2, -10.0)):
            if (i * 7 + int(z)) % 4 == 1:
                continue
            m.frustum("limestone", x, z, 0.22, 0.2, 0.6, 3.4, seg=6)
        if i % 3 != 2:
            m.box("limestone", 11.0 + i * 2.2 - 0.4, 11.0 + i * 2.2 + 1.8, 3.4, 4.0, 9.7, 10.3)
    m.box(stone, 10.0, 29.0, 0.0, 0.6, 9.6, 10.4)
    m.box(stone, 10.0, 29.0, 0.0, 0.6, -10.4, -9.6)
    m.box(stone, 28.6, 29.4, 0.0, 3.0, -10.4, 10.4)
    # Fallen stones.
    for i, (x, z) in enumerate(((-6.0, 6.0), (5.5, 13.0), (12.0, 0.0), (20.0, -3.0), (-11.5, -8.0), (24.0, 4.5), (2.0, -24.0))):
        boulder(m, stone, x, z, 0.9 + 0.2 * (i % 3), 0.6 + 0.15 * (i % 2), seed=i)


# =============================================================================
# Fortifications
# =============================================================================

@landmark("hilltop-castle", "Hilltop castle",
          "A medieval castle on its rock: a curtain wall with round corner towers, a gatehouse reached by a ramp, "
          "a square keep of about 30 m and a great hall inside the walls.",
          storeys=4, jobs=15, visitors=800, basement_levels=1, depth_m=5.0, icon="landmark")
def hilltop_castle(m):
    stone, roof = "granite", "slate"
    base = 7.0
    # The rock it stands on.
    m.taper("rock", 84.0, 70.0, 0.0, base, -40.0, 36.0, -34.0, 30.0)
    for i, (x, z, r) in enumerate(((-40.0, 10.0, 6.0), (38.0, -22.0, 7.0), (-30.0, -36.0, 5.5), (36.0, 26.0, 5.0))):
        boulder(m, "rock", x, z, r, base * 0.8, seed=i)
    # Curtain wall.
    hw, hd, top = 32.0, 26.0, base + 11.0
    for s in (-1, 1):
        if s < 0:
            m.box(stone, -hw, hw, base, top, -hd - 1.5, -hd + 1.5)  # back wall (the front has the gatehouse)
        m.box(stone, s * hw - 1.5, s * hw + 1.5, base, top, -hd, hd)
        merlons(m, stone, -hd + 4, hd - 4, s * hw + s * 1.0, top, along="z", thick=0.9)
    for x0, x1 in ((-hw, -7.0), (7.0, hw)):  # the front wall, open for the gatehouse
        m.box(stone, x0, x1, base, top, hd - 1.5, hd + 1.5)
        merlons(m, stone, x0 + 4, x1 - 2, hd + 1.0, top, along="x", thick=0.9)
    merlons(m, stone, -hw + 4, hw - 4, -hd - 1.0, top, along="x", thick=0.9)
    # Corner towers with conical roofs.
    for sx in (-1, 1):
        for sz in (-1, 1):
            round_tower(m, stone, sx * hw, sz * hd, 5.0, base, top + 6.0, roof=roof, roof_rise=8.0)
            m.box("window", sx * hw - 0.4, sx * hw + 0.4, top + 1.5, top + 3.2, sz * hd + sz * 4.95, sz * hd + sz * 5.05)
    # Gatehouse.
    for s in (-1, 1):
        round_tower(m, stone, s * 5.5, hd + 1.5, 4.0, base, top + 5.0, crenel=stone)
    m.box(stone, -5.5, 5.5, base, top + 4.0, hd - 2.0, hd + 3.0)
    merlons(m, stone, -5.0, 5.0, hd + 2.6, top + 4.0, along="x", thick=0.8)
    round_opening(m, "opening", 0.0, hd + 3.0, 3.6, base, base + 4.5, proud=0.1)
    # Ramp up the rock to the gate.
    m.solid("granite", [(-3.0, base, hd + 3.0), (3.0, base, hd + 3.0), (-3.0, 0.0, hd + 3.0 + 16.0), (3.0, 0.0, hd + 3.0 + 16.0),
                        (-3.0, 0.0, hd + 3.0), (3.0, 0.0, hd + 3.0)],
            [(0, 1, 3, 2), (4, 5, 3, 2), (0, 1, 5, 4), (0, 2, 4), (1, 3, 5)])
    # Keep.
    kx0, kx1, kz0, kz1 = -20.0, -4.0, -20.0, -4.0
    m.box(stone, kx0, kx1, base, base + 30.0, kz0, kz1)
    m.box(stone, kx0 - 0.5, kx1 + 0.5, base + 30.0, base + 31.0, kz0 - 0.5, kz1 + 0.5)
    for z in (kz0 - 0.2, kz1 + 0.2):
        merlons(m, stone, kx0, kx1, z, base + 31.0, along="x", thick=0.8)
    for x in (kx0 - 0.2, kx1 + 0.2):
        merlons(m, stone, kz0 + 1.5, kz1 - 1.5, x, base + 31.0, along="z", thick=0.8)
    round_tower(m, stone, kx1, kz0, 2.0, base + 31.0, base + 36.0, roof=roof, roof_rise=4.0, seg=8)
    for y in (base + 8.0, base + 15.0, base + 22.0):
        for x in (-16.0, -8.0):
            m.box("window", x - 0.4, x + 0.4, y, y + 1.8, kz1 - 0.05, kz1 + 0.1)
    # Great hall against the back wall.
    m.box(stone, 0.0, 28.0, base, base + 9.0, -24.5, -14.0)
    m.gable_roof(roof, -0.3, 28.3, -24.8, -13.7, base + 9.0, 5.0, along="x")
    for x in (4.0, 9.0, 14.0, 19.0, 24.0):
        m.box("window", x - 0.6, x + 0.6, base + 3.0, base + 6.5, -14.05, -13.9)
    # The ward: a courtyard floor.
    ground_plate(m, "gravel", -hw + 1.5, hw - 1.5, -hd + 1.5, hd - 1.5, y=base, thick=0.05)


@landmark("town-walls-gate", "Town walls and gate",
          "A stretch of medieval town walls with a wall walk and battlements, two round towers, and a gatehouse "
          "flanked by drum towers over an arched road gate.",
          storeys=3, jobs=2, visitors=200, basement_levels=0, depth_m=2.5, icon="landmark")
def town_walls_gate(m):
    stone, roof = "sandstone", "terracotta"
    half, top = 44.0, 10.0
    for x0, x1 in ((-half, -7.0), (7.0, half)):
        m.box(stone, x0, x1, 0.0, top, -1.75, 1.75)
        merlons(m, stone, x0 + 1.0, x1 - 1.0, 1.4, top, along="x", thick=0.7)
        m.box("limestone_dark", x0, x1, 0.0, 1.0, -2.0, 2.0)  # plinth
    for s in (-1, 1):
        round_tower(m, stone, s * half, 0.0, 4.5, 0.0, top + 4.0, crenel=stone)
        m.box("opening", s * half - 0.3, s * half + 0.3, top - 3.0, top - 1.2, 4.4, 4.6)  # arrow slits
    # Gatehouse with drum towers.
    m.box(stone, -7.0, 7.0, 0.0, 16.0, -3.0, 3.0)
    m.gable_roof(roof, -7.4, 7.4, -3.4, 3.4, 16.0, 5.0, along="x")
    for s in (-1, 1):
        round_tower(m, stone, s * 7.0, 2.5, 5.0, 0.0, 18.0, roof=roof, roof_rise=7.5)
        for y in (6.0, 12.0):
            m.box("opening", s * 7.0 - 0.3, s * 7.0 + 0.3, y, y + 1.6, 7.45, 7.6)
    for facing in (1, -1):
        z = 3.0 if facing > 0 else -3.0
        round_opening(m, "opening", 0.0, z, 5.0, 0.0, 5.0, proud=0.12, facing=facing)
        m.box("limestone_dark", -3.4, 3.4, 7.5, 7.9, z - 0.2 if facing > 0 else z - 0.3, z + 0.3 if facing > 0 else z + 0.2)
    for i in range(6):  # portcullis bars in the opening
        x = -2.2 + i * 0.88
        m.box("iron", x - 0.06, x + 0.06, 3.0, 7.4, 3.12, 3.2)
    m.box("iron", -2.4, 2.4, 6.2, 6.32, 3.12, 3.2)
    m.box("window", -0.8, 0.8, 11.0, 13.0, 2.95, 3.1)
    disc(m, "gilt", (0.0, 14.6, 3.0), (0, 0, 1), 0.9, 0.12, seg=12)  # the town's arms


# =============================================================================
# Palaces and civic buildings
# =============================================================================

@landmark("baroque-palace", "Baroque palace",
          "A baroque palace of three storeys with a 90 m front: a domed central pavilion with a pediment, two wings "
          "around a paved court of honour, gilded gates, and a formal parterre garden with a fountain.",
          storeys=3, jobs=120, visitors=1500, basement_levels=1, depth_m=4.5, icon="crown")
def baroque_palace(m):
    wall, roof, trim = "render_cream", "slate", "limestone"
    hw = 45.0
    zb0, zb1 = -26.0, -10.0
    # Corps de logis.
    m.box(wall, -hw, hw, 0.0, 18.0, zb0, zb1)
    m.mansard(roof, -hw - 0.3, hw + 0.3, zb0 - 0.3, zb1 + 0.3, 18.0, 5.5, 2.5)
    m.box(trim, -hw - 0.2, hw + 0.2, 17.4, 18.2, zb0 - 0.2, zb1 + 0.2)
    for y in (6.0, 12.0):
        m.box(trim, -hw - 0.1, hw + 0.1, y - 0.3, y, zb0 - 0.1, zb1 + 0.1)
    for x in [(-hw + 3.0 + i * 3.5) for i in range(26)]:
        if abs(x) < 10.5:
            continue
        for y in (1.6, 7.4, 13.2):
            m.box("window", x - 0.75, x + 0.75, y, y + 3.0, zb1 - 0.02, zb1 + 0.1)
            m.box("window", x - 0.75, x + 0.75, y, y + 3.0, zb0 - 0.1, zb0 + 0.02)
    # Central pavilion with pediment and dome.
    m.box(wall, -10.0, 10.0, 0.0, 21.0, zb0 - 2.0, zb1 + 2.5)
    for x in (-8.0, -4.0, 4.0, 8.0):
        column(m, trim, x, zb1 + 3.0, 0.55, 6.0, 19.0)
    m.box(trim, -10.2, 10.2, 19.0, 21.0, zb1 + 2.0, zb1 + 3.7)
    gable_end(m, trim, -10.2, 10.2, zb1 + 3.0, 21.0, 5.0, thick=1.4)
    for x in (-2.0, 2.0):
        m.box("window", x - 0.8, x + 0.8, 7.4, 11.4, zb1 + 2.45, zb1 + 2.6)
    round_opening(m, "door", 0.0, zb1 + 2.5, 3.0, 0.0, 4.2, proud=0.15)
    m.frustum(wall, 0.0, -18.0, 7.0, 7.0, 21.0, 26.0, seg=16)
    m.ellipsoid("copper_green", 0.0, 26.0, -18.0, 7.2, 7.5, 7.2, seg=16, rings=6)
    m.frustum(wall, 0.0, -18.0, 1.4, 1.4, 33.0, 36.0, seg=8)
    m.frustum("copper_green", 0.0, -18.0, 1.7, 0.0, 36.0, 38.0, seg=8)
    m.tube("gilt", (0.0, 37.8, -18.0), (0.0, 40.0, -18.0), 0.15, 0.15, 6)
    # Wings round the court of honour.
    for s in (-1, 1):
        x0, x1 = (hw - 13.0, hw) if s > 0 else (-hw, -hw + 13.0)
        m.box(wall, x0, x1, 0.0, 15.0, zb1, 30.0)
        m.mansard(roof, x0 - 0.3, x1 + 0.3, zb1, 30.3, 15.0, 5.0, 2.5)
        m.box(trim, x0 - 0.2, x1 + 0.2, 14.4, 15.2, zb1, 30.2)
        inner = x0 if s > 0 else x1
        for z in [(zb1 + 3.0 + i * 3.6) for i in range(10)]:
            for y in (1.6, 7.4):
                m.box("window", inner - 0.08, inner + 0.08, y, y + 3.0, z - 0.7, z + 0.7)
        m.box("window", (x0 + x1) / 2 - 3.0, (x0 + x1) / 2 + 3.0, 7.4, 10.4, 29.98, 30.1)
        m.box("window", (x0 + x1) / 2 - 3.0, (x0 + x1) / 2 + 3.0, 1.6, 4.6, 29.98, 30.1)
    # Court of honour, gates and parterre.
    ground_plate(m, "paving", -hw + 13.0, hw - 13.0, zb1, 30.0, thick=0.06)
    for x in [(-hw + 13.5 + i * 1.1) for i in range(int((2 * hw - 27.0) / 1.1) + 1)]:
        if abs(x) < 3.0:
            continue
        m.box("iron", x - 0.05, x + 0.05, 0.0, 2.6, 29.95, 30.05)
    m.box("iron", -hw + 13.0, hw - 13.0, 2.4, 2.55, 29.9, 30.1)
    for s in (-1, 1):
        m.cbox(trim, s * 3.4, 30.0, 1.2, 1.2, 0.0, 4.0)
        m.cbox("gilt", s * 3.4, 30.0, 0.7, 0.7, 4.0, 4.8)
    m.box("gilt", -3.0, 3.0, 0.0, 3.4, 29.97, 30.03)
    ground_plate(m, "gravel", -hw, hw, 30.0, 66.0, thick=0.05)
    for sx in (-1, 1):
        for sz in (0, 1):
            x0 = 4.0 if sx > 0 else -hw + 2.0
            x1 = hw - 2.0 if sx > 0 else -4.0
            z0 = 33.0 + sz * 16.5
            m.box("grass", x0, x1, 0.0, 0.12, z0, z0 + 13.5)
            m.box("leaf_dark", x0, x1, 0.12, 0.6, z0, z0 + 0.6)  # box hedge edges
            m.box("leaf_dark", x0, x1, 0.12, 0.6, z0 + 12.9, z0 + 13.5)
            m.box("leaf_dark", x0, x0 + 0.6, 0.12, 0.6, z0, z0 + 13.5)
            m.box("leaf_dark", x1 - 0.6, x1, 0.12, 0.6, z0, z0 + 13.5)
            for i in range(4):
                m.frustum("leaf_dark", x0 + 3.0 + i * (x1 - x0 - 6.0) / 3, z0 + 6.75, 0.6, 0.0, 0.12, 2.6, seg=6)
    m.frustum(trim, 0.0, 48.0, 5.0, 5.0, 0.0, 0.7, seg=16)
    m.frustum("water", 0.0, 48.0, 4.5, 4.5, 0.7, 0.75, seg=16)
    m.frustum(trim, 0.0, 48.0, 0.6, 0.4, 0.7, 3.5, seg=8)


@landmark("town-hall-belfry", "Town hall with belfry",
          "A gothic town hall on its market square: an arcaded ground floor, a steep roof with stepped gables, and a "
          "70 m belfry with a clock, an open lantern and a gilded weathervane.",
          storeys=3, jobs=150, visitors=300, basement_levels=1, depth_m=4.5, icon="landmark")
def town_hall_belfry(m):
    wall, roof, trim = "brick_yellow", "slate", "limestone"
    hw, z0, z1 = 24.0, -22.0, -6.0
    m.box(wall, -hw, hw, 0.0, 15.0, z0, z1)
    m.gable_roof(roof, -hw, hw, z0 - 0.3, z1 + 0.3, 15.0, 11.0, along="x")
    # Arcade on the square.
    m.box("opening", -hw + 1.0, hw - 1.0, 0.0, 4.2, z1 - 0.02, z1 + 0.06)
    for i in range(13):
        x = -hw + 1.0 + i * (2 * hw - 2.0) / 12
        m.box(trim, x - 0.55, x + 0.55, 0.0, 5.0, z1, z1 + 0.6)
    m.box(trim, -hw, hw, 5.0, 5.6, z1, z1 + 0.6)
    for x in [(-hw + 2.5 + i * 3.4) for i in range(14)]:
        if abs(x) < 6.0:
            continue
        for y in (6.8, 10.8):
            m.box("window", x - 0.6, x + 0.6, y, y + 2.6, z1 - 0.02, z1 + 0.1)
    # Dormers in the roof.
    for x in (-18.0, -11.0, 11.0, 18.0):
        m.box(roof, x - 1.0, x + 1.0, 17.0, 19.4, z1 - 3.5, z1 - 1.0)
        m.box("window", x - 0.6, x + 0.6, 17.4, 19.0, z1 - 1.05, z1 - 0.95)
    # Stepped gables at both ends.
    for s in (-1, 1):
        steps = 6
        for i in range(steps):
            w = 16.0 * (1 - i / steps)
            m.box(wall, s * hw - 0.4, s * hw + 0.4, 15.0 + i * 1.9, 15.0 + (i + 1) * 1.9, (z0 + z1) / 2 - w / 2, (z0 + z1) / 2 + w / 2)
    # Belfry.
    bz0, bz1 = -9.0, 0.0
    m.box(wall, -4.5, 4.5, 0.0, 40.0, bz0, bz1)
    round_opening(m, "door", 0.0, bz1, 2.4, 0.0, 3.0, proud=0.15)
    for y in (8.0, 15.0, 22.0):
        m.box("window", -0.6, 0.6, y, y + 3.0, bz1 - 0.02, bz1 + 0.1)
    clock_faces(m, 0.0, (bz0 + bz1) / 2, 4.5, 33.5, 2.2)
    m.box(trim, -5.0, 5.0, 40.0, 41.0, bz0 - 0.5, bz1 + 0.5)
    for sx in (-1, 1):
        for sz in (-1, 1):
            m.frustum(trim, sx * 4.5, (bz0 + bz1) / 2 + sz * 4.5, 0.5, 0.0, 41.0, 44.5, seg=4)
    bc = (bz0 + bz1) / 2
    # Octagonal bell stage, open between eight piers round the dark bell chamber.
    m.frustum(wall, 0.0, bc, 3.6, 3.6, 41.0, 44.0, seg=8)
    m.frustum("opening", 0.0, bc, 2.6, 2.6, 44.0, 49.0, seg=8)
    for i in range(8):
        a = 2 * math.pi * i / 8
        m.frustum(wall, 3.3 * math.cos(a), bc + 3.3 * math.sin(a), 0.45, 0.45, 44.0, 49.0, seg=6)
    m.frustum(wall, 0.0, bc, 3.6, 3.6, 49.0, 51.0, seg=8)
    m.frustum("copper_green", 0.0, bc, 3.9, 1.6, 51.0, 54.0, seg=8)
    for i in range(8):
        a = 2 * math.pi * (i + 0.5) / 8
        m.tube("copper_green", (1.5 * math.cos(a), 54.0, bc + 1.5 * math.sin(a)), (1.5 * math.cos(a), 57.5, bc + 1.5 * math.sin(a)), 0.15, 0.15, 6)
    m.frustum("copper_green", 0.0, bc, 1.7, 1.7, 57.5, 58.2, seg=8)
    spire(m, "copper_green", 0.0, bc, 1.6, 58.2, 11.0, seg=8)
    # The market square in front, with its fountain.
    ground_plate(m, "paving", -26.0, 26.0, -6.0, 26.0, thick=0.06)
    m.frustum(trim, 0.0, 14.0, 3.2, 3.2, 0.0, 0.8, seg=8)
    m.frustum("water", 0.0, 14.0, 2.8, 2.8, 0.8, 0.85, seg=8)
    m.frustum(trim, 0.0, 14.0, 0.5, 0.35, 0.8, 4.4, seg=8)
    m.cbox("gilt", 0.0, 14.0, 0.6, 0.6, 4.4, 5.6)


@landmark("clock-tower", "Clock tower",
          "A free-standing brick clock tower of about 55 m with stone quoins, a clock on each face, an open bell "
          "stage with corner pinnacles and a copper spire.",
          storeys=8, jobs=1, visitors=60, basement_levels=0, depth_m=4.0, icon="clock")
def clock_tower(m):
    wall, trim = "brick_red", "limestone"
    h = 4.0
    m.cbox(trim, 0, 0, 10.0, 10.0, 0.0, 2.0)
    m.cbox(wall, 0, 0, 2 * h, 2 * h, 2.0, 36.0)
    # Stone quoins: long and short blocks alternating up each corner.
    for sx in (-1, 1):
        for sz in (-1, 1):
            for k in range(21):
                y = 2.0 + k * 1.6
                ax, az = (1.1, 0.6) if k % 2 == 0 else (0.6, 1.1)
                xa, xb = sorted((sx * (h + 0.06), sx * (h - ax)))
                za, zb = sorted((sz * (h + 0.06), sz * (h - az)))
                m.box(trim, xa, xb, y, y + 0.8, za, zb)
    for side_n in ((0, 1), (0, -1), (1, 0), (-1, 0)):
        for y in (9.0, 17.0):
            cx, cz = side_n[0] * h, side_n[1] * h
            if side_n[0]:
                m.box("window", cx - 0.06, cx + 0.06, y, y + 2.4, -0.4, 0.4)
            else:
                m.box("window", -0.4, 0.4, y, y + 2.4, cz - 0.06, cz + 0.06)
    round_opening(m, "door", 0.0, h, 1.6, 2.0, 4.6, proud=0.12)
    m.cbox(trim, 0, 0, 2 * h + 0.6, 2 * h + 0.6, 26.0, 26.6)
    clock_faces(m, 0.0, 0.0, h, 30.5, 2.4)
    m.cbox(trim, 0, 0, 2 * h + 0.8, 2 * h + 0.8, 35.4, 36.2)
    # Bell stage, open on every side.
    for sx in (-1, 1):
        for sz in (-1, 1):
            m.cbox(wall, sx * (h - 0.8), sz * (h - 0.8), 1.6, 1.6, 36.2, 43.0)
            m.frustum(trim, sx * (h - 0.4), sz * (h - 0.4), 0.55, 0.0, 44.0, 48.0, seg=4)
    m.cbox(wall, 0, 0, 2 * h - 3.2, 2 * h - 3.2, 36.2, 43.0)
    m.cbox("bronze", 0, 0, 1.6, 1.6, 38.0, 40.0)  # the bell
    m.cbox(trim, 0, 0, 2 * h + 0.6, 2 * h + 0.6, 43.0, 44.0)
    m.pyramid_roof("copper_green", -h + 0.4, h - 0.4, -h + 0.4, h - 0.4, 44.0, 2.0)
    spire(m, "copper_green", 0.0, 0.0, 2.6, 45.0, 9.5, seg=8)


@landmark("triumphal-arch", "Triumphal arch",
          "A monumental stone arch of about 50 m: a great central archway, engaged columns and relief panels on both "
          "faces, a cornice and an attic carrying a bronze chariot group.",
          storeys=1, jobs=2, visitors=400, basement_levels=0, depth_m=3.0, icon="landmark")
def triumphal_arch(m):
    stone, dark = "limestone", "limestone_dark"
    hw, hd = 22.0, 11.0
    open_hw, open_h = 7.0, 26.0
    for s in (-1, 1):
        x0, x1 = (open_hw, hw) if s > 0 else (-hw, -open_hw)
        m.box(stone, x0, x1, 0.0, 38.0, -hd, hd)
        # A small transverse arch through each pier, seen on its outer side.
        xa, xb = sorted((s * (hw - 0.02), s * (hw + 0.08)))
        m.box("opening", xa, xb, 0.0, 9.0, -2.5, 2.5)
        for zf in (1, -1):
            z = zf * hd
            for x in (s * 8.2, s * 20.8):
                m.frustum(stone, x, z + zf * 0.6, 0.8, 0.72, 2.0, 31.0, seg=10)
                m.cbox(stone, x, z + zf * 0.6, 2.0, 2.0, 0.0, 2.0)
                m.cbox(stone, x, z + zf * 0.6, 2.0, 2.0, 31.0, 32.0)
            xa, xb = sorted((s * 10.0, s * 19.0))
            za, zb = sorted((z - zf * 0.1, z + zf * 0.3))
            m.box(dark, xa, xb, 14.0, 24.0, za, zb)  # relief panel
    m.box(stone, -open_hw, open_hw, open_h + 4.0, 38.0, -hd, hd)
    # The archway's round head: steps of masonry approximating the curve.
    for i in range(6):
        a1 = math.pi * (i + 1) / 12
        x_in = open_hw * math.cos(a1)
        y = open_h - open_hw + open_hw * math.sin(a1) + 3.0
        for s in (-1, 1):
            m.box(stone, min(s * x_in, s * open_hw), max(s * x_in, s * open_hw), y, open_h + 4.0, -hd, hd)
    m.box(dark, -open_hw, open_hw, 0.0, 0.3, -hd, hd)  # the road through
    # Keystones and spandrel figures.
    for zf in (1, -1):
        m.cbox(dark, 0.0, zf * (hd + 0.2), 1.6, 0.6, open_h + 1.8, open_h + 4.0)
        za, zb = sorted((zf * (hd - 0.2), zf * (hd + 0.25)))
        for s in (-1, 1):
            m.box("bronze", s * 3.5 - 1.6, s * 3.5 + 1.6, open_h + 1.0, open_h + 3.4, za, zb)  # spandrel figures
    # Entablature, cornice, attic.
    m.box(stone, -hw - 0.5, hw + 0.5, 32.0, 33.5, -hd - 1.6, hd + 1.6)
    m.box(dark, -hw - 0.8, hw + 0.8, 37.0, 38.0, -hd - 1.0, hd + 1.0)
    m.box(stone, -hw + 0.8, hw - 0.8, 38.0, 46.0, -hd + 0.8, hd - 0.8)
    m.box(dark, -hw + 0.5, hw - 0.5, 46.0, 47.0, -hd + 0.5, hd - 0.5)
    for zf in (1, -1):
        m.box("bronze", -9.0, 9.0, 40.0, 44.0, zf * (hd - 0.8) - 0.05, zf * (hd - 0.8) + 0.05)  # inscription plate
    # Chariot group.
    for i in range(4):
        x = -4.2 + i * 2.8
        m.box("bronze", x - 0.6, x + 0.6, 47.0, 49.2, 0.5, 4.5)  # horse bodies
        m.box("bronze", x - 0.45, x + 0.45, 48.6, 51.2, 3.6, 5.0)  # necks and heads
    m.box("bronze", -2.5, 2.5, 47.0, 49.0, -3.5, 0.0)  # chariot
    m.frustum("bronze", 0.0, -2.0, 0.6, 0.5, 49.0, 53.0, seg=6)  # driver
    m.ellipsoid("bronze", 0.0, 53.6, -2.0, 0.5, 0.6, 0.5, seg=6, rings=4)
    m.beam("bronze", (0.0, 52.5, -2.0), (1.2, 55.5, -1.5), 0.25)


@landmark("opera-house", "Opera house",
          "A grand opera house: a colonnaded front with gilded figures on its attic, a domed auditorium for about "
          "1,800, a tall fly tower over the stage and the workshops behind.",
          storeys=5, jobs=400, visitors=1800, basement_levels=2, depth_m=9.0, icon="landmark")
def opera_house(m):
    wall, trim, roof = "limestone", "sandstone", "copper_green"
    # Foyer front.
    fz0, fz1 = 18.0, 40.0
    m.box(wall, -30.0, 30.0, 0.0, 22.0, fz0, fz1)
    m.box(trim, -30.4, 30.4, 0.0, 6.0, fz0 - 0.4, fz1 + 0.4)  # rusticated base
    for i in range(7):
        x = -21.0 + i * 7.0
        round_opening(m, "window" if i % 3 else "door", x, fz1 + 0.4, 3.6, 0.0, 3.8, proud=0.12)
    m.box("opening", -26.0, 26.0, 6.5, 18.0, fz1 - 0.02, fz1 + 0.05)  # loggia behind the columns
    for i in range(14):
        x = -26.0 + i * 4.0
        column(m, wall, x, fz1 + 1.2, 0.6, 6.0, 18.5)
    m.box(trim, -30.4, 30.4, 18.5, 20.0, fz0 - 0.4, fz1 + 2.2)
    m.box(wall, -30.0, 30.0, 20.0, 24.0, fz0, fz1)
    for s in (-1, 1):
        m.box(wall, s * 22.0 - 6.0, s * 22.0 + 6.0, 0.0, 26.0, fz1 - 2.0, fz1 + 2.4)  # corner pavilions
        m.box(trim, s * 22.0 - 6.3, s * 22.0 + 6.3, 25.0, 26.0, fz1 - 2.3, fz1 + 2.7)
        m.cbox("gilt", s * 22.0, fz1 + 1.6, 1.4, 1.4, 26.0, 30.0)  # gilded figure groups
        m.ellipsoid("gilt", s * 22.0 + s * 0.6, 31.0, fz1 + 1.6, 1.2, 1.4, 0.8, seg=6, rings=4)
        m.box("window", s * 22.0 - 2.0, s * 22.0 + 2.0, 8.0, 16.0, fz1 + 2.38, fz1 + 2.5)
    m.gable_roof(roof, -30.3, 30.3, fz0 - 0.3, fz1 - 2.0, 24.0, 4.0, along="x")
    # Auditorium drum and dome.
    m.frustum(wall, 0.0, 0.0, 24.0, 24.0, 0.0, 26.0, seg=20)
    for i in range(20):
        a = 2 * math.pi * (i + 0.5) / 20
        if math.sin(a) > 0.6:
            continue
        m.cbox("window", 24.0 * math.cos(a), 24.0 * math.sin(a), 1.0, 1.0, 14.0, 18.0)
    m.frustum(trim, 0.0, 0.0, 24.6, 24.6, 25.0, 26.5, seg=20)
    m.ellipsoid(roof, 0.0, 26.0, 0.0, 23.5, 11.0, 23.5, seg=20, rings=8)
    m.frustum(roof, 0.0, 0.0, 2.2, 2.2, 36.0, 39.0, seg=8)
    m.frustum("gilt", 0.0, 0.0, 1.0, 0.0, 39.0, 42.0, seg=8)
    # Fly tower over the stage, and the workshops behind.
    m.box(wall, -16.0, 16.0, 0.0, 44.0, -38.0, -14.0)
    m.gable_roof(roof, -16.4, 16.4, -38.4, -13.6, 44.0, 6.0, along="x")
    gable_end(m, wall, -16.0, 16.0, -13.7, 44.0, 6.0, thick=0.5)
    disc(m, "gilt", (0.0, 47.0, -13.4), (0, 0, 1), 1.2, 0.15, seg=12)  # lyre medallion
    m.box(wall, -34.0, 34.0, 0.0, 20.0, -52.0, -24.0)
    m.box(trim, -34.3, 34.3, 19.4, 20.4, -52.3, -23.7)
    for x in [(-31.0 + i * 3.5) for i in range(18)]:
        for y in (3.0, 8.0, 13.0):
            m.box("window", x - 0.6, x + 0.6, y, y + 2.4, -52.1, -51.98)
    for s in (-1, 1):
        m.box(wall, s * 26.0 - 6.0, s * 26.0 + 6.0, 0.0, 18.0, -24.0, fz0)  # side wings joining front and back
        m.gable_roof(roof, s * 26.0 - 6.3, s * 26.0 + 6.3, -24.0, fz0, 18.0, 3.0, along="z")
        for z in [(-20.0 + i * 3.5) for i in range(11)]:
            for y in (3.0, 8.5, 13.5):
                m.box("window", s * 32.0 - 0.06, s * 32.0 + 0.06, y, y + 2.6, z - 0.6, z + 0.6)


# =============================================================================
# Sport, coast, countryside, memory
# =============================================================================

@landmark("football-stadium", "Football stadium",
          "A 30,000-seat football stadium: four covered stands closed at the corners around a 105 x 68 m pitch, "
          "with a cantilevered roof, concourses below the stands and floodlight masts.",
          storeys=4, jobs=150, visitors=30000, basement_levels=0, depth_m=3.0, icon="trophy")
def football_stadium(m):
    # Pitch with its markings.
    ground_plate(m, "grass", -62.0, 62.0, -42.0, 42.0, thick=0.05)
    m.box("leaf_light", -52.5, 52.5, 0.05, 0.07, -34.0, 34.0)
    w = "pitch_white"
    lt = 0.12
    for z in (-34.0, 34.0):
        m.box(w, -52.5, 52.5, 0.07, 0.09, z - lt / 2, z + lt / 2)
    for x in (-52.5, 0.0, 52.5):
        m.box(w, x - lt / 2, x + lt / 2, 0.07, 0.09, -34.0, 34.0)
    for s in (-1, 1):
        x = s * 52.5
        xi = x - s * 16.5
        m.box(w, min(x, xi), max(x, xi), 0.07, 0.09, -20.16 - lt / 2, -20.16 + lt / 2)
        m.box(w, min(x, xi), max(x, xi), 0.07, 0.09, 20.16 - lt / 2, 20.16 + lt / 2)
        m.box(w, xi - lt / 2, xi + lt / 2, 0.07, 0.09, -20.16, 20.16)
        # Goal: posts and crossbar, 7.32 x 2.44 m.
        for z in (-3.66, 3.66):
            m.box(w, x - 0.06, x + 0.06, 0.0, 2.44, z - 0.06, z + 0.06)
        m.box(w, x - 0.06, x + 0.06, 2.38, 2.5, -3.66, 3.66)
        m.box("fence", x + s * 1.8 - 0.03, x + s * 1.8 + 0.03, 0.0, 2.0, -3.7, 3.7)
    for i in range(16):
        a = 2 * math.pi * i / 16
        m.cbox(w, 9.15 * math.cos(a), 9.15 * math.sin(a), 1.2, 0.12, 0.07, 0.09)
    # Stands: raked seating from 1.5 m at the front to 22 m at the back.
    inner_x, inner_z, depth = 62.0, 42.0, 32.0
    front, back = 1.5, 22.0

    def stand(seat, p_front0, p_front1, p_back0, p_back1):
        """A raked stand between a front edge (two points) and a back edge (two points), each (x, z)."""
        pts = [(p_front0[0], 0.0, p_front0[1]), (p_front1[0], 0.0, p_front1[1]), (p_back1[0], 0.0, p_back1[1]), (p_back0[0], 0.0, p_back0[1]),
               (p_front0[0], front, p_front0[1]), (p_front1[0], front, p_front1[1]), (p_back1[0], back, p_back1[1]), (p_back0[0], back, p_back0[1])]
        m.solid(seat, pts, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])

    for s in (-1, 1):
        stand("seat_blue", (-inner_x, s * inner_z), (inner_x, s * inner_z), (-inner_x, s * (inner_z + depth)), (inner_x, s * (inner_z + depth)))
        stand("seat_blue", (s * inner_x, -inner_z), (s * inner_x, inner_z), (s * (inner_x + depth), -inner_z), (s * (inner_x + depth), inner_z))
        for sz in (-1, 1):
            # Corner: a raked triangle from the pitch corner up to the stands either side, closed behind.
            cx, cz = s * inner_x, sz * inner_z
            a, b = (s * (inner_x + depth), sz * inner_z), (s * inner_x, sz * (inner_z + depth))
            m.solid("seat_white", [(cx, 0.0, cz), (a[0], 0.0, a[1]), (b[0], 0.0, b[1]), (cx, front, cz), (a[0], back, a[1]), (b[0], back, b[1])],
                    [(0, 1, 2), (3, 4, 5), (0, 1, 4, 3), (1, 2, 5, 4), (2, 0, 3, 5)])
            m.solid("concrete", [(s * inner_x, 0.0, sz * (inner_z + depth)), (s * (inner_x + depth), 0.0, sz * inner_z),
                                 (s * (inner_x + depth), 0.0, sz * (inner_z + depth)),
                                 (s * inner_x, back, sz * (inner_z + depth)), (s * (inner_x + depth), back, sz * inner_z),
                                 (s * (inner_x + depth), back, sz * (inner_z + depth))],
                    [(0, 1, 2), (3, 4, 5), (0, 1, 4, 3), (1, 2, 5, 4), (2, 0, 3, 5)])
    # Outer facade and concourse wall.
    ox, oz = inner_x + depth, inner_z + depth
    for s in (-1, 1):
        za, zb = sorted((s * (oz - 1.0), s * oz))
        m.box("concrete_light", -ox, ox, 0.0, back + 2.0, za, zb)
        xa, xb = sorted((s * (ox - 1.0), s * ox))
        m.box("concrete_light", xa, xb, 0.0, back + 2.0, -oz, oz)
        za, zb = sorted((s * (oz - 0.02), s * (oz + 0.08)))
        for i in range(24):
            x = -ox + 4.0 + i * (2 * ox - 8.0) / 23
            m.box("opening", x - 1.4, x + 1.4, 0.0, 3.2, za, zb)  # gates into the concourse
    # Roof: a ring cantilevered over the stands, held by raking masts at the back.
    ry0, ry1 = 30.0, 31.2
    over = 10.0
    for s in (-1, 1):
        za, zb = sorted((s * (inner_z - over), s * (oz + 1.0)))
        m.box("aluminium", -ox - 1.0, ox + 1.0, ry0, ry1, za, zb)
        xa, xb = sorted((s * (inner_x - over), s * (ox + 1.0)))
        m.box("aluminium", xa, xb, ry0, ry1, -(inner_z - over), inner_z - over)
        for i in range(9):
            x = -ox + i * ox / 4
            m.beam("steel", (x, back + 2.0, s * (oz + 0.5)), (x, ry0 + 6.0, s * (oz + 0.5)), 0.8)
            m.beam("iron", (x, ry0 + 6.0, s * (oz + 0.5)), (x, ry1, s * (inner_z - over + 2.0)), 0.25)
    # Floodlight masts at the corners.
    for sx in (-1, 1):
        for sz in (-1, 1):
            x, z = sx * (ox - 2.0), sz * (oz - 2.0)
            m.tube("steel", (x, 0.0, z), (x, 44.0, z), 0.8, 0.5, 8)
            m.box("paint_grey", x - 3.0, x + 3.0, 42.0, 46.0, z - 0.4, z + 0.4)
            m.box("lantern_glass", x - 2.8, x + 2.8, 42.2, 45.8, z - sz * 0.45 - 0.02, z - sz * 0.45 + 0.02)


@landmark("headland-lighthouse", "Lighthouse on a headland",
          "A white masonry lighthouse with red bands on a rocky headland: a 30 m tower with its gallery and lantern, "
          "and the keeper's cottage beside it.",
          storeys=8, jobs=2, visitors=80, basement_levels=0, depth_m=2.0, icon="landmark")
def headland_lighthouse(m):
    # The headland: stacked rough rock.
    m.taper("rock", 44.0, 32.0, 0.0, 6.0, -18.0, 18.0, -13.0, 13.0)
    m.taper("rock", 32.0, 24.0, 6.0, 10.0, -13.0, 13.0, -10.0, 10.0)
    for i, (x, z, r, h) in enumerate(((-20.0, 8.0, 5.0, 4.0), (19.0, -10.0, 5.5, 5.0), (-14.0, -16.0, 4.0, 3.0), (16.0, 14.0, 4.5, 3.5), (2.0, 18.0, 4.0, 2.5))):
        boulder(m, "rock", x, z, r, h, seed=i)
    ground_plate(m, "grass", -12.0, 12.0, -9.0, 9.0, y=10.0, thick=0.08)
    base = 10.0
    tx, tz = 4.0, -1.0
    m.frustum("whitewash", tx, tz, 3.6, 2.6, base, base + 30.0, seg=14)
    for y0 in (base + 8.0, base + 18.0):
        r0 = 3.6 - (y0 - base) / 30.0
        m.frustum("red_paint", tx, tz, r0 + 0.04, r0 - 0.16 + 0.04, y0, y0 + 5.0, seg=14)
    for y in (base + 5.0, base + 14.0, base + 24.0):
        m.box("window", tx - 0.4, tx + 0.4, y, y + 1.4, tz + 3.0, tz + 3.35)
    m.frustum("iron", tx, tz, 3.4, 3.4, base + 30.0, base + 30.6, seg=14)
    for i in range(14):
        a = 2 * math.pi * (i + 0.5) / 14
        m.tube("iron", (tx + 3.3 * math.cos(a), base + 30.6, tz + 3.3 * math.sin(a)), (tx + 3.3 * math.cos(a), base + 31.6, tz + 3.3 * math.sin(a)), 0.05, 0.05, 4)
    m.frustum("iron", tx, tz, 3.35, 3.35, base + 31.55, base + 31.7, seg=14)
    m.frustum("lantern_glass", tx, tz, 1.8, 1.8, base + 30.6, base + 34.0, seg=10)
    m.frustum("iron", tx, tz, 2.0, 0.3, base + 34.0, base + 36.0, seg=10)
    m.tube("iron", (tx, base + 36.0, tz), (tx, base + 37.5, tz), 0.08, 0.05, 6)
    # Keeper's cottage.
    m.box("whitewash", -9.0, -1.0, base, base + 4.5, -6.0, 2.0)
    m.gable_roof("terracotta", -9.4, -0.6, -6.4, 2.4, base + 4.5, 2.6, along="x")
    m.box("door", -4.6, -3.4, base, base + 2.2, 1.98, 2.06)
    for x in (-7.5, -1.8):
        m.box("window", x - 0.5, x + 0.5, base + 1.4, base + 2.6, 1.98, 2.06)
    m.cbox("whitewash", -7.5, -5.0, 0.8, 0.8, base + 5.0, base + 7.6)
    # Path down the rock.
    m.solid("gravel", [(-1.5, base, 10.0), (1.5, base, 10.0), (-1.5, 0.0, 24.0), (1.5, 0.0, 24.0), (-1.5, 0.0, 10.0), (1.5, 0.0, 10.0)],
            [(0, 1, 3, 2), (4, 5, 3, 2), (0, 1, 5, 4), (0, 2, 4), (1, 3, 5)])


@landmark("tower-windmill", "Tower windmill",
          "A whitewashed stone tower mill on a low mound with a turning timber cap, four lattice sails with cloth "
          "and a tail pole; the sails turn with the wind.",
          storeys=4, jobs=1, visitors=40, basement_levels=0, depth_m=2.0, icon="wind")
def tower_windmill(m):
    m.frustum("grass", 0.0, 0.0, 12.0, 9.0, 0.0, 1.5, seg=14)
    base, top = 1.5, 14.0
    m.frustum("whitewash", 0.0, 0.0, 4.0, 2.9, base, top, seg=14)
    m.box("door", -0.6, 0.6, base, base + 2.2, 3.85, 4.05)
    for y, a in ((5.0, 0.4), (8.5, 2.3), (11.5, 4.1)):
        r = 4.0 - (y - base) / (top - base) * 1.1
        m.cbox("window", r * math.sin(a), r * math.cos(a), 0.6, 0.6, y, y + 0.9)
    m.frustum("timber_dark", 0.0, 0.0, 3.3, 3.3, top, top + 0.4, seg=14)
    # Cap: a boat-shaped timber roof turned into the wind (+Z), windshaft through its front.
    m.taper("timber", 6.2, 1.2, top + 0.4, top + 3.6, -3.4, 3.4, -2.6, 2.4)
    m.tube("timber_dark", (0.0, top + 1.6, 2.6), (0.0, top + 1.6, 3.6), 0.35, 0.35, 8)
    m.beam("timber_dark", (0.0, top + 0.6, -3.0), (0.0, 1.8, -9.0), 0.35)  # tail pole to turn the cap
    m.cbox("timber_dark", 0.0, -9.0, 1.6, 0.4, 1.5, 2.2)
    # Sails: a child node turning about its own Z axis (the windshaft).
    hub = m.child("rotor", (0.0, top + 1.6, 3.9))
    hub.tube("timber_dark", (0.0, 0.0, -0.3), (0.0, 0.0, 0.5), 0.55, 0.55, 8)
    length, width = 11.0, 2.2
    for k in range(4):
        a = math.pi / 2 * k + math.pi / 4
        ca, sa = math.cos(a), math.sin(a)
        # The stock (whip) along the sail's length.
        hub.beam("timber", (0.0, 0.0, 0.25), (ca * length, sa * length, 0.25), 0.3)
        # Lattice frame and cloth on the trailing side of the stock.
        px, py = -sa, ca  # across the sail
        start = 2.0
        for i in range(6):
            d = start + i * (length - start) / 5
            hub.beam("timber", (ca * d, sa * d, 0.32), (ca * d + px * width, sa * d + py * width, 0.32), 0.1)
        hub.beam("timber", (ca * start + px * width, sa * start + py * width, 0.32), (ca * length + px * width, sa * length + py * width, 0.32), 0.12)
        c0 = (ca * start + px * 0.2, sa * start + py * 0.2)
        c1 = (ca * length + px * 0.2, sa * length + py * 0.2)
        c2 = (ca * length + px * (width - 0.1), sa * length + py * (width - 0.1))
        c3 = (ca * start + px * (width - 0.1), sa * start + py * (width - 0.1))
        hub.solid("sail_cloth", [(c0[0], c0[1], 0.36), (c1[0], c1[1], 0.36), (c2[0], c2[1], 0.36), (c3[0], c3[1], 0.36),
                                 (c0[0], c0[1], 0.4), (c1[0], c1[1], 0.4), (c2[0], c2[1], 0.4), (c3[0], c3[1], 0.4)],
                  [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])


@landmark("war-memorial", "War memorial",
          "A stone memorial obelisk on a stepped plinth with bronze inscription plates and wreaths, in a small "
          "paved enclosure with bollards and chains.",
          storeys=1, jobs=0, visitors=30, basement_levels=0, depth_m=1.5, icon="flower-2")
def war_memorial(m):
    stone = "granite"
    ground_plate(m, "paving", -8.0, 8.0, -8.0, 8.0, thick=0.1)
    for i, half in enumerate((5.0, 4.0, 3.0)):
        m.cbox(stone, 0, 0, 2 * half, 2 * half, 0.1 + i * 0.4, 0.5 + i * 0.4)
    m.cbox(stone, 0, 0, 3.2, 3.2, 1.3, 4.6)
    m.cbox("limestone_dark", 0, 0, 3.6, 3.6, 4.4, 4.8)
    for nx, nz in ((0, 1), (0, -1), (1, 0), (-1, 0)):
        a, b = sorted(((nx or nz) * 1.55, (nx or nz) * 1.66))
        if nx:
            m.box("bronze", a, b, 2.0, 3.8, -1.1, 1.1)
        else:
            m.box("bronze", -1.1, 1.1, 2.0, 3.8, a, b)
    m.taper(stone, 1.9, 1.1, 4.8, 13.0, -0.95, 0.95, -0.55, 0.55)
    m.frustum(stone, 0.0, 0.0, 0.78, 0.0, 13.0, 14.0, seg=4)
    # Wreaths at the front of the plinth.
    for x in (-0.9, 0.9):
        disc(m, "leaf_dark", (x, 1.2, 1.7), (0, 0, 1), 0.45, 0.12, seg=10)
        disc(m, "red_paint", (x, 1.2, 1.81), (0, 0, 1), 0.18, 0.04, seg=8)
    # Bollards and chains round the enclosure.
    for sx in (-1, 1):
        for sz in (-1, 1):
            m.frustum("iron", sx * 6.5, sz * 6.5, 0.18, 0.14, 0.1, 1.0, seg=8)
            m.ellipsoid("iron", sx * 6.5, 1.05, sz * 6.5, 0.2, 0.15, 0.2, seg=8, rings=4)
    for (a, b) in (((-6.5, -6.5), (6.5, -6.5)), ((-6.5, 6.5), (-1.5, 6.5)), ((1.5, 6.5), (6.5, 6.5)), ((-6.5, -6.5), (-6.5, 6.5)), ((6.5, -6.5), (6.5, 6.5))):
        m.beam("iron", (a[0], 0.8, a[1]), (b[0], 0.8, b[1]), 0.05)
    for x in (-1.5, 1.5):
        m.frustum("iron", x, 6.5, 0.18, 0.14, 0.1, 1.0, seg=8)


# =============================================================================
# Writing
# =============================================================================

def centre(m):
    """Moves the model across the ground so the middle of its bounds is on the origin (children move with it)."""
    lo, hi = m.bounds()
    dx, dz = round((lo[0] + hi[0]) / 2, 4), round((lo[2] + hi[2]) / 2, 4)
    if dx == 0 and dz == 0:
        return
    for pos, _, _ in m.parts.values():
        pos[:] = [(round(x - dx, 4), y, round(z - dz, 4)) for x, y, z in pos]
    m.children[:] = [(name, (o[0] - dx, o[1], o[2] - dz), c) for name, o, c in m.children]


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
category = "buildings"
# Sports venues and their events as public services (docs/design/SERVICES.md); written by hand, not by this script.
services = ["services/sports.lua"]
"""


def build(a):
    m = Mesh()
    a["build"](m)
    centre(m)
    return m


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
        m = build(a)
        lo, hi = m.bounds()
        folder = os.path.join(assets_dir, a["id"])
        os.makedirs(folder, exist_ok=True)
        write_glb(m, os.path.join(folder, "model.glb"), a["id"])
        with open(os.path.join(folder, "asset.toml"), "w", encoding="utf-8", newline="\n") as f:
            f.write(asset_toml(a, lo, hi, SCRIPT))
        if listing:
            print(f"{a['id']:22} {hi[0]-lo[0]:7.2f} x {hi[2]-lo[2]:7.2f} x {hi[1]-max(0, lo[1]):6.2f} m  {m.triangles():6d} tris")
    write_metas(out)
    print(f"{len(PACK['assets'])} landmarks written to {os.path.relpath(out, REPO)}")


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--root", default=os.path.join(REPO, "Assets", "StreamingAssets", "Packages"),
                    help="folder the package folder is written into")
    ap.add_argument("--list", action="store_true", help="print each model's size and triangles")
    args = ap.parse_args()
    write_pack(os.path.join(args.root, PACK_ID), args.list)


if __name__ == "__main__":
    main()
