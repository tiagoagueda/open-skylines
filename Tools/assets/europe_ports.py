#!/usr/bin/env python3
"""Generates the base game's pack of European port infrastructure.

    python3 Tools/assets/europe_ports.py [--root FOLDER] [--list]

core.europe-ports: a quay section with crane rails, bollards and fenders, a
ship-to-shore container crane and a level-luffing harbour crane (with their
moving parts), container stacks, a ferry terminal with its passenger walkway,
a ro-ro linkspan, marina pontoons, a lighthouse and a mooring bollard.
Original, generic designs at true size, sized for the ships of
core.europe-vehicles: the container feeder (140 m long, 23 m beam), the
ro-pax ferry (110 m, 20 m) and the fishing trawler (22 m, 7 m).

Conventions
-----------
- The quay edge runs along X; the water is on the +Z side. Ships berth along
  X against the +Z face.
- y = 0 is the quay deck (for the pontoon, the water line). Quay walls, piles
  and foundations reach below it and are drawn; asset.toml gives the depth.
- Crane rails: the container crane's rail gauge is 30.48 m (waterside rail
  2.5 m behind the quay edge); the harbour crane's is 10.5 m. A quay section
  carries both rails of the container crane.
- Port facilities (issue #213) carry a [port] table: what they are and
  handle, their berths along the +Z edge, the water they need at low tide
  and how much they handle an hour (Core/Transport/Ports.cs, docs/ASSETS.md
  "Ports and piers"). Cranes have no berth: they add to the quay they stand on.

Moving parts (node names, see Tools/assets/infra.py). The cranes declare
theirs as [animation] parts with the `use` driver, and the game moves them
while ships are worked (Core/Assets/CraneMotion.cs, docs/ASSETS.md "Port
cranes"); the linkspan's ramp is drawn at rest until the game drives it:

    container-crane  boom     hinge at the waterside legs, boom along +Z; raised up to 80 deg when the crane is idle
                     trolley  (inside boom) slides along the boom and its backreach, carrying the cab and the spreader
    harbour-crane    slew     the superstructure turns about the crane's vertical axis
                     jib      (inside slew) luffs about its foot: drawn at 50 deg, from 15 to 80
    linkspan         ramp     hinge at the shore end: the ramp tilts +-8 deg to meet a ship's deck

Writes Assets/StreamingAssets/Packages/core.europe-ports/ the same way as
the other generators: true 1:1 metric scale, sizes measured from the model,
the same bytes on every run. Original work, MIT like the rest of the repository.
"""

import math
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import lowpoly  # noqa: E402
from infra import Pack, main, truss  # noqa: E402

# Colours only this pack uses; written into a model only when it uses them.
lowpoly.MATERIALS.update({
    "crane_blue": (0.10, 0.30, 0.55, 0.4, 0.45),
    "crane_white": (0.90, 0.91, 0.90, 0.3, 0.45),
    "box_red": (0.62, 0.14, 0.10, 0.3, 0.6),
    "box_blue": (0.12, 0.25, 0.48, 0.3, 0.6),
    "box_green": (0.13, 0.38, 0.22, 0.3, 0.6),
    "box_orange": (0.85, 0.42, 0.10, 0.3, 0.6),
    "box_grey": (0.52, 0.54, 0.55, 0.3, 0.6),
    "box_teal": (0.08, 0.45, 0.48, 0.3, 0.6),
    "box_brown": (0.42, 0.24, 0.13, 0.3, 0.6),
    "marking_yellow": (0.92, 0.76, 0.10, 0.0, 0.7),
    "lantern": (0.95, 0.85, 0.55, 0.2, 0.1),
    "pontoon_deck": (0.55, 0.47, 0.36, 0.0, 0.85),
})

PORTS = Pack(
    "core.europe-ports",
    "European port infrastructure",
    "Quays with crane rails, a container crane and a harbour crane, container stacks, a ferry terminal and linkspan, marina pontoons, a lighthouse and mooring bollards, at true size.",
    "Ports: quays, cranes, container stacks, ferry terminal and linkspan, marina, lighthouse.",
    "1.0.0", "Tools/assets/europe_ports.py")
