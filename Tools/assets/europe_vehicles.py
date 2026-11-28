#!/usr/bin/env python3
"""Generates the base game's generic European vehicles, core.europe-vehicles.

    python3 Tools/assets/europe_vehicles.py [--out FOLDER] [--list]

Road, rail, water and air: cars, vans, lorries, buses, service vehicles,
bicycles, trams, metro and main-line trains, freight wagons, ships and
aircraft. True 1:1 scale from typical European dimensions (EU road limits:
2.55 m wide, 4 m high, 16.5 m articulated, 18.75 m bus); nothing copies a real
make or model. Each model's length runs along Z with the front facing +Z,
width along X; it stands with its wheels on y = 0 (rail vehicles on the rail
head, ships at the waterline, aircraft on their landing gear).
Deterministic, original work, MIT. See docs/ASSETS.md.
"""

import argparse
import math
import os
import shutil
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from lowpoly import Mesh, write_glb  # noqa: E402
from asset_dates import date_lines  # noqa: E402
from europe_starter import REPO, num, quote, write_metas  # noqa: E402

PACKAGE_ID = "core.europe-vehicles"
PACKAGE_VERSION = "1.4.0"
DEFAULT_OUT = os.path.join(REPO, "Assets", "StreamingAssets", "Packages", PACKAGE_ID)

VEHICLES = []


def vehicle(id, name, description, mode, speed, passengers=0, cargo=0.0):
    def wrap(fn):
        VEHICLES.append(dict(id=id, name=name, description=description, mode=mode, speed=speed,
                             passengers=passengers, cargo=cargo, build=fn))
        return fn
    return wrap


# =============================================================================
# Shared parts
# =============================================================================

def spin_wheel(m, mat, x, y, z, r, width, seg=10):
    """A wheel that turns: a child node called "wheel" at its axle centre
    (the game spins it about its X axis by the distance travelled), with a
    lighter cross on each face so the turning shows."""
    w = m.child("wheel", (x, y, z))
    w.tube(mat, (-width / 2, 0, 0), (width / 2, 0, 0), r, r, seg)
    hub = "steel" if mat == "tyre" else "paint_black"
    t = max(0.03, r * 0.16)
    w.box(hub, -width / 2 - 0.006, width / 2 + 0.006, -r * 0.62, r * 0.62, -t / 2, t / 2)
    w.box(hub, -width / 2 - 0.006, width / 2 + 0.006, -t / 2, t / 2, -r * 0.62, r * 0.62)


def wheels(m, w, axles, r, tyre_w=0.22, mat="tyre"):
    """Pairs of wheels at the given Z positions, track w (outer faces)."""
    for z in axles:
        for sx in (-1, 1):
            spin_wheel(m, mat, sx * (w / 2 - tyre_w / 2), r, z, r, tyre_w)


def door(m, face_x, zc, width, y0, y1, leaf="glass", frame="paint_grey"):
    """A sliding double door in a side face at x = face_x (its sign says which
    side): a dark doorway on the body, and two leaves flush with the side
    (at most 5 mm proud, so the vehicle keeps its legal width), child nodes
    "door-z" and "door+z" that the game slides apart along the body, each by
    its own width, while the vehicle stands at a stop. The right-hand side
    of a vehicle facing +Z is -x (glTF)."""
    s = 1 if face_x > 0 else -1
    x = abs(face_x)
    m.box("paint_black", s * (x - 0.03), s * (x + 0.002), y0, y1, zc - width / 2, zc + width / 2)
    half = width / 2
    h = (y1 - y0) / 2
    for sz, name in ((-1, "door-z"), (1, "door+z")):
        c = m.child(name, (s * x, (y0 + y1) / 2, zc + sz * half / 2))
        c.box(frame, s * -0.012, s * 0.0035, -h, h, -half / 2, half / 2)
        c.box(leaf, s * -0.01, s * 0.005, -h + 0.12, h - 0.15, -half / 2 + 0.07, half / 2 - 0.07)


def car(m, length, width, height, paint, rear="hatch", roof=None):
    """A car body: lower body, glasshouse and four wheels. rear: hatch, saloon or estate."""
    hl = length / 2
    r = 0.31
    sill, belt = 0.28, 0.92
    m.taper(paint, width, width, sill, belt, -hl, hl, -hl + 0.05, hl - 0.25)
    front_glass = hl - 1.05
    if rear == "hatch":
        back_b, back_t = -hl + 0.15, -hl + 0.35
    elif rear == "estate":
        back_b, back_t = -hl + 0.2, -hl + 0.3
    else:  # saloon: a boot behind the cabin
        back_b, back_t = -hl + 1.0, -hl + 1.4
        m.taper(paint, width, width - 0.1, belt, belt + 0.08, -hl + 0.05, -hl + 1.0, -hl + 0.1, -hl + 1.0)
    m.taper("glass", width - 0.1, width - 0.3, belt, height - 0.04, back_b, front_glass, back_t, front_glass - 0.9)
    m.taper(roof or paint, width - 0.3, width - 0.34, height - 0.04, height, back_t, front_glass - 0.9, back_t + 0.05, front_glass - 0.95)
    m.box("trim_white", -width / 2 + 0.1, -width / 2 + 0.3, 0.6, 0.72, hl - 0.03, hl + 0.01)
    m.box("trim_white", width / 2 - 0.3, width / 2 - 0.1, 0.6, 0.72, hl - 0.03, hl + 0.01)
    m.box("red_paint", -width / 2 + 0.08, -width / 2 + 0.3, 0.7, 0.82, -hl - 0.01, -hl + 0.03)
    m.box("red_paint", width / 2 - 0.3, width / 2 - 0.08, 0.7, 0.82, -hl - 0.01, -hl + 0.03)
    wheels(m, width, (-hl + 0.85, hl - 0.85), r, 0.21)


def cab(m, width, z0, z1, height, paint, low=0.5):
    """A lorry or bus cab, front at z1."""
    m.taper(paint, width, width, low, height, z0, z1, z0, z1 - 0.15)
    m.taper("glass", width - 0.1, width - 0.1, height * 0.55, height - 0.25, z1 - 0.2, z1 + 0.01, z1 - 0.32, z1 - 0.12)
    m.box("paint_black", -width / 2 + 0.05, width / 2 - 0.05, low - 0.05, low + 0.45, z1 - 0.02, z1 + 0.04)


def bus_body(m, z0, z1, paint, width=2.55, height=3.05, floor=0.35, front=True, rear=True, band="glass"):
    m.taper(paint, width, width - 0.05, floor, height, z0, z1, z0 + 0.05, z1 - 0.05)
    for sx in (-1, 1):
        x = sx * (width / 2 - 0.02)
        m.box(band, x - 0.025, x + 0.025, 1.15, 2.6, z0 + (0.4 if rear else 0.05), z1 - (1.6 if front else 0.05))
    if front:
        m.box("glass", -width / 2 + 0.1, width / 2 - 0.1, 0.9, height - 0.25, z1 - 0.04, z1 + 0.02)
        m.box("paint_black", -1.0, 1.0, height - 0.22, height - 0.05, z1 - 0.04, z1 + 0.03)  # destination display
    if rear:
        m.box("glass", -width / 2 + 0.3, width / 2 - 0.3, 1.9, height - 0.4, z0 - 0.02, z0 + 0.04)


def bogie(m, z, gauge_w=1.5, r=0.46, base=2.5):
    m.box("paint_black", -1.1, 1.1, 0.35, 0.85, z - base / 2 - 0.3, z + base / 2 + 0.3)
    for dz in (-base / 2, base / 2):
        for sx in (-1, 1):
            spin_wheel(m, "steel", sx * gauge_w / 2, r, z + dz, r, 0.14, seg=10)


def rail_body(m, z0, z1, paint, width=2.9, floor=1.1, height=3.9, cab_front=False, cab_rear=False, nose=0.0, windows="glass"):
    """A rail car body. nose > 0 tapers the front end (high-speed)."""
    zf = z1 - nose
    m.taper(paint, width, width - 0.25, floor, height, z0, zf, z0 + 0.1, zf - 0.1)
    if nose:
        m.taper(paint, width, 1.0, floor, height - 0.6, zf, z1, zf - 0.1, z1 - 0.3)
        m.taper("glass", width - 0.3, 1.2, 2.3, height - 0.35, zf - 0.1, zf + nose * 0.45, zf - 0.2, zf + nose * 0.15)
    for sx in (-1, 1):
        x = sx * (width / 2 - 0.02)
        m.box(windows, x - 0.04, x + 0.04, 1.9, 2.9, z0 + (2.6 if cab_rear else 1.0), zf - (2.6 if cab_front else 1.0))
    if cab_front and not nose:
        m.box("glass", -width / 2 + 0.25, width / 2 - 0.25, 2.2, height - 0.4, z1 - 0.06, z1 + 0.02)
    if cab_rear:
        m.box("glass", -width / 2 + 0.25, width / 2 - 0.25, 2.2, height - 0.4, z0 - 0.02, z0 + 0.06)


def pantograph(m, z, top, roof):
    m.box("paint_black", -0.5, 0.5, roof, roof + 0.15, z - 0.6, z + 0.6)
    m.beam("steel", (0, roof + 0.15, z - 0.5), (0, top - 0.1, z + 0.4), 0.06)
    m.beam("steel", (0, top - 0.1, z + 0.4), (0, top - 0.05, z - 0.1), 0.06)
    m.box("steel", -0.85, 0.85, top - 0.06, top, z - 0.15, z - 0.05)


# =============================================================================
# Road
# =============================================================================

@vehicle("hatchback", "Hatchback", "A small five-door family car, the commonest car on European streets.", "road", 180, passengers=4)
def hatchback(m):
    car(m, 4.06, 1.78, 1.46, "paint_teal", "hatch")


@vehicle("saloon", "Saloon car", "A mid-size four-door saloon with a separate boot.", "road", 210, passengers=4)
def saloon(m):
    car(m, 4.75, 1.83, 1.45, "paint_navy", "saloon")


@vehicle("estate", "Estate car", "A long-roofed estate car with room for luggage or a dog.", "road", 200, passengers=4)
def estate(m):
    car(m, 4.78, 1.83, 1.50, "paint_silver", "estate")


@vehicle("taxi", "Taxi", "A saloon in taxi livery with a roof sign.", "road", 190, passengers=4)
def taxi(m):
    car(m, 4.75, 1.83, 1.45, "yellow_paint", "saloon")
    m.box("paint_black", -0.3, 0.3, 1.45, 1.62, -0.9, -0.6)


@vehicle("robotaxi", "Robotaxi", "A self-driving electric car booked by app, with a lidar dome and cameras on the roof.", "road", 120, passengers=4)
def robotaxi(m):
    # Issue #423: no driver; the sensors on the roof are what tells it apart.
    car(m, 4.8, 1.9, 1.6, "paint_white", "estate")
    m.box("paint_black", -0.55, 0.55, 1.6, 1.68, -0.6, 0.7)  # sensor rack
    m.ellipsoid("paint_black", 0, 1.78, 0.05, 0.28, 0.12, 0.28, seg=8, rings=3)  # lidar
    for sx in (-1, 1):
        m.box("paint_teal", sx * 0.95 - 0.02, sx * 0.95 + 0.02, 0.45, 0.75, -1.8, 1.8)


@vehicle("police-car", "Police car", "A patrol estate car with a light bar and high-visibility markings.", "road", 210, passengers=3)
def police_car(m):
    car(m, 4.78, 1.83, 1.50, "paint_white", "estate")
    for sx in (-1, 1):
        m.box("blue_paint", sx * 0.915 - 0.02, sx * 0.915 + 0.02, 0.5, 0.75, -2.0, 2.0)
    m.box("blue_paint", -0.6, 0.6, 1.50, 1.62, -0.15, 0.15)


@vehicle("panel-van", "Panel van", "A large delivery van, 3.5 tonnes, for parcels and trades.", "road", 160, passengers=2, cargo=1.4)
def panel_van(m):
    L, W, H = 5.93, 2.02, 2.60
    hl = L / 2
    m.taper("paint_white", W, W - 0.08, 0.35, H, -hl, hl - 0.9, -hl + 0.02, hl - 1.3)
    m.taper("paint_white", W, W - 0.1, 0.35, 1.05, hl - 0.9, hl, hl - 0.9, hl - 0.15)
    m.taper("glass", W - 0.1, W - 0.2, 1.05, H - 0.2, hl - 0.9, hl - 0.4, hl - 1.3, hl - 1.25)
    wheels(m, W, (-hl + 1.1, hl - 0.75), 0.34, 0.22)


@vehicle("rigid-lorry", "Rigid lorry", "A two-axle box lorry for city deliveries, 18 tonnes.", "road", 90, passengers=1, cargo=9.0)
def rigid_lorry(m):
    L, W = 10.0, 2.55
    hl = L / 2
    cab(m, W, hl - 2.2, hl, 2.9, "paint_white")
    m.box("paint_grey", -0.5, 0.5, 0.55, 0.9, -hl + 0.4, hl - 2.2)  # chassis
    m.box("paint_white", -W / 2, W / 2, 1.0, 3.8, -hl, hl - 2.35)
    wheels(m, W, (-hl + 2.6, hl - 1.4), 0.5, 0.3)


@vehicle("articulated-lorry", "Articulated lorry", "A tractor unit and curtain-sided semi-trailer at the EU limit of 16.5 m, 40 tonnes.", "road", 90, passengers=1, cargo=25.0)
def articulated_lorry(m):
    L, W = 16.5, 2.55
    hl = L / 2
    cab(m, W, hl - 2.3, hl, 3.6, "blue_paint")
    m.taper("blue_paint", W - 0.2, W - 0.4, 3.6, 3.85, hl - 2.3, hl - 0.6, hl - 2.2, hl - 0.9)  # roof deflector
    m.box("paint_grey", -0.5, 0.5, 0.6, 1.0, hl - 5.5, hl - 2.3)
    m.box("paint_silver", -W / 2, W / 2, 1.2, 4.0, -hl, hl - 3.0)
    m.box("paint_grey", -W / 2, W / 2, 1.0, 1.2, -hl, hl - 3.0)
    wheels(m, W, (hl - 1.5, hl - 4.6, hl - 5.9), 0.5, 0.3)
    wheels(m, W, (-hl + 1.4, -hl + 2.7, -hl + 4.0), 0.5, 0.3)


@vehicle("city-bus", "City bus", "A 12 m low-floor city bus.", "road", 80, passengers=90)
def city_bus(m, side=-1):
    hl = 6.0
    bus_body(m, -hl, hl, "paint_teal")
    door(m, side * 1.275, hl - 1.2, 1.1, 0.35, 2.75)  # front door: open, its leaves stay on the body
    door(m, side * 1.275, -0.4, 1.25, 0.35, 2.75)
    wheels(m, 2.55, (-hl + 3.3, hl - 2.7), 0.5, 0.3)


@vehicle("articulated-bus", "Articulated bus", "An 18 m bendy bus for busy routes.", "road", 80, passengers=140)
def articulated_bus(m, side=-1):
    hl = 9.0
    bus_body(m, hl - 11.0, hl, "paint_teal", rear=False)
    m.box("rubber", -1.2, 1.2, 0.5, 2.9, hl - 11.6, hl - 11.0)
    bus_body(m, -hl, hl - 11.6, "paint_teal", front=False)
    door(m, side * 1.275, hl - 1.2, 1.1, 0.35, 2.75)
    for zc in (hl - 5.6, -hl + 3.6):
        door(m, side * 1.275, zc, 1.25, 0.35, 2.75)
    wheels(m, 2.55, (hl - 2.7, hl - 8.6, -hl + 2.2), 0.5, 0.3)


@vehicle("biarticulated-bus", "Bi-articulated bus", "A 24 m double-bendy bus with five doors, for bus rapid transit lines on their own busways.", "road", 70, passengers=190)
def biarticulated_bus(m, side=-1):
    # Three bodies and two joints: 9.4 + 0.6 + 6.6 + 0.6 + 6.8 = 24 m (issue #421).
    hl = 12.0
    bus_body(m, hl - 9.4, hl, "paint_orange", rear=False)
    m.box("rubber", -1.2, 1.2, 0.5, 2.9, hl - 10.0, hl - 9.4)
    bus_body(m, hl - 16.6, hl - 10.0, "paint_orange", front=False, rear=False)
    m.box("rubber", -1.2, 1.2, 0.5, 2.9, hl - 17.2, hl - 16.6)
    bus_body(m, -hl, hl - 17.2, "paint_orange", front=False)
    door(m, side * 1.275, hl - 1.2, 1.1, 0.35, 2.75)
    for zc in (hl - 6.0, hl - 13.3, -hl + 4.4, -hl + 1.6):
        door(m, side * 1.275, zc, 1.25, 0.35, 2.75)
    wheels(m, 2.55, (hl - 2.7, hl - 7.9, hl - 14.8, -hl + 2.4), 0.5, 0.3)


