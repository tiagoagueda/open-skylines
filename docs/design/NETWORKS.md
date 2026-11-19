# Networks design

Detailed design for transport and utility networks, built up from Tiago's
answers. The roadmap ([ROADMAP.md](../ROADMAP.md)) says when each piece is
built; this file says how it should work. Decisions are dated; open points
are marked **Open**.

## Roads

### Building roads (decided 19 November 2026)

- **Ready-made road presets that are composable.** The player picks a
  preset (local two-way street, avenue, rural road, motorway, ...) and can
  change its cross-section: side parking or bike lanes instead, full width
  or narrow, with or without sidewalks, with a median or trees. A road is a
  list of lanes and strips across its width, each with a type and a width
  in metres, as in A/B Street's lane model.
- Presets are content definitions, so mods add new ones.
- The same cross-section editor changes an existing road in place (lane
  editing), with no need to demolish it.
- Placing a road is instant; it becomes a construction site and opens when
  its realistic build time ends.

### Surfaces (decided 19 November 2026)

- Each carriageway, sidewalk and strip has a surface: asphalt, concrete,
  cobblestone (setts), Portuguese pavement (calçada) for sidewalks, gravel,
  dirt. Surface affects speed, grip in rain, noise, wear rate, build and
  upkeep cost, and the look. It is part of the composable cross-section.

### Roadworks (decided 19 November 2026)

- Building, rebuilding, resurfacing or changing a road closes lanes for the
  realistic duration of the works, and traffic detours.
- Works can be phased (for example half the carriageway at a time) to keep
  the road partly open, at higher cost and longer duration.

### Engineering limits (decided 19 November 2026)

- Roads follow real design rules per road class: maximum grade, minimum
  curve radius for the design speed, vertical clearance under structures,
  lane and shoulder widths. The values come from the ruleset script.
- When terrain gets in the way, the answer is grading the ground (layer 1,
  paid terraforming), a bridge, or a tunnel, not breaking the rule.
- Cheats or mods can bypass the limits.

### Who builds what (decided 19 November 2026)

- The player (local government) builds and maintains local and municipal
  roads.
- Motorways and national roads belong to the state. The player cannot
  build them directly; they can lobby for them, co-fund them, or object to
  them through politics. The state builds them on its own timeline.
- Which road classes belong to which level of government is set by the
  ruleset script.

### Traffic rules (decided 19 November 2026)

- Priority rules (priority to the right, roundabout priority), turning on
  red, speed limits per road class, and similar rules come from the
  ruleset script. The default ruleset follows Portugal.
- Traffic side is a setting per mode: road vehicles on the right by
  default.

### From A/B Street

Lane types and turn movements, intersection geometry from real road
widths, intersection control (uncontrolled, stop, signals with stages),
and gridlock handling. See "Borrowing from A/B Street" in the roadmap.

## Rail

### Ownership (decided 19 November 2026)

- Heavy rail (national, regional, high-speed and freight lines) belongs to
  the state, like motorways: lobby, co-fund, object.
- Metro, tram and light rail are local or metropolitan. The metropolitan
  transport authority is a separate actor the player negotiates with.
- The split is set by the ruleset script.

### Realism (decided 19 November 2026)

- Real track gauges (for example Iberian broad gauge 1 668 mm, standard
  gauge 1 435 mm, metre gauge): a train runs only on track of its gauge.
  Dual-gauge track and gauge changers are possible structures.
- Electrification types (for example 25 kV AC overhead, 1.5 kV DC overhead,
  third rail) or none: electric trains need matching electrification;
  diesel trains run anywhere.
- Signalling as fixed blocks at first; moving block (CBTC) later for metros.
- Traffic side: heavy rail runs on the left track by default; light rail,
  trams and metro on the right.

## Public transport

### Operators (decided 19 November 2026)

- Lines run by a municipal operator by default.
- The player can also hand lines or networks to private operators under
  contract (concessions): service targets, subsidies or fees, penalties
  for missing targets, contract length.
- Metro and heavy rail operators belong to the metropolitan authority or
  the state (see Rail ownership).

### Service (decided 19 November 2026)

- The player sets service on a line in whichever way suits it: by
  frequency ("every 8 minutes"), by timetable (departure times), or by the
  number of vehicles running. The game derives the others from the one
  chosen, using real running times.
- Service can differ by time of day and day of week.

### Fares (decided 19 November 2026)

- The metropolitan authority sets the integrated pass and fare zones (as
  Lisbon's Navegante). The player sets local fares, discounts and
  subsidies within what the ruleset allows.

### Fleet and depots (decided 19 November 2026)

- Vehicles are bought one by one from content definitions: real capacity,
  price, running cost, fuel or power type (diesel, electric, battery,
  hydrogen, overhead wire).
- Vehicles age, need maintenance at depots, and break down more when
  neglected. Old vehicles can be sold or scrapped.
- Depots are real buildings sized to the fleet they hold; lines need a
  depot within reach.

## Utilities

Not yet designed. Electricity and drinking water come first (M2).
