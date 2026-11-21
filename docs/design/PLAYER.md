# Player experience design

Detailed design for how the player sees and controls the city, built up
from Tiago's answers. Decisions are dated; open points are marked **Open**.

## Already decided (see roadmap Decisions)

- Start menu: new game (real place, generated map, existing map), load a
  saved game or scenario. Sandbox or scenarios; cheats chosen at start.
- English first, Portuguese next, community translations. Metric by
  default, imperial as a display option.
- Photo mode, cinematic and follow-a-citizen cameras; tutorials.

## Information (decided 19 November 2026)

- **Overlays** (map modes): traffic, land value, pollution, noise,
  services coverage, utilities, zoning and the land-use plan, geology,
  opinion, and more as systems arrive.
- **Statistics** with history charts for every system (population,
  budget, jobs, trips, opinion, ...).
- **Inspect anything**: click any household, person, vehicle, building or
  firm to see its state and follow its story (where it lives, works, what
  it thinks, where its goods come from).

## Advisors (decided 19 November 2026)

- Advisors for key areas (finance, planning, transport, utilities,
  services, politics) warn about problems and suggest fixes. Each can be
  turned off.

## Notifications (decided 19 November 2026)

- News, alerts and the citizen news and opinion feed in one timeline.
- Filtered by importance and by area, so it stays readable at real
  population scale.

## Controls (decided 19 November 2026)

- Mouse-oriented gameplay first, with keyboard shortcuts.
- Nothing in the design rules out gamepad support later.

## Co-op (decided 21 November 2026)

- In co-op, each player sees the tools, panels and advisors of their role;
  other areas are read-only for them. See [politics](POLITICS.md).
- Built (21 November 2026): tools outside the player's offices stay on the
  toolbar, greyed, with "not your office's" in the tooltip; the queue
  refuses such commands. See [GOVERNANCE.md](../GOVERNANCE.md).

## God mode (decided 19 November 2026)

- God mode is a cheat chosen at the start. It can trigger any disaster by
  hand, and lets the player act as the central government: build, destroy,
  buy and sell national assets and services (motorways, heavy rail, the
  high-voltage grid, ports, airports, state services).
- God mode turns off the achievements that do not allow cheats.