@vehicle("autonomous-shuttle", "Autonomous shuttle", "A 6 m self-driving electric shuttle with no driver's seat, for short loops and on-demand rides.", "road", 40, passengers=15)
def autonomous_shuttle(m, side=-1):
    # Issue #423: no cab, a body alike at both ends, sensors on the roof corners.
    L, W, H = 6.0, 2.1, 2.75
    hl = L / 2
    m.box("paint_white", -W / 2, W / 2, 0.3, H, -hl, hl)
    for z in (-hl - 0.01, hl - 0.04):
        m.box("glass", -W / 2 + 0.15, W / 2 - 0.15, 0.9, H - 0.25, z, z + 0.05)
    for sx in (-1, 1):
        x = sx * (W / 2 + 0.01)
        m.box("glass", x - 0.03, x + 0.03, 1.0, H - 0.3, -hl + 0.4, hl - 0.4)
    m.box("paint_teal", -W / 2 - 0.02, W / 2 + 0.02, 0.3, 0.7, -hl - 0.02, hl + 0.02)
    for sx in (-1, 1):
        for sz in (-1, 1):
            m.box("paint_black", sx * (W / 2 - 0.2) - 0.12, sx * (W / 2 - 0.2) + 0.12, H, H + 0.22, sz * (hl - 0.25) - 0.12, sz * (hl - 0.25) + 0.12)  # lidar
    door(m, side * (W / 2), 0.0, 1.3, 0.3, H - 0.3)
    wheels(m, W, (-hl + 1.1, hl - 1.1), 0.36, 0.22)


@vehicle("electric-midibus", "Electric midibus", "An 8.5 m battery-electric low-floor midibus for quiet urban lines and narrow streets.", "road", 70, passengers=55)
def electric_midibus(m, side=-1):
    hl = 4.25
    bus_body(m, -hl, hl, "paint_white", width=2.35, height=3.0)
    door(m, side * 1.175, hl - 1.1, 1.0, 0.35, 2.7)
    door(m, side * 1.175, -0.6, 1.1, 0.35, 2.7)
    for sx in (-1, 1):
        m.box("paint_teal", sx * 1.175 - 0.03, sx * 1.175 + 0.03, 0.45, 1.05, -hl + 0.1, hl - 0.1)
    m.box("paint_grey", -0.9, 0.9, 3.0, 3.25, -2.6, 1.0)  # roof battery pack
    wheels(m, 2.35, (-hl + 2.2, hl - 1.9), 0.45, 0.28)


@vehicle("electric-minibus", "Electric minibus", "A 7 m battery-electric minibus with a ramp, for low-demand lines to outlying neighbourhoods.", "road", 90, passengers=22)
def electric_minibus(m):
    L, W, H = 7.0, 2.05, 2.8
    hl = L / 2
    m.taper("paint_teal", W, W - 0.08, 0.32, H, -hl, hl - 0.9, -hl + 0.02, hl - 1.3)
    m.taper("paint_teal", W, W - 0.1, 0.32, 1.05, hl - 0.9, hl, hl - 0.9, hl - 0.15)
    m.taper("glass", W - 0.1, W - 0.2, 1.05, H - 0.2, hl - 0.9, hl - 0.4, hl - 1.3, hl - 1.25)
    for sx in (-1, 1):
        x = sx * (W / 2 - 0.02)
        m.box("glass", x - 0.03, x + 0.03, 1.2, 2.3, -hl + 0.4, hl - 1.5)
    m.box("paint_black", -0.7, 0.7, H - 0.25, H - 0.08, hl - 1.32, hl - 1.24)  # destination display
    m.box("glass", -W / 2 + 0.25, W / 2 - 0.25, 1.3, H - 0.35, -hl - 0.02, -hl + 0.03)
    wheels(m, W, (-hl + 1.5, hl - 0.8), 0.36, 0.22)


@vehicle("trolleybus", "Trolleybus", "A 12 m electric bus fed by two poles from overhead wires.", "road", 70, passengers=90)
def trolleybus(m, side=-1):
    hl = 6.0
    bus_body(m, -hl, hl, "paint_orange")
    door(m, side * 1.275, hl - 1.2, 1.1, 0.35, 2.75)  # front door: open, its leaves stay on the body
    door(m, side * 1.275, -0.4, 1.25, 0.35, 2.75)
    m.box("paint_grey", -0.8, 0.8, 3.05, 3.35, -1.0, 2.0)
    for x in (-0.3, 0.3):
        m.beam("paint_black", (x, 3.4, -1.0), (x, 3.95, -5.9), 0.07)
    wheels(m, 2.55, (-hl + 3.3, hl - 2.7), 0.5, 0.3)


@vehicle("coach", "Coach", "A 13 m high-floor touring coach with a luggage hold.", "road", 100, passengers=53)
def coach(m):
    hl, W, H = 6.5, 2.55, 3.7
    m.taper("paint_white", W, W - 0.1, 0.4, H, -hl, hl, -hl + 0.05, hl - 0.35)
    for sx in (-1, 1):
        m.box("glass", sx * (W / 2 - 0.02) - 0.025, sx * (W / 2 - 0.02) + 0.025, 1.9, 3.3, -hl + 0.6, hl - 0.6)
        m.box("paint_navy", sx * (W / 2 - 0.02) - 0.025, sx * (W / 2 - 0.02) + 0.025, 0.7, 1.6, -hl + 0.2, hl - 0.2)
    m.taper("glass", W - 0.1, W - 0.2, 1.1, H - 0.15, hl - 0.05, hl + 0.01, hl - 0.15, hl - 0.4)
    wheels(m, W, (-hl + 2.6, -hl + 4.0, hl - 2.8), 0.52, 0.3)


@vehicle("articulated-trolleybus", "Articulated trolleybus", "An 18 m bendy trolleybus fed by two poles from overhead wires, for busy wired routes.", "road", 70, passengers=145)
def articulated_trolleybus(m, side=-1):
    hl = 9.0
    bus_body(m, hl - 11.0, hl, "paint_orange", rear=False)
    m.box("rubber", -1.2, 1.2, 0.5, 2.9, hl - 11.6, hl - 11.0)
    bus_body(m, -hl, hl - 11.6, "paint_orange", front=False)
    door(m, side * 1.275, hl - 1.2, 1.1, 0.35, 2.75)
    for zc in (hl - 5.6, -hl + 3.6):
        door(m, side * 1.275, zc, 1.25, 0.35, 2.75)
    m.box("paint_grey", -0.8, 0.8, 3.05, 3.35, hl - 7.0, hl - 3.0)  # traction equipment on the front car's roof
    for x in (-0.3, 0.3):
        m.beam("paint_black", (x, 3.4, hl - 7.0), (x, 3.95, hl - 11.9), 0.07)
    wheels(m, 2.55, (hl - 2.7, hl - 8.6, -hl + 2.2), 0.5, 0.3)


@vehicle("double-deck-coach", "Double-deck coach", "A 14 m three-axle double-deck coach with a luggage hold, for the busiest intercity routes.", "road", 100, passengers=80)
def double_deck_coach(m):
    hl, W, H = 6.9, 2.55, 4.0
    m.taper("paint_white", W, W - 0.1, 0.4, H, -hl, hl, -hl + 0.05, hl - 0.25)
    for sx in (-1, 1):
        x = sx * (W / 2 - 0.02)
        m.box("glass", x - 0.025, x + 0.025, 1.45, 2.3, -hl + 0.6, hl - 1.2)  # lower deck
        m.box("glass", x - 0.025, x + 0.025, 2.75, 3.7, -hl + 0.5, hl - 0.5)  # upper deck
        m.box("paint_navy", x - 0.025, x + 0.025, 0.6, 1.3, -hl + 0.2, hl - 0.2)
    m.taper("glass", W - 0.1, W - 0.2, 1.1, 2.3, hl - 0.05, hl + 0.01, hl - 0.1, hl - 0.2)
    m.taper("glass", W - 0.1, W - 0.2, 2.7, H - 0.15, hl - 0.2, hl - 0.14, hl - 0.25, hl - 0.4)
    wheels(m, W, (-hl + 2.6, -hl + 4.0, hl - 2.8), 0.52, 0.3)


@vehicle("fire-engine", "Fire engine", "A pumping appliance with a crew cab, ladder and 2 000 litres of water.", "road", 100, passengers=5, cargo=2.0)
def fire_engine(m):
    L, W = 8.5, 2.5
    hl = L / 2
    cab(m, W, hl - 2.8, hl, 3.0, "red_paint")
    m.box("red_paint", -W / 2, W / 2, 0.7, 3.1, -hl, hl - 2.9)
    for sx in (-1, 1):
        m.box("paint_silver", sx * W / 2 - 0.03, sx * W / 2 + 0.03, 0.9, 2.8, -hl + 0.3, hl - 3.1)
    for x in (-0.45, 0.45):
        m.box("aluminium", x - 0.05, x + 0.05, 3.15, 3.25, -hl - 0.2, hl - 0.6)
    for z in range(9):
        zz = -hl - 0.1 + z * 0.75
        m.box("aluminium", -0.45, 0.45, 3.15, 3.22, zz - 0.03, zz + 0.03)
    m.box("blue_paint", -0.8, 0.8, 3.0, 3.12, hl - 0.9, hl - 0.6)
    wheels(m, W, (-hl + 2.0, hl - 1.5), 0.5, 0.3)


@vehicle("ambulance", "Ambulance", "A box-bodied emergency ambulance in high-visibility livery.", "road", 130, passengers=2)
def ambulance(m):
    L, W = 6.5, 2.2
    hl = L / 2
    cab(m, W - 0.15, hl - 1.6, hl, 2.4, "yellow_paint", low=0.45)
    m.box("yellow_paint", -W / 2, W / 2, 0.5, 2.8, -hl, hl - 1.6)
    for sx in (-1, 1):
        m.box("awning_green", sx * W / 2 - 0.02, sx * W / 2 + 0.02, 1.0, 1.35, -hl + 0.1, hl - 1.7)
    m.box("blue_paint", -0.9, 0.9, 2.8, 2.9, hl - 1.8, hl - 1.6)
    wheels(m, W, (-hl + 1.4, hl - 0.85), 0.38, 0.24)


@vehicle("refuse-truck", "Refuse lorry", "A three-axle refuse collection lorry with a rear loader.", "road", 80, passengers=3, cargo=11.0)
def refuse_truck(m):
    L, W = 10.0, 2.55
    hl = L / 2
    cab(m, W, hl - 2.2, hl, 3.0, "paint_white")
    m.taper("awning_green", W, W - 0.3, 0.9, 3.6, -hl + 1.6, hl - 2.4, -hl + 1.7, hl - 2.6)
    m.taper("paint_grey", W, W - 0.2, 0.6, 3.2, -hl, -hl + 1.6, -hl + 0.3, -hl + 1.6)
    wheels(m, W, (-hl + 2.6, -hl + 3.9, hl - 1.4), 0.5, 0.3)


@vehicle("hearse", "Hearse", "A long-wheelbase estate hearse with a raised, glazed rear compartment for the coffin.", "road", 170, passengers=2)
def hearse(m):
    L, W = 5.9, 1.88
    hl = L / 2
    car(m, L, W, 1.50, "paint_black", "estate")
    # The raised rear compartment, from the B-pillar back, a little taller than the cab.
    m.taper("paint_black", W - 0.04, W - 0.12, 0.9, 1.8, -hl + 0.1, 0.5, -hl + 0.25, 0.35)
    m.box("glass", -W / 2 + 0.03, W / 2 - 0.03, 1.0, 1.58, -hl + 1.0, 0.25)  # side glass, curtained at the top
    m.box("trim_white", -W / 2 + 0.025, W / 2 - 0.025, 1.5, 1.6, -hl + 1.0, 0.25)
    m.taper("glass", 1.4, 1.4, 1.0, 1.62, -hl + 0.087, -hl + 0.217, -hl + 0.19, -hl + 0.32)  # tailgate window, raked with the back
    for sx in (-1, 1):
        x = sx * (W / 2 - 0.01)
        m.beam("steel", (x, 1.1, -hl + 0.35), (x, 1.5, -hl + 0.85), 0.04)  # landau bars on the blind rear quarters
        m.box("steel", x - 0.015, x + 0.015, 0.84, 0.89, -hl + 0.2, hl - 0.4)  # chrome waist strip


@vehicle("tank-lorry", "Tank lorry", "A three-axle rigid tanker for fuels and other liquids, 26 tonnes, with orange hazard plates.", "road", 90, passengers=1, cargo=16.0)
def tank_lorry(m):
    L, W = 10.0, 2.55
    hl = L / 2
    cab(m, W, hl - 2.2, hl, 3.0, "paint_white")
    m.box("paint_grey", -0.5, 0.5, 0.55, 0.95, -hl + 0.3, hl - 2.2)  # chassis
    yc, r = 2.15, 1.15
    m.tube("paint_silver", (0, yc, -hl + 0.45), (0, yc, hl - 2.7), r, r, seg=12)
    m.tube("paint_silver", (0, yc, -hl + 0.45), (0, yc, -hl + 0.1), r, r * 0.75, seg=12)  # dished ends
    m.tube("paint_silver", (0, yc, hl - 2.7), (0, yc, hl - 2.4), r, r * 0.75, seg=12)
    m.box("paint_grey", -0.45, 0.45, yc + r - 0.05, yc + r + 0.08, -hl + 0.6, hl - 2.9)  # walkway
    for z in (-2.6, -0.4, 1.8):
        m.box("paint_grey", -0.3, 0.3, yc + r, yc + r + 0.2, z - 0.3, z + 0.3)  # manlids
    m.box("paint_grey", -W / 2 + 0.05, W / 2 - 0.05, 0.6, 1.2, -hl + 0.05, -hl + 1.3)  # hose and pump cabinet
    m.box("paint_orange", -0.2, 0.2, 0.75, 1.05, -hl + 0.02, -hl + 0.06)  # hazard plates, rear and front
    m.box("paint_orange", -0.2, 0.2, 0.55, 0.8, hl + 0.01, hl + 0.04)
    for sx in (-1, 1):
        m.box("paint_grey", sx * (W / 2 - 0.08) - 0.04, sx * (W / 2 - 0.08) + 0.04, 0.9, 1.05, -hl + 1.3, hl - 2.3)  # side guard
    wheels(m, W, (-hl + 2.0, -hl + 3.35, hl - 1.4), 0.5, 0.3)


@vehicle("bicycle", "Bicycle", "An upright town bicycle.", "road", 25)
def bicycle(m):
    r = 0.35
    for z in (-0.53, 0.53):
        spin_wheel(m, "tyre", 0, r, z, r, 0.04, seg=14)
    seat, bars = (0, 0.95, -0.2), (0, 1.0, 0.42)
    crank = (0, 0.3, -0.05)
    m.beam("blue_paint", (0, r, -0.53), crank, 0.035)
    m.beam("blue_paint", crank, (0, 0.85, -0.18), 0.04)
    m.beam("blue_paint", crank, (0, 0.85, 0.38), 0.04)
    m.beam("blue_paint", (0, 0.85, -0.18), (0, r, -0.53), 0.03)
    m.beam("steel", (0, r, 0.53), bars, 0.035)
    m.box("paint_black", -0.1, 0.1, 0.95, 1.0, -0.32, -0.08)
    m.beam("paint_black", (-0.3, 1.02, 0.4), (0.3, 1.02, 0.4), 0.03)


@vehicle("motorcycle", "Motorcycle", "A mid-size road motorcycle.", "road", 180, passengers=1)
def motorcycle(m):
    r = 0.32
    for z in (-0.72, 0.72):
        spin_wheel(m, "tyre", 0, r, z, r, 0.16, seg=12)
    m.taper("paint_black", 0.35, 0.3, 0.35, 0.75, -0.4, 0.45, -0.3, 0.35)  # engine
    m.taper("red_paint", 0.38, 0.28, 0.75, 1.0, -0.2, 0.5, -0.1, 0.35)  # tank
    m.box("paint_black", -0.15, 0.15, 0.8, 0.9, -0.75, -0.2)  # seat
    m.beam("steel", (0, r, 0.72), (0, 1.05, 0.5), 0.06)
    m.beam("paint_black", (-0.38, 1.05, 0.48), (0.38, 1.05, 0.48), 0.035)


# =============================================================================
# Rail
# =============================================================================

