"""Low-poly mesh building blocks and a dependency-free glTF 2.0 (.glb) writer.

Every solid is convex and flat-shaded; faces are turned outward automatically
from the solid's centre, so builders never have to think about winding.
Lengths are metres, glTF axes: +Y up, the front faces +Z, width along X.
Used by europe_starter.py; see docs/ASSETS.md.
"""

import json
import math
import struct

# Materials: name -> (r, g, b, metallic, roughness), linear-ish sRGB factors.
MATERIALS = {
    "whitewash": (0.93, 0.92, 0.88, 0.0, 0.9),
    "render_ochre": (0.86, 0.68, 0.42, 0.0, 0.9),
    "render_pink": (0.88, 0.66, 0.60, 0.0, 0.9),
    "render_cream": (0.90, 0.85, 0.72, 0.0, 0.9),
    "render_grey": (0.72, 0.72, 0.70, 0.0, 0.9),
    "render_sage": (0.70, 0.76, 0.66, 0.0, 0.9),
    "terracotta": (0.71, 0.33, 0.20, 0.0, 0.8),
    "roof_red": (0.55, 0.20, 0.16, 0.0, 0.8),
    "slate": (0.28, 0.30, 0.33, 0.0, 0.7),
    "zinc": (0.52, 0.56, 0.58, 0.6, 0.5),
    "copper_green": (0.42, 0.62, 0.55, 0.4, 0.6),
    "brick_red": (0.62, 0.27, 0.19, 0.0, 0.9),
    "brick_brown": (0.42, 0.24, 0.18, 0.0, 0.9),
    "brick_yellow": (0.80, 0.68, 0.45, 0.0, 0.9),
    "falu_red": (0.55, 0.15, 0.11, 0.0, 0.85),
    "timber": (0.55, 0.40, 0.26, 0.0, 0.8),
    "timber_dark": (0.33, 0.23, 0.15, 0.0, 0.8),
    "trim_white": (0.95, 0.95, 0.93, 0.0, 0.6),
    "shutter_blue": (0.18, 0.36, 0.58, 0.0, 0.7),
    "shutter_green": (0.20, 0.40, 0.25, 0.0, 0.7),
    "concrete": (0.66, 0.65, 0.62, 0.0, 0.95),
    "concrete_light": (0.80, 0.79, 0.76, 0.0, 0.95),
    "concrete_dark": (0.45, 0.45, 0.44, 0.0, 0.95),
    "gravel": (0.58, 0.56, 0.52, 0.0, 1.0),
    "window": (0.16, 0.22, 0.28, 0.3, 0.15),
    "glass": (0.45, 0.60, 0.68, 0.3, 0.1),
    "door": (0.30, 0.20, 0.14, 0.0, 0.7),
    "iron": (0.12, 0.13, 0.14, 0.7, 0.5),
    "steel": (0.62, 0.64, 0.66, 0.8, 0.4),
    "aluminium": (0.78, 0.79, 0.80, 0.8, 0.35),
    "green_paint": (0.12, 0.30, 0.20, 0.3, 0.5),
    "red_paint": (0.75, 0.08, 0.07, 0.2, 0.4),
    "bridge_red": (0.70, 0.15, 0.20, 0.3, 0.5),   # the crimson of Lisbon's 25 de Abril bridge
    "light_warm": (1.00, 0.90, 0.74, 0.0, 0.3),   # lamp heads: glow warm at night in the game (light_*)
    "beacon_red": (0.90, 0.06, 0.04, 0.0, 0.3),   # aviation obstruction lights: flash red at night (beacon_*)
    "yellow_paint": (0.90, 0.72, 0.10, 0.2, 0.5),
    "blue_paint": (0.12, 0.30, 0.62, 0.2, 0.5),
    "awning_red": (0.70, 0.16, 0.14, 0.0, 0.8),
    "awning_green": (0.16, 0.42, 0.28, 0.0, 0.8),
    "awning_blue": (0.18, 0.30, 0.52, 0.0, 0.8),
    "insulator": (0.55, 0.36, 0.25, 0.0, 0.3),
    "bark": (0.36, 0.28, 0.20, 0.0, 0.95),
    "bark_plane": (0.62, 0.58, 0.46, 0.0, 0.95),
    "bark_birch": (0.88, 0.87, 0.82, 0.0, 0.9),
    "leaf_green": (0.30, 0.48, 0.20, 0.0, 0.9),
    "leaf_light": (0.46, 0.62, 0.26, 0.0, 0.9),
    "leaf_dark": (0.14, 0.30, 0.16, 0.0, 0.9),
    "leaf_olive": (0.32, 0.40, 0.22, 0.0, 0.9),
    "poster": (0.85, 0.80, 0.62, 0.0, 0.8),
    "solar": (0.10, 0.14, 0.24, 0.5, 0.2),
    # Vehicles.
    "tyre": (0.08, 0.08, 0.09, 0.0, 0.9),
    "paint_white": (0.92, 0.92, 0.90, 0.2, 0.4),
    "paint_silver": (0.70, 0.72, 0.74, 0.7, 0.35),
    "paint_navy": (0.10, 0.16, 0.32, 0.4, 0.4),
    "paint_teal": (0.10, 0.45, 0.48, 0.3, 0.45),
    "paint_orange": (0.92, 0.45, 0.10, 0.2, 0.45),
    "paint_black": (0.07, 0.07, 0.08, 0.4, 0.4),
    "paint_grey": (0.38, 0.40, 0.42, 0.4, 0.45),
    "hull_red": (0.50, 0.10, 0.08, 0.0, 0.7),
    "hull_navy": (0.12, 0.16, 0.26, 0.1, 0.6),
    "deck_green": (0.30, 0.42, 0.32, 0.0, 0.8),
    "rubber": (0.20, 0.20, 0.20, 0.0, 0.9),
    "balloon_red": (0.80, 0.16, 0.12, 0.0, 0.7),
    "balloon_yellow": (0.95, 0.78, 0.18, 0.0, 0.7),
    "wicker": (0.62, 0.46, 0.26, 0.0, 0.9),
    # Car parks and depots.
    "asphalt": (0.17, 0.17, 0.18, 0.0, 0.95),
    "paving": (0.70, 0.66, 0.60, 0.0, 0.95),
    # Utility works (europe_utilities.py).
    "water": (0.16, 0.34, 0.42, 0.0, 0.08),
    "water_dark": (0.20, 0.26, 0.22, 0.0, 0.12),
    "grass": (0.38, 0.52, 0.26, 0.0, 0.95),
    "fence": (0.42, 0.45, 0.46, 0.6, 0.5),
    # Road signs: retroreflective sheeting on aluminium (europe_signs.py).
    "sign_white": (0.94, 0.94, 0.92, 0.0, 0.35),
    "sign_red": (0.76, 0.06, 0.08, 0.0, 0.35),
    "sign_blue": (0.05, 0.27, 0.62, 0.0, 0.35),
    "sign_yellow": (0.98, 0.76, 0.05, 0.0, 0.35),
    "sign_black": (0.05, 0.05, 0.06, 0.0, 0.5),
    "sign_green": (0.05, 0.55, 0.25, 0.0, 0.35),
    "sign_back": (0.62, 0.64, 0.65, 0.7, 0.5),
}