asset = PORTS.asset

STS_GAUGE = 30.48      # container crane rail gauge (100 ft), metres
STS_WATER_RAIL = 2.5   # waterside rail behind the quay edge
QUAY_DEPTH = 14.0      # quay wall below the deck: an 11 m draught and keel clearance at low water


def bollard(m, x, z, h=0.9):
    """A mooring bollard: a base plate, a waisted post and its head."""
    m.box("iron", x - 0.45, x + 0.45, 0.0, 0.08, z - 0.45, z + 0.45)
    m.frustum("iron", x, z, 0.28, 0.22, 0.08, h - 0.2, seg=10)
    m.frustum("iron", x, z, 0.22, 0.34, h - 0.2, h - 0.08, seg=10)
    m.frustum("iron", x, z, 0.34, 0.34, h - 0.08, h, seg=10)


def fender(m, x, z_face):
    """A cone fender on the quay face, its rubber facing the water (+Z)."""
    m.box("concrete_dark", x - 1.2, x + 1.2, -3.2, -0.6, z_face, z_face + 0.3)
    m.tube("rubber", (x, -1.9, z_face + 0.3), (x, -1.9, z_face + 1.6), 0.9, 0.6, seg=10)
    m.box("rubber", x - 1.3, x + 1.3, -3.1, -0.7, z_face + 1.6, z_face + 1.85)


# ---------------------------------------------------------------- quay

@asset("quay-section", "Quay section", "A 50 m section of concrete quay: a deck for cargo handling, the rails of a container crane, mooring bollards and fenders, and the quay wall going 14 m down to the berth.",
       "prop", depth_m=QUAY_DEPTH + 0.5, icon="waves",
       port=dict(kind="quay", handles=["general", "bulk", "fish"], berths=1, berth_length_m=50.0, min_depth_m=4.0,
                 max_draught_m=QUAY_DEPTH - 3.0, keel_clearance_m=1.0, berth_offset_m=3.0, tonnes_per_hour=100.0))
def quay_section(m):
    L = 50.0
    edge = 15.0
    back = edge - STS_WATER_RAIL - STS_GAUGE - 3.0
    m.box("concrete", -L / 2, L / 2, -0.8, 0.0, back, edge - 1.5)                     # deck slab
    m.box("concrete_light", -L / 2, L / 2, -1.6, 0.0, edge - 1.5, edge)               # capping beam
    m.box("concrete_dark", -L / 2, L / 2, -QUAY_DEPTH, -1.6, edge - 1.2, edge)        # quay wall
    m.box("concrete_dark", -L / 2, L / 2, -QUAY_DEPTH, -QUAY_DEPTH + 1.0, edge - 6.0, edge)  # toe
    m.box("marking_yellow", -L / 2, L / 2, 0.0, 0.01, edge - 1.4, edge - 1.2)
    for zr in (edge - STS_WATER_RAIL, edge - STS_WATER_RAIL - STS_GAUGE):
        m.box("concrete_dark", -L / 2, L / 2, -0.01, 0.005, zr - 0.6, zr + 0.6)       # rail beam
        m.box("steel", -L / 2, L / 2, 0.0, 0.06, zr - 0.07, zr + 0.07)
    for x in (-12.5, 12.5):
        bollard(m, x, edge - 0.7)
    for x in (-18.75, -6.25, 6.25, 18.75):
        fender(m, x, edge)
    # A ladder recess in the wall face.
    m.box("steel", -0.4, 0.4, -4.0, 0.0, edge, edge + 0.06)
    for y in range(-4, 0):
        m.box("steel", -0.4, 0.4, y + 0.0, y + 0.06, edge + 0.06, edge + 0.2)


@asset("mooring-bollard", "Mooring bollard", "A cast-iron bollard on a base plate, for a ship's mooring lines.",
       "prop", depth_m=1.0, icon="cylinder")
def mooring_bollard(m):
    bollard(m, 0.0, 0.0)


# ---------------------------------------------------------------- cranes

