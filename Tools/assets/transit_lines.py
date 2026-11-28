"""Cable cars and monorails of core.europe-transit: gondola and tricable cabins, ropeway stations and towers, monorail trains, stations and piers.

Part of Tools/assets/europe_transit.py, which calls register() with its own
globals (the asset decorator, Mesh, place, lowpoly and the other helpers), so
these models are written into the same package by the same run:

    python3 Tools/assets/europe_transit.py [--list]

The cabins and cars are the moving parts the game's RopewayView and
MonorailView draw on the line (type "prop": they are not vehicles the player
buys). Their origin is where they run, not the ground:

- gondola-cabin, tricable-cabin: at the rope grip, the cabin hanging below
  (its floor CABIN_FLOOR under the rope), +Z the way it travels. The hanger
  comes out of the grip on the cabin's right (glTF -X, the game mirrors X),
  the outer side of the right-hand rope it runs on, as real hangers clear the
  tower sheaves; the doors are on that side too, where the platforms are.
- monorail-train-straddle: the middle of a car at the top of the beam; the
  body sits on the beam with its skirts down round it.
- monorail-train-suspended: the middle of a car at the rail, the bogies on
  top and the car hanging below, its hanger and doors on its right.

Their LIVERY material (a neutral grey in the file) is drawn by the views in
the line's colour.
"""

# Every structure is built for its type's figures in core.transport's
# cable-cars.toml and monorails.toml, at a typical height with its origin on
# the ground under it: the views move it up or down so the rope or beam meets
# it, and carry its mast, columns or base on down to the ground as plain boxes
# of the same section (RopewayView and MonorailView list them).

# Cabin floors hang this far under the rope, so a station's platforms are at
# station_rope_height - 4.4 m.
CABIN_FLOOR = 4.4
# Ropeway towers: the rope on their sheaves at the type's tower_height, at its
# rope_gauge; masts of square box section (gondola 1.2 m, tricable 2.4 m).
GONDOLA = dict(rope=6.0, length=36.0, width=14.0, gauge=5.5, tower=20.0, mast=1.2)
TRICABLE = dict(rope=8.0, length=50.0, width=20.0, gauge=7.0, tower=40.0, mast=2.4)
# Monorails: running surface at the type's beam_height_m (straddle 10 m on a
# 1.5 m deep beam, suspended 12 m), beams at beam_gauge_m; station platforms
# at 7.5 m, 3.85 m out from the middle of the line: a straddle car's floor is
# 0.75 m above its beam's top, a suspended car's 4.5 m below its rail.
STRADDLE_RAIL = 10.0
STRADDLE_GAUGE = 4.5
SUSPENDED_RAIL = 12.0
SUSPENDED_GAUGE = 5.0
PIER_COLUMN = 1.6
STATION_FLOOR = 7.5
PLATFORM_EDGE = 3.85
STRADDLE_FLOOR = 0.75
SUSPENDED_FLOOR = 4.5
# The part of a cabin or car the views draw in the line's colour.
LIVERY = "line_livery"


