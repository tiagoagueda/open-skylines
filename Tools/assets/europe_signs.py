#!/usr/bin/env python3
"""Generates the base game's pack of European road signs.

    python3 Tools/assets/europe_signs.py [--list]

core.europe-signs: vertical traffic signs as most of Europe uses them, after
the 1968 Vienna Convention on Road Signs and Signals: warning triangles,
priority signs, prohibitions in red rings, blue mandatory discs and blue
information squares, each on its own galvanised post. Sizes are the usual
ones for town streets: 600 mm discs, octagons, squares and diamonds, 900 mm
triangles, the bottom edge 2.2 m above the pavement.

The faces are built from flat coloured plates stacked a few millimetres
apart (border, fill, symbol), so they read at any distance without
textures; digits and letters are drawn from straight strokes. The back is
bare aluminium. Every sign faces +Z, the way the drivers it speaks to come.

Writes Assets/StreamingAssets/Packages/core.europe-signs/ the same way as
the other generators: true 1:1 metric scale, sizes measured from the model,
the same bytes on every run. The sign designs are public regulatory symbols;
these models are original work, MIT like the rest of the repository.
"""

import argparse
import math
import os
import shutil
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from lowpoly import Mesh, write_glb  # noqa: E402
from europe_starter import REPO, write_metas  # noqa: E402
from europe_city import asset_toml  # noqa: E402

PACK_ID = "core.europe-signs"
PACK = dict(
    name="European road signs",
    description="Vertical traffic signs after the Vienna Convention: warnings, priority, prohibitions, mandatory directions and information, each on its own post, at true size.",
    comment="Vertical traffic signs after the Vienna Convention, each on its own post.",
    assets=[])
VERSION = "1.2.0"
SCRIPT = "Tools/assets/europe_signs.py"

# Dimensions, metres.
CLEARANCE = 2.2      # pavement to the sign's lowest edge
DISC = 0.6           # discs, octagons, squares
TRIANGLE = 0.9       # side of a warning or give-way triangle
POST_R = 0.03        # 60 mm galvanised tube
POST_Z = -0.05       # the post stands behind the plate
PLATE = 0.02         # aluminium plate
LAYER = 0.004        # each coloured layer stands this far in front of the one below


def sign(id, name, description):
    """Registers a sign builder: fn(m) draws the face; the post and back come with it."""
    def wrap(fn):
        PACK["assets"].append(dict(
            id=id, name=name, description=description, type="prop", zones=[], storeys=1,
            households=0, jobs=0, visitors=0, basement_levels=0, depth_m=0.8,
            footing=(0.3, 0.3), centred=True, icon="signpost", build=fn))
        return fn
    return wrap


# ---------------------------------------------------------------- 2D shapes
# Points are (x, y) on the sign's face: x to the right, y up, from its centre.

def ngon(r, n, start=90.0):
    return [(r * math.cos(math.radians(start + 360.0 * i / n)), r * math.sin(math.radians(start + 360.0 * i / n))) for i in range(n)]


def circle(r):
    return ngon(r, 32)


def rect(x0, y0, x1, y1):
    return [(x0, y0), (x1, y0), (x1, y1), (x0, y1)]


def bar(x0, y0, x1, y1, w):
    """A stroke from (x0, y0) to (x1, y1), w wide."""
    dx, dy = x1 - x0, y1 - y0
    length = math.hypot(dx, dy) or 1.0
    nx, ny = -dy / length * w / 2, dx / length * w / 2
    return [(x0 + nx, y0 + ny), (x1 + nx, y1 + ny), (x1 - nx, y1 - ny), (x0 - nx, y0 - ny)]


def triangle(side, up=True):
    """An equilateral triangle centred on its centroid, point up (or down)."""
    h = side * math.sqrt(3) / 2
    s = 1 if up else -1
    return [(0.0, s * 2 * h / 3), (-side / 2, -s * h / 3), (side / 2, -s * h / 3)]


def octagon(across_flats):
    r = across_flats / 2 / math.cos(math.radians(22.5))
    return ngon(r, 8, start=22.5)


def rotate(points, degrees):
    c, s = math.cos(math.radians(degrees)), math.sin(math.radians(degrees))
    return [(x * c - y * s, x * s + y * c) for x, y in points]


def shift(points, dx, dy):
    return [(x + dx, y + dy) for x, y in points]


# ---------------------------------------------------------------- the face

