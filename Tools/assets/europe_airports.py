#!/usr/bin/env python3
"""Generates the base game's pack of European airport infrastructure.

    python3 Tools/assets/europe_airports.py [--root FOLDER] [--list]

core.europe-airports: a regional and a large passenger terminal, a
maintenance hangar, a control tower, an airport fire station, a jet bridge,
a windsock, and ground pieces with their markings: an aircraft stand, a
taxiway, a runway and a runway threshold. Original, generic designs at true
size, sized for the aircraft of core.europe-vehicles: the narrow-body
airliner (35.8 m span, 38.6 m long, 11.8 m tall) and the regional turboprop
(27 m span), and the 75 m tourist airship (21.8 m wide, 17.5 m tall): its
mast's nose cup faces +Z at 12 m, its hangar's door faces -Z.

Conventions
-----------
- A terminal's airside faces +Z, its forecourt -Z. The large terminal's
  gates are 40 m apart (ICAO code C stands), its bridgeheads 4.0 m up, where
  a jet bridge's rotunda meets them.
- An aircraft stand's -Z edge faces the terminal: aircraft taxi in from +Z
  along the yellow lead-in line and stop at the stop bar.
- Taxiway and runway pieces run along X, 50 m and 60 m long, and join end to
  end. Runways are 45 m wide (code C/D, 1.8 km class), taxiways 23 m.
- Ground pieces are a few centimetres thick, standing on the ground.

Moving parts (node names, see Tools/assets/infra.py; the game draws them at
rest until it drives them):

    hangar      door-x, door+x  four leaves sliding their own width outwards into the door pockets
    jet-bridge  slew            the tunnel turns on its rotunda towards the aircraft door
    windsock    vane            turns about the mast to point downwind (+Z downwind)

Writes Assets/StreamingAssets/Packages/core.europe-airports/ the same way as
the other generators: true 1:1 metric scale, sizes measured from the model,
the same bytes on every run. Original work, MIT like the rest of the repository.
"""

import math
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import lowpoly  # noqa: E402
from infra import Pack, main, windows_band  # noqa: E402

lowpoly.MATERIALS.update({
    "marking_yellow": (0.92, 0.76, 0.10, 0.0, 0.7),
    "marking_white": (0.93, 0.93, 0.92, 0.0, 0.7),
    "marking_red": (0.75, 0.12, 0.10, 0.0, 0.7),
    "apron_concrete": (0.70, 0.70, 0.68, 0.0, 0.9),
    "runway_asphalt": (0.22, 0.22, 0.23, 0.0, 0.95),
    "light_blue": (0.15, 0.35, 0.95, 0.2, 0.2),
    "light_white": (0.97, 0.95, 0.85, 0.2, 0.2),
    "light_green": (0.10, 0.85, 0.30, 0.2, 0.2),
    "sock_orange": (0.95, 0.40, 0.08, 0.0, 0.8),
    "cladding_silver": (0.72, 0.74, 0.76, 0.5, 0.45),
    "fire_red": (0.78, 0.10, 0.08, 0.3, 0.5),
})

AIRPORTS = Pack(
    "core.europe-airports",
    "European airport infrastructure",
    "A regional and a large passenger terminal, a hangar, a control tower, an airport fire station, a jet bridge, a windsock, an airship mast and hangar, and stands, taxiways and runway pieces with their markings, at true size.",
    "Airports: terminals, hangar, control tower, fire station, jet bridge, windsock, airship mast and hangar, stand, taxiway and runway pieces.",
    "1.1.0", "Tools/assets/europe_airports.py")
asset = AIRPORTS.asset

GATE_SPACING = 40.0     # code C stand width (36 m span) and clearances
BRIDGEHEAD_Y = 4.0      # jet bridge floor at the terminal


def slab(m, mat, x0, x1, z0, z1, t=0.05):
    m.box(mat, x0, x1, 0.0, t, z0, z1)


def paint(m, mat, x0, x1, z0, z1, y=0.05):
    """A painted marking on a slab whose top is at y."""
    m.box(mat, x0, x1, y, y + 0.005, z0, z1)


