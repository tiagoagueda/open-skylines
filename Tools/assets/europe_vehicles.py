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
import os
import shutil
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from lowpoly import Mesh, write_glb  # noqa: E402
from asset_dates import date_lines  # noqa: E402
from europe_starter import REPO, num, quote, write_metas  # noqa: E402

PACKAGE_ID = "core.europe-vehicles"
PACKAGE_VERSION = "1.3.0"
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
    yb = 1.6
    m.ellipsoid("red_paint", 0, yb, 1.2, 1.0, 1.05, 2.4, seg=10, rings=5)
    m.ellipsoid("glass", 0, yb + 0.15, 2.6, 0.85, 0.75, 1.1, seg=10, rings=4)
    m.tube("red_paint", (0, yb + 0.3, -0.8), (0, yb + 0.6, -6.6), 0.45, 0.15, seg=8)
    fin(m, "red_paint", -5.8, 1.2, 0.7, 1.4, 0.6, yb + 0.5, 0.15)
    m.box("paint_grey", -0.2, 0.2, yb + 1.0, yb + 1.45, 0.6, 1.4)
    for a, b in (((-5.5, 0.0), (5.5, 0.0)), ((0.0, -4.4), (0.0, 6.6))):
        m.beam("paint_black", (a[0], yb + 1.55, a[1] + 1.0 if a[0] else a[1]), (b[0], yb + 1.55, b[1] + 1.0 if b[0] else b[1]), 0.12)
    for sx in (-1, 1):
        m.box("paint_black", sx * 1.1 - 0.05, sx * 1.1 + 0.05, 0.0, 0.08, -0.6, 2.8)
        for z in (0.0, 1.9):
            m.beam("paint_black", (sx * 1.1, 0.05, z), (sx * 0.6, yb - 0.6, z), 0.06)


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
    "police-car":           (3, 0, 0, 2, 0.5, "", 2, 5, False, 0, 1),
    "panel-van":            (2, 0, 0, 1, 11.0, "parcels", 1, 5, False, 15, 1),
    "rigid-lorry":          (1, 0, 0, 1, 40.0, "general", 1, 5, False, 30, 1),
    "articulated-lorry":    (1, 0, 0, 1, 90.0, "general", 1, 5, False, 45, 1),
    "city-bus":             (30, 60, 1, 1, 0, "", 3, 2.0, True, 0, 1),
    "articulated-bus":      (45, 95, 2, 1, 0, "", 4, 2.0, True, 0, 1),
    "electric-midibus":     (20, 35, 1, 1, 0, "", 2, 2.5, True, 0, 1),
    "electric-minibus":     (14, 8, 1, 1, 0, "", 1, 4.0, True, 0, 1),
    "trolleybus":           (30, 60, 1, 1, 0, "", 3, 2.0, True, 0, 1),
    "coach":                (53, 0, 1, 1, 0, "", 1, 4.0, False, 0, 1),
    "fire-engine":          (5, 0, 0, 1, 2.0, "water", 2, 3, False, 10, 1),
    "ambulance":            (2, 0, 1, 2, 0, "", 1, 30, False, 0, 1),
    "refuse-truck":         (3, 0, 0, 1, 21.0, "refuse", 1, 4, False, 30, 1),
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
    "narrow-body-airliner": (180, 0, 0, 6, 37.0, "general", 1, 5, False, 30, 1),
    "regional-turboprop":   (70, 0, 0, 4, 10.0, "general", 1, 5, False, 20, 1),
    "helicopter":           (6, 0, 0, 1, 0, "", 2, 8, False, 0, 1),
    "hot-air-balloon":      (4, 0, 0, 1, 0, "", 1, 20, False, 0, 1),
}

