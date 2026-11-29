# Tutorials

Tutorials are data in packages: a list of steps, each with text to read,
the HUD controls to light up and a condition that says when it is done.
They are played in a new city, kept for the player across games, and
never change the simulation. The code is in `Assets/OpenSkylines/Core/Tutorials/`
(Unity-free, tested in .NET by `TutorialTests`), the in-game panel in
`UI/Tutorials/TutorialHud.cs` and the list in the main menu
(`UI/Menu/TutorialsPage.cs`).

## Playing one

- **Main menu › Tutorials** lists the tutorials of the installed packages
  (newest version of each) with how far the player got. **Start** opens the
  new-game page with that tutorial chosen and the generated-map tab open
  (quick, needs no download); pick a map and press Start.
- **Quick start** on the main menu opens a new town with the first tutorial
  on ([UI.md](UI.md) "Quick start").
- **New game** has a **Tutorial** choice (None by default) above the
  mode cards, so any new city, on any map, can start with one. The scenario
  editor does not offer it.
- In the city the tutorial's panel sits at the bottom left, above the
  toolbar: the step's title and text, "3 of 13", and
  - **Next** on a step to read (one with no tool and no condition);
  - **Skip step** on the others, which otherwise move on by themselves
    once done;
  - **Restart** (from the second step on): back to the first step, the
    counts at zero; the city is left as it is;
  - **End tutorial**, which closes the panel; once finished it says so,
    with Restart and **Close**.

A tutorial runs in the city it was started with. Leaving the city ends it
(its progress stays in the profile); loading a save does not bring it back.

## Format

A package lists its tutorial files in its manifest; each file is one
tutorial, its id the file name without `.toml`:

```toml
id = "core.tutorials"
version = "1.0.0"
tutorials = ["tutorials/first-town.toml"]
```

The keys at the top of the file describe the tutorial; each `[table]` after
them is a step, in the order written. The table name is the step's id.

```toml
name = "Your first town"                 # required, English
description = "Streets, zones, power and water."
icon = "graduation-cap"                  # a Lucide icon name; this one otherwise
order = 1                                # place in the list, lower first (100 if left out)

[welcome]
title = "Welcome"                        # optional heading
text = "Press Next when you are ready."  # required, English

[road-tool]
text = "Open the Roads menu and pick the road (key 1)."
highlight = "road.straight"              # a HUD id, or a list of them
tool = "road.straight"                   # done once this toolbar tool is on

[roads]
text = "Lay three streets."
highlight = ["road.straight", "road.curved"]
condition = "roads_built >= 3"           # done once this holds
```

- Ids (file names and step names) are lower-case letters, digits, `-` and
  `_`, at most 64 characters. The full id the profile records is
  `package/id` (`core.tutorials/first-town`).
- A step with a `tool` and a `condition` needs both. A step with neither
  waits for **Next**.
- `name`, `description`, `title` and `text` are English and go through the
  translations like other package text (a package's own `languages/*.po`
  can translate them).
- Keys this version does not know are ignored. A broken file is reported
  (on the Tutorials page) and left out; the others load. The same full id
  twice keeps the first.

### What a step lights up

`highlight` names HUD elements by id; they get a gold outline
(`.os-highlight` in `Common.uss`) while the step shows:

| Entry | Lights up |
|---|---|
| a toolbar tool id: `road.straight`, `power.connection`, `water.road` | that tool's button, and the folded menu holding it until the menu is open |
| a submenu option id: `road.preset.avenue` | that option |
| a panel id: `politics`, `transit.lines`, `inspect` | that panel |
| `overlays`, `speed` | the overlay (map modes) button, the game speed button |
| an id ending in `*`: `power.*` | every id it begins |
| `zone:` and a zone group: `zone:residential`, `zone:commercial` | the zoning tools of the ruleset's zones in that group, whatever the ruleset calls them |

Tool ids are the `HudTool.Id`s ([UI.md](UI.md), "Adding to the HUD"); the
`-osuitool` developer switch takes the same ids. The HUD asks
`HudRegistry.Highlight` (set by the tutorial panel) for every tool, option,
the overlay and speed buttons, so any system's buttons can be pointed at
without code.

### Conditions

The achievements' condition language ([ACHIEVEMENTS.md](ACHIEVEMENTS.md),
"Conditions"): comparisons joined by `and` and `or`. They read the rule
statistics (`population`, `buildings`, `homes`, `jobs`, `money`... in
[RULESETS.md](RULESETS.md)) and these, which tutorials add
(`TutorialStats`):

| Name | Meaning |
|---|---|
| `roads_built` | roads built since the tutorial started (a road drawn, a roundabout, a grid each count once) |
| `zone_cells_painted` | cells given a zone since the tutorial started (removing zoning does not count) |
| `home_zone_cells` | of those, zones for homes: the ruleset's `residential` and `mixed` groups |
| `job_zone_cells` | of those, zones for jobs: `commercial`, `industrial` and `mixed` |
| `power_facilities` | electricity facilities placed since the tutorial started (grid connections, plants, transformers) |
| `power_lines` | power lines and cables built, under roads too |
| `water_facilities` | water facilities placed (sources, reservoirs, pumps) |
| `water_mains` | water mains built, under roads too |
| `powered_buildings` | buildings with electricity now, at the last check of the networks |
| `watered_buildings` | buildings with drinking water now |

The counts come from the player's commands as applied
(`CommandQueue.History`): a road refused, a zone painted where the plan
forbids it or a facility that could not be placed does not count, and nor
do commands the rules issue. They start at zero when the tutorial starts or
restarts. Steps are checked twice a second; a player ahead of the tutorial
passes every step already done at once.

A statistic nothing measures never satisfies a comparison, so a step on
it waits for Skip.

## The player's progress

Kept in `tutorials.toml` in the game's persistent data folder, beside
`achievements.toml`, never in a save:

```toml
["core.tutorials/first-town"]
state = "started"                        # started, finished or ended
step = 4                                 # the step reached, from 0
steps = 13
updated = "2026-11-28T10:15:00Z"         # real time, UTC
```

It is written whenever the step changes (written to a temporary file and
swapped in; an unreadable file is copied aside as `tutorials.toml.bad`).
A tutorial once finished stays finished, even when played again and ended
early. The Tutorials page shows "Not started", "Reached step 5 of 13",
"Ended at step 5 of 13" or "Finished".

Saves need nothing: a tutorial never changes the simulation, and the panel
and its counts are local to this computer.

## The game's own

`core.tutorials` ships **Your first town** (`first-town.toml`): a welcome,
the road tool, three streets, a residential zone (a sandbox game zones
unplanned land, [MAPS.md](MAPS.md)), a zone for jobs, electricity (a new
generated map already has its grid connection and transformer at the end of
the road to the outside, so this step is read and passed with Next; on
another map the player places a connection or plant, a transformer beside a
street junction and a 15 kV line between them), power to the streets (the plain town streets already carry a cable and a
water main, issue #638, so these two steps are read and passed with Next), water
(the same, with the bulk water connection), water mains, letting time run until the first building is finished,
checking power and water reach buildings (the overlays), a population of
50, and a closing note.

## Still to do

- Tutorials on other subjects (budget, public transport, services) and a
  tutorial map made for them (now the player picks any map).
- Pointing at things that are not HUD ids: the top bar's money and date,
  places on the map (an arrow to "build here"), a step that moves the
  camera.
- Resuming a tutorial in a saved city (progress is kept, but a load starts
  without the panel) and starting one from the pause menu in a running city.
- Showing the step's own pictogram, and hints that come after a while
  stuck on a step.