def edge_light(m, mat, x, z, y=0.05):
    m.frustum("paint_grey", x, z, 0.06, 0.06, y, y + 0.3, seg=6)
    m.frustum(mat, x, z, 0.09, 0.07, y + 0.3, y + 0.42, seg=6)


# ---------------------------------------------------------------- heliport (#425)

@asset("heliport", "Passenger heliport", "A ground-level heliport for helicopter shuttles: a 22 m touchdown pad with its H and edge lights, a small terminal with a waiting room, a windsock and a fuel bowser bay.",
       "prop", depth_m=1.0, icon="plane-takeoff",
       helipad=dict(height_m=0.0, size_m=22.0, approach_heading=0.0, passengers=True))
def heliport(m):
    W, D = 40.0, 50.0
    slab(m, "concrete_light", -W / 2, W / 2, -D / 2, D / 2)
    slab(m, "asphalt", -11.0, 11.0, -11.0, 11.0, t=0.08)                      # touchdown pad
    paint(m, "paint_white", -11.0, 11.0, -11.0, -10.6, y=0.08)
    paint(m, "paint_white", -11.0, 11.0, 10.6, 11.0, y=0.08)
    paint(m, "paint_white", -11.0, -10.6, -11.0, 11.0, y=0.08)
    paint(m, "paint_white", 10.6, 11.0, -11.0, 11.0, y=0.08)
    paint(m, "paint_white", -3.5, -2.3, -4.5, 4.5, y=0.08)                     # the H
    paint(m, "paint_white", 2.3, 3.5, -4.5, 4.5, y=0.08)
    paint(m, "paint_white", -2.3, 2.3, -0.6, 0.6, y=0.08)
    for x in (-11.0, 0.0, 11.0):
        for z in (-11.0, 11.0):
            edge_light(m, "blue_paint", x, z, y=0.08)
    m.box("cladding_silver", -12.0, 12.0, 0.0, 3.6, D / 2 - 9.0, D / 2 - 1.0)  # terminal
    windows_band(m, -11.0, 11.0, 0.6, 3.0, D / 2 - 9.0, bay=3.0, facing=-1)
    m.box("paint_white", -12.5, 12.5, 3.6, 3.9, D / 2 - 10.0, D / 2 - 0.5)
    m.frustum("steel", W / 2 - 3.0, -D / 2 + 3.0, 0.05, 0.05, 0.0, 5.0, seg=6)  # windsock pole
    m.box("paint_orange", W / 2 - 3.0, W / 2 - 2.9, 4.4, 4.9, -D / 2 + 3.0, -D / 2 + 4.6)


# ---------------------------------------------------------------- terminals

@asset("terminal-small", "Regional terminal", "An 80 m terminal for a regional airport: check-in and arrivals on the ground floor, the departure lounge above with its glass wall onto the apron, and walk-out gates to aircraft on the stands.",
       "transport", storeys=2, jobs=120, visitors=400, depth_m=1.8, icon="plane-takeoff")
def terminal_small(m):
    L, D, H = 80.0, 30.0, 11.0
    m.box("cladding_silver", -L / 2, L / 2, 0.0, H, -D / 2, D / 2)
    windows_band(m, -L / 2 + 2, L / 2 - 2, 5.5, H - 1.0, D / 2, bay=4.0)             # lounge onto the apron
    windows_band(m, -L / 2 + 4, L / 2 - 4, 0.3, 4.2, -D / 2, bay=4.0, facing=-1)     # landside hall
    for x in (-24.0, 0.0, 24.0):
        m.box("door", x - 2.0, x + 2.0, 0.0, 2.8, D / 2, D / 2 + 0.05)               # walk-out gates
    m.box("paint_white", -L / 2 - 1.5, L / 2 + 1.5, H, H + 0.8, -D / 2 - 8.0, D / 2 + 3.0)   # roof and canopies
    for x in range(-32, 33, 16):
        m.frustum("steel", x, -D / 2 - 7.0, 0.25, 0.25, 0.0, H, seg=8)
    m.box("blue_paint", -L / 2, L / 2, H - 1.0, H, -D / 2 - 0.1, -D / 2)
    m.box("concrete_light", -L / 2 - 1.5, L / 2 + 1.5, 0.0, 0.15, -D / 2 - 9.0, -D / 2)     # kerb and forecourt