class Face:
    """Draws on a sign whose centre is cy above the ground."""

    def __init__(self, m, cy):
        self.m, self.cy = m, cy

    def plate(self, mat, points, layer):
        """A flat convex piece whose front stands layer × LAYER in front of the plate."""
        z1 = LAYER * layer
        n = len(points)
        p = [(x, self.cy + y, 0.0) for x, y in points] + [(x, self.cy + y, z1) for x, y in points]
        faces = [tuple(range(n)), tuple(range(n, 2 * n))] + [(i, (i + 1) % n, n + (i + 1) % n, n + i) for i in range(n)]
        self.m.solid(mat, p, faces)

    def back(self, points):
        n = len(points)
        p = [(x, self.cy + y, -PLATE) for x, y in points] + [(x, self.cy + y, 0.0) for x, y in points]
        faces = [tuple(range(n)), tuple(range(n, 2 * n))] + [(i, (i + 1) % n, n + (i + 1) % n, n + i) for i in range(n)]
        self.m.solid("sign_back", p, faces)

    def ring(self, mat, r_out, r_in, layer, a0=0.0, a1=360.0, seg=32, cx=0.0, cy=0.0):
        """A ring (or an arc of one) from convex pieces."""
        steps = max(1, int(seg * (a1 - a0) / 360.0))
        for i in range(steps):
            t0 = math.radians(a0 + (a1 - a0) * i / steps)
            t1 = math.radians(a0 + (a1 - a0) * (i + 1) / steps)
            self.plate(mat, [
                (cx + r_out * math.cos(t0), cy + r_out * math.sin(t0)),
                (cx + r_out * math.cos(t1), cy + r_out * math.sin(t1)),
                (cx + r_in * math.cos(t1), cy + r_in * math.sin(t1)),
                (cx + r_in * math.cos(t0), cy + r_in * math.sin(t0))], layer)

    def arrow(self, mat, x0, y0, x1, y1, w, head, layer):
        """An arrow from (x0, y0) pointing to (x1, y1): a shaft and a head head-long."""
        dx, dy = x1 - x0, y1 - y0
        length = math.hypot(dx, dy)
        ux, uy = dx / length, dy / length
        bx, by = x1 - ux * head, y1 - uy * head
        self.plate(mat, bar(x0, y0, bx + ux * 0.005, by + uy * 0.005, w), layer)
        hw = head * 0.75
        self.plate(mat, [(x1, y1), (bx - uy * hw, by + ux * hw), (bx + uy * hw, by - ux * hw)], layer)

    def text(self, mat, chars, height, layer, x=0.0, y=0.0, stroke=None, gap=0.3):
        """Digits and the letters S, T, O, P from straight strokes, centred on (x, y)."""
        w = height * 0.52
        t = stroke or height * 0.16
        step = w * (1 + gap)
        x0 = x - step * (len(chars) - 1) / 2
        for i, ch in enumerate(chars):
            glyph(self, mat, ch, x0 + i * step, y, w, height, t, layer)


class MirroredFace(Face):
    """A face drawn mirrored left to right: the same sign for traffic on the
    other side of the road (a roundabout's arrows chasing clockwise)."""

    def plate(self, mat, points, layer):
        super().plate(mat, [(-x, y) for x, y in points], layer)


def mirrored(f):
    return MirroredFace(f.m, f.cy)


def traffic_side(side):
    """Marks the sign just registered as the one for traffic on that side
    (asset.toml traffic_side), where the other side has its own version."""
    PACK["assets"][-1]["traffic_side"] = side


SEGMENTS = {
    "0": "abcdef", "1": "bc", "2": "abged", "3": "abgcd", "4": "fgbc", "5": "afgcd", "6": "afgedc",
    "7": "abc", "8": "abcdefg", "9": "abcdfg", "S": "afgcd", "O": "abcdef", "P": "abfge",
    "E": "afged", "L": "fed", " ": "",
}


