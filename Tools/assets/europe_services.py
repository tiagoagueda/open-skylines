#!/usr/bin/env python3
"""Generates the base game's pack of public service buildings.

    python3 Tools/assets/europe_services.py [--root FOLDER] [--list]

core.europe-services: more public services beside the nine in
core.europe-city (fire station, health centre, hospital, kindergarten,
police station, primary school, public library, sports hall, town hall):
a secondary school, a university faculty and a campus research block, a
medical clinic, a pharmacy, a care home, a post office, a courthouse, a
prison, a cemetery with its chapel, places of worship (a modern church, a
small chapel, a mosque, a synagogue), small and large fire and police
stations, two ground heliports (an air ambulance's and the police's,
issue #221), a crematorium, and civil protection: an emergency shelter
(mostly a bunker below ground), a warning siren, river, tide and seismic
gauges, a wildfire watch camera, a weather radar and a civil protection
centre.

Each model is centred on its footprint, its front (+Z) to the street, at
true 1:1 metric scale from typical European buildings; sizes are measured
from the model and the output is the same bytes on every run. The fire
stations' bay doors are moving parts: child nodes called "door+y", each a
sectional door that rises by its own height into the wall above the bay
(see docs/ASSETS.md, Moving parts). Original work, MIT like the rest of
the repository; the places of worship are generic and respectful, no real
building is copied.
"""

import argparse
import math
import os
import shutil
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from lowpoly import MATERIALS, Mesh, write_glb  # noqa: E402
from europe_starter import REPO, write_metas  # noqa: E402
from europe_city import asset_toml  # noqa: E402

PACK_ID = "core.europe-services"
PACK = dict(
    name="European public services",
    description="Schools, a university, clinics, a pharmacy, a care home, a post office, a courthouse, a prison, a cemetery, places of worship, small and large fire and police stations, heliports, a crematorium, and civil protection: a shelter, a siren, gauges, a wildfire camera, a weather radar and a control centre, at true scale.",
    comment="Public services: education, health, justice, worship, fire and police stations of every size, heliports, a crematorium and civil protection.",
    assets=[])
VERSION = "1.0.0"
SCRIPT = "Tools/assets/europe_services.py"

# Materials this pack adds (r, g, b, metallic, roughness).
MATERIALS.update({
    "stone_light": (0.83, 0.80, 0.72, 0.0, 0.9),
    "granite": (0.52, 0.52, 0.53, 0.1, 0.7),
    "court_blue": (0.24, 0.42, 0.56, 0.0, 0.9),
    "track_red": (0.62, 0.30, 0.24, 0.0, 0.95),
    "lead_grey": (0.46, 0.49, 0.52, 0.5, 0.5),
    "gold_leaf": (0.80, 0.64, 0.28, 0.8, 0.35),
    "door_red": (0.70, 0.10, 0.08, 0.3, 0.4),
})


def service(id, name, description, storeys=1, jobs=0, visitors=0, basement_levels=0, depth_m=None, icon=None, props_menu=False):
    """Registers the builder of a service building. props_menu: no service type puts it up, so the props menu offers it."""
    def wrap(fn):
        PACK["assets"].append(dict(
            id=id, name=name, description=description, type="service", zones=[], storeys=storeys,
            households=0, jobs=jobs, visitors=visitors, basement_levels=basement_levels,
            depth_m=depth_m if depth_m is not None else basement_levels * 3.5 + 1.5,
            footing=None, centred=False, icon=icon, props_menu=props_menu, build=fn))
        return fn
    return wrap


# ---------------------------------------------------------------- helpers

def block(m, mat, cx, cz, w, d, h, cap="concrete_dark", parapet=0.5):
    """A flat-roofed block centred on (cx, cz), with a parapet cap."""
    m.cbox(mat, cx, cz, w, d, 0.0, h)
    if parapet:
        m.cbox(cap, cx, cz, w + 0.2, d + 0.2, h, h + parapet)