@asset("terminal-large", "Passenger terminal", "A 240 m terminal under a vaulted roof for a large airport: a landside hall with check-in and a canopied forecourt, security, and six contact gates 40 m apart with bridgeheads for jet bridges.",
       "transport", storeys=3, jobs=900, visitors=4000, depth_m=6.0, icon="plane-takeoff")
def terminal_large(m):
    L, D, H = 240.0, 60.0, 16.0
    m.box("cladding_silver", -L / 2, L / 2, 0.0, H, -D / 2, D / 2)
    # Vaulted roof: an arc across the depth in eight facets, overhanging both faces.
    rise, n = 8.0, 8
    z0, z1 = -D / 2 - 10.0, D / 2 + 4.0
    for i in range(n):
        za, zb = z0 + (z1 - z0) * i / n, z0 + (z1 - z0) * (i + 1) / n
        ya = H + rise * math.sin(math.pi * i / n)
        yb = H + rise * math.sin(math.pi * (i + 1) / n)
        p = [(-L / 2 - 2, ya, za), (L / 2 + 2, ya, za), (L / 2 + 2, yb, zb), (-L / 2 - 2, yb, zb)]
        m.solid("paint_white", p + [(x, y + 0.6, z) for x, y, z in p], [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])
    for sx in (-1, 1):  # gable ends of the vault
        x = sx * (L / 2 + 0.01)
        for i in range(n):
            za, zb = -D / 2 + D * i / n, -D / 2 + D * (i + 1) / n
            top = H + rise * math.sin(math.pi * ((za + zb) / 2 - z0) / (z1 - z0))
            m.box("glass", x - 0.05, x + 0.05, H, top, za, zb)
    windows_band(m, -L / 2 + 2, L / 2 - 2, 1.0, H - 1.0, -D / 2, bay=6.0, facing=-1)    # landside hall
    windows_band(m, -L / 2 + 2, L / 2 - 2, 7.0, H - 1.0, D / 2, bay=6.0)                 # gate lounges
    for i in range(6):
        x = (i - 2.5) * GATE_SPACING
        m.box("cladding_silver", x - 2.5, x + 2.5, BRIDGEHEAD_Y - 0.4, BRIDGEHEAD_Y + 3.4, D / 2, D / 2 + 2.0)   # bridgehead
        m.box("door", x - 0.8, x + 0.8, BRIDGEHEAD_Y, BRIDGEHEAD_Y + 2.2, D / 2 + 2.0, D / 2 + 2.05)
        m.box("marking_yellow", x - 0.6, x + 0.6, BRIDGEHEAD_Y + 2.6, BRIDGEHEAD_Y + 3.2, D / 2 + 2.0, D / 2 + 2.06)   # gate number board
    for x in range(-110, 111, 20):
        m.frustum("steel", x, -D / 2 - 9.0, 0.35, 0.35, 0.0, H + 0.2, seg=8)
    m.box("concrete_light", -L / 2 - 2, L / 2 + 2, 0.0, 0.15, -D / 2 - 11.0, -D / 2)       # forecourt kerb


@asset("hangar", "Hangar", "A maintenance hangar for one narrow-body airliner: 76 m clear across under a curved roof, with a 16 m high door of four leaves that slide out into steel door pockets.",
       "transport", jobs=60, depth_m=2.0, icon="warehouse",
       motion={"door-x": "the two leaves left of centre slide their own width (19 m) towards -X into the pocket",
               "door+x": "the two leaves right of centre slide their own width towards +X"})
