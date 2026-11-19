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

Not yet designed. Defaults already decided: heavy rail runs on the left
track; light rail, trams and metro on the right.

## Public transport

Not yet designed.

## Utilities

Not yet designed. Electricity and drinking water come first (M2).