def win_rows(m, cx, cz, w, d, sills, ww, wh, spacing, sides="fblr", mat="window", frame=None, margin=1.2, proud=0.06):
    """Rows of windows on the walls of a block centred on (cx, cz): f (+Z), b (-Z), l (-X), r (+X)."""
    for side in sides:
        length = w if side in "fb" else d
        n = max(1, int((length - 2 * margin + spacing - ww) // spacing))
        start = -((n - 1) * spacing) / 2
        for y in sills:
            for i in range(n):
                t = start + i * spacing
                for mm, pad, out in ((mat, 0.0, proud), (frame, 0.08, proud + 0.03)) if frame else ((mat, 0.0, proud),):
                    a0, a1 = t - ww / 2 - pad, t + ww / 2 + pad
                    y0, y1 = (y - 0.12, y) if pad else (y, y + wh)
                    if side == "f":
                        m.box(mm, cx + a0, cx + a1, y0, y1, cz + d / 2 - 0.02, cz + d / 2 + out)
                    elif side == "b":
                        m.box(mm, cx + a0, cx + a1, y0, y1, cz - d / 2 - out, cz - d / 2 + 0.02)
                    elif side == "r":
                        m.box(mm, cx + w / 2 - 0.02, cx + w / 2 + out, y0, y1, cz + a0, cz + a1)
                    else:
                        m.box(mm, cx - w / 2 - out, cx - w / 2 + 0.02, y0, y1, cz + a0, cz + a1)


def front_door(m, cx, z, width=2.4, height=2.6, mat="glass", canopy=None):
    """A door on a wall facing +Z at z, with an optional canopy (its depth)."""
    m.box(mat, cx - width / 2, cx + width / 2, 0.0, height, z - 0.02, z + 0.08)
    if canopy:
        m.box("concrete_dark", cx - width / 2 - 1.0, cx + width / 2 + 1.0, height + 0.3, height + 0.6, z, z + canopy)


def cypress(m, x, z, h=8.0):
    m.frustum("bark", x, z, 0.15, 0.12, 0.0, 1.0, seg=6)
    m.frustum("leaf_dark", x, z, 0.9, 0.0, 0.8, h, seg=8)


def round_tree(m, x, z, h=7.0, r=2.4):
    m.frustum("bark", x, z, 0.18, 0.14, 0.0, h * 0.45, seg=6)
    m.ellipsoid("leaf_green", x, h * 0.62, z, r, h * 0.36, r, seg=8, rings=4)


def lawn(m, x0, x1, z0, z1, mat="grass", y=0.04):
    m.box(mat, x0, x1, 0.0, y, z0, z1)


def bay_front(m, x0, x1, face_z, bays, bay_w, bay_h, wall_h, wall="brick_red", door="door_red", depth=0.5):
    """A front wall facing +Z at face_z, from x0 to x1, with open engine bays
    (centres in bays) closed by sectional doors. Each door is a child node
    "door+y" that rises by its own height into the wall above the bay, so
    the wall above must be at least as tall as the door."""
    assert wall_h - bay_h >= bay_h, "the wall above a bay must hide its door when open"
    back = face_z - depth
    edges = [x0]
    for c in bays:
        edges += [c - bay_w / 2, c + bay_w / 2]
    edges.append(x1)
    for a, b in zip(edges[0::2], edges[1::2]):  # piers between and beside the bays
        if b - a > 0.01:
            m.box(wall, a, b, 0.0, bay_h, back, face_z)
    m.box(wall, x0, x1, bay_h, wall_h, back, face_z)  # wall above the bays
    for c in bays:
        m.box("paint_black", c - bay_w / 2, c + bay_w / 2, 0.0, bay_h, back - 0.05, back)  # the dark hall behind
        m.box("concrete_light", c - bay_w / 2 - 0.15, c + bay_w / 2 + 0.15, bay_h, bay_h + 0.25, face_z, face_z + 0.05)  # lintel
        leaf = m.child("door+y", (c, bay_h / 2, face_z - depth * 0.45))
        hw, hh = bay_w / 2 - 0.05, bay_h / 2 - 0.02
        leaf.box(door, -hw, hw, -hh, hh, -0.04, 0.04)
        for k in range(1, 5):  # the joints of a sectional door, and its window row
            y = -hh + k * (2 * hh) / 5
            leaf.box("glass" if k == 4 else "iron", -hw + 0.15, hw - 0.15, y - (0.18 if k == 4 else 0.02), y + 0.02, 0.04, 0.06)


def recentre(m):
    """Moves a model across the ground so the middle of its bounds is on the
    origin, moving parts with it."""
    lo, hi = m.bounds()
    dx, dz = (lo[0] + hi[0]) / 2, (lo[2] + hi[2]) / 2
    for pos, _, _ in m.parts.values():
        pos[:] = [(round(x - dx, 4), y, round(z - dz, 4)) for x, y, z in pos]
    m.children[:] = [(n, (round(o[0] - dx, 4), o[1], round(o[2] - dz, 4)), c) for n, o, c in m.children]


def check_doors(aid, m):
    """Refuses a bay door that would show above its wall when open."""
    lo, hi = m.bounds()
    for name, origin, c in m.children:
        if name == "door+y":
            clo, chi = c.bounds()
            top = origin[1] + chi[1] + (chi[1] - clo[1])
            if top > hi[1] + 1e-3:
                sys.exit(f"{aid}: a bay door opens {top:.2f} m up, above the building")


# =============================================================================
# Education
# =============================================================================

@service("secondary-school", "Secondary school",
         "A three-storey secondary school for about 900 pupils: a long classroom wing, a science wing, a gym and a sports court.",
         storeys=3, jobs=90, visitors=900, basement_levels=0, icon="graduation-cap")
def secondary_school(m):
    st, n = 3.6, 3
    h = st * n
    block(m, "brick_yellow", 0.0, 0.0, 64.0, 14.0, h)
    win_rows(m, 0.0, 0.0, 64.0, 14.0, [1.0 + i * st for i in range(n)], 2.6, 2.0, 3.2, sides="fb", frame="concrete_light")
    block(m, "render_grey", -25.0, -22.0, 14.0, 30.0, h)  # science wing
    win_rows(m, -25.0, -22.0, 14.0, 30.0, [1.0 + i * st for i in range(n)], 2.4, 2.0, 3.2, sides="lr")
    block(m, "aluminium", 18.0, -24.0, 30.0, 20.0, 9.0, cap="paint_grey", parapet=0.8)  # gym
    win_rows(m, 18.0, -24.0, 30.0, 20.0, [6.4], 2.8, 1.8, 3.4, sides="lr", mat="glass")
    m.box("glass", -6.0, 6.0, 0.0, h - 0.6, 6.9, 9.0)  # entrance hall
    m.box("concrete_dark", -6.3, 6.3, h - 0.6, h - 0.2, 6.8, 9.3)
    front_door(m, 0.0, 9.0, 3.0, 2.8, "glass")
    m.box("asphalt", -10.0, 3.0, 0.0, 0.04, -38.0, -8.0)  # yard
    m.box("court_blue", 4.0, 32.0, 0.0, 0.05, -50.0, -35.0)  # sports court
    for x in (4.2, 31.8):
        m.box("paint_white", x - 0.05, x + 0.05, 0.05, 0.06, -49.8, -35.2)
    m.box("paint_white", 17.95, 18.05, 0.05, 0.06, -49.8, -35.2)
    for x in (5.0, 31.0):  # baskets
        m.box("steel", x - 0.08, x + 0.08, 0.0, 3.05, -42.6, -42.4)


@service("university-faculty", "University faculty",
         "A five-storey faculty building with offices and seminar rooms, a glass entrance hall and a raked lecture theatre for about 400.",
         storeys=5, jobs=320, visitors=2500, basement_levels=1, icon="landmark")
def university_faculty(m):
    st, n = 4.0, 5
    h = st * n
    block(m, "concrete_light", 0.0, 0.0, 66.0, 18.0, h, cap="concrete_dark", parapet=0.8)
    for i in range(n):  # long ribbon windows
        y = 1.0 + i * st
        m.box("window", -32.0, 32.0, y, y + 2.2, 8.98, 9.06)
        m.box("window", -32.0, 32.0, y, y + 2.2, -9.06, -8.98)
    m.taper("brick_brown", 26.0, 22.0, 0.0, 11.0, 9.0, 30.0, 9.0, 24.0, cx=-14.0)  # lecture theatre, raked
    m.box("glass", 2.0, 22.0, 0.0, 8.0, 9.0, 16.0)  # entrance hall
    m.box("concrete_dark", 1.7, 22.3, 8.0, 8.5, 8.9, 16.3)
    front_door(m, 12.0, 16.0, 4.0, 3.0, "glass")
    m.cbox("paint_grey", 20.0, -2.0, 12.0, 8.0, h + 0.8, h + 3.8)  # plant room on the roof
    m.box("paving", -33.0, 33.0, 0.0, 0.03, 16.0, 30.0)  # forecourt
    for x in (-30.0, 26.0, 31.0):
        round_tree(m, x, 26.0)


@service("campus-research-block", "Campus research block",
         "A four-storey research block of laboratories and offices around a planted courtyard, with a glazed atrium.",
         storeys=4, jobs=240, visitors=700, basement_levels=1, icon="flask-conical")
def campus_research_block(m):
    st, n = 4.2, 4
    h = st * n
    s, wing = 50.0, 12.0
    half = s / 2
    sills = [1.0 + i * st for i in range(n)]
    for cx, cz, w, d, sides in ((0.0, half - wing / 2, s, wing, "fb"), (0.0, -half + wing / 2, s, wing, "fb"),
                                (half - wing / 2, 0.0, wing, s - 2 * wing, "lr"), (-half + wing / 2, 0.0, wing, s - 2 * wing, "lr")):
        block(m, "brick_red", cx, cz, w, d, h, cap="zinc", parapet=0.6)
        win_rows(m, cx, cz, w, d, sills, 1.8, 2.4, 2.7, sides=sides, frame="zinc")
    lawn(m, -half + wing, half - wing, -half + wing, half - wing)
    round_tree(m, -5.0, -4.0, 8.0, 3.0)
    round_tree(m, 6.0, 5.0, 7.0, 2.6)
    m.box("glass", -10.0, 10.0, 0.0, h + 2.0, half - 0.1, half + 4.0)  # atrium
    m.box("zinc", -10.3, 10.3, h + 2.0, h + 2.4, half - 0.2, half + 4.3)
    front_door(m, 0.0, half + 4.0, 3.6, 3.0, "glass")
    for x in (-22.0, 22.0):  # fume-cupboard stacks
        m.frustum("steel", x, 0.0, 0.5, 0.5, h + 0.6, h + 4.0, seg=8)


# =============================================================================
# Health and care
# =============================================================================

@service("medical-clinic", "Medical clinic",
         "A two-storey outpatient clinic with consulting rooms, imaging and a covered drop-off.",
         storeys=2, jobs=45, visitors=150, basement_levels=1, icon="stethoscope")
def medical_clinic(m):
    st = 3.8
    w, d = 30.0, 18.0
    block(m, "paint_white", 0.0, 0.0, w, d, 2 * st, cap="concrete_light")
    win_rows(m, 0.0, 0.0, w, d, [1.0, st + 1.0], 1.6, 1.8, 2.8, frame="concrete_light")
    m.box("blue_paint", -w / 2, w / 2, 3.2, 3.6, d / 2, d / 2 + 0.1)  # band
    front_door(m, -6.0, d / 2, 2.4, 2.6, "glass")
    m.box("concrete_light", -12.0, 0.0, 3.4, 3.8, d / 2, d / 2 + 6.0)  # drop-off canopy
    for x in (-11.6, -0.4):
        m.box("steel", x - 0.12, x + 0.12, 0.0, 3.4, d / 2 + 5.6, d / 2 + 5.84)
    m.box("asphalt", -14.0, 14.0, 0.0, 0.03, d / 2, d / 2 + 9.0)
    m.box("paint_white", 4.0, 14.0, 0.03, 0.04, d / 2 + 4.0, d / 2 + 4.1)


@service("pharmacy", "Pharmacy",
         "A single-storey high-street pharmacy with a glazed shopfront, an awning and the green cross sign.",
         storeys=1, jobs=6, visitors=60, basement_levels=0, icon="pill", props_menu=True)
def pharmacy(m):
    w, d, h = 12.0, 14.0, 4.4
    block(m, "render_cream", 0.0, 0.0, w, d, h, cap="trim_white", parapet=0.4)
    m.box("glass", -5.4, 5.4, 0.3, 3.1, d / 2 - 0.02, d / 2 + 0.06)
    m.box("trim_white", -5.6, 5.6, 3.1, 3.3, d / 2, d / 2 + 0.1)
    front_door(m, 3.6, d / 2, 1.4, 2.5, "glass")
    m.taper("awning_green", w - 0.6, w - 0.6, 3.3, 3.9, d / 2 + 1.4, d / 2 + 1.5, d / 2, d / 2 + 0.1)  # awning
    # The green cross on an arm over the pavement, lit both ways.
    m.box("steel", 5.7, 5.8, 3.4, 3.5, d / 2, d / 2 + 1.0)
    for dx, dy in ((0.35, 1.05), (1.05, 0.35)):
        m.box("green_paint", 5.55 - 0.08, 5.55 + 0.08, 4.0 - dy / 2 + 0.6, 4.0 + dy / 2 + 0.6, d / 2 + 0.9 - dx / 2, d / 2 + 0.9 + dx / 2)


@service("care-home", "Care home",
         "A three-storey care home of about 90 rooms around a sheltered garden, with balconies and a day room.",
         storeys=3, jobs=75, visitors=90, basement_levels=0, icon="heart-handshake")
def care_home(m):
    st, n = 3.3, 3
    h = st * n
    sills = [0.9 + i * st for i in range(n)]
    for cx, cz, w, d, sides in ((0.0, 0.0, 44.0, 13.0, "fb"), (-15.5, -16.5, 13.0, 20.0, "lr"), (15.5, -16.5, 13.0, 20.0, "lr")):
        m.cbox("render_ochre", cx, cz, w, d, 0.0, h)
        m.gable_roof("terracotta", cx - w / 2 - 0.4, cx + w / 2 + 0.4, cz - d / 2 - 0.4, cz + d / 2 + 0.4, h, 3.2,
                     along="x" if w > d else "z")
        win_rows(m, cx, cz, w, d, sills, 1.4, 1.6, 3.0, sides=sides, frame="trim_white")
    for i in range(1, n):  # balconies on the garden side
        y = i * st
        m.box("concrete_light", -18.0, 18.0, y - 0.15, y + 0.05, -8.0, -6.5)
        m.box("glass", -18.0, 18.0, y + 0.05, y + 1.1, -8.04, -7.96)
    lawn(m, -9.0, 9.0, -26.5, -6.5)
    round_tree(m, -4.0, -18.0, 6.0, 2.2)
    m.box("timber", 2.0, 6.0, 0.0, 0.45, -16.0, -15.4)  # bench
    m.box("glass", -6.0, 6.0, 0.0, 3.0, 6.5, 10.0)  # day room
    m.box("trim_white", -6.2, 6.2, 3.0, 3.3, 6.4, 10.2)
    front_door(m, 9.0, 6.5, 2.0, 2.4, "glass", canopy=2.0)


# =============================================================================
# Post, justice
# =============================================================================

@service("post-office", "Post office",
         "A two-storey post office with a public counter hall on the street and a sorting yard with loading bays behind.",
         storeys=2, jobs=45, visitors=150, basement_levels=0, icon="mail")
def post_office(m):
    st = 4.0
    w, d = 28.0, 18.0
    block(m, "brick_red", 0.0, 0.0, w, d, 2 * st, cap="concrete_dark")
    m.box("glass", -12.0, 12.0, 0.3, 3.4, d / 2 - 0.02, d / 2 + 0.06)
    m.box("yellow_paint", -w / 2, w / 2, 3.6, 4.4, d / 2, d / 2 + 0.12)  # the postal yellow band
    win_rows(m, 0.0, 0.0, w, d, [st + 1.0], 1.6, 1.8, 2.8, sides="fblr", frame="concrete_light")
    front_door(m, 0.0, d / 2, 2.6, 2.8, "glass")
    m.box("asphalt", -w / 2, w / 2, 0.0, 0.03, -d / 2 - 16.0, -d / 2)  # yard
    for x in (-8.0, 0.0, 8.0):  # loading bays with a canopy
        m.box("steel", x - 1.6, x + 1.6, 0.0, 3.6, -d / 2 - 0.08, -d / 2 + 0.02)
    m.box("concrete_dark", -12.0, 12.0, 4.0, 4.3, -d / 2 - 4.0, -d / 2)
    m.box("yellow_paint", 10.0, 13.0, 0.0, 1.4, d / 2 + 1.0, d / 2 + 1.5)  # post box on the pavement


@service("courthouse", "Courthouse",
         "A neoclassical three-storey courthouse with a columned portico and pediment, broad steps and courtrooms either side of a central hall.",
         storeys=3, jobs=160, visitors=300, basement_levels=1, icon="scale")
def courthouse(m):
    st, n = 4.6, 3
    h = st * n
    w, d = 44.0, 30.0
    m.cbox("stone_light", 0.0, 0.0, w, d, 0.0, h)
    m.cbox("stone_light", 0.0, 0.0, w + 0.6, d + 0.6, h, h + 1.0)  # cornice
    m.cbox("lead_grey", 0.0, 0.0, w - 4.0, d - 4.0, h + 1.0, h + 2.4)
    win_rows(m, 0.0, 0.0, w, d, [1.2 + i * st for i in range(n)], 1.4, 2.6, 3.4, frame="stone_light")
    # Portico: steps, six columns, entablature and pediment.
    for k in range(5):
        m.box("stone_light", -13.0 + k * 0.1, 13.0 - k * 0.1, 0.0, 0.3 * (k + 1), d / 2, d / 2 + 6.0 - k * 0.5)
    for i in range(6):
        x = -10.0 + i * 4.0
        m.frustum("stone_light", x, d / 2 + 3.5, 0.6, 0.52, 1.5, h - 1.6, seg=12)
    m.box("stone_light", -12.0, 12.0, h - 1.6, h, d / 2, d / 2 + 4.6)
    m.solid("stone_light", [(-12.6, h, d / 2), (12.6, h, d / 2), (12.6, h, d / 2 + 4.8), (-12.6, h, d / 2 + 4.8),
                            (0.0, h + 4.2, d / 2), (0.0, h + 4.2, d / 2 + 4.8)],
            [(0, 1, 2, 3), (0, 1, 4), (3, 2, 5), (0, 3, 5, 4), (1, 2, 5, 4)])
    m.box("door", -1.8, 1.8, 1.5, 6.0, d / 2 - 0.02, d / 2 + 0.08)


@service("prison", "Prison",
         "A walled prison for about 400: three cell blocks, workshops, an exercise yard, watchtowers at the corners and a gatehouse.",
         storeys=4, jobs=320, visitors=30, basement_levels=1, icon="lock")
def prison(m):
    sx, sz = 70.0, 56.0  # half sizes of the walled site
    wall_h = 6.0
    for x0, x1, z0, z1 in ((-sx, sx, sz - 0.6, sz), (-sx, sx, -sz, -sz + 0.6), (-sx, -sx + 0.6, -sz, sz), (sx - 0.6, sx, -sz, sz)):
        if z0 > 0:  # the street wall, with the gatehouse in the middle
            m.box("concrete", x0, -7.0, 0.0, wall_h, z0, z1)
            m.box("concrete", 7.0, x1, 0.0, wall_h, z0, z1)
        else:
            m.box("concrete", x0, x1, 0.0, wall_h, z0, z1)
            m.box("concrete_dark", x0, x1, wall_h, wall_h + 0.3, z0, z1)
    for a, b in ((-sx, -7.0), (7.0, sx)):
        m.box("concrete_dark", a, b, wall_h, wall_h + 0.3, sz - 0.6, sz)
    for x in (-sx + 1.5, sx - 1.5):  # watchtowers
        for z in (-sz + 1.5, sz - 1.5):
            m.cbox("concrete", x, z, 2.4, 2.4, 0.0, 10.0)
            m.cbox("glass", x, z, 3.6, 3.6, 10.0, 12.0)
            m.cbox("concrete_dark", x, z, 4.2, 4.2, 12.0, 12.4)
    block(m, "render_grey", 0.0, sz - 6.0, 14.0, 12.0, 8.0)  # gatehouse
    m.box("steel", -2.5, 2.5, 0.0, 4.5, sz - 0.02, sz + 0.06)
    win_rows(m, 0.0, sz - 6.0, 14.0, 12.0, [5.0], 1.2, 1.2, 2.6, sides="f")
    st = 3.0
    for z in (22.0, -2.0, -26.0):  # cell blocks
        block(m, "concrete_light", -18.0, z, 60.0, 12.0, 4 * st, cap="concrete_dark")
        win_rows(m, -18.0, z, 60.0, 12.0, [1.2 + i * st for i in range(4)], 0.5, 1.1, 2.2, sides="fb", mat="iron", margin=1.5)
    block(m, "concrete", 42.0, -10.0, 30.0, 20.0, 7.0, cap="paint_grey")  # workshops
    win_rows(m, 42.0, -10.0, 30.0, 20.0, [4.2], 2.0, 1.6, 4.0, sides="fb")
    m.box("asphalt", 28.0, 66.0, 0.0, 0.03, 8.0, 40.0)  # exercise yard
    lawn(m, 32.0, 62.0, 12.0, 36.0)
    for x in (31.0, 63.0):  # yard fence
        m.box("fence", x - 0.05, x + 0.05, 0.0, 4.0, 11.0, 37.0)


# =============================================================================
# Cemetery and worship
# =============================================================================

@service("cemetery", "Cemetery",
         "A walled town cemetery with rows of graves, gravel paths, cypresses and a small chapel at the end of the main avenue.",
         storeys=2, jobs=4, visitors=120, basement_levels=0, depth_m=2.0, icon="flower")
def cemetery(m):
    sx, sz = 45.0, 35.0
    lawn(m, -sx, sx, -sz, sz)
    for x0, x1, z0, z1 in ((-sx, -3.0, sz - 0.5, sz), (3.0, sx, sz - 0.5, sz), (-sx, sx, -sz, -sz + 0.5),
                           (-sx, -sx + 0.5, -sz, sz), (sx - 0.5, sx, -sz, sz)):
        m.box("render_cream", x0, x1, 0.0, 2.2, z0, z1)
        m.box("terracotta", x0 - 0.05, x1 + 0.05, 2.2, 2.4, z0 - 0.05, z1 + 0.05)
    for x in (-3.0, 3.0):  # gate piers and gate
        m.cbox("stone_light", x, sz - 0.25, 0.9, 0.9, 0.0, 3.2)
    m.box("iron", -2.55, 2.55, 0.0, 2.4, sz - 0.3, sz - 0.2)
    m.box("gravel", -2.5, 2.5, 0.04, 0.06, -sz + 0.5, sz)  # main avenue
    m.box("gravel", -sx + 0.5, sx - 0.5, 0.04, 0.06, -1.5, 1.5)  # cross path
    for x in (-4.5, 4.5):  # cypresses along the avenue
        for z in (-26.0, -16.0, 8.0, 18.0, 28.0):
            cypress(m, x, z, 7.5)
    for qx in (-1, 1):  # four fields of graves
        for qz in (-1, 1):
            for row in range(5):
                z = qz * (4.5 + row * 5.6)
                for k in range(8):
                    x = qx * (8.0 + k * 4.4)
                    m.box("granite", x - 0.8, x + 0.8, 0.0, 0.25, z - 1.0, z + 1.0)  # slab
                    zs = z - qz * 1.0 if qz > 0 else z + 1.0
                    m.box("granite", x - 0.5, x + 0.5, 0.0, 0.9 + 0.1 * ((k + row) % 3), zs - 0.08, zs + 0.08)  # headstone
    # The chapel at the far end of the avenue, facing the gate.
    cz = -sz + 7.0
    m.box("whitewash", -4.0, 4.0, 0.0, 5.0, cz - 5.0, cz + 5.0)
    m.gable_roof("terracotta", -4.4, 4.4, cz - 5.3, cz + 5.3, 5.0, 2.8, along="z")
    m.box("whitewash", -1.6, 1.6, 5.0, 9.2, cz + 4.6, cz + 5.0)  # bell gable
    m.box("paint_black", -0.5, 0.5, 6.4, 7.8, cz + 4.95, cz + 5.04)
    m.box("door", -1.0, 1.0, 0.0, 2.8, cz + 5.0, cz + 5.08)


@service("modern-church", "Modern church",
         "A post-war parish church in brick and concrete: a tall nave under a steep single-pitch roof, a free-standing bell tower and a forecourt.",
         storeys=4, jobs=3, visitors=450, basement_levels=0, icon="church")
def modern_church(m):
    box = [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)]
    # The nave: brick walls rising from 6 m at the back to 16.6 m over the entrance.
    m.solid("brick_brown", [(-11.0, 0.0, -18.0), (11.0, 0.0, -18.0), (11.0, 0.0, 16.0), (-11.0, 0.0, 16.0),
                            (-11.0, 6.0, -18.0), (11.0, 6.0, -18.0), (11.0, 16.6, 16.0), (-11.0, 16.6, 16.0)], box)
    # A thin single-pitch roof over it, overhanging a little all round.
    def roof_y(z):
        return 6.0 + (z + 18.0) * (10.6 / 34.0)
    z0, z1 = -18.6, 16.6
    m.solid("concrete_light", [(-11.5, roof_y(z0), z0), (11.5, roof_y(z0), z0), (11.5, roof_y(z1), z1), (-11.5, roof_y(z1), z1),
                               (-11.5, roof_y(z0) + 0.4, z0), (11.5, roof_y(z0) + 0.4, z0), (11.5, roof_y(z1) + 0.4, z1), (-11.5, roof_y(z1) + 0.4, z1)], box)
    for i in range(7):  # tall coloured-glass slits in the entrance wall
        x = -7.5 + i * 2.5
        m.box("glass", x - 0.3, x + 0.3, 4.2, 14.0, 15.98, 16.08)
    m.box("door", -2.0, 2.0, 0.0, 3.6, 15.98, 16.1)
    m.cbox("concrete_light", 16.0, 12.0, 3.6, 3.6, 0.0, 30.0)  # bell tower
    m.cbox("paint_black", 16.0, 12.0, 3.7, 1.6, 24.0, 27.0)
    m.cbox("paint_black", 16.0, 12.0, 1.6, 3.7, 24.0, 27.0)
    m.box("steel", 15.9, 16.1, 30.0, 33.0, 11.9, 12.1)  # cross
    m.box("steel", 15.1, 16.9, 31.6, 31.8, 11.9, 12.1)
    m.box("paving", -12.0, 19.0, 0.0, 0.03, 16.0, 24.0)


@service("small-chapel", "Small chapel",
         "A small whitewashed chapel with a bell gable over the door, for a village, a hillside or a quiet corner of town.",
         storeys=1, jobs=1, visitors=60, basement_levels=0, icon="church")
def small_chapel(m):
    m.box("whitewash", -3.5, 3.5, 0.0, 4.6, -6.0, 6.0)
    m.gable_roof("terracotta", -3.9, 3.9, -6.3, 6.3, 4.6, 2.4, along="z")
    m.solid("whitewash", [(-2.0, 4.6, 5.6), (2.0, 4.6, 5.6), (2.0, 4.6, 6.1), (-2.0, 4.6, 6.1),
                          (-0.6, 8.6, 5.6), (0.6, 8.6, 5.6), (0.6, 8.6, 6.1), (-0.6, 8.6, 6.1)],
            [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])  # bell gable
    m.box("paint_black", -0.45, 0.45, 5.6, 7.0, 6.08, 6.14)
    m.frustum("gold_leaf", 0.0, 5.85, 0.3, 0.12, 5.8, 6.6, seg=8)  # the bell
    m.box("door", -0.8, 0.8, 0.0, 2.4, 6.0, 6.08)
    m.box("render_ochre", -3.55, 3.55, 0.0, 0.5, -6.05, 6.05)  # painted plinth
    for z in (-3.0, 1.0):
        m.box("window", 3.48, 3.56, 1.8, 3.2, z - 0.4, z + 0.4)
        m.box("window", -3.56, -3.48, 1.8, 3.2, z - 0.4, z + 0.4)
    m.box("paving", -3.5, 3.5, 0.0, 0.03, 6.0, 8.0)


@service("mosque", "Mosque",
         "A community mosque for about 600: a square prayer hall under a central dome, a slender minaret and an arcaded courtyard with an ablution fountain.",
         storeys=4, jobs=6, visitors=600, basement_levels=0, icon="moon-star")
def mosque(m):
    hall, h = 26.0, 9.0
    block(m, "render_cream", 0.0, -8.0, hall, hall, h, cap="stone_light", parapet=0.6)
    m.cbox("render_cream", 0.0, -8.0, 14.0, 14.0, h + 0.6, h + 2.6)  # drum
    m.ellipsoid("lead_grey", 0.0, h + 2.6, -8.0, 7.0, 7.0, 7.0, seg=16, rings=8)
    m.frustum("gold_leaf", 0.0, -8.0, 0.08, 0.04, h + 9.5, h + 11.0, seg=6)
    for x in (-10.0, 10.0):  # small corner domes
        m.ellipsoid("lead_grey", x, h + 0.6, -18.0, 2.4, 2.4, 2.4, seg=10, rings=6)
    for side, sign in (("l", -1), ("r", 1)):  # tall arched windows (as tall slits)
        for i in range(5):
            z = -18.0 + i * 5.0
            x = sign * (hall / 2 + 0.02)
            m.box("window", x - 0.05, x + 0.05, 2.0, 7.0, z - 0.7, z + 0.7)
    # Courtyard in front of the hall: low arcades on three sides and a fountain.
    cz0, cz1 = 5.0, 21.0
    for x0, x1, z0, z1 in ((-13.0, 13.0, cz1 - 3.0, cz1), (-13.0, -10.0, cz0, cz1), (10.0, 13.0, cz0, cz1)):
        m.box("render_cream", x0, x1, 4.0, 4.8, z0, z1)
        m.box("stone_light", x0 - 0.1, x1 + 0.1, 4.8, 5.0, z0 - 0.1, z1 + 0.1)
    for i in range(7):  # arcade columns
        x = -12.0 + i * 4.0
        m.frustum("stone_light", x, cz1 - 0.4, 0.25, 0.25, 0.0, 4.0, seg=8)
    for z in (7.0, 11.0, 15.0):
        for x in (-10.4, 10.4):
            m.frustum("stone_light", x, z, 0.25, 0.25, 0.0, 4.0, seg=8)
    m.box("paving", -10.0, 10.0, 0.0, 0.03, cz0, cz1 - 3.0)
    m.frustum("stone_light", 0.0, 11.0, 2.0, 2.0, 0.0, 0.7, seg=12)  # ablution fountain
    m.frustum("water", 0.0, 11.0, 1.8, 1.8, 0.7, 0.72, seg=12)
    m.box("door", -2.5, 2.5, 0.0, 6.0, cz0 - 0.1, cz0 - 0.02)  # into the hall
    m.box("door", -1.6, 1.6, 0.0, 3.6, cz1 - 0.02, cz1 + 0.06)  # street gate
    # Minaret at the front corner: a slender shaft, a balcony and a pointed cap.
    mx, mz = 15.0, 18.0
    m.frustum("render_cream", mx, mz, 1.6, 1.6, 0.0, 2.0, seg=8)
    m.frustum("render_cream", mx, mz, 1.2, 1.0, 2.0, 26.0, seg=8)
    m.frustum("stone_light", mx, mz, 1.7, 1.7, 24.0, 24.5, seg=8)  # balcony
    m.frustum("render_cream", mx, mz, 0.8, 0.8, 24.5, 28.5, seg=8)
    m.frustum("lead_grey", mx, mz, 0.95, 0.0, 28.5, 33.0, seg=8)


@service("synagogue", "Synagogue",
         "A synagogue for about 300 with a tall hall, a gabled front between two towers under small domes, and a round window over the doors.",
         storeys=3, jobs=4, visitors=300, basement_levels=1, icon="book-open")
def synagogue(m):
    w, d, h = 20.0, 28.0, 12.0
    m.box("brick_yellow", -w / 2, w / 2, 0.0, h, -d / 2, d / 2 - 3.0)
    m.gable_roof("slate", -w / 2 - 0.4, w / 2 + 0.4, -d / 2 - 0.4, d / 2 - 2.8, h, 4.5, along="z")
    m.box("brick_yellow", -6.0, 6.0, 0.0, h + 3.0, d / 2 - 3.2, d / 2)  # front between the towers
    m.solid("brick_yellow", [(-6.0, h + 3.0, d / 2 - 3.2), (6.0, h + 3.0, d / 2 - 3.2), (6.0, h + 3.0, d / 2), (-6.0, h + 3.0, d / 2),
                             (0.0, h + 6.0, d / 2 - 3.2), (0.0, h + 6.0, d / 2)],
            [(0, 1, 2, 3), (0, 1, 4), (3, 2, 5), (0, 3, 5, 4), (1, 2, 5, 4)])
    m.tube("stone_light", (0.0, h - 2.0, d / 2 - 0.05), (0.0, h - 2.0, d / 2 + 0.08), 2.3, 2.3, seg=16)  # round window
    m.tube("window", (0.0, h - 2.0, d / 2 + 0.05), (0.0, h - 2.0, d / 2 + 0.12), 1.9, 1.9, seg=16)
    for x in (-8.0, 8.0):  # towers with small domes
        m.cbox("brick_red", x, d / 2 - 1.6, 4.0, 3.2, 0.0, h + 4.0)
        m.cbox("stone_light", x, d / 2 - 1.6, 4.4, 3.6, h + 4.0, h + 4.4)
        m.ellipsoid("copper_green", x, h + 4.4, d / 2 - 1.6, 1.9, 2.6, 1.6, seg=10, rings=6)
    for i in range(3):  # three tall doors
        x = -3.0 + i * 3.0
        m.box("door", x - 0.9, x + 0.9, 0.0, 4.2, d / 2 - 0.02, d / 2 + 0.08)
        m.box("stone_light", x - 1.1, x + 1.1, 4.2, 4.6, d / 2, d / 2 + 0.12)
    for sign in (-1, 1):  # tall windows along the hall
        for i in range(5):
            z = -d / 2 + 3.0 + i * 4.6
            x = sign * (w / 2 + 0.02)
            m.box("window", x - 0.05, x + 0.05, 3.0, 10.0, z - 0.8, z + 0.8)
    m.box("paving", -10.0, 10.0, 0.0, 0.03, d / 2, d / 2 + 4.0)
    for x in (-9.5, 9.5):  # railings
        m.box("iron", x - 0.05, x + 0.05, 0.0, 1.2, d / 2, d / 2 + 4.0)


# =============================================================================
# Fire and police
# =============================================================================

@service("fire-station-small", "Volunteer fire station",
         "A small two-bay fire station for a village or suburb, with a clubroom above the bays and a hose-drying tower.",
         storeys=2, jobs=12, visitors=0, basement_levels=0, icon="flame")
def fire_station_small(m):
    w, d, h, bay_h = 16.0, 14.0, 8.4, 4.0
    m.box("render_cream", -w / 2, w / 2, 0.0, h, -d / 2, d / 2 - 0.55)
    bay_front(m, -w / 2, w / 2, d / 2, [-3.4, 3.4], 4.0, bay_h, h, wall="render_cream")
    m.gable_roof("roof_red", -w / 2 - 0.4, w / 2 + 0.4, -d / 2 - 0.4, d / 2 + 0.4, h, 3.0, along="x")
    win_rows(m, 0.0, -0.3, w, d - 0.6, [5.2], 1.2, 1.4, 2.6, sides="lb")
    m.box("door", w / 2 - 0.02, w / 2 + 0.08, 0.0, 2.3, -4.0, -3.0)
    m.cbox("render_cream", w / 2 + 1.8, -d / 2 + 2.0, 3.6, 3.6, 0.0, 15.0)  # hose tower
    m.pyramid_roof("roof_red", w / 2 - 0.1, w / 2 + 3.7, -d / 2 + 0.1, -d / 2 + 3.9, 15.0, 2.0)
    m.box("window", w / 2 + 3.6, w / 2 + 3.66, 11.0, 13.5, -d / 2 + 1.6, -d / 2 + 2.4)
    m.box("concrete", -w / 2, w / 2, 0.0, 0.03, d / 2, d / 2 + 10.0)  # apron
    m.box("red_paint", 6.2, 6.4, 0.0, 6.0, d / 2 + 0.5, d / 2 + 0.7)  # siren mast


@service("fire-station-large", "Main fire station",
         "A city's main fire station: six engine bays, a four-storey wing for crews and control, a drill tower and a wide apron.",
         storeys=4, jobs=110, visitors=0, basement_levels=1, icon="flame")
def fire_station_large(m):
    w, d, h, bay_h = 42.0, 22.0, 9.6, 4.6
    m.box("brick_red", -w / 2, w / 2, 0.0, h, -d / 2, d / 2 - 0.55)
    m.cbox("concrete_dark", 0.0, 0.0, w + 0.2, d + 0.2, h, h + 0.5)
    bays = [-w / 2 + 3.5 + i * 7.0 for i in range(6)]
    bay_front(m, -w / 2, w / 2, d / 2, bays, 4.6, bay_h, h, wall="brick_red")
    win_rows(m, 0.0, -0.3, w, d - 0.6, [6.0], 1.6, 1.8, 3.5, sides="fb")
    # The crew and control wing beside the bays.
    st = 3.6
    block(m, "render_grey", w / 2 + 8.0, 0.0, 16.0, d, 4 * st, cap="concrete_dark")
    win_rows(m, w / 2 + 8.0, 0.0, 16.0, d, [1.0 + i * st for i in range(4)], 1.6, 1.8, 2.8, sides="frb", frame="concrete_light")
    front_door(m, w / 2 + 8.0, d / 2, 2.4, 2.6, "glass", canopy=2.0)
    m.box("red_paint", w / 2, w / 2 + 16.0, 4 * st - 1.2, 4 * st - 0.6, d / 2, d / 2 + 0.12)
    # Drill tower behind.
    m.cbox("concrete_light", -w / 2 + 4.0, -d / 2 - 4.0, 6.0, 6.0, 0.0, 24.0)
    for y in (3.0, 7.0, 11.0, 15.0, 19.0):
        m.box("window", -w / 2 + 3.0, -w / 2 + 5.0, y, y + 2.0, -d / 2 - 7.06, -d / 2 - 6.98)
    m.cbox("concrete_dark", -w / 2 + 4.0, -d / 2 - 4.0, 6.4, 6.4, 24.0, 24.4)
    m.box("concrete", -w / 2, w / 2 + 16.0, 0.0, 0.03, d / 2, d / 2 + 14.0)  # apron
    for x in bays:  # yellow box markings in front of each bay
        m.box("yellow_paint", x - 2.3, x + 2.3, 0.03, 0.04, d / 2 + 6.0, d / 2 + 6.15)


@service("police-post", "Neighbourhood police post",
         "A small two-storey police post for a neighbourhood or a small town, with a public counter and a blue light over the door.",
         storeys=2, jobs=14, visitors=15, basement_levels=0, icon="shield")
def police_post(m):
    st = 3.4
    w, d = 14.0, 11.0
    block(m, "render_grey", 0.0, 0.0, w, d, 2 * st, cap="concrete_dark")
    win_rows(m, 0.0, 0.0, w, d, [1.0, st + 1.0], 1.2, 1.5, 2.6, sides="fblr", frame="concrete_light")
    m.box("blue_paint", -w / 2, w / 2, 2.9, 3.3, d / 2, d / 2 + 0.12)
    front_door(m, -3.0, d / 2, 1.6, 2.5, "glass", canopy=1.4)
    m.cbox("blue_paint", -3.0, d / 2 + 0.3, 0.6, 0.4, 3.4, 3.9)  # the blue lamp
    m.box("asphalt", -w / 2, w / 2, 0.0, 0.03, -d / 2 - 8.0, -d / 2)  # parking for two cars
    m.box("paint_white", -0.05, 0.05, 0.03, 0.04, -d / 2 - 7.0, -d / 2 - 1.0)


@service("police-headquarters", "Police headquarters",
         "A city police headquarters: a seven-storey office slab on a two-storey podium with a garage, a public hall, a helipad and a radio mast.",
         storeys=9, jobs=650, visitors=80, basement_levels=2, icon="shield")
def police_headquarters(m):
    pw, pd, pst = 60.0, 36.0, 4.2
    block(m, "concrete_light", 0.0, 0.0, pw, pd, 2 * pst, cap="concrete_dark")
    m.box("glass", -14.0, 14.0, 0.3, 2 * pst - 0.8, pd / 2 - 0.02, pd / 2 + 0.06)  # public hall
    m.box("blue_paint", -pw / 2, pw / 2, 2 * pst - 0.6, 2 * pst - 0.2, pd / 2, pd / 2 + 0.12)
    front_door(m, 0.0, pd / 2, 3.2, 3.0, "glass", canopy=3.0)
    m.box("paint_black", 20.0, 26.0, 0.0, 3.4, pd / 2 - 0.02, pd / 2 + 0.04)  # garage entrance
    m.box("steel", 19.7, 26.3, 3.4, 3.7, pd / 2, pd / 2 + 0.1)
    st, n = 3.6, 7
    base = 2 * pst + 0.5
    top = base + n * st
    m.cbox("render_grey", 0.0, -2.0, 50.0, 18.0, base, top)
    m.cbox("concrete_dark", 0.0, -2.0, 50.2, 18.2, top, top + 0.6)
    for i in range(n):
        y = base + 1.0 + i * st
        m.box("window", -24.5, 24.5, y, y + 1.9, 6.98, 7.06)
        m.box("window", -24.5, 24.5, y, y + 1.9, -11.06, -10.98)
    m.frustum("concrete_dark", -12.0, -2.0, 7.0, 7.0, top + 0.6, top + 1.2, seg=12)  # helipad
    m.frustum("paint_white", -12.0, -2.0, 5.5, 5.5, top + 1.2, top + 1.24, seg=12)
    m.beam("steel", (16.0, top + 0.6, -2.0), (16.0, top + 12.0, -2.0), 0.4)  # radio mast
    for y in (top + 5.0, top + 9.0):
        m.box("steel", 15.0, 17.0, y, y + 0.1, -2.1, -1.9)


# Heliports (issue #221)
# =============================================================================

def heliport(m, accent):
    """A ground heliport for one helicopter: a raised landing pad with its
    touchdown circle and H, a hangar opening onto it, a two-storey crew
    building with its operations room facing the street, a fuel tank and a
    windsock. accent is the operator's colour (red: air ambulance, blue: police)."""
    # The pad (FATO 22 m across, for a 13.7 m helicopter) on the right, behind.
    px, pz = 7.0, -9.0
    m.box("concrete", -21.0, 19.0, 0.0, 0.03, -21.0, 15.0)  # apron
    m.frustum("concrete_light", px, pz, 11.0, 11.0, 0.03, 0.3, seg=16)
    m.frustum("paint_white", px, pz, 8.0, 8.0, 0.3, 0.32, seg=16)  # touchdown circle
    m.frustum("concrete_light", px, pz, 7.4, 7.4, 0.32, 0.34, seg=16)
    for sx in (-1, 1):  # the H
        m.box("paint_white", px + sx * 2.2 - 0.5, px + sx * 2.2 + 0.5, 0.34, 0.36, pz - 3.0, pz + 3.0)
    m.box("paint_white", px - 1.7, px + 1.7, 0.34, 0.36, pz - 0.45, pz + 0.45)
    for k in range(8):  # perimeter lights
        a = k * math.pi / 4
        m.cbox("yellow_paint", px + 10.6 * math.cos(a), pz + 10.6 * math.sin(a), 0.3, 0.3, 0.3, 0.55)
    # The hangar on the left, its door towards the pad.
    hx0, hx1, hz0, hz1, hh = -21.0, -5.0, -21.0, -3.0, 6.0
    m.box("render_grey", hx0, hx1 - 0.3, 0.0, hh, hz0, hz1)
    m.gable_roof("steel", hx0 - 0.3, hx1 + 0.3, hz0 - 0.3, hz1 + 0.3, hh, 1.2, along="z")
    m.box("steel", hx1 - 0.3, hx1 - 0.2, 0.0, 5.0, hz0 + 1.5, hz1 - 1.5)  # the sliding door
    m.box(accent, hx1 - 0.2, hx1 - 0.14, 5.1, 5.7, hz0 + 1.0, hz1 - 1.0)
    # The crew building at the front, with the operations room's windows on the street.
    st = 3.4
    block(m, "render_cream", -13.0, 8.0, 16.0, 10.0, 2 * st, cap="concrete_dark")
    win_rows(m, -13.0, 8.0, 16.0, 10.0, [1.0, st + 1.0], 1.4, 1.5, 2.8, sides="fr", frame="concrete_light")
    m.box(accent, -21.0, -5.0, 2 * st - 0.7, 2 * st - 0.3, 13.0, 13.12)
    front_door(m, -17.0, 13.0, 1.8, 2.5, "glass", canopy=1.4)
    # Fuel tank in its bund, and the windsock.
    m.box("concrete_dark", 13.0, 18.5, 0.0, 0.6, 7.0, 13.0)
    m.cbox("steel", 15.75, 10.0, 4.4, 2.2, 0.6, 2.4)
    m.beam("paint_white", (-2.0, 0.0, 12.0), (-2.0, 6.5, 12.0), 0.12)
    m.tube("yellow_paint", (-2.0, 6.2, 12.0), (0.4, 6.0, 12.0), 0.35, 0.15, seg=8)
    m.box("asphalt", 0.0, 12.0, 0.0, 0.04, 6.0, 15.0)  # crew parking


@service("heliport", "Air ambulance heliport",
         "A ground heliport for an air ambulance: a raised landing pad with its H, a hangar for the helicopter, a crew building with its operations room, a fuel tank and a windsock.",
         storeys=2, jobs=24, visitors=0, basement_levels=0, icon="plane-landing")
def air_ambulance_heliport(m):
    heliport(m, "red_paint")


@service("police-heliport", "Police air support base",
         "A ground heliport for a police helicopter: a raised landing pad with its H, a hangar, a crew building with its briefing room, a fuel tank and a windsock.",
         storeys=2, jobs=18, visitors=0, basement_levels=0, icon="plane-landing")
def police_heliport(m):
    heliport(m, "blue_paint")


# =============================================================================
# Deathcare and civil protection
# =============================================================================

def fence_ring(m, x0, x1, z0, z1, h=2.0, gate=None, post=3.0):
    """A wire fence round a rectangle: posts and a thin mesh panel on each
    side, with an optional gap (x0, x1) in the front (+Z) side for a gate."""
    t = 0.04
    sides = [(x0, x1, z0 - t, z0 + t), (x0 - t, x0 + t, z0, z1), (x1 - t, x1 + t, z0, z1)]
    if gate:
        sides += [(x0, gate[0], z1 - t, z1 + t), (gate[1], x1, z1 - t, z1 + t)]
    else:
        sides.append((x0, x1, z1 - t, z1 + t))
    for a0, a1, b0, b1 in sides:
        m.box("fence", a0, a1, 0.05, h, b0, b1)
    nx, nz = max(1, round((x1 - x0) / post)), max(1, round((z1 - z0) / post))
    for i in range(nx + 1):
        x = x0 + i * (x1 - x0) / nx
        for z in (z0, z1):
            if not (gate and z == z1 and gate[0] < x < gate[1]):
                m.cbox("steel", x, z, 0.08, 0.08, 0.0, h + 0.1)
    for k in range(1, nz):
        z = z0 + k * (z1 - z0) / nz
        for x in (x0, x1):
            m.cbox("steel", x, z, 0.08, 0.08, 0.0, h + 0.1)


def solar_panel(m, cx, cz, w=1.6, d=1.0, y=1.6, tilt=0.5):
    """A solar panel on a post, tilted to face -Z (south, on a north-up map,
    is arbitrary in a placed model; any side reads as a panel)."""
    m.beam("steel", (cx, 0.0, cz), (cx, y, cz), 0.08)
    m.solid("solar", [(cx - w / 2, y + tilt, cz + d / 2), (cx + w / 2, y + tilt, cz + d / 2),
                      (cx + w / 2, y, cz - d / 2), (cx - w / 2, y, cz - d / 2),
                      (cx - w / 2, y + tilt + 0.04, cz + d / 2), (cx + w / 2, y + tilt + 0.04, cz + d / 2),
                      (cx + w / 2, y + 0.04, cz - d / 2), (cx - w / 2, y + 0.04, cz - d / 2)],
            [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])


def instrument_hut(m, cx, cz, w=2.6, d=2.4, h=2.6, wall="render_grey", door_side="f"):
    """A small instrument hut with a shallow pitched roof and a steel door."""
    m.cbox(wall, cx, cz, w, d, 0.0, h)
    m.gable_roof("zinc", cx - w / 2 - 0.2, cx + w / 2 + 0.2, cz - d / 2 - 0.2, cz + d / 2 + 0.2, h, 0.4, along="x")
    if door_side == "f":
        m.box("steel", cx - 0.45, cx + 0.45, 0.0, 2.1, cz + d / 2 - 0.02, cz + d / 2 + 0.05)
    else:
        m.box("steel", cx - w / 2 - 0.05, cx - w / 2 + 0.02, 0.0, 2.1, cz - 0.45, cz + 0.45)
    m.box("concrete_dark", cx - w / 2 - 0.1, cx + w / 2 + 0.1, 0.0, 0.2, cz - d / 2 - 0.1, cz + d / 2 + 0.1)  # plinth


def lattice_mast(m, cx, cz, h, base, top, section=3.0, mat="steel", leg=0.14, brace=0.06):
    """A square lattice mast h tall, base wide at the foot and top wide at
    the head, with cross braces on every face of every section."""
    def half(y):
        return base / 2 + (top / 2 - base / 2) * (y / h)
    corners = ((-1, -1), (1, -1), (1, 1), (-1, 1))
    for sx, sz in corners:
        m.beam(mat, (cx + sx * half(0.0), 0.0, cz + sz * half(0.0)), (cx + sx * half(h), h, cz + sz * half(h)), leg)
    n = max(1, round(h / section))
    for k in range(n):
        y0, y1 = k * h / n, (k + 1) * h / n
        a, b = half(y0), half(y1)
        for i in range(4):
            (ax, az), (bx, bz) = corners[i], corners[(i + 1) % 4]
            m.beam(mat, (cx + ax * a, y0, cz + az * a), (cx + bx * b, y1, cz + bz * b), brace)
            m.beam(mat, (cx + bx * a, y0, cz + bz * a), (cx + ax * b, y1, cz + az * b), brace)
            m.beam(mat, (cx + ax * b, y1, cz + az * b), (cx + bx * b, y1, cz + bz * b), brace)
    m.cbox("concrete", cx, cz, base + 0.8, base + 0.8, 0.0, 0.3)  # foundation


@service("crematorium", "Crematorium",
         "A modest crematorium in quiet grounds: a chapel of rest for the service, a low committal hall with the cremators behind and a discreet flue stack.",
         storeys=2, jobs=8, visitors=80, basement_levels=0, icon="flower-2")
def crematorium(m):
    # The grounds: lawn, a paved forecourt and a garden of remembrance.
    lawn(m, -22.0, 22.0, -20.0, 18.0)
    m.box("paving", -8.0, 8.0, 0.0, 0.05, 8.0, 18.0)  # forecourt
    # The chapel of rest: a tall gabled hall, its doors under a deep porch.
    cw, cd, ch = 12.0, 18.0, 6.5
    m.box("render_cream", -cw / 2, cw / 2, 0.0, ch, -cd / 2 - 1.0, cd / 2 - 1.0)
    m.gable_roof("slate", -cw / 2 - 0.4, cw / 2 + 0.4, -cd / 2 - 1.4, cd / 2 - 0.6, ch, 3.6, along="z")
    m.box("timber_dark", -4.0, 4.0, 3.4, 3.8, cd / 2 - 1.0, cd / 2 + 2.0)  # porch roof
    for x in (-3.7, 3.7):
        m.cbox("timber_dark", x, cd / 2 + 1.7, 0.25, 0.25, 0.0, 3.4)
    m.box("door", -1.4, 1.4, 0.0, 3.0, cd / 2 - 1.02, cd / 2 - 0.94)
    m.box("glass", -0.6, 0.6, 4.2, 8.6, cd / 2 - 1.02, cd / 2 - 0.94)  # tall window over the door
    for sign in (-1, 1):  # tall windows down the sides
        for i in range(4):
            z = -cd / 2 + 2.0 + i * 4.0
            m.box("window", sign * cw / 2 - 0.05, sign * cw / 2 + 0.05, 1.2, 5.4, z - 0.5, z + 0.5)
    # The committal hall behind, low and flat-roofed, with its service yard.
    block(m, "render_grey", 0.0, -cd / 2 - 7.0, 18.0, 10.0, 4.2, cap="concrete_dark", parapet=0.4)
    win_rows(m, 0.0, -cd / 2 - 7.0, 18.0, 10.0, [1.6], 1.2, 1.2, 3.0, sides="lr")
    m.box("steel", -8.0, -5.0, 0.0, 2.8, -cd / 2 - 12.06, -cd / 2 - 11.98)  # hearse door, behind
    m.box("asphalt", -12.0, -2.0, 0.0, 0.04, -20.0, -cd / 2 - 12.0)
    # The flue stack: a slim brick-clad chimney, little taller than the roof.
    m.cbox("brick_brown", 6.0, -cd / 2 - 9.0, 1.6, 1.6, 4.6, 12.0)
    m.cbox("concrete_dark", 6.0, -cd / 2 - 9.0, 1.8, 1.8, 12.0, 12.3)
    # A colonnade from the chapel's side door to the garden of remembrance.
    m.box("concrete_light", cw / 2, cw / 2 + 8.0, 2.8, 3.1, -2.0, 0.5)
    for z in (-1.8, 0.3):
        m.cbox("concrete_light", cw / 2 + 7.8, z, 0.25, 0.25, 0.0, 2.8)
    m.box("gravel", cw / 2 + 4.0, 21.0, 0.0, 0.05, -12.0, 8.0)  # garden of remembrance
    m.box("water", cw / 2 + 9.0, cw / 2 + 13.0, 0.0, 0.25, -7.0, 3.0)  # a still pool
    for z in (-16.0, -11.0, 8.0, 14.0):
        cypress(m, -18.0, z, 7.0)
    for z in (-15.0, 13.0):
        round_tree(m, 17.0, z, 6.5, 2.4)


@service("emergency-shelter", "Emergency shelter",
         "A public civil-protection shelter for about 400: two levels of bunker under a lawn, reached by a small entrance pavilion, with air vents, an emergency exit and the shelter sign.",
         storeys=1, jobs=3, visitors=400, basement_levels=2, depth_m=8.5, icon="shield-check")
def emergency_shelter(m):
    # The bunker below ground (hidden like a basement): two levels in a
    # thick concrete shell, 32 by 22 m, its floor 8 m down.
    w, d = 32.0, 22.0
    m.cbox("concrete_dark", 0.0, 0.0, w, d, -8.0, -0.6)
    lawn(m, -w / 2, w / 2, -d / 2, d / 2)  # the lawn over it
    # The entrance pavilion: a low concrete box with a stair down, a wide
    # door and a deep canopy, on the street side.
    pz = d / 2 - 3.5
    block(m, "concrete_light", 0.0, pz, 8.0, 5.0, 3.2, cap="concrete_dark", parapet=0.3)
    m.box("steel", -1.4, 1.4, 0.0, 2.4, pz + 2.48, pz + 2.56)  # blast door, shown open-grey
    m.box("concrete_dark", -2.6, 2.6, 2.6, 2.85, pz + 2.5, pz + 4.5)  # canopy
    m.box("paving", -3.0, 3.0, 0.0, 0.06, pz + 2.5, d / 2)
    # The shelter sign: the civil-defence blue triangle on orange, on a post.
    m.beam("steel", (4.6, 0.0, d / 2 - 0.4), (4.6, 2.9, d / 2 - 0.4), 0.08)
    m.box("paint_orange", 4.0, 5.2, 2.0, 3.2, d / 2 - 0.36, d / 2 - 0.3)
    m.solid("blue_paint", [(4.15, 2.15, d / 2 - 0.29), (5.05, 2.15, d / 2 - 0.29), (4.6, 3.05, d / 2 - 0.29),
                           (4.15, 2.15, d / 2 - 0.26), (5.05, 2.15, d / 2 - 0.26), (4.6, 3.05, d / 2 - 0.26)],
            [(0, 1, 2), (3, 4, 5), (0, 1, 4, 3), (1, 2, 5, 4), (2, 0, 3, 5)])
    # Air intake and exhaust towers, and the emergency exit hatch behind.
    for x in (-11.0, 11.0):
        m.cbox("concrete", x, -4.0, 1.6, 1.6, 0.0, 2.2)
        m.cbox("concrete_dark", x, -4.0, 2.0, 2.0, 2.2, 2.4)
        m.box("iron", x - 0.6, x + 0.6, 1.2, 1.9, -3.22, -3.16)  # louvres
    m.cbox("concrete", 6.0, -8.0, 2.0, 2.0, 0.0, 0.6)
    m.cbox("steel", 6.0, -8.0, 1.4, 1.4, 0.6, 0.66)


@service("warning-siren", "Warning siren",
         "A public warning siren on a steel mast: a rotating horn head about ten metres up and its control and battery cabinet at the foot.",
         storeys=2, jobs=0, visitors=0, basement_levels=0, depth_m=1.5, icon="siren")
def warning_siren(m):
    m.cbox("concrete", 0.0, 0.0, 2.2, 1.6, 0.0, 0.2)  # pad
    m.frustum("paint_grey", 0.0, -0.2, 0.17, 0.11, 0.2, 10.0, seg=8)  # mast
    m.frustum("paint_grey", 0.0, -0.2, 0.32, 0.32, 10.0, 10.5, seg=10)  # motor housing
    for a in (0.0, math.pi):  # two horns, opposite
        dx, dz = math.cos(a), math.sin(a)
        m.tube("paint_orange", (0.25 * dx, 10.25, -0.2 + 0.25 * dz), (1.0 * dx, 10.25, -0.2 + 1.0 * dz), 0.14, 0.42, seg=10)
    m.frustum("paint_grey", 0.0, -0.2, 0.36, 0.08, 10.5, 10.8, seg=10)  # rain cap
    m.box("paint_grey", -0.75, 0.75, 0.2, 1.6, 0.25, 0.7)  # control and battery cabinet
    m.box("iron", -0.7, 0.7, 1.6, 1.66, 0.2, 0.75)
    m.box("yellow_paint", -0.2, 0.2, 1.1, 1.35, 0.7, 0.72)  # warning label
    m.beam("iron", (0.0, 1.4, 0.25), (0.0, 1.4, -0.08), 0.06)  # cable to the mast


@service("river-gauge", "River gauge station",
         "A river gauging station on a bank: a small instrument hut over its stilling well, a staff gauge in the water and a cableway mast for measuring the flow; the river is on the front (+Z) side.",
         storeys=1, jobs=0, visitors=0, basement_levels=0, depth_m=3.5, icon="gauge")
def river_gauge(m):
    m.box("gravel", -4.0, 4.0, 0.0, 0.04, -4.0, 3.0)
    instrument_hut(m, -1.0, -1.2, 2.6, 2.4, 2.6, wall="brick_red")
    # The stilling well: a concrete pipe from the hut down the bank into the river.
    m.frustum("concrete", -1.0, 1.4, 0.6, 0.6, 0.0, 0.9, seg=10)
    m.box("concrete", -1.4, -0.6, 0.0, 0.5, -0.0, 1.0)
    m.tube("concrete", (-1.0, 0.0, 1.4), (-1.0, -2.6, 3.4), 0.35, 0.35, seg=8)  # intake pipe down the bank
    # The bank: a sloped concrete revetment from the gravel down to the water.
    m.solid("concrete_dark", [(-4.0, 0.0, 3.0), (4.0, 0.0, 3.0), (4.0, -0.2, 3.0), (-4.0, -0.2, 3.0),
                              (-4.0, -2.8, 5.0), (4.0, -2.8, 5.0), (4.0, -3.0, 5.0), (-4.0, -3.0, 5.0)],
            [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])
    # The staff gauge: a graduated board on a post at the water's edge.
    m.box("steel", 1.9, 2.0, -3.0, 1.2, 4.6, 4.7)
    m.box("paint_white", 2.0, 2.3, -2.8, 1.0, 4.62, 4.7)
    for k in range(10):
        y = -2.7 + k * 0.38
        m.box("red_paint" if k % 2 else "paint_black", 2.05, 2.25, y, y + 0.06, 4.7, 4.72)
    # The cableway mast for the flow-measuring car, its cable stayed back.
    m.beam("paint_grey", (3.0, 0.0, 1.5), (3.0, 7.0, 1.5), 0.25)
    m.beam("paint_grey", (2.6, 7.0, 1.5), (3.4, 7.0, 1.5), 0.15)
    m.beam("iron", (3.0, 7.0, 1.5), (3.0, 0.2, -3.6), 0.03)  # stay
    m.cbox("concrete", 3.0, -3.6, 0.6, 0.6, 0.0, 0.3)
    m.beam("iron", (3.0, 6.9, 1.5), (3.0, 6.2, 5.0), 0.03)  # the cable, out over the river
    # Telemetry: an antenna on the hut and a solar panel.
    m.beam("steel", (-2.0, 2.6, -2.0), (-2.0, 5.0, -2.0), 0.05)
    solar_panel(m, -3.2, 1.4, 1.2, 0.8, 1.3, 0.4)
    fence_ring(m, -4.0, 4.0, -4.0, 3.0, h=1.6, gate=(0.0, 1.4))


@service("fire-watch-camera", "Wildfire watch camera",
         "An automatic wildfire detection camera on a slim lattice mast above the treetops, powered by solar panels, with its equipment box in a fenced compound.",
         storeys=3, jobs=0, visitors=0, basement_levels=0, depth_m=2.0, icon="camera")
def fire_watch_camera(m):
    h = 24.0
    m.box("gravel", -4.0, 4.0, 0.0, 0.04, -4.0, 4.0)
    lattice_mast(m, 0.0, 0.0, h, 1.6, 0.5)
    m.cbox("steel", 0.0, 0.0, 1.4, 1.4, h, h + 0.1)  # head platform
    m.cbox("paint_white", 0.0, 0.0, 0.4, 0.4, h + 0.1, h + 0.6)  # camera mount
    m.ellipsoid("paint_white", 0.0, h + 0.8, 0.0, 0.3, 0.3, 0.3, seg=8, rings=4)  # the turning camera dome
    m.box("window", -0.12, 0.12, h + 0.72, h + 0.92, 0.22, 0.32)
    m.beam("steel", (0.55, h, 0.55), (0.55, h + 2.0, 0.55), 0.04)  # lightning rod
    m.box("paint_grey", 0.5, 0.75, h - 1.6, h - 0.4, -0.25, 0.25)  # radio link dish box
    m.tube("paint_white", (0.75, h - 1.0, 0.0), (1.0, h - 1.0, 0.0), 0.35, 0.35, seg=10)
    for x in (-2.6, -0.9):  # solar panels on frames
        solar_panel(m, x, -2.8, 1.6, 1.0, 1.4, 0.6)
    m.box("paint_grey", 1.4, 2.6, 0.0, 1.6, -3.4, -2.6)  # equipment and battery box
    m.beam("iron", (1.4, 1.2, -3.0), (0.6, 1.2, -0.6), 0.05)
    fence_ring(m, -4.0, 4.0, -4.0, 4.0, h=2.0, gate=(-0.6, 0.6))


@service("seismic-station", "Seismic monitoring station",
         "A small seismic monitoring station: the instrument vault set low into the ground, a hut for the recorders, a satellite antenna and a solar panel, behind a fence.",
         storeys=1, jobs=1, visitors=0, basement_levels=0, depth_m=2.5, icon="mountain")
def seismic_station(m):
    m.box("gravel", -6.0, 6.0, 0.0, 0.04, -5.0, 5.0)
    # The vault: a concrete box sunk 2 m into the ground, its roof hatch just above.
    m.cbox("concrete_dark", 2.5, -1.5, 3.4, 3.0, -2.0, 0.5)
    m.cbox("concrete", 2.5, -1.5, 3.6, 3.2, 0.5, 0.65)
    m.cbox("steel", 3.3, -1.5, 0.9, 0.9, 0.65, 0.72)  # access hatch
    m.cbox("steel", 1.6, -2.4, 0.2, 0.2, 0.65, 1.4)  # vent
    instrument_hut(m, -3.0, -1.0, 3.0, 2.6, 2.6, wall="render_cream")
    m.box("window", -3.6, -2.4, 1.3, 2.0, -2.32, -2.28)
    # A satellite dish on a post, a GNSS antenna and a solar panel.
    m.beam("steel", (0.2, 0.0, 2.6), (0.2, 2.2, 2.6), 0.1)
    m.tube("paint_white", (0.2, 2.2, 2.6), (0.2, 2.9, 2.0), 0.05, 0.6, seg=10)
    m.beam("steel", (-4.2, 2.6, -1.8), (-4.2, 4.6, -1.8), 0.05)
    m.frustum("paint_white", -4.2, -1.8, 0.15, 0.15, 4.6, 4.75, seg=8)
    solar_panel(m, 3.2, 2.6, 2.0, 1.0, 1.4, 0.6)
    fence_ring(m, -6.0, 6.0, -5.0, 5.0, h=2.0, gate=(-1.8, -0.2))


@service("tide-gauge", "Tsunami and tide gauge",
         "A tide and tsunami gauge on a quay: a small instrument hut, a radar gauge on an arm out over the water, a stilling well down the quay wall and telemetry; the water is on the front (+Z) side.",
         storeys=1, jobs=0, visitors=0, basement_levels=0, depth_m=3.5, icon="waves")
def tide_gauge(m):
    # The quay edge at z = 3: the quay top, its stone cope, and the wall down to the water.
    edge = 3.0
    m.box("concrete", -4.0, 4.0, 0.0, 0.05, -3.5, edge)
    m.box("granite", -4.0, 4.0, 0.0, 0.25, edge - 0.6, edge)  # cope
    m.box("concrete_dark", -4.0, 4.0, -3.2, 0.0, edge - 0.6, edge)  # quay wall face, below the cope
    instrument_hut(m, -1.6, -1.2, 2.4, 2.4, 2.5, wall="paint_white")
    # The radar gauge: a steel post at the edge and an arm out over the water
    # with the sensor looking down.
    px = 1.8
    m.beam("steel", (px, 0.25, edge - 0.3), (px, 3.4, edge - 0.3), 0.16)
    m.beam("steel", (px, 3.3, edge - 0.3), (px, 3.3, edge + 1.8), 0.12)
    m.beam("steel", (px, 2.2, edge - 0.3), (px, 3.2, edge + 1.0), 0.06)  # strut
    m.cbox("paint_white", px, edge + 1.8, 0.3, 0.3, 2.9, 3.25)  # the radar sensor
    m.frustum("paint_grey", px, edge + 1.8, 0.14, 0.08, 2.75, 2.9, seg=8)
    m.beam("iron", (px, 1.4, edge - 0.3), (-0.4, 1.4, -1.2), 0.04)  # cable to the hut
    # The stilling well, a pipe on the quay wall down into the water.
    m.tube("steel", (-0.4, 0.25, edge + 0.15), (-0.4, -3.2, edge + 0.15), 0.18, 0.18, seg=8)
    # Telemetry and power: a whip antenna, a solar panel and a bollard.
    m.beam("steel", (-2.6, 2.5, -2.2), (-2.6, 5.2, -2.2), 0.05)
    solar_panel(m, 2.6, -2.2, 1.4, 0.9, 1.4, 0.5)
    m.frustum("iron", -3.4, edge - 1.0, 0.25, 0.3, 0.05, 0.7, seg=8)
    m.box("yellow_paint", -4.0, 4.0, 0.25, 0.27, edge - 0.6, edge - 0.5)  # edge line
    for x in (-4.0, 4.0):  # railing ends either side of the hut
        m.box("fence", x - 0.03, x + 0.03, 0.0, 1.1, -3.5, edge - 0.7)


@service("weather-radar", "Weather radar",
         "A weather radar: a concrete tower carrying its antenna under a white radome about thirty metres up, with an equipment building at the foot.",
         storeys=5, jobs=3, visitors=0, basement_levels=0, depth_m=3.0, icon="cloud-lightning")
def weather_radar(m):
    m.box("gravel", -12.0, 12.0, 0.0, 0.04, -10.0, 10.0)
    # The tower: a tapering square concrete shaft, a gallery and the radome.
    th = 26.0
    m.taper("concrete_light", 5.4, 4.2, 0.0, th, -5.7, -0.3, -5.1, -0.9, cx=3.0)
    for y in (6.0, 12.0, 18.0):  # slit windows of the stair
        m.box("window", 2.6, 3.4, y, y + 1.2, -0.5, -0.36)
    m.cbox("concrete", 3.0, -3.0, 7.0, 7.0, th, th + 0.6)  # gallery floor
    for x0, x1, z0, z1 in ((-0.5, 6.5, -6.5, -6.45), (-0.5, 6.5, 0.45, 0.5), (-0.5, -0.45, -6.5, 0.5), (6.45, 6.5, -6.5, 0.5)):
        m.box("steel", x0, x1, th + 0.6, th + 1.7, z0, z1)  # railing
    m.cbox("paint_grey", 3.0, -3.0, 3.6, 3.6, th + 0.6, th + 1.6)  # pedestal
    m.ellipsoid("paint_white", 3.0, th + 5.4, -3.0, 4.6, 4.4, 4.6, seg=16, rings=10)  # radome
    m.beam("steel", (3.0, th + 9.6, -3.0), (3.0, th + 10.6, -3.0), 0.05)  # lightning rod
    m.cbox("beacon_red", 3.0, -3.0, 0.15, 0.15, th + 10.6, th + 10.8)
    # The equipment building in front, a generator and a fence.
    block(m, "render_grey", -4.0, 4.5, 12.0, 7.0, 3.6, cap="concrete_dark", parapet=0.3)
    win_rows(m, -4.0, 4.5, 12.0, 7.0, [1.2], 1.2, 1.1, 3.0, sides="f")
    m.box("steel", 0.4, 1.4, 0.0, 2.2, 8.0, 8.06)
    m.box("paint_grey", -10.0, -7.0, 0.0, 1.8, -6.0, -4.5)  # standby generator
    m.beam("steel", (-9.0, 1.8, -5.2), (-9.0, 3.0, -5.2), 0.15)
    m.box("asphalt", -2.0, 4.0, 0.0, 0.05, 8.0, 10.0)
    fence_ring(m, -12.0, 12.0, -10.0, 10.0, h=2.2, gate=(-2.0, 4.0))


@service("civil-protection-centre", "Civil protection centre",
         "A municipal civil protection centre: a two-storey operations building with its emergency control room, a garage for the response vehicles, a radio mast and a helipad marked on the yard.",
         storeys=2, jobs=15, visitors=10, basement_levels=1, icon="siren")
def civil_protection_centre(m):
    st = 3.8
    h = 2 * st
    w, d = 26.0, 14.0
    # The operations building, its control room's windows on the street.
    block(m, "render_cream", -8.0, 0.0, w, d, h, cap="concrete_dark", parapet=0.5)
    win_rows(m, -8.0, 0.0, w, d, [1.0, st + 1.0], 1.6, 1.6, 2.8, sides="fbl", frame="concrete_light")
    m.box("paint_orange", -8.0 - w / 2, -8.0 + w / 2, st - 0.6, st - 0.2, d / 2, d / 2 + 0.12)  # orange band
    m.box("blue_paint", -8.0 - w / 2, -8.0 + w / 2, st - 0.2, st + 0.0, d / 2, d / 2 + 0.12)
    front_door(m, -14.0, d / 2, 2.4, 2.6, "glass", canopy=2.0)
    m.cbox("paint_grey", -12.0, -2.0, 6.0, 4.0, h + 0.5, h + 2.2)  # plant on the roof
    # The vehicle garage beside it: three bays whose doors rise.
    gx0, gx1 = 5.0, 21.0
    m.box("render_grey", gx0, gx1, 0.0, h, -d / 2, d / 2 - 0.55)
    m.cbox("concrete_dark", (gx0 + gx1) / 2, 0.0, gx1 - gx0 + 0.2, d + 0.2, h, h + 0.5)
    bay_front(m, gx0, gx1, d / 2, [gx0 + 2.7 + i * 5.3 for i in range(3)], 4.0, 3.8, h, wall="render_grey", door="paint_orange")
    m.box("concrete", -21.0, gx1, 0.0, 0.03, d / 2, d / 2 + 10.0)  # apron and parking
    # The radio mast behind, and the helipad marked on the back yard.
    lattice_mast(m, -17.0, -d / 2 - 4.0, 17.0, 1.2, 0.5)
    m.cbox("beacon_red", -17.0, -d / 2 - 4.0, 0.15, 0.15, 17.0, 17.2)
    m.box("concrete", -21.0, gx1, 0.0, 0.03, -d / 2 - 26.0, -d / 2)
    hx, hz = 8.0, -d / 2 - 13.0
    m.frustum("paint_white", hx, hz, 9.0, 9.0, 0.03, 0.05, seg=16)
    m.frustum("concrete", hx, hz, 8.4, 8.4, 0.05, 0.06, seg=16)
    for sx in (-1, 1):  # the H
        m.box("paint_white", hx + sx * 2.2 - 0.5, hx + sx * 2.2 + 0.5, 0.06, 0.07, hz - 3.0, hz + 3.0)
    m.box("paint_white", hx - 1.7, hx + 1.7, 0.06, 0.07, hz - 0.45, hz + 0.45)


# =============================================================================
# Package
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
api = "1"
kind = ["assets", "lua"]
category = "buildings"
# Day care, schools, universities and polytechnics, courts, prisons, the police and health, fire stations, the post, cemeteries and crematoria, the warning systems of civil protection, and the town hall, libraries, a care home and places of worship as public services (docs/design/SERVICES.md); written by hand, not by this script.
services = ["services/education.lua", "services/higher-education.lua", "services/justice.lua", "services/police.lua", "services/health.lua", "services/fire.lua", "services/post.lua", "services/deathcare.lua", "services/warning.lua", "services/shelters.lua", "services/civic.lua"]
"""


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
        recentre(m)
        check_doors(a["id"], m)
        lo, hi = m.bounds()
        height = hi[1] - max(0.0, lo[1])
        per = height / a["storeys"]
        if per < 2.4 or per > 9.0:
            sys.exit(f"{a['id']}: {a['storeys']} storeys in {height:.1f} m is {per:.1f} m a storey")
        folder = os.path.join(assets_dir, a["id"])
        os.makedirs(folder, exist_ok=True)
        write_glb(m, os.path.join(folder, "model.glb"), a["id"])
        with open(os.path.join(folder, "asset.toml"), "w", encoding="utf-8", newline="\n") as f:
            f.write(asset_toml(a, lo, hi, SCRIPT))
        if listing:
            print(f"{a['id']:24} {hi[0]-lo[0]:6.1f} x {hi[2]-lo[2]:6.1f} x {height:5.1f} m  {m.triangles():6d} tris")
    write_metas(out)
    print(f"{len(PACK['assets'])} service buildings written to {os.path.relpath(out, REPO)}")


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--root", default=os.path.join(REPO, "Assets", "StreamingAssets", "Packages"),
                    help="folder the package folder is written into")
    ap.add_argument("--list", action="store_true", help="print each model's size and triangles")
    args = ap.parse_args()
    write_pack(os.path.join(args.root, PACK_ID), args.list)


if __name__ == "__main__":
    main()
