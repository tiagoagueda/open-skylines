#!/usr/bin/env python3
"""Generates the base game's pack of European railway infrastructure.

    python3 Tools/assets/europe_railways.py [--root FOLDER] [--list]

core.europe-railways: what a railway needs between its stations: a train
depot, a goods shed with its loading platform, freight sidings, a level
crossing with half barriers, colour-light signals (a post signal, a dwarf
shunting signal and a two-track signal gantry), a buffer stop, a footbridge
over two tracks and a signal box. Stations and platforms are in
core.europe-transit, catenary masts in core.europe-catenary. Original,
generic designs at true size, on standard gauge (1435 mm), for the rail
vehicles of core.europe-vehicles (wagons 14 to 20 m, cars up to 26 m).

Conventions
-----------
- Track runs along X; trains run towards +X. Signals and buffer stops face
  -X, towards the train coming up to them. Track centres 4.5 m apart (as
  core.europe-catenary's two-track portal); rail head 0.5 m above the
  ground (ballast and sleepers drawn).
- Clearances: 6.5 m from the rail head to the underside of anything over an
  electrified track (the footbridge, the gantry's walkway).
- The level crossing's road runs along Z across two tracks; its half
  barriers close the right-hand lane of each approach (traffic on the right:
  in the generator's glTF coordinates, the right of a vehicle heading +Z is
  -X).

Moving parts (node names, see Tools/assets/infra.py; both declared in
[animation] parts, so the game can find them; a placed level crossing draws
them at rest):

    level-crossing  crossing-post  each approach's post (lights, St Andrew's cross, barrier machine),
                                   a node at the post's foot; it does not move, but the game's level
                                   crossings draw it on their own roads (LevelCrossingPresenter)
                    barrier        two half barriers, nested in their posts and hinged at the machine
                                   (the arm along X): closed lying across the lane, open with the tip
                                   raised about 85 deg; the game's level crossings lower them while a
                                   train is near, and stretch the arm to the road's width

Writes Assets/StreamingAssets/Packages/core.europe-railways/ the same way as
the other generators: true 1:1 metric scale, sizes measured from the model,
the same bytes on every run. Original work, MIT like the rest of the repository.
"""

import math
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import lowpoly  # noqa: E402
from infra import Pack, main, track, truss, windows_band  # noqa: E402

lowpoly.MATERIALS.update({
    "lens_red": (0.95, 0.10, 0.08, 0.2, 0.2),
    "lens_amber": (0.98, 0.62, 0.05, 0.2, 0.2),
    "lens_green": (0.10, 0.85, 0.35, 0.2, 0.2),
    "lens_white": (0.97, 0.96, 0.90, 0.2, 0.2),
    "signal_black": (0.05, 0.05, 0.06, 0.3, 0.5),
    "marking_yellow": (0.92, 0.76, 0.10, 0.0, 0.7),
    "cladding_green": (0.25, 0.40, 0.33, 0.4, 0.5),
    "rubber_panel": (0.16, 0.16, 0.17, 0.0, 0.9),
})

RAILWAYS = Pack(
    "core.europe-railways",
    "European railway infrastructure",
    "A train depot, a goods shed, freight sidings, a level crossing with half barriers, colour-light signals and a signal gantry, a buffer stop, a footbridge and a signal box, at true size.",
    "Railways: depot, goods shed, sidings, level crossing, signals, buffer stop, footbridge, signal box.",
    "1.0.0", "Tools/assets/europe_railways.py")
asset = RAILWAYS.asset

SPACING = 4.5       # track centres
RAIL = 0.5          # rail head above the ground
CLEAR = 6.5         # rail head to the underside of a structure over electrified track


def plank(m, mat, cx, cy, z, length, width, angle, thick=0.03):
    """A flat board in the XY plane (facing Z), centred at (cx, cy), turned angle degrees."""
    a = math.radians(angle)
    ux, uy = math.cos(a) * length / 2, math.sin(a) * length / 2
    vx, vy = -math.sin(a) * width / 2, math.cos(a) * width / 2
    pts = [(cx - ux - vx, cy - uy - vy), (cx + ux - vx, cy + uy - vy), (cx + ux + vx, cy + uy + vy), (cx - ux + vx, cy - uy + vy)]
    p = [(x, y, z) for x, y in pts] + [(x, y, z + thick) for x, y in pts]
    m.solid(mat, p, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])