def hangar(m):
    W, D, H, door = 80.0, 60.0, 16.0, 76.0
    m.box("cladding_silver", -W / 2, W / 2, 0.0, H + 2.0, -D / 2, D / 2 - 1.0)
    m.box("cladding_silver", -W / 2, -door / 2, 0.0, H + 2.0, D / 2 - 1.0, D / 2)
    m.box("cladding_silver", door / 2, W / 2, 0.0, H + 2.0, D / 2 - 1.0, D / 2)
    m.box("paint_grey", -door / 2, door / 2, H, H + 2.0, D / 2 - 1.0, D / 2)        # door head
    m.box("paint_black", -door / 2, door / 2, 0.05, H, D / 2 - 1.05, D / 2 - 1.0)   # the dark hall behind the open door
    # The curved roof across the depth.
    rise, n = 6.0, 6
    for i in range(n):
        za, zb = -D / 2 + D * i / n, -D / 2 + D * (i + 1) / n
        ya = H + 2.0 + rise * math.sin(math.pi * i / n)
        yb = H + 2.0 + rise * math.sin(math.pi * (i + 1) / n)
        p = [(-W / 2 - 0.5, ya, za), (W / 2 + 0.5, ya, za), (W / 2 + 0.5, yb, zb), (-W / 2 - 0.5, yb, zb)]
        m.solid("zinc", p + [(x, y + 0.5, z) for x, y, z in p], [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])
        for sx in (-1, 1):
            m.box("cladding_silver", sx * W / 2 - 0.2, sx * W / 2 + 0.2, H + 2.0, min(ya, yb), za, zb)
    # Door pockets: steel frames beyond the walls, where the outer leaves park.
    for sx in (-1, 1):
        x0, x1 = sorted((sx * door / 2, sx * (door / 2 + 2 * 19.0 + 0.5)))
        m.box("steel", x0, x1, H + 0.2, H + 1.2, D / 2 - 0.2, D / 2 + 1.6)
        for x in (x0 + 0.3, x1 - 0.3):
            m.box("steel", x - 0.3, x + 0.3, 0.0, H + 1.2, D / 2 + 0.9, D / 2 + 1.5)
    m.box("steel", -door / 2 - 38.5, door / 2 + 38.5, 0.0, 0.08, D / 2 + 0.1, D / 2 + 1.5)     # door track
    leaf = door / 4
    for i in range(4):
        x = -door / 2 + leaf * (i + 0.5)
        outer = i in (0, 3)
        z = D / 2 + (1.0 if outer else 0.4)
        d = m.child("door-x" if x < 0 else "door+x", (x, 0.0, z))
        d.box("cladding_silver", -leaf / 2, leaf / 2, 0.1, H, -0.2, 0.2)
        d.box("glass", -leaf / 2 + 1.0, leaf / 2 - 1.0, H - 3.0, H - 1.5, 0.2, 0.25)
    m.box("apron_concrete", -W / 2, W / 2, 0.0, 0.05, -D / 2, D / 2 - 1.0)


@asset("control-tower", "Control tower", "A 44 m air traffic control tower: an operations building at its foot, a round concrete shaft and the glazed cab leaning out for a clear view of the runway, with its antennas.",
       "transport", storeys=3, jobs=25, depth_m=3.0, icon="eye")
def control_tower(m):
    m.box("render_grey", -12.0, 8.0, 0.0, 8.0, -7.0, 7.0)                             # operations building
    windows_band(m, -11.0, 7.0, 4.6, 6.8, 7.0, bay=3.0)
    windows_band(m, -11.0, 7.0, 1.0, 3.2, 7.0, bay=3.0)
    m.frustum("concrete_light", 4.0, 0.0, 3.4, 3.0, 0.0, 33.0, seg=16)
    m.frustum("concrete", 4.0, 0.0, 4.2, 5.4, 33.0, 35.0, seg=8)                     # equipment floor
    m.frustum("glass", 4.0, 0.0, 5.0, 6.0, 35.0, 39.0, seg=8)                         # the cab, leaning out
    for i in range(8):
        a = 2 * math.pi * (i + 0.5) / 8
        m.beam("paint_black", (4.0 + 5.0 * math.cos(a), 35.0, 5.0 * math.sin(a)), (4.0 + 6.0 * math.cos(a), 39.0, 6.0 * math.sin(a)), 0.15)
    m.frustum("paint_white", 4.0, 0.0, 6.4, 5.2, 39.0, 40.0, seg=8)
    m.frustum("steel", 4.0, 0.0, 0.12, 0.08, 40.0, 44.0, seg=6)
    m.box("paint_white", 5.5, 6.5, 40.0, 41.2, -1.5, -0.5)                            # radar dome stand-in
    m.box("door", -3.0, -1.0, 0.0, 2.4, 7.0, 7.05)