@vehicle("tram", "Tram", "A 30 m low-floor tram in three sections, on standard-gauge street track.", "rail", 70, passengers=200)
def tram(m):
    W, H = 2.65, 3.4
    sections = [(5.0, 15.0), (-5.0, 5.0), (-15.0, -5.0)]
    for i, (z0, z1) in enumerate(sections):
        m.taper("paint_white", W, W - 0.15, 0.3, H, z0 + 0.15, z1 - 0.15, z0 + 0.2, z1 - 0.2)
        for sx in (-1, 1):
            m.box("glass", sx * W / 2 - 0.03, sx * W / 2 + 0.03, 0.9, 2.8, z0 + 0.6, z1 - 0.6)
            m.box("awning_red", sx * W / 2 - 0.03, sx * W / 2 + 0.03, 0.35, 0.7, z0 + 0.2, z1 - 0.2)
        for z in (z0 + 2.0, z1 - 2.0) if i != 1 else ():
            for sx in (-1, 1):
                spin_wheel(m, "steel", sx * 0.72, 0.33, z, 0.33, 0.12)
    for zc in (11.0, 0.0, -11.0):
        for sx in (-1, 1):
            door(m, sx * W / 2, zc, 1.3, 0.32, 2.65)
    m.taper("glass", W - 0.3, W - 0.6, 0.9, 3.1, 14.85, 15.0, 14.6, 14.75)
    m.taper("glass", W - 0.3, W - 0.6, 0.9, 3.1, -15.0, -14.85, -14.75, -14.6)
    pantograph(m, 0.0, 3.9, H)


def heritage_tram(m, L, W, gauge_mm, lower, upper, bogies=False, roof_h=3.25):
    """A single-car, double-ended heritage-style tram with a trolley pole: a
    painted dash below a band of windows, a raised roof, a headlamp and
    windscreen at each end. Two axles on one truck, or two bogies."""
    hl = L / 2
    track = gauge_mm / 1000.0
    m.box("paint_black", -W / 2 + 0.15, W / 2 - 0.15, 0.45, 0.78, -hl + 0.4, hl - 0.4)  # underframe
    # Dash and window band, the ends rounded off a little.
    m.taper(lower, W, W, 0.78, 1.75, -hl + 0.15, hl - 0.15, -hl, hl)
    m.taper(upper, W - 0.05, W - 0.12, 1.75, 2.85, -hl, hl, -hl + 0.1, hl - 0.1)
    for sx in (-1, 1):
        x = sx * (W / 2 - 0.05)
        m.box("glass", x - 0.04, x + 0.04, 1.85, 2.7, -hl + 1.6, hl - 1.6)
        n = max(2, int((L - 3.2) / 1.0))
        for i in range(n + 1):  # window pillars
            z = -hl + 1.6 + i * (L - 3.2) / n
            m.box(upper, x - 0.06, x + 0.06, 1.8, 2.8, z - 0.05, z + 0.05)
        m.box("trim_white", x - 0.05, x + 0.05, 1.68, 1.75, -hl + 0.2, hl - 0.2)  # waist rail
    for sz in (-1, 1):
        z = sz * hl
        m.box("glass", -W / 2 + 0.3, W / 2 - 0.3, 1.85, 2.7, z - 0.06 if sz > 0 else z, z if sz > 0 else z + 0.06)
        m.box("trim_white", -0.14, 0.14, 1.2, 1.42, z - 0.02 if sz > 0 else z - 0.04, z + 0.04 if sz > 0 else z + 0.02)  # headlamp
        m.box("paint_black", -W / 2 + 0.2, W / 2 - 0.2, 0.5, 0.62, z - 0.05 if sz > 0 else z - 0.15, z + 0.15 if sz > 0 else z + 0.05)  # fender
        for sx in (-1, 1):  # boarding step at the right-hand front of each end
            m.box("paint_black", sx * W / 2 - 0.15, sx * W / 2 + 0.05, 0.38, 0.45, z - sz * 1.45 - 0.45, z - sz * 1.45 + 0.45)
    # Roof: letterboard, a cambered roof and a raised clerestory along the middle.
    m.box(upper, -W / 2 + 0.06, W / 2 - 0.06, 2.85, 3.0, -hl + 0.1, hl - 0.1)
    m.taper("paint_grey", W - 0.1, W - 0.6, 3.0, roof_h - 0.12, -hl + 0.1, hl - 0.1, -hl + 0.3, hl - 0.3)
    m.box("paint_grey", -W / 4, W / 4, roof_h - 0.12, roof_h, -hl + 1.2, hl - 1.2)
    # Trolley pole, trailing towards the back and up to the wire.
    m.box("paint_black", -0.35, 0.35, roof_h, roof_h + 0.18, 0.6, 1.4)
    m.beam("paint_black", (0, roof_h + 0.18, 1.0), (0, 5.0, -hl + 0.6), 0.06)
    m.box("steel", -0.06, 0.06, 4.95, 5.05, -hl + 0.45, -hl + 0.75)
    r = 0.34
    if bogies:
        for z in (-hl + 3.0, hl - 3.0):
            bogie(m, z, track, r, 1.8)
    else:
        m.box("paint_black", -W / 2 + 0.3, W / 2 - 0.3, 0.3, 0.55, -2.0, 2.0)  # truck frame
        for z in (-1.5, 1.5):
            for sx in (-1, 1):
                spin_wheel(m, "steel", sx * track / 2, r, z, r, 0.12)


@vehicle("heritage-tram", "Heritage tram", "A 9 m single-car, two-axle tram with a trolley pole and open-feel wooden interior, on standard-gauge street track.", "rail", 40, passengers=50)
def heritage_tram_std(m):
    heritage_tram(m, 9.0, 2.35, 1435, "red_paint", "paint_white")


@vehicle("hill-tram", "Hill tram", "A compact 8.4 m two-axle tram for steep, narrow old-town streets and tight curves, on metre-gauge track.", "rail", 35, passengers=58)
def hill_tram(m):
    heritage_tram(m, 8.4, 2.2, 1000, "yellow_paint", "paint_white")


@vehicle("heritage-streetcar", "Heritage streetcar", "A 14 m single-car, double-ended streetcar on two bogies, the long avenue type, on standard-gauge track.", "rail", 50, passengers=92)
def heritage_streetcar(m):
    heritage_tram(m, 14.2, 2.6, 1435, "green_paint", "green_paint", bogies=True, roof_h=3.55)


@vehicle("metro-car", "Metro car", "One 18 m car of an underground metro train.", "rail", 90, passengers=150)
def metro_car(m):
    rail_body(m, -9.0, 9.0, "paint_silver", width=2.8, floor=1.0, height=3.55, cab_front=True)
    for sx in (-1, 1):
        for z in (-5.5, -1.8, 1.8, 5.5):
            door(m, sx * 1.4, z, 1.3, 1.0, 2.95, leaf="paint_silver")
    m.box("yellow_paint", -1.2, 1.2, 1.1, 1.5, 8.97, 9.03)
    bogie(m, -6.0, 1.435, 0.42, 2.2)
    bogie(m, 6.0, 1.435, 0.42, 2.2)


@vehicle("commuter-train-car", "Commuter train car", "The driving car of a double-ended electric suburban train, 25 m.", "rail", 160, passengers=180)
def commuter_train_car(m):
    rail_body(m, -12.5, 12.5, "paint_white", cab_front=True, height=3.95)
    for sx in (-1, 1):
        m.box("blue_paint", sx * 1.45 - 0.03, sx * 1.45 + 0.03, 1.2, 1.7, -12.4, 12.4)
        for z in (-6.0, 4.0):
            door(m, sx * 1.45, z, 1.4, 1.15, 3.1)
    m.box("yellow_paint", -1.3, 1.3, 1.3, 2.0, 12.47, 12.53)
    pantograph(m, -8.0, 4.6, 3.95)
    bogie(m, -9.0)
    bogie(m, 9.0)


@vehicle("high-speed-power-car", "High-speed power car", "The streamlined leading car of a high-speed trainset, 320 km/h.", "rail", 320)
def high_speed_power_car(m):
    rail_body(m, -10.0, 10.0, "paint_white", nose=7.0, height=3.9, windows="paint_white")
    for sx in (-1, 1):
        m.box("awning_red", sx * 1.45 - 0.03, sx * 1.45 + 0.03, 1.3, 1.8, -9.9, 2.8)
    pantograph(m, -6.0, 4.5, 3.9)
    bogie(m, -7.0, 1.435, 0.46, 3.0)
    bogie(m, 4.5, 1.435, 0.46, 3.0)


@vehicle("high-speed-coach", "High-speed coach", "An intermediate passenger coach of a high-speed trainset.", "rail", 320, passengers=60)
def high_speed_coach(m):
    rail_body(m, -13.0, 13.0, "paint_white", height=3.9)
    for sx in (-1, 1):
        m.box("awning_red", sx * 1.45 - 0.03, sx * 1.45 + 0.03, 1.3, 1.8, -12.9, 12.9)
    bogie(m, -9.5, 1.435, 0.46, 3.0)
    bogie(m, 9.5, 1.435, 0.46, 3.0)


@vehicle("electric-locomotive", "Electric locomotive", "A four-axle mainline electric locomotive for passenger or freight trains.", "rail", 200)
def electric_locomotive(m):
    rail_body(m, -9.5, 9.5, "awning_red", width=3.0, height=4.0, cab_front=True, cab_rear=True, windows="paint_grey")
    for sx in (-1, 1):
        m.box("paint_grey", sx * 1.5 - 0.04, sx * 1.5 + 0.04, 2.0, 3.2, -6.0, 6.0)
    pantograph(m, -5.0, 4.7, 4.0)
    pantograph(m, 5.0, 4.7, 4.0)
    bogie(m, -5.5, 1.435, 0.62, 2.6)
    bogie(m, 5.5, 1.435, 0.62, 2.6)


@vehicle("container-wagon", "Container flat wagon", "A 60 ft flat wagon carrying a 40 ft and a 20 ft container.", "rail", 120, cargo=60.0)
def container_wagon(m):
    m.box("paint_grey", -1.4, 1.4, 1.0, 1.2, -9.85, 9.85)
    m.box("blue_paint", -1.22, 1.22, 1.2, 3.79, -8.6, 3.59)  # 40 ft, 12.19 m
    m.box("paint_orange", -1.22, 1.22, 1.2, 3.79, 3.8, 9.86)  # 20 ft, 6.06 m
    bogie(m, -7.5, 1.435, 0.46, 1.8)
    bogie(m, 7.5, 1.435, 0.46, 1.8)


@vehicle("tank-wagon", "Tank wagon", "A bogie tank wagon for fuels or chemicals.", "rail", 100, cargo=60.0)
def tank_wagon(m):
    m.box("paint_black", -1.3, 1.3, 1.0, 1.25, -8.0, 8.0)
    m.tube("paint_black", (0, 2.6, -7.6), (0, 2.6, 7.6), 1.5, 1.5, seg=12)
    for z in (-7.6, 7.6):
        m.tube("paint_black", (0, 2.6, z), (0, 2.6, z + (0.35 if z > 0 else -0.35)), 1.5, 1.1, seg=12)
    m.box("paint_grey", -0.5, 0.5, 4.1, 4.3, -0.5, 0.5)
    bogie(m, -5.5, 1.435, 0.46, 1.8)
    bogie(m, 5.5, 1.435, 0.46, 1.8)


@vehicle("hopper-wagon", "Hopper wagon", "An open bogie hopper wagon for aggregates, coal or grain.", "rail", 100, cargo=65.0)
def hopper_wagon(m):
    m.box("paint_grey", -1.3, 1.3, 1.0, 1.25, -7.0, 7.0)
    m.taper("paint_orange", 2.2, 3.0, 1.25, 4.0, -5.5, 5.5, -6.9, 6.9)
    m.taper("paint_orange", 1.0, 2.2, 0.6, 1.25, -2.5, 2.5, -5.5, 5.5)
    bogie(m, -5.0, 1.435, 0.46, 1.8)
    bogie(m, 5.0, 1.435, 0.46, 1.8)


# =============================================================================
# Water
# =============================================================================

def prism(m, mat, bottom, top):
    """A solid between two polygons with the same number of corners."""
    n = len(bottom)
    faces = [tuple(range(n)), tuple(range(n, 2 * n))] + [(i, (i + 1) % n, n + (i + 1) % n, n + i) for i in range(n)]
    m.solid(mat, list(bottom) + list(top), faces)


def hull(m, length, beam, draft, freeboard, paint, bottom="hull_red", bow=0.22):
    """A ship's hull from keel (y = -draft) to deck (y = freeboard), bow at +Z."""
    hl = length / 2
    zb = hl - length * bow
    b2, k2 = beam / 2, beam * 0.375
    m.taper(bottom, beam * 0.75, beam, -draft, 0.0, -hl + 2.0, zb, -hl, zb)
    m.taper(paint, beam, beam, 0.0, freeboard, -hl, zb, -hl, zb)
    prism(m, bottom, [(-k2, -draft, zb), (k2, -draft, zb), (0, -draft, hl - 4.0)], [(-b2, 0, zb), (b2, 0, zb), (0, 0, hl - 1.0)])
    prism(m, paint, [(-b2, 0, zb), (b2, 0, zb), (0, 0, hl - 1.0)], [(-b2, freeboard, zb), (b2, freeboard, zb), (0, freeboard, hl)])


@vehicle("ro-pax-ferry", "Ro-pax ferry", "A 110 m roll-on roll-off passenger ferry for cars, lorries and foot passengers.", "water", 39, passengers=800, cargo=1500.0)
def ro_pax_ferry(m):
    L, B = 110.0, 20.0
    hl = L / 2
    hull(m, L, B, 5.2, 9.0, "paint_white", "hull_navy")
    m.box("paint_navy", -B / 2 - 0.02, B / 2 + 0.02, 6.0, 7.0, -hl, hl - 25.0)
    for i, (z0, z1) in enumerate(((-hl + 6.0, hl - 22.0), (-hl + 14.0, hl - 26.0), (-hl + 24.0, hl - 30.0))):
        y = 9.0 + i * 3.0
        m.box("paint_white", -B / 2 + 0.5 + i, B / 2 - 0.5 - i, y, y + 3.0, z0, z1)
        for sx in (-1, 1):
            m.box("glass", sx * (B / 2 - 0.5 - i) - 0.05, sx * (B / 2 - 0.5 - i) + 0.05, y + 1.0, y + 2.2, z0 + 1.0, z1 - 1.0)
    m.box("glass", -B / 2 + 2.5, B / 2 - 2.5, 16.0, 17.5, hl - 30.05, hl - 29.9)  # bridge windows
    m.taper("paint_navy", 3.5, 3.0, 18.0, 24.0, -20.0, -13.0, -19.5, -14.5)  # funnel
    m.box("aluminium", -6.0, 6.0, 9.0, 11.5, -hl, -hl + 0.5)  # stern door


@vehicle("container-feeder", "Container feeder ship", "A 140 m feeder ship carrying containers between ports.", "water", 33, cargo=12000.0)
def container_feeder(m):
    L, B = 140.0, 23.0
    hl = L / 2
    hull(m, L, B, 8.5, 6.0, "paint_grey", "hull_red", bow=0.15)
    colours = ["blue_paint", "paint_orange", "awning_red", "awning_green", "paint_white", "paint_silver"]
    k = 0
    for bay in range(8):
        z0 = -hl + 26.0 + bay * 12.6
        if z0 + 12.2 > hl - 21.0:
            break
        for row in range(4):
            for tier in range(3):
                x0 = -B / 2 + 1.5 + row * 5.0
                m.box(colours[k % len(colours)], x0, x0 + 4.9, 6.0 + tier * 2.6, 6.0 + tier * 2.6 + 2.59, z0, z0 + 12.19)
                k += 1
    m.box("paint_white", -B / 2 + 1.0, B / 2 - 1.0, 6.0, 20.0, -hl + 6.0, -hl + 18.0)
    m.box("glass", -B / 2 + 1.0, B / 2 - 1.0, 17.5, 19.0, -hl + 17.95, -hl + 18.1)
    m.box("paint_white", -B / 2, B / 2, 20.0, 20.5, -hl + 12.0, -hl + 18.5)  # bridge wings
    m.taper("paint_black", 3.0, 2.5, 20.0, 28.0, -hl + 6.5, -hl + 10.5, -hl + 7.0, -hl + 10.0)