def lens(m, mat, x, y, z, r=0.1):
    """A signal lamp facing -X (towards the train), with its hood."""
    m.tube(mat, (x, y, z), (x - 0.03, y, z), r, r, 10)
    m.box("signal_black", x - 0.03 - r * 1.6, x - 0.03, y + r, y + r + 0.03, z - r - 0.03, z + r + 0.03)


def signal_head(m, x, y, z, aspects=("lens_green", "lens_amber", "lens_red")):
    """A colour-light signal head whose lamps face -X (the train), top to bottom as given:
    a white-bordered black backboard at x, the lamp case in front of it."""
    n = len(aspects)
    h = 0.34 * n + 0.2
    m.box("sign_white", x - 0.03, x, y - 0.15, y + h + 0.15, z - 0.55, z + 0.55)
    m.box("signal_black", x - 0.05, x - 0.03, y - 0.1, y + h + 0.1, z - 0.5, z + 0.5)
    m.box("signal_black", x - 0.2, x - 0.05, y, y + h, z - 0.22, z + 0.22)
    for i, mat in enumerate(aspects):
        lens(m, mat, x - 0.2, y + h - 0.27 - i * 0.34, z, 0.1)


def buffer_stop(m, x, zc):
    """A friction buffer stop at x, facing -X: a steel frame on the rails with two buffers and a red lamp."""
    for s in (-1, 1):
        z = zc + s * 0.75
        m.beam("steel", (x + 3.0, RAIL, z), (x, RAIL + 1.1, z), 0.22)
        m.box("steel", x - 0.1, x + 3.0, RAIL, RAIL + 0.2, z - 0.1, z + 0.1)
    m.box("red_paint", x - 0.3, x + 0.1, RAIL + 0.75, RAIL + 1.3, zc - 1.3, zc + 1.3)          # buffer beam
    for s in (-1, 1):
        m.box("sign_white", x - 0.31, x - 0.3, RAIL + 0.8, RAIL + 1.25, zc + s * 0.6 - 0.15, zc + s * 0.6 + 0.15)
        m.tube("steel", (x - 0.3, RAIL + 1.05, zc + s * 0.875), (x - 0.75, RAIL + 1.05, zc + s * 0.875), 0.12, 0.12, 8)
        m.tube("paint_black", (x - 0.75, RAIL + 1.05, zc + s * 0.875), (x - 0.82, RAIL + 1.05, zc + s * 0.875), 0.2, 0.2, 10)
    lens(m, "lens_red", x - 0.31, RAIL + 1.55, zc, 0.1)
    m.box("steel", x - 0.25, x - 0.15, RAIL + 1.3, RAIL + 1.45, zc - 0.1, zc + 0.1)


# ---------------------------------------------------------------- buildings

@asset("train-depot", "Train depot", "A three-road maintenance shed 120 m long for multiple units and locomotives: inspection pits between the rails, roof lights along the ridge and open ends where the trains run in.",
       "transport", jobs=40, depth_m=2.0, icon="warehouse")
def train_depot(m):
    L, roads = 120.0, 3
    D = roads * 5.0 + 2.0
    H = 9.0
    ext = 8.0
    for i in range(roads):
        z = (i - (roads - 1) / 2) * 5.0
        track(m, -L / 2 - ext, L / 2 + ext, z, ballast=False)
        m.box("paint_black", -L / 2 + 4, L / 2 - 4, 0.0, 0.02, z - 0.6, z + 0.6)              # inspection pit
    m.box("concrete_light", -L / 2 - ext, L / 2 + ext, 0.0, 0.3, -D / 2, D / 2)              # floor
    for s in (-1, 1):
        z = s * D / 2
        m.box("cladding_green", -L / 2, L / 2, 0.0, H, min(z, z + s * 0.3), max(z, z + s * 0.3))
        windows_band(m, -L / 2 + 2, L / 2 - 2, 5.5, 7.5, z + s * 0.3, bay=6.0, facing=s)
    for x0 in (-L / 2, L / 2):
        m.box("cladding_green", x0 - 0.3, x0 + 0.3, H - 2.2, H, -D / 2, D / 2)               # end gables over the doors
        for i in range(roads + 1):
            z = -D / 2 + i * D / roads
            m.box("cladding_green", x0 - 0.3, x0 + 0.3, 0.0, H, z - 0.4, z + 0.4)
    m.gable_roof("zinc", -L / 2 - 0.5, L / 2 + 0.5, -D / 2 - 0.5, D / 2 + 0.5, H, 2.5, along="x")
    m.box("glass", -L / 2 + 4, L / 2 - 4, H + 2.5, H + 3.2, -1.2, 1.2)                     # roof lights


