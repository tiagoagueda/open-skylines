"""Depots per system and the vacuum tube's station, in core.europe-transit (issues #420, #433).

Part of Tools/assets/europe_transit.py, which calls register() with its own
globals (the asset decorator, Mesh and the helpers), so these models are
written into the same package by the same run:

    python3 Tools/assets/europe_transit.py [--list]

Each depot is a whole yard, as core.transport/transport/facilities.toml sizes
it (TransportModelTests keeps the two in step): its front (+Z) is the gate on
the running line, the stabling roads run along X behind it, the maintenance
shed over the first roads at the -X end, a wash at the +X end, a test track
along the back and the offices by the gate. The game lays no track into the
yard (its roads are part of the model); trains are kept there as bays.

- metro-depot-small, metro-depot, metro-depot-large: a metro's surface yard
  for 12, 24 and 48 trains (6, 12 and 16 stabling roads).
- metro-depot-access: the street-level part of an underground depot (#433),
  as big as an underground station's stair head, which it stands in for: the
  access building, a ventilation shaft and the crane hatch the cars are
  lowered through; the caverns are the box dug round the track.
- light-rail-depot: 10 light-rail vehicles; metro-tram-depot: a combined
  site, a metro yard and a tram yard side by side behind a fence, not joined.
- maglev-depot: guideway beams instead of rails, a levitation test stretch.
- tube-depot: pod bays in a sealed hall; tube-station: a vacuum-tube
  station, its four airlocks between the tube and the platform (#420).
"""

ROAD = 5.0        # metres between stabling roads' centres
GAUGE = 1.435


