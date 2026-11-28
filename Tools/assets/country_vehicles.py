#!/usr/bin/env python3
"""Generates the rolling stock packs by country, core.vehicles-<country>.

    python3 Tools/assets/country_vehicles.py [--country portugal] [--list]

One package per country (Portugal, Spain, France, Italy, Switzerland,
Germany, the United Kingdom, the United States, China and Japan) with its
typical trains (commuter, regional, intercity and high-speed where it has
them), metro and trams, and buses for France and the United Kingdom.
Stylised low-poly models at true scale, drawn from a few parametric bodies
(multiple-unit car, double-deck car, high-speed end car, locomotive, coach,
metro car, tram, bus) with each country's dimensions, gauge, power and
general livery colours. They are original designs in the manner of each
country's stock: no operator logos, names or trademarked liveries.

Each train carries what the route rules check (TrainRoutes): its gauge (and
a second gauge for variable-gauge trains), its power (the electrification
systems it takes, third rail, diesel or bi-mode), the kind of line it is
built for, and its usual formation (cars, the end and middle models), so a
line of that kind can run it whole (TransitVehicleCatalog.Refresh).
Figures are per car, except a powered car's acceleration, power and energy,
which are for its usual train (docs/ASSETS.md). Dates are those of the kind
of train. Deterministic, original work, MIT. See docs/ASSETS.md.
"""

import argparse
import os
import shutil
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from lowpoly import MATERIALS, Mesh, write_glb  # noqa: E402
from europe_starter import REPO, num, quote, write_metas  # noqa: E402
from europe_vehicles import check_doors, door, fnum, spin_wheel, wheels  # noqa: E402

PACKAGE_VERSION = "1.0.0"
PACKAGES_DIR = os.path.join(REPO, "Assets", "StreamingAssets", "Packages")

# General livery colours (no operator's exact scheme), added to the shared palette for these models only.
MATERIALS.update({
    "livery_green": (0.10, 0.42, 0.24, 0.2, 0.45),
    "livery_dark_green": (0.07, 0.24, 0.15, 0.2, 0.45),
    "livery_red": (0.76, 0.10, 0.10, 0.2, 0.4),
    "livery_maroon": (0.42, 0.08, 0.10, 0.2, 0.45),
    "livery_purple": (0.40, 0.17, 0.50, 0.2, 0.45),
    "livery_light_blue": (0.36, 0.62, 0.86, 0.2, 0.45),
    "livery_cream": (0.92, 0.86, 0.70, 0.1, 0.5),
    "livery_lime": (0.55, 0.75, 0.15, 0.2, 0.45),
    "livery_orange": (0.95, 0.52, 0.08, 0.2, 0.45),
    "livery_stainless": (0.76, 0.78, 0.80, 0.85, 0.3),
    "livery_charcoal": (0.20, 0.21, 0.23, 0.3, 0.45),
})

COUNTRIES = {
    # key: (package suffix, name, description)
    "portugal": ("Portugal", "Iberian-gauge commuter, regional and intercity trains at 25 kV and 1.5 kV DC, a standard-gauge high-speed train to come, Lisbon- and Porto-style metro and light metro, trams, and Lisbon's 900 mm trams."),
    "spain": ("Spain", "Iberian-gauge commuter and regional trains at 3 kV DC, standard-gauge high-speed and variable-gauge trains, metre-gauge units of the north, metro and trams."),
    "france": ("France", "Standard-gauge double-deck suburban, bi-mode regional, intercity and double-deck high-speed trains for 25 kV and 1.5 kV DC, rubber-tyred and steel-wheeled metros, trams, and city and articulated buses."),
    "italy": ("Italy", "Standard-gauge commuter, regional and intercity trains at 3 kV DC, high-speed trains for 25 kV lines, metro and trams."),
    "switzerland": ("Switzerland", "Standard-gauge double-deck trains at 15 kV 16.7 Hz, metre-gauge regional and rack railcars, a rack locomotive pushing its coaches, a rubber-tyred metro and metre-gauge trams."),
    "germany": ("Germany", "Standard-gauge S-Bahn units for overhead wire and third rail, double-deck regional, intercity and high-speed trains at 15 kV 16.7 Hz, U-Bahn and trams."),
    "united-kingdom": ("United Kingdom", "Trains for Britain's smaller loading gauge: third-rail and dual-voltage commuter units, bi-mode intercity, high-speed and diesel trains, deep-level tube and trams; double-deck and single-deck buses in versions for either side of the road."),
    "united-states": ("United States", "Trains for the large North American loading gauge: diesel push-pull bilevel commuter trains, electric commuter units, diesel intercity trains, a high-speed trainset, subway, light rail and streetcars."),
    "china": ("China", "Standard-gauge high-speed trainsets at 25 kV, suburban units, locomotive-hauled intercity trains, metro and trams."),
    "japan": ("Japan", "Narrow-gauge (1067 mm) commuter, limited express and diesel trains at 1.5 kV DC, standard-gauge Shinkansen at 25 kV, a superconducting maglev to come, subway and trams."),
    # Not a country: concept vehicles of future rail (issue #420), offered from their dates on.
    "future": ("Future concepts", "Vacuum-tube pods for hyperloop-style lines at 1000 km/h, from 2045: future rail for future and sandbox games."),
}

VEHICLES = []


# =============================================================================
# Model parts
# =============================================================================

def loft(m, mat, za, wa, ya0, ya1, zb, wb, yb0, yb1):
    """A solid between two centred rectangles across Z: noses and tapered ends."""
    p = [(-wa / 2, ya0, za), (wa / 2, ya0, za), (wa / 2, ya1, za), (-wa / 2, ya1, za),
         (-wb / 2, yb0, zb), (wb / 2, yb0, zb), (wb / 2, yb1, zb), (-wb / 2, yb1, zb)]
    m.solid(mat, p, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])


def side_boxes(m, mat, W, y0, y1, z0, z1, proud=0.02):
    """A panel on both sides, flush with the outer width W."""
    for sx in (-1, 1):
        x = sx * W / 2
        m.box(mat, min(x, x - sx * proud * 2), max(x, x - sx * proud * 2), y0, y1, z0, z1)


def window_row(m, W, z0, z1, y0, y1, gaps, pane=1.5, mat="glass"):
    """Windows along both sides from z0 to z1, leaving out the (start, end) gaps (doors)."""
    spans = [(z0, z1)]
    for g0, g1 in sorted(gaps):
        out = []
        for a, b in spans:
            if g1 <= a or g0 >= b:
                out.append((a, b))
                continue
            if g0 > a:
                out.append((a, g0))
            if g1 < b:
                out.append((g1, b))
        spans = out
    for a, b in spans:
        length = b - a
        if length < 0.5:
            continue
        n = max(1, int(round(length / pane)))
        step = length / n
        for i in range(n):
            side_boxes(m, mat, W, y0, y1, a + i * step + 0.08, a + (i + 1) * step - 0.08, proud=0.015)


def doors_both_sides(m, W, zs, width, y0, y1, leaf="glass", frame="paint_grey", sides=(-1, 1)):
    for sx in sides:
        for z in zs:
            door(m, sx * (W / 2 - 0.006), z, width, y0, y1, leaf=leaf, frame=frame)


def bogie_at(m, z, gauge_mm, r=0.43, base=2.5, frame="paint_black", tyres=False):
    """A two-axle bogie: frame and four wheels on the gauge (rubber-tyred: tyres outside, guide wheels)."""
    g = gauge_mm / 1000.0
    m.box(frame, -g / 2 - 0.35, g / 2 + 0.35, 0.3, 0.8, z - base / 2 - 0.35, z + base / 2 + 0.35)
    for dz in (-base / 2, base / 2):
        for sx in (-1, 1):
            if tyres:
                spin_wheel(m, "tyre", sx * (g / 2 + 0.1), 0.5, z + dz, 0.5, 0.3)
            else:
                spin_wheel(m, "steel", sx * g / 2, r, z + dz, r, 0.14)
    if tyres:
        for sx in (-1, 1):  # horizontal guide wheels against the guide bars
            m.box("tyre", sx * (g / 2 + 0.35) - 0.12, sx * (g / 2 + 0.35) + 0.12, 0.25, 0.45, z - 0.3, z + 0.3)


def pantograph(m, z, roof, top):
    m.box("paint_black", -0.55, 0.55, roof, roof + 0.12, z - 0.6, z + 0.6)
    m.beam("steel", (0, roof + 0.12, z - 0.5), (0, top - 0.1, z + 0.35), 0.06)
    m.beam("steel", (0, top - 0.1, z + 0.35), (0, top - 0.05, z - 0.1), 0.05)
    m.box("steel", -0.8, 0.8, top - 0.06, top, z - 0.15, z - 0.05)


def shoe(m, z, W, gauge_mm):
    """Collector shoes on the third rail, each side of a bogie."""
    x = min(W / 2 - 0.15, gauge_mm / 2000.0 + 0.55)
    for sx in (-1, 1):
        m.box("paint_black", sx * x - 0.12, sx * x + 0.12, 0.12, 0.28, z - 0.25, z + 0.25)


def body(m, z0, z1, W, floor, H, liv, double=False):
    """A car body from z0 to z1: straight sides, a roof crown, underframe equipment, waist and band colours;
    a double-deck car's lower deck drops between the bogies."""
    bw = W - 0.04
    m.box("paint_black", -bw / 2 + 0.25, bw / 2 - 0.25, max(0.45, floor - 0.45), floor, z0 + 0.6, z1 - 0.6)
    m.box(liv["body"], -bw / 2, bw / 2, floor, H - 0.35, z0, z1)
    if double and z1 - z0 > 14:
        m.box(liv["body"], -bw / 2, bw / 2, 0.55, floor, z0 + 5.6, z1 - 5.6)
    m.taper(liv.get("roof", "paint_grey"), bw, bw - 0.8, H - 0.35, H, z0, z1, z0 + 0.15, z1 - 0.15)
    if liv.get("lower") and not double:
        side_boxes(m, liv["lower"], W, floor, floor + 0.6, z0 + 0.05, z1 - 0.05)
    if liv.get("band"):
        b0, b1 = liv.get("band_y", (floor + 0.65, floor + 0.85))
        side_boxes(m, liv["band"], W, b0, b1, z0 + 0.05, z1 - 0.05)


def cab_flat(m, z, sgn, W, floor, H, liv):
    """A flat cab end at z (sgn +1 front, -1 rear): windscreen, coloured front panel, lamps."""
    z0, z1 = sorted((z - sgn * 0.02, z + sgn * 0.03))
    m.box("glass", -W / 2 + 0.3, W / 2 - 0.3, floor + 1.05, H - 0.5, z0, z1)
    m.box(liv.get("front", liv["body"]), -W / 2 + 0.05, W / 2 - 0.05, floor - 0.1, floor + 1.0, z0, z1)
    l0, l1 = sorted((z, z + sgn * 0.05))
    for sx in (-1, 1):
        m.box("trim_white", sx * (W / 2 - 0.45) - 0.12, sx * (W / 2 - 0.45) + 0.12, floor + 0.35, floor + 0.55, l0, l1)
    m.box("paint_black", -0.9, 0.9, H - 0.48, H - 0.36, l0, l1)  # destination display