@asset("goods-shed", "Goods shed", "A 40 m goods shed with a loading platform at wagon-floor height on the track side, a canopy over it and roller doors on the road side, with its siding.",
       "transport", jobs=15, depth_m=1.5, icon="warehouse")
def goods_shed(m):
    L, D, H = 40.0, 14.0, 7.0
    plat = 1.1                                     # wagon floor height above the rail head
    m.box("brick_red", -L / 2, L / 2, 0.0, H, -D / 2, D / 2)
    m.gable_roof("slate", -L / 2 - 0.4, L / 2 + 0.4, -D / 2 - 0.4, D / 2 + 0.4, H, 2.6, along="x")
    m.box("concrete", -L / 2, L / 2, 0.0, RAIL + plat, D / 2, D / 2 + 4.0)                   # loading platform
    m.box("marking_yellow", -L / 2, L / 2, RAIL + plat, RAIL + plat + 0.01, D / 2 + 3.5, D / 2 + 3.6)
    m.box("timber_dark", -L / 2 - 0.4, L / 2 + 0.4, H - 1.0, H - 0.7, D / 2, D / 2 + 4.5)    # canopy
    for x in range(-18, 19, 6):
        m.box("timber_dark", x - 0.12, x + 0.12, RAIL + plat, H - 1.0, D / 2 + 3.8, D / 2 + 4.0)
        m.beam("timber_dark", (x, H - 2.5, D / 2), (x, H - 1.0, D / 2 + 3.0), 0.15)
    for x in (-12.0, 0.0, 12.0):
        m.box("door", x - 2.0, x + 2.0, RAIL + plat, RAIL + plat + 3.0, D / 2, D / 2 + 0.05)    # track-side doors
        m.box("shutter_green", x - 2.0, x + 2.0, 0.0, 3.8, -D / 2 - 0.05, -D / 2)              # road-side roller doors
    track(m, -L / 2 - 10.0, L / 2 + 10.0, D / 2 + 4.0 + 1.75)


@asset("signal-box", "Signal box", "A two-storey brick signal box beside the line: the operating floor upstairs, glazed on three sides for a view of the tracks, with its outside stair.",
       "transport", storeys=2, jobs=3, depth_m=1.5, icon="train-front", props_menu=True)
def signal_box(m):
    L, D = 8.0, 5.0
    m.box("brick_red", -L / 2, L / 2, 0.0, 3.4, -D / 2, D / 2)
    m.box("timber_dark", -L / 2 - 0.1, L / 2 + 0.1, 3.4, 3.7, -D / 2 - 0.1, D / 2 + 0.1)
    m.box("render_cream", -L / 2, L / 2, 3.7, 6.6, -D / 2, D / 2)
    windows_band(m, -L / 2 + 0.3, L / 2 - 0.3, 4.4, 6.3, D / 2, bay=1.3)                    # track side
    for sx in (-1, 1):
        x = sx * L / 2
        m.box("glass", min(x, x + sx * 0.04), max(x, x + sx * 0.04), 4.4, 6.3, -D / 2 + 0.3, D / 2 - 0.3)
    m.gable_roof("slate", -L / 2 - 0.5, L / 2 + 0.5, -D / 2 - 0.5, D / 2 + 0.5, 6.6, 1.9, along="x", hip=1.0)
    m.box("window", -2.5, -1.5, 1.4, 2.6, D / 2, D / 2 + 0.05)
    m.box("window", 1.5, 2.5, 1.4, 2.6, D / 2, D / 2 + 0.05)
    # Outside stair up the back, to a landing and the door.
    steps = 16
    for i in range(steps):
        x0 = -L / 2 + 0.5 + i * 0.28
        m.box("timber_dark", x0, x0 + 0.3, 3.7 * (i + 1) / steps - 0.05, 3.7 * (i + 1) / steps, -D / 2 - 1.1, -D / 2)
    m.box("timber_dark", L / 2 - 3.0, L / 2 - 0.5, 3.65, 3.75, -D / 2 - 1.1, -D / 2)
    m.box("door", L / 2 - 2.2, L / 2 - 1.2, 3.75, 5.85, -D / 2 - 0.05, -D / 2)
    m.beam("timber_dark", (-L / 2 + 0.5, 1.0, -D / 2 - 1.1), (L / 2 - 0.5, 4.7, -D / 2 - 1.1), 0.06)