def glyph(face, mat, ch, x, y, w, h, t, layer):
    top, bottom, mid = y + h / 2, y - h / 2, y
    l, r = x - w / 2, x + w / 2
    if ch == "T":
        face.plate(mat, rect(l, top - t, r, top), layer)
        face.plate(mat, rect(x - t / 2, bottom, x + t / 2, top - t), layer)
        return
    if ch == "1":
        face.plate(mat, rect(x - t / 2 + w * 0.12, bottom, x + t / 2 + w * 0.12, top), layer)
        face.plate(mat, bar(x - w * 0.25, top - h * 0.22, x + w * 0.12, top - t * 0.3, t * 0.9), layer)
        return
    if ch == "I":
        face.plate(mat, rect(x - t / 2, bottom, x + t / 2, top), layer)
        return
    if ch == "N":
        face.plate(mat, rect(l, bottom, l + t, top), layer)
        face.plate(mat, rect(r - t, bottom, r, top), layer)
        face.plate(mat, bar(l + t / 2, top - t * 0.4, r - t / 2, bottom + t * 0.4, t * 0.9), layer)
        return
    if ch == "M":
        face.plate(mat, rect(l, bottom, l + t, top), layer)
        face.plate(mat, rect(r - t, bottom, r, top), layer)
        face.plate(mat, bar(l + t / 2, top - t * 0.4, x, mid - h * 0.1, t * 0.9), layer)
        face.plate(mat, bar(r - t / 2, top - t * 0.4, x, mid - h * 0.1, t * 0.9), layer)
        return
    if ch == "Z":
        face.plate(mat, rect(l, top - t, r, top), layer)
        face.plate(mat, rect(l, bottom, r, bottom + t), layer)
        face.plate(mat, bar(r - t * 0.4, top - t * 0.6, l + t * 0.4, bottom + t * 0.6, t * 0.9), layer)
        return
    if ch == "D":
        c = t * 1.6
        face.plate(mat, rect(l, bottom, l + t, top), layer)
        face.plate(mat, rect(l, top - t, r - c, top), layer)
        face.plate(mat, rect(l, bottom, r - c, bottom + t), layer)
        face.plate(mat, rect(r - t, bottom + c, r, top - c), layer)
        face.plate(mat, bar(r - c - t * 0.2, top - t / 2, r - t / 2, top - c, t), layer)
        face.plate(mat, bar(r - c - t * 0.2, bottom + t / 2, r - t / 2, bottom + c, t), layer)
        return
    pieces = {
        "a": rect(l, top - t, r, top), "d": rect(l, bottom, r, bottom + t), "g": rect(l, mid - t / 2, r, mid + t / 2),
        "f": rect(l, mid, l + t, top), "e": rect(l, bottom, l + t, mid),
        "b": rect(r - t, mid, r, top), "c": rect(r - t, bottom, r, mid),
    }
    for s in SEGMENTS[ch]:
        face.plate(mat, pieces[s], layer)


# ---------------------------------------------------------------- the sign on its post

def mount(m, top):
    """The post, from the ground to just under the sign's top, and its clamps."""
    m.frustum("steel", 0.0, POST_Z, POST_R, POST_R, 0.0, top - 0.03, seg=10)
    m.frustum("sign_back", 0.0, POST_Z, POST_R * 1.15, POST_R * 0.6, top - 0.03, top, seg=10)


def clamps(m, y0, y1):
    for y in (y0, y1):
        m.box("steel", -0.04, 0.04, y - 0.02, y + 0.02, POST_Z, -PLATE)


def disc_sign(m):
    cy = CLEARANCE + DISC / 2
    mount(m, CLEARANCE + DISC)
    clamps(m, cy - DISC * 0.3, cy + DISC * 0.3)
    f = Face(m, cy)
    f.back(circle(DISC / 2))
    return f


def triangle_sign(m, up=True):
    h = TRIANGLE * math.sqrt(3) / 2
    cy = CLEARANCE + (h / 3 if up else 2 * h / 3)
    mount(m, CLEARANCE + h)
    clamps(m, CLEARANCE + h * 0.2, CLEARANCE + h * 0.75)
    f = Face(m, cy)
    f.back(triangle(TRIANGLE, up))
    return f


def square_sign(m):
    cy = CLEARANCE + DISC / 2
    mount(m, CLEARANCE + DISC)
    clamps(m, cy - DISC * 0.3, cy + DISC * 0.3)
    f = Face(m, cy)
    f.back(rect(-DISC / 2, -DISC / 2, DISC / 2, DISC / 2))
    return f


# ---------------------------------------------------------------- shared faces

R = DISC / 2


def prohibition(m, fill="sign_white"):
    """A red ring on a white (or blue) disc: the face of every prohibition."""
    f = disc_sign(m)
    f.plate("sign_red", circle(R), 1)
    f.plate(fill, circle(R * 0.80), 2)
    return f