@asset("container-crane", "Container crane", "A ship-to-shore container crane on a 30.5 m rail gauge: a portal over the quay lanes, a 38 m boom over the berth for feeder ships, a trolley with the driver's cab and the spreader. The boom lifts when the crane is idle.",
       "transport", jobs=2, depth_m=2.0, icon="package",
       motion={"boom": "hinge at the waterside legs, boom along +Z; raised up to 80 deg when idle",
               "trolley": "slides along the boom (inside it) and its backreach, carrying the cab and spreader"},
       parts=["boom:use", "trolley:use"],
       port=dict(kind="crane", handles=["containers"], teu_per_hour=35.0))
def container_crane(m):
    zw = 0.0                     # waterside rail
    zl = -STS_GAUGE              # landside rail
    legx = 9.0
    top = 46.0                   # underside of the girders
    for z in (zw, zl):
        for sx in (-1, 1):
            x = sx * legx
            m.box("box_grey", x - 1.6, x + 1.6, 0.0, 1.4, z - 2.6, z + 2.6)          # travel bogie
            m.taper("crane_blue", 1.8, 1.4, 1.4, top, z - 0.9, z + 0.9, z - 0.7, z + 0.7, cx=x)
        m.box("crane_blue", -legx - 0.8, legx + 0.8, top - 2.0, top, z - 0.8, z + 0.8)  # portal beam across
    for sx in (-1, 1):
        m.box("crane_blue", sx * legx - 0.7, sx * legx + 0.7, 12.0, 13.6, zl, zw)    # sill beam
    # Fixed girders: from the waterside legs back over the landside legs to the backreach.
    back = zl - 16.0
    for sx in (-1, 1):
        m.box("crane_white", sx * 3.2 - 0.8, sx * 3.2 + 0.8, top, top + 3.2, back, zw + 1.0)
    for z in (zl, zw):
        m.box("crane_white", -4.0, 4.0, top + 3.2, top + 3.6, z - 0.6, z + 0.6)
    # Machinery house at the back, the A-frame over the legs.
    m.box("crane_white", -5.0, 5.0, top + 3.6, top + 8.6, back, back + 11.0)
    m.box("glass", -5.05, 5.05, top + 5.5, top + 6.5, back + 1.0, back + 10.0)
    apex = top + 18.0
    for sx in (-1, 1):
        m.beam("crane_blue", (sx * 4.0, top + 3.2, zl + 2.0), (sx * 1.0, apex, zw - 6.0), 1.0)
        m.beam("crane_blue", (sx * 4.0, top + 3.2, zw), (sx * 1.0, apex, zw - 6.0), 1.0)
    m.box("crane_blue", -1.6, 1.6, apex - 0.6, apex + 0.8, zw - 6.8, zw - 5.2)
    m.beam("steel", (0.0, apex, zw - 6.0), (0.0, top + 3.6, back + 4.0), 0.2)       # backstay
    # The boom: two box girders hinged at the waterside legs, with its own stays.
    boom = m.child("boom", (0.0, top + 1.6, zw + 1.0))
    reach = 38.0
    for sx in (-1, 1):
        boom.taper("crane_white", 1.6, 1.4, -1.6, 1.6, 0.0, reach, 0.0, reach - 0.5, cx=sx * 3.2)
    for z in range(4, int(reach), 6):
        boom.box("crane_white", -3.2, 3.2, 1.3, 1.6, z - 0.3, z + 0.3)
    boom.box("crane_blue", -1.0, 1.0, 1.6, 12.0, 0.0, 1.6)                           # king post
    for sx in (-1, 1):
        boom.beam("steel", (sx * 0.6, 11.5, 0.8), (sx * 3.2, 1.6, reach - 2.0), 0.18)
        boom.beam("steel", (sx * 0.6, 11.5, 0.8), (sx * 3.2, 1.6, reach * 0.5), 0.18)
    boom.box("lantern", -0.3, 0.3, 1.6, 2.0, reach - 0.8, reach - 0.4)               # boom-tip light
    # The trolley, over the berth: frame, cab, ropes and the spreader for a 40 ft box.
    trolley = boom.child("trolley", (0.0, -1.6, 18.0))
    trolley.box("box_grey", -4.4, 4.4, -1.0, 0.4, -3.0, 3.0)
    trolley.box("crane_white", 0.6, 3.6, -4.2, -1.0, -1.8, 1.4)
    trolley.box("glass", 0.55, 3.65, -3.6, -1.6, 1.4, 1.45)
    trolley.box("glass", 0.6, 3.6, -4.25, -4.2, -1.6, 1.2)
    spreader = -26.0
    for sx in (-1, 1):
        for sz in (-1, 1):
            trolley.beam("steel", (sx * 2.0, -1.0, sz * 1.0), (sx * 5.0, spreader + 0.6, sz * 0.9), 0.06)
    trolley.box("box_grey", -1.2, 1.2, spreader + 0.6, spreader + 1.4, -0.8, 0.8)    # headblock
    trolley.box("marking_yellow", -6.1, 6.1, spreader, spreader + 0.6, -1.2, 1.2)    # spreader, 40 ft