# Columns: acceleration m/s2, service braking, emergency braking, power kW,
# empty t, gross t, axles, turning radius m, max gradient %.
PERFORMANCE = {
    "hatchback":            (2.8, 3.0, 9.0, 75, 1.15, 1.6, 2, 5.3, 30),
    "saloon":               (3.0, 3.0, 9.5, 110, 1.5, 2.0, 2, 5.6, 30),
    "estate":               (3.5, 3.0, 9.0, 150, 2.0, 2.5, 2, 5.6, 30),
    "taxi":                 (2.8, 3.0, 9.0, 90, 1.45, 1.95, 2, 5.6, 30),
    "police-car":           (3.5, 3.5, 9.5, 140, 1.7, 2.3, 2, 5.6, 30),
    "panel-van":            (2.0, 2.5, 8.0, 120, 2.1, 3.5, 2, 6.5, 25),
    "rigid-lorry":          (1.2, 2.0, 6.5, 210, 8.0, 18.0, 2, 9.0, 20),
    "articulated-lorry":    (0.8, 1.8, 6.0, 330, 15.0, 40.0, 6, 12.5, 15),
    "city-bus":             (1.3, 1.3, 5.0, 220, 11.5, 19.0, 2, 11.0, 15),
    "articulated-bus":      (1.2, 1.3, 5.0, 250, 17.0, 29.0, 3, 11.8, 14),
    "electric-midibus":     (1.3, 1.3, 5.0, 160, 8.5, 13.0, 2, 8.0, 16),
    "electric-minibus":     (1.5, 2.0, 6.5, 100, 3.6, 5.0, 2, 7.0, 18),
    "trolleybus":           (1.5, 1.3, 5.0, 250, 13.0, 20.0, 2, 11.0, 16),
    "coach":                (1.0, 2.0, 6.0, 330, 14.5, 24.0, 3, 11.5, 18),
    "fire-engine":          (1.5, 2.5, 6.5, 240, 11.0, 16.0, 2, 9.0, 20),
    "ambulance":            (2.2, 2.5, 7.5, 120, 4.0, 5.0, 2, 7.0, 25),
    "refuse-truck":         (1.0, 2.0, 6.0, 250, 13.0, 26.0, 3, 9.5, 15),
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
    "narrow-body-airliner": (2.0, 2.0, 4.0, 20000, 42.0, 79.0, 0, 22.0, 0),
    "regional-turboprop":   (2.2, 2.0, 3.5, 3700, 13.5, 23.0, 0, 18.0, 0),
    "helicopter":           (2.0, 2.0, 3.0, 940, 1.9, 3.0, 0, 0, 0),
    "hot-air-balloon":      (0.2, 0.2, 0.5, 0, 0.4, 0.85, 0, 0, 0),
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
    "police-car":           ("diesel", 0.07, 900, None, 0, 0, "single", 185, 0.08, 2, 71),
    "panel-van":            ("diesel", 0.09, 900, None, 0, 0, "single", 238, 0.125, 3, 72),
    "rigid-lorry":          ("diesel", 0.25, 1200, None, 0, 0, "single", 660, 0.4, 10, 78),
    "articulated-lorry":    ("diesel", 0.32, 3000, None, 0, 0, "single", 845, 0.5, 15, 80),
    "city-bus":             ("diesel", 0.42, 500, None, 0, 0, "single", 1110, 0.6, 15, 77),
    "articulated-bus":      ("diesel", 0.48, 550, "battery", 0, 1, "parallel", 1270, 0.5, 12, 75),
    "electric-midibus":     ("battery", 0.9, 250, None, 0, 0, "single", 0, 0, 0, 66),
    "electric-minibus":     ("battery", 0.35, 200, None, 0, 0, "single", 0, 0, 0, 64),
    "trolleybus":           ("overhead_wire", 1.8, 0, "battery", 2.0, 20, "dual_mode", 0, 0, 0, 70),
    "coach":                ("diesel", 0.30, 1500, None, 0, 0, "single", 790, 0.4, 10, 78),
    "fire-engine":          ("diesel", 0.40, 500, None, 0, 0, "single", 1060, 0.6, 15, 80),
    "ambulance":            ("diesel", 0.14, 700, None, 0, 0, "single", 370, 0.2, 4, 73),
    "refuse-truck":         ("cng", 0.75, 300, None, 0, 0, "single", 2060, 0.3, 5, 77),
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
    "narrow-body-airliner": ("kerosene", 3.8, 6000, None, 0, 0, "single", 9500, 36, 100, 125),
    "regional-turboprop":   ("kerosene", 1.85, 1500, None, 0, 0, "single", 4700, 15, 60, 115),
    "helicopter":           ("kerosene", 1.1, 650, None, 0, 0, "single", 2800, 8, 40, 105),
    "hot-air-balloon":      ("lpg", 2.7, 30, None, 0, 0, "single", 8100, 5, 0, 85),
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
    "police-car":           (42_000, 6, 250_000, 25, 5, 0.08, 900, 8, 50_000, 0.3),
    "panel-van":            (42_000, 10, 300_000, 18, 5, 0.08, 700, 6, 60_000, 0.4),
    "rigid-lorry":          (110_000, 12, 800_000, 14, 5, 0.12, 2500, 5, 80_000, 0.4),
    "articulated-lorry":    (160_000, 10, 1_200_000, 15, 8, 0.11, 3500, 5, 100_000, 0.3),
    "city-bus":             (280_000, 15, 900_000, "straight_line", 3, 0.35, 3000, 4, 15_000, 0.4),
    "articulated-bus":      (480_000, 15, 900_000, "straight_line", 3, 0.45, 4000, 4, 14_000, 0.4),
    "electric-midibus":     (380_000, 12, 700_000, "straight_line", 3, 0.18, 2500, 4, 20_000, 0.4),
    "electric-minibus":     (150_000, 8, 400_000, "straight_line", 5, 0.10, 1500, 5, 30_000, 0.4),
    "trolleybus":           (750_000, 20, 1_200_000, "straight_line", 3, 0.30, 3000, 3, 20_000, 0.4),
    "coach":                (350_000, 15, 1_500_000, 12, 5, 0.20, 4000, 5, 40_000, 0.4),
    "fire-engine":          (400_000, 20, 150_000, "straight_line", 5, 1.00, 8000, 4, 15_000, 0.7),
    "ambulance":            (140_000, 7, 300_000, "straight_line", 5, 0.15, 3000, 6, 30_000, 0.4),
    "refuse-truck":         (300_000, 10, 250_000, "straight_line", 5, 1.20, 6000, 6, 8_000, 0.4),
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
    "narrow-body-airliner": (50_000_000, 25, 50_000_000, "straight_line", 10, 3.0, 500_000, 3, 100_000, 0.4),
    "regional-turboprop":   (25_000_000, 25, 25_000_000, "straight_line", 10, 2.0, 250_000, 3, 80_000, 0.4),
    "helicopter":           (7_000_000, 25, 3_000_000, "straight_line", 15, 8.0, 150_000, 4, 20_000, 0.4),
    "hot-air-balloon":      (50_000, 10, 5_000, "straight_line", 5, 2.0, 3000, 5, 1_000, 0.5),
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
    "articulated-bus": "bus", "electric-midibus": "bus", "electric-minibus": "bus", "trolleybus": "trolleybus", "coach": "coach", "fire-engine": "fire",
    "ambulance": "ambulance", "refuse-truck": "refuse", "bicycle": "bicycle", "motorcycle": "motorcycle",
    "tram": "tram", "heritage-tram": "tram", "hill-tram": "tram", "heritage-streetcar": "tram", "metro-car": "metro", "commuter-train-car": "train", "high-speed-power-car": "train",
    "high-speed-coach": "train", "electric-locomotive": "locomotive", "container-wagon": "wagon",
    "tank-wagon": "wagon", "hopper-wagon": "wagon", "ro-pax-ferry": "ship", "container-feeder": "ship",
    "fishing-trawler": "ship", "narrow-body-airliner": "aircraft", "regional-turboprop": "aircraft",
    "helicopter": "aircraft", "hot-air-balloon": "aircraft",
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