def warning(m):
    """A red-bordered white triangle, point up."""
    f = triangle_sign(m)
    f.plate("sign_red", triangle(TRIANGLE), 1)
    f.plate("sign_white", triangle(TRIANGLE - 0.2), 2)
    return f


def mandatory(m):
    f = disc_sign(m)
    f.plate("sign_blue", circle(R), 1)
    return f


def information(m):
    f = square_sign(m)
    f.plate("sign_blue", rect(-R, -R, R, R), 1)
    return f


def walker(f, mat, layer, x=0.0, y=0.0, s=1.0):
    """A person walking, facing left, about 0.3 m tall at s = 1."""
    def p(px, py):
        return x + px * s, y + py * s
    f.plate(mat, shift(ngon(0.035 * s, 12), *p(0.0, 0.125)), layer)
    f.plate(mat, bar(*p(0.0, 0.08), *p(-0.012, -0.02), 0.05 * s), layer)
    f.plate(mat, bar(*p(-0.012, -0.02), *p(-0.065, -0.14), 0.038 * s), layer)
    f.plate(mat, bar(*p(-0.012, -0.02), *p(0.05, -0.14), 0.038 * s), layer)
    f.plate(mat, bar(*p(0.0, 0.065), *p(-0.07, 0.0), 0.03 * s), layer)
    f.plate(mat, bar(*p(0.0, 0.065), *p(0.06, 0.005), 0.03 * s), layer)


def bent_arrow(f, mat, layer, right=True):
    """Straight up, then turning: a turn-right (or left) arrow."""
    s = 1 if right else -1
    w = 0.06
    f.plate(mat, rect(-s * 0.06 - w / 2, -0.17, -s * 0.06 + w / 2, 0.04), layer)
    f.arrow(mat, -s * 0.06 - s * w / 2, 0.04 - w / 2 + w / 2, s * 0.17, 0.04, w, 0.1, layer)


# ---------------------------------------------------------------- warnings

@sign("warning-danger", "Other danger", "A warning triangle with an exclamation mark: a danger no other sign names.")
def warning_danger(m):
    f = warning(m)
    f.plate("sign_black", [(-0.028, -0.02), (0.028, -0.02), (0.036, 0.16), (-0.036, 0.16)], 3)
    f.plate("sign_black", shift(ngon(0.032, 12), 0.0, -0.09), 3)


@sign("warning-traffic-signals", "Traffic signals ahead", "A warning triangle with red, amber and green lights: a signalled junction ahead.")
def warning_signals(m):
    f = warning(m)
    f.plate("sign_black", rect(-0.07, -0.16, 0.07, 0.17), 3)
    for y, mat in ((0.11, "sign_red"), (0.005, "sign_yellow"), (-0.1, "sign_green")):
        f.plate(mat, shift(ngon(0.04, 16), 0.0, y), 4)


@sign("warning-pedestrian-crossing", "Pedestrian crossing ahead", "A warning triangle with a person walking: a zebra crossing ahead.")
def warning_crossing(m):
    f = warning(m)
    walker(f, "sign_black", 3, 0.0, -0.01, 0.95)


def roundabout_arrows_ahead(f):
    for start in (100.0, 220.0, 340.0):
        f.ring("sign_black", 0.13, 0.095, 3, a0=start, a1=start + 85.0, seg=36, cy=-0.02)
        end = math.radians(start + 85.0)
        cx, cy = 0.1125 * math.cos(end), -0.02 + 0.1125 * math.sin(end)
        tx, ty = -math.sin(end), math.cos(end)   # anticlockwise, as in a keep-right country
        nx, ny = math.cos(end), math.sin(end)
        f.plate("sign_black", [(cx + tx * 0.07, cy + ty * 0.07), (cx + nx * 0.045, cy + ny * 0.045), (cx - nx * 0.045, cy - ny * 0.045)], 3)


@sign("warning-roundabout", "Roundabout ahead", "A warning triangle with three arrows chasing round a circle.")
def warning_roundabout(m):
    roundabout_arrows_ahead(warning(m))


traffic_side("right")


@sign("warning-roundabout-lh", "Roundabout ahead (left-hand traffic)", "A warning triangle with three arrows chasing clockwise round a circle, where traffic drives on the left.")
def warning_roundabout_lh(m):
    roundabout_arrows_ahead(mirrored(warning(m)))


traffic_side("left")