# ---------------------------------------------------------------- track pieces

@asset("freight-sidings", "Freight sidings", "Four sidings 120 m long, 4.75 m apart, for sorting and holding goods wagons, each ending at a buffer stop, with a floodlight mast to work them at night.",
       "prop", depth_m=0.8, icon="train-front")
def freight_sidings(m):
    L, n, sp = 120.0, 4, 4.75
    for i in range(n):
        z = (i - (n - 1) / 2) * sp
        track(m, -L / 2, L / 2, z)
        buffer_stop(m, L / 2 - 3.2, z)
    # Floodlight mast between the second and third roads.
    x, z = 0.0, 0.0
    m.box("concrete", x - 0.8, x + 0.8, 0.0, 0.4, z - 0.8, z + 0.8)
    m.frustum("paint_grey", x, z, 0.35, 0.2, 0.4, 24.0, seg=8)
    m.box("paint_grey", x - 1.6, x + 1.6, 24.0, 24.3, z - 0.6, z + 0.6)
    for dx in (-1.2, -0.4, 0.4, 1.2):
        m.box("paint_black", x + dx - 0.3, x + dx + 0.3, 24.3, 24.8, z - 0.5, z + 0.1)
        m.box("lens_white", x + dx - 0.25, x + dx + 0.25, 24.35, 24.75, z + 0.1, z + 0.12)


@asset("buffer-stop", "Buffer stop", "The end of a track: 10 m of rails ending at a friction buffer stop with its red-and-white beam, two buffers and a red lamp.",
       "prop", depth_m=0.8, icon="octagon")
def buffer_stop_asset(m):
    track(m, -5.0, 5.0, 0.0)
    buffer_stop(m, 1.5, 0.0)


@asset("level-crossing", "Level crossing", "A road crossing two tracks on rubber panels, with automatic half barriers that close the right-hand lane of each approach, red flashing lights and the St Andrew's cross on each side.",
       "prop", depth_m=1.0, icon="triangle-alert",
       motion={"crossing-post": "the two posts with lights and cross, each a node at its foot (does not move)",
               "barrier": "two half barriers, each nested in its post, hinged at the machine: closed across the lane, open with the tip raised ~85 deg"},
       parts=["crossing-post:use", "barrier:use"])