@vehicle("fishing-trawler", "Fishing trawler", "A 22 m stern trawler with a wheelhouse and gantry.", "water", 20, passengers=0, cargo=40.0)
def fishing_trawler(m):
    L, B = 22.0, 7.0
    hl = L / 2
    hull(m, L, B, 3.0, 2.2, "blue_paint", "hull_red", bow=0.3)
    m.box("paint_white", -2.2, 2.2, 2.2, 5.0, 0.0, 4.5)
    m.box("glass", -2.0, 2.0, 4.0, 4.7, 4.45, 4.55)
    m.box("paint_white", -2.4, 2.4, 5.0, 5.2, -0.2, 4.7)
    m.box("steel", -0.12, 0.12, 5.2, 9.0, 2.0, 2.24)  # mast
    for sx in (-1, 1):
        m.box("paint_orange", sx * 3.0 - 0.12, sx * 3.0 + 0.12, 2.2, 6.5, -hl + 1.0, -hl + 1.3)
    m.box("paint_orange", -3.1, 3.1, 6.3, 6.6, -hl + 0.9, -hl + 1.4)


def small_hull(m, length, beam, draft, freeboard, paint, bottom="hull_red", bow=0.25):
    """A small craft's hull, keel (y = -draft) to deck (y = freeboard), bow at
    +Z, its pointed bow in proportion to its length (hull() suits ships)."""
    hl = length / 2
    zb = hl - length * bow
    b2, k2 = beam / 2, beam * 0.275
    m.taper(bottom, beam * 0.55, beam, -draft, 0.0, -hl + length * 0.04, zb, -hl, zb)
    m.taper(paint, beam, beam, 0.0, freeboard, -hl, zb, -hl, zb)
    tip = hl - length * 0.03
    prism(m, bottom, [(-k2, -draft, zb), (k2, -draft, zb), (0, -draft, zb + (tip - zb) * 0.55)], [(-b2, 0, zb), (b2, 0, zb), (0, 0, tip)])
    prism(m, paint, [(-b2, 0, zb), (b2, 0, zb), (0, 0, tip)], [(-b2, freeboard, zb), (b2, freeboard, zb), (0, freeboard, hl)])


def lifeboat(m, x, y, zc, length, width):
    """A covered lifeboat hanging in its davits, its keel at y."""
    h = length / 2
    m.taper("paint_orange", width * 0.6, width, y, y + width * 0.35, zc - h + 0.6, zc + h - 0.6, zc - h, zc + h, cx=x)
    m.taper("paint_white", width, width * 0.7, y + width * 0.35, y + width * 0.75, zc - h, zc + h, zc - h + 0.8, zc + h - 0.8, cx=x)
    for dz in (-h + 1.0, h - 1.0):
        m.box("paint_grey", x - 0.12, x + 0.12, y + width * 0.75, y + width * 0.95, zc + dz - 0.15, zc + dz + 0.15)


def sided(m, mat, sx, x_in, x_out, y0, y1, z0, z1):
    """A box between distances x_in and x_out from the centre line, on side sx."""
    a, b = sx * x_in, sx * x_out
    m.box(mat, min(a, b), max(a, b), y0, y1, z0, z1)


def cruise_ship(m, L, B, D, air, fb, hull_paint="paint_white", bottom="hull_navy", accent="blue_paint", funnel="paint_white", pitch=3.5):
    """A generic cruise ship at the waterline (y = 0): a white hull with rows
    of portholes, two decks of public rooms with lifeboats hung in a recess
    along each side, cabin decks of balconies above (terraced fore and aft),
    the bridge with its wings, a sun deck with pools, a funnel and a mast.
    The top of the mast is the air draught."""
    hl = L / 2
    zb = hl - L * 0.2
    hull(m, L, B, D, fb, hull_paint, bottom, bow=0.2)
    m.box(accent, -B / 2 - 0.03, B / 2 + 0.03, fb - 1.6, fb - 0.8, -hl, zb)
    for y in (fb - 4.0, fb - 6.5):
        if y > 1.5:
            m.box("window", -B / 2 - 0.02, B / 2 + 0.02, y, y + 0.6, -hl + 6.0, zb - 2.0)

    za = -hl + max(6.0, L * 0.04)
    zf = zb - L * 0.03
    inset = min(4.5, B * 0.13)
    y = fb
    for _ in range(2):  # public rooms: restaurants, theatre, shops
        m.box("paint_white", -B / 2 + inset, B / 2 - inset, y, y + 3.2, za, zf)
        m.box("window", -B / 2 + inset - 0.03, B / 2 - inset + 0.03, y + 0.9, y + 2.6, za + 2.0, zf - 2.0)
        y += 3.2
    w = inset - 0.4
    lz0, lz1 = za + L * 0.15, zf - L * 0.12
    n = max(2, int((lz1 - lz0) / (w * 2.8 + 1.5)))
    for sx in (-1, 1):
        for i in range(n):
            zc = lz0 + (i + 0.5) * (lz1 - lz0) / n
            lifeboat(m, sx * (B / 2 - inset / 2), fb + 1.2, zc, w * 2.8, w)

    cabins = int((air * 0.82 - fb - 6.4) / 2.9)
    bw = B - 0.2
    z0 = z1 = 0.0
    bridge_deck = max(0, cabins - 5)
    for i in range(cabins):
        y0, y1 = y, y + 2.9
        z0 = za + max(0, i - (cabins - 3)) * L * 0.025
        z1 = zf - max(0, i - (cabins - 4)) * L * 0.02
        m.box("paint_white", -bw / 2, bw / 2, y1 - 0.35, y1, z0, z1)  # deck slab
        m.box("window", -bw / 2 + 1.0, bw / 2 - 1.0, y0, y1 - 0.35, z0 + 0.3, z1 - 0.3)  # balcony doors
        k = max(1, int((z1 - z0) / pitch))
        for sx in (-1, 1):
            sided(m, "trim_white", sx, bw / 2 - 0.2, bw / 2, y0, y0 + 1.05, z0, z1)  # balcony fronts
            for j in range(k + 1):
                z = z0 + j * (z1 - z0) / k
                sided(m, "paint_white", sx, bw / 2 - 1.0, bw / 2, y0, y1 - 0.35, max(z0, z - 0.15), min(z1, z + 0.15))
        if i == bridge_deck:
            m.box("paint_white", -B / 2, B / 2, y0, y1, z1 - 6.0, z1 + 0.5)  # bridge and its wings
            m.box("glass", -B / 2 + 0.5, B / 2 - 0.5, y0 + 1.2, y0 + 2.5, z1 + 0.45, z1 + 0.6)
        y = y1

    top = y
    m.box("timber", -bw / 2 + 2.0, bw / 2 - 2.0, top, top + 0.15, z0 + 1.0, z1 - 1.0)  # sun deck
    for sx in (-1, 1):
        sided(m, "glass", sx, bw / 2 - 2.1, bw / 2 - 2.0, top, top + 1.2, z0 + 1.0, z1 - 1.0)  # glass windbreaks
    pools = [z0 + (z1 - z0) * 0.55] + ([z0 + (z1 - z0) * 0.8] if L > 200 else [])
    for zc in pools:
        m.box("trim_white", -B * 0.2, B * 0.2, top + 0.15, top + 0.3, zc - L * 0.035, zc + L * 0.035)
        m.box("water", -B * 0.16, B * 0.16, top + 0.3, top + 0.35, zc - L * 0.028, zc + L * 0.028)
    if L > 150:
        m.box("glass", -B * 0.28, B * 0.28, top + 0.15, top + 3.5, z1 - L * 0.09, z1 - L * 0.04)  # glazed solarium
    fz, fl, fw = z0 + (z1 - z0) * 0.25, L * 0.07, B * 0.3
    ftop = air * 0.93
    m.taper(funnel, fw, fw * 0.8, top, ftop, fz - fl / 2, fz + fl / 2, fz - fl / 2 - 2.0, fz + fl / 2 - 3.0)
    m.taper(accent, fw * 0.82, fw * 0.8, ftop - 2.0, ftop, fz - fl / 2 - 1.5, fz + fl / 2 - 2.5, fz - fl / 2 - 2.0, fz + fl / 2 - 3.0)
    m.box("paint_black", -fw * 0.3, fw * 0.3, ftop, ftop + 0.3, fz - fl * 0.3 - 2.5, fz + fl * 0.1 - 2.5)
    mz = z1 - L * 0.02
    m.box("paint_white", -0.7, 0.7, top, air - 0.2, mz - 0.7, mz + 0.7)  # mast
    m.box("paint_grey", -B * 0.15, B * 0.15, air * 0.88, air * 0.88 + 0.4, mz - 0.3, mz + 0.3)  # radar yard
    m.box("paint_grey", -1.6, 1.6, air - 0.2, air, mz - 0.25, mz + 0.25)  # radar scanner


@vehicle("cruise-ship-expedition", "Expedition cruise ship", "A 110 m ice-strengthened expedition ship for 200 passengers, small enough for remote harbours.", "water", 28, passengers=200)
def cruise_ship_expedition(m):
    cruise_ship(m, 110.0, 18.0, 5.0, 30.0, 7.0, hull_paint="paint_navy", bottom="hull_red", accent="paint_orange", funnel="paint_navy")


@vehicle("cruise-ship-small", "Small cruise ship", "A 180 m cruise ship for 700 passengers, the size of the older and boutique fleets.", "water", 37, passengers=700)
def cruise_ship_small(m):
    cruise_ship(m, 180.0, 25.0, 6.2, 40.0, 9.0, accent="paint_navy", funnel="paint_navy")


@vehicle("cruise-ship-midsize", "Mid-sized cruise ship", "A 240 m cruise ship for 1 800 passengers, with balcony cabins and pools.", "water", 41, passengers=1800)
def cruise_ship_midsize(m):
    cruise_ship(m, 240.0, 32.0, 7.5, 52.0, 11.0, accent="paint_teal")


@vehicle("cruise-ship", "Cruise ship", "A 290 m cruise ship for 3 000 passengers, a dozen decks of balcony cabins above two of public rooms.", "water", 41, passengers=3000)
def cruise_ship_large(m):
    cruise_ship(m, 290.0, 36.0, 8.5, 60.0, 12.0)


@vehicle("cruise-ship-mega", "Giant cruise ship", "A 360 m giant cruise ship for 5 500 passengers, the largest that sail, powered by liquefied natural gas.", "water", 41, passengers=5500)
def cruise_ship_mega(m):
    cruise_ship(m, 360.0, 47.0, 9.3, 72.0, 13.0, accent="paint_navy", funnel="paint_navy", pitch=4.0)


@vehicle("passenger-catamaran", "Passenger catamaran", "A 40 m high-speed passenger catamaran for 450 commuters across estuaries and harbours.", "water", 46, passengers=450)
def passenger_catamaran(m):
    L, B = 40.0, 11.0
    hl = L / 2
    for sx in (-1, 1):  # the two hulls, 2.8 m wide at the deck
        cx = sx * (B / 2 - 1.4)
        m.taper("paint_white", 2.0, 2.8, -1.8, 2.2, -hl, hl - 6.0, -hl, hl - 4.2, cx=cx)
        prism(m, "paint_white", [(cx - 1.0, -1.8, hl - 6.0), (cx + 1.0, -1.8, hl - 6.0), (cx, -1.8, hl - 3.0)],
              [(cx - 1.4, 2.2, hl - 4.2), (cx + 1.4, 2.2, hl - 4.2), (cx, 2.2, hl)])
        m.taper("hull_navy", 2.18, 2.44, -1.0, 0.3, -hl - 0.01, hl - 6.0, -hl - 0.01, hl - 6.0, cx=cx)  # boot-top
        m.box("paint_grey", cx - 0.5, cx + 0.5, -1.2, -0.4, -hl - 0.4, -hl)  # water-jet
    m.box("paint_white", -B / 2, B / 2, 1.6, 2.6, -hl + 0.5, hl - 5.0)  # cross-deck
    cw = B - 0.6
    m.taper("paint_white", cw, cw, 2.6, 5.0, -hl + 3.0, hl - 7.0, -hl + 3.5, hl - 9.0)  # main saloon, raked front
    m.box("window", -cw / 2 - 0.03, cw / 2 + 0.03, 3.3, 4.5, -hl + 4.0, hl - 10.5)
    m.box("blue_paint", -cw / 2 - 0.03, cw / 2 + 0.03, 2.6, 3.0, -hl + 3.0, hl - 7.5)
    m.taper("window", cw - 0.6, cw - 0.6, 3.3, 4.6, hl - 8.2, hl - 7.55, hl - 9.2, hl - 8.64)  # windscreen
    m.taper("paint_white", 5.0, 4.6, 5.0, 7.0, hl - 16.0, hl - 10.0, hl - 15.5, hl - 11.0)  # wheelhouse
    m.box("window", -2.42, 2.42, 5.9, 6.6, hl - 15.4, hl - 10.9)
    for sx in (-1, 1):  # rails round the open upper deck aft
        sided(m, "steel", sx, cw / 2 - 0.25, cw / 2 - 0.2, 5.0, 6.0, -hl + 3.6, hl - 16.0)
    m.box("steel", -cw / 2 + 0.2, cw / 2 - 0.2, 5.0, 6.0, -hl + 3.6, -hl + 3.65)
    m.box("steel", -0.1, 0.1, 7.0, 9.0, hl - 13.1, hl - 12.9)  # mast


@vehicle("motor-launch", "Motor launch", "A 9 m varnished motor launch with a canopy, for pleasure trips on rivers and harbours.", "water", 30, passengers=8)
def motor_launch(m):
    L, B = 9.0, 3.0
    hl = L / 2
    small_hull(m, L, B, 0.9, 0.9, "timber", "paint_white", bow=0.28)
    m.box("timber_dark", -B / 2 + 0.15, B / 2 - 0.15, 0.9, 0.95, -hl + 0.3, hl - 2.6)  # deck
    m.taper("paint_white", 2.2, 2.0, 0.9, 1.9, -0.6, 1.6, -0.4, 1.1)  # wheel shelter
    m.taper("glass", 2.1, 1.9, 1.3, 1.85, 1.45, 1.64, 0.95, 1.14)  # windscreen
    for sx in (-1, 1):
        for z in (-3.2, 1.0):
            m.box("steel", sx * 1.25 - 0.03, sx * 1.25 + 0.03, 0.9, 2.1, z - 0.03, z + 0.03)  # canopy poles
    m.box("awning_blue", -1.35, 1.35, 2.1, 2.2, -3.4, 1.15)  # canopy
    m.box("steel", -0.03, 0.03, 2.2, 2.9, -0.1, -0.04)  # stern light post
    m.box("light_warm", -0.06, 0.06, 2.88, 3.0, -0.13, -0.01)


@vehicle("sailing-yacht", "Sailing yacht", "A 12 m cruising sailing yacht with a fin keel and an auxiliary engine.", "water", 15, passengers=6)
def sailing_yacht(m):
    L, B = 12.0, 4.0
    hl = L / 2
    small_hull(m, L, B, 0.7, 1.1, "paint_white", "paint_navy", bow=0.3)
    m.taper("paint_navy", 0.25, 0.25, -1.75, -0.5, -0.4, 0.6, -1.2, 1.0)  # fin keel
    m.tube("iron", (0, -1.83, -1.0), (0, -1.83, 1.0), 0.17, 0.12, seg=8)  # bulb, to the 2 m draught
    m.box("paint_navy", -0.06, 0.06, -1.3, 0.0, -hl + 0.7, -hl + 1.4)  # rudder
    m.box("timber", -B / 2 + 0.12, B / 2 - 0.12, 1.1, 1.14, -hl + 0.2, hl - 2.2)  # teak deck
    m.taper("paint_white", 2.4, 2.1, 1.1, 1.6, -1.6, 2.4, -1.3, 2.0)  # coachroof
    m.box("window", -1.19, 1.19, 1.25, 1.4, -0.9, 1.9)
    mz = 1.4
    m.tube("aluminium", (0, 1.6, mz), (0, 16.85, mz), 0.1, 0.07, seg=6)  # mast
    m.box("aluminium", -0.02, 0.02, 16.85, 17.0, mz - 0.02, mz + 0.02)  # masthead aerial
    m.tube("aluminium", (0, 2.6, mz), (0, 2.6, -3.6), 0.07, 0.07, seg=6)  # boom
    m.beam("steel", (0, 1.15, hl - 0.1), (0, 16.4, mz + 0.05), 0.02)  # forestay
    m.beam("steel", (0, 1.15, -hl + 0.1), (0, 16.6, mz - 0.05), 0.02)  # backstay
    prism(m, "trim_white", [(-0.02, 2.7, mz - 0.12), (-0.02, 16.3, mz - 0.12), (-0.02, 2.7, -3.5)],
          [(0.02, 2.7, mz - 0.12), (0.02, 16.3, mz - 0.12), (0.02, 2.7, -3.5)])  # mainsail
    prism(m, "trim_white", [(-0.02, 1.6, hl - 0.7), (-0.02, 14.6, mz + 0.4), (-0.02, 1.9, mz + 0.5)],
          [(0.02, 1.6, hl - 0.7), (0.02, 14.6, mz + 0.4), (0.02, 1.9, mz + 0.5)])  # jib


