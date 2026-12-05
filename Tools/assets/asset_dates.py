"""When each of the base game's generic assets existed: the `available` and
`discontinued` keys of asset.toml (docs/ASSETS.md), shared by every
core.europe-* generator so regenerating keeps them.

Nothing here copies a real make or model, so the dates are those of the
kind of thing each model is: the year the first of its type appeared in
Europe (a low-floor tram, a battery midibus, a Haussmann block), and, for a
type that is no longer made or built, the year that stopped. A year is
enough; these are generic. Left out: things that are not made (trees,
people, ponds) and the timeless (a bench, a fountain).

The game starts on 1 January 2026 by default (GameCalendar.DefaultStartMs).
Only styles that are truly gone are discontinued, and only where a current
one fills the same place, so a new game still grows every zone, fills every
place in a row (corners, ends, middles) and can buy a vehicle in every role.
Landmarks and heritage services are never discontinued: a city places them
as it finds them. The metre-gauge hill tram has no end date, as it is the
only vehicle for metre-gauge lines.
"""

# id: (available, discontinued or None). Left-hand traffic versions ("-lh") share their base's dates.
DATES = {
    # --- core.europe-starter -----------------------------------------------
    "advertising-column": ("1855", None),       # Litfass, Berlin
    "bollard": ("1850", None),
    "bus-depot": ("1960", None),
    "bus-shelter": ("1960", None),
    "bus-stop-pole": ("1930", None),
    "canal-house": ("1600", "1800"),            # Amsterdam's canal houses, 17th-18th c.
    "compact-substation": ("1960", None),
    "cycle-stands": ("1970", None),
    "distribution-pole": ("1900", None),
    "high-street-shops": ("1880", None),
    "light-industrial-unit": ("1970", None),
    "litter-bin": ("1950", None),
    "mediterranean-apartments": ("1950", None),
    "multi-storey-car-park": ("1955", None),
    "neighbourhood-supermarket": ("1960", None),
    "nordic-apartments": ("2000", None),
    "nordic-wooden-house": ("1800", None),
    "office-block": ("1955", None),
    "perimeter-block": ("1860", "1914"),        # Gruenderzeit blocks, until the First World War
    "pillar-box": ("1879", None),               # the round British pillar box
    "pumping-station": ("1870", None),
    "pylon-132kv": ("1928", None),              # the British 132 kV grid
    "pylon-400kv": ("1952", None),              # the first 380 kV line, Sweden
    "recycling-bins": ("1977", None),           # bottle banks
    "slab-block": ("1955", "1990"),             # prefabricated slabs, 1950s to 1980s
    "steep-roof-house": ("1900", None),
    "street-lamp-column": ("2010", None),       # LED heads
    "street-lamp-heritage": ("1850", None),
    "substation": ("1930", None),
    "surface-car-park": ("1950", None),
    "terraced-houses": ("1850", "1939"),        # Victorian and Edwardian terraces
    "tram-depot": ("1900", None),
    "underground-car-park": ("1960", None),
    "water-tower": ("1920", None),              # concrete water towers
    "whitewashed-townhouse": ("1800", None),

    # --- core.europe-blocks ------------------------------------------------
    "corner-shops-left": ("1880", None),         # commercial corner, shops on both street fronts
    "corner-shops-right": ("1880", None),
    "shopfront-end-left": ("1880", None),        # commercial row end, shopfront with a windowed gable
    "shopfront-end-right": ("1880", None),
    "shop-terrace-end-left": ("1880", None),    # town-centre row end: shop below, flats above
    "shop-terrace-end-right": ("1880", None),
    "corner-block-left": ("1860", None),        # Cerda's chamfered corners, Barcelona
    "corner-block-right": ("1860", None),
    "corner-pub-left": ("1830", "1939"),
    "corner-pub-right": ("1830", "1939"),
    "corner-shop-left": ("1850", None),
    "corner-shop-right": ("1850", None),
    "midrise-shops-12": ("1880", None),
    "midrise-shops-18": ("1950", None),         # post-war yellow brick
    "semi-detached-1930s": ("1919", "1939"),    # the inter-war suburb
    "semi-detached-mediterranean": ("1950", None),
    "terrace-brick-end-left": ("1850", None),   # the ends and middles of rows stay current
    "terrace-brick-end-right": ("1850", None),
    "terrace-brick-middle": ("1850", None),
    "terrace-flemish-end-left": ("1550", "1750"),  # stepped gables, Bruges to Amsterdam
    "terrace-flemish-end-right": ("1550", "1750"),
    "terrace-flemish-middle": ("1550", "1750"),
    "terrace-lisbon": ("1850", None),           # azulejo fronts

    # --- core.europe-city and core.europe-construction ----------------------
    "tower-crane": ("1950", None),               # top-slewing tower cranes on post-war sites
    "alpine-chalet": ("1800", None),
    "business-park-offices": ("1985", None),
    "corner-cafe": ("1900", None),
    "courtyard-block": ("1860", None),
    "department-store": ("1890", None),
    "farmhouse": ("1700", None),
    "fire-station": ("1950", None),
    "georgian-townhouse": ("1714", "1837"),     # Georgian, George I to William IV
    "glasshouse": ("1960", None),               # Venlo glasshouses
    "grain-silos": ("1900", None),
    "haussmann-block": ("1853", "1914"),        # Haussmann's Paris to the Belle Epoque
    "health-centre": ("1970", None),
    "hospital": ("1960", None),
    "hotel": ("1960", None),
    "kindergarten": ("1960", None),
    "kiosk": ("1860", None),
    "logistics-warehouse": ("1980", None),
    "market-hall": ("1850", "1914"),            # iron and glass market halls
    "office-tower": ("1970", None),
    "office-villa": ("1960", None),
    "parish-church": ("1100", None),
    "petrol-station": ("1950", None),
    "picnic-table": ("1950", None),
    "planter": ("1970", None),
    "playground": ("1900", None),
    "point-tower": ("1950", None),
    "police-station": ("1950", None),
    "polykatoikia": ("1950", None),
    "primary-school": ("1950", None),
    "public-library": ("1990", None),
    "rowhouses-brick": ("1950", None),
    "sawtooth-factory": ("1880", "1960"),       # north-light sheds, before steel portal frames
    "semi-detached-houses": ("1920", None),
    "sports-hall": ("1965", None),
    "statue": ("1800", None),
    "timber-apartments": ("2009", None),        # cross-laminated timber flats
    "timber-barn": ("1800", None),
    "town-hall": ("1900", None),
    "traffic-signal": ("1950", None),           # three aspects and a push button
    "workshop": ("1900", None),
    "brick-pallets": ("1950", None),
    "demolition-excavator": ("1985", None),
    "excavator": ("1960", None),                # hydraulic tracked excavators
    "mixer-lorry": ("1970", None),
    "mobile-crane": ("1976", None),             # all-terrain cranes
    "rebar-stack": ("1950", None),
    "site-cabin": ("1960", None),
    "site-toilet": ("1970", None),
    "skip": ("1960", None),

    # --- core.europe-landmarks (never discontinued) --------------------------
    "baroque-palace": ("1680", None),
    "clock-tower": ("1850", None),
    "football-stadium": ("1990", None),         # roofed all-seater stadiums
    "gothic-cathedral": ("1140", None),
    "headland-lighthouse": ("1850", None),
    "hilltop-castle": ("1000", None),
    "opera-house": ("1860", None),
    "romanesque-church": ("1000", None),
    "ruined-abbey": ("1540", None),             # the dissolution of the monasteries
    "tower-windmill": ("1750", None),
    "town-hall-belfry": ("1300", None),
    "town-walls-gate": ("1100", None),
    "triumphal-arch": ("1791", None),
    "war-memorial": ("1919", None),

    # --- core.europe-services ------------------------------------------------
    "crematorium": ("1876", None),               # Milan, the first modern crematorium in Europe
    "emergency-shelter": ("1938", None),         # public air-raid and civil defence shelters
    "warning-siren": ("1930", None),             # electric motor sirens
    "river-gauge": ("1900", None),
    "fire-watch-camera": ("2005", None),         # automatic wildfire cameras
    "seismic-station": ("1960", None),
    "tide-gauge": ("1850", None),
    "weather-radar": ("1960", None),
    "civil-protection-centre": ("1970", None),
    "campus-research-block": ("1990", None),
    "care-home": ("1970", None),
    "cemetery": ("1800", None),
    "courthouse": ("1800", None),
    "fire-station-large": ("1960", None),
    "fire-station-small": ("1950", None),
    "heliport": ("1970", None),                 # air ambulance bases (Christoph 1, Munich, 1970)
    "medical-clinic": ("1980", None),
    "modern-church": ("1950", None),
    "mosque": ("1960", None),
    "pharmacy": ("1960", None),
    "police-headquarters": ("1970", None),
    "police-heliport": ("1970", None),
    "police-post": ("1950", None),
    "post-office": ("1900", None),
    "prison": ("1850", None),
    "secondary-school": ("1960", None),
    "small-chapel": ("1500", None),
    "synagogue": ("1850", None),
    "university-faculty": ("1960", None),

    # --- core.europe-workplaces ------------------------------------------------
    "mine-headframe": ("1880", None),            # steel pithead frames
    "oil-pumpjack": ("1925", None),              # beam pumps on onshore fields
    "refinery": ("1950", None),
    "steel-mill": ("1970", None),                # electric arc furnace steelworks
    "chemical-plant": ("1950", None),
    "paper-mill": ("1900", None),
    "textile-mill": ("1960", None),              # modern single-storey mills
    "car-plant": ("1960", None),
    "sawmill": ("1950", None),
    "brickworks": ("1950", None),                # tunnel-kiln brickworks by a clay pit
    "livestock-sheds": ("1960", None),           # open-sided cattle sheds
    "cafe-row": ("1900", None),
    "concrete-plant": ("1950", None),
    "covered-market": ("1955", None),           # folded concrete shells
    "coworking-warehouse": ("2005", None),
    "dairy-farm": ("1970", None),               # free-stall barns
    "ev-charging-hub": ("2015", None),
    "factory-chimneys": ("1850", "1960"),
    "food-plant": ("1950", None),
    "garden-centre": ("1960", None),
    "harbour-warehouses": ("1850", "1930"),
    "hotel-midrise": ("1960", None),
    "hotel-small": ("1900", None),
    "office-headquarters": ("1995", None),
    "office-midrise": ("1960", None),
    "office-small": ("1900", None),
    "olive-mill": ("1800", None),
    "orchard-packhouse": ("1950", None),
    "polytunnels": ("1970", None),
    "quarry-plant": ("1950", None),
    "retail-park-unit": ("1980", None),
    "service-station": ("1960", None),
    "supermarket": ("1960", None),
    "vineyard-winery": ("1800", None),
    "warehouse-large": ("1980", None),
    "warehouse-medium": ("1970", None),
    "warehouse-small": ("1970", None),

    # --- core.europe-vehicles ----------------------------------------------
    "cruise-ship-expedition": ("1990", None),
    "cruise-ship-small": ("1970", None),
    "cruise-ship-midsize": ("1980", None),
    "cruise-ship": ("1995", None),
    "cruise-ship-mega": ("2009", None),          # ships of over 200 000 gross tons
    "passenger-catamaran": ("1990", None),       # high-speed passenger catamarans
    "hearse": ("1950", None),
    "police-helicopter": ("1970", None),
    "airship": ("1997", None),                   # semi-rigid tourist airships
    "motor-launch": ("1920", None),
    "sailing-yacht": ("1900", None),
    "river-barge": ("1950", None),               # motor barges of the European waterways
    "harbour-tug": ("1950", None),
    "tank-lorry": ("1960", None),
    "hatchback": ("1965", None),
    "saloon": ("1946", None),
    "estate": ("2012", None),                   # battery-electric
    "taxi": ("2000", None),                     # hybrid
    "police-car": ("1985", None),
    "panel-van": ("1995", None),                # 3.5 t high-roof vans
    "rigid-lorry": ("1970", None),
    "articulated-lorry": ("1989", None),        # 40 t at 16.5 m
    "city-bus": ("1989", None),                 # low-floor
    "articulated-bus": ("2006", None),          # diesel hybrid
    "electric-midibus": ("2013", None),
    "electric-minibus": ("2015", None),
    "trolleybus": ("2014", None),               # with a battery for wire-free stretches
    "coach": ("1980", None),
    "articulated-trolleybus": ("2008", None),    # low-floor, with a battery for wire-free stretches
    "double-deck-coach": ("1985", None),
    "fire-engine": ("1975", None),
    "ambulance": ("1995", None),
    "refuse-truck": ("1995", None),             # gas-powered
    "bicycle": ("1890", None),
    "motorcycle": ("1950", None),
    "heritage-tram": ("1895", "1930"),          # two-axle trolley-pole cars
    "heritage-streetcar": ("1925", "1960"),     # bogie streetcars
    "hill-tram": ("1901", None),
    "tram": ("1990", None),                     # 100 % low-floor
    "metro-car": ("1970", None),
    "commuter-train-car": ("1980", None),
    "high-speed-power-car": ("2000", None),     # 320 km/h
    "high-speed-coach": ("2000", None),
    "electric-locomotive": ("1996", None),
    "container-wagon": ("1985", None),
    "tank-wagon": ("1950", None),
    "hopper-wagon": ("1950", None),
    "ro-pax-ferry": ("1980", None),
    "container-feeder": ("1975", None),
    "fishing-trawler": ("1960", None),          # stern trawlers
    "narrow-body-airliner": ("1988", None),
    "regional-turboprop": ("1989", None),
    "helicopter": ("1970", None),
    "hot-air-balloon": ("1960", None),
    "biarticulated-bus": ("1990", None),        # double-articulated buses on busways (#421)
    "autonomous-shuttle": ("2016", None),       # self-driving shuttles in service trials (#423)
    "robotaxi": ("2018", None),                 # paid driverless rides (#423)
    "oil-tanker": ("1950", None),               # product tankers (#428)
    "lng-carrier": ("1964", None),              # the first LNG trades (#428)
    "river-tank-barge": ("1955", None),         # motor tank barges (#428)
    "evtol-air-taxi": ("2026", None),           # electric air taxis (#425)

    # --- core.europe-transit ----------------------------------------------------
    "tricable-tower": ("1991", None),
    "gondola-station": ("1975", None),
    "monorail-pier-suspended": ("1901", None),
    "monorail-station-suspended": ("1901", None),
    "funicular-station-street": ("1885", None),
    "street-lift-tower": ("1900", None),         # iron street lifts, as in Lisbon
    "street-lift-cabin": ("1900", None),
    "street-lift-panoramic": ("2000", None),     # glass panoramic lifts
    "gondola-cabin": ("1975", None),             # detachable gondolas
    "tricable-cabin": ("1991", None),            # tricable gondolas
    "ropeway-station": ("1975", None),
    "ropeway-tower": ("1975", None),
    "chairlift-chair": ("1936", None),           # Sun Valley's first chairlift (#426)
    "chairlift-chair-bubble": ("1985", None),    # detachable chairlifts with bubbles
    "tbar-hanger": ("1934", None),               # Davos's first T-bar
    "ski-lift-tower": ("1934", None),
    "chairlift-station": ("1936", None),
    "tbar-station": ("1934", None),
    "snowmaking-station": ("1980", None),        # fan snow guns on alpine runs (#426)
    "metro-depot-small": ("1900", None),         # depots per system (#433)
    "metro-depot": ("1900", None),
    "metro-depot-large": ("1900", None),
    "metro-depot-access": ("1970", None),
    "light-rail-depot": ("1978", None),
    "metro-tram-depot": ("1990", None),
    "maglev-depot": ("2004", None),              # future rail (#420)
    "tube-depot": ("2020", None),               # built ahead of the pods (2045): the vehicles date the lines
    "tube-station": ("2020", None),
    "funicular-car-street": ("1885", None),
    "funicular-car-hill": ("1880", None),
    "funicular-station": ("1880", None),
    "monorail-train-straddle": ("1960", None),   # straddle-beam monorails
    "monorail-train-suspended": ("1901", None),  # Wuppertal
    "monorail-station": ("1960", None),
    "monorail-pier": ("1960", None),
    "bike-share-dock": ("2007", None),
    "car-share-station": ("2000", None),       # car sharing bays with chargers (#424)
    "bus-interchange": ("1970", None),
    "metro-entrance": ("1990", None),
    "mall-entrance": ("1990", None),            # glazed stair pavilion of an underground mall (#572)
    "platform-canopy": ("1960", None),
    "rail-platform": ("1990", None),            # tactile edges
    "rail-station": ("1850", None),
    "taxi-rank": ("1950", None),
    "tram-stop": ("1990", None),                # for low-floor trams

    # --- core.europe-railways ---------------------------------------------------
    "buffer-stop": ("1870", None),
    "footbridge": ("1900", None),
    "freight-sidings": ("1930", None),
    "goods-shed": ("1850", None),
    "level-crossing": ("1961", None),           # automatic half barriers
    "rail-signal": ("1920", None),              # colour-light signals
    "shunting-signal": ("1930", None),
    "signal-box": ("1860", None),
    "signal-gantry": ("1930", None),
    "train-depot": ("1950", None),

    # --- core.europe-catenary ---------------------------------------------------
    "rail-cantilever-mast": ("1950", None),
    "rail-portal-2-track": ("1950", None),
    "rail-portal-4-track": ("1950", None),
    "rail-tension-mast": ("1950", None),
    "rail-twin-cantilever-mast": ("1950", None),
    "tram-centre-pole": ("1900", None),
    "tram-side-pole": ("1900", None),
    "trolleybus-bracket-pole": ("1930", None),
    "trolleybus-span-pole": ("1930", None),

    # --- core.europe-airports ---------------------------------------------------
    "airship-mast": ("1997", None),
    "airship-hangar": ("1997", None),
    "aircraft-stand": ("1960", None),
    "airport-fire-station": ("1960", None),
    "control-tower": ("1960", None),
    "hangar": ("1960", None),
    "heliport": ("1960", None),                 # passenger heliports (#425)
    "jet-bridge": ("1959", None),
    "runway-section": ("1950", None),
    "runway-threshold": ("1950", None),
    "taxiway-section": ("1950", None),
    "terminal-large": ("1990", None),
    "terminal-small": ("1970", None),
    "windsock": ("1920", None),

    # --- core.europe-ports ------------------------------------------------------
    "car-ferry-pier": ("1960", None),
    "ferry-pier": ("1900", None),
    "container-block": ("1966", None),
    "container-crane": ("1959", None),
    "container-row": ("1966", None),
    "ferry-terminal": ("1970", None),
    "harbour-crane": ("1920", None),            # level-luffing cranes
    "lighthouse": ("1850", None),
    "linkspan": ("1960", None),
    "marina-pontoon": ("1970", None),
    "mooring-bollard": ("1850", None),
    "quay-section": ("1966", None),
    "tanker-jetty": ("1950", None),             # tanker berths with loading arms (#428)
    "tank-farm": ("1930", None),                # floating-roof storage tanks (#428)

    # --- core.europe-utilities --------------------------------------------------
    "power-solar-plant": ("2008", None),         # utility-scale solar
    "pylon-150kv": ("1950", None),
    "pylon-220kv": ("1930", None),
    "coax-headend": ("1975", None),
    "copper-exchange": ("1890", None),
    "fibre-exchange": ("1995", None),
    "gas-city-gate": ("1960", None),
    "gas-regulator": ("1960", None),             # district regulating stations, with the city gates (issue #254)
    "gas-well": ("1950", None),                  # onshore gas wells feeding town gas networks (issue #256)
    "heat-biomass-plant": ("1980", None),
    "heat-boiler-plant": ("1950", None),
    "heat-waste-heat-exchanger": ("1970", None),   # waste heat into district heating, Scandinavia 1970s
    "power-battery": ("2015", None),             # grid-scale lithium-ion storage (issue #248)
    "power-biomass": ("1990", None),             # forest biomass plants (issue #247)
    "power-coal": ("1920", None),
    "power-gas-ccgt": ("1990", None),            # combined cycle
    "power-gas-peaker": ("1970", None),
    "power-large-hydro": ("1910", None),
    "power-nuclear": ("2025", None),             # small modular reactors
    "power-pumped-storage": ("1960", None),      # reversible pump-turbines (issue #248)
    "power-grid-hv": ("1930", None),
    "power-grid-mv": ("1920", None),
    "power-small-hydro": ("1900", None),
    "power-solar": ("2005", None),
    "power-substation": ("1930", None),
    "power-grid-150": ("1950", None),            # the national grid (issue #249)
    "power-grid-220": ("1955", None),
    "power-grid-400": ("1975", None),
    "power-substation-150": ("1950", None),
    "power-substation-220": ("1955", None),
    "power-substation-400": ("1975", None),
    "power-substation-400-220": ("1975", None),
    "power-substation-400-150": ("1975", None),
    "power-transformer": ("1950", None),
    "power-waste-to-energy": ("1970", None),
    "power-wind-substation": ("1995", None),
    "power-wind-substation-mv": ("1995", None),
    "power-wind-turbine": ("2000", None),           # multi-megawatt onshore turbines
    "power-wind-turbine-offshore": ("2010", None),  # 8 MW class at sea
    "radio-cell-mast": ("1991", None),          # GSM
    "radio-small-cell": ("2012", None),
    "radio-tv-transmitter": ("1950", None),
    "sewage-connection": ("1960", None),
    "sewage-lift": ("1950", None),
    "sewage-treatment-large": ("1950", None),
    "sewage-treatment-small": ("1950", None),
    "storm-basin": ("1970", None),
    "storm-outfall": ("1870", None),
    "storm-pump": ("1900", None),
    "water-bulk-connection": ("1950", None),
    "water-desalination": ("1975", None),       # reverse osmosis
    "water-pump": ("1870", None),
    "water-reservoir": ("1880", None),
    "water-river-works": ("1900", None),
    "water-river-intake": ("1870", None),
    "water-lake-intake": ("1880", None),
    "water-reservoir-intake": ("1900", None),   # multi-level towers at drinking water dams
    "water-treatment-works": ("1900", None),
    "water-well": ("1900", None),
    "water-wellfield": ("1900", None),

    # --- core.europe-underground ------------------------------------------------
    "cable-joint-bay": ("1950", None),
    "fibre-duct": ("1985", None),
    "fire-hydrant-pillar": ("1900", None),
    "gas-main-dn125": ("1970", None),           # polyethylene
    "gas-valve-pit": ("1970", None),
    "hydrant-underground": ("1900", None),
    "power-duct-bank": ("1950", None),
    "road-gully": ("1870", None),
    "sewer-dn300": ("1870", None),
    "sewer-dn600": ("1870", None),
    "sewer-manhole": ("1870", None),
    "storm-dn400": ("1900", None),
    "storm-inspection-chamber": ("1900", None),
    "telecom-chamber": ("1920", None),
    "water-main-dn150": ("1900", None),
    "water-valve-chamber": ("1900", None),
    "water-valve-cover": ("1900", None),

    # --- core.europe-waste ------------------------------------------------------
    "clothes-bank": ("1980", None),
    "communal-bin": ("1965", None),
    "composting-site": ("1985", None),
    "hooklift-container": ("1970", None),
    "landfill": ("1980", None),                 # lined landfills
    "litter-bin-dual": ("2000", None),
    "materials-recovery-facility": ("1990", None),
    "recycling-centre": ("1975", None),
    "recycling-point": ("2000", None),
    "refuse-depot": ("1950", None),
    "transfer-station": ("1970", None),
    "underground-containers": ("1995", None),
    "wheelie-bin": ("1970", None),

    # --- core.europe-parks ------------------------------------------------------
    "allotments": ("1850", None),
    "bandstand": ("1850", None),
    "basketball-court": ("1900", None),
    "five-a-side-pitch": ("1990", None),        # artificial turf
    "football-pitch": ("1863", None),
    "park-gate": ("1800", None),
    "park-railing": ("1800", None),
    "plaza-paving-wave": ("1849", None),        # Lisbon's calcada, Rossio
    "skate-park": ("1976", None),
    "tennis-court": ("1880", None),

    # --- core.europe-people -----------------------------------------------------
    "waiting-phone": ("2007", None),            # a smartphone

    # --- core.europe-signs: the Vienna Convention's designs ---------------------
    **{sign: ("1968", None) for sign in (
        "ahead-only", "cycle-path", "dead-end", "end-of-priority-road", "footpath", "give-way",
        "keep-left", "keep-right", "no-entry", "no-left-turn", "no-parking", "no-right-turn",
        "no-stopping", "one-way", "parking", "pedestrian-crossing", "priority-road", "road-closed",
        "roundabout", "roundabout-lh", "speed-limit-100", "speed-limit-120", "speed-limit-20",
        "speed-limit-30", "speed-limit-40", "speed-limit-50", "speed-limit-60", "speed-limit-70",
        "speed-limit-80", "speed-limit-90", "speed-limit-10", "speed-limit-110", "speed-limit-130", "stop", "turn-left-ahead", "turn-right-ahead",
        "warning-bend-right", "warning-danger", "warning-pedestrian-crossing", "warning-roundabout",
        "warning-roundabout-lh", "warning-traffic-signals")},
    **{f"speed-limit-mph-{mph}": ("1935", None) for mph in range(5, 85, 5)},     # the US MUTCD's first white speed signs
    **{f"zone-{kmh}": ("1983", None) for kmh in (20, 30, 40, 50)},               # the first 30 km/h zones, Netherlands 1983
}


def dates_of(asset_id):
    """(available, discontinued) for an id, a left-hand version's being its base's."""
    if asset_id in DATES:
        return DATES[asset_id]
    if asset_id.endswith("-lh") and asset_id[:-3] in DATES:
        return DATES[asset_id[:-3]]
    return (None, None)


def date_lines(asset_id):
    """The asset.toml lines for an asset's dates: none, `available`, or both."""
    available, discontinued = dates_of(asset_id)
    if discontinued and (not available or discontinued < available):
        raise SystemExit(f"{asset_id}: discontinued {discontinued} before available {available}")
    lines = [f'available = "{available}"'] if available else []
    if discontinued:
        lines.append(f'discontinued = "{discontinued}"')
    return lines
