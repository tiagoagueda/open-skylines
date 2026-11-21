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
from europe_starter import REPO, num, quote, write_metas  # noqa: E402

PACKAGE_ID = "core.europe-vehicles"
PACKAGE_VERSION = "1.0.0"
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

def wheels(m, w, axles, r, tyre_w=0.22, mat="tyre"):
    """Pairs of wheels at the given Z positions, track w (outer faces)."""
    for z in axles:
        for sx in (-1, 1):
            m.wheel(mat, sx * (w / 2 - tyre_w / 2), r, z, r, tyre_w)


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
            m.wheel("steel", sx * gauge_w / 2, r, z + dz, r, 0.14, seg=10)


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
def city_bus(m):
    hl = 6.0
    bus_body(m, -hl, hl, "paint_teal")
    wheels(m, 2.55, (-hl + 3.3, hl - 2.7), 0.5, 0.3)


@vehicle("articulated-bus", "Articulated bus", "An 18 m bendy bus for busy routes.", "road", 80, passengers=140)
def articulated_bus(m):
    hl = 9.0
    bus_body(m, hl - 11.0, hl, "paint_teal", rear=False)
    m.box("rubber", -1.2, 1.2, 0.5, 2.9, hl - 11.6, hl - 11.0)
    bus_body(m, -hl, hl - 11.6, "paint_teal", front=False)
    wheels(m, 2.55, (hl - 2.7, hl - 8.6, -hl + 2.2), 0.5, 0.3)


@vehicle("trolleybus", "Trolleybus", "A 12 m electric bus fed by two poles from overhead wires.", "road", 70, passengers=90)
def trolleybus(m):
    hl = 6.0
    bus_body(m, -hl, hl, "paint_orange")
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
        m.wheel("tyre", 0, r, z, r, 0.04, seg=14)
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
        m.wheel("tyre", 0, r, z, r, 0.16, seg=12)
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
                m.wheel("steel", sx * 0.72, 0.33, z, 0.33, 0.12)
    m.taper("glass", W - 0.3, W - 0.6, 0.9, 3.1, 14.85, 15.0, 14.6, 14.75)
    m.taper("glass", W - 0.3, W - 0.6, 0.9, 3.1, -15.0, -14.85, -14.75, -14.6)
    pantograph(m, 0.0, 3.9, H)


@vehicle("metro-car", "Metro car", "One 18 m car of an underground metro train.", "rail", 90, passengers=150)
def metro_car(m):
    rail_body(m, -9.0, 9.0, "paint_silver", width=2.8, floor=1.0, height=3.55, cab_front=True)
    for sx in (-1, 1):
        for z in (-5.5, -1.8, 1.8, 5.5):
            m.box("paint_grey", sx * 1.4 - 0.05, sx * 1.4 + 0.05, 1.0, 2.95, z - 0.65, z + 0.65)
    m.box("yellow_paint", -1.2, 1.2, 1.1, 1.5, 8.97, 9.03)
    bogie(m, -6.0, 1.435, 0.42, 2.2)
    bogie(m, 6.0, 1.435, 0.42, 2.2)


@vehicle("commuter-train-car", "Commuter train car", "The driving car of a double-ended electric suburban train, 25 m.", "rail", 160, passengers=180)
def commuter_train_car(m):
    rail_body(m, -12.5, 12.5, "paint_white", cab_front=True, height=3.95)
    for sx in (-1, 1):
        m.box("blue_paint", sx * 1.45 - 0.03, sx * 1.45 + 0.03, 1.2, 1.7, -12.4, 12.4)
        for z in (-6.0, 4.0):
            m.box("paint_grey", sx * 1.45 - 0.05, sx * 1.45 + 0.05, 1.15, 3.1, z - 0.7, z + 0.7)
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
        m.wheel("tyre", sx * 2.6, 0.58, -1.1, 0.58, 0.4)
    fin(m, "paint_navy", -hl + 6.0, 5.5, 2.0, 7.0, 5.0, yc + 0.8)
    m.box("paint_grey", -0.1, 0.1, 0.0, yc - 1.0, hl - 5.6, hl - 5.2)
    m.wheel("tyre", 0, 0.38, hl - 5.4, 0.38, 0.3)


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
        m.wheel("tyre", sx * 1.4, 0.45, -0.3, 0.45, 0.3)
    fin(m, "awning_blue", -hl + 5.0, 4.2, 2.6, 4.6, 2.4, yc + 0.7)
    for sx in (-1, 1):
        swept_wing(m, "paint_white", -hl + 3.0, 2.4, 1.4, 4.0, 1.0, yc + 5.0, yc + 5.1, 0.2, sx)
    m.box("paint_grey", -0.1, 0.1, 0.0, yc - 0.8, hl - 3.4, hl - 3.0)
    m.wheel("tyre", 0, 0.3, hl - 3.2, 0.3, 0.25)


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
# Writing
# =============================================================================

# What each vehicle is for: traffic draws a "car" for a car trip, a "bus" for a bus. See docs/ASSETS.md.
ROLES = {
    "hatchback": "car", "saloon": "car", "estate": "car", "taxi": "taxi", "police-car": "police",
    "panel-van": "van", "rigid-lorry": "lorry", "articulated-lorry": "lorry", "city-bus": "bus",
    "articulated-bus": "bus", "trolleybus": "trolleybus", "coach": "coach", "fire-engine": "fire",
    "ambulance": "ambulance", "refuse-truck": "refuse", "bicycle": "bicycle", "motorcycle": "motorcycle",
    "tram": "tram", "metro-car": "metro", "commuter-train-car": "train", "high-speed-power-car": "train",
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
        "",
        "[vehicle]",
        f"mode = {quote(v['mode'])}",
        f"max_speed_kmh = {num(v['speed'])}",
        f"passengers = {v['passengers']}",
        f"cargo_t = {num(v['cargo'])}",
        f"role = {quote(ROLES[v['id']])}",
        "",
    ]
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
"""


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