@asset("harbour-crane", "Harbour crane", "A level-luffing harbour crane on a 10.5 m gauge portal for general cargo and bulk: the superstructure turns on its slewing ring and the lattice jib luffs in and out.",
       "transport", jobs=1, depth_m=1.5, icon="construction",
       motion={"slew": "the superstructure turns about the crane's vertical axis, any angle",
               "jib": "(inside slew) luffs about its foot: drawn at 50 deg, working range 15 to 80 deg"},
       parts=["slew:use", "jib:use"],
       port=dict(kind="crane", handles=["general", "bulk"], tonnes_per_hour=250.0))
def harbour_crane(m):
    g = 10.5 / 2
    portal = 9.0
    for sz in (-1, 1):
        for sx in (-1, 1):
            x, z = sx * 4.0, sz * g
            m.box("box_grey", x - 0.9, x + 0.9, 0.0, 1.0, z - 1.6, z + 1.6)
            m.beam("red_paint", (x, 1.0, z), (sx * 1.6, portal, sz * 1.6), 0.9)
    m.box("red_paint", -2.6, 2.6, portal - 1.0, portal, -2.6, 2.6)
    for sz in (-1, 1):
        m.box("red_paint", -4.4, 4.4, 4.0, 4.6, sz * g - 0.4, sz * g + 0.4)
    slew = m.child("slew", (0.0, portal, 0.0))
    slew.frustum("box_grey", 0.0, 0.0, 2.6, 2.6, 0.0, 0.8, seg=16)
    slew.box("crane_white", -2.4, 2.4, 0.8, 6.0, -6.5, 1.5)                          # machinery house
    slew.box("concrete_dark", -2.2, 2.2, 0.8, 3.6, -8.0, -6.5)                       # counterweight
    slew.box("crane_white", 1.2, 3.0, 2.5, 5.2, 1.5, 3.6)                            # cab
    slew.box("glass", 1.15, 3.05, 3.4, 5.0, 3.6, 3.65)
    slew.box("glass", 3.0, 3.05, 3.4, 5.0, 1.7, 3.5)
    slew.taper("red_paint", 2.0, 0.8, 6.0, 15.0, -3.0, 1.0, -1.2, 0.2)              # A-frame tower
    slew.beam("steel", (0.0, 15.0, -0.5), (0.0, 6.0, -6.0), 0.15)
    jib = slew.child("jib", (0.0, 3.0, 2.0))
    a = math.radians(50.0)
    length = 30.0
    tip = (0.0, length * math.sin(a), length * math.cos(a))
    truss(jib, "red_paint", (0.0, -0.6, 0.0), (tip[0], tip[1] - 0.6, tip[2]), 1.2, 1.6, 10, chord=0.25, web=0.12)
    jib.box("red_paint", -0.9, 0.9, tip[1] - 0.6, tip[1] + 1.0, tip[2] - 0.4, tip[2] + 1.6)   # jib head
    jib.box("box_grey", -0.4, 0.4, tip[1] - 3.0, tip[1] - 1.8, tip[2] + 0.3, tip[2] + 1.1)    # hook block
    jib.beam("steel", (0.0, tip[1] - 0.6, tip[2] + 0.7), (0.0, tip[1] - 1.8, tip[2] + 0.7), 0.05)