def register(g):
    """Registers this module's assets with europe_transit's asset decorator, g["asset"]."""
    asset = g["asset"]
    lowpoly = g["lowpoly"]
    lowpoly.MATERIALS.setdefault(LIVERY, (0.62, 0.63, 0.65, 0.2, 0.4))
    Mesh = g["Mesh"]
    place = g["place"]
    bench = g["bench"]
    recentre_all = g["recentre_all"]

    def hexa(m, mat, a, b):
        """A convex solid between two parallel faces: a and b are four corners each, in the same order."""
        m.solid(mat, list(a) + list(b), [(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])

    def stairs(m, mat, x0, x1, z_top, z_bottom, top, bottom, steps, slab=0.3):
        """A straight flight from top at z_top down to bottom at z_bottom, each step a block slab thick."""
        run = (z_bottom - z_top) / steps
        rise = (top - bottom) / steps
        for i in range(steps):
            y = top - i * rise
            za, zb = sorted((z_top + i * run, z_top + (i + 1) * run))
            m.box(mat, x0, x1, max(bottom, y - rise - slab), y, za, zb)

    # ------------------------------------------------------------ cabins

    def cabin_body(m, w, d, bottom, top, doors, band="paint_white"):
        """A glazed cabin from bottom to top (its roof), w wide and d long, its doors on the -X face (the cabin's right); its lower body in the line's colour."""
        m.taper(LIVERY, w - 0.4, w, bottom, bottom + 0.3, -(d - 0.4) / 2, (d - 0.4) / 2, -d / 2, d / 2)
        sill, head = bottom + 1.15, top - 0.32
        m.box(LIVERY, -w / 2, w / 2, bottom + 0.3, sill, -d / 2, d / 2)
        m.box("glass", -w / 2 + 0.02, w / 2 - 0.02, sill, head, -d / 2 + 0.02, d / 2 - 0.02)
        for x in (-w / 2, w / 2 - 0.08):
            for z in (-d / 2, d / 2 - 0.08):
                m.box("paint_white", x, x + 0.08, sill, head, z, z + 0.08)   # corner posts
        m.box(band, -w / 2 - 0.01, w / 2 + 0.01, sill - 0.12, sill, -d / 2 - 0.01, d / 2 + 0.01)
        m.taper("paint_grey", w, w - 0.4, head, top, -d / 2, d / 2, -(d - 0.4) / 2, (d - 0.4) / 2)
        # Sliding doors on the right: the seams of the leaves.
        for z in doors:
            m.box("paint_grey", -w / 2 - 0.025, -w / 2 + 0.01, bottom + 0.35, head - 0.05, z - 0.025, z + 0.025)

    @asset("gondola-cabin", "Gondola cabin", "A detachable ten-seat gondola cabin, glazed all round, hanging from its grip on the rope by a curved hanger arm, its sliding doors on the platform side.",
           "prop", depth_m=4.6, icon="cable-car")
    def gondola_cabin(m):
        # The detachable grip clamps the rope at the origin; rollers carry it along the station rails.
        m.box("steel", -0.22, 0.14, -0.22, 0.28, -0.5, 0.5)
        m.box("paint_grey", -0.3, 0.2, 0.28, 0.4, -0.42, 0.42)
        for z in (-0.32, 0.32):
            m.wheel("tyre", -0.36, 0.12, z, 0.13, 0.08, seg=10)
        # The hanger: out to the right, down, and back in over the roof.
        m.tube("steel", (-0.15, -0.1, 0.0), (-0.6, -0.5, 0.0), 0.07, 0.07, seg=8)
        m.tube("steel", (-0.6, -0.5, 0.0), (-0.6, -1.55, 0.0), 0.07, 0.07, seg=8)
        m.tube("steel", (-0.6, -1.55, 0.0), (0.0, -1.95, 0.0), 0.07, 0.07, seg=8)
        m.box("steel", -0.55, 0.55, -2.07, -1.95, -0.3, 0.3)
        cabin_body(m, 2.0, 2.3, -(CABIN_FLOOR + 0.1), -2.07, doors=(-0.6, 0.0, 0.6))

    @asset("tricable-cabin", "Tricable cabin", "A 30-seat tricable cabin, glazed all round, hanging from its carriage of rollers that runs on the track ropes, with wide sliding doors on the platform side.",
           "prop", depth_m=4.6, icon="cable-car")
    def tricable_cabin(m):
        # The carriage: rollers between two side plates riding the track ropes, the grip on the haul rope below.
        L = 4.4
        for s in (-1, 1):
            m.box("steel", *sorted((s * 0.32, s * 0.4)), -0.15, 0.5, -L / 2, L / 2)
        for z in (-1.8, -0.6, 0.6, 1.8):
            for x in (-0.18, 0.18):
                m.wheel("tyre", x, 0.2, z, 0.17, 0.1, seg=10)
        m.taper("paint_grey", 0.9, 0.8, 0.5, 0.78, -L / 2, L / 2, -L / 2 + 0.2, L / 2 - 0.2)
        m.box("steel", -0.3, 0.3, -0.35, -0.15, -0.6, 0.6)
        # Twin hangers out to the right and down to the roof, tied by a crossbar.
        for z in (-0.9, 0.9):
            m.tube("steel", (-0.38, 0.1, z), (-0.95, -0.45, z), 0.09, 0.09, seg=8)
            m.tube("steel", (-0.95, -0.45, z), (-0.95, -1.3, z), 0.09, 0.09, seg=8)
            m.tube("steel", (-0.95, -1.3, z), (-0.1, -1.68, z), 0.09, 0.09, seg=8)
        m.tube("steel", (-0.95, -0.9, -0.9), (-0.95, -0.9, 0.9), 0.06, 0.06, seg=8)
        m.box("steel", -0.7, 0.7, -1.78, -1.66, -1.2, 1.2)
        cabin_body(m, 2.6, 4.2, -(CABIN_FLOOR + 0.1), -1.78, doors=(-0.75, 0.0, 0.75))

    # ------------------------------------------------------------ ropeway structures

    def ropeway_station(m, t, roof_clear, conveyor_y):
        """A terminal built for type t (GONDOLA or TRICABLE): platforms at the cabins' floor either side of their path,
        stairs up at both ends, a roof on steel columns, the bullwheel under it at the -Z end and the machine house on top."""
        L, W, rope = t["length"], t["width"], t["rope"]
        hl, hw, half = L / 2, W / 2, t["gauge"] / 2
        P = rope - CABIN_FLOOR              # platform level, the cabins' floor
        roof = rope + roof_clear
        edge = half + (1.15 if t is GONDOLA else 1.4)      # just clear of the cabins' outer side
        pz = hl - 7.0                       # platforms' half length; the stairs beyond
        m.box("concrete", -hw, hw, 0.0, 0.3, -hl, hl)
        columns = [-hl + 0.5 + i * (L - 1.0) / 4 for i in range(5)]
        for s in (-1, 1):
            x0, x1 = sorted((s * edge, s * (hw - 0.4)))
            m.box("concrete", x0, x1, 0.3, P - 0.1, -pz, pz)
            m.box("paving", x0, x1, P - 0.1, P, -pz, pz)
            m.box("concrete_light", *sorted((s * edge, s * (edge + 0.2))), 0.3, P + 0.01, -pz, pz)   # platform edge
            m.box("tactile_yellow", *sorted((s * (edge + 0.6), s * (edge + 1.0))), P, P + 0.01, -pz, pz)
            sx0, sx1 = sorted((s * (edge + 1.3), s * (hw - 0.5)))
            steps = max(6, round((P - 0.3) / 0.165))
            for e in (-1, 1):
                stairs(m, "stair_stone", sx0, sx1, e * pz, e * (pz + steps * 0.31), P, 0.3, steps)
                m.beam("steel", (s * (edge + 1.25), P + 1.0, e * pz), (s * (edge + 1.25), 1.3, e * (pz + steps * 0.31)), 0.06)   # handrail
            # Glass walls along the platforms, between the columns.
            m.box("glass", *sorted((s * (hw - 0.38), s * (hw - 0.3))), P, roof - 0.2, -hl + 0.5, hl - 0.5)
            for z in columns:
                m.box("steel", *sorted((s * (hw - 0.5), s * hw)), 0.3, roof, z - 0.25, z + 0.25)
            bench_at(m, s * (hw - 1.4), -pz * 0.35, P, s)
            bench_at(m, s * (hw - 1.4), pz * 0.35, P, s)
            # The tyre conveyors that carry the unclipped cabins through, hung from the roof.
            c0, c1 = sorted((s * (half - 0.7), s * (half + 0.7)))
            m.box("steel", c0, c1, rope + conveyor_y, rope + conveyor_y + 0.25, -hl + 8.0, hl - 1.0)
            for z in (-hl + 13.0, -hl + 13.0 + (L - 15.0) / 3, -hl + 13.0 + 2 * (L - 15.0) / 3, hl - 2.0):
                m.box("steel", s * half - 0.1, s * half + 0.1, rope + conveyor_y + 0.25, roof, z - 0.1, z + 0.1)
        # The roof, and the bullwheel under it at the -Z end with its shaft up to the machine house.
        wheel_z = -hl + 4.5
        m.box("zinc", -hw, hw, roof, roof + 0.6, -hl, hl)
        m.box("aluminium", -hw - 0.05, hw + 0.05, roof - 0.25, roof, -hl - 0.05, hl + 0.05)
        m.frustum("steel", 0.0, wheel_z, half - 0.35, half - 0.35, rope + conveyor_y - 0.4, rope + conveyor_y - 0.1, seg=20)
        m.frustum("paint_grey", 0.0, wheel_z, 0.5, 0.5, rope + conveyor_y - 0.1, roof, seg=10)
        top, mx, mz = roof + 0.6, W * 0.3, L * 0.2
        m.box("concrete_light", -mx, mx, top, top + 2.2, -hl, -hl + mz)
        m.box("window", -mx - 0.03, mx + 0.03, top + 0.8, top + 1.7, -hl + 1.0, -hl + mz - 1.0)
        m.box("zinc", -mx - 0.2, mx + 0.2, top + 2.2, top + 2.4, -hl - 0.2, -hl + mz + 0.2)
        recentre_all(m)

    @asset("ropeway-station", "Tricable station", "A tricable gondola terminal: raised platforms either side of the cabins' path under a long roof on steel columns, stairs up at both ends, the bullwheel under the roof and its machine house on top.",
           "transport", depth_m=1.5, icon="cable-car")
    def tricable_station(m):
        ropeway_station(m, TRICABLE, 2.6, 1.45)

    @asset("gondola-station", "Gondola station", "A gondola lift terminal: low platforms either side of the cabins' path under a roof on steel columns, steps up at both ends, the bullwheel under the roof and its machine house on top.",
           "transport", depth_m=1.5, icon="cable-car")
    def gondola_station(m):
        ropeway_station(m, GONDOLA, 2.0, 1.15)

    def bench_at(m, x, z, floor, side):
        """A bench on a platform at x, facing the middle of the line (towards x = 0)."""
        sub = Mesh()
        bench(sub, 0.0, 0.0, floor)
        place(sub, m, x, 0.0, z, -90.0 * side)

    @asset("ropeway-tower", "Gondola tower", "A gondola lift tower: a steel mast of box section with a ladder, a crossarm with a walkway, and a train of four rubber-lined sheaves at each end carrying the rope 20 m up.",
           "transport", depth_m=2.0, icon="cable-car")
    def ropeway_tower(m):
        h, t, half = GONDOLA["tower"], GONDOLA["mast"] / 2, GONDOLA["gauge"] / 2
        arm = h - 1.8
        m.box("paint_grey", -t, t, 0.0, arm - 0.6, -t, t)
        m.box("paint_grey", -t - 0.2, t + 0.2, arm - 0.6, arm, -t - 0.1, t + 0.1)
        for s in (-1, 1):
            m.beam("paint_grey", (s * t, arm - 2.2, 0.0), (s * 2.2, arm, 0.0), 0.25)
        m.box("paint_grey", -half - 0.95, half + 0.95, arm, arm + 0.65, -0.35, 0.35)
        # Walkway along the crossarm with a railing, and the ladder up the mast's +Z face.
        m.box("steel", -half - 0.95, half + 0.95, arm + 0.6, arm + 0.65, 0.35, 1.05)
        m.box("steel", -half - 0.95, half + 0.95, arm + 1.6, arm + 1.65, 1.0, 1.05)
        for x in (-3.5, -1.2, 1.2, 3.5):
            m.box("steel", x - 0.02, x + 0.02, arm + 0.65, arm + 1.6, 1.0, 1.04)
        for x in (-0.22, 0.18):
            m.box("steel", x, x + 0.04, 0.5, arm, t, t + 0.12)
        for s in (-1, 1):
            xc = s * half
            m.box("steel", xc - 0.12, xc + 0.12, arm + 0.65, arm + 1.0, -0.25, 0.25)
            for d in (-0.2, 0.13):
                m.box("steel", xc + d, xc + d + 0.07, arm + 0.95, arm + 1.45, -2.35, 2.35)
            for z in (-1.8, -0.6, 0.6, 1.8):
                m.wheel("tyre", xc, h - 0.34, z, 0.33, 0.12, seg=12)
        recentre_all(m)

    @asset("tricable-tower", "Tricable tower", "A tricable gondola tower: a tall steel mast of box section with a ladder, a wide crossarm with a walkway, and at each end two long saddles for the track ropes 40 m up over a train of sheaves for the haul rope.",
           "transport", depth_m=3.0, icon="cable-car")
    def tricable_tower(m):
        h, t, half = TRICABLE["tower"], TRICABLE["mast"] / 2, TRICABLE["gauge"] / 2
        arm = h - 2.6
        m.box("paint_grey", -t, t, 0.0, arm - 1.0, -t, t)
        m.box("paint_grey", -t - 0.3, t + 0.3, arm - 1.0, arm, -t - 0.2, t + 0.2)
        for s in (-1, 1):
            m.beam("paint_grey", (s * t, arm - 4.0, 0.0), (s * (half - 0.6), arm, 0.0), 0.4)
        m.box("paint_grey", -half - 1.3, half + 1.3, arm, arm + 1.1, -0.8, 0.8)
        # Walkway with a railing on the +Z side, the ladder up the mast.
        m.box("steel", -half - 1.3, half + 1.3, arm + 1.05, arm + 1.1, 0.8, 1.6)
        m.box("steel", -half - 1.3, half + 1.3, arm + 2.05, arm + 2.1, 1.55, 1.6)
        for x in (-4.6, -2.3, 0.0, 2.3, 4.6):
            m.box("steel", x - 0.02, x + 0.02, arm + 1.1, arm + 2.05, 1.55, 1.59)
        for x in (-0.25, 0.21):
            m.box("steel", x, x + 0.04, 0.5, arm, t, t + 0.14)
        for s in (-1, 1):
            xc = s * half
            # Haul rope sheaves in their frame, under the track ropes.
            m.box("steel", xc - 0.2, xc + 0.2, arm + 1.1, arm + 1.5, -0.4, 0.4)
            for d in (-0.22, 0.15):
                m.box("steel", xc + d, xc + d + 0.07, arm + 1.45, arm + 1.85, -1.8, 1.8)
            for z in (-1.2, -0.4, 0.4, 1.2):
                m.wheel("tyre", xc, arm + 1.95, z, 0.26, 0.12, seg=12)
            # The track rope saddles, either side of the haul rope, their tops at the rope.
            for d in (-0.32, 0.32):
                x = xc + d
                m.box("steel", x - 0.08, x + 0.08, arm + 1.1, h - 0.35, -0.3, 0.3)
                m.taper("steel", 0.22, 0.22, h - 0.35, h - 0.02, -1.6, 1.6, -3.2, 3.2, cx=x)
        recentre_all(m)

    # ------------------------------------------------------------ monorail cars

    @asset("monorail-train-straddle", "Straddle monorail car", "A car of a straddle-beam monorail for 95 people, on rubber-tyred bogies astride the beam, its skirts down both sides of it, with three sliding doors a side and rounded ends.",
           "prop", depth_m=1.5, icon="train-front")
    def monorail_straddle(m):
        hw, body, roof = 1.5, 0.6, 3.3
        zb = 6.6     # where the rounded ends start; the car is 15 m over them
        for s in (-1, 1):
            m.box("paint_white", *sorted((s * 0.62, s * hw)), -1.4, body, -7.2, 7.2)                  # skirts round the beam
            m.box("paint_grey", *sorted((s * (hw - 0.02), s * (hw + 0.01))), -1.35, -1.1, -7.2, 7.2)
        m.box("paint_white", -hw, hw, body, 1.6, -zb, zb)
        m.box("glass", -hw + 0.02, hw - 0.02, 1.6, 2.55, -zb + 0.1, zb - 0.1)
        for z in (-6.5, -2.0, 2.0, 6.42):
            m.box("paint_white", -hw, hw, 1.6, 2.55, z, z + 0.08)
        m.box("paint_white", -hw, hw, 2.55, roof, -zb, zb)
        m.box(LIVERY, -hw - 0.01, hw + 0.01, 1.0, 1.55, -zb, zb)
        m.taper("paint_grey", 2 * hw, 2 * hw - 0.6, roof, roof + 0.3, -zb, zb, -zb + 0.3, zb - 0.3)
        for e in (-1, 1):
            z0, z1 = e * zb, e * 7.45
            hexa(m, "paint_white", [(-hw, body, z0), (hw, body, z0), (hw, roof, z0), (-hw, roof, z0)],
                 [(-1.32, body, z1), (1.32, body, z1), (1.22, roof - 0.25, z1), (-1.22, roof - 0.25, z1)])
            m.box("glass", -1.0, 1.0, 1.7, 2.85, *sorted((e * 7.42, e * 7.47)))
            for x in (-1.0, 0.75):
                m.box("light_warm", x, x + 0.25, 1.0, 1.2, *sorted((e * 7.42, e * 7.47)))
            hexa(m, "paint_grey", [(-hw + 0.3, roof, z0), (hw - 0.3, roof, z0), (hw - 0.6, roof + 0.3, e * (zb - 0.3)), (-hw + 0.6, roof + 0.3, e * (zb - 0.3))],
                 [(-1.0, roof - 0.25, z1), (1.0, roof - 0.25, z1), (0.9, roof - 0.1, z1 - e * 0.3), (-0.9, roof - 0.1, z1 - e * 0.3)])
        # Three pairs of sliding doors a side (the platforms are on both sides of a line's two beams).
        for s in (-1, 1):
            for zc in (-4.3, 0.0, 4.3):
                m.box("paint_grey", *sorted((s * hw, s * (hw + 0.02))), body + 0.1, 2.65, zc - 0.68, zc + 0.68)
                m.box("glass", *sorted((s * (hw + 0.02), s * (hw + 0.03))), 1.55, 2.5, zc - 0.6, zc + 0.6)
        # The bogies: running tyres on the beam's top, guide wheels on its sides.
        for zc in (-4.8, 4.8):
            m.box("paint_grey", -0.55, 0.55, 0.02, body, zc - 1.3, zc + 1.3)
            for dz in (-0.75, 0.75):
                for x in (-0.25, 0.25):
                    m.wheel("tyre", x, 0.5, zc + dz, 0.48, 0.3, seg=12)
                for s in (-1, 1):
                    for y in (-0.45, -1.2):
                        m.frustum("tyre", s * 0.72, zc + dz, 0.26, 0.26, y, y + 0.2, seg=10)

    @asset("monorail-train-suspended", "Suspended monorail car", "A car of a suspended monorail for 90 people, hanging from two bogies that run on the rail above it, with two pairs of sliding doors on the platform side.",
           "prop", depth_m=5.0, icon="train-front")
    def monorail_suspended(m):
        hw, zb = 1.2, 5.5
        bottom, floor, roof = -(SUSPENDED_FLOOR + 0.3), -SUSPENDED_FLOOR, -1.85
        m.taper("paint_white", 2 * hw - 0.4, 2 * hw, bottom, floor, -zb + 0.3, zb - 0.3, -zb, zb)
        m.box("paint_white", -hw, hw, floor, floor + 0.85, -zb, zb)
        m.box("glass", -hw + 0.02, hw - 0.02, floor + 0.85, roof - 0.5, -zb + 0.05, zb - 0.05)
        for z in (-5.5, -0.04, 5.42):
            m.box("paint_white", -hw, hw, floor + 0.85, roof - 0.5, z, z + 0.08)
        m.box("paint_white", -hw, hw, roof - 0.5, roof - 0.2, -zb, zb)
        m.box(LIVERY, -hw - 0.01, hw + 0.01, floor + 0.35, floor + 0.8, -zb, zb)
        m.taper("paint_grey", 2 * hw, 2 * hw - 0.4, roof - 0.2, roof, -zb, zb, -zb + 0.2, zb - 0.2)
        for e in (-1, 1):
            z0, z1 = e * zb, e * 6.0
            hexa(m, "paint_white", [(-hw, bottom + 0.15, z0), (hw, bottom + 0.15, z0), (hw, roof, z0), (-hw, roof, z0)],
                 [(-1.0, bottom + 0.35, z1), (1.0, bottom + 0.35, z1), (0.95, roof - 0.15, z1), (-0.95, roof - 0.15, z1)])
            m.box("glass", -0.8, 0.8, floor + 0.85, roof - 0.5, *sorted((e * 5.97, e * 6.02)))
            for x in (-0.85, 0.6):
                m.box("light_warm", x, x + 0.25, floor + 0.3, floor + 0.45, *sorted((e * 5.94, e * 6.0)))
        # Doors on the right (glTF -X), the outer side where the platform is.
        for zc in (-2.6, 2.6):
            m.box("paint_grey", -hw - 0.02, -hw, floor + 0.05, roof - 0.35, zc - 0.7, zc + 0.7)
            m.box("glass", -hw - 0.03, -hw - 0.02, floor + 0.9, roof - 0.55, zc - 0.62, zc + 0.62)
        # Bogies on the rail, their hangers down the right of the beam and in over the roof.
        for zc in (-4.0, 4.0):
            m.box("paint_grey", -0.3, 0.3, 0.25, 0.85, zc - 1.0, zc + 1.0)
            for dz in (-0.6, 0.6):
                m.wheel("steel", 0.0, 0.42, zc + dz, 0.42, 0.16, seg=12)
            m.box("paint_grey", -0.8, -0.3, 0.3, 0.8, zc - 0.6, zc + 0.6)
            m.tube("steel", (-0.75, 0.4, zc), (-1.05, 0.0, zc), 0.11, 0.11, seg=8)
            m.tube("steel", (-1.05, 0.0, zc), (-1.05, -1.45, zc), 0.11, 0.11, seg=8)
            m.tube("steel", (-1.05, -1.45, zc), (-0.2, -1.8, zc), 0.11, 0.11, seg=8)
            m.box("steel", -0.6, 0.6, roof, roof + 0.08, zc - 0.5, zc + 0.5)

    # ------------------------------------------------------------ monorail structures

    def mono_station(m, L, W, col_x, col_z, straddle):
        """An elevated station: side platforms at STATION_FLOOR either side of the line's two beams, stairs down at the +Z
        end and a lift at the -Z end of each, a canopy on steel columns; straddle beams sit on T-supports in the middle,
        suspended beams hang from the canopy's trusses."""
        hl, hw = L / 2, W / 2
        F = STATION_FLOOR
        canopy = F + 6.0
        zt = hl - 15.0                      # where the stairs leave the platform
        for s in (-1, 1):
            edge = s * PLATFORM_EDGE
            sx0, sx1 = sorted((s * (hw - 1.35), s * (hw - 0.05)))
            # The platform, narrower where its stairs go down at the +Z end.
            m.box("concrete", *sorted((edge, s * hw)), F - 0.8, F - 0.05, -hl, zt)
            m.box("paving", *sorted((edge, s * hw)), F - 0.05, F, -hl, zt)
            m.box("concrete", *sorted((edge, s * (hw - 1.45))), F - 0.8, F - 0.05, zt, hl)
            m.box("paving", *sorted((edge, s * (hw - 1.45))), F - 0.05, F, zt, hl)
            m.box("concrete_light", *sorted((edge, s * (PLATFORM_EDGE + 0.25))), F - 0.8, F + 0.01, -hl, hl)
            m.box("tactile_yellow", *sorted((s * (PLATFORM_EDGE + 0.5), s * (PLATFORM_EDGE + 0.9))), F, F + 0.01, -hl, hl)
            # Girders and columns under it, columns and trusses of the canopy over it.
            for z in col_z:
                m.box("concrete", *sorted((s * (PLATFORM_EDGE + 0.1), s * (hw - 0.1))), F - 1.6, F - 0.8, z - 0.5, z + 0.5)
                m.box("concrete", s * col_x - 0.5, s * col_x + 0.5, 0.0, F - 1.6, z - 0.5, z + 0.5)
                m.box("steel", *sorted((s * (hw - 0.55), s * (hw - 0.25))), F, canopy, z - 0.15, z + 0.15)
            # Stairs to the street, a lift, a glass balustrade between.
            stairs(m, "stair_stone", sx0, sx1, zt, hl - 1.0, F, 0.0, 40)
            m.box("paving", sx0, sx1, 0.0, 0.1, hl - 1.0, hl)
            m.beam("steel", (s * (hw - 1.4), F + 1.0, zt), (s * (hw - 1.4), 1.0, hl - 1.0), 0.06)
            m.box("glass", *sorted((s * (hw - 0.1), s * hw)), F, F + 1.1, -hl + 2.2, zt)
            lx0, lx1 = sorted((s * (hw - 1.9), s * (hw - 0.1)))
            m.box("glass", lx0, lx1, 0.0, F + 2.8, -hl + 0.2, -hl + 2.0)
            m.box("steel", lx0 - 0.1, lx1 + 0.1, F + 2.8, F + 3.1, -hl + 0.1, -hl + 2.1)
            for x in (lx0 + 0.05, lx1 - 0.05):
                for z in (-hl + 0.15, -hl + 2.0):
                    m.box("steel", x - 0.05, x + 0.05, 0.0, F + 2.8, z - 0.05, z + 0.05)
            for z in (-hl * 0.35, hl * 0.2):
                bench_at(m, s * (PLATFORM_EDGE + 2.0 + (hw - PLATFORM_EDGE - 3.5) * 0.5), z, F, s)
        for z in col_z:
            m.box("steel", -hw, hw, canopy - 0.4, canopy, z - 0.15, z + 0.15)                   # roof trusses
        if straddle:
            # T-supports in the middle of the line for the straddle beams through the station.
            beam_bottom = F - STRADDLE_FLOOR - 1.5
            for z in (-20.0, 0.0, 20.0):
                m.box("concrete", -0.6, 0.6, 0.0, beam_bottom - 0.8, z - 0.6, z + 0.6)
                m.box("concrete", -3.2, 3.2, beam_bottom - 0.8, beam_bottom, z - 0.6, z + 0.6)
        else:
            # Hangers from the trusses down the inner sides of the suspended beams, clear of the bogies on top.
            rail = F + SUSPENDED_FLOOR
            for z in col_z:
                for s in (-1, 1):
                    x = s * (SUSPENDED_GAUGE / 2 - 0.6)
                    m.box("steel", x - 0.1, x + 0.1, rail - 0.75, canopy - 0.4, z - 0.15, z + 0.15)
        # The canopy, with a rooflight over the beams.
        m.box("aluminium", -hw - 0.3, hw + 0.3, canopy, canopy + 0.5, -hl - 0.3, hl + 0.3)
        m.box("glass", -3.0, 3.0, canopy + 0.5, canopy + 0.55, -hl + 1.0, hl - 1.0)
        recentre_all(m)

    @asset("monorail-station", "Straddle monorail station", "An elevated station of a straddle-beam monorail: side platforms 7.5 m up either side of the two beams, which sit on supports between them, a long canopy on steel columns, stairs and a glass lift at the ends of each platform.",
           "transport", storeys=2, depth_m=1.5, icon="train-front")
    def monorail_station(m):
        mono_station(m, 70.0, 18.0, 6.4, (-30.0, -15.0, 0.0, 15.0, 30.0), straddle=True)

    @asset("monorail-station-suspended", "Suspended monorail station", "An elevated station of a suspended monorail: side platforms 7.5 m up either side of the cars, the two beams hung from the canopy's trusses above them, stairs and a glass lift at the ends of each platform.",
           "transport", storeys=2, depth_m=1.5, icon="train-front")
    def monorail_station_suspended(m):
        mono_station(m, 40.0, 14.0, 4.9, (-15.0, -5.0, 5.0, 15.0), straddle=False)

    @asset("monorail-pier", "Straddle monorail pier", "A concrete pier of a straddle-beam monorail: a square column and a haunched crosshead with bearings for the two beams, 8.5 m to the beam seats.",
           "transport", depth_m=2.0, icon="train-front")
    def monorail_pier(m):
        c = PIER_COLUMN / 2
        seat = STRADDLE_RAIL - 1.5
        head = seat - 0.1
        m.box("concrete", -c, c, 0.0, head - 2.1, -c, c)
        m.taper("concrete", PIER_COLUMN, 6.6, head - 2.1, head - 0.7, -c, c, -c, c)
        m.box("concrete", -3.3, 3.3, head - 0.7, head, -c, c)
        for s in (-1, 1):
            xc = s * STRADDLE_GAUGE / 2
            m.box("steel", xc - 0.45, xc + 0.45, head, seat, -0.5, 0.5)
        recentre_all(m)

    @asset("monorail-pier-suspended", "Suspended monorail pier", "A steel portal of a suspended monorail: two legs either side of the cars and a box girder across over the line, with hangers down the inner sides of the two beams below it.",
           "transport", depth_m=2.0, icon="train-front")
    def monorail_pier_suspended(m):
        rail, half = SUSPENDED_RAIL, SUSPENDED_GAUGE / 2
        top = rail + 2.0                    # the girder clears the bogies running on the rails
        leg = half + 1.9                    # clear of the cars' outer sides and hangers
        for s in (-1, 1):
            m.taper("paint_grey", 0.8, 0.8, 0.0, top - 0.9, -0.5, 0.5, -0.4, 0.4, cx=s * leg)
            m.beam("paint_grey", (s * leg, top - 2.2, 0.0), (s * (leg - 1.0), top - 0.9, 0.0), 0.3)
            x = s * (half - 0.6)
            m.box("paint_grey", x - 0.1, x + 0.1, rail - 0.75, top - 0.9, -0.3, 0.3)          # hangers
        m.box("paint_grey", -leg - 0.4, leg + 0.4, top - 0.9, top, -0.45, 0.45)
        recentre_all(m)