def cab_slope(m, zs, sgn, nose, W, floor, H, liv):
    """A raked cab from the body's end zs, nose metres long (sgn +1 front, -1 rear)."""
    tip = zs + sgn * nose
    bw = W - 0.04
    loft(m, liv.get("front", liv["body"]), zs, bw, floor - 0.2, floor + 1.25, tip, bw - 0.5, floor - 0.1, floor + 1.0)
    loft(m, "glass", zs, bw - 0.1, floor + 1.25, H - 0.4, zs + sgn * nose * 0.75, bw - 0.6, floor + 1.0, floor + 1.35)
    for sx in (-1, 1):
        x = sx * (bw / 2 - 0.5)
        m.box("trim_white", x - 0.12, x + 0.12, floor + 0.45, floor + 0.65, min(tip, tip - sgn * 0.06), max(tip, tip - sgn * 0.06))


def cab_bullet(m, zs, sgn, nose, W, floor, H, liv):
    """A long streamlined high-speed nose from zs (sgn +1 front)."""
    bw = W - 0.04
    top1 = H - 0.9
    secs = [(0.0, bw, floor - 0.35, H - 0.05), (0.3, bw * 0.94, floor - 0.35, top1), (0.6, bw * 0.78, floor - 0.3, floor + 1.45),
            (0.85, bw * 0.5, floor - 0.2, floor + 0.95), (1.0, bw * 0.2, floor - 0.05, floor + 0.5)]
    for i in range(len(secs) - 1):
        t0, w0, a0, b0 = secs[i]
        t1, w1, a1, b1 = secs[i + 1]
        mat = liv["body"] if i < 2 else liv.get("nose", liv["body"])
        loft(m, mat, zs + sgn * nose * t0, w0, a0, b0, zs + sgn * nose * t1, w1, a1, b1)
    # Cab windscreen, just proud of the first section's sloping top.
    ya, yb = H - 0.05 + (top1 - H + 0.05) * 0.1 / 0.3, H - 0.05 + (top1 - H + 0.05) * 0.28 / 0.3
    loft(m, "glass", zs + sgn * nose * 0.1, bw * 0.7, ya - 0.3, ya + 0.03, zs + sgn * nose * 0.28, bw * 0.55, yb - 0.3, yb + 0.03)
    if liv.get("band"):
        b0, b1 = liv.get("band_y", (floor + 0.65, floor + 0.85))
        loft(m, liv["band"], zs - sgn * 0.01, bw, b0, b1, zs + sgn * nose * 0.6, bw * 0.8, b0 - 0.15, b1 - 0.15)


def rail_car(m, L, W, H, liv, gauge, floor=1.1, ends=("flat", "flat"), nose=0.0, door_zs=(), door_w=1.3, door_y=None,
             double=False, pan=None, diesel=False, third_rail=False, tyres=False, wheel_r=0.43, bogie_base=2.5, leaf="glass",
             windows=True):
    """A rail car L long on two bogies. ends: front then rear, each "flat", "slope", "bullet" or None (gangway)."""
    hl = L / 2
    zf = hl - (nose if ends[0] in ("slope", "bullet") else 0)
    zr = -hl + (nose if ends[1] in ("slope", "bullet") else 0)
    body(m, zr, zf, W, floor, H, liv, double=double)
    for end, zs, sgn in ((ends[0], zf, 1), (ends[1], zr, -1)):
        if end == "flat":
            cab_flat(m, zs, sgn, W, floor, H, liv)
        elif end == "slope":
            cab_slope(m, zs, sgn, nose, W, floor, H, liv)
        elif end == "bullet":
            cab_bullet(m, zs, sgn, nose, W, floor, H, liv)
        else:  # gangway end
            m.box("paint_black", -0.6, 0.6, floor + 0.1, floor + 2.1, *(sorted((zs, zs + sgn * 0.12))))
    gaps = [(z - door_w / 2 - 0.25, z + door_w / 2 + 0.25) for z in door_zs]
    cab_len = 2.2
    w0 = zr + (cab_len if ends[1] else 0.4)
    w1 = zf - (cab_len if ends[0] else 0.4)
    if not windows:  # a power car: machinery behind louvres
        side_boxes(m, "paint_grey", W, floor + 1.0, H - 1.0, w0 + 1.0, w1 - 1.0)
    elif double:
        well0, well1 = (zr + 5.6, zf - 5.6) if zf - zr > 14 else (w0, w1)
        window_row(m, W, well0, well1, 1.0, 1.8, gaps)
        window_row(m, W, w0, well0 - 0.3, floor + 0.55, floor + 1.35, gaps)  # over the bogies, a deck between the two
        window_row(m, W, well1 + 0.3, w1, floor + 0.55, floor + 1.35, gaps)
        window_row(m, W, w0, w1, H - 1.45, H - 0.65, gaps)
    else:
        window_row(m, W, w0, w1, floor + 0.95, H - 0.85, gaps)
    if door_zs:
        dy0, dy1 = door_y if door_y else (floor, min(H - 0.5, floor + 2.0))
        doors_both_sides(m, W, door_zs, door_w, dy0, dy1, leaf=leaf)
    inset = max(2.2, L * 0.15)
    for z in (hl - inset - (nose * 0.45 if ends[0] == "bullet" else 0), -hl + inset + (nose * 0.45 if ends[1] == "bullet" else 0)):
        bogie_at(m, z, gauge, wheel_r, bogie_base, tyres=tyres)
        if third_rail:
            shoe(m, z, W, gauge)
    if pan is not None:
        pantograph(m, pan, H, H + 0.7)
    if diesel:
        m.box("paint_black", -0.3, 0.3, H, H + 0.25, -1.0, -0.2)
        m.box("paint_grey", -0.8, 0.8, H - 0.1, H + 0.15, 1.0, 3.0)