# ---------------------------------------------------------------- containers

BOX_COLOURS = ["box_red", "box_blue", "box_green", "box_orange", "box_grey", "box_teal", "box_brown", "crane_white"]


def container(m, x, y, z, length, colour):
    """An ISO container along X: 2.44 m wide, 2.59 m high, with its door end at +X."""
    w, h = 2.438, 2.591
    m.box(colour, x - length / 2, x + length / 2, y, y + h, z - w / 2, z + w / 2)
    m.box("paint_black", x + length / 2, x + length / 2 + 0.02, y + 0.1, y + h - 0.1, z - w / 2 + 0.1, z + w / 2 - 0.1)
    for sz in (-1, 1):
        m.box("paint_black", x - length / 2 + 0.3, x + length / 2 - 0.3, y + 0.25, y + 0.32, z + sz * (w / 2 + 0.005) - 0.005, z + sz * (w / 2 + 0.005) + 0.005)


def colour_at(i, j, k):
    return BOX_COLOURS[(i * 7 + j * 3 + k * 5 + (i * j) % 3) % len(BOX_COLOURS)]


@asset("container-block", "Container block", "A yard block of forty-foot containers, three long, five rows wide and up to four high, as straddle carriers and gantry cranes stack them.",
       "prop", depth_m=0.5, icon="package")
def container_block(m):
    length = 12.192
    for i in range(3):
        for j in range(5):
            tiers = 4 - ((i + 2 * j) % 3 == 0) - ((i * j) % 4 == 3)
            for k in range(tiers):
                container(m, (i - 1) * (length + 1.5), k * 2.591, (j - 2) * 2.74, length, colour_at(i, j, k))
    m.box("concrete_light", -20.5, 20.5, 0.0, 0.02, -7.4, 7.4)


@asset("container-row", "Container row", "A short row of twenty-foot containers stacked two high, for a quay corner, a depot or a factory yard.",
       "prop", depth_m=0.5, icon="package")
def container_row(m):
    length = 6.058
    for i in range(6):
        for k in range(2 if i % 3 else 1):
            container(m, (i - 2.5) * (length + 0.3), k * 2.591, 0.0, length, colour_at(i, 4, k + 1))


# ---------------------------------------------------------------- ferries

@asset("ferry-terminal", "Ferry terminal", "A two-storey passenger terminal with ticket hall and waiting room, glazed towards the berth, and an enclosed walkway on columns to the ship's side door 10 m up.",
       "transport", storeys=2, jobs=40, visitors=600, depth_m=1.8, icon="waves",
       port=dict(kind="ferry-terminal", handles=["passengers", "cruise"], berths=1, berth_length_m=130.0, min_depth_m=5.0,
                 max_draught_m=6.0, keel_clearance_m=1.0, berth_offset_m=3.0, passengers_per_hour=1200.0))
def ferry_terminal(m):
    L, D, H = 60.0, 24.0, 10.0
    m.box("render_grey", -L / 2, L / 2, 0.0, H, -D / 2, D / 2)
    m.box("glass", -L / 2 + 2, L / 2 - 2, 1.0, H - 1.2, D / 2, D / 2 + 0.05)         # glazed towards the berth
    for x in range(-28, 29, 4):
        m.box("paint_grey", x - 0.12, x + 0.12, 1.0, H - 1.2, D / 2 + 0.05, D / 2 + 0.15)
    m.box("glass", -L / 2 + 6, L / 2 - 6, 1.0, 4.0, -D / 2 - 0.05, -D / 2)           # landside entrance
    m.box("crane_white", -L / 2 - 1.0, L / 2 + 1.0, H, H + 0.6, -D / 2 - 6.0, D / 2 + 2.0)  # roof and canopy
    for x in range(-24, 25, 12):
        m.frustum("steel", x, -D / 2 - 5.0, 0.2, 0.2, 0.0, H, seg=8)
    m.box("box_blue", -L / 2, L / 2, H - 1.0, H, D / 2 + 0.15, D / 2 + 0.25)         # fascia band
    # Walkway to the ship, from the upper floor out over the quay.
    y0, y1, z0, z1 = 7.0, 10.0, D / 2, D / 2 + 22.0
    x = L / 2 - 8.0
    m.box("crane_white", x - 1.6, x + 1.6, y0, y1, z0, z1)
    m.box("glass", x - 1.65, x + 1.65, y0 + 0.9, y1 - 0.5, z0 + 0.5, z1 - 0.5)
    for z in (z0 + 7.0, z0 + 15.0):
        m.frustum("steel", x, z, 0.35, 0.35, 0.0, y0, seg=8)
    m.box("crane_white", x - 2.5, x + 2.5, 0.0, y1 + 1.0, z1, z1 + 4.0)              # lift and stair tower
    m.box("rubber", x - 1.3, x + 1.3, y0, y1, z1 + 4.0, z1 + 4.6)                    # the bellows at the ship's door