def register(g):
    """Registers this module's assets with europe_transit's asset decorator, g["asset"]."""
    asset = g["asset"]
    recentre_all = g["recentre_all"]

    def rails(m, x0, x1, z):
        for s in (-1, 1):
            m.box("steel", x0, x1, 0.3, 0.45, z + s * GAUGE / 2 - 0.04, z + s * GAUGE / 2 + 0.04)

    def guideway(m, x0, x1, z):
        m.box("concrete_light", x0, x1, 0.3, 1.6, z - 1.4, z + 1.4)
        for s in (-1, 1):
            m.box("paint_silver", x0, x1, 1.6, 1.65, z + s * 1.25 - 0.1, z + s * 1.25 + 0.1)

    def shed(m, x0, x1, z0, z1, h, cladding="paint_teal"):
        m.box(cladding, x0, x1, 0.3, h, z0, z0 + 0.3)
        m.box(cladding, x0, x1, 0.3, h, z1 - 0.3, z1)
        m.box(cladding, x0, x0 + 0.3, h - 2.5, h, z0, z1)        # gable over the open doors
        m.box(cladding, x1 - 0.3, x1, 0.3, h, z0, z1)
        m.gable_roof("zinc", x0 - 0.4, x1 + 0.4, z0 - 0.4, z1 + 0.4, h, 2.5, along="x")
        m.box("glass", x0 + 4, x1 - 4, h + 2.5, h + 3.0, (z0 + z1) / 2 - 1.0, (z0 + z1) / 2 + 1.0)

    def yard(m, L, D, roads, shed_roads, kind="rail", fence=True):
        """A depot yard L x D: the slab, roads along X (rails or guideway beams), the shed, the wash, offices and a test track."""
        hl, hd = L / 2, D / 2
        m.box("gravel", -hl, hl, 0.0, 0.3, -hd, hd)
        m.box("asphalt", -hl, hl, 0.0, 0.31, hd - 10.0, hd)              # the apron by the gate
        z_first = hd - 14.0
        lay = guideway if kind == "maglev" else rails
        for i in range(roads):
            z = z_first - i * ROAD
            lay(m, -hl + 6.0, hl - 6.0, z)
        # The test track along the back, the shed over the first roads, the wash over the last.
        lay(m, -hl + 4.0, hl - 4.0, -hd + 4.0)
        sz1 = z_first + ROAD / 2
        sz0 = z_first - (shed_roads - 0.5) * ROAD
        shed(m, -hl + 8.0, -hl + 8.0 + min(130.0, L * 0.45), sz0, sz1, 10.0)
        wz = z_first - (roads - 1) * ROAD
        for x in (hl - 40.0, hl - 20.0):
            m.box("paint_grey", x - 0.3, x + 0.3, 0.3, 6.0, wz - 3.0, wz + 3.0)
        m.box("paint_grey", hl - 40.3, hl - 19.7, 6.0, 6.5, wz - 3.0, wz + 3.0)    # the wash's frame
        # Offices and staff building by the gate.
        m.box("concrete_light", hl - 30.0, hl - 6.0, 0.3, 9.0, hd - 9.0, hd - 2.0)
        m.box("glass", hl - 29.5, hl - 6.5, 3.0, 8.0, hd - 2.05, hd - 1.95)
        if fence:
            for s in (-1, 1):
                m.box("paint_grey", -hl, hl, 0.3, 2.2, s * hd - (0.05 if s > 0 else -0.05) - 0.02, s * hd - (0.05 if s > 0 else -0.05) + 0.02)

    @asset("metro-depot-small", "Metro depot, small", "A metro's surface yard for 12 trains: six stabling roads 250 m long, a two-road maintenance shed, a wash, a test track along the back and offices by the gate.",
           "transport", jobs=60, depth_m=1.5, icon="warehouse")
    def metro_depot_small(m):
        yard(m, 260.0, 50.0, 6, 2)
        recentre_all(m)

    @asset("metro-depot", "Metro depot", "A metro's surface yard for 24 trains: twelve stabling roads 250 m long, a four-road maintenance shed with pits, a wash, a test track and offices by the gate.",
           "transport", jobs=120, depth_m=1.5, icon="warehouse")
    def metro_depot(m):
        yard(m, 260.0, 80.0, 12, 4)
        recentre_all(m)

    @asset("metro-depot-large", "Metro depot, large", "A metro's surface yard for 48 trains: sixteen stabling roads 370 m long for three trains each, a six-road shed with a lifting road, a wash, a long test track and offices.",
           "transport", jobs=240, depth_m=1.5, icon="warehouse")
    def metro_depot_large(m):
        yard(m, 380.0, 100.0, 16, 6)
        recentre_all(m)

    @asset("metro-depot-access", "Underground depot access", "The street-level part of an underground metro depot: the staff and emergency access building, a ventilation shaft with its louvred head and the crane hatch the cars are lowered through.",
           "transport", jobs=2, depth_m=3.0, icon="warehouse")
    def metro_depot_access(m):
        # As big as an underground station's stair head (4.17 x 9 m), which it stands in for at the street.
        hw, hd = 4.17 / 2, 4.5
        m.box("concrete_light", -hw, hw, 0.0, 4.0, -hd, hd - 3.0)
        m.box("glass", -hw + 0.4, hw - 0.4, 0.3, 3.2, hd - 3.05, hd - 2.95)
        m.box("paint_grey", -hw, hw, 4.0, 4.3, -hd, hd - 3.0)
        m.box("concrete", -hw + 0.3, hw - 0.3, 4.3, 6.0, -hd + 0.3, -hd + 2.5)      # the ventilation shaft
        m.box("paint_grey", -hw + 0.2, hw - 0.2, 6.0, 6.6, -hd + 0.2, -hd + 2.6)    # its louvred head
        m.box("paint_orange", -hw + 0.3, hw - 0.3, 0.0, 0.2, hd - 2.8, hd)          # the crane hatch, closed
        recentre_all(m)

    @asset("light-rail-depot", "Light rail depot", "A light-rail yard for 10 vehicles: five stabling roads, a two-road shed with overhead wire, a wash and offices by the gate.",
           "transport", jobs=50, depth_m=1.5, icon="warehouse")
    def light_rail_depot(m):
        yard(m, 160.0, 45.0, 5, 2)
        recentre_all(m)

    @asset("metro-tram-depot", "Combined metro and tram depot", "A combined site: a metro yard of eight roads and, behind a fence, a tram yard of five roads on street track with its own shed; the two are not joined.",
           "transport", jobs=150, depth_m=1.5, icon="warehouse", transport=dict(tram_bays=10))
    def metro_tram_depot(m):
        yard(m, 260.0, 70.0, 8, 3)
        # The tram yard on the -X half of the back, kept apart by a fence.
        m.box("asphalt", -130.0, -10.0, 0.0, 0.32, -35.0, -22.0)
        m.box("paint_grey", -130.0, -10.0, 0.3, 2.5, -21.6, -21.4)
        for i in range(3):
            rails(m, -126.0, -14.0, -24.0 - i * 4.0)
        recentre_all(m)

    @asset("maglev-depot", "Maglev depot", "A maglev depot: six guideway beams under a maintenance hall, the vehicles on their levitation frames, a levitation test stretch and the operations building.",
           "transport", jobs=60, depth_m=1.5, icon="warehouse")
    def maglev_depot(m):
        yard(m, 220.0, 50.0, 6, 3, kind="maglev")
        recentre_all(m)

    @asset("tube-depot", "Vacuum tube depot", "A vacuum-tube depot: twelve pod bays in a sealed hall, the airlock where pods leave the tube, the vacuum pumps and the control building.",
           "transport", jobs=40, depth_m=1.5, icon="warehouse")
    def tube_depot(m):
        L, D = 140.0, 40.0
        m.box("concrete", -L / 2, L / 2, 0.0, 0.3, -D / 2, D / 2)
        shed(m, -L / 2 + 4.0, L / 2 - 30.0, -D / 2 + 3.0, D / 2 - 8.0, 9.0, cladding="paint_silver")
        for i in range(4):
            m.frustum("paint_grey", L / 2 - 22.0 + i * 5.0, -8.0, 1.5, 1.5, 0.3, 5.0, seg=10)   # the vacuum pumps
        m.box("concrete_light", L / 2 - 26.0, L / 2 - 4.0, 0.3, 8.0, D / 2 - 8.0, D / 2 - 1.0)
        recentre_all(m)

    @asset("tube-station", "Vacuum tube station", "A vacuum-tube station: a glazed hall over the platform, four airlocks between the tube and the platform where the pods dock, and the tube running on at both ends.",
           "transport", jobs=20, depth_m=1.5, icon="train-front")
    def tube_station(m):
        L, D = 60.0, 22.0
        m.box("concrete", -L / 2, L / 2, 0.0, 1.0, -D / 2, D / 2)
        m.box("paving", -L / 2 + 2, L / 2 - 2, 1.0, 1.05, -D / 2 + 2, D / 2 - 6)
        m.box("glass", -L / 2 + 2, L / 2 - 2, 1.05, 8.0, -D / 2 + 2, -D / 2 + 2.2)
        m.box("paint_white", -L / 2 + 1, L / 2 - 1, 8.0, 8.6, -D / 2 + 1, D / 2 - 5)
        for i in range(4):
            x = -L / 2 + 9.0 + i * 14.0
            m.box("paint_silver", x - 2.5, x + 2.5, 1.0, 5.0, D / 2 - 7.0, D / 2 - 4.5)   # an airlock
            m.box("paint_orange", x - 1.0, x + 1.0, 1.05, 3.5, D / 2 - 7.05, D / 2 - 7.0)
        m.box("paint_silver", -L / 2, L / 2, 0.3, 4.3, D / 2 - 4.0, D / 2)                  # the tube along the front
        recentre_all(m)