@asset("airport-fire-station", "Airport fire station", "The airport's rescue and fire-fighting station: four tall bays for crash tenders opening onto the apron, crew quarters, and a watch room above with a view of the runway.",
       "service", storeys=2, jobs=30, depth_m=1.5, icon="flame")
def airport_fire_station(m):
    L, D, H = 48.0, 22.0, 9.0
    m.box("render_grey", -L / 2, L / 2, 0.0, H, -D / 2, D / 2)
    for i in range(4):
        x = -L / 2 + 6.0 + i * 8.0
        m.box("fire_red", x - 3.2, x + 3.2, 0.0, 6.0, D / 2, D / 2 + 0.06)            # bay doors
        m.box("glass", x - 2.6, x + 2.6, 3.8, 4.6, D / 2 + 0.06, D / 2 + 0.08)
        m.box("paint_grey", x - 3.6, x - 3.2, 0.0, 6.4, D / 2, D / 2 + 0.1)
    windows_band(m, L / 2 - 14.0, L / 2 - 1.0, 1.0, 2.6, D / 2, bay=2.0)
    windows_band(m, L / 2 - 14.0, L / 2 - 1.0, 5.6, 7.4, D / 2, bay=2.0)
    m.box("fire_red", -L / 2, L / 2, H - 0.8, H, D / 2, D / 2 + 0.12)
    # Watch room on the roof.
    m.box("render_grey", L / 2 - 10.0, L / 2 - 2.0, H, H + 4.0, -4.0, 4.0)
    windows_band(m, L / 2 - 10.0, L / 2 - 2.0, H + 1.0, H + 3.6, 4.0, bay=2.0)
    m.box("paint_white", L / 2 - 10.5, L / 2 - 1.5, H + 4.0, H + 4.4, -4.5, 4.5)
    m.box("concrete_light", -L / 2, L / 2, 0.0, 0.1, D / 2, D / 2 + 12.0)             # the apron in front of the bays


# ---------------------------------------------------------------- apron

@asset("jet-bridge", "Jet bridge", "A passenger boarding bridge: a rotunda on its column at the terminal's bridgehead and a 20 m tunnel on a wheeled drive leg, with the cab and its canopy that dock at an aircraft's front door.",
       "prop", depth_m=1.2, icon="plane-landing",
       motion={"slew": "the tunnel turns on its rotunda, about the column, towards the aircraft door"})
def jet_bridge(m):
    y = BRIDGEHEAD_Y
    m.frustum("paint_grey", 0.0, 0.0, 0.5, 0.5, 0.0, y - 0.5, seg=10)
    m.frustum("cladding_silver", 0.0, 0.0, 1.9, 1.9, y - 0.5, y + 3.0, seg=12)
    m.box("cladding_silver", -1.6, 1.6, y - 0.4, y + 3.0, -3.0, 0.0)                 # link to the bridgehead
    s = m.child("slew", (0.0, y - 0.4, 0.0))
    L = 20.0
    s.box("cladding_silver", -1.5, 1.5, 0.0, 3.0, 1.8, L)                              # tunnel
    s.box("glass", -1.55, 1.55, 1.2, 2.2, 3.0, L - 1.0)
    for z in range(4, int(L), 4):
        s.box("paint_grey", -1.6, 1.6, 0.0, 3.1, z - 0.1, z + 0.1)
    s.box("paint_grey", -2.0, 2.0, -0.2, 3.2, L, L + 2.5)                             # cab
    s.box("glass", -2.05, 2.05, 1.6, 2.8, L + 0.5, L + 2.4)
    s.box("rubber", -1.6, 1.6, 0.0, 3.0, L + 2.5, L + 3.1)                            # canopy bellows
    leg = L - 4.0
    for sx in (-1, 1):
        s.box("paint_grey", sx * 0.9 - 0.25, sx * 0.9 + 0.25, -(y - 1.0), 0.0, leg - 0.25, leg + 0.25)
    s.box("paint_grey", -1.6, 1.6, -(y - 0.4), -(y - 1.0), leg - 1.0, leg + 1.0)       # drive bogie
    for sx in (-1, 1):
        s.wheel("tyre", sx * 1.25, -(y - 0.4) + 0.4, leg, 0.4, 0.35)


