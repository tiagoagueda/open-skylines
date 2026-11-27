# Achievements

Achievements are data in packages, checked during play and kept for the
player across games. The code is in `Assets/OpenSkylines/Core/Achievements/`
(Unity-free, tested in .NET by `AchievementTests`), the in-game check in
`Scripting/AchievementSystem.cs` and the list in the main menu
(`UI/Menu/AchievementsPage.cs`).

## Format

A package lists its achievement files in its manifest:

```toml
id = "tiago.city-goals"
version = "1.0.0"
achievements = ["achievements/city.toml"]
```

Each file holds one `[table]` per achievement. The table name is the
achievement's id within the package; the full id, which the player's profile
records, is `package/id` (`tiago.city-goals/first-thousand`).

```toml
[first-thousand]
name = "A thousand neighbours"           # required, English
description = "Reach a population of 1 000."
icon = "users"                           # a Lucide icon name; a trophy otherwise
condition = "population >= 1000"         # required
unlocks = ["feature:transport.metro"]    # optional; see Unlocks
```

- Ids are lower-case letters, digits, `-` and `_`, at most 64 characters.
- `name` and `description` are English and go through the translations like
  other package text (a package's own `languages/*.po` can translate them).
  The game's own are extracted into the template (`osi18n extract`, through
  `DotNet/OpenSkylines.I18n/PackageTexts.cs`), each with a comment naming
  the achievement.
