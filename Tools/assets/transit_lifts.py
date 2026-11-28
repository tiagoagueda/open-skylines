"""Street lifts and funiculars of core.europe-transit: the lift towers, cabins and footbridge, funicular cars and stations.

Part of Tools/assets/europe_transit.py, which calls register() with its own
globals (the asset decorator, Mesh, place, lowpoly and the other helpers), so
these models are written into the same package by the same run:

    python3 Tools/assets/europe_transit.py [--list]

Street lifts (Presentation/Transport/StreetLiftView.cs). A tower stands with
its shaft on the origin and its front (+Z) towards the footbridge, which
leaves the upper landing at +Z. The climb of a placed lift varies, and the
game never scales a model, so each tower is modelled at one climb (the
type's `model_rise` in core.transport/transport/street-lifts.toml, which
must equal TOWER_RISE or PANORAMIC_RISE here): the view puts the upper
landing at the upper street, lets a shorter tower stand in the ground below
it, and draws the legs of a taller one under the model. The shafts are open
frames, so the cabins the view moves up and down them show: two side by
side at x = +-0.45 x the type's width for the iron tower, one in the middle
of the panoramic one, each 2.4 m wide and 2.0 m deep (street-lift-cabin,
its origin on the middle of its floor). The footbridge stub reaches
BRIDGE_STUB beyond the tower's front (depth / 2); the view draws the rest of
the bridge, 3 m wide, its deck 1.2 m deep, its top at the landing floor.

Funiculars (Presentation/Transport/FunicularView.cs). The cars and the
stations are drawn tilted to the track, their +Z uphill, the origin on the
track at rail level (the car's middle, the middle of a station's berth). So
that floors are level on a slope, each compartment's floor and roof slope
down towards +Z in the model, by the design gradient (STREET_GRADIENT,
HILL_GRADIENT; a station's treads the same as its line's car): on a line of that gradient they are level,
the compartments stepping down the hill. The station is the same at both
ends: platforms both sides of a car's berth, stepped, under one canopy; one
for each type (funicular-station-street, funicular-station for the hill).
"""

import math

TOWER_RISE = 30.0       # the iron tower's upper landing above its foot, metres
PANORAMIC_RISE = 20.0   # the panoramic lift's
BRIDGE_STUB = 1.7       # footbridge modelled beyond the tower's front (half its depth), metres
CABIN_W, CABIN_D = 2.4, 2.0

STREET_GRADIENT = 0.18  # funicular.street runs at 6 to 25 %
HILL_GRADIENT = 0.40    # funicular.hill at 8 to 60 %


def prism(m, mat, x0, x1, z0, z1, lo0, lo1, hi0, hi1):
    """A box whose bottom and top are straight lines from z0 to z1: lo0..hi0 high at z0, lo1..hi1 at z1."""
    p = [(x0, lo0, z0), (x1, lo0, z0), (x1, lo1, z1), (x0, lo1, z1),
         (x0, hi0, z0), (x1, hi0, z0), (x1, hi1, z1), (x0, hi1, z1)]
    m.solid(mat, p, [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])


def level(m, mat, x0, x1, z0, z1, a, b, zc, h, grad):
    """A box level in the world on a track of gradient grad: between heights a and b over a line that is h above the rail at zc."""
    y0, y1 = h + grad * (zc - z0), h + grad * (zc - z1)
    prism(m, mat, x0, x1, z0, z1, y0 + a, y1 + a, y0 + b, y1 + b)