@asset("windsock", "Windsock", "A windsock on a 6 m mast beside the runway: an orange and white striped cone on a swivelling hoop that turns with the wind.",
       "prop", depth_m=0.8, icon="wind",
       motion={"vane": "turns about the mast to point downwind (+Z downwind)"})
def windsock(m):
    m.box("concrete", -0.6, 0.6, 0.0, 0.2, -0.6, 0.6)
    m.frustum("marking_white", 0.0, 0.0, 0.09, 0.07, 0.2, 6.0, seg=8)
    v = m.child("vane", (0.0, 6.0, 0.0))
    v.tube("steel", (0.0, 0.0, 0.2), (0.0, 0.0, 0.35), 0.48, 0.48, seg=12)          # hoop
    n, length = 5, 3.6
    for i in range(n):
        za, zb = 0.35 + length * i / n, 0.35 + length * (i + 1) / n
        ra, rb = 0.45 - 0.25 * i / n, 0.45 - 0.25 * (i + 1) / n
        v.tube("sock_orange" if i % 2 == 0 else "marking_white", (0.0, -0.25 * i / n, za), (0.0, -0.25 * (i + 1) / n, zb), ra, rb, seg=10)


# ---------------------------------------------------------------- airships

AIRSHIP_NOSE_Y = 12.0   # height of a moored airship's nose (AirTourView: envelope centre 12 m above the mast foot)


@asset("airship-mast", "Airship mooring mast", "A 12 m mooring mast on a wheeled truck for a tourist airship: a red and white lattice tower with the nose cup at its head, and the circle of rail it turns on as the airship swings with the wind.",
       "prop", depth_m=1.0, icon="radio-tower")
def airship_mast(m):
    # The rail circle, 8 m across the middle, on sleepers.
    n, r = 24, 8.0
    for i in range(n):
        a0, a1 = 2 * math.pi * i / n, 2 * math.pi * (i + 1) / n
        m.beam("steel", (r * math.cos(a0), 0.28, r * math.sin(a0)), (r * math.cos(a1), 0.28, r * math.sin(a1)), 0.16)
        m.beam("concrete", ((r - 0.6) * math.cos(a0), 0.1, (r - 0.6) * math.sin(a0)), ((r + 0.6) * math.cos(a0), 0.1, (r + 0.6) * math.sin(a0)), 0.2)
    m.box("concrete", -2.2, 2.2, 0.0, 0.1, -2.2, 2.2)                              # pivot pad
    # The truck: a chassis on four wheels, the mast on it.
    m.box("paint_grey", -1.6, 1.6, 0.5, 1.2, -2.6, 2.6)
    for sx in (-1, 1):
        for z in (-1.8, 1.8):
            m.tube("tyre", (sx * 1.35, 0.45, z), (sx * 1.75, 0.45, z), 0.45, 0.45, seg=10)
    top = AIRSHIP_NOSE_Y - 0.8
    for sx in (-1, 1):
        for sz in (-1, 1):
            m.beam("marking_white", (sx * 1.2, 1.2, sz * 1.2), (sx * 0.4, top, sz * 0.4), 0.18)
    for i, y in enumerate((2.0, 4.0, 6.0, 8.0, 10.0)):
        h = 1.2 - 0.8 * (y - 1.2) / (top - 1.2) + 0.05
        m.box("marking_red" if i % 2 == 0 else "marking_white", -h, h, y - 0.15, y + 0.15, -h, h)   # bands of bracing
    for sz in (-1, 1):  # diagonals on two faces
        m.beam("paint_grey", (-1.1, 1.4, sz * 1.15), (0.9, 6.0, sz * 0.8), 0.1)
        m.beam("paint_grey", (0.9, 6.0, sz * 0.8), (-0.5, top, sz * 0.45), 0.1)
    # The head: a turntable and the nose cup facing the airship (+Z).
    m.box("marking_red", -0.6, 0.6, top, AIRSHIP_NOSE_Y + 0.6, -0.6, 0.6)
    m.tube("steel", (0.0, AIRSHIP_NOSE_Y, 0.4), (0.0, AIRSHIP_NOSE_Y, 1.0), 0.4, 1.4, seg=12)
    m.box("paint_grey", -0.15, 0.15, AIRSHIP_NOSE_Y + 0.6, AIRSHIP_NOSE_Y + 1.6, -0.15, 0.15)
    m.box("beacon_red", -0.2, 0.2, AIRSHIP_NOSE_Y + 1.6, AIRSHIP_NOSE_Y + 1.85, -0.2, 0.2)    # obstruction light