@vehicle("river-barge", "River barge", "An 86 m self-propelled motor barge carrying 1 500 tonnes of bulk cargo on the European waterways.", "water", 18, cargo=1500.0)
def river_barge(m):
    L, B = 86.0, 9.5
    hl = L / 2
    small_hull(m, L, B, 2.8, 1.2, "paint_black", "hull_red", bow=0.06)
    m.box("paint_white", -B / 2 - 0.02, B / 2 + 0.02, 0.9, 1.2, -hl, hl - L * 0.06)  # sheer stripe
    h0, h1 = -hl + 12.0, hl - 7.0
    m.box("paint_black", -B / 2 + 0.6, B / 2 - 0.6, 1.2, 2.2, h0, h1)  # hold coaming
    n = int((h1 - h0) / 6.0)
    for i in range(n):
        z = h0 + i * (h1 - h0) / n
        m.taper("deck_green", B - 1.3, B - 2.5, 2.2, 2.7, z + 0.05, z + (h1 - h0) / n - 0.05, z + 0.05, z + (h1 - h0) / n - 0.05)  # hatch covers
    m.box("paint_white", -3.5, 3.5, 1.2, 3.6, -hl + 1.5, -hl + 10.0)  # living quarters
    m.box("window", -3.53, 3.53, 2.2, 3.0, -hl + 2.5, -hl + 9.0)
    m.box("paint_white", -1.9, 1.9, 3.6, 5.6, -hl + 6.5, -hl + 9.5)  # wheelhouse (lowers for bridges)
    m.box("glass", -1.93, 1.93, 4.4, 5.3, -hl + 6.6, -hl + 9.53)
    m.box("paint_black", -0.08, 0.08, 5.6, 6.0, -hl + 7.9, -hl + 8.1)  # mast light
    m.box("paint_grey", -0.6, 0.6, 1.2, 1.9, hl - 5.0, hl - 3.8)  # anchor winch


def tanker_deck(m, L, B, h, z0, z1):
    """A tanker's deck: the pipe run down the middle, the manifold amidships, catwalk posts (issue #428)."""
    m.box("paint_grey", -0.5, 0.5, h, h + 0.9, z0, z1)  # pipe run
    m.box("paint_grey", -B / 2 + 1.5, B / 2 - 1.5, h, h + 1.6, -1.5, 1.5)  # cargo manifold
    for x in (-B / 2 + 2.0, B / 2 - 2.0):
        m.box("paint_white", x - 0.6, x + 0.6, h, h + 2.2, -0.4, 0.4)  # hose cranes
    n = int((z1 - z0) / 12.0)
    for i in range(n + 1):
        z = z0 + i * (z1 - z0) / max(1, n)
        m.box("paint_grey", -0.15, 0.15, h + 0.9, h + 1.8, z - 0.15, z + 0.15)


def tanker_house(m, B, h, z0, z1, top):
    m.box("paint_white", -B / 2 + 1.0, B / 2 - 1.0, h, top, z0, z1)
    m.box("glass", -B / 2 + 1.0, B / 2 - 1.0, top - 2.5, top - 1.0, z1 - 0.05, z1 + 0.05)
    m.box("paint_white", -B / 2, B / 2, top, top + 0.5, z0 + 4.0, z1 + 0.5)  # bridge wings
    m.taper("paint_black", 3.2, 2.6, top, top + 7.0, z0 + 1.0, z0 + 5.0, z0 + 1.5, z0 + 4.5)  # funnel


@vehicle("oil-tanker", "Oil tanker", "A 183 m product tanker carrying 45 000 tonnes of oil products or chemicals in coated tanks.", "water", 28, cargo=45000.0)
def oil_tanker(m):
    L, B = 183.0, 32.2
    hl = L / 2
    hull(m, L, B, 11.0, 6.0, "hull_red", "paint_black", bow=0.12)
    tanker_deck(m, L, B, 6.0, -hl + 28.0, hl - 18.0)
    tanker_house(m, B, 6.0, -hl + 4.0, -hl + 22.0, 22.0)


@vehicle("lng-carrier", "LNG carrier", "A 290 m membrane gas carrier with 174 000 m3 of liquefied natural gas at -162 C under its trunk deck.", "water", 35, cargo=75000.0)
def lng_carrier(m):
    L, B = 290.0, 46.0
    hl = L / 2
    hull(m, L, B, 11.5, 14.0, "paint_white", "hull_red", bow=0.1)
    m.box("paint_white", -B / 2 + 4.0, B / 2 - 4.0, 14.0, 18.0, -hl + 45.0, hl - 30.0)  # trunk deck over the membrane tanks
    for i in range(4):
        z = -hl + 52.0 + i * 52.0
        m.box("paint_grey", -2.0, 2.0, 18.0, 21.0, z, z + 4.0)  # tank domes
    tanker_deck(m, L, B, 18.0, -hl + 46.0, hl - 32.0)
    tanker_house(m, B, 14.0, -hl + 5.0, -hl + 30.0, 38.0)


@vehicle("river-tank-barge", "River tank barge", "An 86 m double-hulled motor tank barge carrying 2 000 tonnes of oil products on the European waterways.", "water", 18, cargo=2000.0)
def river_tank_barge(m):
    L, B = 86.0, 9.5
    hl = L / 2
    small_hull(m, L, B, 3.0, 1.2, "paint_black", "hull_red", bow=0.06)
    m.box("hull_red", -B / 2 - 0.02, B / 2 + 0.02, 0.9, 1.2, -hl, hl - L * 0.06)  # sheer stripe
    m.box("paint_grey", -B / 2 + 0.8, B / 2 - 0.8, 1.2, 1.6, -hl + 12.0, hl - 7.0)  # tank deck
    tanker_deck(m, L, B - 4.0, 1.6, -hl + 13.0, hl - 8.0)
    m.box("paint_white", -3.5, 3.5, 1.2, 3.6, -hl + 1.5, -hl + 10.0)  # living quarters
    m.box("window", -3.53, 3.53, 2.2, 3.0, -hl + 2.5, -hl + 9.0)
    m.box("paint_white", -1.9, 1.9, 3.6, 5.6, -hl + 6.5, -hl + 9.5)  # wheelhouse
    m.box("glass", -1.93, 1.93, 4.4, 5.3, -hl + 6.6, -hl + 9.53)


@vehicle("harbour-tug", "Harbour tug", "A 30 m tractor tug that pushes and tows big ships through the harbour, 70 tonnes of bollard pull.", "water", 25)
def harbour_tug(m):
    L, B = 30.0, 9.6
    hl = L / 2
    small_hull(m, L, B, 3.2, 2.6, "paint_black", "hull_red", bow=0.25)
    m.box("paint_grey", -0.3, 0.3, -4.5, -3.0, -6.0, 4.0)  # skeg, to the 4.5 m draught
    m.box("rubber", -5.0, 5.0, 0.6, 2.0, -hl + 0.3, hl - L * 0.25)  # fendering
    m.box("rubber", -1.6, 1.6, 0.8, 2.6, hl - 1.6, hl - 0.6)
    m.box("rubber", -4.0, 4.0, 0.8, 2.6, -hl - 0.3, -hl + 0.6)
    m.box("paint_white", -3.5, 3.5, 2.6, 5.0, -2.0, 7.0)  # deckhouse
    m.taper("paint_white", 5.6, 5.0, 5.0, 7.8, 0.0, 5.5, 0.3, 5.0)  # wheelhouse
    m.box("glass", -2.72, 2.72, 6.3, 7.3, 0.22, 5.28)  # windows all round
    m.box("paint_white", -3.0, 3.0, 7.8, 8.0, 0.0, 5.5)
    for sx in (-1, 1):
        m.taper("paint_orange", 0.9, 0.8, 5.0, 8.5, -1.9, -0.7, -2.1, -1.0, cx=sx * 1.6)  # funnels
        m.box("paint_black", sx * 1.6 - 0.4, sx * 1.6 + 0.4, 8.5, 8.8, -2.05, -1.05)
    m.box("paint_white", -0.15, 0.15, 8.0, 12.0, 3.0, 3.3)  # mast
    m.box("paint_grey", -1.3, 1.3, 10.6, 10.8, 3.0, 3.3)
    m.box("paint_grey", -1.0, 1.0, 2.6, 3.8, -9.5, -7.0)  # towing winch
    m.box("paint_grey", -0.25, 0.25, 2.6, 4.2, -12.5, -12.0)  # towing staple


# =============================================================================
# Air
# =============================================================================

def swept_wing(m, mat, root_z, root_chord, tip_chord, span_half, sweep, y_root, y_tip, thick=0.35, side=1):
    """One wing: root at x = 0 (fuselage centre), tip at side * span_half."""
    x_tip = side * span_half
    p = [(0, y_root, root_z), (0, y_root, root_z - root_chord), (x_tip, y_tip, root_z - sweep - tip_chord), (x_tip, y_tip, root_z - sweep),
         (0, y_root + thick, root_z), (0, y_root + thick, root_z - root_chord), (x_tip, y_tip + thick * 0.4, root_z - sweep - tip_chord), (x_tip, y_tip + thick * 0.4, root_z - sweep)]
    m.solid(mat, p, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])


def fin(m, mat, z_root, root_chord, tip_chord, height, sweep, y0, thick=0.3):
    p = [(-thick / 2, y0, z_root), (thick / 2, y0, z_root), (thick / 2, y0, z_root - root_chord), (-thick / 2, y0, z_root - root_chord),
         (-thick / 4, y0 + height, z_root - sweep), (thick / 4, y0 + height, z_root - sweep), (thick / 4, y0 + height, z_root - sweep - tip_chord), (-thick / 4, y0 + height, z_root - sweep - tip_chord)]
    m.solid(mat, p, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])


@vehicle("narrow-body-airliner", "Narrow-body airliner", "A single-aisle twin-jet airliner for European routes, about 180 seats.", "air", 840, passengers=180, cargo=3.0)
def narrow_body_airliner(m):
    L, span, r = 37.6, 35.8, 1.98
    hl = L / 2
    yc = 2.0 + r  # fuselage axis above the ground on the gear
    m.tube("paint_white", (0, yc, -hl + 7.0), (0, yc, hl - 4.5), r, r, seg=14)
    m.tube("paint_white", (0, yc, hl - 4.5), (0, yc - 0.5, hl), r, 0.3, seg=14)
    m.tube("paint_white", (0, yc, -hl + 7.0), (0, yc + 1.2, -hl), r, 0.35, seg=14)
    m.box("glass", -1.2, 1.2, yc + 0.5, yc + 1.0, hl - 3.6, hl - 2.7)
    for sx in (-1, 1):
        m.box("window", sx * r - 0.05, sx * r + 0.05, yc + 0.3, yc + 0.7, -hl + 8.0, hl - 6.0)
        swept_wing(m, "paint_silver", 2.5, 6.5, 1.5, span / 2, 7.0, yc - 1.5, yc - 0.3, 0.5, sx)
        m.tube("paint_grey", (sx * 5.75, yc - 2.2, 3.6), (sx * 5.75, yc - 2.2, -0.6), 1.05, 0.8, seg=12)
        swept_wing(m, "paint_white", -hl + 4.5, 3.6, 1.5, 6.3, 3.0, yc + 0.2, yc + 0.8, 0.25, sx)
        m.box("paint_grey", sx * 2.6 - 0.15, sx * 2.6 + 0.15, 0.0, yc - 1.4, -1.6, -0.6)
        spin_wheel(m, "tyre", sx * 2.6, 0.58, -1.1, 0.58, 0.4)
    fin(m, "paint_navy", -hl + 6.0, 5.5, 2.0, 7.0, 5.0, yc + 0.8)
    m.box("paint_grey", -0.1, 0.1, 0.0, yc - 1.0, hl - 5.6, hl - 5.2)
    spin_wheel(m, "tyre", 0, 0.38, hl - 5.4, 0.38, 0.3)


@vehicle("regional-turboprop", "Regional turboprop", "A high-wing twin turboprop for short regional flights, about 70 seats.", "air", 510, passengers=70, cargo=1.0)
def regional_turboprop(m):
    L, span, r = 27.2, 27.0, 1.43
    hl = L / 2
    yc = 0.9 + r
    m.tube("paint_white", (0, yc, -hl + 6.0), (0, yc, hl - 3.0), r, r, seg=12)
    m.tube("paint_white", (0, yc, hl - 3.0), (0, yc - 0.3, hl), r, 0.25, seg=12)
    m.tube("paint_white", (0, yc, -hl + 6.0), (0, yc + 1.0, -hl), r, 0.3, seg=12)
    m.box("glass", -0.9, 0.9, yc + 0.4, yc + 0.8, hl - 2.6, hl - 1.9)
    for sx in (-1, 1):
        m.box("window", sx * r - 0.05, sx * r + 0.05, yc + 0.2, yc + 0.55, -hl + 7.0, hl - 4.5)
        swept_wing(m, "paint_white", 1.2, 2.6, 1.4, span / 2, 0.8, yc + r - 0.2, yc + r - 0.1, 0.4, sx)
        m.tube("paint_white", (sx * 4.1, yc + 0.9, 3.4), (sx * 4.1, yc + 0.9, -2.8), 0.6, 0.45, seg=10)
        m.box("paint_black", sx * 4.1 - 1.95, sx * 4.1 + 1.95, yc + 0.8, yc + 1.0, 3.45, 3.55)
        m.box("paint_black", sx * 4.1 - 0.1, sx * 4.1 + 0.1, yc - 1.05, yc + 2.85, 3.45, 3.55)
        m.box("paint_grey", sx * 1.3 - 0.2, sx * 1.3 + 0.2, 0.0, yc - 0.8, -0.8, 0.2)
        spin_wheel(m, "tyre", sx * 1.4, 0.45, -0.3, 0.45, 0.3)
    fin(m, "awning_blue", -hl + 5.0, 4.2, 2.6, 4.6, 2.4, yc + 0.7)
    for sx in (-1, 1):
        swept_wing(m, "paint_white", -hl + 3.0, 2.4, 1.4, 4.0, 1.0, yc + 5.0, yc + 5.1, 0.2, sx)
    m.box("paint_grey", -0.1, 0.1, 0.0, yc - 0.8, hl - 3.4, hl - 3.0)
    spin_wheel(m, "tyre", 0, 0.3, hl - 3.2, 0.3, 0.25)


@vehicle("helicopter", "Helicopter", "A light twin-engine helicopter for air ambulance or police work.", "air", 280, passengers=6)
def helicopter(m):
    helicopter_body(m, "red_paint")


def helicopter_body(m, paint):
    yb = 1.6
    m.ellipsoid(paint, 0, yb, 1.2, 1.0, 1.05, 2.4, seg=10, rings=5)
    m.ellipsoid("glass", 0, yb + 0.15, 2.6, 0.85, 0.75, 1.1, seg=10, rings=4)
    m.tube(paint, (0, yb + 0.3, -0.8), (0, yb + 0.6, -6.6), 0.45, 0.15, seg=8)
    fin(m, paint, -5.8, 1.2, 0.7, 1.4, 0.6, yb + 0.5, 0.15)
    m.box("paint_grey", -0.2, 0.2, yb + 1.0, yb + 1.45, 0.6, 1.4)
    for a, b in (((-5.5, 0.0), (5.5, 0.0)), ((0.0, -4.4), (0.0, 6.6))):
        m.beam("paint_black", (a[0], yb + 1.55, a[1] + 1.0 if a[0] else a[1]), (b[0], yb + 1.55, b[1] + 1.0 if b[0] else b[1]), 0.12)
    for sx in (-1, 1):
        m.box("paint_black", sx * 1.1 - 0.05, sx * 1.1 + 0.05, 0.0, 0.08, -0.6, 2.8)
        for z in (0.0, 1.9):
            m.beam("paint_black", (sx * 1.1, 0.05, z), (sx * 0.6, yb - 0.6, z), 0.06)