def register(g):
    """Registers this module's assets with europe_transit's asset decorator, g["asset"]."""
    asset = g["asset"]
    lamp = g["lamp"]

    # ------------------------------------------------------------ street lifts

    def railing(m, a, b, y, height=1.1, mat="iron", step=1.4):
        """A railing from a to b (x, z) on a floor at y: posts, a top rail and a middle rail."""
        (ax, az), (bx, bz) = a, b
        length = math.hypot(bx - ax, bz - az)
        n = max(1, round(length / step))
        for i in range(n + 1):
            t = i / n
            x, z = ax + (bx - ax) * t, az + (bz - az) * t
            m.box(mat, x - 0.03, x + 0.03, y, y + height, z - 0.03, z + 0.03)
        for h in (height, height * 0.5):
            m.beam(mat, (ax, y + h, az), (bx, y + h, bz), 0.05)

    def lattice_face(m, mat, corner_a, corner_b, levels, t=0.08):
        """X-bracing between two corner columns (x, z), bay by bay between the given heights."""
        (ax, az), (bx, bz) = corner_a, corner_b
        for y0, y1 in zip(levels, levels[1:]):
            m.beam(mat, (ax, y0, az), (bx, y1, bz), t)
            m.beam(mat, (bx, y0, bz), (ax, y1, az), t)
            ym = (y0 + y1) / 2
            m.beam(mat, (ax, ym, az), (bx, ym, bz), t * 0.75)

    def stub(m, top, front, half_depth, width=3.0, deck=1.2):
        """The footbridge from front to BRIDGE_STUB beyond the tower's front (half_depth), its deck top at the landing floor."""
        z1 = half_depth + BRIDGE_STUB
        m.box("paint_grey", -width / 2, width / 2, top - deck, top, front, z1)
        m.box("paving", -width / 2 + 0.1, width / 2 - 0.1, top, top + 0.02, front, z1)
        for x in (-width / 2 + 0.05, width / 2 - 0.05):
            railing(m, (x, front), (x, z1), top, step=0.5)

    @asset("street-lift-tower", "Street lift tower", "A tall wrought-iron lift tower in the style of around 1900, two cabin shafts in open ironwork, pointed arches at the foot, a gallery round the upper landing, a machine room with a lantern on top and the start of the footbridge.",
           "transport", storeys=1, depth_m=1.5, icon="chevrons-up")
    def street_lift_tower(m):
        R = TOWER_RISE
        h = 3.5            # half the type's 7 m width and depth
        top = R + 6.0      # machine room roof (StreetLifts.Headroom)
        c = h - 0.25       # corner columns' centres
        m.box("concrete_light", -h - 0.3, h + 0.3, -0.3, 0.02, -h - 0.3, h + 0.3)   # the foot's paving slab
        for sx in (-1, 1):
            for sz in (-1, 1):
                x, z = sx * c, sz * c
                m.cbox("stair_stone", x, z, 0.9, 0.9, 0.0, 1.0)                   # stone pedestal
                m.cbox("iron", x, z, 0.5, 0.5, 1.0, top)                           # the column
                m.cbox("iron", x, z, 0.7, 0.7, R - 0.4, R)                         # its capital at the landing
        # Guides between the two shafts, front and back.
        for z in (-1.15, 1.15):
            m.cbox("steel", 0.0, z, 0.2, 0.2, 0.0, R + 3.0)
        for x in (-c, c):
            for z in (-1.15, 1.15):
                m.cbox("steel", x * 0.86, z, 0.12, 0.12, 0.0, R + 3.0)
        # Ring girders and the X-bracing of each face.
        bays = 6
        levels = [4.0 + (R - 4.0) * i / bays for i in range(bays + 1)]
        for y in levels:
            m.box("iron", -h, h, y - 0.15, y + 0.15, -h, -h + 0.2)
            m.box("iron", -h, h, y - 0.15, y + 0.15, h - 0.2, h)
            m.box("iron", -h, -h + 0.2, y - 0.15, y + 0.15, -h, h)
            m.box("iron", h - 0.2, h, y - 0.15, y + 0.15, -h, h)
        e = h - 0.1
        for a, b in (((-c, e), (c, e)), ((-c, -e), (c, -e)), ((e, -c), (e, c)), ((-e, -c), (-e, c))):
            lattice_face(m, "iron", a, b, levels)
        # Pointed arches over the foot, on all four sides.
        for s in (-1, 1):
            for x0 in (-c + 0.25, c - 0.25):
                m.beam("iron", (x0, 2.4, s * e), (x0 * 0.45, 3.6, s * e), 0.18)
                m.beam("iron", (x0 * 0.45, 3.6, s * e), (0.0, 3.95, s * e), 0.18)
                m.beam("iron", (s * e, 2.4, x0), (s * e, 3.6, x0 * 0.45), 0.18)
                m.beam("iron", (s * e, 3.6, x0 * 0.45), (s * e, 3.95, 0.0), 0.18)
        # The upper landing: floor in front of and behind the shafts, a gallery outside.
        g_ = 0.7
        m.box("paint_grey", -h, h, R - 0.3, R, 1.15, h)
        m.box("paint_grey", -h, h, R - 0.3, R, -h, -1.15)
        m.box("paint_grey", -h - g_, h + g_, R - 0.3, R, h, h + g_)
        m.box("paint_grey", -h - g_, h + g_, R - 0.3, R, -h - g_, -h)
        m.box("paint_grey", -h - g_, -h, R - 0.3, R, -h, h)
        m.box("paint_grey", h, h + g_, R - 0.3, R, -h, h)
        for y in (R - 0.3,):
            for s in (-1, 1):
                m.beam("iron", (s * c, y - 1.2, c), (s * (h + g_ - 0.1), y, h + g_ - 0.1), 0.12)       # brackets
                m.beam("iron", (s * c, y - 1.2, -c), (s * (h + g_ - 0.1), y, -h - g_ + 0.1), 0.12)
        o = h + g_ - 0.05
        railing(m, (-o, -o), (o, -o), R)
        railing(m, (-o, -o), (-o, o), R)
        railing(m, (o, -o), (o, o), R)
        railing(m, (-o, o), (-1.6, o), R)
        railing(m, (1.6, o), (o, o), R)
        stub(m, R, h + g_, h)
        # Machine room over the landing (the cabins stop 2.8 m below it), and its windows.
        m.box("paint_grey", -h, h, R + 3.0, top - 0.3, -h, h)
        for side in ("front", "back", "left", "right"):
            m.windows("window", side, h, h, [R + 3.7], 0.9, 1.4, 1.75, margin=0.8, frame="trim_white")
        m.box("iron", -h - 0.35, h + 0.35, top - 0.3, top, -h - 0.35, h + 0.35)   # cornice
        # The crown: four pinnacles and a glazed lantern with a spire.
        for sx in (-1, 1):
            for sz in (-1, 1):
                m.frustum("iron", sx * c, sz * c, 0.3, 0.0, top, top + 1.8, seg=4)
        m.frustum("iron", 0.0, 0.0, 1.9, 1.9, top, top + 0.3, seg=8)
        m.frustum("glass", 0.0, 0.0, 1.6, 1.6, top + 0.3, top + 2.4, seg=8)
        for i in range(8):
            a = 2 * math.pi * i / 8
            m.cbox("iron", 1.6 * math.cos(a), 1.6 * math.sin(a), 0.12, 0.12, top + 0.3, top + 2.4)
        m.frustum("zinc", 0.0, 0.0, 2.0, 0.0, top + 2.4, top + 4.2, seg=8)
        m.frustum("iron", 0.0, 0.0, 0.06, 0.02, top + 4.2, top + 5.6, seg=6)
        # A lamp at the foot.
        lamp(m, h + 1.0, -h - 0.2, 0.0, height=4.0)

    @asset("street-lift-panoramic", "Panoramic street lift", "A slim modern lift tower: a steel frame with a glass back for one panoramic cabin, a glazed upper landing under a flat roof, a canopy over the street door and the start of the footbridge.",
           "transport", storeys=1, depth_m=1.5, icon="chevrons-up")
    def street_lift_panoramic(m):
        R = PANORAMIC_RISE
        h = 2.0            # half the type's 4 m width and depth
        c = h - 0.1
        m.box("concrete", -h - 0.3, h + 0.3, -0.3, 0.02, -h - 0.3, h + 0.3)
        for sx in (-1, 1):
            for sz in (-1, 1):
                m.cbox("steel", sx * c, sz * c, 0.2, 0.2, 0.0, R + 3.4)
        # Transoms every 2.5 m, the glass back, rails for the cabin.
        y = 2.5
        while y < R:
            m.box("steel", -h, h, y - 0.06, y + 0.06, -h, -h + 0.12)
            m.box("steel", -h, h, y - 0.06, y + 0.06, h - 0.12, h)
            m.box("steel", -h, -h + 0.12, y - 0.06, y + 0.06, -h, h)
            m.box("steel", h - 0.12, h, y - 0.06, y + 0.06, -h, h)
            y += 2.5
        m.box("glass", -c + 0.1, c - 0.1, 0.1, R + 3.0, -h + 0.03, -h + 0.08)
        for x in (-CABIN_W / 2 - 0.12, CABIN_W / 2 + 0.04):
            m.box("aluminium", x, x + 0.08, 0.0, R + 3.0, -0.1, 0.1)
        # Street door canopy on the back, the way in from the lower street.
        m.box("aluminium", -1.6, 1.6, 2.7, 2.85, -h - 1.2, -h)
        # Upper landing: floor in front of the cabin, glass walls, flat roof and the machine box.
        m.box("concrete", -h, h, R - 0.3, R, CABIN_D / 2 + 0.05, h)
        m.box("glass", -h + 0.05, -h + 0.1, R, R + 3.0, -h, h)
        m.box("glass", h - 0.1, h - 0.05, R, R + 3.0, -h, h)
        m.box("aluminium", -h - 0.4, h + 0.4, R + 3.0, R + 3.35, -h - 0.4, h + 0.4)
        m.box("paint_grey", -1.2, 1.2, R + 3.35, R + 4.4, -1.4, 0.6)
        m.box("steel", -1.6, 1.6, R - 0.35, R - 0.25, -h, h)     # landing beam
        stub(m, R, h, h)
        railing(m, (-h + 0.1, h), (-1.6, h), R)
        railing(m, (1.6, h), (h - 0.1, h), R)

    @asset("street-lift-cabin", "Street lift cabin", "A lift cabin for 24 people, panelled in timber below big windows, with sliding gates at both ends and the hoist's crosshead on the roof.",
           "transport", storeys=1, depth_m=1.0, icon="chevrons-up")
    def street_lift_cabin(m):
        w, d, H = CABIN_W / 2, CABIN_D / 2, 2.6
        m.box("timber_dark", -w, w, 0.0, 0.15, -d, d)                          # floor
        for sx in (-1, 1):
            for sz in (-1, 1):
                m.cbox("steel", sx * (w - 0.04), sz * (d - 0.04), 0.08, 0.08, 0.15, H)
        for s in (-1, 1):
            m.box("timber", *sorted((s * w, s * (w - 0.06))), 0.15, 1.1, -d + 0.08, d - 0.08)          # side panels
            m.box("glass", *sorted((s * (w - 0.01), s * (w - 0.05))), 1.1, H - 0.2, -d + 0.08, d - 0.08)
            m.box("timber", *sorted((s * w, s * (w - 0.06))), H - 0.2, H, -d + 0.08, d - 0.08)
            # Ends: timber and glass beside a sliding gate.
            zs = sorted((s * d, s * (d - 0.06)))
            for x0, x1 in ((-w + 0.08, -0.55), (0.55, w - 0.08)):
                m.box("timber", x0, x1, 0.15, 1.1, *zs)
                m.box("glass", x0, x1, 1.1, H - 0.2, *zs)
            m.box("timber", -0.55, 0.55, H - 0.2, H, *zs)
            m.box("fence", -0.55, 0.55, 0.15, H - 0.2, *sorted((s * (d - 0.01), s * (d - 0.03))))
        m.box("timber_dark", -w - 0.05, w + 0.05, H, H + 0.12, -d - 0.05, d + 0.05)    # roof
        m.box("steel", -w + 0.2, w - 0.2, H + 0.12, H + 0.4, -0.15, 0.15)              # crosshead
        m.frustum("iron", 0.0, 0.0, 0.05, 0.05, H + 0.4, H + 0.7, seg=6)                # rope hitch
        m.box("light_warm", -0.3, 0.3, H - 0.05, H, -0.3, 0.3)                          # ceiling lamp

    # ------------------------------------------------------------ funiculars

    def car_running_gear(m, half_len, gauge, r, axles_at, width):
        """Wheels on the rails, axle boxes and the cable grip under the middle; the frame along the car."""
        for z in axles_at:
            for x in (-gauge / 2, gauge / 2):
                m.wheel("iron", x, r, z, r, 0.12, seg=12)
            m.box("paint_black", -gauge / 2 - 0.2, gauge / 2 + 0.2, r - 0.1, r + 0.22, z - 0.6, z + 0.6)
        m.box("paint_black", -width / 2 + 0.25, width / 2 - 0.25, 2 * r - 0.05, 2 * r + 0.2, -half_len + 0.3, half_len - 0.3)
        m.box("iron", -0.12, 0.12, 0.05, 2 * r, -0.5, 0.5)                            # cable grip

    def compartment(m, z0, z1, h, grad, width, body, band, roof_h=2.3, door=True):
        """One level compartment on a track of gradient grad: floor h above the rail at its middle."""
        zc, w = (z0 + z1) / 2, width / 2
        level(m, body, -w, w, z0, z1, -0.15, 0.95, zc, h, grad)                       # lower panels
        level(m, "glass", -w + 0.05, w - 0.05, z0 + 0.05, z1 - 0.05, 0.95, 1.85, zc, h, grad)
        n = max(1, round((z1 - z0) / 1.1))
        for i in range(n + 1):                                                           # window pillars
            z = z0 + (z1 - z0) * i / n
            za, zb = max(z0, z - 0.06), min(z1, z + 0.06)
            level(m, band, -w, w, za, zb, 0.95, 1.85, zc, h, grad)
        level(m, band, -w, w, z0, z1, 1.85, roof_h - 0.12, zc, h, grad)
        level(m, "paint_grey", -w - 0.06, w + 0.06, z0 - 0.04, z1 + 0.04, roof_h - 0.12, roof_h, zc, h, grad)
        if door:
            for s in (-1, 1):
                xa, xb = sorted((s * w, s * (w + 0.03)))
                level(m, "door", xa, xb, zc - 0.4, zc + 0.4, 0.0, 1.95, zc, h, grad)
        # The skirt down to the frame.
        y0, y1 = h + grad * (zc - z0) - 0.15, h + grad * (zc - z1) - 0.15
        prism(m, "paint_black", -w + 0.1, w - 0.1, z0, z1, 0.55, 0.55, max(y0, 0.6), max(y1, 0.6))

    @asset("funicular-car-street", "Street funicular car", "A small funicular car for a steep street, in two level saloons stepped down the slope, with open platforms at both ends for the brakeman, on 900 mm gauge wheels.",
           "transport", storeys=1, depth_m=1.0, icon="cable-car")
    def funicular_car_street(m):
        L, W, gauge, grad = 8.5, 2.1, 0.9, STREET_GRADIENT
        hl = L / 2
        car_running_gear(m, hl, gauge, 0.3, (-2.7, 2.7), W)
        h = 1.15
        saloons = ((-hl + 0.65, 0.0), (0.0, hl - 0.65))
        for z0, z1 in saloons:
            compartment(m, z0, z1, h, grad, W, "yellow_paint", "paint_white", roof_h=2.25)
        # End platforms, open, with railings and the brakeman's wheel, under the roof carried on.
        for (z0, z1), zc in (((-hl, -hl + 0.65), saloons[0]), ((hl - 0.65, hl), saloons[1])):
            mid = (zc[0] + zc[1]) / 2
            level(m, "timber_dark", -W / 2, W / 2, z0, z1, -0.15, 0.0, mid, h, grad)
            level(m, "paint_grey", -W / 2 - 0.06, W / 2 + 0.06, z0, z1, 2.13, 2.25, mid, h, grad)
            end = z0 if z0 < 0 else z1
            ze = (end - 0.05, end) if end > 0 else (end, end + 0.05)
            level(m, "yellow_paint", -W / 2, W / 2, ze[0], ze[1], 0.0, 1.0, mid, h, grad)
            for x in (-W / 2 + 0.04, W / 2 - 0.04):
                level(m, "iron", x - 0.03, x + 0.03, ze[0], ze[1], 1.0, 2.13, mid, h, grad)
            yb = h + grad * (mid - end)
            m.frustum("iron", 0.0, end - 0.25 if end > 0 else end + 0.25, 0.03, 0.03, yb, yb + 1.0, seg=6)
            m.wheel("iron", 0.0, yb + 1.05, end - 0.25 if end > 0 else end + 0.25, 0.22, 0.04, seg=10)
            m.box("light_warm", -0.15, 0.15, yb + 1.9, yb + 2.05, *(sorted((end, end + (0.04 if end > 0 else -0.04)))))
            prism(m, "paint_black", -W / 2 + 0.1, W / 2 - 0.1, z0, z1, 0.55, 0.55,
                  max(h + grad * (mid - z0) - 0.15, 0.6), max(h + grad * (mid - z1) - 0.15, 0.6))

    @asset("funicular-car-hill", "Hill funicular car", "A hill funicular car for 120 people in five level compartments stepped down the slope, each with doors on both sides, on a steel frame and 1000 mm gauge wheels.",
           "transport", storeys=1, depth_m=1.0, icon="cable-car")
    def funicular_car_hill(m):
        L, W, gauge, grad = 14.0, 2.6, 1.0, HILL_GRADIENT
        hl = L / 2
        car_running_gear(m, hl, gauge, 0.4, (-5.0, 5.0), W)
        n = 5
        c = L / n
        h = 0.9 + grad * c / 2 + 0.15   # the uphill edge of each floor clears the wheels
        for i in range(n):
            z0 = -hl + i * c
            compartment(m, z0, z0 + c, h, grad, W, "red_paint", "paint_white", roof_h=2.35)
        # Lamps at both ends.
        for end in (-hl, hl):
            yb = h + grad * (c / 2) * (1 if end < 0 else -1)
            zs = sorted((end, end + (0.05 if end > 0 else -0.05)))
            for x in (-0.7, 0.7):
                m.box("light_warm", x - 0.12, x + 0.12, yb + 0.5, yb + 0.7, *zs)

    def station(m, L, grad, inner, outer, yp, top, posts, stone):
        """Stepped platforms both sides of a car's berth, L long, treads level on gradient grad, under a canopy top high."""
        steps = round(L)
        t = L / steps
        # Steps down to the ground under the rail, their treads level on the design gradient.
        for s in (-1, 1):
            xa, xb = sorted((s * inner, s * outer))
            ea, eb = sorted((s * inner, s * (inner + 0.3)))
            for i in range(steps):
                z0 = -L / 2 + i * t
                ta, tb = yp + grad * t / 2, yp - grad * t / 2
                prism(m, stone, xa, xb, z0, z0 + t, -0.3, -0.3, ta, tb)
                prism(m, "paint_white", ea, eb, z0, z0 + t, ta, tb, ta + 0.01, tb + 0.01)
            # Railing along the outer edge.
            xr = s * (outer - 0.1)
            for i in range(0, steps + 1, 2):
                z = -L / 2 + i * t
                m.box("iron", xr - 0.03, xr + 0.03, yp - 0.2, yp + 1.1, z - 0.03, z + 0.03)
            m.beam("iron", (xr, yp + 1.1, -L / 2), (xr, yp + 1.1, L / 2), 0.05)
            m.beam("iron", (xr, yp + 0.55, -L / 2), (xr, yp + 0.55, L / 2), 0.05)
        # Canopy on posts that stand upright on a line of the design gradient.
        lean = grad * (top - yp)
        for s in (-1, 1):
            x = s * (outer - 0.3)
            for z in posts:
                m.beam("steel", (x, yp, z - lean / 2), (x, top, z + lean / 2), 0.16)
            m.beam("steel", (x, top, -L / 2 - 0.5), (x, top, L / 2 + 0.5), 0.2)
        m.box("aluminium", -outer - 0.4, outer + 0.4, top + 0.1, top + 0.25, -L / 2 - 0.6, L / 2 + 0.6)
        for z in posts:
            m.box("steel", -outer, outer, top - 0.05, top + 0.1, z + lean / 2 - 0.1, z + lean / 2 + 0.1)
        for s in (-1, 1):
            m.box("light_warm", *sorted((s * (inner + 0.85), s * (inner + 1.15))), top - 0.1, top - 0.05, -L / 2 + 1.0, L / 2 - 1.0)
        # A name board hanging under the canopy at each end.
        for z in (-L / 2 + 0.6, L / 2 - 0.6):
            m.box("sign_blue", -1.0, 1.0, top - 0.75, top - 0.25, z - 0.03, z + 0.03)
            m.box("sign_white", -0.8, 0.8, top - 0.6, top - 0.4, z - 0.04, z + 0.04)

    @asset("funicular-station", "Hill funicular station", "A hill funicular station for either end of the line: stone platforms stepped steeply on both sides of the long car's berth, railings and lamps, under a canopy that follows the slope.",
           "transport", storeys=1, depth_m=1.0, icon="cable-car")
    def funicular_station(m):
        # The 14 m hill car (floors 1.6 m above the rail, 4.5 m tall) on the hill gradient.
        station(m, 16.0, HILL_GRADIENT, 1.45, 3.6, 1.6, 5.4, (-6.0, 0.0, 6.0), "stair_stone")

    @asset("funicular-station-street", "Street funicular stop", "A street funicular stop for either end of the line: stepped pavement platforms on both sides of the small car's berth, railings and lamps, under a light canopy that follows the street.",
           "transport", storeys=1, depth_m=1.0, icon="cable-car")
    def funicular_station_street(m):
        # The 8.5 m street car (floors 1.15 m above the rail, 3.8 m tall) on the street gradient.
        station(m, 10.0, STREET_GRADIENT, 1.2, 3.0, 1.15, 4.5, (-4.0, 0.0, 4.0), "paving")