@sign("warning-bend-right", "Bend to the right", "A warning triangle with an arrow bending right: a dangerous bend ahead.")
def warning_bend(m):
    f = warning(m)
    f.plate("sign_black", rect(-0.07, -0.17, -0.02, -0.02), 3)
    f.ring("sign_black", 0.115, 0.065, 3, a0=90.0, a1=180.0, seg=24, cx=0.045, cy=-0.02)
    f.arrow("sign_black", 0.04, 0.07, 0.15, 0.07, 0.05, 0.08, 3)


# ---------------------------------------------------------------- priority

@sign("give-way", "Give way", "A white triangle, point down, with a red border: give way to traffic on the road ahead.")
def give_way(m):
    f = triangle_sign(m, up=False)
    f.plate("sign_red", triangle(TRIANGLE, up=False), 1)
    f.plate("sign_white", triangle(TRIANGLE - 0.24, up=False), 2)


@sign("stop", "Stop", "The red octagon with STOP in white: stop at the line, then give way.")
def stop(m):
    cy = CLEARANCE + DISC / 2
    mount(m, CLEARANCE + DISC)
    clamps(m, cy - DISC * 0.3, cy + DISC * 0.3)
    f = Face(m, cy)
    f.back(octagon(DISC))
    f.plate("sign_white", octagon(DISC), 1)
    f.plate("sign_red", octagon(DISC - 0.03), 2)
    f.text("sign_white", "STOP", 0.15, 3, stroke=0.028, gap=0.32)


@sign("priority-road", "Priority road", "A yellow diamond bordered in white: traffic on this road has priority at the junctions ahead.")
def priority_road(m):
    side = DISC / math.sqrt(2)
    cy = CLEARANCE + DISC / 2
    mount(m, CLEARANCE + DISC)
    clamps(m, cy - DISC * 0.25, cy + DISC * 0.25)
    f = Face(m, cy)
    f.back(rotate(rect(-side / 2, -side / 2, side / 2, side / 2), 45))
    f.plate("sign_white", rotate(rect(-side / 2, -side / 2, side / 2, side / 2), 45), 1)
    inner = side / 2 - 0.06
    f.plate("sign_yellow", rotate(rect(-inner, -inner, inner, inner), 45), 2)


@sign("end-of-priority-road", "End of priority road", "The priority diamond struck through in black: priority ends here.")
def end_of_priority(m):
    side = DISC / math.sqrt(2)
    cy = CLEARANCE + DISC / 2
    mount(m, CLEARANCE + DISC)
    clamps(m, cy - DISC * 0.25, cy + DISC * 0.25)
    f = Face(m, cy)
    f.back(rotate(rect(-side / 2, -side / 2, side / 2, side / 2), 45))
    f.plate("sign_white", rotate(rect(-side / 2, -side / 2, side / 2, side / 2), 45), 1)
    inner = side / 2 - 0.06
    f.plate("sign_yellow", rotate(rect(-inner, -inner, inner, inner), 45), 2)
    # Strokes from the lower left to the upper right, drawn in the diamond's own square.
    for x in (-0.09, -0.03, 0.03, 0.09):
        f.plate("sign_black", rotate(rect(x - 0.012, -inner, x + 0.012, inner), 45), 3)


# ---------------------------------------------------------------- prohibitions

def speed_limit(limit):
    @sign(f"speed-limit-{limit}", f"Speed limit {limit} km/h", f"The red ring with {limit}: no faster than {limit} km/h from here.")
    def build(m):
        f = prohibition(m)
        digits = str(limit)
        f.text("sign_black", digits, 0.24 if len(digits) < 3 else 0.2, 3, stroke=0.04 if len(digits) < 3 else 0.034,
               gap=0.32 if len(digits) < 3 else 0.22)
    return build


# The kilometres-an-hour limits, 10 to 130; the red ring sign of the Vienna Convention.
KMH_LIMITS = (10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120, 130)
for _limit in KMH_LIMITS:
    speed_limit(_limit)


def rect_sign(m, w, h):
    """A rectangular plate on a post, w wide and h tall, its lower edge CLEARANCE up."""
    cy = CLEARANCE + h / 2
    mount(m, CLEARANCE + h)
    clamps(m, cy - h * 0.3, cy + h * 0.3)
    f = Face(m, cy)
    f.back(rect(-w / 2, -h / 2, w / 2, h / 2))
    return f


# The miles-an-hour limits, 5 to 80: the white rectangle of the United States
# (MUTCD R2-1), SPEED LIMIT over the number, in black on white with a black border.
MPH_LIMITS = tuple(range(5, 85, 5))