def tram_car(m, sections, W, H, liv, gauge, floor=0.35, doors_per_section=1, ends_round=True, pan=True):
    """A low-floor articulated tram of sections (lengths, front first), double-ended."""
    total = sum(sections)
    z = total / 2
    bounds = []
    for i, length in enumerate(sections):
        z0, z1 = z - length, z
        bounds.append((z0, z1))
        z = z0
    bw = W - 0.04
    for i, (z0, z1) in enumerate(bounds):
        a, b = z0 + (0.1 if i < len(bounds) - 1 else 0), z1 - (0.1 if i > 0 else 0)
        if ends_round and i == 0:
            b -= 1.0
            loft(m, liv.get("front", liv["body"]), b, bw, floor, H - 0.3, z1, bw - 0.7, floor + 0.2, H - 0.6)
            loft(m, "glass", b + 0.02, bw - 0.1, floor + 1.0, H - 0.35, z1 - 0.05, bw - 0.9, floor + 1.05, H - 0.65)
        if ends_round and i == len(bounds) - 1:
            a += 1.0
            loft(m, liv.get("front", liv["body"]), a, bw, floor, H - 0.3, z0, bw - 0.7, floor + 0.2, H - 0.6)
            loft(m, "glass", a - 0.02, bw - 0.1, floor + 1.0, H - 0.35, z0 + 0.05, bw - 0.9, floor + 1.05, H - 0.65)
        m.box(liv["body"], -bw / 2, bw / 2, floor, H - 0.3, a, b)
        m.taper(liv.get("roof", "paint_grey"), bw, bw - 0.6, H - 0.3, H, a, b, a + 0.1, b - 0.1)
        if liv.get("lower"):
            side_boxes(m, liv["lower"], W, floor, floor + 0.55, a + 0.05, b - 0.05)
        length = b - a
        n = doors_per_section
        door_zs = [a + length * (k + 0.5) / n for k in range(n)] if length > 4 else []
        gaps = [(dz - 0.9, dz + 0.9) for dz in door_zs]
        window_row(m, W, a + 0.3, b - 0.3, floor + 0.65, H - 0.6, gaps, pane=1.6)
        doors_both_sides(m, W, door_zs, 1.3, floor, floor + 2.2)
        if length > 4 or i in (0, len(bounds) - 1):
            mid = (a + b) / 2
            for dz in (-0.9, 0.9):
                for sx in (-1, 1):
                    spin_wheel(m, "steel", sx * gauge / 2000.0, 0.32, mid + dz, 0.32, 0.12)
            m.box("paint_black", -gauge / 2000.0 - 0.2, gauge / 2000.0 + 0.2, 0.2, floor, mid - 1.3, mid + 1.3)
    if pan:
        mid = bounds[len(bounds) // 2]
        pantograph(m, (mid[0] + mid[1]) / 2, H, H + 0.8)


def locomotive(m, L, W, H, liv, gauge, electric=True, axles=4, nose=0.0, wheel_r=0.6):
    """A double-cab locomotive (a passenger diesel or electric), with a raked nose when nose > 0."""
    hl = L / 2
    zf = hl - nose
    zr = -hl + nose
    floor = 1.3
    body(m, zr, zf, W, floor, H, liv)
    for zs, sgn in ((zf, 1), (zr, -1)):
        if nose:
            cab_slope(m, zs, sgn, nose, W, floor, H, liv)
        else:
            cab_flat(m, zs, sgn, W, floor, H, liv)
    side_boxes(m, "paint_grey", W, floor + 1.2, floor + 2.0, -hl + 3.5, hl - 3.5)  # louvres
    if axles == 6:
        for z in (-hl + 3.6, hl - 3.6):
            g = gauge / 1000.0
            m.box("paint_black", -g / 2 - 0.35, g / 2 + 0.35, 0.3, 0.9, z - 2.4, z + 2.4)
            for dz in (-1.9, 0.0, 1.9):
                for sx in (-1, 1):
                    spin_wheel(m, "steel", sx * g / 2, wheel_r, z + dz, wheel_r, 0.14)
    else:
        for z in (-hl + max(3.5, L * 0.23), hl - max(3.5, L * 0.23)):
            bogie_at(m, z, gauge, wheel_r, 2.6)
    if electric:
        pantograph(m, -hl + 4.5, H, H + 0.7)
        pantograph(m, hl - 4.5, H, H + 0.7)
    else:
        for z in (-2.5, 0.0, 2.5):
            m.cbox("paint_grey", 0, z, 1.0, 1.0, H, H + 0.12)  # radiator fans
        m.box("paint_black", -0.25, 0.25, H, H + 0.3, 3.5, 4.1)  # exhaust


def bus(m, L, liv, side=-1, double=False, articulated=False, W=2.54, H=None, n_doors=3):
    """A low-floor bus, doors on the kerb side (side -1: right, +1: left), single or double deck."""
    H = H or (4.3 if double else 3.05)
    hl = L / 2
    floor = 0.35
    if articulated:
        joint = hl - 11.6
        parts = [(joint + 0.35, hl), (-hl, joint - 0.35)]
        m.box("rubber", -W / 2 + 0.1, W / 2 - 0.1, floor + 0.1, H - 0.2, joint - 0.4, joint + 0.4)
    else:
        parts = [(-hl, hl)]
    for i, (z0, z1) in enumerate(parts):
        m.taper(liv["body"], W, W - 0.06, floor, H, z0, z1, z0 + 0.05, z1 - 0.05)
        if liv.get("lower"):
            side_boxes(m, liv["lower"], W, floor, floor + 0.5, z0 + 0.1, z1 - 0.1, proud=0.004)
    front_z = hl
    # Front: windscreen (both decks on a double-decker), destination display, lamps.
    m.box("glass", -W / 2 + 0.12, W / 2 - 0.12, 0.95, 2.45, front_z - 0.04, front_z + 0.02)
    if double:
        m.box("glass", -W / 2 + 0.12, W / 2 - 0.12, 2.85, H - 0.35, front_z - 0.04, front_z + 0.02)
        m.box("paint_black", -1.0, 1.0, 2.5, 2.8, front_z - 0.04, front_z + 0.03)
    else:
        m.box("paint_black", -1.0, 1.0, H - 0.25, H - 0.07, front_z - 0.04, front_z + 0.03)
    for sx in (-1, 1):
        m.box("trim_white", sx * (W / 2 - 0.3) - 0.12, sx * (W / 2 - 0.3) + 0.12, 0.55, 0.7, front_z - 0.02, front_z + 0.02)
        m.box("red_paint", sx * (W / 2 - 0.25) - 0.1, sx * (W / 2 - 0.25) + 0.1, 0.6, 0.85, -hl - 0.02, -hl + 0.02)
    door_zs = [hl - 1.4]
    if articulated:
        door_zs += [hl - 5.4, joint - 1.9]
    elif double:
        door_zs += [hl - 5.8]
    else:
        door_zs += [0.6, -hl + 1.3] if n_doors >= 3 else [0.6]
    gaps = [(z - 0.85, z + 0.85) for z in door_zs] + ([(joint - 0.6, joint + 0.6)] if articulated else [])
    window_row(m, W, -hl + 0.5, hl - 0.4, 1.15, 2.35, gaps, pane=1.5)
    if double:
        window_row(m, W, -hl + 0.4, hl - 0.3, 2.85, H - 0.4, [], pane=1.4)
    for z in door_zs:
        door(m, side * (W / 2 - 0.006), z, 1.2, floor, 2.55)
    if double:
        axles = (hl - 2.6, -hl + 3.0)
    elif articulated:
        axles = (hl - 2.6, joint + 1.6, -hl + 2.2)
    else:
        axles = (hl - 2.6, -hl + 3.3)
    wheels(m, W - 0.04, axles, 0.5, 0.3)


# =============================================================================
# Archetypes: figures per car and the model they draw
# =============================================================================

def add(country, vid, name, description, role, speed, build, **f):
    """One vehicle: its figures (see `defaults`) over its archetype's."""
    VEHICLES.append(dict(country=country, id=vid, name=name, description=description, role=role, speed=speed, build=build, **f))


BASE = dict(
    seats=0, standing=0, wheelchair=0, crew=1, doors=0, boarding=0.0, step_free=False, max_units=1,
    gauge=1435, second_gauge=0, cabs=0, power=(), kind="", cars=0, end_cars=0, middle="", rack_only=False, pushes=False,
    acc=0.0, brake=0.6, emergency=1.0, power_kw=0.0, empty=40.0, gross=45.0, axles=4, turn=150.0, grade=3.5,
    primary="none", per_km=0.0, range_km=0.0, secondary=None, s_km=0.0, s_range=0.0, powertrain="single",
    co2=0.0, nox=0.0, pm=0.0, noise=0.0,
    price=1_000_000, life_y=35, life_km=6_000_000, residual=2, maint_km=0.5, maint_y=10_000, growth=2, mdbf=100_000, age_share=0.5,
    available=None, discontinued=None, side=None, mode="rail",
)


def diesel_emissions(per_km):
    """CO2 (2.65 kg a litre), NOx and particulates of a diesel train drawing per_km litres a km."""
    return dict(co2=round(per_km * 2650), nox=round(per_km * 12, 1), pm=round(per_km * 250))


def emu(country, vid, name, description, *, cars, speed, gauge, power, liv, L=25.0, W=2.9, H=3.95, kind="commuter",
        seats=70, standing=100, doors=2, door_w=1.4, ends=("flat", "flat"), nose=0.0, double=False, floor=1.1,
        diesel=False, kwh_car=3.2, third_rail=False, sliding=True, **f):
    """A multiple unit, every car alike (each drawn with a cab; the game couples `cars` of them)."""
    hl = L / 2
    if not sliding:
        zs = []
    elif double and doors == 3:
        zs = [L * 0.2, 0.0, -L * 0.2]
    elif doors == 1:
        zs = [hl - 3.2 - nose]
    elif doors == 2:
        zs = [L * 0.22, -L * 0.22] if double or nose else [hl * 0.5, -hl * 0.5]
    elif doors == 3:
        zs = [hl * 0.6, 0.0, -hl * 0.6]
    else:
        zs = [hl * 0.72, hl * 0.24, -hl * 0.24, -hl * 0.72]
    dy = (0.55, 2.65) if double else None
    pan = None if diesel or third_rail or not power else -hl + 5.0
    fig = dict(seats=seats, standing=standing, wheelchair=1, doors=doors, boarding=1.5, step_free=double or floor <= 1.0,
               max_units=cars * 2, gauge=gauge, power=tuple(power), kind=kind, cars=cars,
               acc=1.0, brake=0.9, emergency=1.2, power_kw=500 * cars, empty=45.0, gross=60.0, turn=150.0, grade=3.5,
               price=2_500_000, life_y=35, life_km=6_000_000, maint_km=0.8, maint_y=25_000, mdbf=60_000, noise=82)
    if diesel:
        fig.update(primary="diesel", per_km=round(0.75 * cars, 2), range_km=1000, noise=85, **diesel_emissions(0.75 * cars))
    else:
        fig.update(primary="third_rail" if third_rail else "overhead_wire", per_km=round(kwh_car * cars, 1))
    fig.update(f)

    def build(m):
        rail_car(m, L, W, H, liv, gauge, floor=floor, ends=ends, nose=nose, door_zs=zs, door_w=door_w,
                 door_y=dy, double=double, pan=pan, diesel=diesel, third_rail=third_rail)
        if not sliding:  # hinged doors: one to each seating bay, drawn as outlines
            for k in range(1, int(L / 2.2)):
                side_boxes(m, "paint_black", W, floor + 0.1, floor + 2.0, -hl + k * 2.2 - 0.03, -hl + k * 2.2 + 0.03, proud=0.012)

    add(country, vid, name, description, "train", speed, build, **fig)


def metro(country, vid, name, description, *, cars, speed, gauge, power, liv, L=18.0, W=2.8, H=3.55, doors=3,
          third_rail=True, tyres=False, kind="metro", available, **f):
    hl = L / 2
    zs = [hl * 0.62, 0.0, -hl * 0.62] if doors == 3 else [hl * 0.72, hl * 0.24, -hl * 0.24, -hl * 0.72] if doors == 4 else [hl * 0.5, -hl * 0.5]
    fig = dict(seats=36, standing=110, wheelchair=2, crew=1, doors=doors, boarding=1.0, step_free=True, max_units=cars,
               gauge=gauge, power=tuple(power), kind=kind, cars=cars,
               acc=1.2, brake=1.1, emergency=1.4, power_kw=400 * cars, empty=32.0, gross=45.0, turn=100.0, grade=4.0,
               primary="third_rail" if third_rail else "overhead_wire", per_km=round(2.5 * cars, 1),
               price=2_000_000, life_y=35, life_km=4_000_000, maint_km=0.6, maint_y=20_000, mdbf=50_000, noise=80,
               available=available)
    fig.update(f)
    add(country, vid, name, description, "metro", speed,
        lambda m: rail_car(m, L, W, H, liv, gauge, floor=1.0 if not tyres else 1.05, ends=("flat", "flat"), door_zs=zs, door_w=1.3,
                           pan=None if third_rail else 0.0, third_rail=third_rail, tyres=tyres, wheel_r=0.42, bogie_base=2.1,
                           leaf=liv.get("door", "glass")), **fig)


def tram(country, vid, name, description, *, sections, speed, gauge, liv, W=2.65, H=3.45, power=("750V DC",),
         seats=60, standing=140, doors_per_section=1, kind="tram", **f):
    n_doors = sum(doors_per_section for s in sections if s > 4)
    length = sum(sections)
    fig = dict(seats=seats, standing=standing, wheelchair=2, doors=n_doors, boarding=1.5, step_free=True, max_units=2,
               gauge=gauge, power=tuple(power), kind=kind,
               acc=1.3, brake=1.2, emergency=2.8, power_kw=round(20 * length), empty=round(1.3 * length, 1),
               gross=round(1.3 * length + (seats + standing) * 0.075, 1), axles=2 * sum(1 for s in sections if s > 4) + 2 * (len(sections) == 1),
               turn=18.0, grade=8.0, primary="overhead_wire", per_km=round(0.11 * length, 2),
               price=round(105_000 * length, -4), life_y=30, life_km=2_500_000, maint_km=1.2, maint_y=25_000, mdbf=25_000, noise=74)
    fig.update(f)
    add(country, vid, name, description, "tram", speed,
        lambda m: tram_car(m, sections, W, H, liv, gauge, doors_per_section=doors_per_section), **fig)


def high_speed(country, prefix, name, description, *, cars, speed, gauge, power, liv, L_end=25.0, L_mid=24.5, W=2.95, H=3.9,
               nose=7.5, seats_end=36, seats_mid=68, power_car=False, double=False, kwh_car=3.0, available, discontinued=None,
               mid_name=None, second_gauge=0, end_extra=None, **f):
    """A high-speed trainset: an end car with a streamlined nose at each end (a power car or a driving passenger
    car) and `cars - 2` middle cars of their own model."""
    mid_id = prefix + "-car"
    end_id = prefix + "-end"
    end_fig = dict(seats=0 if power_car else seats_end, standing=0, wheelchair=0 if power_car else 1, doors=0 if power_car else 1,
                   boarding=3.0, max_units=2, gauge=gauge, second_gauge=second_gauge, power=tuple(power), kind="high_speed",
                   cars=cars, middle=mid_id, acc=0.5, brake=0.6, emergency=1.0, power_kw=1000 * cars,
                   empty=68.0 if power_car else 58.0, gross=68.0 if power_car else 62.0, turn=150.0, grade=3.5,
                   primary="overhead_wire", per_km=round(kwh_car * cars, 1),
                   price=5_000_000 if power_car else 4_000_000, life_y=30, life_km=15_000_000, maint_km=2.0, maint_y=50_000,
                   mdbf=100_000, age_share=0.4, noise=92, available=available, discontinued=discontinued)
    end_fig.update(f)
    if end_extra:
        end_fig.update(end_extra)
    end_zs = [] if power_car else [-L_end / 2 + 1.6]
    add(country, end_id, name, description, "train", speed,
        lambda m: rail_car(m, L_end, W, H, liv, gauge, floor=1.15, ends=("bullet", None), nose=nose, door_zs=end_zs, door_w=0.9,
                           pan=-L_end / 2 + 4.0 if power_car else None, leaf=liv["body"], windows=not power_car), **end_fig)
    mid_fig = dict(seats=seats_mid, standing=0, wheelchair=1, crew=0, doors=1, boarding=3.0, max_units=max(2, cars - 2),
                   gauge=gauge, second_gauge=second_gauge, kind=end_fig["kind"], acc=0.0, brake=0.6, emergency=1.0,
                   empty=48.0 if double else 44.0, gross=55.0 if double else 50.0, turn=150.0, grade=0.0,
                   price=3_000_000 if double else 2_500_000, life_y=30, life_km=15_000_000, maint_km=0.7, maint_y=20_000,
                   mdbf=300_000, available=available, discontinued=discontinued)
    add(country, mid_id, mid_name or (name.split(",")[0] + ", middle car"),
        "A middle car of the " + name[0].lower() + name[1:].split(",")[0] + ", for the cars between its ends.", "train", speed,
        lambda m: rail_car(m, L_mid, W, H + (0.4 if double else 0.0), liv, gauge, floor=1.15, ends=(None, None),
                           door_zs=[L_mid / 2 - 1.6], door_w=0.9, double=double, door_y=(1.15, 3.1), pan=None if power_car or not power else 0.0,
                           leaf=liv["body"]), **mid_fig)


def maglev(country, vid, name, description, *, cars, speed, liv, L=25.0, W=3.7, H=4.2, nose=6.0, seats=90, doors=2,
           kind="maglev", power=("20kV 50Hz",), kwh_car=6.0, available, **f):
    """A maglev or vacuum-tube car (issue #420): a streamlined body wrapped round its guideway, no pantograph or wheels
    to see (the skirts hide the levitation frames). Every car alike, the game couples `cars` of them; the guideway drives
    them (its power systems are the substations'), so they name no wire of their own to the route rules."""
    hl = L / 2
    zs = [hl * 0.4, -hl * 0.4] if doors == 2 else [0.0]
    fig = dict(seats=seats, standing=0, wheelchair=1, doors=doors, boarding=2.5, step_free=True, max_units=cars,
               gauge=STANDARD, power=tuple(power), kind=kind, cars=cars,
               acc=0.8, brake=0.8, emergency=1.2, power_kw=1500 * cars, empty=50.0, gross=58.0, turn=400.0, grade=10.0,
               primary="overhead_wire", per_km=round(kwh_car * cars, 1),
               price=12_000_000, life_y=30, life_km=12_000_000, maint_km=2.5, maint_y=80_000, mdbf=120_000, age_share=0.4, noise=78,
               available=available)
    fig.update(f)

    def build(m):
        rail_car(m, L, W, H, liv, STANDARD, floor=1.2, ends=("bullet", "bullet"), nose=nose, door_zs=zs, door_w=1.1, leaf=liv["body"])
        # The skirts down both sides round the guideway, over the levitation frames.
        skirt = liv.get("lower", "paint_grey")
        side_boxes(m, skirt, W, 0.15, 1.2, -hl + nose * 0.6, hl - nose * 0.6, proud=0.03)
        m.box(skirt, -W / 2, W / 2, 0.15, 0.3, -hl + nose * 0.6, hl - nose * 0.6)

    add(country, vid, name, description, "train", speed, build, **fig)


def hauled(country, loco_id, loco_name, loco_desc, coach_id, coach_name, coach_desc, *, cars, speed, gauge, power, loco_liv,
           coach_liv, kind="intercity", L_loco=19.0, W=2.95, H=4.2, L_coach=26.4, coach_H=4.0, electric=True, loco_nose=0.0,
           coach_seats=64, coach_double=False, coach_W=None, kw=5600, loco_mass=84.0, loco_axles=4, per_km=None,
           loco_dates=("1990", None), coach_dates=("1980", None), loco_speed=None, **f):
    """A locomotive and its coaches: one end car (the locomotive) and `cars - 1` coaches."""
    lf = dict(seats=0, standing=0, crew=1, doors=0, max_units=2, gauge=gauge, power=tuple(power) if electric else (), kind=kind,
              cars=cars, end_cars=1, middle=coach_id, acc=0.4, brake=0.5, emergency=0.9, power_kw=kw,
              empty=loco_mass, gross=loco_mass, axles=loco_axles, turn=80.0, grade=2.5,
              price=4_500_000, life_y=35, life_km=8_000_000, maint_km=1.5, maint_y=60_000, mdbf=100_000, age_share=0.4,
              available=loco_dates[0], discontinued=loco_dates[1])
    if electric:
        lf.update(primary="overhead_wire", per_km=per_km or 18.0, noise=88)
    else:
        lf.update(primary="diesel", per_km=per_km or 4.0, range_km=1800, noise=92, **diesel_emissions(per_km or 4.0))
    lf.update(f)
    add(country, loco_id, loco_name, loco_desc, "locomotive", loco_speed or speed,
        lambda m: locomotive(m, L_loco, W, H, loco_liv, gauge, electric=electric, axles=loco_axles, nose=loco_nose), **lf)
    cw = coach_W or W
    cf = dict(seats=coach_seats, standing=0, wheelchair=1, crew=0, doors=2, boarding=3.0, max_units=16, gauge=gauge, kind=kind,
              acc=0.0, brake=0.6, emergency=1.0, empty=52.0 if coach_double else 44.0, gross=60.0 if coach_double else 50.0,
              turn=150.0, grade=0.0, price=2_400_000 if coach_double else 1_800_000, life_y=40, life_km=8_000_000, maint_km=0.4,
              maint_y=8_000, mdbf=300_000, available=coach_dates[0], discontinued=coach_dates[1])
    add(country, coach_id, coach_name, coach_desc, "train", speed,
        lambda m: rail_car(m, L_coach, cw, coach_H, coach_liv, gauge, floor=1.15, ends=(None, None),
                           door_zs=[L_coach / 2 - 1.5, -L_coach / 2 + 1.5] if not coach_double else [L_coach * 0.22, -L_coach * 0.22],
                           door_w=0.9, double=coach_double, door_y=(0.6, 2.6) if coach_double else None, leaf=coach_liv["body"]), **cf)


def city_bus(country, vid, name, description, *, liv, L=12.0, side=-1, double=False, articulated=False, available, **f):
    if double:
        fig = dict(seats=64, standing=23, wheelchair=1, doors=2, boarding=2.5, step_free=True,
                   acc=1.2, brake=1.3, emergency=5.0, power_kw=190, empty=12.5, gross=18.5, axles=2, turn=11.0, grade=14.0,
                   primary="diesel", per_km=0.38, range_km=600, secondary="battery", s_km=0, s_range=1, powertrain="parallel",
                   co2=1000, nox=0.3, pm=10, noise=74, price=380_000, life_y=15, life_km=900_000, residual=3,
                   maint_km=0.4, maint_y=3_500, growth=4, mdbf=15_000, age_share=0.4)
    elif articulated:
        fig = dict(seats=45, standing=100, wheelchair=2, doors=3, boarding=2.0, step_free=True,
                   acc=1.2, brake=1.3, emergency=5.0, power_kw=300, empty=18.5, gross=29.0, axles=3, turn=11.8, grade=14.0,
                   primary="battery", per_km=1.4, range_km=250, co2=0, noise=68, price=750_000, life_y=15, life_km=900_000,
                   residual=3, maint_km=0.3, maint_y=4_000, growth=4, mdbf=18_000, age_share=0.4)
    else:
        fig = dict(seats=30, standing=60, wheelchair=1, doors=3, boarding=2.0, step_free=True,
                   acc=1.3, brake=1.3, emergency=5.0, power_kw=220, empty=11.5, gross=19.0, axles=2, turn=11.0, grade=15.0,
                   primary="diesel", per_km=0.42, range_km=500, co2=1110, nox=0.6, pm=15, noise=77, price=280_000,
                   life_y=15, life_km=900_000, residual=3, maint_km=0.35, maint_y=3_000, growth=4, mdbf=15_000, age_share=0.4)
    fig.update(mode="road", gauge=0, available=available, side=("left" if side > 0 else "right"))
    fig.update(f)
    add(country, vid, name, description, "bus", 80,
        lambda m: bus(m, L, liv, side=side, double=double, articulated=articulated, n_doors=fig["doors"]), **fig)


def both_sides(country, vid, name, description, **kw):
    """A bus for right-hand traffic and its -lh twin with the doors on the left (docs/ASSETS.md, Left-hand traffic)."""
    city_bus(country, vid, name, description, side=-1, **kw)
    city_bus(country, vid + "-lh", name + " (left-hand traffic)", description + " Doors on the left, for driving on the left.", side=1, **kw)


# =============================================================================
# The countries
# =============================================================================

IBERIAN, STANDARD, METRE, CAPE = 1668, 1435, 1000, 1067
# Lisbon's tramways (#568): 900 mm, narrower than metre gauge, for the steep and tight streets of the old town.
LISBON = 900
AC25 = "25kV 50Hz"
AC15 = "15kV 16.7Hz"
DC3 = "3kV DC"
DC15 = "1.5kV DC"
DC750 = "750V DC"

# --- Portugal ---------------------------------------------------------------
PT = "portugal"
pt_white = dict(body="paint_white", band="livery_green", lower="paint_grey", front="yellow_paint", roof="paint_grey")
emu(PT, "pt-suburban-emu", "Suburban electric unit, Iberian gauge", "A four-car electric suburban unit for the commuter lines around Lisbon and Porto: Iberian gauge, 25 kV.",
    cars=4, speed=120, gauge=IBERIAN, power=[AC25], liv=pt_white, doors=3, available="1992")
emu(PT, "pt-riverside-emu", "Riverside line unit, 1.5 kV DC", "A three-car stainless-steel unit of the coastal commuter line still wired at 1.5 kV DC, on Iberian gauge.",
    cars=3, speed=90, gauge=IBERIAN, power=[DC15], liv=dict(body="livery_stainless", band="livery_green", front="paint_white", roof="paint_grey"),
    doors=2, L=23.0, W=2.88, available="1959")
emu(PT, "pt-regional-dmu", "Regional diesel railcar", "A two-car diesel railcar for unelectrified Iberian-gauge regional lines.",
    cars=2, speed=120, gauge=IBERIAN, power=[], liv=dict(body="paint_white", band="red_paint", lower="paint_grey", front="paint_orange"),
    diesel=True, doors=2, L=24.0, seats=72, standing=60, available="1998")
emu(PT, "pt-tilting-emu", "Tilting intercity unit", "A six-car tilting electric unit for the main line between the big cities: Iberian gauge, 25 kV, 220 km/h.",
    cars=6, speed=220, gauge=IBERIAN, power=[AC25], kind="intercity", liv=dict(body="paint_silver", band="livery_red", front="paint_white", roof="paint_grey"),
    ends=("slope", "slope"), nose=3.0, doors=1, door_w=0.9, seats=60, standing=0, kwh_car=3.6, boarding=3.0, step_free=False,
    empty=52.0, gross=58.0, price=4_000_000, available="1999")
hauled(PT, "pt-intercity-loco", "Intercity electric locomotive, Iberian gauge", "A four-axle 25 kV electric locomotive for intercity trains on Iberian gauge.",
       "pt-intercity-coach", "Intercity coach, Iberian gauge", "A 26 m air-conditioned intercity coach on Iberian gauge.",
       cars=6, speed=200, gauge=IBERIAN, power=[AC25], loco_liv=dict(body="livery_red", front="paint_white", band="paint_white"),
       coach_liv=dict(body="livery_stainless", band="livery_green", roof="paint_grey"), loco_dates=("1993", None), coach_dates=("1985", None))
high_speed(PT, "pt-high-speed", "High-speed train, standard gauge, 8 cars", "A standard-gauge 25 kV high-speed multiple unit for the new lines to come, with a streamlined end car at each end.",
           cars=8, speed=300, gauge=STANDARD, power=[AC25], liv=dict(body="paint_white", band="livery_green", nose="paint_grey", roof="paint_grey"),
           available="2031")
metro(PT, "pt-metro-car", "Metro car, Lisbon style", "One 16 m car of a six-car metro train on standard gauge, from a 750 V third rail.",
      cars=6, speed=80, gauge=STANDARD, power=[DC750], L=16.2, W=2.78, liv=dict(body="paint_white", band="blue_paint", front="blue_paint", roof="paint_grey"),
      available="1993")
metro(PT, "pt-light-metro", "Light metro unit, Porto style", "A 35 m low-floor light metro unit under 750 V wires, two coupled on busy lines.",
      cars=2, speed=80, gauge=STANDARD, power=[DC750], third_rail=False, kind="light_rail", L=35.0, W=2.65, H=3.4, doors=4,
      liv=dict(body="paint_white", band="livery_orange", lower="paint_grey", front="livery_orange"), seats=80, standing=136, empty=58.0, gross=74.0,
      axles=8, turn=25.0, grade=6.0, price=3_400_000, available="2002")
tram(PT, "pt-tram", "Articulated tram, Portugal", "A 32 m five-section low-floor tram in yellow and white for the standard-gauge networks.",
     sections=[7.2, 4.0, 9.6, 4.0, 7.2], speed=70, gauge=STANDARD, liv=dict(body="yellow_paint", lower="paint_white", front="yellow_paint"),
     available="1995")
# Lisbon's 900 mm trams (#568): the rebuilt two-axle cars of the hill lines, and the three-section articulated cars of the riverside line.
tram(PT, "pt-lisbon-two-axle-tram", "Two-axle tram, Lisbon", "A 9 m two-axle tram rebuilt from the 1930s cars, in yellow and white, for the 900 mm hill lines of the old town, 600 V.",
     sections=[8.9], speed=50, gauge=LISBON, power=("600V DC",), W=2.33, H=3.3, seats=20, standing=38,
     liv=dict(body="yellow_paint", lower="paint_white", front="yellow_paint"), turn=12.0, grade=13.5, acc=1.0, available="1995")
tram(PT, "pt-lisbon-articulated-tram", "Articulated tram, Lisbon", "A 24 m three-section articulated tram for Lisbon's 900 mm riverside line, 600 V.",
     sections=[9.0, 6.0, 9.0], speed=70, gauge=LISBON, power=("600V DC",), W=2.4, H=3.4, seats=40, standing=110,
     liv=dict(body="paint_white", lower="yellow_paint", front="yellow_paint"), turn=15.0, grade=8.0, available="1995")

# --- Spain ------------------------------------------------------------------
ES = "spain"
es_white = dict(body="paint_white", band="livery_purple", lower="paint_grey", front="livery_red")
emu(ES, "es-commuter-emu", "Commuter electric unit, Iberian gauge", "A four-car walk-through commuter unit on Iberian gauge at 3 kV DC, with level boarding at high platforms.",
    cars=4, speed=120, gauge=IBERIAN, power=[DC3], liv=es_white, doors=3, floor=1.0, available="2003")
emu(ES, "es-metre-gauge-emu", "Metre-gauge electric unit", "A three-car metre-gauge electric unit at 1.5 kV DC for the narrow-gauge commuter lines of the north coast.",
    cars=3, speed=80, gauge=METRE, power=[DC15], L=17.5, W=2.55, H=3.6, liv=dict(body="paint_white", band="livery_red", front="livery_red"),
    doors=2, seats=48, standing=80, turn=80.0, grade=3.5, available="1977", discontinued="2008")
emu(ES, "es-metre-gauge-unit", "Metre-gauge unit, current", "A three-car metre-gauge unit at 1.5 kV DC for the narrow-gauge lines of the north, with low floors at the doors.",
    cars=3, speed=100, gauge=METRE, power=[DC15], L=18.5, W=2.55, H=3.6, liv=dict(body="paint_white", band="livery_light_blue", front="paint_navy"),
    doors=2, seats=50, standing=90, turn=80.0, floor=1.0, available="2007")
emu(ES, "es-regional-dmu", "Regional diesel unit, Iberian gauge", "A three-car diesel unit for unelectrified Iberian-gauge regional lines.",
    cars=3, speed=160, gauge=IBERIAN, power=[], diesel=True, ends=("slope", "slope"), nose=2.5, liv=dict(body="paint_white", band="livery_orange", front="paint_grey"),
    doors=1, door_w=1.1, seats=64, standing=40, available="2008")
high_speed(ES, "es-high-speed", "High-speed train, standard gauge, 8 cars", "A standard-gauge 25 kV high-speed multiple unit for the 300 km/h lines.",
           cars=8, speed=300, gauge=STANDARD, power=[AC25], liv=dict(body="paint_white", band="livery_purple", nose="paint_grey"), available="1992")
high_speed(ES, "es-variable-gauge", "Variable-gauge high-speed train, 8 cars", "A high-speed train whose wheelsets change gauge on the move, from standard-gauge high-speed lines onto Iberian-gauge main lines; 25 kV and 3 kV DC.",
           cars=8, speed=250, gauge=STANDARD, second_gauge=IBERIAN, power=[AC25, DC3], liv=dict(body="paint_silver", band="livery_red", nose="paint_white"),
           kwh_car=3.2, available="2007")
metro(ES, "es-metro-car", "Metro car, Spain", "One 18 m car of a six-car metro train under 1.5 kV DC overhead conductor rail, standard gauge.",
      cars=6, speed=90, gauge=STANDARD, power=[DC15], third_rail=False, L=18.0, W=2.8, liv=dict(body="paint_white", band="livery_red", front="livery_red"),
      doors=3, available="1998")
tram(ES, "es-tram", "Articulated tram, Spain", "A 32 m low-floor tram for the standard-gauge networks, with doors on both sides.",
     sections=[8.0, 5.0, 6.0, 5.0, 8.0], speed=70, gauge=STANDARD, liv=dict(body="paint_white", lower="livery_red", front="livery_red"), available="2002")

# --- France -----------------------------------------------------------------
FR = "france"
emu(FR, "fr-suburban-double-deck", "Double-deck suburban unit", "A five-car double-deck suburban unit for the busiest commuter lines, dual voltage (25 kV and 1.5 kV DC), with three wide doors a side.",
    cars=5, speed=140, gauge=STANDARD, power=[AC25, DC15], double=True, H=4.32, L=22.8, W=2.95, doors=3, door_w=1.95, seats=110, standing=150,
    liv=dict(body="paint_white", band="paint_navy", lower="paint_navy", front="red_paint", roof="paint_grey", band_y=(2.45, 2.6)),
    empty=50.0, gross=70.0, available="1996")
emu(FR, "fr-regional-bimode", "Regional bi-mode unit", "A four-car regional unit that runs under 25 kV or 1.5 kV DC wires and on diesel where there are none.",
    cars=4, speed=160, gauge=STANDARD, power=[AC25, DC15], ends=("slope", "slope"), nose=2.8, floor=0.9, doors=2,
    liv=dict(body="paint_silver", band="livery_light_blue", front="paint_white", roof="paint_grey"),
    secondary="diesel", s_km=2.4, s_range=1000, powertrain="dual_mode", seats=55, standing=60, available="2014")
high_speed(FR, "fr-high-speed", "Double-deck high-speed train, 10 cars", "A high-speed trainset of two power cars and eight double-deck cars, 25 kV and 1.5 kV DC, 320 km/h.",
           cars=10, speed=320, gauge=STANDARD, power=[AC25, DC15], power_car=True, double=True, L_end=22.2, L_mid=19.0, W=2.9, H=4.0,
           seats_mid=60, nose=6.0, liv=dict(body="paint_silver", band="paint_navy", nose="paint_navy", roof="paint_grey"), available="1996",
           mid_name="Double-deck high-speed car")
hauled(FR, "fr-intercity-loco", "Dual-voltage electric locomotive", "A four-axle locomotive for 25 kV and 1.5 kV DC, hauling intercity trains.",
       "fr-intercity-coach", "Intercity coach, France", "A 26.4 m air-conditioned intercity coach.",
       cars=8, speed=200, gauge=STANDARD, power=[AC25, DC15], loco_liv=dict(body="paint_grey", band="livery_orange", front="livery_orange"),
       coach_liv=dict(body="paint_grey", band="livery_orange", lower="paint_silver"), loco_dates=("1988", None), coach_dates=("1975", None))
metro(FR, "fr-rubber-metro", "Rubber-tyred metro car", "One 15 m car of a five-car metro train on rubber tyres, steered by guide bars that also carry the 750 V current.",
      cars=5, speed=80, gauge=STANDARD, power=[DC750], tyres=True, L=15.3, W=2.45, H=3.5, doors=4,
      liv=dict(body="paint_white", band="livery_green", front="livery_green", roof="paint_grey"), seats=24, standing=118,
      acc=1.4, grade=7.0, available="1956")
metro(FR, "fr-metro-car", "Steel-wheeled metro car, France", "One 15 m car of a five-car steel-wheeled metro train, 750 V from a third rail.",
      cars=5, speed=80, gauge=STANDARD, power=[DC750], L=15.0, W=2.4, H=3.5, doors=3,
      liv=dict(body="paint_white", band="paint_navy", front="paint_navy"), seats=26, standing=110, available="2008")
tram(FR, "fr-tram", "Long low-floor tram, France", "A 43 m seven-section low-floor tram for the busiest standard-gauge lines.",
     sections=[7.5, 4.0, 8.0, 4.0, 8.0, 4.0, 7.5], speed=70, gauge=STANDARD, W=2.65, seats=78, standing=210,
     liv=dict(body="paint_white", lower="livery_lime", front="livery_charcoal"), available="1985")
city_bus(FR, "fr-city-bus", "City bus, France", "A 12 m low-floor city bus with three double doors.",
         liv=dict(body="paint_white", lower="paint_teal"), available="1996")
city_bus(FR, "fr-articulated-bus", "Battery articulated bus, France", "An 18 m battery-electric articulated bus for high-level bus lines, with four doors.",
         liv=dict(body="paint_white", lower="livery_purple"), L=18.0, articulated=True, available="2019")

# --- Italy ------------------------------------------------------------------
IT = "italy"
emu(IT, "it-double-deck-regional", "Double-deck regional unit, Italy", "A five-car double-deck regional unit at 3 kV DC.",
    cars=5, speed=160, gauge=STANDARD, power=[DC3], double=True, H=4.3, L=26.0, doors=2, door_w=1.3, seats=130, standing=100,
    ends=("slope", "slope"), nose=2.5, liv=dict(body="paint_white", band="livery_green", lower="paint_grey", front="red_paint", band_y=(2.45, 2.6)),
    empty=55.0, gross=72.0, available="2019")
emu(IT, "it-regional-emu", "Regional electric unit, Italy", "A four-car single-deck regional unit at 3 kV DC with low floors at the doors.",
    cars=4, speed=160, gauge=STANDARD, power=[DC3], ends=("slope", "slope"), nose=2.5, floor=0.9, doors=2,
    liv=dict(body="paint_white", band="livery_green", lower="paint_grey", front="red_paint"), seats=60, standing=80, available="2014")
high_speed(IT, "it-high-speed", "High-speed train, Italy, 8 cars", "An eight-car high-speed multiple unit for the 25 kV high-speed lines and 3 kV DC main lines, 300 km/h.",
           cars=8, speed=300, gauge=STANDARD, power=[AC25, DC3], liv=dict(body="livery_red", band="paint_silver", nose="livery_charcoal"), available="2008")
hauled(IT, "it-intercity-loco", "Electric locomotive, 3 kV DC", "A four-axle 3 kV DC locomotive for intercity and regional trains.",
       "it-intercity-coach", "Intercity coach, Italy", "A 26.4 m intercity coach.",
       cars=7, speed=200, gauge=STANDARD, power=[DC3], loco_liv=dict(body="paint_white", band="livery_green", front="red_paint"),
       coach_liv=dict(body="paint_white", band="livery_green", lower="paint_grey"), loco_dates=("1999", None), coach_dates=("1980", None))
metro(IT, "it-metro-car", "Metro car, Italy", "One 17 m car of a six-car metro train, 1.5 kV DC from overhead wires.",
      cars=6, speed=90, gauge=STANDARD, power=[DC15], third_rail=False, L=17.5, W=2.85, liv=dict(body="paint_silver", band="livery_green", front="paint_white"),
      available="2000")
tram(IT, "it-tram", "Articulated tram, Italy", "A 35 m low-floor tram at 600 V for the standard-gauge city networks.",
     sections=[7.5, 4.0, 8.0, 4.0, 7.5], speed=70, gauge=STANDARD, power=("600V DC",), liv=dict(body="livery_orange", lower="paint_white", front="livery_orange"),
     available="2000")

# --- Switzerland ------------------------------------------------------------
CH = "switzerland"
ch_red = dict(body="livery_red", band="paint_white", lower="paint_grey", front="livery_red", roof="paint_grey")
emu(CH, "ch-double-deck-commuter", "Double-deck commuter unit, Switzerland", "A four-car double-deck commuter unit at 15 kV 16.7 Hz.",
    cars=4, speed=160, gauge=STANDARD, power=[AC15], double=True, H=4.6, L=25.0, doors=2, door_w=1.8, seats=110, standing=130,
    ends=("slope", "slope"), nose=2.5, liv=dict(body="livery_red", band="paint_white", front="paint_white", roof="paint_grey", band_y=(2.55, 2.7)),
    empty=55.0, gross=72.0, available="2011")
hauled(CH, "ch-intercity-loco", "Electric locomotive, 15 kV 16.7 Hz", "A four-axle 15 kV 16.7 Hz locomotive for double-deck intercity trains.",
       "ch-intercity-double-deck", "Double-deck intercity coach", "A 26.8 m double-deck intercity coach.",
       cars=9, speed=200, gauge=STANDARD, power=[AC15], loco_liv=ch_red, coach_liv=dict(body="paint_white", band="livery_red", lower="paint_grey"),
       coach_double=True, coach_H=4.6, L_coach=26.8, coach_seats=110, loco_dates=("1992", None), coach_dates=("1997", None))
emu(CH, "ch-metre-gauge-unit", "Metre-gauge regional unit", "A three-car metre-gauge unit at 11 kV 16.7 Hz for the mountain lines, climbing 7 % on adhesion.",
    cars=3, speed=100, gauge=METRE, power=["11kV 16.7Hz"], L=18.0, W=2.65, H=3.75, ends=("slope", "slope"), nose=2.0,
    liv=dict(body="livery_red", band="paint_grey", front="paint_white"), doors=2, seats=50, standing=60, turn=45.0, grade=7.0,
    floor=1.0, available="2010")
emu(CH, "ch-rack-railcar", "Rack railcar", "A two-car metre-gauge railcar with a cogwheel for rack sections up to 25 %, at 1.5 kV DC.",
    cars=2, speed=40, gauge=METRE, power=[DC15], L=17.0, W=2.65, H=3.7, liv=dict(body="livery_red", band="livery_cream", front="livery_cream"),
    doors=2, seats=48, standing=40, turn=60.0, grade=25.0, acc=0.6, kwh_car=6.0, kind="rack", available="1989")
# A rack-only locomotive below its two coaches (#427): it pushes them up and leads them down, as on the Brienz Rothorn
# and Austria's Schafberg and Schneeberg; no adhesion drive, so its trains keep to rack track.
hauled(CH, "ch-rack-loco", "Rack locomotive, pushing", "A diesel rack-only locomotive that pushes its two coaches up rack track of up to 25 % and leads them down.",
       "ch-rack-coach", "Rack railway coach", "A 12 m open-windowed coach for a pushed rack train.",
       cars=3, speed=15, gauge=METRE, power=[], kind="rack", electric=False, L_loco=10.5, W=2.6, H=3.6, L_coach=12.0, coach_H=3.4,
       coach_W=2.6, coach_seats=48, kw=600, loco_mass=24.0, per_km=3.0, loco_liv=dict(body="livery_red", band="livery_cream", front="livery_cream"),
       coach_liv=dict(body="livery_cream", band="livery_red", lower="livery_red"), loco_dates=("1975", None), coach_dates=("1975", None),
       max_units=1, turn=60.0, grade=25.0, acc=0.3, rack_only=True, pushes=True, price=3_500_000, maint_y=40_000)
metro(CH, "ch-rubber-metro", "Automated rubber-tyred metro", "A two-car driverless rubber-tyred metro unit for steep city lines, 750 V from a third rail.",
      cars=2, speed=60, gauge=STANDARD, power=[DC750], tyres=True, L=15.3, W=2.45, H=3.4, doors=3, crew=0,
      liv=dict(body="paint_white", band="livery_red", front="livery_red"), grade=12.0, acc=1.3, available="2008")
tram(CH, "ch-tram", "Metre-gauge tram, Switzerland", "A 42 m low-floor tram for metre-gauge city networks, 600 V.",
     sections=[8.0, 4.5, 7.5, 4.5, 7.5, 4.5, 8.0], W=2.4, speed=70, gauge=METRE, power=("600V DC",), seats=90, standing=180,
     liv=dict(body="livery_cream", lower="livery_dark_green", front="livery_dark_green"), grade=8.0, available="2009")

# --- Germany ----------------------------------------------------------------
DE = "germany"
emu(DE, "de-s-bahn-emu", "S-Bahn unit, overhead wire", "A four-car S-Bahn unit for 15 kV 16.7 Hz, three wide doors a side.",
    cars=4, speed=140, gauge=STANDARD, power=[AC15], doors=3, door_w=1.4, floor=1.0, L=17.0, W=3.0, H=4.2,
    ends=("slope", "slope"), nose=1.8, liv=dict(body="livery_red", band="paint_white", lower="paint_white", front="livery_red"),
    seats=48, standing=100, available="2000")
emu(DE, "de-s-bahn-third-rail", "S-Bahn unit, third rail", "A four-car S-Bahn unit taking 750 V from a third rail, for the cities whose S-Bahn has no wires.",
    cars=4, speed=100, gauge=STANDARD, power=[DC750], third_rail=True, doors=3, door_w=1.4, floor=1.0, L=18.4, W=3.1, H=3.6,
    liv=dict(body="livery_red", lower="yellow_paint", front="livery_red"), seats=46, standing=110, available="1996")
emu(DE, "de-double-deck-regional", "Double-deck regional unit, Germany", "A four-car double-deck regional unit at 15 kV 16.7 Hz.",
    cars=4, speed=160, gauge=STANDARD, power=[AC15], double=True, H=4.6, L=26.0, doors=2, door_w=1.3, seats=120, standing=110,
    ends=("slope", "slope"), nose=2.5, liv=dict(body="paint_white", band="livery_red", lower="livery_red", front="livery_red", band_y=(2.55, 2.7)),
    empty=55.0, gross=72.0, available="2007")
high_speed(DE, "de-high-speed", "High-speed train, Germany, 8 cars", "An eight-car high-speed multiple unit for 15 kV 16.7 Hz and 25 kV, 300 km/h.",
           cars=8, speed=300, gauge=STANDARD, power=[AC15, AC25], liv=dict(body="paint_white", band="livery_charcoal", nose="paint_white"), available="1991")
hauled(DE, "de-intercity-loco", "Electric locomotive, Germany", "A four-axle 15 kV 16.7 Hz locomotive for intercity trains.",
       "de-intercity-coach", "Intercity coach, Germany", "A 26.4 m intercity open coach.",
       cars=8, speed=200, gauge=STANDARD, power=[AC15], loco_liv=dict(body="livery_red", band="paint_white", front="livery_red"),
       coach_liv=dict(body="paint_white", band="livery_red"), loco_dates=("1997", None), coach_dates=("1980", None))
metro(DE, "de-u-bahn-car", "U-Bahn car, Germany", "One 16 m car of a six-car U-Bahn train, 750 V from a third rail.",
      cars=6, speed=80, gauge=STANDARD, power=[DC750], L=16.0, W=2.65, H=3.4, doors=3, liv=dict(body="yellow_paint", band="paint_white", front="yellow_paint"),
      available="1998")
tram(DE, "de-tram", "Articulated tram, Germany", "A 30 m low-floor tram for the standard-gauge networks, 750 V.",
     sections=[7.0, 4.0, 8.0, 4.0, 7.0], speed=70, gauge=STANDARD, W=2.4, liv=dict(body="livery_cream", lower="livery_red", front="livery_red"),
     seats=64, standing=120, available="1990")

# --- United Kingdom ---------------------------------------------------------
UK = "united-kingdom"
uk_front = "yellow_paint"
emu(UK, "uk-third-rail-emu", "Third-rail suburban unit", "A five-car 750 V third-rail suburban unit, built to Britain's smaller loading gauge.",
    cars=5, speed=160, gauge=STANDARD, power=[DC750], third_rail=True, L=20.0, W=2.8, H=3.75, doors=2, door_w=1.5,
    liv=dict(body="paint_white", band="paint_navy", lower="paint_navy", front=uk_front), seats=64, standing=90, available="2003")
emu(UK, "uk-dual-voltage-emu", "Dual-voltage commuter unit", "A twelve-car commuter unit for 25 kV wires and 750 V third rail, through the city centre.",
    cars=12, speed=160, gauge=STANDARD, power=[AC25, DC750], L=20.0, W=2.8, H=3.75, doors=2, door_w=1.6, floor=1.0,
    ends=("slope", "slope"), nose=1.6, liv=dict(body="paint_white", band="livery_light_blue", front=uk_front),
    secondary="third_rail", s_km=3.0, s_range=0, powertrain="dual_mode", seats=55, standing=85, kwh_car=2.6, available="2016")
emu(UK, "uk-regional-dmu", "Regional diesel unit, United Kingdom", "A two-car diesel unit for Britain's unelectrified branch and regional lines.",
    cars=2, speed=120, gauge=STANDARD, power=[], diesel=True, L=23.0, W=2.73, H=3.77, doors=2, door_w=1.2,
    liv=dict(body="livery_charcoal", band="livery_lime", front=uk_front), seats=70, standing=50, available="1984")
emu(UK, "uk-slam-door-emu", "Slam-door suburban unit", "A four-car third-rail unit of the old kind with a door to every seating bay, no longer built.",
    cars=4, speed=145, gauge=STANDARD, power=[DC750], third_rail=True, L=20.0, W=2.82, H=3.8, doors=8, sliding=False,
    liv=dict(body="livery_dark_green", front=uk_front), seats=88, standing=40, step_free=False, boarding=3.0,
    available="1951", discontinued="1974")
high_speed(UK, "uk-intercity-bimode", "Bi-mode intercity train, United Kingdom, 9 cars", "A nine-car intercity unit for 25 kV wires and diesel beyond them, 200 km/h, to Britain's loading gauge.",
           cars=9, speed=200, gauge=STANDARD, power=[AC25], L_end=26.0, L_mid=26.0, W=2.7, H=3.85, nose=5.0,
           liv=dict(body="paint_navy", band="paint_silver", nose=uk_front), available="2017",
           end_extra=dict(kind="intercity", secondary="diesel", s_km=4.0, s_range=1000, powertrain="dual_mode", co2=10600, nox=48, pm=1000),
           mid_name="Bi-mode intercity car")
emu(UK, "uk-high-speed-emu", "Domestic high-speed unit", "A six-car domestic high-speed unit for 25 kV high-speed lines and 750 V third rail beyond, 225 km/h.",
    cars=6, speed=225, gauge=STANDARD, power=[AC25, DC750], kind="high_speed", L=20.0, W=2.8, H=3.8, ends=("slope", "slope"), nose=3.0, doors=2,
    liv=dict(body="livery_charcoal", band="livery_light_blue", front=uk_front), secondary="third_rail", s_km=3.0, s_range=0, powertrain="dual_mode",
    seats=60, standing=40, kwh_car=3.4, available="2009")
metro(UK, "uk-tube-car", "Deep-level tube car", "One 16 m car of a seven-car deep-level tube train, low and round to fit the small tunnels, 630 V from conductor rails.",
      cars=7, speed=100, gauge=STANDARD, power=["630V DC"], L=16.0, W=2.62, H=2.87, doors=2,
      liv=dict(body="paint_white", band="paint_navy", front="livery_red", door="livery_red"), seats=32, standing=110, available="1992")
tram(UK, "uk-tram", "Articulated tram, United Kingdom", "A 32 m low-floor tram for Britain's street-running light rail, 750 V.",
     sections=[8.0, 5.0, 6.0, 5.0, 8.0], speed=80, gauge=STANDARD, liv=dict(body="paint_silver", lower="livery_purple", front="livery_purple"), available="1999")
both_sides(UK, "uk-double-deck-bus", "Double-deck bus", "An 11 m two-axle low-floor double-deck hybrid bus, 4.3 m high.",
           liv=dict(body="livery_red", lower="paint_black"), L=11.2, double=True, available="2008")
both_sides(UK, "uk-city-bus", "Single-deck city bus, United Kingdom", "A 12 m low-floor single-deck bus with two doors.",
           liv=dict(body="paint_white", lower="paint_navy"), doors=2, seats=38, standing=52, available="1995")

# --- United States ----------------------------------------------------------
US = "united-states"
hauled(US, "us-commuter-loco", "Commuter diesel locomotive", "A four-axle diesel locomotive for push-pull bilevel commuter trains.",
       "us-bilevel-coach", "Bilevel commuter coach", "A 26 m bilevel commuter coach for the large North American loading gauge.",
       cars=6, speed=145, gauge=STANDARD, power=[], kind="commuter", electric=False, L_loco=21.0, W=3.15, H=4.7, loco_nose=1.2, kw=3200,
       loco_mass=100.0, per_km=4.0, loco_liv=dict(body="paint_silver", band="blue_paint", front="blue_paint"),
       coach_liv=dict(body="livery_stainless", band="blue_paint", roof="paint_grey"), coach_double=True, coach_H=4.85, coach_W=3.2,
       coach_seats=140, loco_dates=("1994", None), coach_dates=("1978", None))
emu(US, "us-commuter-emu", "Commuter electric unit, United States", "A 26 m electric commuter car for overhead wire and third rail, run in married pairs up to twelve.",
    cars=8, speed=160, gauge=STANDARD, power=["12.5kV 60Hz", "700V DC"], L=25.9, W=3.2, H=4.1, doors=2, door_w=1.3,
    liv=dict(body="livery_stainless", band="livery_red", front="livery_stainless"), secondary="third_rail", s_km=3.0, s_range=0,
    powertrain="dual_mode", seats=110, standing=60, empty=60.0, gross=72.0, available="2002")
hauled(US, "us-intercity-loco", "Intercity diesel locomotive", "A four-axle 200 km/h diesel locomotive for long-distance trains.",
       "us-intercity-coach", "Bilevel long-distance coach", "A 26 m bilevel coach for long-distance trains.",
       cars=7, speed=177, gauge=STANDARD, power=[], electric=False, L_loco=21.5, W=3.15, H=4.75, loco_nose=1.6, kw=3300,
       loco_mass=100.0, per_km=4.5, loco_liv=dict(body="paint_silver", band="livery_red", front="paint_navy"),
       coach_liv=dict(body="livery_stainless", band="livery_red", lower="paint_navy"), coach_double=True, coach_H=4.9, coach_W=3.2,
       coach_seats=74, loco_dates=("2016", None), coach_dates=("1979", None))
high_speed(US, "us-high-speed", "High-speed trainset, United States, 9 cars", "A nine-car tilting high-speed trainset for 12.5 kV and 25 kV 60 Hz, 240 km/h.",
           cars=9, speed=240, gauge=STANDARD, power=["12.5kV 60Hz", "25kV 60Hz", "12kV 25Hz"], W=3.2, H=4.2, nose=6.0,
           liv=dict(body="livery_stainless", band="paint_navy", nose="livery_charcoal"), available="2000")
metro(US, "us-subway-car", "Subway car, United States", "One 18 m car of an eight-car subway train, 625 V from a third rail.",
      cars=8, speed=90, gauge=STANDARD, power=["625V DC"], L=18.4, W=3.05, H=3.7, doors=4,
      liv=dict(body="livery_stainless", band="paint_navy", front="livery_stainless"), seats=40, standing=140, available="2000")
metro(US, "us-light-rail", "Light rail vehicle, United States", "A 28 m high-floor articulated light rail vehicle under 750 V wires, coupled in trains of three.",
      cars=3, speed=90, gauge=STANDARD, power=[DC750], third_rail=False, kind="light_rail", L=28.0, W=2.65, H=3.8, doors=4,
      liv=dict(body="paint_white", band="livery_red", front="livery_red"), seats=64, standing=110, empty=45.0, gross=58.0, axles=6,
      turn=25.0, grade=6.0, price=4_000_000, available="1981")
tram(US, "us-streetcar", "Modern streetcar", "A 20 m three-section low-floor streetcar for downtown loops, 750 V.",
     sections=[7.5, 5.0, 7.5], speed=70, gauge=STANDARD, liv=dict(body="livery_orange", lower="paint_silver", front="livery_orange"),
     seats=30, standing=110, available="2001")

# --- China ------------------------------------------------------------------
CN = "china"
high_speed(CN, "cn-high-speed", "High-speed trainset, China, 8 cars", "An eight-car 350 km/h high-speed multiple unit at 25 kV, wider than European trains.",
           cars=8, speed=350, gauge=STANDARD, power=[AC25], W=3.36, H=4.05, nose=9.0, L_end=27.2, L_mid=25.0, seats_end=40, seats_mid=90,
           liv=dict(body="paint_white", band="blue_paint", nose="paint_grey"), kwh_car=3.5, available="2008")
emu(CN, "cn-suburban-emu", "Suburban electric unit, China", "An eight-car 25 kV suburban unit for city-region lines, with three doors a side.",
    cars=8, speed=160, gauge=STANDARD, power=[AC25], L=25.0, W=3.3, H=4.2, doors=3, door_w=1.3, ends=("slope", "slope"), nose=2.5,
    liv=dict(body="paint_white", band="livery_red", front="livery_red"), seats=90, standing=140, available="2014")
hauled(CN, "cn-intercity-loco", "Electric locomotive, China", "A six-axle 25 kV locomotive for long-distance passenger trains.",
       "cn-intercity-coach", "Long-distance coach, China", "A 25.5 m air-conditioned long-distance coach, green with a yellow line.",
       cars=16, speed=160, gauge=STANDARD, power=[AC25], L_loco=21.0, W=3.1, H=4.75, loco_axles=6, kw=7200, loco_mass=138.0,
       loco_liv=dict(body="livery_red", band="paint_white", front="livery_red"), coach_liv=dict(body="livery_dark_green", band="yellow_paint"),
       L_coach=25.5, coach_W=3.1, coach_H=4.4, coach_seats=118, loco_dates=("2001", None), coach_dates=("1997", None))
metro(CN, "cn-metro-car", "Metro car, China", "One 22 m wide-bodied car of a six-car metro train, 1.5 kV DC from overhead wires.",
      cars=6, speed=80, gauge=STANDARD, power=[DC15], third_rail=False, L=22.8, W=3.0, H=3.8, doors=4,
      liv=dict(body="livery_stainless", band="livery_red", front="paint_white"), seats=56, standing=254, empty=38.0, gross=58.0, available="1995")
maglev(CN, "cn-maglev", "Airport maglev, China", "A car of a five-car Transrapid-style maglev, 430 km/h on its own guideway, wrapped round it on its levitation frames.",
       cars=5, speed=430, liv=dict(body="paint_white", band="blue_paint", front="paint_white", lower="paint_grey"), L=25.0, W=3.7, H=4.2,
       seats=88, available="2004")
tram(CN, "cn-tram", "Low-floor tram, China", "A 35 m five-section low-floor tram, 750 V.",
     sections=[8.0, 4.5, 9.0, 4.5, 8.0], speed=70, gauge=STANDARD, liv=dict(body="paint_white", lower="livery_light_blue", front="livery_light_blue"),
     available="2010")

# --- Japan ------------------------------------------------------------------
JP = "japan"
emu(JP, "jp-commuter-emu", "Commuter electric unit, Japan", "A 20 m stainless-steel commuter car with four doors a side, in ten-car trains on 1067 mm narrow gauge at 1.5 kV DC.",
    cars=10, speed=120, gauge=CAPE, power=[DC15], L=20.0, W=2.95, H=4.0, doors=4, door_w=1.3,
    liv=dict(body="livery_stainless", band="livery_orange", front="livery_charcoal"), seats=54, standing=106, available="1993")
emu(JP, "jp-commuter-emu-painted", "Painted commuter unit, Japan", "A 20 m painted steel commuter car of the older kind, four doors a side, narrow gauge; no longer built.",
    cars=10, speed=100, gauge=CAPE, power=[DC15], L=20.0, W=2.87, H=4.1, doors=4, door_w=1.3,
    liv=dict(body="livery_lime", front="livery_lime"), seats=54, standing=90, available="1963", discontinued="1984")
emu(JP, "jp-limited-express", "Limited express unit, Japan", "A narrow-gauge limited express car for 1.5 kV DC and 20 kV AC, in nine-car trains at 130 km/h.",
    cars=9, speed=130, gauge=CAPE, power=[DC15, "20kV 50Hz"], kind="intercity", L=21.0, W=2.95, H=4.0, ends=("slope", "slope"), nose=3.0, doors=1,
    door_w=1.0, liv=dict(body="paint_white", band="livery_purple", front="livery_purple"), seats=60, standing=0, boarding=3.0, available="2001")
emu(JP, "jp-regional-dmu", "Regional diesel car, Japan", "A single 20 m diesel railcar with a cab at each end, run alone or in pairs on rural narrow-gauge lines.",
    cars=2, speed=100, gauge=CAPE, power=[], diesel=True, L=20.0, W=2.8, H=4.0, doors=2, door_w=1.0,
    liv=dict(body="paint_white", band="livery_green", front="livery_green"), seats=50, standing=70, available="1990")
high_speed(JP, "jp-shinkansen", "Shinkansen trainset, 16 cars", "A sixteen-car standard-gauge high-speed train at 25 kV 60 Hz, 300 km/h, with a very long nose against tunnel boom.",
           cars=16, speed=300, gauge=STANDARD, power=["25kV 60Hz"], W=3.38, H=3.65, nose=10.5, L_end=27.4, L_mid=25.0, seats_end=65, seats_mid=100,
           liv=dict(body="paint_white", band="blue_paint", nose="paint_white"), available="1964")
maglev(JP, "jp-maglev", "Superconducting maglev, Japan", "A car of a sixteen-car superconducting maglev for 500 km/h, with a very long nose, on its own guideway; from 2034.",
       cars=16, speed=505, liv=dict(body="paint_white", band="blue_paint", front="paint_white", lower="paint_grey"), L=24.3, W=2.9, H=3.1,
       nose=8.0, seats=68, doors=1, available="2034")
metro(JP, "jp-subway-car", "Subway car, Japan", "One 16 m car of a six-car subway train on standard gauge, 600 V from a third rail.",
      cars=6, speed=80, gauge=STANDARD, power=["600V DC"], L=16.0, W=2.55, H=3.5, doors=3,
      liv=dict(body="livery_stainless", band="livery_orange", front="livery_orange"), seats=30, standing=100, available="2012")
tram(JP, "jp-tram", "Low-floor tram, Japan", "A 30 m five-section low-floor tram on standard gauge, 600 V.",
     sections=[6.5, 4.0, 9.0, 4.0, 6.5], speed=60, gauge=STANDARD, W=2.45, power=("600V DC",),
     liv=dict(body="paint_white", lower="livery_green", front="livery_green"), seats=56, standing=93, available="2005")


# --- Future concepts (issue #420) -------------------------------------------
FU = "future"
maglev(FU, "fu-vacuum-tube-pod", "Vacuum-tube pod", "A 28-seat pod for a low-pressure tube, levitated and driven by the tube's linear motors at 1000 km/h; from 2045.",
       cars=1, speed=1000, liv=dict(body="paint_white", band="livery_charcoal", front="livery_charcoal", lower="paint_grey"), L=30.0, W=2.7, H=2.8,
       nose=8.0, seats=28, doors=1, kind="vacuum_tube", kwh_car=9.0, power_kw=4000, price=6_000_000, life_km=20_000_000, noise=60,
       available="2045")


# =============================================================================
# Writing
# =============================================================================

def figures(v):
    f = dict(BASE)
    f.update({k: v[k] for k in v if k in BASE})
    return f


def vehicle_toml(v, lo, hi):
    f = figures(v)
    rail = f["mode"] == "rail"
    passengers = f["seats"] + f["standing"]
    life_y, life_km, age_share = f["life_y"], f["life_km"], f["age_share"]
    wear_year = round(90 * age_share / life_y, 3)
    wear_100k = round(90 * (1 - age_share) / (life_km / 100_000), 4)
    lines = [
        "# OpenSkylines asset. Lengths in metres, model axes (+Y up, front faces +Z). See docs/ASSETS.md.",
        "# Generated by Tools/assets/country_vehicles.py: change the script, not this file.",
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
    ]
    if f["side"]:
        lines.append(f"traffic_side = {quote(f['side'])}")
    if f["available"]:
        lines.append(f'available = "{f["available"]}"')
    if f["discontinued"]:
        lines.append(f'discontinued = "{f["discontinued"]}"')
    lines += [
        "",
        "[vehicle]",
        f"mode = {quote(f['mode'])}",
        f"max_speed_kmh = {num(v['speed'])}",
        f"passengers = {passengers}",
        "cargo_t = 0.0",
        f"role = {quote(v['role'])}",
        f"seats = {f['seats']}",
        f"standing = {f['standing']}",
        f"wheelchair_spaces = {f['wheelchair']}",
        f"crew = {f['crew']}",
        "cargo_m3 = 0.0",
        f"doors = {f['doors']}",
        f"boarding_s = {fnum(f['boarding'])}",
        f"step_free = {'true' if f['step_free'] else 'false'}",
        "loading_min = 0.0",
        f"max_units = {f['max_units']}",
    ]
    if rail:
        lines.append(f"gauge_mm = {f['gauge']}")
        if f["second_gauge"]:
            lines.append(f"second_gauge_mm = {f['second_gauge']}")
        if f["power"]:
            lines.append("power_systems = [" + ", ".join(quote(p) for p in f["power"]) + "]")
        if f["kind"]:
            lines.append(f"line_kind = {quote(f['kind'])}")
        if f["cars"]:
            lines.append(f"train_cars = {f['cars']}")
        if f["end_cars"]:
            lines.append(f"end_cars = {f['end_cars']}")
        if f["middle"]:
            lines.append(f"middle_car = {quote(f['middle'])}")
        if f["rack_only"]:
            lines.append("rack_only = true")
        if f["pushes"]:
            lines.append("pushes_uphill = true")
    lines += [
        "",
        "[vehicle_performance]",
        f"acceleration_ms2 = {fnum(f['acc'])}",
        f"braking_ms2 = {fnum(f['brake'])}",
        f"emergency_braking_ms2 = {fnum(f['emergency'])}",
        f"power_kw = {fnum(f['power_kw'])}",
        f"empty_mass_t = {fnum(f['empty'])}",
        f"gross_mass_t = {fnum(f['gross'])}",
        f"axles = {f['axles']}",
        f"turning_radius_m = {fnum(f['turn'])}",
        f"max_gradient_pct = {fnum(f['grade'])}",
        "",
        "[vehicle_energy]",
        f"primary = {quote(f['primary'])}",
        f"primary_per_km = {fnum(f['per_km'])}",
        f"primary_range_km = {fnum(f['range_km'])}",
    ]
    if f["secondary"]:
        lines += [
            f"secondary = {quote(f['secondary'])}",
            f"secondary_per_km = {fnum(f['s_km'])}",
            f"secondary_range_km = {fnum(f['s_range'])}",
        ]
    lines += [
        f"powertrain = {quote(f['powertrain'])}",
        "",
        "[vehicle_emissions]",
        f"co2_g_per_km = {fnum(f['co2'])}",
        f"nox_g_per_km = {fnum(f['nox'])}",
        f"pm_mg_per_km = {fnum(f['pm'])}",
        f"noise_db = {fnum(f['noise'])}",
        "",
        "[vehicle_costs]",
        f"price_eur = {fnum(f['price'])}",
        f"life_years = {fnum(life_y)}",
        f"life_km = {fnum(life_km)}",
        'depreciation = "straight_line"',
        f"residual_pct = {fnum(f['residual'])}",
        f"maintenance_eur_per_km = {fnum(f['maint_km'])}",
        f"maintenance_eur_per_year = {fnum(f['maint_y'])}",
        f"maintenance_growth_pct_per_year = {fnum(f['growth'])}",
        f"mdbf_km = {fnum(f['mdbf'])}",
        f"wear_pct_per_year = {fnum(wear_year)}",
        f"wear_pct_per_100k_km = {fnum(wear_100k)}",
        "",
    ]
    return "\n".join(lines)


def manifest(country):
    name, description = COUNTRIES[country]
    return (f"# The base game's rolling stock for {name}: trains, metro and trams.\n"
            "# Generated by Tools/assets/country_vehicles.py; see docs/ASSETS.md.\n"
            f'id = "core.vehicles-{country}"\n'
            f"name = {quote('Rolling stock: ' + name)}\n"
            f"description = {quote(description)}\n"
            'author = "OpenSkylines"\n'
            f'version = "{PACKAGE_VERSION}"\n'
            'game = ">=0.1"\n'
            'kind = ["assets"]\n'
            'category = "vehicles"\n')


def write_country(country, out, listing):
    vehicles = [v for v in VEHICLES if v["country"] == country]
    assets_dir = os.path.join(out, "assets")
    os.makedirs(assets_dir, exist_ok=True)
    wanted = {v["id"] for v in vehicles}
    if len(wanted) != len(vehicles):
        sys.exit(f"{country}: duplicate vehicle ids")
    for v in vehicles:
        if figures(v)["middle"] and figures(v)["middle"] not in wanted:
            sys.exit(f"{v['id']}: middle car {figures(v)['middle']} is not in the pack")
    for entry in sorted(os.listdir(assets_dir)):
        base = entry[:-5] if entry.endswith(".meta") else entry
        if base not in wanted:
            path = os.path.join(assets_dir, entry)
            shutil.rmtree(path) if os.path.isdir(path) else os.remove(path)
    with open(os.path.join(out, "manifest.toml"), "w", encoding="utf-8", newline="\n") as f:
        f.write(manifest(country))
    for v in vehicles:
        m = Mesh()
        v["build"](m)
        check_doors(v["id"], m)
        lo, hi = m.bounds()
        folder = os.path.join(assets_dir, v["id"])
        os.makedirs(folder, exist_ok=True)
        write_glb(m, os.path.join(folder, "model.glb"), v["id"])
        with open(os.path.join(folder, "asset.toml"), "w", encoding="utf-8", newline="\n") as f:
            f.write(vehicle_toml(v, lo, hi))
        if listing:
            print(f"{v['id']:28} {hi[0]-lo[0]:6.2f} w {hi[2]-lo[2]:7.2f} l {hi[1]-max(0, lo[1]):6.2f} h  below {min(0, lo[1]):6.2f}  {m.triangles():6d} tris")
    write_metas(out)
    print(f"{len(vehicles)} vehicles written to {os.path.relpath(out, REPO)}")


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--country", choices=sorted(COUNTRIES), help="only this country's pack")
    ap.add_argument("--out", default=PACKAGES_DIR, help="folder the core.vehicles-<country> packages go in")
    ap.add_argument("--list", action="store_true", help="print each vehicle's size and triangles")
    args = ap.parse_args()
    for country in COUNTRIES:
        if args.country and country != args.country:
            continue
        write_country(country, os.path.join(args.out, f"core.vehicles-{country}"), args.list)


if __name__ == "__main__":
    main()