def level_crossing(m):
    RW = 7.0                         # road width
    LT = 12.0                        # track shown either side of the road
    for s in (-1, 1):
        track(m, -RW / 2 - LT, RW / 2 + LT, s * SPACING / 2)
    zr = SPACING / 2 + 2.6
    m.box("asphalt", -RW / 2, RW / 2, 0.0, RAIL - 0.02, -zr - 8.0, -zr)                       # road approaches
    m.box("asphalt", -RW / 2, RW / 2, 0.0, RAIL - 0.02, zr, zr + 8.0)
    m.box("rubber_panel", -RW / 2, RW / 2, 0.0, RAIL, -zr, zr)                                # crossing panels
    for s in (-1, 1):
        for rz in (s * SPACING / 2 - 0.75, s * SPACING / 2 + 0.75):
            m.box("steel", -RW / 2, RW / 2, RAIL - 0.17, RAIL, rz - 0.035, rz + 0.035)
    for zz in (-zr - 8.0, zr):
        m.box("sign_white", -0.075, 0.075, RAIL - 0.02, RAIL - 0.01, zz, zz + 8.0)           # road centre line
    for s in (-1, 1):
        m.box("sign_white", -RW / 2 + 0.2, RW / 2 - 0.2, RAIL - 0.02, RAIL - 0.01, s * (zr + 1.0) - 0.25, s * (zr + 1.0) + 0.25)   # stop lines
    # Each approach: a post on the right-hand side with lights, the cross and the half barrier.
    # Approaching from -Z (heading +Z) the right is -X; from +Z (heading -Z) it is +X.
    # Each post is a node of its own (crossing-post, its origin at the post's foot) with its barrier
    # nested in it, so the game's level crossings can draw a post and move its arm on their own roads.
    for side in (-1, 1):
        face = side                                         # the lights face the oncoming traffic, along side * Z
        p = m.child("crossing-post", (side * (RW / 2 + 0.8), 0.0, side * zr))   # side -1: the -Z approach, post at -X
        p.box("concrete", -0.5, 0.5, 0.0, 0.3, -0.5, 0.5)
        p.frustum("sign_white", 0.0, 0.0, 0.08, 0.08, 0.3, 3.6, seg=8)
        p.box("signal_black", -0.25, 0.25, 0.9, 1.4, -0.2, 0.2)                                # barrier machine
        for dx in (-0.35, 0.35):                            # two red lights side by side
            p.tube("signal_black", (dx, 2.6, 0.0), (dx, 2.6, face * 0.12), 0.18, 0.18, 10)
            p.tube("lens_red", (dx, 2.6, face * 0.12), (dx, 2.6, face * 0.14), 0.13, 0.13, 10)
        cz = face * 0.1
        for ang in (30, -30):                               # St Andrew's cross
            plank(p, "sign_white", 0.0, 3.25, cz if face > 0 else cz - 0.03, 1.2, 0.18, ang)
            plank(p, "sign_red", 0.0, 3.25, (cz + 0.01) if face > 0 else cz - 0.04, 1.1, 0.08, ang)
        # The arm, hinged at the machine on the traffic side, lying across the right-hand lane towards the centre line.
        b = p.child("barrier", (0.0, 1.15, face * 0.3))
        inward = -side                                       # towards x = 0
        reach = RW / 2 + 0.8 - 0.15
        x0, x1 = sorted((0.0, inward * reach))
        b.box("sign_white", x0, x1, -0.06, 0.06, -0.05, 0.05)
        for k in range(5):                                   # red stripes
            a0 = inward * (0.4 + k * 0.8)
            a1 = inward * (0.8 + k * 0.8)
            b.box("sign_red", min(a0, a1), max(a0, a1), -0.065, 0.065, -0.055, 0.055)
        b.box("signal_black", min(0.0, -inward * 0.5), max(0.0, -inward * 0.5), -0.1, 0.1, -0.08, 0.08)   # counterweight
        b.tube("lens_red", (inward * (reach - 0.3), 0.06, 0.0), (inward * (reach - 0.3), 0.14, 0.0), 0.05, 0.05, 8)


# ---------------------------------------------------------------- signals

@asset("rail-signal", "Rail signal", "A three-aspect colour-light main signal on its post, green, yellow and red, with the backboard, a ladder and a number plate, facing the trains that come up to it.",
       "prop", depth_m=1.2, icon="circle-dot")
def rail_signal(m):
    m.box("concrete", -0.5, 0.5, 0.0, 0.3, -0.5, 0.5)
    m.frustum("paint_grey", 0.0, 0.0, 0.1, 0.09, 0.3, 5.0, seg=8)
    signal_head(m, -0.1, 4.0, 0.0)
    m.box("sign_white", -0.14, -0.12, 3.2, 3.6, -0.2, 0.2)                                    # number plate
    m.box("paint_black", -0.15, -0.14, 3.3, 3.5, -0.12, 0.12)
    for s in (-1, 1):                                                                          # ladder
        m.box("paint_grey", 0.15, 0.2, 0.3, 4.0, s * 0.2 - 0.02, s * 0.2 + 0.02)
    for i in range(12):
        y = 0.5 + i * 0.3
        m.box("paint_grey", 0.15, 0.2, y, y + 0.03, -0.2, 0.2)
    m.box("paint_grey", -0.1, 0.6, 3.85, 3.9, -0.6, 0.6)                                      # work platform


@asset("shunting-signal", "Shunting signal", "A dwarf ground signal beside the track for shunting moves: white and red lamps in a low black case.",
       "prop", depth_m=0.5, icon="circle-dot")
