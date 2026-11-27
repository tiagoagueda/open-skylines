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
```

- Ids are lower-case letters, digits, `-` and `_`, at most 64 characters.
- `name` and `description` are English and go through the translations like
  other package text (a package's own `languages/*.po` can translate them).
- Keys this version does not know are kept (`Achievement.Raw`) and ignored,
  so later versions can add some (what each achievement allows, issue #99;
  unlocks, #100).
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

A statistic nothing measures yet (no system provides it, or a mod's name that
is not loaded) never satisfies a comparison, so such an achievement simply
stays locked.

## Tracking

`AchievementSystem` runs in the simulation tick, after the scenario's checks,
on the first tick of each calendar month. It reads only simulation
statistics and the calendar, so the same game unlocks the same achievements on
the same game day on every machine. It never changes the simulation: an
unlock is recorded in the player's profile and posted to the timeline as
news ("Achievement unlocked: ...").

Once unlocked, an achievement stays unlocked; it is not checked again.

## Which games count

Cheats and community packages are chosen when a game starts and stay for that
game. Each achievement says which it still counts with
(`Achievement.AllowedCheats`, `Achievement.AllowedModKinds`); for now every
achievement allows none, so any cheat, or any loaded package that is not the
game's own (`ModResolution.ModdedKinds` other than `None`), turns the game's
achievements off. Declaring what each one allows is issue #99.
`GameAchievements.Blocked` says why a running game's achievements are off
(`AchievementBlock.Cheats`, `AchievementBlock.Mods`).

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

Saves need nothing extra: whether achievements count follows from the game's
setup (cheats) and its package list, both already in the save.

## The list

**Achievements** in the main menu lists the achievements of every installed
package (newest version of each), unlocked first, with when each was unlocked
(real date and game date), and its id and condition. Developer switch:
`-osuipage achievements`.

## The game's own

`core.achievements` ships three examples to exercise the format: a population
of 1 000, five years solvent, and a scenario won. The first real list is
issue #101.
