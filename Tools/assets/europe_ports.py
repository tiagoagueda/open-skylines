#!/usr/bin/env python3
"""Generates the base game's pack of European port infrastructure.

    python3 Tools/assets/europe_ports.py [--root FOLDER] [--list]

core.europe-ports: a quay section with crane rails, bollards and fenders, a
ship-to-shore container crane and a level-luffing harbour crane (with their
moving parts), container stacks, a ferry terminal with its passenger walkway,
a pier for passenger ferries, a berth for car ferries, a ro-ro linkspan, marina pontoons, a lighthouse and a mooring bollard.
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
    "Quays with crane rails, a container crane and a harbour crane, container stacks, a ferry terminal, a passenger ferry pier, a car ferry berth and a linkspan, marina pontoons, a lighthouse and mooring bollards, at true size.",
    "Ports: quays, cranes, container stacks, ferry terminal, ferry piers and linkspan, marina, lighthouse.",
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


# The passenger ferry pier: a pontoon on guide piles, a gangway hinged at a
# landing on the shore and a shelter. Its back (-Z) edge is the landing,
# PIER_LANDING deep, on the shore; the water starts in front of it. The
# ferry view (Presentation/Transport/FerryView.cs) stands it with the
# landing at the water's edge and keeps the same depth.
PIER_LANDING = 3.0


@asset("ferry-pier", "Ferry pier", "A pontoon for small passenger ferries, 16 m by 7 m on guide piles, with a hinged gangway up to a landing on the shore, a glazed shelter with a bench, fenders on the berthing face and handrails.",
       "transport", depth_m=6.5, icon="waves",
       port=dict(kind="ferry-terminal", handles=["passengers"], berths=1, berth_length_m=45.0, min_depth_m=2.5,
                 max_draught_m=2.5, keel_clearance_m=0.5, berth_offset_m=3.0, passengers_per_hour=600.0))
def ferry_pier(m):
    W, D = 16.0, 7.0                    # the pontoon
    fb = 0.6                            # freeboard: deck above the water line
    gang = 10.0                         # the gangway's length on plan
    quay = 2.5                          # the landing above the water line
    z0 = 0.0                            # the pontoon's back edge; its front (+Z) is the berthing face
    zl = z0 - gang                      # the landing's front edge
    m.box("concrete_light", -W / 2, W / 2, -0.6, fb - 0.12, z0, z0 + D)                 # floats
    m.box("pontoon_deck", -W / 2, W / 2, fb - 0.12, fb, z0, z0 + D)
    for x in (-6.0, -2.0, 2.0, 6.0):                                                    # fenders on the berthing face
        m.box("rubber", x - 0.6, x + 0.6, -0.3, fb, z0 + D, z0 + D + 0.3)
    for sx in (-1, 1):
        m.box("rubber", sx * W / 2, sx * (W / 2 + 0.3), -0.3, fb, z0 + D - 2.5, z0 + D - 0.5)
        m.box("steel", sx * (W / 2 - 0.6) - 0.2, sx * (W / 2 - 0.6) + 0.2, fb, fb + 0.25, z0 + D - 0.7, z0 + D - 0.3)  # bollards
    for x in (-6.5, 6.5):                                                               # guide piles behind it
        m.frustum("steel", x, z0 - 0.5, 0.3, 0.3, -6.0, 3.5, seg=10)
        m.box("steel", x - 0.45, x + 0.45, fb - 0.3, fb, z0 - 0.95, z0)                  # pile collar
    # Handrails along the back and the sides; the berthing face is open.
    rail = fb + 1.1
    gx = -4.5                                                                           # the gangway's middle
    for xa, xb in ((-W / 2, gx - 1.2), (gx + 1.2, W / 2)):
        m.box("steel", xa, xb, rail - 0.05, rail, z0 + 0.05, z0 + 0.15)
    for sx in (-1, 1):
        m.box("steel", sx * W / 2 - 0.05, sx * W / 2 + 0.05, rail - 0.05, rail, z0, z0 + D - 3.0)
    for x, z in ((-W / 2, z0), (W / 2, z0), (-W / 2, z0 + D - 3.0), (W / 2, z0 + D - 3.0), (0.0, z0), (gx - 1.2, z0), (gx + 1.2, z0)):
        m.box("steel", x - 0.04, x + 0.04, fb, rail, z - 0.04 + 0.1, z + 0.04 + 0.1)
    # The shelter: a roof on posts, glazed at the back and the ends, a bench inside.
    sx0, sx1, sz0, sz1, top = -1.0, 7.0, z0 + 0.6, z0 + 3.4, fb + 2.6
    for x, z in ((sx0, sz0), (sx1, sz0), (sx0, sz1), (sx1, sz1)):
        m.box("paint_grey", x - 0.06, x + 0.06, fb, top, z - 0.06, z + 0.06)
    m.box("paint_white", sx0 - 0.3, sx1 + 0.3, top, top + 0.15, sz0 - 0.3, sz1 + 0.5)
    m.box("glass", sx0, sx1, fb + 0.1, top - 0.1, sz0 - 0.03, sz0 + 0.03)
    for x in (sx0, sx1):
        m.box("glass", x - 0.03, x + 0.03, fb + 0.1, top - 0.1, sz0, sz1 - 1.0)
    m.box("timber", sx0 + 0.5, sx1 - 0.5, fb + 0.4, fb + 0.48, sz0 + 0.1, sz0 + 0.55)
    m.box("paint_grey", sx0 + 0.5, sx1 - 0.5, fb, fb + 0.4, sz0 + 0.3, sz0 + 0.4)
    m.box("sign_blue", sx1 - 2.0, sx1 - 0.2, top - 0.55, top - 0.1, sz1 + 0.45, sz1 + 0.5)   # departures board
    # The gangway from the landing down to the pontoon, with its handrails.
    p = [(gx - 1.0, quay, zl), (gx + 1.0, quay, zl), (gx + 1.0, fb + 0.05, z0 + 1.0), (gx - 1.0, fb + 0.05, z0 + 1.0)]
    m.solid("steel", p + [(x, y + 0.12, z) for x, y, z in p], [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])
    for x in (gx - 1.0, gx + 1.0):
        m.beam("steel", (x, quay + 1.1, zl), (x, fb + 1.15, z0 + 1.0), 0.06)
        m.beam("steel", (x, quay, zl + 0.2), (x, quay + 1.1, zl + 0.2), 0.06)
        m.beam("steel", (x, fb + 0.1, z0 + 0.9), (x, fb + 1.15, z0 + 0.9), 0.06)
    # The landing on the shore, with a lamp and the pier's sign.
    m.box("concrete", gx - 3.0, gx + 3.0, -1.0, quay, zl - PIER_LANDING, zl)
    m.frustum("paint_grey", gx + 2.4, zl - 2.4, 0.07, 0.07, quay, quay + 4.0, seg=6)
    m.box("light_warm", gx + 2.2, gx + 2.6, quay + 3.8, quay + 4.1, zl - 2.6, zl - 2.2)
    m.box("sign_blue", gx - 2.8, gx - 1.6, quay + 1.4, quay + 2.4, zl - 2.45, zl - 2.4)
    m.frustum("paint_grey", gx - 2.2, zl - 2.5, 0.05, 0.05, quay, quay + 1.4, seg=6)


# The car ferries' berth, for the ro-pax of core.transport's ferries.toml
# (ferry.ropax: 110 m, 20 m beam, 4.5 m draught, 120 cars) and its model in
# core.europe-vehicles, whose stern door opens at its car deck, 9 m above the
# water line. Like the linkspan below, a ramp hinged at the shore and hung
# from a lifting gantry at its seaward end, but long enough to climb from the
# quay to that deck at under 1 in 7, with a footway beside it. The ship lies
# stern-to against the fenders on the gantry's dolphins, the front (+Z)
# face. Its back (-Z) edge is the shore apron, CAR_PIER_APRON deep: the ferry
# view stands it with the apron behind the water's edge.
CAR_PIER_APRON = 14.0


def sloped(m, mat, x0, x1, za, ya, zb, yb, t):
    """A slab t thick from (za, ya) up or down to (zb, yb), x0..x1 wide: a ramp or a gangway."""
    p = [(x0, ya - t, za), (x1, ya - t, za), (x1, yb - t, zb), (x0, yb - t, zb)]
    m.solid(mat, p + [(x, y + t, z) for x, y, z in p], [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])


@asset("car-ferry-pier", "Car ferry berth", "A ro-ro berth for car ferries: a 44 m two-lane linkspan with a footway, climbing from the quay to a ship's car deck 9 m up, hung from a lifting gantry on two dolphins, with marshalling lanes, a ticket booth and a shelter for foot passengers on the shore apron.",
       "transport", jobs=4, depth_m=8.5, icon="route",
       port=dict(kind="linkspan", handles=["vehicles"], berths=1, berth_length_m=130.0, min_depth_m=5.0,
                 max_draught_m=5.5, keel_clearance_m=0.5, berth_offset_m=3.0, vehicles_per_hour=240.0))
def car_ferry_pier(m):
    quay, deck = 3.0, 9.0               # the apron and the ship's car deck above the water line
    L, W = 44.0, 12.0                   # the ramp: length on plan, width (two 4.5 m lanes and a 2 m footway)
    a0 = -CAR_PIER_APRON                # the apron's back edge; its front (z = 0) is the quay wall
    # The shore apron and its quay wall.
    m.box("concrete", -20.0, 20.0, -1.0, quay - 0.05, a0, 0.0)
    m.box("asphalt", -20.0, 20.0, quay - 0.05, quay, a0, -0.5)
    m.box("concrete_dark", -20.0, 20.0, -6.0, quay, -0.5, 0.0)
    # Marshalling lanes, each with its line markings, and the ticket booth at their head.
    for x in (-17.5, -14.0, -10.5):
        m.box("paint_white", x - 0.06, x + 0.06, quay, quay + 0.01, a0 + 1.0, -2.0)
    m.box("paint_white", -7.06, -6.94, quay, quay + 0.01, a0 + 1.0, -2.0)
    m.box("concrete_light", -7.6, -6.4, quay, quay + 0.15, a0 + 1.0, a0 + 6.0)       # the booth's island
    m.box("paint_white", -7.5, -6.5, quay + 0.15, quay + 2.6, a0 + 2.0, a0 + 4.0)    # ticket booth
    m.box("glass", -7.55, -7.5, quay + 1.1, quay + 2.2, a0 + 2.2, a0 + 3.8)
    m.box("blue_paint", -7.7, -6.3, quay + 2.6, quay + 2.8, a0 + 1.8, a0 + 4.2)
    m.box("paint_grey", -7.3, -6.7, quay + 0.15, quay + 1.0, a0 + 5.0, a0 + 5.3)     # barrier post
    m.box("red_paint", -17.5, -7.3, quay + 0.9, quay + 1.0, a0 + 5.1, a0 + 5.2)      # its arm across the lanes
    # A shelter for foot passengers, and the footway's path to the ramp.
    sx0, sx1, sz0, sz1, top = 9.0, 18.0, a0 + 2.0, a0 + 6.0, quay + 2.8
    for x, z in ((sx0, sz0), (sx1, sz0), (sx0, sz1), (sx1, sz1)):
        m.box("paint_grey", x - 0.07, x + 0.07, quay, top, z - 0.07, z + 0.07)
    m.box("paint_white", sx0 - 0.3, sx1 + 0.3, top, top + 0.15, sz0 - 0.4, sz1 + 0.4)
    m.box("glass", sx0, sx1, quay + 0.1, top - 0.1, sz0 - 0.03, sz0 + 0.03)
    m.box("timber", sx0 + 0.5, sx1 - 0.5, quay + 0.4, quay + 0.48, sz0 + 0.1, sz0 + 0.55)
    m.box("paving", 4.5, 9.0, quay, quay + 0.02, a0 + 3.0, -0.5)
    for x, z in ((-12.0, -3.0), (12.0, -3.0)):
        m.frustum("paint_grey", x, z, 0.08, 0.08, quay, quay + 8.0, seg=6)            # lamps
        m.box("light_warm", x - 0.3, x + 0.3, quay + 7.7, quay + 8.0, z - 0.3, z + 0.3)
    # The linkspan: hinged at the quay, climbing to the car deck; lanes, footway and handrails.
    sloped(m, "concrete_dark", -W / 2, W / 2, 0.0, quay - 0.1, L, deck - 0.1, 1.1)
    sloped(m, "asphalt", -W / 2 + 0.3, 4.5, 0.0, quay, L, deck, 0.05)
    sloped(m, "marking_yellow", -0.08, 0.08, 0.5, quay + 0.08, L - 0.5, deck + 0.08, 0.02)
    sloped(m, "paving", 4.5, W / 2, 0.0, quay + 0.15, L, deck + 0.15, 0.1)
    for x in (-W / 2, 4.5, W / 2):
        h = 1.1 if x != 4.5 else 0.9
        m.beam("box_grey", (x, quay + h, 0.0), (x, deck + h, L), 0.12)
        for i in range(0, 5):
            z = i * L / 4
            y = quay + (deck - quay) * z / L
            m.box("box_grey", x - 0.06, x + 0.06, y, y + h, z - 0.06, z + 0.06)
    m.box("steel", -W / 2 + 0.5, 4.5, deck - 0.25, deck, L, L + 2.5)               # the hinged lip onto the stern door
    # The lifting gantry on its two dolphins, with the fenders the ship's stern lies against.
    for sx in (-1, 1):
        x = sx * (W / 2 + 3.0)
        m.box("concrete_dark", x - 2.0, x + 2.0, -8.0, 1.5, L - 3.0, L + 2.0)
        m.box("crane_blue", x - 0.7, x + 0.7, 1.5, 17.0, L - 1.6, L - 0.2)
        m.box("rubber", x - 1.6, x + 1.6, -1.5, 1.4, L + 2.0, L + 2.6)
        m.box("iron", x - 0.3, x + 0.3, 1.5, 2.2, L - 2.6, L - 2.0)                  # mooring post
        m.beam("steel", (x * 0.75, 17.0, L - 0.9), (x * 0.5, deck + 0.2, L - 0.9), 0.08)  # hoist ropes
    m.box("crane_blue", -W / 2 - 3.8, W / 2 + 3.8, 17.0, 18.4, L - 1.8, L)
    m.box("box_grey", -W / 2 - 1.5, W / 2 + 1.5, 18.4, 19.8, L - 1.6, L - 0.2)      # hoist house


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

# ---------------------------------------------------------------- tankers (#428)

@asset("tanker-jetty", "Tanker jetty", "A tanker berth in deep water: a 60 m trestle carrying the pipes out from the shore to a jetty head with four loading arms, breasting and mooring dolphins and a fire monitor tower.",
       "prop", depth_m=80.0, icon="droplet",
       port=dict(kind="jetty", handles=["liquid"], berths=1, berth_length_m=250.0, min_depth_m=12.0,
                 max_draught_m=16.0, keel_clearance_m=1.5, berth_offset_m=3.0, tonnes_per_hour=2000.0,
                 storage_tonnes=0.0, exclusion_m=200.0))
def tanker_jetty(m):
    W, D = 40.0, 80.0
    front = D / 2
    head0 = front - 16.0
    m.box("concrete", -3.0, 3.0, 2.0, 2.6, -D / 2, head0)                    # trestle deck
    for z in range(int(-D / 2) + 4, int(head0), 8):
        for x in (-2.4, 2.4):
            m.box("concrete_dark", x - 0.4, x + 0.4, -14.0, 2.0, z - 0.4, z + 0.4)  # piles
    for x in (-1.6, -0.6, 0.6, 1.6):
        m.box("steel", x - 0.25, x + 0.25, 2.6, 3.1, -D / 2, head0)            # pipe rack
    m.box("concrete", -W / 2 + 6.0, W / 2 - 6.0, 2.0, 3.0, head0, front - 1.0)  # jetty head
    m.box("concrete_dark", -W / 2 + 6.0, W / 2 - 6.0, -14.0, 2.0, head0 + 1.0, front - 2.0)
    for i in range(4):
        x = -9.0 + i * 6.0
        m.box("steel", x - 0.4, x + 0.4, 3.0, 12.0, front - 6.0, front - 5.2)  # loading arm risers
        m.beam("steel", (x, 12.0, front - 5.6), (x, 9.0, front - 1.0), 0.25)
    for x in (-W / 2 + 2.0, W / 2 - 2.0):
        m.box("concrete", x - 2.0, x + 2.0, -14.0, 3.0, front - 4.0, front)     # breasting dolphins
        bollard(m, x, front - 2.0)
    m.box("steel", 12.0, 13.0, 3.0, 20.0, head0 + 2.0, head0 + 3.0)           # fire monitor tower
    m.box("red_paint", 11.5, 13.5, 20.0, 21.0, head0 + 1.5, head0 + 3.5)


@asset("tank-farm", "Tank farm", "Six floating-roof storage tanks of 30 m inside a bunded yard, for crude oil or oil products, with the pipe manifold to the jetty and a pump house.",
       "prop", depth_m=70.0, icon="cylinder",
       port=dict(kind="tank-farm", handles=["liquid"], berths=0, storage_tonnes=120000.0, exclusion_m=300.0))
def tank_farm(m):
    W, D = 110.0, 70.0
    m.box("concrete_light", -W / 2, W / 2, 0.0, 0.05, -D / 2, D / 2)           # yard
    for (x0, x1, z0, z1) in ((-W / 2, W / 2, -D / 2, -D / 2 + 1.0), (-W / 2, W / 2, D / 2 - 1.0, D / 2),
                             (-W / 2, -W / 2 + 1.0, -D / 2, D / 2), (W / 2 - 1.0, W / 2, -D / 2, D / 2)):
        m.box("concrete", x0, x1, 0.0, 1.8, z0, z1)                             # bund wall
    for i in range(3):
        for j in range(2):
            x, z = -36.0 + i * 36.0, -16.0 + j * 32.0
            m.frustum("paint_white", x, z, 15.0, 15.0, 0.0, 16.0, seg=20)       # tank
            m.frustum("steel", x, z, 14.6, 14.6, 16.0, 16.3, seg=20)            # floating roof rim
    m.box("steel", -W / 2 + 2.0, W / 2 - 2.0, 0.3, 1.0, -1.0, 1.0)             # manifold
    m.box("paint_grey", W / 2 - 12.0, W / 2 - 3.0, 0.0, 5.0, D / 2 - 12.0, D / 2 - 3.0)  # pump house


@asset("lighthouse", "Lighthouse", "A 25 m harbour lighthouse: a white tapered tower with a red band, a gallery and lantern, and the old keeper's cottage at its foot.",
       "landmark", depth_m=1.5, icon="lamp")   # placed by hand at a harbour from the landmarks menu (#436)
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
