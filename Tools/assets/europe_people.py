#!/usr/bin/env python3
"""Generates the base game's pack of people, core.europe-people.

    python3 Tools/assets/europe_people.py [--root FOLDER] [--list]

Low-poly people at true size for the streets: walkers of every age and
build (adults 1.55 to 1.90 m, a teenager, a child, an older person with a
stick, a wheelchair user, a parent with a pushchair, people with a shopping
bag, a briefcase or a backpack), cyclists that sit on the bicycle of
core.europe-vehicles, and people standing or sitting still, for stops and
benches. Original, generic figures; clothes vary in colour.

Conventions
-----------
- A person faces +Z and stands with their feet on y = 0, the origin between
  their feet. Their left is +X and their right -X (glTF is right-handed).
- Walkers move: their legs are child nodes "leg-l" and "leg-r" pivoting at
  the hip, their arms "arm-l" and "arm-r" pivoting at the shoulder. The game
  swings them about X as the person walks, left and right in opposite
  phase, each arm against the leg on its side (see ModelMotion in the game).
  A pushchair's and a wheelchair's wheels are "wheel" nodes and turn.
- Cyclists ("rider-*") are drawn on core.europe-vehicles/bicycle at the
  bicycle's own origin, so they are built in the bicycle's coordinates
  (saddle top 1.0 m at z -0.2, handlebar 1.02 m at z 0.4, crank 0.3 m at
  z -0.05) and NOT centred. Their legs, "pedal-l" and "pedal-r", pivot at
  the hip and swing a little as the bicycle goes.
- People standing or sitting still ("waiting-*", "seated-*") have no moving
  parts. Seated people sit on a 0.49 m seat (core.europe-starter/park-bench),
  their seat at z -0.1.
- How the game picks them: pedestrians use the props whose id starts with
  "walker-", cyclists those starting with "rider-", in any package, so a
  mod can add people by naming them the same way.

Type "prop": people are not buildings, vehicles or networks, and props are
the catalog's free-standing, unzoned models (the standing and sitting people
can be placed like a bench or a bin). Writes the package the same way as
the other generators: true 1:1 metric scale, sizes measured from the model,
the same bytes on every run. Original work, MIT like the rest of the
repository.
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
    # Skin tones.
    "skin_1": (0.96, 0.80, 0.69, 0.0, 0.7),
    "skin_2": (0.89, 0.69, 0.55, 0.0, 0.7),
    "skin_3": (0.76, 0.55, 0.40, 0.0, 0.7),
    "skin_4": (0.55, 0.37, 0.25, 0.0, 0.7),
    "skin_5": (0.36, 0.23, 0.16, 0.0, 0.7),
    # Hair.
    "hair_black": (0.06, 0.05, 0.05, 0.0, 0.8),
    "hair_brown": (0.30, 0.19, 0.11, 0.0, 0.8),
    "hair_blond": (0.80, 0.66, 0.38, 0.0, 0.8),
    "hair_auburn": (0.52, 0.22, 0.12, 0.0, 0.8),
    "hair_grey": (0.72, 0.72, 0.70, 0.0, 0.8),
    # Clothes.
    "cloth_navy": (0.12, 0.17, 0.32, 0.0, 0.9),
    "cloth_red": (0.70, 0.14, 0.14, 0.0, 0.9),
    "cloth_mustard": (0.82, 0.62, 0.16, 0.0, 0.9),
    "cloth_green": (0.22, 0.42, 0.28, 0.0, 0.9),
    "cloth_olive": (0.40, 0.42, 0.24, 0.0, 0.9),
    "cloth_grey": (0.46, 0.47, 0.49, 0.0, 0.9),
    "cloth_charcoal": (0.20, 0.21, 0.23, 0.0, 0.9),
    "cloth_white": (0.90, 0.90, 0.88, 0.0, 0.9),
    "cloth_black": (0.08, 0.08, 0.09, 0.0, 0.9),
    "cloth_denim": (0.24, 0.34, 0.52, 0.0, 0.9),
    "cloth_beige": (0.76, 0.68, 0.54, 0.0, 0.9),
    "cloth_camel": (0.66, 0.48, 0.30, 0.0, 0.9),
    "cloth_burgundy": (0.45, 0.10, 0.16, 0.0, 0.9),
    "cloth_teal": (0.12, 0.46, 0.48, 0.0, 0.9),
    "cloth_pink": (0.86, 0.52, 0.60, 0.0, 0.9),
    "cloth_sky": (0.48, 0.66, 0.84, 0.0, 0.9),
    "cloth_orange": (0.90, 0.46, 0.14, 0.0, 0.9),
    "cloth_purple": (0.40, 0.24, 0.52, 0.0, 0.9),
    # Shoes, bags and things carried.
    "shoe_black": (0.07, 0.07, 0.07, 0.0, 0.6),
    "shoe_brown": (0.32, 0.20, 0.12, 0.0, 0.6),
    "shoe_white": (0.92, 0.92, 0.90, 0.0, 0.6),
    "leather_brown": (0.36, 0.22, 0.12, 0.0, 0.6),
    "bag_canvas": (0.70, 0.64, 0.48, 0.0, 0.9),
    "helmet_white": (0.94, 0.94, 0.92, 0.1, 0.3),
    "phone_black": (0.05, 0.05, 0.06, 0.4, 0.2),
})

PACK_ID = "core.europe-people"
PACK = dict(
    name="European people",
    description="People for the streets at true size: walkers of every age, a wheelchair user, a parent with a pushchair, cyclists, and people waiting or sitting.",
    comment="People: walkers whose legs and arms swing, cyclists for the bicycle, and people standing or sitting still.",
    assets=[])
VERSION = "1.0.0"
SCRIPT = "Tools/assets/europe_people.py"

# Bicycle of core.europe-vehicles (Tools/assets/europe_vehicles.py), in its coordinates.
BIKE_SADDLE = (0.0, 1.0, -0.2)
BIKE_BARS_Y, BIKE_BARS_Z, BIKE_BARS_HALF = 1.02, 0.4, 0.3
BIKE_CRANK = (0.0, 0.3, -0.05)
BIKE_CRANK_R = 0.17

BENCH_SEAT_Y = 0.49


def person(id, name, description, centre=True):
    """Registers a builder fn(m) drawing one person (see the conventions above)."""
    def wrap(fn):
        PACK["assets"].append(dict(
            id=id, name=name, description=description, type="prop", zones=[], storeys=1,
            # The asset checks want every prop to declare a footing of at least 0.3 m (the
            # catalog's rule for street furniture); a person declares that minimum, a small one.
            households=0, jobs=0, visitors=0, basement_levels=0, depth_m=0.3,
            footing=(0.3, 0.3), centred=True, icon=None, build=fn, centre=centre))
        return fn
    return wrap


# =============================================================================
# Body parts. Every part takes an offset (ox, oy, oz), so the same code builds
# a limb inside its own moving node (offset 0, about its pivot) or fixed to
# the body (offset = the pivot).
# =============================================================================

class Look:
    """What a person wears and looks like."""

    def __init__(self, skin, hair, top, bottom, shoes="shoe_black", sleeves="long", legs=None,
                 hair_style="short", coat=None, skirt=None):
        self.skin, self.hair, self.top, self.bottom, self.shoes = skin, hair, top, bottom, shoes
        self.sleeves = sleeves          # long, short
        self.legs = legs or bottom      # what shows below a skirt or shorts
        self.hair_style = hair_style    # short, long, bun, bald, cap
        self.coat = coat                # a long coat over the top, its colour
        self.skirt = skirt              # a skirt or dress below the waist, its colour


class Body:
    """Proportions of a person of height H (metres), after the usual figure canon."""

    def __init__(self, H, build=1.0):
        self.H = H
        self.hip_y = 0.53 * H
        self.shoulder_y = 0.815 * H
        self.hip_x = 0.052 * H
        self.shoulder_x = 0.118 * H * build
        self.leg = self.hip_y
        self.arm = 0.40 * H
        self.head_r = (0.052 * H, 0.066 * H, 0.060 * H)
        self.head_y = H - self.head_r[1]
        self.torso_w = (0.17 * H * build, 0.20 * H * build)  # at the hips, at the shoulders
        self.torso_d = 0.115 * H * build
        self.limb = 0.042 * H * build


def leg(m, b, look, ox=0.0, oy=0.0, oz=0.0, side=1):
    """A leg hanging from the hip at (ox, oy, oz): trousers or legs, a shoe at the bottom."""
    H, L, w = b.H, b.leg, b.limb
    upper = look.bottom
    lower = look.legs
    knee = -0.5 * L
    shoe_h = 0.045 * H
    m.taper(upper, w * 1.05, w * 1.35, oy + knee, oy, oz - w * 0.55, oz + w * 0.55, oz - w * 0.7, oz + w * 0.7, cx=ox)
    m.taper(lower, w * 0.8, w * 1.05, oy - L + shoe_h, oy + knee, oz - w * 0.45, oz + w * 0.45, oz - w * 0.55, oz + w * 0.55, cx=ox)
    m.box(look.shoes, ox - w * 0.55, ox + w * 0.55, oy - L, oy - L + shoe_h, oz - 0.045, oz + 0.15)


def arm(m, b, look, ox=0.0, oy=0.0, oz=0.0):
    """An arm hanging from the shoulder at (ox, oy, oz): sleeve, forearm, hand."""
    A, w = b.arm, b.limb * 0.85
    sleeve = look.coat or look.top
    elbow = -0.45 * A
    m.taper(sleeve, w * 0.95, w * 1.15, oy + elbow, oy, oz - w * 0.55, oz + w * 0.55, oz - w * 0.6, oz + w * 0.6, cx=ox)
    fore = sleeve if look.sleeves == "long" or look.coat else look.skin
    m.taper(fore, w * 0.8, w * 0.95, oy - A * 0.86, oy + elbow, oz - w * 0.45, oz + w * 0.45, oz - w * 0.5, oz + w * 0.5, cx=ox)
    m.box(look.skin, ox - w * 0.4, ox + w * 0.4, oy - A, oy - A * 0.86, oz - w * 0.5, oz + w * 0.55)


def head(m, b, look, oz=0.0, oy=0.0):
    """Neck, head and hair; oz leans the head forwards."""
    H = b.H
    rx, ry, rz = b.head_r
    cy = b.head_y + oy
    m.taper(look.skin, b.limb * 0.9, b.limb * 0.9, b.shoulder_y + oy - 0.01 * H, cy - ry * 0.6, oz - 0.02, oz + 0.02, oz - 0.02, oz + 0.02)
    m.ellipsoid(look.skin, 0.0, cy, oz, rx, ry, rz, seg=8, rings=5)
    style = look.hair_style
    if style == "bald":
        return
    if style == "cap":
        m.ellipsoid(look.hair, 0.0, cy + 0.02 * H, oz - 0.005 * H, rx * 1.08, ry * 0.75, rz * 1.06, seg=8, rings=4)
        m.box(look.hair, -rx * 0.8, rx * 0.8, cy + 0.025 * H, cy + 0.032 * H, oz, oz + rz * 1.7)  # the peak
        return
    m.ellipsoid(look.hair, 0.0, cy + 0.012 * H, oz - 0.016 * H, rx * 1.07, ry * 0.9, rz * 0.95, seg=8, rings=5)
    if style == "long":
        m.box(look.hair, -rx * 1.0, rx * 1.0, cy - ry * 1.5, cy + ry * 0.3, oz - rz * 1.0, oz - rz * 0.2)
    elif style == "bun":
        m.ellipsoid(look.hair, 0.0, cy + ry * 0.55, oz - rz * 1.0, rx * 0.45, ry * 0.4, rz * 0.4, seg=6, rings=4)


def torso(m, b, look, lean=0.0, oy=0.0):
    """Hips to shoulders, leaning forwards by `lean` metres at the shoulders; a skirt or coat below the waist."""
    H = b.H
    wh, ws = b.torso_w
    d = b.torso_d
    hip, sh = b.hip_y + oy, b.shoulder_y + oy
    waist = hip + 0.06 * H
    # Hips and seat in the trousers' (or skirt's) colour, the top above the waist.
    m.taper(look.coat or look.skirt or look.bottom, wh, wh, hip - 0.03 * H, waist, -d * 0.5, d * 0.5, -d * 0.5, d * 0.5)
    top = look.coat or look.top
    m.taper(top, wh * 1.02, ws, waist, sh + 0.01 * H, -d * 0.52, d * 0.52, lean - d * 0.48, lean + d * 0.48)
    if look.skirt:
        m.frustum(look.skirt, 0.0, 0.0, wh * 0.85, wh * 0.55, 0.30 * H + oy, waist, seg=8, rz0=d * 1.0, rz1=d * 0.55)
    if look.coat:
        m.frustum(look.coat, 0.0, 0.0, wh * 0.72, wh * 0.56, 0.33 * H + oy, waist, seg=8, rz0=d * 0.85, rz1=d * 0.56)


def walker(m, look, H, build=1.0, lean=0.0, arms=True):
    """A walking person: body, head and the four moving limbs. Returns (body, left arm node, right arm node)."""
    b = Body(H, build)
    torso(m, b, look, lean)
    head(m, b, look, oz=lean * 1.2)
    for side, name in ((1, "leg-l"), (-1, "leg-r")):
        leg(m.child(name, (side * b.hip_x, b.hip_y, 0.0)), b, look)
    nodes = {}
    if arms:
        for side, name in ((1, "arm-l"), (-1, "arm-r")):
            node = m.child(name, (side * b.shoulder_x, b.shoulder_y - 0.02 * H, lean * 0.9))
            arm(node, b, look)
            nodes[side] = node
    return b, nodes.get(1), nodes.get(-1)


def stander(m, look, H, build=1.0):
    """A person standing still, arms by their sides, no moving parts."""
    b = Body(H, build)
    torso(m, b, look)
    head(m, b, look)
    for side in (1, -1):
        leg(m, b, look, side * b.hip_x, b.hip_y, 0.0)
    return b


def bent_leg(m, look, b, hip, knee, foot, shoe_fwd=0.14):
    """A leg bent at the knee, from points hip -> knee -> foot (in m's coordinates)."""
    w = b.limb
    m.beam(look.bottom, hip, knee, w * 1.25)
    m.beam(look.legs, knee, foot, w * 1.0)
    fx, fy, fz = foot
    m.box(look.shoes, fx - w * 0.55, fx + w * 0.55, fy - 0.03, fy + 0.04, fz - 0.05, fz + shoe_fwd)


def bent_arm(m, look, b, shoulder, elbow, hand):
    w = b.limb * 0.85
    sleeve = look.coat or look.top
    m.beam(sleeve, shoulder, elbow, w * 1.05)
    m.beam(sleeve if look.sleeves == "long" or look.coat else look.skin, elbow, hand, w * 0.9)
    hx, hy, hz = hand
    m.box(look.skin, hx - w * 0.45, hx + w * 0.45, hy - w * 0.5, hy + w * 0.5, hz - w * 0.5, hz + w * 0.5)


def seated_body(m, look, H, seat_y, seat_z=-0.1, lean=0.0):
    """Hips on a seat at (seat_y, seat_z): torso up from there, head above."""
    b = Body(H)
    oy = seat_y - (b.hip_y - 0.03 * H)
    # Lift the whole upper body so the seat of the trousers rests on the seat.
    m2 = Shifted(m, 0.0, 0.0, seat_z)
    torso(m2, b, look, lean, oy=oy)
    head(m2, b, look, oz=lean * 1.2, oy=oy)
    return b, oy


class Shifted:
    """Draws into a mesh with every point moved by (dx, dy, dz) (only the primitives the bodies use)."""

    def __init__(self, m, dx, dy, dz):
        self.m, self.d = m, (dx, dy, dz)

    def _p(self, p):
        return (p[0] + self.d[0], p[1] + self.d[1], p[2] + self.d[2])

    def box(self, mat, x0, x1, y0, y1, z0, z1):
        dx, dy, dz = self.d
        self.m.box(mat, x0 + dx, x1 + dx, y0 + dy, y1 + dy, z0 + dz, z1 + dz)

    def taper(self, mat, w0, w1, y0, y1, zb0, zb1, zt0, zt1, cx=0.0, cx1=None):
        dx, dy, dz = self.d
        cx1 = cx if cx1 is None else cx1
        self.m.taper(mat, w0, w1, y0 + dy, y1 + dy, zb0 + dz, zb1 + dz, zt0 + dz, zt1 + dz, cx=cx + dx, cx1=cx1 + dx)

    def frustum(self, mat, cx, cz, r0, r1, y0, y1, seg=8, rz0=None, rz1=None):
        dx, dy, dz = self.d
        self.m.frustum(mat, cx + dx, cz + dz, r0, r1, y0 + dy, y1 + dy, seg, rz0, rz1)

    def ellipsoid(self, mat, cx, cy, cz, rx, ry, rz, seg=8, rings=5):
        dx, dy, dz = self.d
        self.m.ellipsoid(mat, cx + dx, cy + dy, cz + dz, rx, ry, rz, seg, rings)

    def beam(self, mat, a, b, t):
        self.m.beam(mat, self._p(a), self._p(b), t)


# -- Things people carry ------------------------------------------------------

def ring(m, mat, x, r, t, seg=12):
    """A ring of radius r in the plane x (its axle along X), t thick."""
    pts = [(x, r * math.sin(2 * math.pi * i / seg), r * math.cos(2 * math.pi * i / seg)) for i in range(seg)]
    for i in range(seg):
        m.beam(mat, pts[i], pts[(i + 1) % seg], t)


def shopping_bag(m, b, look_colour="bag_canvas"):
    """A bag hanging from the hand of an arm node (coordinates about the shoulder)."""
    A = b.arm
    m.box(look_colour, -0.06, 0.06, -A - 0.34, -A + 0.02, -0.14, 0.14)
    m.box("leather_brown", -0.012, 0.012, -A + 0.02, -A + 0.06, -0.08, 0.08)


def briefcase(m, b):
    A = b.arm
    m.box("leather_brown", -0.05, 0.05, -A - 0.30, -A - 0.01, -0.21, 0.21)


def walking_stick(m, b):
    """A stick held in the hand, its tip on the ground a little ahead when the arm hangs."""
    A = b.arm
    m.beam("timber_dark", (0.0, -A + 0.02, 0.02), (0.0, -b.shoulder_y + 0.02 * b.H + 0.01, 0.10), 0.025)
    m.box("timber_dark", -0.015, 0.015, -A + 0.0, -A + 0.03, -0.06, 0.06)


def backpack(m, b, colour):
    H = b.H
    d = b.torso_d
    m.box(colour, -0.15, 0.15, b.shoulder_y - 0.30 * H * 0.6 - 0.12, b.shoulder_y - 0.02, -d * 0.5 - 0.17, -d * 0.5)


# =============================================================================
# Walkers
# =============================================================================

@person("walker-man-coat", "Man in a winter coat",
        "A man of 1.80 m in a long navy coat and dark trousers, walking.")
def man_coat(m):
    walker(m, Look("skin_1", "hair_brown", "cloth_grey", "cloth_charcoal", coat="cloth_navy"), 1.80)


@person("walker-woman-dress", "Woman in a summer dress",
        "A woman of 1.66 m in a short-sleeved dress and white trainers, walking.")
def woman_dress(m):
    walker(m, Look("skin_2", "hair_auburn", "cloth_teal", "cloth_teal", shoes="shoe_white", sleeves="short",
                   legs="skin_2", hair_style="long", skirt="cloth_teal"), 1.66, build=0.92)


@person("walker-man-casual", "Man in a T-shirt and jeans",
        "A man of 1.76 m in a red T-shirt and jeans, walking.")
def man_casual(m):
    walker(m, Look("skin_4", "hair_black", "cloth_red", "cloth_denim", shoes="shoe_white", sleeves="short"), 1.76)


@person("walker-woman-trousers", "Woman in a jacket and trousers",
        "A woman of 1.68 m in a mustard jacket and black trousers, hair in a bun, walking.")
def woman_trousers(m):
    walker(m, Look("skin_3", "hair_black", "cloth_mustard", "cloth_black", hair_style="bun"), 1.68, build=0.92)


@person("walker-woman-short", "Woman in a raincoat",
        "A woman of 1.55 m in a green raincoat and blue trousers, walking.")
def woman_short(m):
    walker(m, Look("skin_1", "hair_blond", "cloth_white", "cloth_denim", coat="cloth_green", hair_style="long"), 1.55, build=0.9)


@person("walker-man-tall", "Tall man in a hoodie",
        "A man of 1.90 m in a grey hoodie and olive trousers, walking.")
def man_tall(m):
    walker(m, Look("skin_5", "hair_black", "cloth_grey", "cloth_olive", shoes="shoe_white"), 1.90, build=1.05)


@person("walker-teen", "Teenager in a cap",
        "A teenager of 1.62 m in a purple hoodie, a cap and black jeans, walking.")
def teen(m):
    walker(m, Look("skin_2", "cloth_black", "cloth_purple", "cloth_black", shoes="shoe_white", hair_style="cap"), 1.62, build=0.92)


@person("walker-child", "Child",
        "A child of 1.20 m in an orange top and blue shorts, walking.")
def child(m):
    walker(m, Look("skin_1", "hair_blond", "cloth_orange", "cloth_navy", shoes="shoe_white", sleeves="short", legs="skin_1"), 1.20, build=1.05)


@person("walker-older-stick", "Older man with a walking stick",
        "An older man of 1.70 m in a camel jacket and a flat cap, a little stooped, walking with a stick.")
def older_stick(m):
    b, left, right = walker(m, Look("skin_1", "cloth_charcoal", "cloth_camel", "cloth_grey", shoes="shoe_brown",
                                    hair_style="cap"), 1.70, lean=0.06)
    walking_stick(right, b)


@person("walker-shopping-bag", "Woman with a shopping bag",
        "A woman of 1.72 m in a burgundy coat, carrying a canvas shopping bag.")
def shopping(m):
    b, left, right = walker(m, Look("skin_3", "hair_brown", "cloth_beige", "cloth_charcoal", coat="cloth_burgundy",
                                    hair_style="long"), 1.72, build=0.92)
    shopping_bag(left, b)


@person("walker-business", "Man in a suit with a briefcase",
        "A man of 1.85 m in a dark suit, carrying a briefcase.")
def business(m):
    b, left, right = walker(m, Look("skin_2", "hair_grey", "cloth_charcoal", "cloth_charcoal", hair_style="short"), 1.85)
    m.box("cloth_white", -0.03, 0.03, b.shoulder_y - 0.20, b.shoulder_y - 0.01, b.torso_d * 0.49, b.torso_d * 0.53)  # shirt front
    briefcase(right, b)


@person("walker-backpack", "Student with a backpack",
        "A young woman of 1.64 m in a sky-blue jacket and jeans, a backpack on her back.")
def student(m):
    b, left, right = walker(m, Look("skin_4", "hair_black", "cloth_sky", "cloth_denim", shoes="shoe_white",
                                    hair_style="long"), 1.64, build=0.92)
    backpack(m, b, "cloth_red")


@person("walker-pushchair", "Parent with a pushchair",
        "A man of 1.78 m pushing a pushchair: his hands on the handle, its wheels turning.")
def pushchair_parent(m):
    look = Look("skin_3", "hair_brown", "cloth_green", "cloth_beige", shoes="shoe_brown")
    b, _, _ = walker(m, look, 1.78, arms=False)
    H = b.H
    handle_y, handle_z = 1.00, 0.45
    for side in (1, -1):
        sh = (side * b.shoulder_x, b.shoulder_y - 0.02 * H, 0.0)
        bent_arm(m, look, b, sh, (side * (b.shoulder_x + 0.02), b.shoulder_y - 0.30, 0.16), (side * 0.20, handle_y, handle_z))
    # The pushchair: handle, frame, seat, hood and four small turning wheels.
    m.beam("paint_black", (-0.22, handle_y, handle_z), (0.22, handle_y, handle_z), 0.03)
    for side in (1, -1):
        m.beam("aluminium", (side * 0.22, handle_y, handle_z), (side * 0.22, 0.12, 0.62), 0.025)
        m.beam("aluminium", (side * 0.22, 0.45, 0.70), (side * 0.22, 0.12, 1.15), 0.025)
    m.box("cloth_navy", -0.20, 0.20, 0.40, 0.62, 0.66, 1.06)  # seat
    m.box("cloth_navy", -0.20, 0.20, 0.62, 0.88, 0.66, 0.74)  # back rest
    m.taper("cloth_grey", 0.42, 0.40, 0.70, 0.98, 0.66, 1.0, 0.66, 0.80)  # hood
    for z in (0.62, 1.15):
        for side in (1, -1):
            w = m.child("wheel", (side * 0.22, 0.10, z))
            w.tube("tyre", (-0.02, 0, 0), (0.02, 0, 0), 0.10, 0.10, 10)
            w.box("steel", -0.026, 0.026, -0.065, 0.065, -0.015, 0.015)


@person("walker-wheelchair", "Wheelchair user",
        "A woman in a manual wheelchair, 1.30 m tall seated; the big wheels turn as she goes.")
def wheelchair(m):
    look = Look("skin_2", "hair_brown", "cloth_pink", "cloth_navy", shoes="shoe_black", hair_style="long", legs="cloth_navy")
    seat_y, seat_z = 0.52, -0.05
    b, oy = seated_body(m, look, 1.66, seat_y, seat_z)
    # Thighs forward on the seat, shins down to the footrest.
    for side in (1, -1):
        x = side * b.hip_x
        bent_leg(m, look, b, (x, seat_y + 0.06, seat_z), (x, seat_y + 0.06, seat_z + 0.42), (x, 0.14, seat_z + 0.48))
    # Hands on the push rims.
    for side in (1, -1):
        sh = (side * b.shoulder_x, b.shoulder_y + oy - 0.03, seat_z)
        bent_arm(m, look, b, sh, (side * (b.shoulder_x + 0.05), b.shoulder_y + oy - 0.30, seat_z - 0.05), (side * 0.30, 0.42, seat_z + 0.08))
    # Chair frame, seat, back, footrest; big rear wheels and front casters turn.
    m.box("cloth_black", -0.22, 0.22, seat_y - 0.04, seat_y, seat_z - 0.22, seat_z + 0.24)
    m.box("cloth_black", -0.22, 0.22, seat_y, seat_y + 0.42, seat_z - 0.25, seat_z - 0.21)
    for side in (1, -1):
        m.beam("steel", (side * 0.23, seat_y, seat_z + 0.24), (side * 0.12, 0.12, seat_z + 0.50), 0.025)
        m.beam("steel", (side * 0.23, seat_y - 0.02, seat_z - 0.24), (side * 0.23, seat_y - 0.02, seat_z + 0.26), 0.025)
        m.beam("steel", (side * 0.23, seat_y + 0.42, seat_z - 0.24), (side * 0.23, seat_y - 0.02, seat_z - 0.24), 0.025)
        m.beam("steel", (side * 0.23, seat_y - 0.02, seat_z + 0.22), (side * 0.23, 0.10, seat_z + 0.30), 0.025)
    m.box("paint_black", -0.16, 0.16, 0.10, 0.13, seat_z + 0.44, seat_z + 0.58)  # footrest
    for side in (1, -1):
        # An open wheel: a tyre ring, a push rim just outside it, and spokes, so the person shows through.
        w = m.child("wheel", (side * 0.30, 0.30, seat_z - 0.08))
        ring(w, "tyre", 0.0, 0.285, 0.03)
        ring(w, "steel", side * 0.035, 0.26, 0.015)
        for k in range(3):
            a = math.pi * k / 3
            w.beam("steel", (0.0, -0.27 * math.sin(a), -0.27 * math.cos(a)), (0.0, 0.27 * math.sin(a), 0.27 * math.cos(a)), 0.012)
        c = m.child("wheel", (side * 0.18, 0.08, seat_z + 0.36))
        c.tube("tyre", (-0.015, 0, 0), (0.015, 0, 0), 0.08, 0.08, 10)
        c.box("steel", -0.02, 0.02, -0.05, 0.05, -0.01, 0.01)


# =============================================================================
# Cyclists, in the bicycle's coordinates
# =============================================================================

def rider(m, look, H, helmet=None, lean_deg=38.0):
    """A cyclist on core.europe-vehicles/bicycle: seated on the saddle, hands on
    the bars, legs (pedal-l, pedal-r) from the hip down to the pedals."""
    b = Body(H)
    _, sy, sz = BIKE_SADDLE
    hip = (0.0, sy + 0.02, sz)
    lean = math.radians(lean_deg)
    torso_len = b.shoulder_y - b.hip_y
    sh_y = hip[1] + torso_len * math.cos(lean)
    sh_z = hip[2] + torso_len * math.sin(lean)
    wh, ws = b.torso_w
    d = b.torso_d
    # The torso leaning towards the bars, as a beam-like box.
    m.taper(look.bottom, wh, wh, hip[1] - 0.04, hip[1] + 0.08, hip[2] - d * 0.55, hip[2] + d * 0.45, hip[2] - d * 0.5, hip[2] + d * 0.5)
    m.taper(look.top, wh * 1.02, ws, hip[1] + 0.06, sh_y, hip[2] - d * 0.5, hip[2] + d * 0.5,
            sh_z - d * 0.5 - 0.05, sh_z + d * 0.5 - 0.05)
    # Head ahead of the shoulders, looking up the road.
    rx, ry, rz = b.head_r
    neck_top = (0.0, sh_y + 0.07, sh_z + 0.05)
    m.beam(look.skin, (0.0, sh_y - 0.02, sh_z - 0.02), neck_top, b.limb * 0.9)
    hy, hz = neck_top[1] + ry * 0.75, neck_top[2] + 0.05
    m.ellipsoid(look.skin, 0.0, hy, hz, rx, ry, rz, seg=8, rings=5)
    if helmet:
        m.ellipsoid(helmet, 0.0, hy + 0.025, hz - 0.01, rx * 1.18, ry * 0.85, rz * 1.22, seg=8, rings=4)
    else:
        m.ellipsoid(look.hair, 0.0, hy + 0.012 * H, hz - 0.016 * H, rx * 1.07, ry * 0.9, rz * 0.95, seg=8, rings=5)
    # Arms to the handlebar grips.
    for side in (1, -1):
        sh = (side * b.shoulder_x, sh_y - 0.02, sh_z - 0.04)
        grip = (side * (BIKE_BARS_HALF - 0.06), BIKE_BARS_Y + 0.02, BIKE_BARS_Z)
        elbow = ((sh[0] + grip[0]) / 2 + side * 0.04, (sh[1] + grip[1]) / 2 - 0.05, (sh[2] + grip[2]) / 2)
        bent_arm(m, look, b, sh, elbow, grip)
    # Legs: thigh forward and down to the knee, shin down to the pedal; they pivot at the hip.
    cx, cy, cz = BIKE_CRANK
    for side, name in ((1, "pedal-l"), (-1, "pedal-r")):
        hx = side * b.hip_x
        node = m.child(name, (hx, hip[1], hip[2]))
        # Pedal at the front of the stroke for the left leg, the back for the right (the cranks are opposite).
        a = math.radians(-20.0 if side > 0 else 160.0)
        pedal = (0.0, cy + BIKE_CRANK_R * math.sin(a) - hip[1], cz + BIKE_CRANK_R * math.cos(a) - hip[2])
        thigh, shin = 0.245 * H, 0.235 * H
        # The knee where the thigh and shin meet, ahead of the line from hip to pedal.
        px, py, pz = pedal
        dist = math.hypot(py, pz)
        along = (thigh * thigh - shin * shin + dist * dist) / (2 * dist)
        up = math.sqrt(max(0.0, thigh * thigh - along * along))
        ux, uz = py / dist, pz / dist  # unit vector hip -> pedal (y, z)
        knee = (0.0, along * ux - up * uz, along * uz + up * ux)
        if knee[2] < 0:
            knee = (0.0, along * ux + up * uz, along * uz - up * ux)
        bent_leg(node, look, b, (0.0, 0.0, 0.0), knee, (0.0, py + 0.03, pz), shoe_fwd=0.10)


@person("rider-commuter", "Cyclist in a jacket",
        "A commuter of 1.75 m in a navy jacket and grey trousers, riding the town bicycle.", centre=False)
def rider_commuter(m):
    rider(m, Look("skin_2", "hair_brown", "cloth_navy", "cloth_grey", shoes="shoe_brown"), 1.75)


@person("rider-helmet", "Cyclist with a helmet",
        "A cyclist of 1.70 m in an orange jacket, black leggings and a white helmet.", centre=False)
def rider_helmet(m):
    rider(m, Look("skin_4", "hair_black", "cloth_orange", "cloth_black", shoes="shoe_white"), 1.70, helmet="helmet_white")


@person("rider-summer", "Cyclist in summer clothes",
        "A cyclist of 1.66 m in a white T-shirt and denim shorts, riding upright.", centre=False)
def rider_summer(m):
    rider(m, Look("skin_1", "hair_blond", "cloth_white", "cloth_denim", shoes="shoe_white", sleeves="short",
                  legs="skin_1", hair_style="long"), 1.66, lean_deg=24.0)


# =============================================================================
# Standing and sitting still
# =============================================================================

@person("waiting-standing", "Person waiting",
        "A woman of 1.70 m standing still in a red coat with a shoulder bag, as at a stop.")
def waiting(m):
    look = Look("skin_3", "hair_black", "cloth_grey", "cloth_black", coat="cloth_red", hair_style="long")
    b = stander(m, look, 1.70, build=0.92)
    for side in (1, -1):
        arm(m, b, look, side * b.shoulder_x, b.shoulder_y - 0.02 * b.H, 0.0)
    m.box("leather_brown", b.shoulder_x + 0.01, b.shoulder_x + 0.09, b.hip_y - 0.05, b.hip_y + 0.18, -0.10, 0.12)
    m.beam("leather_brown", (b.shoulder_x + 0.05, b.hip_y + 0.18, 0.0), (-b.shoulder_x * 0.6, b.shoulder_y, 0.0), 0.02)


@person("waiting-phone", "Person looking at a phone",
        "A man of 1.78 m standing still in a green jacket, looking at his phone.")
def waiting_phone(m):
    look = Look("skin_1", "hair_brown", "cloth_green", "cloth_denim", shoes="shoe_white")
    b = stander(m, look, 1.78)
    H = b.H
    arm(m, b, look, b.shoulder_x, b.shoulder_y - 0.02 * H, 0.0)
    sh = (-b.shoulder_x, b.shoulder_y - 0.02 * H, 0.0)
    hand = (-0.06, b.shoulder_y - 0.12, 0.30)
    bent_arm(m, look, b, sh, (-b.shoulder_x - 0.03, b.shoulder_y - 0.32, 0.06), hand)
    m.box("phone_black", hand[0] - 0.04, hand[0] + 0.04, hand[1] + 0.01, hand[1] + 0.03, hand[2] - 0.07, hand[2] + 0.07)


@person("waiting-older", "Older woman waiting",
        "An older woman of 1.60 m in a purple coat with a shopping trolley, standing still.")
def waiting_older(m):
    look = Look("skin_2", "hair_grey", "cloth_beige", "cloth_grey", coat="cloth_purple", shoes="shoe_brown", hair_style="bun")
    b = stander(m, look, 1.60, build=0.95)
    H = b.H
    arm(m, b, look, b.shoulder_x, b.shoulder_y - 0.02 * H, 0.0)
    sh = (-b.shoulder_x, b.shoulder_y - 0.02 * H, 0.0)
    bent_arm(m, look, b, sh, (-b.shoulder_x - 0.03, b.shoulder_y - 0.30, 0.10), (-0.24, 0.86, 0.26))
    # A two-wheeled shopping trolley at her right side.
    m.beam("aluminium", (-0.24, 0.86, 0.26), (-0.30, 0.12, 0.38), 0.025)
    m.box("cloth_navy", -0.44, -0.16, 0.14, 0.66, 0.30, 0.52)
    for x in (-0.44, -0.16):
        m.tube("tyre", (x - 0.02, 0.09, 0.40), (x + 0.02, 0.09, 0.40), 0.09, 0.09, 10)


@person("seated-bench", "Person sitting",
        "A man of 1.76 m sitting on a bench seat (0.49 m), hands on his knees.")
def seated(m):
    look = Look("skin_4", "hair_black", "cloth_mustard", "cloth_navy", shoes="shoe_white")
    seat_y, seat_z = BENCH_SEAT_Y, -0.1
    b, oy = seated_body(m, look, 1.76, seat_y, seat_z)
    for side in (1, -1):
        x = side * b.hip_x * 1.3
        bent_leg(m, look, b, (x, seat_y + 0.07, seat_z), (x, seat_y + 0.07, seat_z + 0.44), (x, 0.03, seat_z + 0.52))
        sh = (side * b.shoulder_x, b.shoulder_y + oy - 0.03, seat_z)
        bent_arm(m, look, b, sh, (side * (b.shoulder_x + 0.02), b.shoulder_y + oy - 0.30, seat_z + 0.06), (x, seat_y + 0.14, seat_z + 0.38))


@person("seated-reading", "Person reading on a bench",
        "A woman of 1.64 m sitting on a bench seat (0.49 m), reading a book.")
def seated_reading(m):
    look = Look("skin_1", "hair_auburn", "cloth_sky", "cloth_beige", shoes="shoe_brown", hair_style="bun")
    seat_y, seat_z = BENCH_SEAT_Y, -0.1
    b, oy = seated_body(m, look, 1.64, seat_y, seat_z, lean=0.03)
    for side in (1, -1):
        x = side * b.hip_x * 1.1
        bent_leg(m, look, b, (x, seat_y + 0.07, seat_z), (x, seat_y + 0.07, seat_z + 0.40), (x, 0.03, seat_z + 0.46))
        sh = (side * b.shoulder_x, b.shoulder_y + oy - 0.03, seat_z + 0.03)
        bent_arm(m, look, b, sh, (side * (b.shoulder_x + 0.02), b.shoulder_y + oy - 0.30, seat_z + 0.10), (side * 0.10, seat_y + 0.30, seat_z + 0.36))
    m.box("cloth_burgundy", -0.12, 0.12, seat_y + 0.28, seat_y + 0.31, seat_z + 0.30, seat_z + 0.46)  # the open book


# =============================================================================
# Writing the package
# =============================================================================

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
category = "props"
"""


def centre_on_feet(m):
    """Moves the figure across the ground so its footprint's middle is on the origin (children too)."""
    lo, hi = m.bounds()
    dx, dz = round((lo[0] + hi[0]) / 2, 4), round((lo[2] + hi[2]) / 2, 4)
    for pos, _, _ in m.parts.values():
        pos[:] = [(round(x - dx, 4), y, round(z - dz, 4)) for x, y, z in pos]
    m.children[:] = [(n, (o[0] - dx, o[1], o[2] - dz), c) for n, o, c in m.children]


def build_all():
    built = []
    for a in PACK["assets"]:
        m = Mesh()
        a["build"](m)
        if a["centre"]:
            centre_on_feet(m)
        built.append((a, m))
    return built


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
    for a, m in build_all():
        lo, hi = m.bounds()
        if lo[1] < -0.01:
            sys.exit(f"{a['id']}: reaches {lo[1]:.2f} m below the ground")
        folder = os.path.join(assets_dir, a["id"])
        os.makedirs(folder, exist_ok=True)
        write_glb(m, os.path.join(folder, "model.glb"), a["id"])
        with open(os.path.join(folder, "asset.toml"), "w", encoding="utf-8", newline="\n") as f:
            f.write(asset_toml(a, lo, hi, SCRIPT))
        if listing:
            moving = ", ".join(sorted({n for n, _, _ in m.children}))
            print(f"{a['id']:24} {hi[0]-lo[0]:5.2f} x {hi[2]-lo[2]:5.2f} x {hi[1]-max(0, lo[1]):5.2f} m  {m.triangles():5d} tris  {moving}")
    write_metas(out)
    print(f"{len(PACK['assets'])} people written to {os.path.relpath(out, REPO)}")


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--root", default=os.path.join(REPO, "Assets", "StreamingAssets", "Packages"),
                    help="folder the package folder is written into")
    ap.add_argument("--list", action="store_true", help="print each person's size, triangles and moving parts")
    args = ap.parse_args()
    write_pack(os.path.join(args.root, PACK_ID), args.list)


if __name__ == "__main__":
    main()