@vehicle("evtol-air-taxi", "Electric air taxi", "A battery-electric vertical take-off air taxi with a pilot and four passengers, lifted by six tilting rotors on its wing.", "air", 240, passengers=4)
def evtol_air_taxi(m):
    # Issue #425: a cabin under a straight wing and a V tail, rotors on booms.
    yb = 1.4
    m.ellipsoid("paint_white", 0, yb, 0.6, 0.85, 0.85, 2.8, seg=10, rings=5)
    m.ellipsoid("glass", 0, yb + 0.25, 2.0, 0.7, 0.6, 1.0, seg=10, rings=4)
    m.box("paint_white", -6.0, 6.0, yb + 0.7, yb + 0.85, 0.0, 1.6)  # wing
    for x in (-4.0, -2.2, 2.2, 4.0):
        m.box("paint_grey", x - 0.12, x + 0.12, yb + 0.55, yb + 0.85, -1.6, 3.0)  # rotor booms
        m.beam("paint_black", (x - 1.3, yb + 1.0, 3.0), (x + 1.3, yb + 1.0, 3.0), 0.05)
        m.beam("paint_black", (x - 1.3, yb + 1.0, -1.6), (x + 1.3, yb + 1.0, -1.6), 0.05)
    m.tube("paint_white", (0, yb + 0.2, -2.0), (0, yb + 0.6, -4.8), 0.4, 0.15, seg=8)
    for sx in (-1, 1):
        m.beam("paint_white", (0, yb + 0.6, -4.6), (sx * 1.4, yb + 1.8, -5.2), 0.08)  # V tail
        m.box("paint_black", sx * 0.9 - 0.05, sx * 0.9 + 0.05, 0.0, 0.08, -0.8, 2.0)  # skids
        for z in (-0.3, 1.5):
            m.beam("paint_black", (sx * 0.9, 0.05, z), (sx * 0.5, yb - 0.5, z), 0.05)


@vehicle("hot-air-balloon", "Hot-air balloon", "A hot-air balloon with a wicker basket for four passengers and a pilot.", "air", 20, passengers=4)
def hot_air_balloon(m):
    m.box("wicker", -0.7, 0.7, 0.0, 1.1, -0.6, 0.6)
    m.box("paint_grey", -0.45, 0.45, 2.9, 3.3, -0.45, 0.45)  # burner frame
    for sx in (-1, 1):
        for sz in (-1, 1):
            m.beam("steel", (sx * 0.65, 1.1, sz * 0.55), (sx * 0.45, 2.9, sz * 0.45), 0.04)
            m.beam("paint_black", (sx * 0.45, 3.3, sz * 0.45), (sx * 2.6, 6.3, sz * 2.6), 0.03)
    m.frustum("balloon_red", 0, 0, 2.0, 5.5, 5.5, 9.0, seg=16)
    m.frustum("balloon_yellow", 0, 0, 5.5, 8.4, 9.0, 13.5, seg=16)
    m.ellipsoid("balloon_red", 0, 15.8, 0, 8.5, 9.2, 8.5, seg=16, rings=8)


@vehicle("police-helicopter", "Police helicopter", "A light twin-engine helicopter in police livery, with a searchlight and a camera turret.", "air", 260, passengers=4)
def police_helicopter(m):
    helicopter_body(m, "blue_paint")
    yb = 1.6
    m.taper("yellow_paint", 2.02, 2.02, yb - 0.45, yb - 0.1, -0.6, 2.2, -0.6, 2.2)  # chequer band along the cabin
    m.tube("yellow_paint", (0, yb + 0.3, -2.2), (0, yb + 0.45, -4.2), 0.42, 0.29, seg=8)  # tail band
    m.box("paint_white", -0.3, 0.3, yb + 1.0, yb + 1.1, 0.3, 0.6)  # roof strobe
    m.box("beacon_red", -0.08, 0.08, yb + 1.1, yb + 1.18, 0.4, 0.5)
    m.tube("paint_black", (0.75, 0.45, 2.4), (0.75, 0.45, 2.9), 0.22, 0.2, seg=8)  # searchlight
    m.ellipsoid("paint_grey", -0.55, 0.5, 3.0, 0.22, 0.22, 0.22, seg=8, rings=4)  # camera turret


def fin_at(m, mat, angle, yc, z_root, root_chord, tip_chord, r0, height, sweep, thick):
    """A tail fin standing out from an airship's axis (x = 0, y = yc) at
    angle (radians from +x, anticlockwise seen from behind)."""
    ux, uy = math.cos(angle), math.sin(angle)
    vx, vy = -uy, ux

    def at(t, r, z):
        return (r * ux + t * vx, yc + r * uy + t * vy, z)

    p = [at(-thick / 2, r0, z_root), at(thick / 2, r0, z_root), at(thick / 2, r0, z_root - root_chord), at(-thick / 2, r0, z_root - root_chord),
         at(-thick / 4, r0 + height, z_root - sweep), at(thick / 4, r0 + height, z_root - sweep),
         at(thick / 4, r0 + height, z_root - sweep - tip_chord), at(-thick / 4, r0 + height, z_root - sweep - tip_chord)]
    m.solid(mat, p, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])


def propeller(m, x, y, z, r, mat="paint_black"):
    """Two crossed blades turning in the XY plane at z."""
    m.box(mat, x - r, x + r, y - 0.1, y + 0.1, z - 0.04, z + 0.04)
    m.box(mat, x - 0.1, x + 0.1, y - r, y + r, z - 0.04, z + 0.04)


@vehicle("airship", "Tourist airship", "A 75 m semi-rigid helium airship with a glazed gondola for twelve sightseers and swivelling propellers.", "air", 100, passengers=12)
def airship(m):
    R, H = 7.1, 37.5  # envelope radius and half length
    yc = 3.2 + R  # the envelope above the gondola; the gondola's wheel on the ground
    m.ellipsoid("paint_white", 0, yc, 0, R, R, H, seg=16, rings=10)
    m.ellipsoid("paint_silver", 0, yc, H - 1.0, 1.6, 1.6, 1.4, seg=8, rings=4)  # nose cone and mooring point
    # Gondola under the front of the envelope, with a band of windows and a windscreen.
    m.taper("paint_navy", 2.4, 2.8, 0.6, 3.3, 2.0, 15.0, 2.5, 14.0)
    m.box("window", -1.43, 1.43, 1.6, 2.6, 3.0, 13.5)
    m.taper("glass", 2.2, 2.4, 1.2, 3.0, 14.2, 15.3, 13.4, 14.3)
    m.box("paint_grey", -0.8, 0.8, 3.0, 4.6, 5.0, 12.0)  # keel fairing up into the envelope
    m.box("paint_grey", -0.08, 0.08, 0.3, 0.6, 8.8, 9.2)  # landing wheel strut
    spin_wheel(m, "tyre", 0, 0.3, 9.0, 0.3, 0.18)
    # Swivelling side propellers on outriggers, and a stern propeller.
    for sx in (-1, 1):
        m.beam("paint_grey", (sx * 6.0, yc - 1.0, 0.0), (sx * 9.4, yc - 1.0, 0.0), 0.35)
        m.tube("paint_white", (sx * 9.6, yc - 1.0, 1.8), (sx * 9.6, yc - 1.0, -1.2), 0.5, 0.35, seg=8)
        propeller(m, sx * 9.6, yc - 1.0, -1.35, 1.3)
    m.tube("paint_grey", (0, yc, -H + 0.8), (0, yc, -H - 1.3), 0.45, 0.3, seg=8)
    propeller(m, 0, yc, -H - 1.4, 1.4)
    # Three fins in an inverted Y.
    for a in (math.pi / 2, math.pi * 7 / 6, math.pi * 11 / 6):
        fin_at(m, "blue_paint", a, yc, -23.0, 10.0, 6.0, 3.2, 4.0, 3.0, 0.3)


# =============================================================================
# Left-hand traffic
# =============================================================================

# Buses board on the kerb side: the right in most of Europe (the models above,
# doors at -x), the left where traffic drives on the left (UK, Ireland, Malta,
# Cyprus). These are the same buses with their doors on the left (+x); their
# figures are the right-hand bus's. asset.toml says which side each is for
# (traffic_side), and the game picks by the rules' traffic side.
LEFT_HAND = {}
SIDED = set()


def left_hand(base_id, builder):
    base = next(v for v in VEHICLES if v["id"] == base_id)
    lid = base_id + "-lh"
    LEFT_HAND[lid] = base_id
    SIDED.update((base_id, lid))
    VEHICLES.append(dict(base, id=lid, name=base["name"] + " (left-hand traffic)",
                         description=base["description"] + " Doors on the left, for driving on the left.",
                         build=lambda m: builder(m, side=1)))


left_hand("city-bus", city_bus)
left_hand("articulated-bus", articulated_bus)
left_hand("electric-midibus", electric_midibus)
left_hand("trolleybus", trolleybus)
left_hand("articulated-trolleybus", articulated_trolleybus)


# =============================================================================
# Performance, energy, emissions and costs
# =============================================================================

# Typical generic European figures at 2025 prices, per vehicle (docs/ASSETS.md
# "Vehicles"). Rail figures for powered cars are with their usual train; hauled
# cars and wagons have no energy source of their own. Wear is set so that a
# vehicle is about 90 % worn at the end of its life, `age` of it from age and
# the rest from distance.
#
# Columns: seats, standing, wheelchair, crew, cargo m3, cargo kind, doors,
# boarding s, step-free, loading min, max units.
CAPACITY = {
    "hatchback":            (4, 0, 0, 1, 0.3, "", 2, 5, False, 0, 1),
    "saloon":               (4, 0, 0, 1, 0.45, "", 2, 5, False, 0, 1),
    "estate":               (4, 0, 0, 1, 0.6, "", 2, 5, False, 0, 1),
    "taxi":                 (4, 0, 0, 1, 0.45, "", 2, 6, False, 0, 1),
    "robotaxi":             (4, 0, 0, 0, 0.5, "", 2, 6, False, 0, 1),
    "police-car":           (3, 0, 0, 2, 0.5, "", 2, 5, False, 0, 1),
    "panel-van":            (2, 0, 0, 1, 11.0, "parcels", 1, 5, False, 15, 1),
    "rigid-lorry":          (1, 0, 0, 1, 40.0, "general", 1, 5, False, 30, 1),
    "articulated-lorry":    (1, 0, 0, 1, 90.0, "general", 1, 5, False, 45, 1),
    "city-bus":             (30, 60, 1, 1, 0, "", 3, 2.0, True, 0, 1),
    "articulated-bus":      (45, 95, 2, 1, 0, "", 4, 2.0, True, 0, 1),
    "biarticulated-bus":    (50, 140, 2, 1, 0, "", 5, 2.0, True, 0, 1),
    "autonomous-shuttle":   (8, 7, 1, 0, 0, "", 1, 3.0, True, 0, 1),
    "electric-midibus":     (20, 35, 1, 1, 0, "", 2, 2.5, True, 0, 1),
    "electric-minibus":     (14, 8, 1, 1, 0, "", 1, 4.0, True, 0, 1),
    "trolleybus":           (30, 60, 1, 1, 0, "", 3, 2.0, True, 0, 1),
    "coach":                (53, 0, 1, 1, 0, "", 1, 4.0, False, 0, 1),
    "articulated-trolleybus": (45, 100, 2, 1, 0, "", 4, 2.0, True, 0, 1),
    "double-deck-coach":    (80, 0, 1, 1, 0, "", 2, 4.0, False, 0, 1),
    "fire-engine":          (5, 0, 0, 1, 2.0, "water", 2, 3, False, 10, 1),
    "ambulance":            (2, 0, 1, 2, 0, "", 1, 30, False, 0, 1),
    "refuse-truck":         (3, 0, 0, 1, 21.0, "refuse", 1, 4, False, 30, 1),
    "hearse":               (2, 0, 0, 1, 2.5, "", 3, 6, False, 0, 1),
    "tank-lorry":           (1, 0, 0, 1, 20.0, "liquid", 1, 5, False, 40, 1),
    "bicycle":              (0, 0, 0, 1, 0, "", 1, 3, True, 0, 1),
    "motorcycle":           (1, 0, 0, 1, 0, "", 1, 5, False, 0, 1),
    "heritage-tram":        (22, 28, 0, 1, 0, "", 2, 3.5, False, 0, 1),
    "hill-tram":            (20, 38, 0, 1, 0, "", 2, 3.5, False, 0, 1),
    "heritage-streetcar":   (52, 40, 0, 1, 0, "", 2, 3.0, False, 0, 2),
    "tram":                 (60, 140, 2, 1, 0, "", 5, 1.5, True, 0, 2),
    "metro-car":            (40, 110, 2, 0, 0, "", 3, 1.0, True, 0, 8),
    "commuter-train-car":   (80, 100, 2, 1, 0, "", 2, 1.5, False, 0, 12),
    "high-speed-power-car": (0, 0, 0, 1, 0, "", 0, 0, False, 0, 2),
    "high-speed-coach":     (60, 0, 1, 0, 0, "", 1, 3.0, False, 0, 16),
    "electric-locomotive":  (0, 0, 0, 1, 0, "", 0, 0, False, 0, 2),
    "container-wagon":      (0, 0, 0, 0, 101.0, "container", 0, 0, False, 20, 36),
    "tank-wagon":           (0, 0, 0, 0, 75.0, "liquid", 0, 0, False, 60, 40),
    "hopper-wagon":         (0, 0, 0, 0, 75.0, "bulk", 0, 0, False, 30, 45),
    "ro-pax-ferry":         (800, 0, 4, 40, 0, "vehicles", 2, 1.0, True, 60, 1),
    "container-feeder":     (0, 0, 0, 14, 33000.0, "container", 0, 0, False, 720, 1),
    "fishing-trawler":      (0, 0, 0, 6, 50.0, "chilled", 0, 0, False, 120, 1),
    "cruise-ship-expedition": (200, 0, 4, 140, 0, "", 2, 1.5, True, 360, 1),
    "cruise-ship-small":    (700, 0, 10, 400, 0, "", 2, 1.0, True, 420, 1),
    "cruise-ship-midsize":  (1800, 0, 25, 800, 0, "", 3, 0.8, True, 480, 1),
    "cruise-ship":          (3000, 0, 40, 1200, 0, "", 4, 0.6, True, 540, 1),
    "cruise-ship-mega":     (5500, 0, 70, 2200, 0, "", 6, 0.5, True, 600, 1),
    "passenger-catamaran":  (400, 50, 4, 4, 0, "", 2, 1.0, True, 0, 1),
    "motor-launch":         (8, 0, 0, 1, 0, "", 1, 4, False, 0, 1),
    "sailing-yacht":        (6, 0, 0, 1, 0, "", 1, 6, False, 0, 1),
    "river-barge":          (0, 0, 0, 3, 1900.0, "bulk", 0, 0, False, 240, 1),
    "oil-tanker":           (0, 0, 0, 22, 53000.0, "liquid", 0, 0, False, 1440, 1),
    "lng-carrier":          (0, 0, 0, 30, 174000.0, "gas", 0, 0, False, 1440, 1),
    "river-tank-barge":     (0, 0, 0, 3, 2400.0, "liquid", 0, 0, False, 360, 1),
    "harbour-tug":          (0, 0, 0, 4, 0, "", 0, 0, False, 0, 1),
    "narrow-body-airliner": (180, 0, 0, 6, 37.0, "general", 1, 5, False, 30, 1),
    "regional-turboprop":   (70, 0, 0, 4, 10.0, "general", 1, 5, False, 20, 1),
    "helicopter":           (6, 0, 0, 1, 0, "", 2, 8, False, 0, 1),
    "evtol-air-taxi":       (4, 0, 0, 1, 0.3, "", 2, 8, False, 0, 1),
    "hot-air-balloon":      (4, 0, 0, 1, 0, "", 1, 20, False, 0, 1),
    "police-helicopter":    (4, 0, 0, 2, 0, "", 2, 8, False, 0, 1),
    "airship":              (12, 0, 0, 2, 0, "", 1, 20, False, 0, 1),
}