@asset("linkspan", "Ro-ro linkspan", "A 28 m vehicle ramp for roll-on roll-off ferries, two lanes wide, hinged at the shore and hung from a lifting gantry at its seaward end so it meets the ship's stern door at any tide.",
       "prop", depth_m=10.0, icon="route",
       motion={"ramp": "hinge at the shore end: tilts +-8 deg to meet the ship's deck"},
       port=dict(kind="linkspan", handles=["vehicles"], berths=1, berth_length_m=130.0, min_depth_m=5.0,
                 max_draught_m=6.0, keel_clearance_m=1.0, berth_offset_m=3.0, vehicles_per_hour=300.0))
def linkspan(m):
    W, L = 10.0, 28.0
    m.box("concrete", -W / 2 - 1.0, W / 2 + 1.0, -2.0, 0.0, -4.0, 0.0)               # shore abutment
    ramp = m.child("ramp", (0.0, 0.0, 0.0))
    ramp.box("concrete_dark", -W / 2, W / 2, -1.2, -0.05, 0.0, L)
    ramp.box("asphalt", -W / 2 + 0.4, W / 2 - 0.4, -0.05, 0.0, 0.0, L)
    ramp.box("marking_yellow", -0.08, 0.08, 0.0, 0.01, 0.5, L - 0.5)
    for sx in (-1, 1):
        ramp.box("box_grey", sx * W / 2 - 0.15, sx * W / 2 + 0.15, 0.0, 1.1, 0.0, L)    # side rails
    ramp.box("steel", -W / 2 + 0.5, W / 2 - 0.5, -0.2, 0.0, L, L + 2.5)              # the hinged lip
    for sx in (-1, 1):
        x = sx * (W / 2 + 2.0)
        m.box("concrete_dark", x - 1.2, x + 1.2, -10.0, 0.0, L - 2.0, L + 1.0)       # dolphins
        m.box("crane_blue", x - 0.6, x + 0.6, 0.0, 14.0, L - 1.2, L + 0.2)
    m.box("crane_blue", -W / 2 - 2.6, W / 2 + 2.6, 14.0, 15.4, L - 1.4, L + 0.4)
    m.box("box_grey", -W / 2 - 1.5, W / 2 + 1.5, 15.4, 16.8, L - 1.2, L + 0.2)        # hoist house


# ---------------------------------------------------------------- marina

@asset("marina-pontoon", "Marina pontoon", "A floating pontoon for leisure boats: a 40 m walkway on guide piles with six finger berths of 10 m, cleats and a hinged gangway up to the quay.",
       "prop", depth_m=6.5, icon="waves",
       port=dict(kind="marina", handles=["leisure"], berths=6, berth_length_m=10.0, min_depth_m=1.5,
                 max_draught_m=2.5, keel_clearance_m=0.3, berth_offset_m=-10.0))