@asset("airship-hangar", "Airship hangar", "A 90 m hangar for a tourist airship under an arched roof, 25 m high: a 24 by 20 m door at the field end, its leaves folded back, and a band of skylights along each side.",
       "transport", depth_m=2.0, icon="warehouse")
def airship_hangar(m):
    W, D, wall, rise = 30.0, 90.0, 14.0, 10.5
    door_w, door_h = 24.0, 20.0
    m.box("cladding_silver", -W / 2, W / 2, 0.0, wall, -D / 2, D / 2)
    n = 8
    for i in range(n):
        xa, xb = -W / 2 + W * i / n, -W / 2 + W * (i + 1) / n
        ya = wall + rise * math.sin(math.pi * i / n)
        yb = wall + rise * math.sin(math.pi * (i + 1) / n)
        p = [(xa, ya, -D / 2 - 0.5), (xa, ya, D / 2 + 0.5), (xb, yb, D / 2 + 0.5), (xb, yb, -D / 2 - 0.5)]
        m.solid("zinc", p + [(x, y + 0.5, z) for x, y, z in p], [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])
        m.box("cladding_silver", xa, xb, wall, min(ya, yb), -D / 2, D / 2)       # gable infill under the arch
    for sx in (-1, 1):
        x = sx * W / 2
        m.box("glass", x - 0.05, x + 0.05, wall - 3.0, wall - 1.2, -D / 2 + 4.0, D / 2 - 4.0)   # skylight bands
        for z in range(-40, 41, 10):
            m.box("steel", x - 0.3, x + 0.3, 0.0, wall, z - 0.3, z + 0.3)        # portal frames
    # The door end (-Z, onto the field): the opening, its head, the leaves folded back.
    m.box("paint_black", -door_w / 2, door_w / 2, 0.05, door_h, -D / 2 - 0.05, -D / 2 + 0.2)
    m.box("paint_grey", -door_w / 2 - 0.5, door_w / 2 + 0.5, door_h, door_h + 1.2, -D / 2 - 0.4, -D / 2)
    for sx in (-1, 1):
        x0, x1 = sorted((sx * (door_w / 2), sx * (W / 2)))
        m.box("cladding_silver", x0, x1, 0.1, door_h, -D / 2 - 0.6, -D / 2 - 0.1)
    m.box("steel", -W / 2, W / 2, 0.0, 0.08, -D / 2 - 0.6, -D / 2 - 0.1)       # door track
    m.box("door", -1.0, 1.0, 0.0, 2.4, D / 2, D / 2 + 0.05)                     # crew door at the back


@asset("aircraft-stand", "Aircraft stand", "A concrete stand for one narrow-body airliner, 45 by 50 m: the yellow lead-in line and stop bar, the red safety lines that keep vehicles clear of the wingtips, and the stand number box.",
       "prop", depth_m=0.5, icon="plane-landing")