def speed_limit_mph(limit):
    @sign(f"speed-limit-mph-{limit}", f"Speed limit {limit} mph",
          f"A white rectangle reading SPEED LIMIT {limit}: no faster than {limit} miles an hour from here, as signed in the United States.")
    def build(m):
        w, h = 0.61, 0.76
        f = rect_sign(m, w, h)
        f.plate("sign_black", rect(-w / 2, -h / 2, w / 2, h / 2), 1)
        f.plate("sign_white", rect(-w / 2 + 0.025, -h / 2 + 0.025, w / 2 - 0.025, h / 2 - 0.025), 2)
        f.text("sign_black", "SPEED", 0.095, 3, y=0.27, stroke=0.02, gap=0.3)
        f.text("sign_black", "LIMIT", 0.095, 3, y=0.14, stroke=0.02, gap=0.3)
        digits = str(limit)
        f.text("sign_black", digits, 0.26 if len(digits) > 1 else 0.28, 3, y=-0.12, stroke=0.05, gap=0.3)
    return build


for _limit in MPH_LIMITS:
    speed_limit_mph(_limit)


# Zone entry plates: a speed limit that holds for every street of an area, from
# here to its end sign (Germany's Tempo 30-Zone, the Netherlands' 30 km/h zone).
ZONE_LIMITS = (20, 30, 40, 50)


def speed_zone(limit):
    @sign(f"zone-{limit}", f"Zone {limit} km/h", f"A white plate with the red ring {limit} over ZONE: {limit} km/h in every street of the area you enter.")
    def build(m):
        w, h = 0.6, 0.8
        f = rect_sign(m, w, h)
        f.plate("sign_black", rect(-w / 2, -h / 2, w / 2, h / 2), 1)
        f.plate("sign_white", rect(-w / 2 + 0.02, -h / 2 + 0.02, w / 2 - 0.02, h / 2 - 0.02), 2)
        f.plate("sign_red", shift(circle(0.25), 0.0, 0.1), 3)
        f.plate("sign_white", shift(circle(0.2), 0.0, 0.1), 4)
        f.text("sign_black", str(limit), 0.22, 5, y=0.1, stroke=0.04, gap=0.32)
        f.text("sign_black", "ZONE", 0.12, 3, y=-0.28, stroke=0.026, gap=0.3)
    return build


for _limit in ZONE_LIMITS:
    speed_zone(_limit)


@sign("no-entry", "No entry", "The red disc with a white bar: no vehicles may enter, usually the far end of a one-way street.")
def no_entry(m):
    f = disc_sign(m)
    f.plate("sign_red", circle(R), 1)
    f.plate("sign_white", rect(-0.22, -0.05, 0.22, 0.05), 2)


@sign("road-closed", "Closed to all vehicles", "An empty red ring: no vehicles in either direction.")
def road_closed(m):
    prohibition(m)


@sign("no-parking", "No parking", "A blue disc in a red ring, struck once: stopping is allowed, parking is not.")
def no_parking(m):
    f = prohibition(m, fill="sign_blue")
    f.plate("sign_red", bar(-0.17, 0.17, 0.17, -0.17, 0.06), 3)


@sign("no-stopping", "No stopping", "A blue disc in a red ring, crossed: no stopping or parking.")
def no_stopping(m):
    f = prohibition(m, fill="sign_blue")
    f.plate("sign_red", bar(-0.17, 0.17, 0.17, -0.17, 0.06), 3)
    f.plate("sign_red", bar(-0.17, -0.17, 0.17, 0.17, 0.06), 3)


@sign("no-left-turn", "No left turn", "A left-turn arrow struck through in a red ring.")
def no_left_turn(m):
    f = prohibition(m)
    bent_arrow(f, "sign_black", 3, right=False)
    f.plate("sign_red", bar(-0.17, 0.17, 0.17, -0.17, 0.05), 4)


@sign("no-right-turn", "No right turn", "A right-turn arrow struck through in a red ring.")
def no_right_turn(m):
    f = prohibition(m)
    bent_arrow(f, "sign_black", 3, right=True)
    f.plate("sign_red", bar(-0.17, -0.17, 0.17, 0.17, 0.05), 4)


# ---------------------------------------------------------------- mandatory