- `allows_cheats` and `allows_mods` say which cheats and community packages
  the achievement still counts with ([Which games count](#which-games-count)).
- `unlocks` lists the assets and features it unlocks ([Unlocks](#unlocks)).
- Keys this version does not know are kept (`Achievement.Raw`) and ignored,
  so later versions can add some.
- A broken file or achievement is reported and left out; the others load.
  The same full id twice keeps the first.

## Conditions

A condition compares statistics with numbers: `name op number`, with `op` one
of `>=`, `<=`, `>`, `<`, `==`, `!=`. Comparisons join with `and` and `or`;
`and` binds tighter and there are no brackets:

```toml
condition = "years_played >= 10 or objectives_met >= 3 and money > 0"
```

Numbers may be negative, have decimals and use `_` between digits (`10_000`).

The statistics are the ones rulesets read through `game.stat(name)`
(`RuleStats`, listed in [RULESETS.md](RULESETS.md)), in the units scripts see:
money in euros, shares as fractions (`approval > 0.6`). Achievements add:

| Name | Meaning |
|---|---|
| `years_played` | whole calendar years since the game started (counted on the anniversary) |
| `days_played` | whole calendar days since the game started |
| `objectives_met` | scenario objectives met so far (0 in sandbox) |
| `scenario_won` | 1 once the game's scenario is won, else 0 |
| `real_place` | 1 on a map of a real place (made from geographic data), else 0 |

Besides population, money and the utilities, the rule statistics count
road (`road_length_m`), transit lines (`transit_lines`, and by mode
`bus_lines`, `tram_lines`, `metro_lines`, `rail_lines`, `ferry_lines`),
`districts`, and the player's politics (`player_is_mayor`, `mayor_terms`,
`promises_kept`); `Scripting/CityRuleStats.cs` reads them from saved game
state when a condition asks. Transit ridership is not a statistic yet: the
daily line counts are not saved, so a loaded game would read them
differently from one played through.

A statistic nothing measures yet (no system provides it, or a mod's name that
is not loaded) never satisfies a comparison, so such an achievement simply
stays locked.

## Tracking

`AchievementSystem` runs in the simulation tick, after the scenario's checks,
on the first tick of each calendar month. It reads only simulation
statistics and the calendar, so the same game unlocks the same achievements on
the same game day on every machine. An unlock is recorded in the player's
profile and posted to the timeline as news ("Achievement unlocked: ..."). The
only thing it changes in the game is the list of achievements whose unlocks
the game has ([Unlocks](#unlocks)), from the game's statistics alone.

Once unlocked, an achievement stays unlocked; it is not checked again.

## Which games count

Cheats and community packages are chosen when a game starts and stay for that
game. Cheats and mods turn off some achievements, not all: each achievement
declares which it still counts with, and any other cheat, or any loaded
package of a kind it does not allow (beyond the game's own,
`ModResolution.ModdedKinds`), turns it off for that game.

```toml
[first-thousand]
name = "A thousand neighbours"
condition = "population >= 1000"
allows_mods = ["assets"]                 # asset packages still count
allows_cheats = ["god_mode_disasters"]   # so do disasters by hand
```

| Key | Names |
|---|---|
| `allows_cheats` | `unlimited_money`, `unlimited_resources`, `take_municipality_without_election`, `instant_construction`, `god_mode_disasters`, `god_mode_government`, `any_era_assets`; `god_mode` for both god-mode cheats; `all` |
| `allows_mods` | `assets`, `lua`, `csharp` (the package kinds of a manifest); `all` |

Both take a list or a single name. Leaving a key out allows nothing, so an
achievement with neither counts only in an unmodded game without cheats (not
even asset packages). God mode is a cheat like the others: it turns off every
achievement that does not list it. An unknown name is an error and the
achievement is left out.

The check happens when an achievement would be earned: `AchievementTracker.Check`
skips the ones that do not count (`Achievement.CountsWith`), and
`Achievement.BlockedBy` says why one is off (`AchievementBlock.Cheats`,
`AchievementBlock.Mods`). `GameAchievements.Blocked` says what may turn off a
running game's achievements (any cheat, any community package), and
`AchievementTracker.CountTurnedOff` how many it does. The list in the main
menu shows what each achievement also counts with.

## The player's profile

Unlocks are kept in `achievements.toml` in the game's persistent data folder
(`Application.persistentDataPath`), never in a save: they belong to the player,
not to the city. It uses the same TOML subset as packages:

```toml
["core.achievements/first-thousand"]
unlocked = "2026-11-27T10:15:00Z"   # real time, UTC
calendar_ms = 1767247200000         # the game's date then
```

The file is written to a temporary file and swapped in. A file that cannot be
read is copied beside it as `achievements.toml.bad` before the game writes a
new one, so nothing is lost.

Whether achievements count follows from the game's setup (cheats) and its
package list, both already in the save. What a game's achievements unlock is
in the save too ([Unlocks](#unlocks)).

## Unlocks

An achievement can unlock assets and features. Its `unlocks` key lists them
(one string or a list):

```toml
[metropolis]
name = "Metropolis"
condition = "population >= 250_000"
unlocks = ["asset:core.europe-transit/metro-ml90", "feature:transport.metro"]
```

- `asset:package/asset` names a package asset by its full id: a building,
  prop, tree or vehicle.
- `feature:family.id` names a feature as scenarios lock them
  (`transport.metro`, `tool.terraform`, `zone.<class>`; the list is in
  [RULESETS.md](RULESETS.md) "Features").
- A malformed entry is an error that leaves the achievement out.

Whatever some achievement of the loaded packages names is **locked** until the
game has one of the achievements that name it; whatever no achievement names
is not gated. Several achievements may name the same thing: any one unlocks
it. Everything is offered in the scenario editor.

Which achievements a game has is part of its setup
(`GameSetup.Achievements`, saved in `core.game` from version 2):

- A new game starts with the achievements of the local player's profile, so
  what a player unlocked is there in every later game.
- During play, `AchievementSystem` adds each achievement that counts in the
  game and whose condition holds (`AchievementTracker.EarnedInGame`), on the
  same first-of-the-month check that unlocks it in the profile, and posts
  "Unlocked by ..." with what it unlocks. It reads the game's statistics and
  setup only, never the profile, so every machine running the game gates the
  same content on the same tick.
- A loaded game keeps the achievements it was saved with; it does not pick up
  ones the player unlocked since in other games. A save from before unlocks
  (`core.game` version 1) takes the local player's profile, as a new game does.

`AchievementContent` (Unity-free) answers what is locked. Assets are gated
through the asset date rules ([ASSETS.md](ASSETS.md) "Overriding dates"):
`AchievementAssetRule` is an `IAssetDateRule` that denies a locked asset and
otherwise leaves the decision to the dates, so a locked asset is out of the
pickers, zoned growth and vehicle purchases (`AssetAvailability.WhyNot` says
`Rule`). `GameContent.StartGame` adds it last, after the date overrides, so a
date override (a scenario's, a mod's, the any-era cheat) speaks first. When a
game earns an achievement, `AssetAvailability.RulesChanged` makes the cached
lists refilter. Features are gated in `RulesStateAccess.IsUnlocked`, in
sandbox and scenarios alike, so every tool, command and Lua
`game.is_unlocked` that checks a feature respects them.

Not yet: the pickers do not show locked assets with the achievement that
unlocks them (they are simply not offered), and an unlocked asset keeps its
own dates (to offer it whatever its dates, an achievement would also need a
date override of the achievement source, issue #83).

## The list

**Achievements** in the main menu lists the achievements of every installed
package (newest version of each), unlocked first, with when each was unlocked
(real date and game date), what it unlocks, and its id and condition. Developer switch:
`-osuipage achievements`.

## The game's own

`core.achievements` (`achievements/game.toml`) holds the game's list, 40
achievements in eight groups:

| Group | Achievements |
|---|---|
| City size | 100, 1 000, 10 000, 50 000, 100 000, 250 000 and 1 000 000 residents; 1 000 buildings; 3 % unemployment at 5 000 |
| Economy | five years solvent; 25 million euros and no debt; 1 million euros of income in a month; 100 million euros |
| Transport | a first line; 10 bus lines; 3 tram lines; a metro line; 4 metro lines; a train line; a ferry line; every mode at once; 100 km of road |
| Utilities | all the power and all the water at 1 000; all sewage collected and treated at 10 000; 99 % of everything at 100 000 |
| Politics | a second and a third term as mayor; 70 % approval at 10 000; 5 promises kept; 5 districts |
| Real places | 1 000 and 100 000 residents on a real place |
| Scenarios | an objective met; a scenario won |
| Challenges | ten years and 10 000; a hundred years; 100 000 without debt after ten years; 2 % unemployment at 100 000; all sewage treated at 250 000 |

What each allows:

- the first steps (100 residents, a first line, 5 districts) count with any
  cheat and any package;
- growth, economy, transport, utilities, politics, real places and scenarios
  count with asset packages, disasters by hand (`god_mode_disasters`) and
  assets of any era (`any_era_assets`), none of which makes them easier;
  never with unlimited money, instant construction, taking office without
  an election or acting as the state;
- the challenges count only in a game without cheats or community packages.

Four unlock content that is otherwise locked: 100 000 residents the opera
house, 250 000 the triumphal arch (both `core.europe-landmarks`), a third
term the baroque palace, and three tram lines the hill tram
(`core.europe-vehicles/hill-tram`, and with it the vehicle type `tram.hill`).

The ids of the three earlier examples (`first-thousand`,
`five-years-solvent`, `scenario-won`) are kept, so players who have them
keep them. More can follow in later lists: ids already shipped never
change.