def _sub(a, b):
    return (a[0] - b[0], a[1] - b[1], a[2] - b[2])


def _cross(a, b):
    return (a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0])


def _dot(a, b):
    return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]


def _norm(a):
    length = math.sqrt(_dot(a, a))
    return (a[0] / length, a[1] / length, a[2] / length) if length > 1e-12 else (0.0, 1.0, 0.0)


def _mean(points):
    n = len(points)
    return (sum(p[0] for p in points) / n, sum(p[1] for p in points) / n, sum(p[2] for p in points) / n)


# Decimals kept in the file. math.cos and math.sin can differ in the last bit
# between C runtimes (MSVC, glibc), so every float the writer stores is rounded
# first: the same script then writes the same bytes on every machine, not only
# on every run (issue #440). Rounding, + - * / and sqrt are exact IEEE
# operations, so whatever is computed from rounded values agrees everywhere.
POSITION_DIGITS = 4
NORMAL_DIGITS = 6


def _q(v, digits):
    """v rounded to digits decimals; + 0.0 turns -0.0 into 0.0."""
    return round(v, digits) + 0.0


def _qp(p, digits=POSITION_DIGITS):
    return (_q(p[0], digits), _q(p[1], digits), _q(p[2], digits))


class Mesh:
    """Triangles grouped by material, flat shaded."""

    def __init__(self):
        self.parts = {}  # material -> ([positions], [normals], [indices])
        self.children = []  # (node name, (x, y, z) origin, Mesh): moving parts

    def child(self, name, origin):
        """A moving part: a mesh of its own, drawn about its own origin at
        `origin`, written as a child node called `name` (the game moves nodes
        named wheel..., door+z..., door-z...; see docs/ASSETS.md)."""
        m = Mesh()
        # Rounded like positions: bounds() adds it to the child's points.
        self.children.append((name, _qp(tuple(float(c) for c in origin)), m))
        return m

    def _part(self, mat):
        if mat not in MATERIALS:
            raise KeyError(f"unknown material {mat}")
        return self.parts.setdefault(mat, ([], [], []))

    def face(self, mat, points, centre):
        """A planar convex polygon, turned to face away from centre."""
        # The normal and the winding come from the exact corners; only what is
        # stored is rounded, which drops the last-bit noise of the trigonometry.
        # (Taking the normal from the rounded corners instead turns the
        # normals of millimetre-thin faces by up to half a degree and flips a
        # few faces whose centre test is close to zero: the airship hangar.)
        n = _norm(_cross(_sub(points[1], points[0]), _sub(points[2], points[0])))
        if _dot(n, _sub(_mean(points), centre)) < 0:
            points = list(reversed(points))
            n = (-n[0], -n[1], -n[2])
        n = _qp(n, NORMAL_DIGITS)
        pos, nor, idx = self._part(mat)
        base = len(pos)
        for p in points:
            pos.append(_qp(p))
            nor.append(n)
        for i in range(1, len(points) - 1):
            idx.extend((base, base + i, base + i + 1))

    def solid(self, mat, points, faces):
        """A convex solid from its corner points and faces (lists of point indices)."""
        centre = _mean(points)
        for f in faces:
            self.face(mat, [points[i] for i in f], centre)

    # ---- primitives -------------------------------------------------------

    def box(self, mat, x0, x1, y0, y1, z0, z1):
        p = [(x0, y0, z0), (x1, y0, z0), (x1, y0, z1), (x0, y0, z1),
             (x0, y1, z0), (x1, y1, z0), (x1, y1, z1), (x0, y1, z1)]
        self.solid(mat, p, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])

    def cbox(self, mat, cx, cz, w, d, y0, y1):
        """A box centred on (cx, cz)."""
        self.box(mat, cx - w / 2, cx + w / 2, y0, y1, cz - d / 2, cz + d / 2)

    def frustum(self, mat, cx, cz, r0, r1, y0, y1, seg=8, rz0=None, rz1=None):
        """A cylinder, cone or truncated cone; elliptical when rz is given."""
        rz0 = r0 if rz0 is None else rz0
        rz1 = r1 if rz1 is None else rz1
        p = []
        for i in range(seg):
            a = 2 * math.pi * (i + 0.5) / seg
            p.append((cx + r0 * math.cos(a), y0, cz + rz0 * math.sin(a)))
        apex = r1 <= 1e-6
        if apex:
            p.append((cx, y1, cz))
        else:
            for i in range(seg):
                a = 2 * math.pi * (i + 0.5) / seg
                p.append((cx + r1 * math.cos(a), y1, cz + rz1 * math.sin(a)))
        faces = [tuple(range(seg))]
        if apex:
            faces += [(i, (i + 1) % seg, seg) for i in range(seg)]
        else:
            faces.append(tuple(range(seg, 2 * seg)))
            faces += [(i, (i + 1) % seg, seg + (i + 1) % seg, seg + i) for i in range(seg)]
        self.solid(mat, p, faces)

    def ellipsoid(self, mat, cx, cy, cz, rx, ry, rz, seg=8, rings=5):
        p = [(cx, cy - ry, cz)]
        for r in range(1, rings):
            phi = math.pi * r / rings - math.pi / 2
            for i in range(seg):
                a = 2 * math.pi * (i + 0.5) / seg
                p.append((cx + rx * math.cos(phi) * math.cos(a), cy + ry * math.sin(phi), cz + rz * math.cos(phi) * math.sin(a)))
        top = len(p)
        p.append((cx, cy + ry, cz))

        def ring(r, i):
            return 1 + (r - 1) * seg + (i % seg)

        faces = []
        for i in range(seg):
            faces.append((0, ring(1, i), ring(1, i + 1)))
            faces.append((top, ring(rings - 1, i), ring(rings - 1, i + 1)))
            for r in range(1, rings - 1):
                faces.append((ring(r, i), ring(r, i + 1), ring(r + 1, i + 1), ring(r + 1, i)))
        self.solid(mat, p, faces)

    def beam(self, mat, a, b, t):
        """A square beam t thick from point a to point b."""
        axis = _norm(_sub(b, a))
        helper = (0.0, 1.0, 0.0) if abs(axis[1]) < 0.9 else (1.0, 0.0, 0.0)
        u = _norm(_cross(axis, helper))
        v = _norm(_cross(axis, u))
        h = t / 2
        p = []
        for end in (a, b):
            for su, sv in ((-1, -1), (1, -1), (1, 1), (-1, 1)):
                p.append((end[0] + h * (su * u[0] + sv * v[0]), end[1] + h * (su * u[1] + sv * v[1]), end[2] + h * (su * u[2] + sv * v[2])))
        self.solid(mat, p, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])

    def taper(self, mat, w0, w1, y0, y1, zb0, zb1, zt0, zt1, cx=0.0, cx1=None):
        """A box whose top (w1 wide, zt0..zt1) differs from its bottom (w0 wide, zb0..zb1): cabins, noses, hulls."""
        cx1 = cx if cx1 is None else cx1
        p = [(cx - w0 / 2, y0, zb0), (cx + w0 / 2, y0, zb0), (cx + w0 / 2, y0, zb1), (cx - w0 / 2, y0, zb1),
             (cx1 - w1 / 2, y1, zt0), (cx1 + w1 / 2, y1, zt0), (cx1 + w1 / 2, y1, zt1), (cx1 - w1 / 2, y1, zt1)]
        self.solid(mat, p, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])

    def tube(self, mat, a, b, r0, r1, seg=10):
        """A cylinder or cone between points a and b (radius r0 at a, r1 at b)."""
        axis = _norm(_sub(b, a))
        helper = (0.0, 1.0, 0.0) if abs(axis[1]) < 0.9 else (1.0, 0.0, 0.0)
        u = _norm(_cross(axis, helper))
        v = _norm(_cross(axis, u))
        p = []
        for end, r in ((a, r0), (b, r1)):
            if r <= 1e-6:
                p.append(end)
                continue
            for i in range(seg):
                t = 2 * math.pi * (i + 0.5) / seg
                c, s_ = math.cos(t) * r, math.sin(t) * r
                p.append((end[0] + c * u[0] + s_ * v[0], end[1] + c * u[1] + s_ * v[1], end[2] + c * u[2] + s_ * v[2]))
        if r0 <= 1e-6:
            faces = [tuple(range(1, seg + 1))] + [(0, 1 + i, 1 + (i + 1) % seg) for i in range(seg)]
        elif r1 <= 1e-6:
            faces = [tuple(range(seg))] + [(i, (i + 1) % seg, seg) for i in range(seg)]
        else:
            faces = [tuple(range(seg)), tuple(range(seg, 2 * seg))] + [(i, (i + 1) % seg, seg + (i + 1) % seg, seg + i) for i in range(seg)]
        self.solid(mat, p, faces)

    def wheel(self, mat, x, y, z, r, width, seg=10):
        """A wheel with its axle along X, centred at (x, y, z)."""
        self.tube(mat, (x - width / 2, y, z), (x + width / 2, y, z), r, r, seg)

    def gable_roof(self, mat, x0, x1, z0, z1, y, rise, along="x", hip=0.0):
        """A pitched roof over a rectangle. The ridge runs along X or Z; hip > 0 slopes the ends too."""
        if along == "x":
            zc = (z0 + z1) / 2
            r0, r1 = (x0 + hip, y + rise, zc), (x1 - hip, y + rise, zc)
        else:
            xc = (x0 + x1) / 2
            r0, r1 = (xc, y + rise, z0 + hip), (xc, y + rise, z1 - hip)
        p = [(x0, y, z0), (x1, y, z0), (x1, y, z1), (x0, y, z1), r0, r1]
        if along == "x":
            faces = [(0, 1, 2, 3), (0, 1, 5, 4), (3, 2, 5, 4), (0, 3, 4), (1, 2, 5)]
        else:
            faces = [(0, 1, 2, 3), (0, 3, 5, 4), (1, 2, 5, 4), (0, 1, 4), (3, 2, 5)]
        self.solid(mat, p, faces)

    def pyramid_roof(self, mat, x0, x1, z0, z1, y, rise):
        p = [(x0, y, z0), (x1, y, z0), (x1, y, z1), (x0, y, z1), ((x0 + x1) / 2, y + rise, (z0 + z1) / 2)]
        self.solid(mat, p, [(0, 1, 2, 3), (0, 1, 4), (1, 2, 4), (2, 3, 4), (3, 0, 4)])

    def mansard(self, mat, x0, x1, z0, z1, y, rise, inset):
        """A roof with steep sides up to a flat top inset from the walls."""
        p = [(x0, y, z0), (x1, y, z0), (x1, y, z1), (x0, y, z1),
             (x0 + inset, y + rise, z0 + inset), (x1 - inset, y + rise, z0 + inset),
             (x1 - inset, y + rise, z1 - inset), (x0 + inset, y + rise, z1 - inset)]
        self.solid(mat, p, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])

    # ---- facades ------------------------------------------------------------

    def windows(self, mat, side, half_w, half_d, levels, width, height, spacing, margin=1.0, proud=0.06, frame=None, shutters=None):
        """Rows of windows on one side of a box centred on the origin.

        side: 'front' (+Z), 'back' (-Z), 'left' (-X), 'right' (+X).
        levels: list of sill heights, one per row.
        """
        length = 2 * (half_w if side in ("front", "back") else half_d)
        usable = length - 2 * margin
        count = max(1, int((usable + spacing - width) // spacing))
        start = -((count - 1) * spacing) / 2
        for sill in levels:
            for i in range(count):
                c = start + i * spacing
                self.facade_box(mat, side, half_w, half_d, c - width / 2, c + width / 2, sill, sill + height, proud)
                if frame:
                    self.facade_box(frame, side, half_w, half_d, c - width / 2 - 0.08, c + width / 2 + 0.08, sill - 0.12, sill, proud + 0.04)
                if shutters:
                    self.facade_box(shutters, side, half_w, half_d, c - width / 2 - width / 2, c - width / 2 - 0.02, sill, sill + height, proud + 0.02)
                    self.facade_box(shutters, side, half_w, half_d, c + width / 2 + 0.02, c + width / 2 + width / 2, sill, sill + height, proud + 0.02)

    def facade_box(self, mat, side, half_w, half_d, a0, a1, y0, y1, proud, back=0.02):
        """A thin box on a facade: a0..a1 along the wall (left to right seen from outside)."""
        if side == "front":
            self.box(mat, a0, a1, y0, y1, half_d - back, half_d + proud)
        elif side == "back":
            self.box(mat, -a1, -a0, y0, y1, -half_d - proud, -half_d + back)
        elif side == "right":
            self.box(mat, half_w - back, half_w + proud, y0, y1, -a1, -a0)
        else:
            self.box(mat, -half_w - proud, -half_w + back, y0, y1, a0, a1)

    def triangles(self):
        return sum(len(idx) // 3 for _, _, idx in self.parts.values()) + sum(c.triangles() for _, _, c in self.children)

    def points(self):
        """Every vertex, children moved to their origins."""
        pts = [p for pos, _, _ in self.parts.values() for p in pos]
        for _, o, c in self.children:
            pts.extend((p[0] + o[0], p[1] + o[1], p[2] + o[2]) for p in c.points())
        return pts

    def bounds(self):
        pts = self.points()
        return (tuple(min(p[i] for p in pts) for i in range(3)), tuple(max(p[i] for p in pts) for i in range(3)))


def write_glb(mesh, path, name):
    """Writes the mesh as one node with one primitive per material; its
    moving parts (Mesh.child) as child nodes, identical ones sharing a mesh."""
    bin_data = bytearray()
    views, accessors, materials, meshes = [], [], [], []
    material_index = {}

    def add_view(data, target):
        while len(bin_data) % 4:
            bin_data.append(0)
        views.append({"buffer": 0, "byteOffset": len(bin_data), "byteLength": len(data), "target": target})
        bin_data.extend(data)
        return len(views) - 1

    def all_materials(m):
        found = set(m.parts)
        for _, _, c in m.children:
            found |= all_materials(c)
        return found

    for mat in sorted(all_materials(mesh)):
        r, g, b, metal, rough = MATERIALS[mat]
        material_index[mat] = len(materials)
        materials.append({"name": mat, "pbrMetallicRoughness": {"baseColorFactor": [r, g, b, 1.0], "metallicFactor": metal, "roughnessFactor": rough}})

    def add_mesh(m, mesh_name):
        primitives = []
        for mat in sorted(m.parts):
            pos, nor, idx = m.parts[mat]
            # Again here for what generators add or move themselves (place(),
            # recentre()), some of it turned with cos and sin.
            pos = [_qp(p) for p in pos]
            nor = [_qp(n, NORMAL_DIGITS) for n in nor]
            pv = add_view(b"".join(struct.pack("<3f", *p) for p in pos), 34962)
            nv = add_view(b"".join(struct.pack("<3f", *n) for n in nor), 34962)
            wide = len(pos) > 65535
            iv = add_view(b"".join(struct.pack("<I" if wide else "<H", i) for i in idx), 34963)
            lo = [min(p[k] for p in pos) for k in range(3)]
            hi = [max(p[k] for p in pos) for k in range(3)]
            accessors.append({"bufferView": pv, "componentType": 5126, "count": len(pos), "type": "VEC3", "min": lo, "max": hi})
            accessors.append({"bufferView": nv, "componentType": 5126, "count": len(nor), "type": "VEC3"})
            accessors.append({"bufferView": iv, "componentType": 5125 if wide else 5123, "count": len(idx), "type": "SCALAR"})
            n = len(accessors)
            primitives.append({"attributes": {"POSITION": n - 3, "NORMAL": n - 2}, "indices": n - 1, "material": material_index[mat], "mode": 4})
        meshes.append({"name": mesh_name, "primitives": primitives})
        return len(meshes) - 1

    nodes = [{"name": name}]
    if mesh.parts:
        nodes[0]["mesh"] = add_mesh(mesh, name)
    # Identical moving parts of the same name (every wheel of a size) share one
    # mesh, named after them. Parts of different names never share: a viewer
    # that splits a mesh of several materials into child objects names them
    # after the mesh, so a shared "leg-l" mesh under the "leg-r" node would
    # make that leg move as the left one.
    shared = {}

    def add_children(parent, m):
        kids = []
        for child_name, origin, c in m.children:
            key = (child_name, repr(sorted((k, v) for k, v in c.parts.items())))
            node = {"name": child_name, "translation": [_q(v, POSITION_DIGITS) for v in origin]}
            if c.parts:
                if key not in shared:
                    shared[key] = add_mesh(c, child_name)
                node["mesh"] = shared[key]
            nodes.append(node)
            index = len(nodes) - 1
            kids.append(index)
            add_children(nodes[index], c)
        if kids:
            parent["children"] = kids

    add_children(nodes[0], mesh)

    doc = {
        "asset": {"version": "2.0", "generator": "OpenSkylines Tools/assets (MIT)"},
        "scene": 0,
        "scenes": [{"nodes": [0]}],
        "nodes": nodes,
        "meshes": meshes,
        "materials": materials,
        "accessors": accessors,
        "bufferViews": views,
        "buffers": [{"byteLength": len(bin_data)}],
    }
    while len(bin_data) % 4:
        bin_data.append(0)
    doc["buffers"][0]["byteLength"] = len(bin_data)
    js = json.dumps(doc, separators=(",", ":"), sort_keys=True).encode("utf-8")
    while len(js) % 4:
        js += b" "
    total = 12 + 8 + len(js) + 8 + len(bin_data)
    with open(path, "wb") as f:
        f.write(struct.pack("<III", 0x46546C67, 2, total))
        f.write(struct.pack("<II", len(js), 0x4E4F534A))
        f.write(js)
        f.write(struct.pack("<II", len(bin_data), 0x004E4942))
        f.write(bin_data)