@sign("ahead-only", "Ahead only", "A white arrow up on a blue disc: straight on only.")
def ahead_only(m):
    f = mandatory(m)
    f.arrow("sign_white", 0.0, -0.2, 0.0, 0.2, 0.07, 0.13, 2)


@sign("turn-right-ahead", "Turn right", "A white arrow turning right on a blue disc: turn right only.")
def turn_right(m):
    f = mandatory(m)
    bent_arrow(f, "sign_white", 2, right=True)


@sign("turn-left-ahead", "Turn left", "A white arrow turning left on a blue disc: turn left only.")
def turn_left(m):
    f = mandatory(m)
    bent_arrow(f, "sign_white", 2, right=False)


def keep_arrow(f):
    f.arrow("sign_white", -0.14, 0.14, 0.15, -0.15, 0.07, 0.13, 2)


@sign("keep-right", "Keep right", "A white arrow pointing down to the right on a blue disc: pass on the right of an island.")
def keep_right(m):
    keep_arrow(mandatory(m))


@sign("keep-left", "Keep left", "A white arrow pointing down to the left on a blue disc: pass on the left of an island, the usual island sign where traffic drives on the left.")
def keep_left(m):
    keep_arrow(mirrored(mandatory(m)))


def roundabout_arrows(f):
    for start in (100.0, 220.0, 340.0):
        f.ring("sign_white", 0.19, 0.14, 2, a0=start, a1=start + 85.0, seg=36)
        end = math.radians(start + 85.0)
        cx, cy = 0.165 * math.cos(end), 0.165 * math.sin(end)
        tx, ty = -math.sin(end), math.cos(end)
        nx, ny = math.cos(end), math.sin(end)
        f.plate("sign_white", [(cx + tx * 0.09, cy + ty * 0.09), (cx + nx * 0.06, cy + ny * 0.06), (cx - nx * 0.06, cy - ny * 0.06)], 2)


@sign("roundabout", "Roundabout", "Three white arrows chasing round on a blue disc: a roundabout, go round anticlockwise.")
def roundabout(m):
    roundabout_arrows(mandatory(m))


traffic_side("right")


@sign("roundabout-lh", "Roundabout (left-hand traffic)", "Three white arrows chasing clockwise on a blue disc: a roundabout where traffic drives on the left, go round clockwise.")
def roundabout_lh(m):
    roundabout_arrows(mirrored(mandatory(m)))


traffic_side("left")


@sign("footpath", "Footpath", "A white person walking on a blue disc: for people on foot only.")
def footpath(m):
    f = mandatory(m)
    walker(f, "sign_white", 2, 0.0, 0.0, 1.3)


@sign("cycle-path", "Cycle path", "A white bicycle on a blue disc: for bicycles only.")
def cycle_path(m):
    f = mandatory(m)
    for x in (-0.12, 0.12):
        f.ring("sign_white", 0.085, 0.06, 2, seg=24, cx=x, cy=-0.06)
    w = 0.026
    for a, b in (((-0.12, -0.06), (-0.03, 0.06)), ((-0.03, 0.06), (0.09, 0.06)), ((0.09, 0.06), (0.12, -0.06)),
                 ((-0.03, 0.06), (0.0, -0.06)), ((0.0, -0.06), (-0.12, -0.06)), ((0.0, -0.06), (0.09, 0.06)),
                 ((0.09, 0.06), (0.07, 0.13)), ((0.04, 0.13), (0.11, 0.13)), ((-0.06, 0.1), (0.0, 0.1))):
        f.plate("sign_white", bar(a[0], a[1], b[0], b[1], w), 2)


# ---------------------------------------------------------------- information

@sign("pedestrian-crossing", "Pedestrian crossing", "A blue square with a white triangle and a person on the stripes: the crossing is here.")
def pedestrian_crossing(m):
    f = information(m)
    f.plate("sign_white", shift(triangle(0.5), 0.0, -0.02), 2)
    for x in (-0.12, -0.04, 0.04, 0.12):
        f.plate("sign_black", rect(x - 0.025, -0.15, x + 0.025, -0.12), 3)
    walker(f, "sign_black", 3, 0.0, 0.01, 0.75)


@sign("one-way", "One-way street", "A white arrow on a blue square: traffic goes one way only, the way it points.")
def one_way(m):
    f = information(m)
    f.arrow("sign_white", 0.0, -0.22, 0.0, 0.22, 0.09, 0.15, 2)


@sign("parking", "Parking", "A white P on a blue square: a car park or parking place.")
def parking(m):
    f = information(m)
    f.text("sign_white", "P", 0.36, 2, stroke=0.07)