def aircraft_stand(m):
    W, D = 45.0, 50.0
    slab(m, "apron_concrete", -W / 2, W / 2, -D / 2, D / 2)
    y = 0.05
    paint(m, "marking_yellow", -0.075, 0.075, -D / 2 + 8.0, D / 2, y)                 # lead-in line
    paint(m, "marking_yellow", -3.0, 3.0, -D / 2 + 7.6, -D / 2 + 8.0, y)              # stop bar
    for sx in (-1, 1):                                                                # wingtip clearance lines
        x = sx * (W / 2 - 1.0)
        for z in range(int(-D / 2 + 1), int(D / 2 - 1), 4):
            paint(m, "marking_red", x - 0.1, x + 0.1, z, z + 2.5, y)
    paint(m, "marking_red", -W / 2 + 1.0, W / 2 - 1.0, -D / 2 + 3.0, -D / 2 + 3.2, y)   # equipment restraint line
    paint(m, "marking_yellow", -W / 2 + 2.0, -W / 2 + 6.0, -D / 2 + 4.0, -D / 2 + 7.0, y)   # stand number box
    paint(m, "paint_black", -W / 2 + 2.4, -W / 2 + 5.6, -D / 2 + 4.4, -D / 2 + 6.6, y + 0.005)


@asset("taxiway-section", "Taxiway section", "A 50 m straight of taxiway, 23 m wide with paved shoulders: the yellow centre line, double edge lines and blue edge lights.",
       "prop", depth_m=0.6, icon="route")
def taxiway_section(m):
    L, W, S = 50.0, 23.0, 7.5
    slab(m, "concrete_light", -L / 2, L / 2, -W / 2 - S, W / 2 + S, 0.04)
    slab(m, "runway_asphalt", -L / 2, L / 2, -W / 2, W / 2)
    y = 0.05
    paint(m, "marking_yellow", -L / 2, L / 2, -0.075, 0.075, y)
    for sz in (-1, 1):
        for off in (0.0, 0.3):
            z = sz * (W / 2 - 0.3 - off)
            paint(m, "marking_yellow", -L / 2, L / 2, z - 0.075, z + 0.075, y)
    for x in (-L / 2 + 5.0, 5.0):
        for sz in (-1, 1):
            edge_light(m, "light_blue", x, sz * (W / 2 + 1.0), 0.04)


def runway_base(m, L, W, S):
    slab(m, "concrete_light", -L / 2, L / 2, -W / 2 - S, W / 2 + S, 0.04)
    slab(m, "runway_asphalt", -L / 2, L / 2, -W / 2, W / 2)
    y = 0.05
    for sz in (-1, 1):
        z = sz * (W / 2 - 0.6)
        paint(m, "marking_white", -L / 2, L / 2, z - 0.45, z + 0.45, y)               # edge lines
        for x in (-L / 2 + 0.5, 0.5):
            edge_light(m, "light_white", x, sz * (W / 2 + 1.5), 0.04)


@asset("runway-section", "Runway section", "A 60 m straight of runway, 45 m wide with shoulders: the dashed white centre line, edge lines and white edge lights every 60 m.",
       "prop", depth_m=1.0, icon="plane-takeoff")
def runway_section(m):
    L, W, S = 60.0, 45.0, 7.5
    runway_base(m, L, W, S)
    paint(m, "marking_white", -L / 2 + 5.0, -L / 2 + 35.0, -0.45, 0.45)              # a 30 m stripe and 20 m gap
    paint(m, "marking_white", L / 2 - 5.0, L / 2, -0.45, 0.45)


@asset("runway-threshold", "Runway threshold", "The end of a runway, 60 m: the threshold bar and the piano-key stripes that mark where landing aircraft may touch down, with green threshold lights across the end.",
       "prop", depth_m=1.0, icon="plane-landing")
def runway_threshold(m):
    L, W, S = 60.0, 45.0, 7.5
    runway_base(m, L, W, S)
    x0 = -L / 2 + 6.0
    paint(m, "marking_white", x0 - 3.0, x0 - 1.2, -W / 2 + 1.0, W / 2 - 1.0)          # threshold bar
    n = 6
    for sz in (-1, 1):
        for i in range(n):
            z = sz * (3.0 + i * 3.6)
            paint(m, "marking_white", x0, x0 + 30.0, z - 0.9, z + 0.9)
    for i in range(12):
        z = -W / 2 + 1.5 + i * (W - 3.0) / 11
        edge_light(m, "light_green", -L / 2 + 0.6, z, 0.04)


if __name__ == "__main__":
    main([AIRPORTS], __doc__)