def marina_pontoon(m):
    L = 40.0
    fb = 0.5                                                      # freeboard: deck above the water line
    m.box("pontoon_deck", -L / 2, L / 2, fb - 0.12, fb, -1.2, 1.2)
    m.box("concrete_light", -L / 2, L / 2, -0.25, fb - 0.12, -1.2, 1.2)              # floats
    for i in range(6):
        x = -L / 2 + 3.5 + i * 6.6
        m.box("pontoon_deck", x - 0.4, x + 0.4, fb - 0.12, fb, 1.2, 11.2)
        m.box("concrete_light", x - 0.4, x + 0.4, -0.25, fb - 0.12, 1.2, 11.2)
        for z in (4.0, 10.6):
            m.box("steel", x - 0.15, x + 0.15, fb, fb + 0.12, z - 0.05, z + 0.05)     # cleats
    for x in (-18.0, -6.0, 6.0, 18.0):
        m.frustum("steel", x, -1.6, 0.25, 0.25, -6.0, 3.0, seg=10)                    # guide piles
    m.box("steel", -L / 2 + 2.0, -L / 2 + 3.4, fb, fb + 0.1, -1.2, -1.0)
    # Gangway up to the quay, 2.5 m higher, 9 m back.
    p = [(-L / 2 + 2.0, fb + 0.1, -1.2), (-L / 2 + 3.4, fb + 0.1, -1.2), (-L / 2 + 3.4, 2.5, -10.0), (-L / 2 + 2.0, 2.5, -10.0)]
    top = [(x, y + 0.08, z) for x, y, z in p]
    m.solid("steel", p + top, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])
    for x in (-L / 2 + 2.0, -L / 2 + 3.4):
        m.beam("steel", (x, fb + 1.1, -1.2), (x, 3.5, -10.0), 0.05)
    m.box("concrete", -L / 2 + 0.5, -L / 2 + 5.0, 0.0, 2.5, -12.0, -10.0)            # quay landing


# ---------------------------------------------------------------- aids

@asset("lighthouse", "Lighthouse", "A 25 m harbour lighthouse: a white tapered tower with a red band, a gallery and lantern, and the old keeper's cottage at its foot.",
       "utility", depth_m=1.5, icon="lamp")
def lighthouse(m):
    m.frustum("crane_white", 0.0, 0.0, 3.0, 2.0, 0.0, 19.0, seg=16)
    m.frustum("red_paint", 0.0, 0.0, 2.42, 2.27, 12.0, 15.0, seg=16)
    m.frustum("paint_black", 0.0, 0.0, 2.8, 2.8, 19.0, 19.4, seg=16)                 # gallery
    for i in range(16):
        a = 2 * math.pi * i / 16
        m.box("paint_black", 2.7 * math.cos(a) - 0.03, 2.7 * math.cos(a) + 0.03, 19.4, 20.4, 2.7 * math.sin(a) - 0.03, 2.7 * math.sin(a) + 0.03)
    m.frustum("paint_black", 0.0, 0.0, 1.7, 1.7, 19.4, 20.0, seg=12)
    m.frustum("lantern", 0.0, 0.0, 1.6, 1.6, 20.0, 22.6, seg=12)
    m.frustum("red_paint", 0.0, 0.0, 1.8, 0.4, 22.6, 24.4, seg=12)
    m.frustum("paint_black", 0.0, 0.0, 0.1, 0.0, 24.4, 25.2, seg=6)                  # vane spike
    m.box("glass", -0.5, 0.5, 6.0, 7.2, 2.62, 2.7)
    m.box("glass", -0.4, 0.4, 13.0, 14.0, 2.18, 2.27)
    m.box("door", -0.6, 0.6, 0.0, 2.2, 2.9, 3.0)
    # Keeper's cottage.
    m.box("whitewash", 4.0, 12.0, 0.0, 3.6, -3.0, 3.0)
    m.gable_roof("roof_red", 3.8, 12.2, -3.2, 3.2, 3.6, 2.0, along="x")
    m.box("window", 5.5, 6.7, 1.2, 2.4, 3.0, 3.05)
    m.box("window", 9.0, 10.2, 1.2, 2.4, 3.0, 3.05)
    m.box("door", 7.4, 8.4, 0.0, 2.1, 3.0, 3.05)


if __name__ == "__main__":
    main([PORTS], __doc__)