@sign("dead-end", "No through road", "A white post with a red bar across its top on a blue square: a dead end ahead.")
def dead_end(m):
    f = information(m)
    f.plate("sign_white", rect(-0.05, -0.24, 0.05, 0.12), 2)
    f.plate("sign_red", rect(-0.16, 0.12, 0.16, 0.22), 2)


# ---------------------------------------------------------------- turning on red (#563)

def small_plate_sign(m, w, h):
    """A small plate on its own post at the signal's height, as the green arrow hangs beside the red light."""
    bottom = CLEARANCE + 0.4          # level with the signal head's red lamp
    cy = bottom + h / 2
    mount(m, bottom + h)
    clamps(m, cy - h * 0.3, cy + h * 0.3)
    f = Face(m, cy)
    f.back(rect(-w / 2, -h / 2, w / 2, h / 2))
    return f


def green_arrow(f):
    f.plate("sign_black", rect(-0.17, -0.12, 0.17, 0.12), 1)
    f.arrow("sign_green", -0.12, 0.0, 0.13, 0.0, 0.05, 0.09, 2)


@sign("turn-on-red", "Turn on red allowed", "A green arrow on a black plate beside the signals: turning to the near side on red is allowed after stopping, giving way to everyone.")
def turn_on_red(m):
    green_arrow(small_plate_sign(m, 0.36, 0.26))


traffic_side("right")


@sign("turn-on-red-lh", "Turn on red allowed (left-hand traffic)", "A green arrow pointing left on a black plate beside the signals, where traffic drives on the left: turning left on red is allowed after stopping.")
def turn_on_red_lh(m):
    green_arrow(mirrored(small_plate_sign(m, 0.36, 0.26)))


traffic_side("left")


@sign("no-turn-on-red", "No turn on red", "A red light over a turning arrow, struck through in a red ring: no turning on red here, whatever the general rule.")
def no_turn_on_red(m):
    f = prohibition(m)
    f.plate("sign_red", shift(circle(0.055), 0.0, 0.13), 3)
    bent_arrow(f, "sign_black", 3, right=True)
    f.plate("sign_red", bar(-0.17, -0.17, 0.17, 0.17, 0.05), 4)


# ---------------------------------------------------------------- modal filters (#168, #564)

@sign("bus-gate", "Bus gate", "A white bus on a blue disc: buses only beyond this point, the sign of a bus gate in a low-traffic neighbourhood.")
def bus_gate(m):
    f = mandatory(m)
    f.plate("sign_white", rect(-0.2, -0.09, 0.2, 0.1), 2)
    for x in (-0.15, -0.07, 0.01, 0.09):
        f.plate("sign_blue", rect(x, 0.01, x + 0.06, 0.07), 3)
    for x in (-0.12, 0.12):
        f.plate("sign_white", shift(circle(0.04), x, -0.12), 2)


# ---------------------------------------------------------------- writing

def manifest():
    return f"""# {PACK['comment']}
# Generated by {SCRIPT}; see docs/ASSETS.md.
id = "{PACK_ID}"
name = "{PACK['name']}"
description = "{PACK['description']}"
author = "OpenSquare"
version = "{VERSION}"
game = ">=0.1"
kind = ["assets"]
category = "props"
"""


def with_side(text, a):
    """Adds traffic_side, a top-level key before the first table, to a sign that has a version for each side of the road."""
    if not a.get("traffic_side"):
        return text
    head, sep, tail = text.partition("\n[")
    return head + 'traffic_side = "' + a["traffic_side"] + '"\n' + sep + tail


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
            f.write(with_side(asset_toml(a, lo, hi, SCRIPT), a))
        if listing:
            print(f"{a['id']:28} {hi[0]-lo[0]:5.2f} x {hi[2]-lo[2]:5.2f} x {hi[1]-max(0, lo[1]):5.2f} m  {m.triangles():5d} tris")
    write_metas(out)
    print(f"{len(PACK['assets'])} signs written to {os.path.relpath(out, REPO)}")


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--root", default=os.path.join(REPO, "Assets", "StreamingAssets", "Packages"),
                    help="folder the package folder is written into")
    ap.add_argument("--list", action="store_true", help="print each sign's size and triangles")
    args = ap.parse_args()
    write_pack(os.path.join(args.root, PACK_ID), args.list)


if __name__ == "__main__":
    main()