def shunting_signal(m):
    m.box("concrete", -0.3, 0.3, 0.0, 0.15, -0.3, 0.3)
    m.box("signal_black", -0.2, 0.2, 0.15, 0.85, -0.22, 0.22)
    for z, y, mat in ((-0.1, 0.65, "lens_white"), (0.1, 0.65, "lens_white"), (0.0, 0.4, "lens_red")):
        lens(m, mat, -0.21, y, z, 0.06)


@asset("signal-gantry", "Signal gantry", "A steel gantry over two tracks carrying a colour-light signal over each, with a walkway, clear of the overhead wires.",
       "prop", depth_m=2.0, icon="circle-dot")
def signal_gantry(m):
    half = SPACING / 2 + 3.0
    top = RAIL + CLEAR + 1.0
    for s in (-1, 1):
        z = s * half
        m.box("concrete", -0.8, 0.8, 0.0, 0.5, z - 0.8, z + 0.8)
        m.box("paint_grey", -0.25, 0.25, 0.5, top + 1.2, z - 0.25, z + 0.25)
    truss(m, "paint_grey", (0.0, top, -half), (0.0, top, half), 1.2, 1.0, 6, chord=0.14, web=0.07)
    m.box("paint_grey", -1.2, -0.5, top - 0.05, top + 0.02, -half, half)                    # walkway
    for s in (-1, 1):
        signal_head(m, -0.6, top - 1.7, s * SPACING / 2)
        m.box("paint_grey", -0.55, -0.45, top - 0.5, top, s * SPACING / 2 - 0.05, s * SPACING / 2 + 0.05)


# ---------------------------------------------------------------- crossing over

@asset("footbridge", "Footbridge", "A steel footbridge over two electrified tracks, its deck 7 m up behind lattice sides, with a stair at each end.",
       "prop", depth_m=1.5, icon="footprints")
def footbridge(m):
    span = SPACING + 8.0                 # over both tracks and their cesses
    deck = RAIL + CLEAR                  # underside of the deck
    W = 2.4
    m.box("paint_grey", -W / 2, W / 2, deck, deck + 0.3, -span / 2, span / 2)
    truss(m, "blue_paint", (0.0, deck + 0.3, -span / 2), (0.0, deck + 0.3, span / 2), 1.3, W, 6, chord=0.16, web=0.08)
    m.box("zinc", -W / 2 - 0.2, W / 2 + 0.2, deck + 2.4, deck + 2.5, -span / 2, span / 2)   # roof
    for s in (-1, 1):
        zl = s * (span / 2 + 1.2)
        top = deck + 0.3
        m.box("paint_grey", -W / 2, W / 2, top - 0.3, top, zl - 1.2, zl + 1.2)                 # landing
        for sx in (-1, 1):
            m.box("blue_paint", sx * (W / 2 - 0.1) - 0.1, sx * (W / 2 - 0.1) + 0.1, 0.0, top, zl - 0.1, zl + 0.1)
        # Two flights along -X down to the ground, with a half landing.
        mid = top / 2
        for (y0, y1, x0, x1) in ((top, mid, -W / 2, -W / 2 - 6.5), (mid, 0.0, -W / 2 - 8.0, -W / 2 - 14.5)):
            p = [(x0, y0 - 0.3, zl - 1.1), (x1, max(y1 - 0.3, 0.0), zl - 1.1), (x1, max(y1 - 0.3, 0.0), zl + 1.1), (x0, y0 - 0.3, zl + 1.1)]
            m.solid("concrete", p + [(x, y + 0.3, z) for x, y, z in p], [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])
            for side in (-1, 1):
                m.beam("blue_paint", (x0, y0 + 1.0, zl + side * 1.1), (x1, y1 + 1.0, zl + side * 1.1), 0.06)
        m.box("paint_grey", -W / 2 - 8.0, -W / 2 - 6.5, mid - 0.3, mid, zl - 1.1, zl + 1.1)   # half landing
        for x in (-W / 2 - 7.25,):
            m.box("blue_paint", x - 0.1, x + 0.1, 0.0, mid - 0.3, zl - 0.1, zl + 0.1)


if __name__ == "__main__":
    main([RAILWAYS], __doc__)
