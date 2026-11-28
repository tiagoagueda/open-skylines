#!/usr/bin/env python3
"""Generates the base game's pack of European transit stops and stations.

    python3 Tools/assets/europe_transit.py [--list]

core.europe-transit: where people wait for and reach public transport, in
the plain, modern style of European networks: a tram stop platform, a metro
entrance, a small rail station, a rail platform and its canopy, a bus
interchange, a taxi rank and a bike-share dock. No operator's branding:
totems and pictograms are original, generic designs.

Orientation, for every model: the front (+Z) is the side the vehicles stop
on, the kerb or the track; passengers wait behind it, on the -Z side, facing
+Z. A metro entrance opens towards +Z and its stairs go down towards -Z. A
rail station's canopy is on its +Z side, over the platform.

Platforms stand at the usual heights: 0.30 m for low-floor trams, 0.55 m for
trains (the European standard 550 mm). Writes
Assets/StreamingAssets/Packages/core.europe-transit/ the same way as the
other generators: true 1:1 metric scale, sizes measured from the model, the
same bytes on every run. Original work, MIT like the rest of the repository.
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
from europe_city import asset_toml, recentre  # noqa: E402
from europe_signs import Face, bar, rect, ngon, shift  # noqa: E402

# Colours only this pack uses; written into a model only when it uses them.
lowpoly.MATERIALS.update({
    "tactile_yellow": (0.93, 0.78, 0.12, 0.0, 0.8),
    "screen": (0.04, 0.07, 0.14, 0.3, 0.2),
    "screen_text": (0.98, 0.70, 0.15, 0.0, 0.4),
    "share_teal": (0.05, 0.55, 0.55, 0.3, 0.45),
    "stair_stone": (0.60, 0.59, 0.56, 0.0, 0.9),
})

PACK_ID = "core.europe-transit"
PACK = dict(
    name="European transit stops and stations",
    description="A tram stop, a metro entrance, a small rail station, a rail platform and its canopy, a bus interchange, a taxi rank and a bike-share dock, in the plain modern style of European networks, at true size.",
    comment="Transit stops and stations: tram, metro, rail, bus interchange, taxi and bike share.",
    assets=[])
VERSION = "1.0.0"
SCRIPT = "Tools/assets/europe_transit.py"

TRAM_PLATFORM = 0.30   # low-floor trams
RAIL_PLATFORM = 0.55   # European standard platform height


def asset(id, name, description, type, storeys=1, jobs=0, basement_levels=0, depth_m=0.8,
          icon=None, transport=None, footing=None):
    def wrap(fn):
        PACK["assets"].append(dict(
            id=id, name=name, description=description, type=type, zones=[], storeys=storeys,
            households=0, jobs=jobs, visitors=0, basement_levels=basement_levels, depth_m=depth_m,
            footing=footing, centred=False, icon=icon, transport=transport, build=fn))
        return fn
    return wrap


# ---------------------------------------------------------------- helpers

def place(sub, m, dx=0.0, dy=0.0, dz=0.0, yaw=0.0):
    """Copies every triangle of sub into m, turned yaw degrees about Y (from +Z towards +X) and moved."""
    c, s = math.cos(math.radians(yaw)), math.sin(math.radians(yaw))
    for mat, (pos, nor, idx) in sub.parts.items():
        tpos, tnor, tidx = m._part(mat)
        base = len(tpos)
        for (x, y, z), (nx, ny, nz) in zip(pos, nor):
            tpos.append((round(x * c + z * s + dx, 4), round(y + dy, 4), round(-x * s + z * c + dz, 4)))
            tnor.append((nx * c + nz * s, ny, -nx * s + nz * c))
        tidx.extend(i + base for i in idx)


def panel(m, at, yaw, height, draw, thick=0.02):
    """A flat sign or picture drawn by draw(face) (in the face's x, y), standing at at = (x, y0, z), facing yaw."""
    sub = Mesh()
    draw(Face(sub, height))
    place(sub, m, at[0], at[1], at[2], yaw)


def letter(face, mat, ch, x, y, h, t, layer):
    """Capitals from straight strokes: T, A, X, I, M, H."""
    w = h * 0.62
    l, r, top, bottom = x - w / 2, x + w / 2, y + h / 2, y - h / 2
    strokes = {
        "T": [rect(l, top - t, r, top), rect(x - t / 2, bottom, x + t / 2, top - t)],
        "I": [rect(x - t / 2, bottom, x + t / 2, top)],
        "A": [bar(l + t / 2, bottom, x, top - t * 0.2, t), bar(r - t / 2, bottom, x, top - t * 0.2, t), rect(l + w * 0.22, y - h * 0.12, r - w * 0.22, y - h * 0.12 + t)],
        "X": [bar(l + t / 2, bottom, r - t / 2, top, t), bar(r - t / 2, bottom, l + t / 2, top, t)],
        "M": [rect(l, bottom, l + t, top), rect(r - t, bottom, r, top), bar(l + t / 2, top - t / 2, x, y - h * 0.1, t), bar(r - t / 2, top - t / 2, x, y - h * 0.1, t)],
        "H": [rect(l, bottom, l + t, top), rect(r - t, bottom, r, top), rect(l, y - t / 2, r, y + t / 2)],
    }
    for p in strokes[ch]:
        face.plate(mat, p, layer)


def word(face, mat, text, h, t, layer, x=0.0, y=0.0):
    step = h * 0.62 * 1.3
    x0 = x - step * (len(text) - 1) / 2
    for i, ch in enumerate(text):
        letter(face, mat, ch, x0 + i * step, y, h, t, layer)


def tram_pictogram(face, mat, layer, x=0.0, y=0.0, s=1.0, window="sign_yellow"):
    """A tram from the front: body, windscreen, lights and pantograph."""
    def at(points):
        return [(x + px * s, y + py * s) for px, py in points]
    face.plate(mat, at(rect(-0.1, -0.1, 0.1, 0.06)), layer)
    face.plate(mat, at([(-0.08, 0.06), (0.08, 0.06), (0.06, 0.09), (-0.06, 0.09)]), layer)
    face.plate(window, at(rect(-0.075, -0.01, 0.075, 0.05)), layer + 1)
    for lx in (-0.065, 0.065):
        face.plate(window, at(rect(lx - 0.015, -0.075, lx + 0.015, -0.055)), layer + 1)
    face.plate(mat, at(bar(0.0, 0.09, -0.05, 0.13, 0.012)), layer)
    face.plate(mat, at(bar(-0.05, 0.13, 0.03, 0.16, 0.012)), layer)
    face.plate(mat, at(rect(-0.03, 0.155, 0.08, 0.168)), layer)


def train_pictogram(face, mat, layer, x=0.0, y=0.0, s=1.0):
    """A train from the side, plain."""
    face.plate(mat, shift(rect(-0.2 * s, -0.06 * s, 0.17 * s, 0.07 * s), x, y), layer)
    face.plate(mat, shift([(0.17 * s, -0.06 * s), (0.24 * s, -0.06 * s), (0.17 * s, 0.07 * s)], x, y), layer)
    for wx in (-0.14, -0.04, 0.07):
        face.plate(mat, shift(ngon(0.03 * s, 10), x + wx * s, y - 0.08 * s), layer)


def ramp(m, mat, x0, x1, z0, z1, h, rising_to_x1=True):
    """A wedge from ground to h along X."""
    lo, hi = (x0, x1) if rising_to_x1 else (x1, x0)
    p = [(lo, 0.0, z0), (hi, 0.0, z0), (hi, 0.0, z1), (lo, 0.0, z1), (hi, h, z0), (hi, h, z1)]
    m.solid(mat, p, [(0, 1, 2, 3), (1, 4, 5, 2), (0, 4, 1), (3, 2, 5), (0, 3, 5, 4)])


def shelter(m, cx, z_back, width, depth, floor, height=2.4):
    """A glass shelter: posts, a glass back and ends, a flat roof, a bench."""
    zf = z_back + depth
    for x in (cx - width / 2 + 0.06, cx + width / 2 - 0.06):
        for z in (z_back + 0.06, zf - 0.15):
            m.box("aluminium", x - 0.05, x + 0.05, floor, floor + height, z - 0.05, z + 0.05)
    m.box("glass", cx - width / 2 + 0.1, cx + width / 2 - 0.1, floor + 0.1, floor + height - 0.1, z_back + 0.02, z_back + 0.06)
    for x in (cx - width / 2 + 0.03, cx + width / 2 - 0.07):
        m.box("glass", x, x + 0.04, floor + 0.1, floor + height - 0.1, z_back + 0.1, zf - 0.5)
    m.box("aluminium", cx - width / 2 - 0.1, cx + width / 2 + 0.1, floor + height, floor + height + 0.12, z_back - 0.05, zf + 0.1)
    m.box("timber", cx - width * 0.3, cx + width * 0.3, floor + 0.45, floor + 0.5, z_back + 0.1, z_back + 0.45)
    for x in (cx - width * 0.25, cx + width * 0.25):
        m.box("steel", x - 0.03, x + 0.03, floor, floor + 0.45, z_back + 0.2, z_back + 0.3)


def departure_board(m, cx, y, z, width=1.2, lines=3):
    """A hanging departure screen facing +Z, amber lines on dark blue."""
    m.box("steel", cx - width / 2 - 0.04, cx + width / 2 + 0.04, y - 0.05, y + 0.42, z - 0.08, z)
    m.box("screen", cx - width / 2, cx + width / 2, y, y + 0.37, z, z + 0.01)
    for i in range(lines):
        ly = y + 0.06 + i * 0.1
        m.box("screen_text", cx - width / 2 + 0.06, cx + width * (0.15 if i % 2 else 0.3), ly, ly + 0.04, z + 0.01, z + 0.015)


def lamp(m, x, z, floor, height=4.5):
    m.frustum("steel", x, z, 0.06, 0.045, floor, floor + height, seg=8)
    m.box("steel", x - 0.25, x + 0.25, floor + height - 0.06, floor + height, z - 0.12, z + 0.12)
    m.box("glass", x - 0.22, x + 0.22, floor + height - 0.1, floor + height - 0.06, z - 0.1, z + 0.1)


def bench(m, x, z, floor, length=1.8):
    m.box("timber", x - length / 2, x + length / 2, floor + 0.42, floor + 0.47, z - 0.22, z + 0.22)
    m.box("timber", x - length / 2, x + length / 2, floor + 0.5, floor + 0.85, z - 0.24, z - 0.2)
    for dx in (-length / 2 + 0.15, length / 2 - 0.15):
        m.box("steel", x + dx - 0.03, x + dx + 0.03, floor, floor + 0.42, z - 0.2, z + 0.2)


def bus_flag(m, x, z):
    """A stop flag on a pole, as in core.europe-starter's bus stop."""
    m.frustum("aluminium", x, z, 0.04, 0.04, 0.0, 3.0, seg=8)
    m.box("yellow_paint", x - 0.03, x + 0.03, 2.4, 3.0, z + 0.04, z + 0.54)
    m.box("paint_white", x - 0.04, x + 0.04, 2.5, 2.9, z + 0.1, z + 0.48)


def bicycle(m, x, z, yaw=0.0):
    """A docked bicycle, its length along the model's Z after yaw 0 (wheels in the Y-Z plane)."""
    sub = Mesh()
    f = Face(sub, 0.36)   # wheel centres 0.36 m up
    for wx in (-0.52, 0.52):
        f.ring("tyre", 0.34, 0.31, 6, seg=20, cx=wx, cy=0.0)
    w = 0.035
    for a, b in (((-0.52, 0.0), (-0.12, 0.3)), ((-0.12, 0.3), (0.38, 0.3)), ((0.38, 0.3), (0.52, 0.0)),
                 ((-0.12, 0.3), (-0.02, 0.0)), ((-0.02, 0.0), (-0.52, 0.0)), ((-0.02, 0.0), (0.38, 0.3)),
                 ((0.38, 0.3), (0.33, 0.55)), ((0.22, 0.55), (0.45, 0.55)), ((-0.18, 0.42), (-0.04, 0.42))):
        f.plate("share_teal", bar(a[0], a[1], b[0], b[1], w), 6)
    f.plate("share_teal", rect(0.32, 0.05, 0.62, 0.2), 8)   # front basket
    # The face lies in X-Y; turn it so the bike runs along Z.
    place(sub, m, x - 0.012, 0.0, z, 90.0 + yaw)


def recentre_all(m):
    recentre(m)


# ---------------------------------------------------------------- tram

@asset("tram-stop", "Tram stop", "A low platform for low-floor trams, 30 m long with ramps at both ends, a glass shelter, a ticket machine, a departure screen and the stop's totem.",
       "prop", depth_m=0.6, icon="tram-front", transport=dict(stop_bays=1))
def tram_stop(m):
    L, W, H = 30.0, 3.0, TRAM_PLATFORM
    level = L / 2 - 3.0
    z0, z1 = -W / 2, W / 2
    m.box("paving", -level, level, 0.0, H, z0, z1 - 0.3)
    m.box("concrete_light", -level, level, 0.0, H, z1 - 0.3, z1)            # the kerb on the track side
    m.box("tactile_yellow", -level, level, H, H + 0.01, z1 - 0.9, z1 - 0.5)
    ramp(m, "paving", -L / 2, -level, z0, z1, H, rising_to_x1=True)
    ramp(m, "paving", level, L / 2, z0, z1, H, rising_to_x1=False)
    shelter(m, 2.0, z0 + 0.1, 6.0, 1.6, H)
    departure_board(m, 2.0, H + 2.0, z0 + 1.75, width=1.4)
    # Ticket machine.
    m.box("paint_grey", -4.3, -3.7, H, H + 1.7, z0 + 0.2, z0 + 0.65)
    m.box("screen", -4.2, -3.8, H + 1.15, H + 1.45, z0 + 0.65, z0 + 0.66)
    m.box("steel", -4.2, -3.8, H + 0.8, H + 0.95, z0 + 0.65, z0 + 0.7)
    # The stop's totem: a yellow disc with a green H and a tram, on a post at the far end.
    tx, tz = 9.0, z0 + 0.4
    m.frustum("steel", tx, tz, 0.05, 0.05, H, H + 3.0, seg=8)

    def totem(f):
        f.plate("sign_green", ngon(0.26, 28), 1)
        f.plate("sign_yellow", ngon(0.22, 28), 2)
        letter(f, "sign_green", "H", 0.0, 0.115, 0.12, 0.03, 3)
        tram_pictogram(f, "sign_green", 3, 0.0, -0.1, 0.6)
    panel(m, (tx, 0.0, tz + 0.06), 0.0, H + 2.75, totem)
    bench(m, -8.0, z0 + 0.45, H)
    m.frustum("green_paint", -6.0, z0 + 0.3, 0.22, 0.24, H, H + 0.8, seg=8)   # litter bin
    recentre_all(m)


# ---------------------------------------------------------------- metro

@asset("metro-entrance", "Metro entrance", "A stair head down to the metro: stone stairs between low walls with glass balustrades, a glass canopy on a steel frame, and a totem with the M on a blue square.",
       "transport", storeys=1, basement_levels=1, depth_m=6.0, icon="train-front")
def metro_entrance(m):
    W, D, depth = 3.4, 9.0, 4.5
    x0, x1, z0, z1 = -W / 2, W / 2, -D / 2, D / 2
    # Walls round the opening, down to the bottom of the stairs, and the parapet above ground.
    for x in (x0, x1 - 0.25):
        m.box("concrete_light", x, x + 0.25, -depth, 1.0, z0, z1)
    m.box("concrete_light", x0, x1, -depth, 1.0, z0, z0 + 0.25)
    for x in (x0 + 0.1, x1 - 0.15):
        m.box("glass", x, x + 0.04, 1.0, 1.9, z0, z1)
        m.box("steel", x - 0.02, x + 0.06, 1.9, 1.95, z0, z1)
    # Steps, from the street (+Z) down towards -Z.
    steps = 26
    run = (D - 1.5) / steps
    rise = depth / steps
    for i in range(steps):
        za = z1 - i * run
        top = -i * rise
        m.box("stair_stone", x0 + 0.25, x1 - 0.25, top - rise - 0.2, top, za - run, za)
    m.box("stair_stone", x0 + 0.25, x1 - 0.25, -depth - 0.2, -depth, z0 + 0.25, z1 - steps * run)
    # Canopy: glass on a steel frame, rising gently towards the street.
    for x in (x0 + 0.12, x1 - 0.12):
        m.box("steel", x - 0.06, x + 0.06, 1.0, 3.1, z0 + 0.15, z0 + 0.27)
        m.box("steel", x - 0.06, x + 0.06, 1.0, 3.3, z1 - 0.6, z1 - 0.48)
        m.beam("steel", (x, 3.1, z0 + 0.2), (x, 3.3, z1 - 0.2), 0.08)
    m.solid("glass", [(x0, 3.12, z0), (x1, 3.12, z0), (x1, 3.37, z1), (x0, 3.37, z1),
                      (x0, 3.16, z0), (x1, 3.16, z0), (x1, 3.41, z1), (x0, 3.41, z1)],
            [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])
    # Totem at the street corner.
    tx, tz = x1 + 0.45, z1 - 0.3
    m.box("steel", tx - 0.06, tx + 0.06, 0.0, 3.6, tz - 0.06, tz + 0.06)

    def totem(f):
        f.plate("sign_white", rect(-0.32, -0.32, 0.32, 0.32), 1)
        f.plate("sign_blue", rect(-0.29, -0.29, 0.29, 0.29), 2)
        letter(f, "sign_white", "M", 0.0, 0.0, 0.34, 0.07, 3)
    panel(m, (tx, 0.0, tz + 0.07), 0.0, 3.25, totem)
    panel(m, (tx, 0.0, tz - 0.07), 180.0, 3.25, totem)
    recentre_all(m)


@asset("mall-entrance", "Underground mall entrance", "A glazed stair pavilion over the way down to an underground shopping mall: glass walls on a steel frame, sliding doors at both ends, a flat dark roof with its fascia, and the stair and escalator going down inside.",
       "transport", storeys=1, basement_levels=1, depth_m=4.5, icon="store")
def mall_entrance(m):
    # 5 m wide (X), 8 m long (Z), 3.5 m to the roof's top: UndergroundMalls.EntranceWidth, EntranceDepth, EntranceHeight.
    W, D, H, roof = 5.0, 8.0, 3.5, 0.4
    x0, x1, z0, z1 = -W / 2, W / 2, -D / 2, D / 2
    m.box("paving", x0, x1, 0.0, 0.05, z0, z1)                                                  # floor at street level
    # Stair and escalator going down along the pavilion, a dark well round them.
    m.box("paint_black", x0 + 0.4, x1 - 0.4, 0.04, 0.06, z0 + 1.6, z1 - 1.6)
    for i in range(10):
        z = z1 - 1.6 - i * (D - 3.2) / 10
        m.box("stair_stone", x0 + 0.5, -0.2, 0.06 - i * 0.12 - 0.05, 0.06 - i * 0.12, z - (D - 3.2) / 10, z)
    m.box("aluminium", 0.2, x1 - 0.5, -0.6, 0.9, z0 + 1.6, z1 - 1.6)                             # escalator
    m.box("glass", -0.15, 0.15, 0.06, 1.05, z0 + 1.6, z1 - 1.6)                                   # balustrade between them
    # Steel frame and glass walls; the ends are glass with a door opening.
    for x in (x0, x1):
        for z in (z0, z0 + D / 3, z0 + 2 * D / 3, z1):
            m.box("steel", x - 0.06, x + 0.06, 0.0, H - roof, z - 0.06, z + 0.06)
        m.box("glass", x - 0.02, x + 0.02, 0.05, H - roof, z0, z1)
    for z in (z0, z1):
        for x in (x0, x1):
            m.box("steel", x - 0.06, x + 0.06, 0.0, H - roof, z - 0.06, z + 0.06)
        m.box("glass", x0, -1.0, 0.05, H - roof, z - 0.02, z + 0.02)
        m.box("glass", 1.0, x1, 0.05, H - roof, z - 0.02, z + 0.02)
        m.box("glass", -1.0, 1.0, 2.3, H - roof, z - 0.02, z + 0.02)                             # over the doors
        m.box("steel", -1.05, 1.05, 2.25, 2.35, z - 0.05, z + 0.05)
    # The flat roof, overhanging a little, with a dark fascia.
    m.box("concrete_dark", x0 - 0.3, x1 + 0.3, H - roof, H, z0 - 0.3, z1 + 0.3)
    m.box("paint_black", x0 - 0.32, x1 + 0.32, H - roof - 0.02, H - roof + 0.25, z0 - 0.32, z1 + 0.32)
    recentre_all(m)


# ---------------------------------------------------------------- rail

@asset("rail-station", "Small rail station", "A one-storey station building with a pitched roof, a booking hall and waiting room, the station clock, and a steel canopy over the platform side.",
       "transport", storeys=1, jobs=6, basement_levels=1, depth_m=5.0, icon="train-front")
def rail_station(m):
    hw, hd, wall = 9.0, 4.5, 4.2
    m.box("render_cream", -hw, hw, 0.0, wall, -hd, hd)
    m.box("concrete_dark", -hw - 0.1, hw + 0.1, 0.0, 0.5, -hd - 0.1, hd + 0.1)   # plinth
    m.gable_roof("roof_red", -hw - 0.4, hw + 0.4, -hd - 0.4, hd + 0.4, wall, 2.6, along="x")
    for side in ("front", "back"):
        m.windows("window", side, hw, hd, [0.9], 1.4, 1.9, 3.6, margin=1.5, frame="trim_white")
    m.box("door", -0.9, 0.9, 0.0, 2.6, hd - 0.02, hd + 0.06)
    m.box("door", -0.9, 0.9, 0.0, 2.6, -hd - 0.06, -hd + 0.02)
    # Station clock over the platform door, and the board with a train on the street side.
    m.frustum("paint_white", 0.0, hd + 0.05, 0.35, 0.35, 3.3, 3.32, seg=16)

    def clock(f):
        f.plate("trim_white", ngon(0.32, 24), 1)
        f.plate("sign_black", bar(0.0, 0.0, 0.0, 0.22, 0.03), 2)
        f.plate("sign_black", bar(0.0, 0.0, 0.16, 0.0, 0.035), 2)
    panel(m, (0.0, 0.0, hd + 0.02), 0.0, 3.3, clock)

    def board(f):
        f.plate("sign_blue", rect(-1.4, -0.3, 1.4, 0.3), 1)
        train_pictogram(f, "sign_white", 2, 0.0, 0.0, 1.6)
    panel(m, (0.0, 0.0, -hd - 0.08), 180.0, 3.4, board)
    # Canopy over the platform side, on columns at the platform edge.
    cz0, cz1, ch = hd, hd + 3.6, 3.6
    for x in (-7.5, -2.5, 2.5, 7.5):
        m.frustum("steel", x, cz1 - 0.3, 0.1, 0.1, 0.0, ch, seg=8)
        m.beam("steel", (x, ch, cz1 - 0.3), (x, ch + 0.6, cz0 + 0.05), 0.12)
    m.solid("aluminium", [(-hw, ch, cz1), (hw, ch, cz1), (hw, ch + 0.6, cz0), (-hw, ch + 0.6, cz0),
                          (-hw, ch + 0.08, cz1), (hw, ch + 0.08, cz1), (hw, ch + 0.68, cz0), (-hw, ch + 0.68, cz0)],
            [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])
    bench(m, -5.0, hd + 1.2, 0.0)
    bench(m, 5.0, hd + 1.2, 0.0)
    recentre_all(m)


@asset("rail-platform", "Rail platform", "A 20 m section of an island platform, 6 m wide and 0.55 m high, with white edges, tactile strips, lamps, benches and a bin. Sections join end to end.",
       "transport", storeys=1, depth_m=1.0, icon="train-front")
def rail_platform(m):
    L, W, H = 20.0, 6.0, RAIL_PLATFORM
    hw = W / 2
    m.box("concrete", -L / 2, L / 2, 0.0, H - 0.05, -hw + 0.3, hw - 0.3)
    m.box("paving", -L / 2, L / 2, H - 0.05, H, -hw + 0.3, hw - 0.3)
    for s in (-1, 1):
        edge0, edge1 = sorted((s * (hw - 0.3), s * hw))
        m.box("concrete_light", -L / 2, L / 2, 0.0, H, edge0, edge1)           # coping stones
        m.box("paint_white", -L / 2, L / 2, H, H + 0.005, *sorted((s * (hw - 0.05), s * (hw - 0.15))))
        m.box("tactile_yellow", -L / 2, L / 2, H, H + 0.01, *sorted((s * (hw - 0.8), s * (hw - 1.2))))
    for x in (-5.0, 5.0):
        lamp(m, x, 0.0, H)
    bench(m, -1.8, -0.6, H)
    bench(m, 1.8, 0.6, H)
    m.frustum("green_paint", 0.0, 0.0, 0.22, 0.24, H, H + 0.8, seg=8)
    recentre_all(m)


@asset("platform-canopy", "Platform canopy", "A 20 m section of a butterfly canopy for an island platform, on a central row of columns, 3.3 m clear above the platform, with lights and a departure screen. Sections join end to end.",
       "prop", depth_m=1.2, icon="train-front", footing=(20.0, 0.8))
def platform_canopy(m):
    L, W = 20.0, 7.0
    top = RAIL_PLATFORM + 3.3
    for x in (-5.0, 5.0):
        m.box("steel", x - 0.12, x + 0.12, 0.0, top + 0.05, -0.12, 0.12)
        for s in (-1, 1):
            m.beam("steel", (x, top - 0.6, 0.0), (x, top + 0.25, s * (W / 2 - 0.2)), 0.1)
    m.box("steel", -L / 2, L / 2, top - 0.05, top + 0.1, -0.15, 0.15)       # the spine
    for s in (-1, 1):
        a, b = 0.0, s * W / 2
        m.solid("aluminium", [(-L / 2, top, a), (L / 2, top, a), (L / 2, top + 0.35, b), (-L / 2, top + 0.35, b),
                              (-L / 2, top + 0.08, a), (L / 2, top + 0.08, a), (L / 2, top + 0.43, b), (-L / 2, top + 0.43, b)],
                [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])
        m.box("glass", -L / 2 + 0.5, L / 2 - 0.5, top - 0.02, top, s * 1.5 - 0.1, s * 1.5 + 0.1)   # light strips
    departure_board(m, 0.0, top - 0.75, 0.15, width=1.6, lines=3)
    sub = Mesh()
    departure_board(sub, 0.0, top - 0.75, 0.15, width=1.6, lines=3)
    place(sub, m, 0.0, 0.0, 0.0, 180.0)
    recentre_all(m)


# ---------------------------------------------------------------- bus, taxi, bikes

@asset("bus-interchange", "Bus interchange", "Three bus bays under one long canopy: glass screens behind, benches, a stop flag at each bay and a departure screen.",
       "transport", storeys=1, depth_m=1.0, icon="bus", transport=dict(stop_bays=3))
def bus_interchange(m):
    L, D, H = 42.0, 4.5, 3.3
    m.box("paving", -L / 2, L / 2, 0.0, 0.16, -D / 2, D / 2)                 # raised kerb platform
    m.box("concrete_light", -L / 2, L / 2, 0.0, 0.18, D / 2 - 0.25, D / 2)
    m.box("tactile_yellow", -L / 2, L / 2, 0.16, 0.17, D / 2 - 0.9, D / 2 - 0.5)
    zb = -D / 2 + 0.3
    for x in range(-20, 21, 8):
        m.box("steel", x - 0.1, x + 0.1, 0.0, H + 0.1, zb - 0.1, zb + 0.1)
        m.beam("steel", (x, H - 0.4, zb), (x, H + 0.2, D / 2 - 0.2), 0.1)
    m.solid("aluminium", [(-L / 2, H, -D / 2), (L / 2, H, -D / 2), (L / 2, H + 0.25, D / 2), (-L / 2, H + 0.25, D / 2),
                          (-L / 2, H + 0.12, -D / 2), (L / 2, H + 0.12, -D / 2), (L / 2, H + 0.37, D / 2), (-L / 2, H + 0.37, D / 2)],
            [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])
    for x0 in range(-20, 20, 8):
        m.box("glass", x0 + 0.15, x0 + 7.85, 0.26, 2.6, zb - 0.02, zb + 0.02)
    for x in (-14.0, 0.0, 14.0):
        bench(m, x - 2.0, zb + 0.35, 0.16)
        bus_flag(m, x + 4.5, D / 2 - 0.6)
    departure_board(m, 0.0, 2.55, zb + 0.4, width=1.8, lines=3)
    recentre_all(m)


@asset("taxi-rank", "Taxi rank", "A small shelter with a bench and a yellow TAXI sign on a post, where taxis wait at the kerb.",
       "prop", depth_m=0.6, icon="car-taxi-front")
def taxi_rank(m):
    shelter(m, -0.8, -0.8, 3.0, 1.5, 0.0, height=2.4)
    sx, sz = 1.6, 0.3
    m.frustum("steel", sx, sz, 0.05, 0.05, 0.0, 3.1, seg=8)

    def sign(f):
        f.plate("sign_black", rect(-0.5, -0.18, 0.5, 0.18), 1)
        f.plate("sign_yellow", rect(-0.47, -0.15, 0.47, 0.15), 2)
        word(f, "sign_black", "TAXI", 0.18, 0.04, 3)
    panel(m, (sx, 0.0, sz + 0.06), 0.0, 2.85, sign)
    panel(m, (sx, 0.0, sz - 0.06), 180.0, 2.85, sign)
    recentre_all(m)


@asset("bike-share-dock", "Bike-share dock", "A row of ten docks for shared bicycles, six of them in place, with the terminal and its map.",
       "prop", depth_m=0.6, icon="bike")
def bike_share(m):
    n, step = 10, 0.9
    x0 = -(n - 1) * step / 2
    m.box("concrete_light", x0 - 0.6, -x0 + 0.6, 0.0, 0.06, -0.45, 0.45)     # the base rail
    for i in range(n):
        x = x0 + i * step
        m.box("aluminium", x - 0.06, x + 0.06, 0.06, 0.85, -0.3, -0.12)
        m.box("share_teal", x - 0.07, x + 0.07, 0.85, 0.95, -0.32, -0.1)
        m.box("screen", x - 0.04, x + 0.04, 0.72, 0.8, -0.1, -0.09)
        if i % 5 not in (1, 3):
            bicycle(m, x, 0.4)
    # Terminal and map at the end.
    tx = -x0 + 1.2
    m.box("share_teal", tx - 0.3, tx + 0.3, 0.0, 2.0, -0.3, 0.1)
    m.box("poster", tx - 0.26, tx + 0.26, 0.9, 1.8, 0.1, 0.11)
    m.box("screen", tx - 0.12, tx + 0.12, 1.2, 1.45, 0.11, 0.12)
    recentre_all(m)


@asset("car-share-station", "Car sharing station", "Four marked bays for shared electric cars, each with its charging post, and a sign with the operator's map (issue #424).",
       "prop", depth_m=5.0, icon="car")
def car_share_station(m):
    n, step = 4, 2.6
    x0 = -(n - 1) * step / 2
    m.box("share_teal", x0 - step / 2, -x0 + step / 2, 0.0, 0.02, -2.5, 2.5)   # the bays, painted
    for i in range(n + 1):
        x = x0 - step / 2 + i * step
        m.box("paint_white", x - 0.06, x + 0.06, 0.02, 0.03, -2.5, 2.5)       # bay lines
    for i in range(n):
        x = x0 + i * step
        m.box("aluminium", x - 0.15, x + 0.15, 0.0, 1.3, -2.45, -2.2)          # charging post
        m.box("screen", x - 0.08, x + 0.08, 1.0, 1.15, -2.2, -2.19)
    sx = -x0 + step / 2 + 0.4
    m.frustum("steel", sx, -2.3, 0.05, 0.05, 0.0, 2.6, seg=8)
    m.box("share_teal", sx - 0.35, sx + 0.35, 2.0, 2.6, -2.27, -2.23)
    recentre_all(m)


# ---------------------------------------------------------------- writing

# Street lifts, funiculars, cable cars and monorails live in their own modules.
import transit_lifts  # noqa: E402
import transit_lines  # noqa: E402
import transit_ski  # noqa: E402
import transit_depots  # noqa: E402
transit_lifts.register(globals())
transit_lines.register(globals())
transit_ski.register(globals())
transit_depots.register(globals())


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
category = "transport"
"""


def toml(a, lo, hi):
    text = asset_toml(a, lo, hi, SCRIPT)
    if a["transport"]:
        text += "[transport]\n" + "".join(f"{k} = {v}\n" for k, v in a["transport"].items()) + "\n"
    return text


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
        folder = os.path.join(assets_dir, a["id"])
        os.makedirs(folder, exist_ok=True)
        write_glb(m, os.path.join(folder, "model.glb"), a["id"])
        with open(os.path.join(folder, "asset.toml"), "w", encoding="utf-8", newline="\n") as f:
            f.write(toml(a, lo, hi))
        if listing:
            print(f"{a['id']:18} {hi[0]-lo[0]:6.2f} x {hi[2]-lo[2]:5.2f} x {hi[1]-max(0, lo[1]):5.2f} m  below {min(0, lo[1]):5.2f}  {m.triangles():5d} tris")
    write_metas(out)
    print(f"{len(PACK['assets'])} assets written to {os.path.relpath(out, REPO)}")


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--root", default=os.path.join(REPO, "Assets", "StreamingAssets", "Packages"),
                    help="folder the package folder is written into")
    ap.add_argument("--list", action="store_true", help="print each model's size and triangles")
    args = ap.parse_args()
    write_pack(os.path.join(args.root, PACK_ID), args.list)


if __name__ == "__main__":
    main()