# Columns: acceleration m/s2, service braking, emergency braking, power kW,
# empty t, gross t, axles, turning radius m, max gradient %.
PERFORMANCE = {
    "hatchback":            (2.8, 3.0, 9.0, 75, 1.15, 1.6, 2, 5.3, 30),
    "saloon":               (3.0, 3.0, 9.5, 110, 1.5, 2.0, 2, 5.6, 30),
    "estate":               (3.5, 3.0, 9.0, 150, 2.0, 2.5, 2, 5.6, 30),
    "taxi":                 (2.8, 3.0, 9.0, 90, 1.45, 1.95, 2, 5.6, 30),
    "robotaxi":             (2.8, 3.0, 9.0, 150, 2.2, 2.6, 2, 5.8, 30),
    "police-car":           (3.5, 3.5, 9.5, 140, 1.7, 2.3, 2, 5.6, 30),
    "panel-van":            (2.0, 2.5, 8.0, 120, 2.1, 3.5, 2, 6.5, 25),
    "rigid-lorry":          (1.2, 2.0, 6.5, 210, 8.0, 18.0, 2, 9.0, 20),
    "articulated-lorry":    (0.8, 1.8, 6.0, 330, 15.0, 40.0, 6, 12.5, 15),
    "city-bus":             (1.3, 1.3, 5.0, 220, 11.5, 19.0, 2, 11.0, 15),
    "articulated-bus":      (1.2, 1.3, 5.0, 250, 17.0, 29.0, 3, 11.8, 14),
    "biarticulated-bus":    (1.1, 1.3, 5.0, 300, 22.0, 38.0, 4, 12.5, 12),
    "autonomous-shuttle":   (1.0, 1.5, 5.0, 30, 2.9, 4.1, 2, 4.5, 12),
    "electric-midibus":     (1.3, 1.3, 5.0, 160, 8.5, 13.0, 2, 8.0, 16),
    "electric-minibus":     (1.5, 2.0, 6.5, 100, 3.6, 5.0, 2, 7.0, 18),
    "trolleybus":           (1.5, 1.3, 5.0, 250, 13.0, 20.0, 2, 11.0, 16),
    "coach":                (1.0, 2.0, 6.0, 330, 14.5, 24.0, 3, 11.5, 18),
    "articulated-trolleybus": (1.4, 1.3, 5.0, 320, 19.0, 31.0, 3, 11.8, 15),
    "double-deck-coach":    (0.9, 2.0, 6.0, 375, 18.5, 26.0, 3, 11.8, 16),
    "fire-engine":          (1.5, 2.5, 6.5, 240, 11.0, 16.0, 2, 9.0, 20),
    "ambulance":            (2.2, 2.5, 7.5, 120, 4.0, 5.0, 2, 7.0, 25),
    "refuse-truck":         (1.0, 2.0, 6.0, 250, 13.0, 26.0, 3, 9.5, 15),
    "hearse":               (2.5, 3.0, 8.5, 140, 2.4, 3.0, 2, 6.5, 25),
    "tank-lorry":           (1.0, 2.0, 6.0, 260, 10.0, 26.0, 3, 10.0, 15),
    "bicycle":              (1.0, 1.5, 4.0, 0.15, 0.018, 0.13, 2, 2.0, 12),
    "motorcycle":           (4.0, 3.0, 8.5, 50, 0.2, 0.4, 2, 3.0, 30),
    "heritage-tram":        (1.0, 1.1, 2.5, 100, 12.0, 16.0, 2, 15.0, 9),
    "hill-tram":            (1.0, 1.1, 3.0, 100, 11.0, 15.5, 2, 11.0, 13.5),
    "heritage-streetcar":   (1.0, 1.1, 2.5, 160, 19.0, 26.0, 4, 15.0, 7),
    "tram":                 (1.3, 1.2, 2.8, 600, 40.0, 55.0, 6, 18.0, 8),
    "metro-car":            (1.2, 1.1, 1.4, 500, 32.0, 45.0, 4, 100.0, 4),
    "commuter-train-car":   (1.0, 0.9, 1.2, 1000, 45.0, 60.0, 4, 150.0, 3.5),
    "high-speed-power-car": (0.5, 0.6, 1.0, 4400, 68.0, 68.0, 4, 150.0, 3.5),
    "high-speed-coach":     (0, 0.6, 1.0, 0, 40.0, 45.0, 4, 150.0, 0),
    "electric-locomotive":  (0.3, 0.4, 0.6, 6400, 84.0, 84.0, 4, 80.0, 2.5),
    "container-wagon":      (0, 0.4, 0.6, 0, 20.0, 80.0, 4, 75.0, 0),
    "tank-wagon":           (0, 0.4, 0.6, 0, 24.0, 84.0, 4, 75.0, 0),
    "hopper-wagon":         (0, 0.4, 0.6, 0, 23.0, 88.0, 4, 75.0, 0),
    "ro-pax-ferry":         (0.05, 0.05, 0.1, 12000, 5500.0, 8000.0, 0, 300.0, 0),
    "container-feeder":     (0.03, 0.03, 0.06, 9000, 4500.0, 18200.0, 0, 450.0, 0),
    "fishing-trawler":      (0.1, 0.1, 0.2, 500, 150.0, 220.0, 0, 60.0, 0),
    "cruise-ship-expedition": (0.05, 0.05, 0.1, 8000, 4500.0, 6000.0, 0, 250.0, 0),
    "cruise-ship-small":    (0.04, 0.04, 0.08, 20000, 14000.0, 18000.0, 0, 400.0, 0),
    "cruise-ship-midsize":  (0.04, 0.04, 0.08, 40000, 30000.0, 38000.0, 0, 550.0, 0),
    "cruise-ship":          (0.04, 0.04, 0.08, 60000, 45000.0, 55000.0, 0, 650.0, 0),
    "cruise-ship-mega":     (0.03, 0.03, 0.06, 95000, 75000.0, 90000.0, 0, 800.0, 0),
    "passenger-catamaran":  (0.3, 0.3, 0.6, 4000, 120.0, 160.0, 0, 120.0, 0),
    "motor-launch":         (0.4, 0.4, 0.8, 60, 2.5, 3.5, 0, 12.0, 0),
    "sailing-yacht":        (0.2, 0.2, 0.4, 30, 7.5, 9.0, 0, 15.0, 0),
    "river-barge":          (0.05, 0.05, 0.1, 900, 550.0, 2050.0, 0, 150.0, 0),
    "oil-tanker":           (0.02, 0.02, 0.05, 9500, 11000.0, 56000.0, 0, 800.0, 0),
    "lng-carrier":          (0.02, 0.02, 0.04, 26000, 32000.0, 110000.0, 0, 1200.0, 0),
    "river-tank-barge":     (0.05, 0.05, 0.1, 1000, 600.0, 2600.0, 0, 150.0, 0),
    "harbour-tug":          (0.2, 0.2, 0.4, 3800, 400.0, 550.0, 0, 30.0, 0),
    "narrow-body-airliner": (2.0, 2.0, 4.0, 20000, 42.0, 79.0, 0, 22.0, 0),
    "regional-turboprop":   (2.2, 2.0, 3.5, 3700, 13.5, 23.0, 0, 18.0, 0),
    "helicopter":           (2.0, 2.0, 3.0, 940, 1.9, 3.0, 0, 0, 0),
    "evtol-air-taxi":       (2.0, 2.0, 3.0, 600, 1.6, 2.2, 0, 0, 0),
    "hot-air-balloon":      (0.2, 0.2, 0.5, 0, 0.4, 0.85, 0, 0, 0),
    "police-helicopter":    (2.0, 2.0, 3.0, 940, 2.0, 3.0, 0, 0, 0),
    "airship":              (0.3, 0.3, 0.6, 450, 6.5, 8.0, 0, 0, 0),
}

# Columns: primary, per km, range km, secondary, per km, range km, powertrain;
# then CO2 g/km, NOx g/km, particulates mg/km, noise dB(A) at 7.5 m.
# Per km in the source's unit: litres (petrol, diesel, kerosene, fuel oil),
# kilograms (LPG, CNG, LNG, hydrogen), kWh (battery, overhead wire, third rail).
ENERGY = {
    "hatchback":            ("petrol", 0.06, 750, None, 0, 0, "single", 139, 0.03, 1, 70),
    "saloon":               ("diesel", 0.055, 1000, None, 0, 0, "single", 145, 0.08, 2, 70),
    "estate":               ("battery", 0.18, 420, None, 0, 0, "single", 0, 0, 0, 66),
    "taxi":                 ("petrol", 0.048, 900, "battery", 0, 2, "parallel", 111, 0.02, 1, 68),
    "robotaxi":             ("battery", 0.19, 450, None, 0, 0, "single", 0, 0, 0, 62),
    "police-car":           ("diesel", 0.07, 900, None, 0, 0, "single", 185, 0.08, 2, 71),
    "panel-van":            ("diesel", 0.09, 900, None, 0, 0, "single", 238, 0.125, 3, 72),
    "rigid-lorry":          ("diesel", 0.25, 1200, None, 0, 0, "single", 660, 0.4, 10, 78),
    "articulated-lorry":    ("diesel", 0.32, 3000, None, 0, 0, "single", 845, 0.5, 15, 80),
    "city-bus":             ("diesel", 0.42, 500, None, 0, 0, "single", 1110, 0.6, 15, 77),
    "articulated-bus":      ("diesel", 0.48, 550, "battery", 0, 1, "parallel", 1270, 0.5, 12, 75),
    "biarticulated-bus":    ("diesel", 0.6, 550, "battery", 0, 1, "parallel", 1600, 0.6, 14, 76),
    "autonomous-shuttle":   ("battery", 0.25, 120, None, 0, 0, "single", 0, 0, 0, 58),
    "electric-midibus":     ("battery", 0.9, 250, None, 0, 0, "single", 0, 0, 0, 66),
    "electric-minibus":     ("battery", 0.35, 200, None, 0, 0, "single", 0, 0, 0, 64),
    "trolleybus":           ("overhead_wire", 1.8, 0, "battery", 2.0, 20, "dual_mode", 0, 0, 0, 70),
    "coach":                ("diesel", 0.30, 1500, None, 0, 0, "single", 790, 0.4, 10, 78),
    "articulated-trolleybus": ("overhead_wire", 2.4, 0, "battery", 2.6, 20, "dual_mode", 0, 0, 0, 70),
    "double-deck-coach":    ("diesel", 0.34, 1400, None, 0, 0, "single", 900, 0.45, 10, 78),
    "fire-engine":          ("diesel", 0.40, 500, None, 0, 0, "single", 1060, 0.6, 15, 80),
    "ambulance":            ("diesel", 0.14, 700, None, 0, 0, "single", 370, 0.2, 4, 73),
    "refuse-truck":         ("cng", 0.75, 300, None, 0, 0, "single", 2060, 0.3, 5, 77),
    "hearse":               ("diesel", 0.08, 900, None, 0, 0, "single", 210, 0.08, 2, 70),
    "tank-lorry":           ("diesel", 0.30, 1200, None, 0, 0, "single", 790, 0.45, 12, 79),
    "bicycle":              ("muscle", 0, 0, None, 0, 0, "single", 0, 0, 0, 0),
    "motorcycle":           ("petrol", 0.045, 350, None, 0, 0, "single", 104, 0.06, 1, 77),
    "heritage-tram":        ("overhead_wire", 1.5, 0, None, 0, 0, "single", 0, 0, 0, 78),
    "hill-tram":            ("overhead_wire", 1.6, 0, None, 0, 0, "single", 0, 0, 0, 78),
    "heritage-streetcar":   ("overhead_wire", 2.2, 0, None, 0, 0, "single", 0, 0, 0, 79),
    "tram":                 ("overhead_wire", 3.5, 0, None, 0, 0, "single", 0, 0, 0, 74),
    "metro-car":            ("third_rail", 2.8, 0, None, 0, 0, "single", 0, 0, 0, 80),
    "commuter-train-car":   ("overhead_wire", 4.5, 0, None, 0, 0, "single", 0, 0, 0, 82),
    "high-speed-power-car": ("overhead_wire", 10.0, 0, None, 0, 0, "single", 0, 0, 0, 100),
    "high-speed-coach":     ("none", 0, 0, None, 0, 0, "single", 0, 0, 0, 0),
    "electric-locomotive":  ("overhead_wire", 15.0, 0, None, 0, 0, "single", 0, 0, 0, 88),
    "container-wagon":      ("none", 0, 0, None, 0, 0, "single", 0, 0, 0, 0),
    "tank-wagon":           ("none", 0, 0, None, 0, 0, "single", 0, 0, 0, 0),
    "hopper-wagon":         ("none", 0, 0, None, 0, 0, "single", 0, 0, 0, 0),
    "ro-pax-ferry":         ("diesel", 80, 5000, None, 0, 0, "single", 211000, 3000, 92000, 85),
    "container-feeder":     ("fuel_oil", 48, 15000, None, 0, 0, "single", 150000, 2450, 270000, 85),
    "fishing-trawler":      ("diesel", 5, 6000, None, 0, 0, "single", 13200, 250, 15000, 82),
    "cruise-ship-expedition": ("diesel", 20, 15000, None, 0, 0, "single", 53000, 750, 23000, 82),
    "cruise-ship-small":    ("fuel_oil", 55, 12000, None, 0, 0, "single", 170000, 2800, 300000, 85),
    "cruise-ship-midsize":  ("fuel_oil", 100, 12000, None, 0, 0, "single", 310000, 5100, 560000, 85),
    "cruise-ship":          ("fuel_oil", 150, 12000, None, 0, 0, "single", 465000, 7650, 840000, 85),
    "cruise-ship-mega":     ("lng", 180, 10000, None, 0, 0, "single", 495000, 1800, 9000, 85),
    "passenger-catamaran":  ("diesel", 9, 600, None, 0, 0, "single", 24000, 300, 8000, 82),
    "motor-launch":         ("diesel", 0.25, 300, None, 0, 0, "single", 660, 6, 300, 72),
    "sailing-yacht":        ("wind", 0, 0, "diesel", 0.3, 400, "dual_mode", 150, 1.5, 80, 50),
    "river-barge":          ("diesel", 3.0, 3000, None, 0, 0, "single", 7900, 100, 3000, 78),
    "oil-tanker":           ("fuel_oil", 60, 18000, None, 0, 0, "single", 190000, 3000, 330000, 85),
    "lng-carrier":          ("lng", 140, 20000, None, 0, 0, "single", 380000, 900, 20000, 85),
    "river-tank-barge":     ("diesel", 3.3, 3000, None, 0, 0, "single", 8700, 110, 3300, 78),
    "harbour-tug":          ("diesel", 18, 2000, None, 0, 0, "single", 47000, 900, 25000, 85),
    "narrow-body-airliner": ("kerosene", 3.8, 6000, None, 0, 0, "single", 9500, 36, 100, 125),
    "regional-turboprop":   ("kerosene", 1.85, 1500, None, 0, 0, "single", 4700, 15, 60, 115),
    "helicopter":           ("kerosene", 1.1, 650, None, 0, 0, "single", 2800, 8, 40, 105),
    "evtol-air-taxi":       ("battery", 1.2, 150, None, 0, 0, "single", 0, 0, 0, 70),
    "hot-air-balloon":      ("lpg", 2.7, 30, None, 0, 0, "single", 8100, 5, 0, 85),
    "police-helicopter":    ("kerosene", 1.1, 650, None, 0, 0, "single", 2800, 8, 40, 105),
    "airship":              ("avgas", 0.55, 900, None, 0, 0, "single", 1270, 4, 20, 75),
}

# Columns: price EUR, life years, life km, depreciation ("straight_line" or a
# declining-balance percentage per year), residual %, maintenance EUR/km,
# maintenance EUR/year, maintenance growth %/year, mean km between failures,
# share of wear from age.
COSTS = {
    "hatchback":            (22_000, 15, 200_000, 15, 5, 0.05, 450, 6, 60_000, 0.5),
    "saloon":               (38_000, 15, 250_000, 16, 5, 0.06, 500, 6, 60_000, 0.5),
    "estate":               (45_000, 15, 250_000, 18, 5, 0.03, 350, 5, 80_000, 0.5),
    "taxi":                 (34_000, 7, 500_000, 25, 5, 0.06, 600, 8, 70_000, 0.3),
    "robotaxi":             (150_000, 6, 600_000, "straight_line", 10, 0.08, 4000, 6, 60_000, 0.3),
    "police-car":           (42_000, 6, 250_000, 25, 5, 0.08, 900, 8, 50_000, 0.3),
    "panel-van":            (42_000, 10, 300_000, 18, 5, 0.08, 700, 6, 60_000, 0.4),
    "rigid-lorry":          (110_000, 12, 800_000, 14, 5, 0.12, 2500, 5, 80_000, 0.4),
    "articulated-lorry":    (160_000, 10, 1_200_000, 15, 8, 0.11, 3500, 5, 100_000, 0.3),
    "city-bus":             (280_000, 15, 900_000, "straight_line", 3, 0.35, 3000, 4, 15_000, 0.4),
    "articulated-bus":      (480_000, 15, 900_000, "straight_line", 3, 0.45, 4000, 4, 14_000, 0.4),
    "biarticulated-bus":    (750_000, 15, 1_000_000, "straight_line", 3, 0.6, 6000, 4, 12_000, 0.4),
    "autonomous-shuttle":   (350_000, 8, 300_000, "straight_line", 5, 0.25, 8000, 6, 15_000, 0.5),
    "electric-midibus":     (380_000, 12, 700_000, "straight_line", 3, 0.18, 2500, 4, 20_000, 0.4),
    "electric-minibus":     (150_000, 8, 400_000, "straight_line", 5, 0.10, 1500, 5, 30_000, 0.4),
    "trolleybus":           (750_000, 20, 1_200_000, "straight_line", 3, 0.30, 3000, 3, 20_000, 0.4),
    "coach":                (350_000, 15, 1_500_000, 12, 5, 0.20, 4000, 5, 40_000, 0.4),
    "articulated-trolleybus": (1_100_000, 20, 1_200_000, "straight_line", 3, 0.40, 4000, 3, 18_000, 0.4),
    "double-deck-coach":    (480_000, 15, 1_500_000, 12, 5, 0.26, 5000, 5, 35_000, 0.4),
    "fire-engine":          (400_000, 20, 150_000, "straight_line", 5, 1.00, 8000, 4, 15_000, 0.7),
    "ambulance":            (140_000, 7, 300_000, "straight_line", 5, 0.15, 3000, 6, 30_000, 0.4),
    "refuse-truck":         (300_000, 10, 250_000, "straight_line", 5, 1.20, 6000, 6, 8_000, 0.4),
    "hearse":               (90_000, 10, 300_000, 15, 5, 0.08, 1200, 6, 60_000, 0.5),
    "tank-lorry":           (150_000, 12, 900_000, 14, 5, 0.14, 3500, 5, 70_000, 0.4),
    "bicycle":              (700, 10, 30_000, 20, 5, 0.02, 60, 5, 4_000, 0.5),
    "motorcycle":           (9_000, 12, 100_000, 15, 5, 0.06, 300, 6, 30_000, 0.5),
    "heritage-tram":        (900_000, 60, 2_500_000, "straight_line", 10, 2.00, 30_000, 2, 8_000, 0.6),
    "hill-tram":            (950_000, 60, 2_500_000, "straight_line", 10, 2.20, 32_000, 2, 7_000, 0.6),
    "heritage-streetcar":   (1_500_000, 60, 3_000_000, "straight_line", 10, 2.50, 40_000, 2, 9_000, 0.6),
    "tram":                 (3_200_000, 30, 2_500_000, "straight_line", 2, 1.20, 25_000, 3, 25_000, 0.5),
    "metro-car":            (2_000_000, 35, 4_000_000, "straight_line", 2, 0.60, 20_000, 2, 50_000, 0.5),
    "commuter-train-car":   (2_500_000, 35, 6_000_000, "straight_line", 2, 0.80, 25_000, 2, 60_000, 0.5),
    "high-speed-power-car": (9_000_000, 30, 15_000_000, "straight_line", 2, 3.00, 80_000, 2, 100_000, 0.4),
    "high-speed-coach":     (2_500_000, 30, 15_000_000, "straight_line", 2, 0.70, 20_000, 2, 300_000, 0.5),
    "electric-locomotive":  (4_500_000, 35, 8_000_000, "straight_line", 3, 1.50, 60_000, 2, 100_000, 0.4),
    "container-wagon":      (130_000, 40, 4_000_000, "straight_line", 3, 0.06, 3000, 2, 300_000, 0.5),
    "tank-wagon":           (150_000, 40, 4_000_000, "straight_line", 3, 0.07, 4000, 2, 300_000, 0.5),
    "hopper-wagon":         (120_000, 40, 4_000_000, "straight_line", 3, 0.06, 3000, 2, 300_000, 0.5),
    "ro-pax-ferry":         (60_000_000, 30, 4_500_000, "straight_line", 8, 15.0, 1_500_000, 3, 50_000, 0.6),
    "container-feeder":     (25_000_000, 25, 3_000_000, "straight_line", 10, 5.0, 1_000_000, 3, 60_000, 0.6),
    "fishing-trawler":      (3_000_000, 30, 1_200_000, "straight_line", 5, 3.0, 120_000, 3, 20_000, 0.6),
    "cruise-ship-expedition": (150_000_000, 35, 3_000_000, "straight_line", 10, 20.0, 3_000_000, 3, 40_000, 0.6),
    "cruise-ship-small":    (300_000_000, 35, 3_500_000, "straight_line", 10, 40.0, 8_000_000, 3, 40_000, 0.6),
    "cruise-ship-midsize":  (600_000_000, 35, 3_500_000, "straight_line", 10, 70.0, 15_000_000, 3, 40_000, 0.6),
    "cruise-ship":          (900_000_000, 35, 3_500_000, "straight_line", 10, 100.0, 22_000_000, 3, 40_000, 0.6),
    "cruise-ship-mega":     (1_400_000_000, 35, 3_500_000, "straight_line", 10, 150.0, 35_000_000, 3, 40_000, 0.6),
    "passenger-catamaran":  (8_000_000, 25, 2_500_000, "straight_line", 8, 6.0, 300_000, 3, 30_000, 0.6),
    "motor-launch":         (60_000, 30, 150_000, 8, 5, 0.3, 2500, 4, 5_000, 0.6),
    "sailing-yacht":        (250_000, 35, 200_000, 7, 10, 0.5, 8000, 3, 6_000, 0.7),
    "river-barge":          (2_500_000, 50, 3_000_000, "straight_line", 5, 2.0, 80_000, 2, 20_000, 0.6),
    "oil-tanker":           (40_000_000, 25, 4_000_000, "straight_line", 10, 6.0, 1_500_000, 3, 60_000, 0.6),
    "lng-carrier":          (220_000_000, 35, 6_000_000, "straight_line", 10, 15.0, 5_000_000, 3, 80_000, 0.6),
    "river-tank-barge":     (4_000_000, 40, 3_000_000, "straight_line", 5, 2.5, 100_000, 2, 20_000, 0.6),
    "harbour-tug":          (9_000_000, 35, 1_000_000, "straight_line", 5, 8.0, 400_000, 3, 15_000, 0.6),
    "narrow-body-airliner": (50_000_000, 25, 50_000_000, "straight_line", 10, 3.0, 500_000, 3, 100_000, 0.4),
    "regional-turboprop":   (25_000_000, 25, 25_000_000, "straight_line", 10, 2.0, 250_000, 3, 80_000, 0.4),
    "helicopter":           (7_000_000, 25, 3_000_000, "straight_line", 15, 8.0, 150_000, 4, 20_000, 0.4),
    "evtol-air-taxi":       (4_500_000, 15, 2_000_000, "straight_line", 10, 3.0, 120_000, 4, 15_000, 0.4),
    "hot-air-balloon":      (50_000, 10, 5_000, "straight_line", 5, 2.0, 3000, 5, 1_000, 0.5),
    "police-helicopter":    (7_500_000, 25, 3_000_000, "straight_line", 15, 8.0, 180_000, 4, 20_000, 0.4),
    "airship":              (15_000_000, 25, 2_000_000, "straight_line", 10, 30.0, 600_000, 4, 10_000, 0.6),
}


# Track gauge of each rail vehicle, mm; any rail vehicle not listed runs on standard gauge.
GAUGE = {
    "hill-tram": 1000,
}


def fnum(v):
    """Like num, to four decimals: small rates and masses."""
    return repr(float(round(v + 0.0, 4)))


def spec_toml(v):
    """The [vehicle] keys after role, and the [vehicle_*] tables."""
    vid = LEFT_HAND.get(v["id"], v["id"])
    (seats, standing, wheelchair, crew, cargo_m3, cargo_kind, doors, boarding, step_free, loading, units) = CAPACITY[vid]
    if seats + standing != v["passengers"]:
        sys.exit(f"{vid}: seats + standing must equal passengers")
    (acc, brake, emergency, power, empty, gross, axles, turn, grade) = PERFORMANCE[vid]
    (primary, p_km, p_range, secondary, s_km, s_range, powertrain, co2, nox, pm, noise) = ENERGY[vid]
    (price, life_y, life_km, depreciation, residual, maint_km, maint_y, growth, mdbf, age_share) = COSTS[vid]
    wear_year = round(90 * age_share / life_y, 3)
    wear_100k = round(90 * (1 - age_share) / (life_km / 100_000), 4)
    lines = [
        f"seats = {seats}",
        f"standing = {standing}",
        f"wheelchair_spaces = {wheelchair}",
        f"crew = {crew}",
        f"cargo_m3 = {fnum(cargo_m3)}",
    ]
    if cargo_kind:
        lines.append(f"cargo_kind = {quote(cargo_kind)}")
    lines += [
        f"doors = {doors}",
        f"boarding_s = {fnum(boarding)}",
        f"step_free = {'true' if step_free else 'false'}",
        f"loading_min = {fnum(loading)}",
        f"max_units = {units}",
    ] + ([f"gauge_mm = {GAUGE.get(vid, 1435)}"] if v["mode"] == "rail" else []) + [
        "",
        "[vehicle_performance]",
        f"acceleration_ms2 = {fnum(acc)}",
        f"braking_ms2 = {fnum(brake)}",
        f"emergency_braking_ms2 = {fnum(emergency)}",
        f"power_kw = {fnum(power)}",
        f"empty_mass_t = {fnum(empty)}",
        f"gross_mass_t = {fnum(gross)}",
        f"axles = {axles}",
        f"turning_radius_m = {fnum(turn)}",
        f"max_gradient_pct = {fnum(grade)}",
        "",
        "[vehicle_energy]",
        f"primary = {quote(primary)}",
        f"primary_per_km = {fnum(p_km)}",
        f"primary_range_km = {fnum(p_range)}",
    ]
    if secondary:
        lines += [
            f"secondary = {quote(secondary)}",
            f"secondary_per_km = {fnum(s_km)}",
            f"secondary_range_km = {fnum(s_range)}",
        ]
    lines += [
        f"powertrain = {quote(powertrain)}",
        "",
        "[vehicle_emissions]",
        f"co2_g_per_km = {fnum(co2)}",
        f"nox_g_per_km = {fnum(nox)}",
        f"pm_mg_per_km = {fnum(pm)}",
        f"noise_db = {fnum(noise)}",
        "",
        "[vehicle_costs]",
        f"price_eur = {fnum(price)}",
        f"life_years = {fnum(life_y)}",
        f"life_km = {fnum(life_km)}",
    ]
    if depreciation == "straight_line":
        lines.append('depreciation = "straight_line"')
    else:
        lines += ['depreciation = "declining_balance"', f"depreciation_pct_per_year = {fnum(depreciation)}"]
    lines += [
        f"residual_pct = {fnum(residual)}",
        f"maintenance_eur_per_km = {fnum(maint_km)}",
        f"maintenance_eur_per_year = {fnum(maint_y)}",
        f"maintenance_growth_pct_per_year = {fnum(growth)}",
        f"mdbf_km = {fnum(mdbf)}",
        f"wear_pct_per_year = {fnum(wear_year)}",
        f"wear_pct_per_100k_km = {fnum(wear_100k)}",
    ]
    return lines


# =============================================================================
# Writing
# =============================================================================

# What each vehicle is for: traffic draws a "car" for a car trip, a "bus" for a bus. See docs/ASSETS.md.
ROLES = {
    "hatchback": "car", "saloon": "car", "estate": "car", "taxi": "taxi", "police-car": "police",
    "panel-van": "van", "rigid-lorry": "lorry", "articulated-lorry": "lorry", "city-bus": "bus",
    "articulated-bus": "bus", "electric-midibus": "bus", "electric-minibus": "bus", "trolleybus": "trolleybus", "articulated-trolleybus": "trolleybus", "coach": "coach", "double-deck-coach": "coach", "fire-engine": "fire",
    "ambulance": "ambulance", "refuse-truck": "refuse", "bicycle": "bicycle", "motorcycle": "motorcycle",
    "tram": "tram", "heritage-tram": "tram", "hill-tram": "tram", "heritage-streetcar": "tram", "metro-car": "metro", "commuter-train-car": "train", "high-speed-power-car": "train",
    "high-speed-coach": "train", "electric-locomotive": "locomotive", "container-wagon": "wagon",
    "tank-wagon": "wagon", "hopper-wagon": "wagon", "ro-pax-ferry": "ship", "container-feeder": "ship",
    "fishing-trawler": "ship", "narrow-body-airliner": "aircraft", "regional-turboprop": "aircraft",
    "helicopter": "aircraft", "hot-air-balloon": "aircraft",
    "evtol-air-taxi": "aircraft", "biarticulated-bus": "bus", "autonomous-shuttle": "bus", "robotaxi": "taxi",
    "oil-tanker": "ship", "lng-carrier": "ship", "river-tank-barge": "ship",
    "hearse": "car", "tank-lorry": "lorry", "cruise-ship-expedition": "ship", "cruise-ship-small": "ship",
    "cruise-ship-midsize": "ship", "cruise-ship": "ship", "cruise-ship-mega": "ship", "passenger-catamaran": "ship",
    "motor-launch": "ship", "sailing-yacht": "ship", "river-barge": "ship", "harbour-tug": "ship",
    "police-helicopter": "aircraft", "airship": "aircraft",
}


def vehicle_toml(v, lo, hi):
    lines = [
        "# OpenSkylines asset. Lengths in metres, model axes (+Y up, front faces +Z). See docs/ASSETS.md.",
        "# Generated by Tools/assets/europe_vehicles.py: change the script, not this file.",
        f"id = {quote(v['id'])}",
        f"name = {quote(v['name'])}",
        f"description = {quote(v['description'])}",
        'type = "vehicle"',
        "zones = []",
        'model = "model.glb"',
        'model_units = "m"',
        f"width_m = {num(hi[0] - lo[0])}",
        f"depth_m = {num(hi[2] - lo[2])}",
        f"height_m = {num(hi[1] - max(0.0, lo[1]))}",
        "storeys = 1",
    ] + ([f"traffic_side = {quote('left' if v['id'] in LEFT_HAND else 'right')}"] if v["id"] in SIDED else []) + date_lines(v["id"]) + [
        "",
        "[vehicle]",
        f"mode = {quote(v['mode'])}",
        f"max_speed_kmh = {num(v['speed'])}",
        f"passengers = {v['passengers']}",
        f"cargo_t = {num(v['cargo'])}",
        f"role = {quote(ROLES[LEFT_HAND.get(v['id'], v['id'])])}",
    ] + spec_toml(v) + [""]
    return "\n".join(lines)


MANIFEST = f"""# The base game's generic European vehicles: road, rail, water and air.
# Generated by Tools/assets/europe_vehicles.py; see docs/ASSETS.md.
id = "{PACKAGE_ID}"
name = "European vehicles"
description = "Cars, vans, lorries, buses, service vehicles, bicycles, trams, trains, wagons, ships and aircraft, at true scale."
author = "OpenSkylines"
version = "{PACKAGE_VERSION}"
game = ">=0.1"
kind = ["assets"]
category = "vehicles"
"""


def check_doors(vid, m):
    """Refuses a model whose door leaves, slid fully open, would leave the
    body (the game slides each leaf its own depth along Z)."""
    lo, hi = m.bounds()
    for name, origin, c in m.children:
        if name not in ("door+z", "door-z"):
            continue
        clo, chi = c.bounds()
        shift = (chi[2] - clo[2]) * (1 if name == "door+z" else -1)
        z0, z1 = origin[2] + clo[2] + shift, origin[2] + chi[2] + shift
        if z0 < lo[2] - 1e-3 or z1 > hi[2] + 1e-3:
            raise SystemExit(f"{vid}: door leaf {name} at z {origin[2]:.2f} opens beyond the body ({z0:.2f} to {z1:.2f})")


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--out", default=DEFAULT_OUT)
    ap.add_argument("--list", action="store_true", help="print each vehicle's size and triangles")
    args = ap.parse_args()

    assets_dir = os.path.join(args.out, "assets")
    os.makedirs(assets_dir, exist_ok=True)
    wanted = {v["id"] for v in VEHICLES}
    if len(wanted) != len(VEHICLES):
        sys.exit("duplicate vehicle ids")
    for entry in sorted(os.listdir(assets_dir)):
        base = entry[:-5] if entry.endswith(".meta") else entry
        if base not in wanted:
            path = os.path.join(assets_dir, entry)
            shutil.rmtree(path) if os.path.isdir(path) else os.remove(path)

    with open(os.path.join(args.out, "manifest.toml"), "w", encoding="utf-8", newline="\n") as f:
        f.write(MANIFEST)

    for v in VEHICLES:
        m = Mesh()
        v["build"](m)
        check_doors(v["id"], m)
        lo, hi = m.bounds()
        folder = os.path.join(assets_dir, v["id"])
        os.makedirs(folder, exist_ok=True)
        write_glb(m, os.path.join(folder, "model.glb"), v["id"])
        with open(os.path.join(folder, "asset.toml"), "w", encoding="utf-8", newline="\n") as f:
            f.write(vehicle_toml(v, lo, hi))
        if args.list:
            print(f"{v['id']:24} {hi[0]-lo[0]:6.2f} w {hi[2]-lo[2]:7.2f} l {hi[1]-max(0, lo[1]):6.2f} h  below {min(0, lo[1]):6.2f}  {m.triangles():6d} tris")
    write_metas(args.out)
    print(f"{len(VEHICLES)} vehicles written to {os.path.relpath(args.out, REPO)}")


if __name__ == "__main__":
    main()
