# Game UI

The start menu and the in-game interface, built with **UI Toolkit** (runtime
panels, no IMGUI). The design they follow is in
[design/PLAYER.md](design/PLAYER.md).

## Rules

- **Gameplay UI is visual first** (Tiago, 19 November 2026). Pictograms
  carry the HUD; text is kept to what cannot be drawn (the city name, the
  date, numbers, notification text). Names and explanations go in
  tooltips. Icons come from [Lucide](https://lucide.dev) (ISC licence, see
  `Assets/ThirdParty/CREDITS.md`), generated into `UI/Common/LucideIcons.cs`
  by `Tools/lucide/generate_icons.py` and drawn as vectors in the button's
  colour; add an icon by adding its Lucide name to the script and to
  `Icon.Lucide`. Menus and settings screens may use words.
- **Styling lives in the stylesheet** (Tiago, 23 November 2026):
  `UI/Resources/OpenSkylinesUI/Common.uss`, with `os-` classes and the colour
  tokens at its top. C# adds classes (`Ui.Box("os-row")`, `.Classes(...)`,
  `AddToClassList`); it sets `element.style` only for what is computed while
  playing: positions, a bar's length, a colour from the data (a line's
  colour, a legend swatch), showing and hiding. Small helpers at the end of
  the stylesheet cover the common cases: `os-icon-sm`/`-md`/`-lg` for an
  icon's size, `os-lead-sm`/`os-lead`/`os-lead-lg` for the gap after it,
  `os-grow`, `os-shrink`, `os-wrap-items`, `os-mt-s`/`os-mt-m`. Pictograms are
  20 px by default (`.os-icon`); never size one in its constructor, or the
  stylesheet's rules for icons in buttons and panels stop applying.
- **Every in-game command is documented** (Tiago, 19 November 2026): console
  commands, keyboard and mouse controls and command-line switches live in
  [COMMANDS.md](COMMANDS.md), updated in the same commit as the change. A
  test fails when a console command is missing from it.
- **All player-facing text is British English and goes through the
  translations** (Tiago, 19 November 2026): see "Text" below. Other languages
  are community files, contributed on Weblate ([TRANSLATING.md](TRANSLATING.md)).
- **The UI never changes the simulation directly.** It reads it (the
  `SimClock` singleton, `MapSession`, `GameSession`) and acts through
  commands (`CommandQueue.Enqueue`), exactly like a tool. The only exceptions
  are the two moments a world is set up or thrown away, in `GameFlow`:
  starting a game (reset the clocks to the setup's seed, date and pace) and
  returning to the menu (dispose the ECS world and create a fresh one).
- **Game speed is local.** Pause and 1×/2×/4×/8×/16× change how many ticks run
  per real second (`GameSpeed`), never what a tick does. The calendar pace does
  change results, so it is a command (`SetCalendarPaceCommand`). A new game
  starts at a month an hour (`GameCalendar.DefaultPace`, see "Pace and
  speed").
- **Game settings and player preferences are kept apart.** `GameSetup`
  (Core/Setup) is what the new-game screen chooses and belongs to the game:
  mode, cheats, pace, traffic side per mode, disasters, seed, start date,
  ruleset, mods. It will be stored in the save. `UserSettings` (UI) is the
  person at this machine: language, units, interface size, advisors,
  notification filter, map data servers. Stored in
  `<persistent data>/settings.json`.

## Code

| Where | What |
| --- | --- |
| `Core/Setup/GameSetup.cs` | `GameSetup`, `Cheats`, `TrafficSides` (defaults: roads right, heavy rail left, light rail, tram and metro right) |
| `Core/Setup/DisplayUnits.cs` | Metric or imperial text for lengths, heights, areas, volumes, speeds and temperatures, numbers in the language's style. Display only |
| `Core/Setup/WebMercator.cs` | Map-tile maths for the place picker |
| `Core/Localization` | `Translations.T/TC/N/Mark`, `[Localised]`, PO files, plural rules, language codes, the made-up test language. Plain C#, also built and tested in .NET by `DotNet/` |
| `Core/Notifications/NotificationFeed.cs` | The one timeline: `NotificationFeed.Post(...)`, filter by importance and area |
| `UI/Common` | Shared panel and stylesheet, builders (`Ui.Text`, `Ui.Button`...), vector icons, tooltips, charts (`Chart`, `ChartMaths`), user settings |
| `UI/Menu` | Start menu: new game (real place, generated, existing map), scenario editor (the same page, opening the city in the editor), tutorials (`TutorialsPage`, see [TUTORIALS.md](TUTORIALS.md)), load, content (packages; `ModsPage`), achievements, settings, credits |
| `Core/Licences/LicenceFiles.cs` | Which licence files ship (LICENSE, CREDITS.md, third-party notices), where the Credits page finds them |
| `UI/Hud` | Top bar, toolbar, overlays, notification timeline, pause menu |
| `UI/GameFlow.cs` | Menu to city and back |
| `UI/Resources/OpenSkylinesUI/Common.uss` | Every colour, size and spacing. Change the look here |

Screens are built in C# and styled only by `Common.uss`, so the look can be
changed without touching code.

## Scenes

`Assets/Scenes/Menu.unity` is the first scene of a build: just a camera; the
menu installs itself when it loads. `Sandbox.unity` is the city. Pressing Play
on the sandbox scene still goes straight into a city (default setup), which
is the quickest way to test tools. Press Play on the menu scene to test the
menu.

## The new-game screen

- **A generated map first** (issue #641): the screen opens on the generated
  map tab with an 8 by 8 km map (`NewGamePage.DefaultSource`,
  `DefaultGeneratedSide`), which opens at once and starts with a road to the
  outside ([MAPS.md](MAPS.md)). A real place is one click away on its tab;
  the first time, its data takes minutes to download, and both tabs say so.
- **Cheats** (issue #616) have their own section, **Off** on every visit
  whatever the last game had. **On** lists every `Cheats` value with a line
  explaining it (`GameFlow.CheatName`, `GameFlow.CheatExplanation`; god
  mode's says what it lifts and what it does not, see "God mode" in
  [RULESETS.md](RULESETS.md)); switching back to Off drops them all. They
  are fixed for the game. While a game runs with any, the status bar shows a
  **Cheats** badge beside the player's role, whose tooltip names them (god
  mode also shows as the role "God").
- **Construction speed** (issue #633): Realistic, Brisk or Fast, under the
  pace; Fast is offered first and the last choice is remembered. The pace's
  explanation times a house at the chosen speed. The pause menu has the same
  three buttons (issue #714), which send `SetConstructionSpeedCommand`; in a
  shared game only an office with `game.pace` can press them. See
  [design/LAND.md](design/LAND.md) "Construction speed".
- **Package lists are read once** (issue #813). Rulesets, scenarios,
  tutorials, the content counts and the packages' maps are kept between
  visits (`Core/Modding/PackageListingCache`) until a file in the shipped or
  user package folders is added, removed, renamed, resized or written, so an
  install, a git update, an exported scenario or an edit by hand shows on
  the next visit. Checking that reads only names, sizes and times. The first
  visit still reads everything, and the player's own maps folder is listed
  each time.
- **The generated map's preview is computed off the main thread** (issue
  #815): `MapCreation.PreviewPixels` runs on a worker through
  `UI/Common/LatestJob`, where a newer choice cancels the one before, and
  the picture is made on the main thread when it is ready; the previous one
  stays until then.

## Scenarios

The new-game screen lists the scenarios of the installed packages
(`ScenarioCatalog`), and so does Load › Scenarios, whose Play button opens
the new-game screen with that scenario selected. A scenario sets the
ruleset (the rules dropdown is disabled), the start date and the starting
money (`GameSetup.StartMoneyCents`, for the budget to read). It may also
set the calendar pace and the construction speed (issue #653): its card
shows them and the screen's buttons for what it sets are disabled (the
player's own choices come back with Sandbox, and can still be changed during
the game). The player
picks the map unless the scenario brings its own (`map`, and maybe a
starting `city`; see "A scenario's map and city" in
[RULESETS.md](RULESETS.md)). Starting calls `GameContent.StartScenario`, which imposes the
ruleset and queues the command that locks the scenario's features; the
objectives are posted to the timeline. Unlocks and objective results arrive
as notifications from the rules commands.

## Scenario editor

The start menu's **Scenario editor** is the new-game screen (`NewGamePage`
with `editor: true`) under another heading: pick a map the same way (a real
place, a generated map or an existing map) and press **Open in the editor**.
`GameFlow.StartGame(..., editor: true)` opens the city with
`GameSession.IsScenarioEditor` on, so terraforming, roads, utilities,
transport and zoning are free and the land-use plan can be painted.

- **A new scenario:** leave the mode on Sandbox; the city starts empty on the
  chosen map with the chosen rules and date.
- **An existing scenario:** choose Scenario and pick one. Its ruleset is
  imposed and its start date and money are used, but it is not started: its
  features are not locked and its objectives are not posted or checked, since
  the editor is where its starting point is built.

Saving in the editor writes an ordinary save game (which keeps the editor
flag, see [SAVES.md](SAVES.md)). The pause menu's **Export scenario**
(`ScenarioExportPage`, `ScenarioExporter`) writes a package instead: the
map as edited, the city as the starting state (unless "Start from this
city" is off) and the scenario file naming both; see "Exporting from the
scenario editor" in [RULESETS.md](RULESETS.md). The package lands in the
content folder, so the new-game screen lists the scenario at once, and
opening it again in the editor opens its own map and city. A scenario
that brings its own map ignores the map tabs: the card says "Own map" (or
"Own map and city") and Start / Open in the editor goes straight to it.

F9 (or `-oseditor`) stays as a developer shortcut that switches editor
pricing on and off in any city; without `-oseditor` the city keeps the mode
it was opened or loaded in.

## Pausing

A **new game starts with time running** at 1× (`GameFlow` resets the pace). A
loaded save, a multiplayer game before it begins, and anything else that
stops time show the **"Paused" banner** under the top bar (issue #639): "Paused:
press Space to run", with what stopped the game when a notification did
("Paused (Tornado warning): press Space to run"). A click on it is Space. In a
multiplayer game, a player who may not set the shared pace sees it without the
key, and a click does nothing.

**Auto-pause** (issue #709): Settings, General, "Pause the game for" chooses
among disaster warnings, elections and bankruptcy warnings (all on at first;
kept in `settings.json`, never in a save). What posts the notification says
what it warns of (`NotificationFeed.Post(..., alert: AlertKind...)`):

| Rule | Notifications |
| --- | --- |
| Disaster warnings | A disaster's warning, and the strike itself when it had none: floods (river and coastal), orange and red storms, tornadoes, tsunamis, volcano alerts and the eruption, meteors, landslides, earthquakes (the early warning, or a damaging quake without one), drought from its warning level, an epidemic's report from abroad, a wildfire threatening or reaching the city, a dam failing or breaking, and warnings from the city's warning network |
| Elections | The campaign opening and the result of a municipal election |
| Bankruptcy warnings | Debt passing the legal limit, the first month overdrawn, and insolvency |

A new warning added to the game should be posted with its `AlertKind`.
`Simulation.AutoPause` listens to the timeline while a city is open;
`PauseChoices` and `PauseBanner` (`Core/Notifications/PauseRules.cs`) hold the
rules. It only sets the pace, never what a tick does. In a multiplayer game
only a player who may set the shared pace (`game.pace`) pauses it, for
everyone, from their own settings; the others' rules do nothing.

**Run to the next notification** (issue #710) is the button beside the speed
button, or `/`: the fastest speed until a notification of the chosen
importance or higher arrives (everything, notable, warnings, which is the
default, or critical), then pause, with the earlier speed ready to resume at.
A right-click on the button, or Settings, General, chooses the importance. It
is the "run until something needs me" of issue #635 (`Simulation.RunUntil`);
advisors the player muted do not stop it. An auto-pause during a run ends it
too.

## Pace and speed

**The calendar pace** (a day, a week or 30 days of calendar per hour of play at
1×) belongs to the game. A new game starts at **a month an hour** (issue #634),
the pace that fits growth: under the default ruleset's realistic times a
house, permit and works, takes under six hours of play at 1× and about twenty
minutes at 16×, against about a week of play at a day an hour at 1×; with the
new-game screen's fast construction it takes minutes. The player's last choice
is remembered, and saved games keep their own pace. A clock no game has set up
(content checks, tests) runs at a day an hour (`GameCalendar.ClockPace`). At
faster paces trips are sampled (one in 7 or 30, [PEOPLE.md](PEOPLE.md)
"Sampling and statistics"), so the streets look quieter than the figures.

**What a pace means** (issue #713) is said in play terms by
`Core/Calendar/PaceExplanation` (Unity-free, `PaceExplanationTests`): how long
a calendar day and 30 days take to play, how long a typical house takes at 1×
and 16× (two floors, 150 m², from the ruleset's `construction` and
`building_permits` at the game's construction speed), and what happens to
trips. It shows under the pace choice on the new-game screen, in the clock
button's tooltip (which also names F6 and the next pace), in the timeline
entry posted when the pace changes, and from the console's `pace`.

**Speed** steps are 1×, 2×, 4×, 8× and 16× (issue #635). A frame stops running
ticks once they have used 20 ms (`FrameTickBudget`, after four ticks, all that
1× ever asks for) and drops what is left over, so on a city whose ticks are
slow a fast speed runs slower than asked instead of stalling the picture. How
many ticks a frame runs never changes what they do. In a multiplayer game the
speed is the shared pace ([MULTIPLAYER.md](MULTIPLAYER.md), "Pace"); a machine
that cannot keep up catches up as it can and the others wait for it. For
running until a notification, see "Pausing". Not yet: showing the speed
actually reached when the frame budget holds it back.

## Refusals at the pointer

When the game refuses something the player did, the reason shows by the
pointer for a few seconds (issue #632; `UI/Hud/CursorRefusalHud`,
`CursorMessage`: 3.5 s, longer for a longer text, up to 8 s; the same text
again starts over, so a brush held where it may not paint keeps one message).

Tools do nothing for it. `SentCommands` listens to every command that applies
and raises `SentCommands.RefusalRaised` for this machine's player's, both in a
single-player game and in multiplayer (read from the copy that applied):

- **A command's own reason.** A public string property the command sets itself,
  named `Reason`, `Refusal` or `Error` (`CommandRefusalText`), English marked
  for translation or already translated; null when nothing stopped it. It also
  carries "Proposed: ..." when politics takes the request first. **A new
  command that can be refused needs such a property** and nothing else.
- **The office does not allow it**, or a cheat is off: `ApplyCommandsSystem`
  tells the same text as the timeline entry.

A tool that checks before it sends (a red preview) still says why in its hint.
A before and after replay says nothing. Not yet: commands that still do nothing
without a reason (many changes to a thing that is gone, `SetCrossSectionCommand`
clicked off a road, utility and mall removal that finds nothing).

## Adding to the HUD

New systems add their buttons without editing the HUD:

```csharp
HudRegistry.Register(new HudTool
{
    Id = "zoning.residential", Group = "Zoning", Order = 30,
    Name = "Residential zone", Icon = IconKind.LandUse, Key = "Z",
    IsActive = () => tool.IsOn,
    Toggle = () => tool.Toggle(),
    Hint = () => Translations.T("Paint where homes may grow."),
});

HudRegistry.Register(new HudOverlay
{
    Id = "traffic", Name = "Traffic",
    IsShown = () => overlay.Visible,
    Show = shown => overlay.Visible = shown,
});
```

A tool may name a Lucide icon (`LucideIcon = "map-pin"`) instead of an
`IconKind`; Lua plugins' tools do (`PluginToolsHud`, MODDING.md "Plugin
tools"). A tool added at run time whose id the built-in prefixes of
`ToolPermissions` do not cover says what it needs with
`ToolPermissions.Register(id, permission)`.

A family of tools can fold into **one toolbar button with a submenu**, so
the toolbar stays on one row: register a `HudMenu` for the group, and the
group's tools move into a submenu that opens above the toolbar, lined up with
the button and kept on screen. The button shows the pictogram of the group's
tool that is on (lit), or the menu's own pictogram. Turning a tool on by its
key opens its submenu; clicking the button again or Esc (with no tool on)
closes it. Further rows hold `HudMenuOption`s, choices that are not tools
(a road preset, a road's vertical mode, the brush size), grouped by `Row`:

```csharp
HudRegistry.Register(new HudMenu { Group = "Roads", Name = "Roads", Icon = IconKind.Road });
HudRegistry.Register(new HudMenuOption
{
    Id = "road.slope.terrain", Group = "Roads", Row = "vertical", Order = 200,
    Name = "Follow the terrain (G)", Icon = IconKind.RoadFollowTerrain,
    IsSelected = () => RoadTool.Vertical == RoadVerticalMode.FollowTerrain,
    Select = () => RoadTool.SetVertical(RoadVerticalMode.FollowTerrain),
});
```

An option with no `Select` is a read-out (the brush size); `Value` adds a
short text beside its pictogram. Roads and terraforming are folded this way:
roads offer straight, curved, bulldoze and roundabout, then a pictogram per road preset
(`Hud.RoadPresetIcon`, by preset id or road class), then the three vertical
modes, then the three roundabout sizes; terraforming offers its
five tools, then smaller brush, brush size and larger brush. Electricity,
water, sewage and storm drains (`UtilityHud`) are folded too, one menu each
with their families and the remove tool; their map modes, with groundwater,
are in the overlay list. The Opinion map mode (`OpinionOverlay`) tints the
ground from households' opinions and hosts its legend (a `MapLegend`) as a
`HudPanel` (see [POLITICS.md](POLITICS.md)).
The Accessibility and Walkability map modes (`AccessibilityOverlay`) tint the
ground from the accessibility number layers: jobs within 30 minutes by one
mode at a time (the legend's last row steps through on foot, by bike, by
public transport and by car), and the share of everyday needs within a
15-minute walk (see [LAYERS.md](design/LAYERS.md), "Accessibility and walkability").
The Traffic map mode (`TrafficHud`, drawn by `TrafficFlowView`) colours
road lanes by how fast their vehicles go against their free speed, with its
legend as a `HudPanel` too (see [TRAFFIC.md](design/TRAFFIC.md), "The traffic map mode").
The Mobile coverage in the streets map mode (`PhoneCoverageOverlay`, issue #578)
tints the ground along every street, footway, cycle track, tram track,
railway, monorail, cable car and ferry line by what a phone gets there at the busy hour, with a `MapLegend` of the
bands and a note of the generations (see [NETWORKS.md](design/NETWORKS.md),
"Telecommunications").
The demand indicator (`ZoningHud`) is a `MapLegend` titled Demand, shown
while a zoning tool is in hand or the zoning map is on: homes, shops,
offices, industry (and farms when one looked for land), each with its
demand and what is still wanted, and one line under them with the single
biggest reason (see [LAND.md](design/LAND.md), "Who builds: demand").

The **top problems list** (City problems in the City group, `CityProblemsPanel`,
issue #665) is a `PanelFrame` in the `Manage` slot with the five worst
problems ranked by people affected (then by places). Each row has the
problem, how many it affects, its commonest reason, **Go to** (the place
with the most people) and **Lens** (the map mode that explains it). It
counts again every three seconds while open. People are a building's
residents and the workers of the firm in it. What is wrong with a building
follows the same rules as the icons over the city (`ProblemFacts`, see
"Markers over the city"), so the two agree. The kinds: electricity,
water and sewage (for a building never connected, the lens is that map
mode), heating cut off, flood damage, households without a home,
residents looking for work (once unemployment passes the planning
advisor's threshold; lens: jobs within 30 minutes), high crime, traffic
gridlock (vehicles taken off the road in the last hour of play, one person
each) and abandoned buildings (they affect nobody, so they rank by number,
under every problem with people). The counting is `CityProblemTally`
(`UI/Inspect/CityProblems.cs`, Unity-free, `CityProblemsTests`). Not yet:
pollution and noise, missing public services, road access, and the list
for one district.

The **tool search** (Ctrl+F or the magnifier on the toolbar, `ToolSearchBox`,
issue #693) finds what is in `HudRegistry` as you type: toolbar tools and
panel buttons, submenu options (road presets among them), map modes, and
the panels with no button (residents, notifications, pause menu). Every
word must be in the name (the translated one or the English), the group or
the id; accents and case do not matter. Up, Down and Enter choose, Esc
closes. Choosing a tool takes it in hand (never off), an option opens its
menu and picks it, a map mode turns on (the others off). What the
scenario, an achievement or the player's office locks, and map modes still
to come, are listed greyed with the reason and cannot be chosen. A new
tool, option or overlay is found without doing anything. The matching is
`HudSearch` (Unity-free, `HudSearchTests`). Not yet: finding console
commands, settings, or things in the city (streets, lines, buildings).

Parking and buses (`TransportHud`) are two more menus: surface, multi-storey
and underground car parks; and bus depot, stop, stop with a shelter, tram
depot (pictogram: tram front), bus line;
each with the remove tool.

The lines and timetables panel (`LinesPanel`, B, also in the buses menu)
is one: every public transport line, its vehicle with what each choice
would need and cost, its timetable period by period, its stops and its
figures (see [TRANSIT.md](TRANSIT.md), "The lines panel").

The team panel (`TeamHud`, the Team button in the Politics group, or a
click on the player's role on the top bar) shows the offices, who holds
them and what the player may do about it (see [GOVERNANCE.md](GOVERNANCE.md),
"The team panel").

A tutorial step can light up any tool, submenu option or panel by its id
(`HudRegistry.Highlight`, gold outline `.os-highlight`; the overlay and speed
buttons answer to `overlays` and `speed`), so new buttons can be pointed at
without code; see [TUTORIALS.md](TUTORIALS.md).

A system with a panel of its own (politics, budgets, advisors) registers it
with `HudRegistry.Register(new HudPanel { Id = "politics", Root = element })`:
the HUD hosts it in its layer, so it blocks the tools under it, and the
owner shows and hides it.

Lua plugins add panels too, without C#: `PluginPanelsHud` gives every panel a
plugin declares a button in the Plugins group and a `HudPanel` (id
`plugin-panel.<package>/<plugin>/<panel>`), drawn from the lines the plugin's
`draw` function returns with the classes `.os-plugin-panel*`; its buttons act
through the command queue as the player. See "Plugin panels" in
[MODDING.md](MODDING.md).

A tool that a scenario can lock names its feature (`Feature =
Features.Terraform`, ids in `Core/Rules/RulesState.cs` and
[RULESETS.md](RULESETS.md)); the toolbar shows it greyed while
`RulesStateAccess.IsUnlocked` says no, and the tool itself should refuse too
(as `TerraformTool.Select` does, so its keys respect the lock). An overlay
registered with `Coming = "..."` is listed but disabled; the HUD
lists the planned map modes this way. Notifications come from anywhere with
`NotificationFeed.Post(calendarMs, area, importance, title, body, location)`;
an entry with a location moves the camera there when clicked. Advisors post
through the advisor board, which skips muted areas, and their entries carry a
"Mute this advisor" button; see [ADVISORS.md](ADVISORS.md).

Co-op roles (issue #375): a tool whose permission the local player lacks is
greyed and, in co-op, its tooltip names who holds it; a panel button that
needs no permission but belongs to an area (`CoopRoles.GrantsOfTool`: the
`economy.*` panels are finance's, `politics.panel` politics') is dimmed
(`.os-other-role`) when it is another role's, and still opens. Groups that
are wholly another role's go to the end of the toolbar, the first of them
marked `.os-other-roles`. The HUD rebuilds the toolbar when
`CoopRoles.Signature` changes. A new panel tied to an area should get an
entry in `CoopRoles.GrantsOfTool`. Outside co-op nothing of this shows. See
"Co-op roles" in [MULTIPLAYER.md](MULTIPLAYER.md#co-op-roles).

Saved games appear on the load page through `GameCatalog.ListCities`, `Open`
and `Delete`, set by `UI/Saves/SaveGames.cs` (see [SAVES.md](SAVES.md));
scenarios will set `ListScenarios` (M3). The pause menu's Save and Load pages
use the same code. The page groups saves by city, the city saved last first:
a picture of the city, its name, residents, date and when it was saved, then
its saves (Delete, Open), and **Earlier versions** behind a button
([SAVES.md](SAVES.md) "Saves of a city"). A save from before pictures shows an
empty frame and no resident count.

The start menu has **Continue** above its pages (#640, `MainMenu`): one
click opens the newest save (`SaveGames.Newest`), named under the button,
through the same `GameCatalog.Open` as the load page, so the content
pre-flight asks first when it has to. Without a save there is no button.

The start menu's **Content** page (`ModsPage`, #593) has three tabs and
opens on the first each time: **Installed** ("Open the content folder",
"Refresh", the set's health check, the package list with its category tabs,
search and filter, and whether the set will load), **Browse repositories**
(`RepositoryPanel`) and **Git** (`GitContentPanel`, "Add from git"). A tab is
built when it opens. A job started from an installed item ("Update to",
"Update now") shows its progress on the Installed tab, with the question
before a Git LFS download.

## Pick from the world, and measuring

**Pick from the world** (#694, `Presentation/Tools/PickTool.cs`, the choice
between candidates in `PickChoice.cs`): the key left of 1 (`Key.Backquote`,
by position; the hint shows what the player's layout prints on it) takes up
the tool and options for what is under the cursor, as listed in
[COMMANDS.md](COMMANDS.md). It sends no commands. Locks and co-op roles
work as for the toolbar: the HUD puts a locked tool down again. The HUD adds
a line naming the key under the hint of the road, zoning, props, public
service and utility tools. Not yet: parking, stops and depots, lines,
cable cars, ferries, walls, canals, dams and the other tools of their own;
a road's retaining walls, dig method, tunnel bores and end height are left
as the road tool had them; a prop's row spacing is not read back.

**Measure** (#705, `Presentation/Tools/MeasureTool.cs`, maths in
`MeasureMath.cs`): a ruler button in the planning group of the toolbar.
Click point after point; the hint gives, with the point under the cursor,
the distance on the map and along the ground, the height difference from the
first point to the last, the slope, the straight line through the air, the
climbing and falling on the way and the range of heights, and from three
points the area inside the outline and the outline's length (none when it
crosses itself). All in the player's units (`DisplayUnits`; small areas by
`SurveyArea`). Heights are the ground's, the bed under water, sampled every
4 m. It changes nothing and needs no permission; while it is on, clicks do
not inspect and Esc is its own. Not yet: snapping to roads or buildings,
measuring on a bridge's deck or in a tunnel, figures drawn beside the lines
on the map, and keeping a measurement.

## Slots

The HUD's screen is cut into named slots (issue #454, `UI/Hud/HudLayout.cs`,
the HUD design's "The screen"): `HudSlot.Status` (top), `Selected` (left,
the card of what was clicked), `Manage` (right, one manager panel), `Lens`
(bottom right), `Dock` (bottom), `Toasts`, `Tutorial` and `Modal`. A slot
shows one thing at a time. A panel asks for its slot when it opens and says
when it closes:

```csharp
HudLayout.Open(HudSlot.Manage, "statistics", () => SetOpen(false), shown => m_Panel.SetShown(shown));
...
HudLayout.Closed("statistics");
```

Opening something in a held slot closes what was there (its owner's close
is called), unless that is pinned: a pinned panel steps aside, hidden but
still open, and comes back when the newcomer closes. Pins are kept by id.
Esc closes the newest unpinned frame before it reaches the pause menu
(`HudLayout.CloseNewest`, from the HUD's Esc), and a click on nothing closes
the selected card unless it is pinned (`CloseUnpinned`). The bookkeeping is
`HudSlotBook` (`UI/Hud/HudSlots.cs`, Unity-free, `HudSlotsTests`).
`HudLayout.Place(element, slot)` positions an element by its slot's class
(`.os-slot-selected`, `.os-slot-manage`... at the end of `Common.uss`, so
they win over a panel's own anchor).

Documents are drawn in a fixed order (`HudLayers`): the HUD (0), windows
with a document of their own (1: statistics, budget and economy), the
camera's (10), the modal layer (80), multiplayer notices (90) and the
console (100). The pause menu and its pages live in the modal layer
(`HudLayout.ModalRoot`), so no window covers its backdrop; tools ignore
clicks on it. That order only counts between documents on GameObjects with
no `UIDocument` above them: Unity nests a document under its parent's, where
it is ordered only among its siblings and shares the parent root's height. So
the modal layer's GameObject has no parent (issue #597, where the pause menu
sat low, behind the toolbar). The camera overlay and the photo panel are
still nested in the HUD's document (photo mode hides the HUD through it).
Every modal is a `.os-modal-backdrop`: the pause menu and its pages, the
save question and the scenario's end are in the modal layer; the content
pre-flight has a document of its own (95), the lobby one at 50, and the
new-game screen's map building and the join refusal sit on top of their
screen's own document.

In slots now: the selected card (`Selected`), and the statistics window and
the notification feed (`Manage`: opening one closes the other). Not yet
(#456): every other panel moved into its slot and frame (budget and
economy, politics and team, people, lines, junction, lane editor,
districts, plugin panels, the scenario editor, the follow chip and photo
mode), and the status bar, dock, lens box and toasts as slots.

## Next-goal card

In a sandbox (not in a scenario, the scenario editor or while a tutorial
runs), a small card in the bottom left (`NextGoalsHud`) offers **up to three
soft suggestions** from the city's state. Nothing requires or rewards them.
Each has a cross ("not this one": not offered again while the city is open),
those about a place have a button that moves the camera there, the card's
own cross hides it until the city is opened again, and **Settings →
Next-goal card** turns it off for good. It steps aside while the selected
card is open. It reads the simulation every five seconds and changes nothing;
nothing of it is saved.

What it says is `NextGoals.Suggest` (`UI/Hud/NextGoals.cs`, Unity-free,
`RewardsTests`), the most pressing first:

1. a first road, then zones beside it;
2. electricity and water for the first buildings;
3. buildings never connected to a network the city has, by their side of the
   city ("Connect water to the north block");
4. power, water or sewers short of demand (below 98 %);
5. jobs (more than 10 % out of work, from 200 residents);
6. a fire station (from 300 residents), health care, a first transit line
   and a park (500), police (1 000), a district (2 000).

The next population to reach ("Reach 500 residents": 100, 500, 1 000,
2 500 ... 1 000 000) always keeps one of the three places once there are
buildings. A service category the loaded packages do not have is never asked
for. Not yet: weighing each city's ruleset (what its residents expect), and
suggestions about traffic or the budget (the advisors warn about those).

## Panel frame

`PanelFrame` (`UI/Common/PanelFrame.cs`, issue #455) is the frame panels
share: a picture (a pictogram until the thumbnail service, #466, gives a
render: `SetPicture`) and a title with a line under it (`SetTitle`), a row
of tools (`Tools`: back and forward), a pin (keep it open while playing) and
close, a line under the header (`Under`: the selected card's trail), the
co-op line saying whose decisions these are (`SetRoleNote(toolId)`, from
`CoopRoles.PanelNote`; hidden outside co-op and for the player's own), tabs
through `Ui.TabView` (`SetTabs`) and the body (`Body`, in a scroll view
unless made without). The frame lives in a slot: `Open` takes it, `Close`
gives it back, `Closed` tells the owner however it closed. Styles are
`.os-frame-*` in `Common.uss`.

```csharp
var frame = new PanelFrame("statistics", HudSlot.Manage, IconKind.Statistics, "Statistics");
frame.SetTabs(tabs, Tab.Population, (tab, page) => Fill(tab, page));
frame.SetRoleNote("statistics");
HudRegistry.Register(new HudPanel { Id = "statistics", Root = frame.Root });
frame.Open();
```

Used now by the selected card and the dam and river cards. Not yet (#456):
the other panels' hand-built headers (`os-politics-header`,
`os-timeline-header`, `os-econ-header`...) replaced by it, and the
Politics and Timeline tabs moved to `Ui.TabView`.

## Charts

`Chart` (`UI/Common/Chart.cs`) is a line or bar chart any panel can use:

```csharp
var chart = new Chart { Format = v => DisplayUnits.Money(v / 100.0) };
chart.SetData(ChartKind.Line, monthLabels, monthTitles,
    new ChartSeries("Income", income), new ChartSeries("Spending", spending));
```

Series names are English, marked `[Localised]` and translated when shown; a
NaN value leaves a gap (a lone value between gaps is a dot). The value axis
has round ticks (1, 2, 2.5 or 5 times a power of ten) and reaches zero
unless `IncludeZero` is off (bars always do); a few column labels are shown,
the last always; two or more series get a legend; hovering a column shows
its title and every series' value. `AxisFormat` writes the axis shorter
than the tooltips (12 k, 3.5 M). The arithmetic is in `ChartMaths`
(`UI/Common/ChartMaths.cs`), Unity-free and tested in .NET
(`ChartMathsTests`). The look is `.os-chart` in `Common.uss`: the plot's
height, and the series, grid and zero-line colours as `--os-chart-1` to
`--os-chart-6`, `--os-chart-grid`, `--os-chart-zero` and `--os-chart-mark`,
read by the chart. `SetMarks` (after `SetData`) takes a note per column (or
null): a marked column gets a thin line with a flag, its tooltip ends with
the note, and the legend says so.

## Inspecting

With no tool in hand, a left click on the city opens the inspect panel
(`InspectPanel`, `UI/Inspect/`) on what is under the cursor, refreshed about
once a second; a click on nothing closes it (unless pinned), and so does Esc. Clicks on panels are left alone,
and so is any click while a toolbar tool is on, except the land-use plan
(Planning group) and the buttons that only open a window
(`InspectPanel.Windows`: statistics, budget, economy, politics, team, lines).
With the transit lines map mode on, a click near a line opens that line in
the lines panel instead.

Each kind of thing is an `IInspector`, registered with
`InspectPanel.Register`: it picks (the nearest hit along the camera ray, in
front of the ground) and fills an `InspectView` (a title, sections and rows
of a pictogram and a value, the explanation as a tooltip). The panel asks
every inspector and opens the nearest hit, so households, vehicles and firms
can add theirs without touching the frame.

The panel is the selected card (issue #458): a `PanelFrame` in the
`Selected` slot. It keeps a history (`SelectionHistory`, Unity-free,
`SelectionHistoryTests`): every thing opened, by a click or a link, goes
after the one shown (what was ahead of it is dropped); back and forward in
the header walk it, and a trail under the title (the last four, school >
pupil > household) jumps to any of them. Things that are gone leave the
history, and the card shows the one before. Closing the card forgets it; a
pinned card stays when the city is clicked where nothing is. While filling,
an inspector may also call:

- `view.Tab("Homes and jobs")`: the rows after it go on a page behind that
  tab (`Ui.TabView`); rows before the first tab are the key figures above
  the tabs. The tab opened stays open across refreshes.
- the action row along the card's foot: `view.Follow(target, following)`
  (the camera follows it), `view.GoTo(point)`, `view.Lens(overlayId)` (turns
  that map mode on, the others off), `view.Edit(toolId)` (takes that build
  tool in hand, greyed when the player's office may not use it, #412).
- `view.Role(toolId)` for the co-op line, `view.Picture(texture)` for a
  rendered picture, `view.Add(element)` for a chart or a row of buttons.

The building card's homes and jobs, services and surroundings are tabs; it
offers Go to and the land value lens. A road's card offers Go to, the
traffic lens and Edit (the road tool's upgrade). A vehicle's offers Follow,
Go to and the traffic lens.

`WaterworksInspector` (#569) picks walls, levees, quays (`InspectTarget.Id`
the wall's id) and canals (the negative of the canal's id) within 12 m of
their line, and puts their gates and repairs on the card as buttons: repair
a breach (priced), open or close each gate or all of them, add a gate where
the wall was clicked (priced), remove the wall or fill in the canal, each
through the click tools' command, the command's answer shown under the card.
`DamInspector` and `RiverInspector` (#581) are the dam's and the river's
cards (see design/DAMS.md and MAPS.md): the dam's on a click within 30 m of
its wall, with its water account, operating buttons and the past year drawn;
a river's on a click on its stretch, with links down the river and to its
dams.

Not yet: network pieces other than roads, walls and canals (#411, #435),
Edit opening the edit card on that very piece rather than the tool (#412),
the follow chip and photo mode in the Selected slot (#456), and rendered
pictures (#466).

`BuildingInspector` (issue #88) picks buildings by a ray against their boxes
(no colliders; `InspectMaths.RayBox`, Unity-free and tested in .NET with
`InspectTests`). It shows the zone and main use, storeys and basements, its
building or demolition stage and date, floor area by use, parking and size,
homes and jobs, the firm in its premises (`FirmSiteSlot`) with its workers
(living in the city or commuting in), last month's profit and what holds it
back, each utility with an outage told from a building never connected
(`UtilityService`, `UtilityHookup.Missing`), heating, broadband and
television, the land-use plan where it stands, quality of life and
healthcare there, and the harm of sewage and floods nearby. The texts are in
`BuildingFacts`, also Unity-free. Its homes list the households living
there (`Household.HomeBuilding`, issue #257), each a link to the household
panel. While households only live in stand-in homes (`StubHousingMarket`, on
a grid, not in buildings) the panel says so. Noise
and air pollution are not simulated yet.

`HouseholdInspector` (issue #89) shows a household (`InspectTarget.Id` 0) or
one of its people (`Id` = `Person.Id`). The household: its kind, members and
the day it moved in, its home (a link to the building when there is one),
last month's income, rent and its share of income, living costs, savings or
debt, satisfaction, commute, cars, each member (role, age, what they do, a
link to the person) and the day's trips. A person: sex and birthday, the
household (a link back), what they do, health, education, skill and days
worked, religion, the job (wage, shift start, the building they work in when
the job market is not the stand-in) or months looking for work, school or
university, and their own trips. The day's trips are planned again with
`DayPlanner.Plan` (same seed, so the same plan as the morning's, every trip
rather than only those driven at fast paces); those already begun are green.
Texts and tones are in `HouseholdFacts` (Unity-free, `HouseholdInspectTests`).
It opens from the building panel's residents, from the eye button on the
population panel (each click the next household by id), and from its own
links. It is not registered for clicks on the map: someone travelling is in
a car or on foot in traffic, which the vehicle inspector picks; it can open
the traveller's household with `HouseholdInspector.Open(household, personId)`.
Not done yet: picking pedestrians, and showing each trip's chosen mode and
real travel time (the panel estimates it from the distance).

`FirmInspector` (issue #91) shows a firm: `InspectTarget.Id` is the firm's id
(`EconomyWorld.FirmById`), the entity the building it works in. It opens from
the firm row of the building panel (a click on the map picks the building,
so it is not registered for clicks) and links back to the building. It shows
the industry and what it does, the day it was founded, whether it is open now
(its hours, an outage that shuts it, or closed for good) and its opening
hours (`Firm.Hours`, issue #272), how it is doing by the rules that close
firms (months idle or at a loss, debt), and what holds it back today: the
share of its usual work it does (`Firm.WorkPermille`), each utility missing
at its premises with what it would leave on its own (`FirmFacts.Holdbacks`,
from `FirmOutages`), and inputs with less than a day's worth in stock. Then
its jobs, workers and open jobs by skill with their average wages and where
they live; last month's and this month's accounts (sales, exports, inputs,
freight, wages, rent, taxes, profit), cash or debt and any tax relief; its
premises, rent and assessed value (`IFirmSites.TryGetSite`); its stock of
each good it makes, uses or sells, with days of stock, prices and yesterday's
sales; and the deliveries on their way from its suppliers and to its
customers (`EconomyWorld.ShipmentsOf`, the economy's shipments in transit).
Texts and tones are in `FirmFacts` (Unity-free, `FirmInspectTests`). Not
done yet: the owner (issue #274), a history longer than two months (the
economy keeps only `LastMonth` and `ThisMonth` per firm), and suppliers and
customers beyond the deliveries now on the way (the economy does not keep
who it traded with).

`VehicleInspector` (issue #90) picks vehicles in traffic by a ray against a
box per vehicle (each car of a train along the way it came,
`TrafficSim.GetPoseBehind`), plus a line's buses, trams and trains standing
at a stop, where `TrafficPresenter` draws them. A traffic agent is kept by
its id (`InspectTarget.Id` ≥ 0: a car, an electric car, a bicycle, a van or
lorry); a line's vehicle by its line and run (`VehicleFacts.RunTarget`, below
zero), since it leaves the traffic at every stop and each leg is a new agent.
The panel closes when the trip ends. It shows the kind and the model drawn
(picked the way the presenter picks it, or the line's vehicle type), the
speed against the limit where it is for a vehicle like it (heavy vehicles,
water on the street) or why it stands (a red light, giving way, a stop sign,
crossing traffic, no room past the junction, a level crossing, a queue, a
train held at a signal, a passing place), how far it still goes and how long
it has been on its way. A line's vehicle adds the line and operator, the next
stop and the terminus it heads for (stops numbered as in the lines panel),
passengers against seats and capacity, and a trolleybus's battery; a car its
parking where it goes and, electric, its battery (as it set off) and whether
it stops to charge or runs flat; a delivery the goods and weight
(`EconomyWorld.TryGetShipment`, else the cargo class) and the buying firm or
the edge of the map. A button has the camera follow it
(`VehicleCameraTarget`, found again every frame by the same id), and
`VehicleRouteView` draws the rest of its route as a ribbon (in the line's
colour for a line's vehicle) with a disc where it ends. The read-only hooks
are `BusService.TryRunOf`, `ParkingTraffic.TryCarTrip` and
`TrafficFreightCarrier.TryOnBoard`. Texts and tones are in `VehicleFacts`
(Unity-free, `VehicleInspectTests`). Not done yet: who is in a car (car
trips carry no household, so the panel cannot link to
`HouseholdInspector`), the origin of a trip and the route of a line's vehicle
standing at a stop (its next leg is not routed until it leaves). The
camera's own follow button and the citizen cam reach the same vehicles,
people and buildings through `UI/Camera/CityCameraTargets.cs` (see
docs/CAMERA.md).

## Markers over the city

`UI/Markers/CityMarkers.cs` draws three things over the city in a HUD layer
that takes no clicks (photo mode and screenshots hide it with the interface;
the underground views hide it too). Markers over the city, in the City group,
opens a window that turns each of them off, and each kind of problem icon on
its own; the choices are this machine's (`UserSettings`), not the city's.

- **Problem icons** (issue #662) over finished buildings: abandoned, no road
  access, no power, water problems, sewage problems, not enough workers, too
  few customers, high crime. A building shows the icon of its most urgent shown
  problem, with "+2" for further ones; red where the inspect panel's line is
  bad, amber where it is a warning. An abandoned building shows only that. The
  rules are `ProblemFacts` (Unity-free, `CityMarkersTests`), which the city
  problems list uses too. A utility is in trouble when the inspect panel's
  line about it is a warning or bad (so low, high or short water counts); not
  connected counts only once the building is "never connected" by the game's
  rule (`UtilityHookup.Missing`: a network the city has, 12 hours after
  finishing) or after the network had reached it. Workers under half the jobs the firm
  wants, a week or more after it was founded; for a shop, last month's sales
  under `Firm.WeakSalesCents`, and for a service no takings last month, once it
  has traded 62 days; the crime index from the High level (30). No road access
  is worked out by the interface only: no street's edge within 30 m of the
  middle of the plot's front or of the building (`RoadReachGrid`; rail and
  tram track of their own and tunnels do not count).
- **Sites and road works** (issue #670): a bar and the days left over every
  building site (waiting for its permit, it is empty), demolition, road works
  (`RoadWorks`) and tunnel being dug (`SiteProgress`). Works on several
  segments close together share one bar on screen.
- **The hover card** (issue #663, `HoverCard`): with the pointer and camera
  still for a quarter of a second where a click would inspect, a short card on
  the building or road under it. A building: its zone, use and storeys, homes
  and jobs, then its site's stage and days left or its most urgent problem, in
  the inspect panel's words (and how many more). A road: its name, class,
  speed limit and length, then its works, a tunnel being dug or closed by a
  fire, or a worn surface. A vehicle in front gets no card.

The cost does not grow with the screen: 200 buildings are looked at a frame,
in rounds at least a second apart; five times a second `MarkerSelector` picks
what is drawn (on screen, within 1.2 km for icons and 2 km for bars, nearest
first, none on top of another, at most 150 icons and 40 bars); only those,
from pools, move each frame. The streets grid is rebuilt only when the road
network changes. The hover card searches the city once each time the pointer
comes to rest.

Not yet: icons hidden behind hills or taller buildings (they show through),
clusters when zoomed far out, and bars over works other than building,
demolition, road and tunnel works.

## Statistics window

The Statistics button in the City group (`UI/Hud/StatisticsWindow.cs`) opens
a window with a tab per area; it redraws every two seconds when the figures
change.

| Tab | Charts | From |
| --- | --- | --- |
| Population | Residents and households, workers and job seekers (every month kept, then now); births, deaths and moves (the last 24 months); residents by age, men and women | `PopulationMonth` (ten years), `PopulationStats`, `AgePyramidBand` |
| Budget | Income and spending; surplus or deficit; balance at the end of each month | `MunicipalBudget.History` (`BudgetMonth`, three years) |
| Economy | Firms; residents working, commuting in, jobs open, looking for work; imports | `EconomyWorld.History` (`EconomyMonth`, three years, saved; see [ECONOMY.md](ECONOMY.md)) |
| Traffic | By month: trips by road vehicle, by bike, on foot and by public transport; the average trip; speed against the limit; trips given up and gridlocks. Now: moving, waiting to leave, average trip, tolls; how trips ended since the game began (arrived, no route, gridlock, stuck, flooded, road works) | `NetworkHistory.Traffic` (`TrafficMonth`, ten years, saved), `TrafficSim.Stats` |
| Utilities | Now: share of demand met for power, water, sewers, treatment, gas, heat and fibre; buildings not connected, with a problem, flooded. By month: share of demand met for each utility asked for; lines tripped, loads shed, buildings without water, buildings with a supply problem, at their worst | `UtilityStatus`, `NetworkHistory.Utilities` (`UtilityMonth`, ten years, saved) |
| Before and after | The day after a mark, played without and with the player's changes, side by side | `BeforeAfterSession`, below |

Traffic and the utilities' history (issue #590) is kept by
`NetworkHistorySystem` at the end of each tick of the game's own world: what
the traffic totals grew by (they restart on a load: a lower total counts from
zero), each new solve of the networks, and at the start of a month the month
before is closed (`NetworkHistory.CloseMonth`). It is saved
(`statistics.networks`, see [SAVES.md](SAVES.md)) but is each machine's own,
so a multiplayer game does not hash it. Trips on foot are the household
trips walked through traffic that arrived (`HouseholdTrafficStats.WalksArrived`,
saved with them in `people.trips-in-traffic` version 4); trips by road vehicle
are the arrivals that were neither bike rides nor on foot. Months from before
history version 3 show no trips on foot (a gap in the chart).

### Events marked on the charts

Every chart whose columns are months marks what happened (issue #672):
elections (the winning party and the turnout), disasters that struck,
policies enacted, changed or repealed (city-wide or in a district) and big
builds. A big build is one project paid for at 5 % of the ruleset's
starting cash or more (`CityChronicle.BigBuildBp`; one command's payment,
so a long road drawn in several pieces counts piece by piece). The charts of
"now" figures, the age pyramid and the before-and-after tab are not marked.
A tooltip names up to six events of a month and counts the rest.

The events are the city's chronicle (`Core/Chronicle/CityChronicle.cs`,
Unity-free, `ChronicleTests`). `ChronicleSystem`
(`Simulation/Chronicle/ChronicleSystem.cs`) feeds it every five seconds of
play from the politics' elections, the disaster scheduler and the policy
book; big builds come from `MunicipalBudget.ProjectReported` for the local
municipality's budget. Nothing in the simulation reads it. It keeps the last
2 000 events and is saved (`statistics.chronicle`), each machine's own.
Loading a save from before it marks again the elections, the disasters the
scheduler still remembers (the last 32) and the policies still in force;
earlier repeals and big builds are not known. A policy enacted and repealed
between two looks is not marked.

## Year in review

When a calendar year ends while playing, one screen shows it
(`UI/Hud/YearInReviewPanel.cs`, issue #655): the residents and their change,
the year's income, spending and what is left (loans taken and repaid left
out) and the cash at its end, approval of the mayor now and a year ago, the
happiest and unhappiest district (the average satisfaction of the households
living in it; a district needs five households, the unhappiest needs two
districts), and the year's events from the chronicle (up to 20, the rest
counted). It is a frame in the Manage slot: it does not pause the game, and
its close button or Esc dismisses it. "Do not show this each year", or the
General setting "Year in review", switches it off; the Statistics window's
Population tab opens the last one again either way. The figures are in
`Core/Chronicle/YearReview.cs` (Unity-free), taken at the first look of the
new year and saved with the chronicle, so loading a save does not open it.
A record that began part way through a year (a new game, an older save)
says so.

| Grade | A | B | C | D | E |
| --- | --- | --- | --- | --- | --- |
| Population, change over the year | +5 % or more | +2 % | no loss | down to -3 % | less |
| Budget, what is left of the income | 10 % or more | in balance | down to -5 % | down to -15 % | less, or overdrawn |
| Approval at the year's end | 65 % or more | 55 % | 45 % | 35 % | less |

The year as a whole is the average of the grades there are, a half going to
the worse. The budget is not graded with unlimited money or when no month of
the year closed, nor approval without politics.

Not yet: grading what the city was aiming for (a scenario's objectives),
comparing with earlier years, and a list of past reviews (only the last is
kept).

### Before and after

The Before and after tab (`UI/Hud/StatisticsWindow.Compare.cs`) borrows A/B
Street's comparison: what would the same day have been without my change?

1. **Mark the city as it is now.** `BeforeAfterSession.Mark` keeps the save
   chunks of the city (`WorldSaver.Capture`) in memory, and from then on every
   command the game applies (`CommandQueue.History`) as a `ReplayAction`: a
   private copy of the command, with every `Entity` it names (fields of type
   `Entity`, `Entity[]`, `List<Entity>`) written down as a `PersistentId`.
   An action that names something with no id (built after the mark) cannot be
   replayed; the tab counts them.
2. **Change the city**, and play on or not.
3. **Compare the day after the mark.** The city pauses and saves itself to
   memory. `DayReplay` (Commands) restores the mark into a second world made of
   the simulation systems only (`SimulationTickGroup` and below; scripts,
   politics and mods' Lua are left out, in both halves) and runs a game day of
   ticks, a slice per frame: first without the actions, then with each on the
   tick it was first applied on. Each half's measures (`BeforeAfter.Measure`:
   trips made, average trip time, trips given up, gridlocks, still moving at
   the end, trips started, tolls, change in money, residents and unemployment
   at the end) are compared with `BeforeAfter.Compare`, which marks each change
   better or worse by the measure's direction.
4. The replays share the game's static sessions (economy, markets, politics,
   the notification feed's contents...), which their loads and systems write,
   so the city is then **reopened from the memory save**, exactly as loading a
   save opens it (`GameFlow.ReopenCity`), and the tab shows the result. The
   mark and the kept actions survive the reopen; unsaved changes stay unsaved.
   While the replays run, the paused city's panels may show the replay's
   figures. The replays' notifications raise no toasts
   (`NotificationFeed.Silent`), and their commands never touch the game's queue
   or history (`CommandQueue.Isolate`).

Not in a multiplayer game (issue #545): the replays write the shared static
sessions while the lockstep world keeps ticking (a session's city cannot
pause for one player), so that machine's state would diverge, and reopening
the city leaves the session. In a session the tab says so and offers neither
Mark nor Compare; `BeforeAfterSession.Mark` and `Start` refuse too
(`BeforeAfterSession.Unavailable`).

The mark is not saved: it lasts until the game quits, another city opens or
the player forgets it. Not done yet: trip time percentiles and per-trip
comparisons (the traffic totals only give the mean), comparing a span other
than one day, keeping several marks, a chart of the two halves over the day,
and running the replays without reopening the city, which needs the
simulation's static sessions moved into the world.

## Text

The game is written in **British English (en-GB)**, and that English is the
key of every translation (gettext style). Translators work from
`StreamingAssets/Languages/openskylines.pot`; their guide is
[TRANSLATING.md](TRANSLATING.md). **Every text a player can read goes through
the translations**; a check fails the build otherwise.

How to write UI text:

| You want | Write |
| --- | --- |
| A label, button, field or tooltip | `Ui.Text("Settings")`, `Ui.Button("Quit", ...)`, `Ui.Field("Resolution", control)`, `Ui.IconButton(icon, "Pause (Space)", ...)`, `Ui.LocaliseTooltip(element, "...")`. They translate, and re-translate when the language changes |
| Text built in code | `Translations.T("New game")` |
| Values in it | `Translations.T("Welcome to {0}", city)`: a format string with placeholders, **never** `$"Welcome to {city}"` (an interpolated string is a different key every time, so it can never be translated) |
| A count | `Translations.N(count, "{0} household", "{0} households")`: languages have up to six plural forms; never pick singular or plural yourself |
| The same English with two meanings | `Translations.TC("verb", "Load")` and `Translations.TC("electrical", "Load")` |
| English kept in a table or field, translated when shown | `Translations.Mark("Off")` (or `Mark("month", "May")` with a context) so the tools find it; show it with `T`/`TC` |
| A parameter or field that takes English | Mark it `[Localised]` (`[Localised("unit")]` for a context), as `Ui.Text`, `HudTool.Name`, `HudOverlay.Coming` and `ConsoleCommand.Help` are; the code that shows it translates it |
| Distances, areas, speeds, money | `DisplayUnits.Length(metres)`, `Height`, `Area`, `Volume`, `Speed`, `Temperature`, `Money`, `Number`: metric or imperial by the player's setting, numbers in the language's style |
| Dates | `GameDates.Day(ms)`, `GameDates.Short(ms)` |
| A name, a number, a key, a brand | `Ui.Raw(text)`; a literal with words in `Ui.Raw` needs `// i18n-ignore: why` on the line |
| A note for translators | A `// TRANSLATORS: ...` comment on the line above |

Rules of thumb: whole sentences, not pieces glued together (word order
changes between languages); no text in images; leave room, since other
languages run longer than English. Notification titles and bodies are
translated when posted (`NotificationFeed.Post(..., Translations.T("..."))`).
Developer-only text (logs, exceptions, the F3 debug overlay, console
command names) stays in English.

**Checks.** `dotnet test DotNet/OpenSkylines.Pure.sln` (plain .NET 8,
no Unity) tests the localisation code and fails on:

- a literal with words reaching the screen untranslated: UI Toolkit `text`,
  `tooltip`, `label` or `title`, `new Label("...")` and other controls,
  `Ui.Raw("...")`, notification titles and bodies;
- an interpolated string given to `T`, `TC`, `N` or a `[Localised]` member;
- a template that is out of date with the code: run
  `dotnet run --project DotNet/OpenSkylines.I18n -- extract` and commit
  `openskylines.pot` with your change (the template only: the `.po` files
  come from Weblate).

A language file with broken placeholders or plural forms does not fail
anything (issue #594): it is a warning, and the game leaves the broken entry
out and shows the English.

`dotnet run --project DotNet/OpenSkylines.I18n -- check` prints the same
problems with file and line, and the language files' warnings; `-- audit` also lists word-like literals it cannot
classify, to look over by hand. In the game, the console command
`language qps-ploc` switches to a made-up language that shows every translated
text accented and in brackets: anything still in plain English skipped the
translations.

## Settings

Four tabs, all saved in `settings.json`. A choice (a toggle, a segmented
button, a list) is applied and saved at once; a slider puts only its own
setting to work while it moves (a channel's volume, the interface size or
the render scale, each step of 5 %) and writes `settings.json` once it has
rested for 0.4 s or the page closes; the map server fields save on Enter or
on leaving the field, not on every key (issue #561):

- **General**: language (English plus every installed translation, see [TRANSLATING.md](TRANSLATING.md)), units, interface size, keys on buttons (accessibility, off by default: shows each button's keyboard key beside its pictogram; the key is always in the tooltip), the year in review, advisors, notification filter, what pauses the game and where a run to the next notification stops (see "Pausing"), map data servers.
- **Graphics**: full screen, resolution, vertical sync, frame rate limit, quality preset, render scale, shadow distance, antialiasing. Render scale, shadows and antialiasing change the URP asset, so they only apply in a player build; the editor keeps the project's asset untouched.
- **Sound**: master volume and the mixer's channels (city sounds, ambience, interface), mute in the background; problems in sound packages are listed here. See [AUDIO.md](AUDIO.md).
- **Music**: on or off, volume, shuffle, the music source (pictograms: game music, system media, automatic) and the playlist: previous, play/pause, next, tracks to leave out, click a track to play it. `MusicPlayer` plays the music of the loaded packages and the player's own files in `<persistent data>/Music`. On the top bar a music button (a note, or headphones for the system media source) opens a mini player beside it with the track's name and previous, play/pause and next; with the system media source they pause and skip the music another app plays (see [AUDIO.md](AUDIO.md)). The top bar also shows the city's name and the player's role beside it: their office ("Mayor"), "Acting …" for one they run until someone is appointed, or "God" in god mode.

## Credits

The menu's Credits page has four tabs. The first three are **Licence** (the game's `LICENSE`,
MIT), **Credits** (`Assets/ThirdParty/CREDITS.md`) and **Third-party
notices** (every licence and notice under `Assets/ThirdParty/`, headed by
its project folder, such as `ABStreet/NOTICE.txt`). A player build reads them
from `StreamingAssets/Licences`, copied there after the build (see "What a
player build carries" in [CI.md](CI.md)); the editor reads the repository's
files where they are, so there is one copy to keep up to date. The page's
own words are translated; the licence texts are legal documents and are shown
as written, one label per paragraph with rich text off.

The fourth, **Support the project** (issues #407, #623), shows how to donate:
the Buy Me a Coffee address with a button that opens it, a button that opens
FUNDING.md (every way to give), the Bitcoin address
(`Core/Licences/Donations.cs`), its QR code and a **Copy address** button. The
QR code is stored in `Donations.BitcoinQr` as rows of modules and drawn into a
small point-filtered texture at run time, so it stays sharp at any scale and
needs no texture asset; `docs/images/donate-bitcoin.svg` is the same code for
FUNDING.md. Both were made offline with a standard QR encoder (error
correction M) and checked to decode back to the `bitcoin:` link;
`DonationsTests` checks the address's bech32 checksum, the code's structure and
format information, that FUNDING.md and the SVG carry the same address and
code, and that the README, CONTRIBUTING and `.github/FUNDING.yml` lead there.
If the address ever changes, regenerate the code and the SVG from the new
`bitcoin:` link and update FUNDING.md.

## Console

**Ctrl+Shift+C** opens and closes the console, in the menu and in a city.
Enter runs a command, Up and Down walk the history, Tab completes, Esc
closes. `help` lists the commands: `cheats`, `pause`, `speed`,
`pace day|week|month`, `date`, `notify`, `language`, `version`, `clear`,
`save`, `load`, `saves`, `autosave`, `statehash`, and the utilities'
`power`, `water` and `utility`.

- **Cheats are not chosen in the console.** `cheats` only says which cheats
  the running game has; they are chosen on the new-game screen (above).
- **Commands that change the simulation go through the command queue**
  (`pace` enqueues `SetCalendarPaceCommand`); local things (game speed,
  what the menus show) change directly. Systems add commands with
  `ConsoleCommands.Register(new ConsoleCommand { Name, Usage, Help, Run })`.
- While the console or any text field has the focus,
  `ToolCoordinator.TextInputActive` is set and the tools, the camera keys
  and the speed keys ignore the keyboard.

## Developer switches

| Switch | Effect |
| --- | --- |
| `-osuipage new\|editor\|load\|content\|achievements\|tutorials\|settings\|credits` | Open a menu page (`mods` still opens Content; `editor` is the Scenario editor) |
| `-osuitab real\|generated\|existing` | Open a new-game tab |
| `-osuitab graphics\|camera\|sound\|music` | Open a settings tab (with `-osuipage settings`) |
| `-osuitab licence\|credits\|thirdparty\|support` | Open a credits tab (with `-osuipage credits`) |
| `-osuiconsole "command"` | Open the console and run a command |
| `-osuiconsoleclose` | With `-osuiconsole`: close the console once the command has run (to screenshot what it did) |
| `-osuistart` | Press Start on the new-game page |
| `-osuishot file.png` | Screenshot of the menu after a few seconds, then quit |
| `-osuitool road.straight` | Turn a toolbar tool on in the city, by its `HudTool.Id` (opens its submenu) |
| `-osuipanel people\|notifications\|pause` | Open a panel that has no toolbar tool in the city (the others open with `-osuitool`, e.g. `transport.lines.panel`, `politics.panel`, `economy.budget`) |
| `-osmap`, `-osnewmap`, `-osrealmap`, `-osdemo` | Skip the menu (see `MapBootstrap`, `DevCommandLine`) |

For example, the whole path from menu to city:
`OpenSkylines.exe -osuipage new -osuitab generated -osuistart -osscreenshot city.png`.

## Map data for the place picker

Tiles come from `tile.openstreetmap.org` and place search from
`nominatim.openstreetmap.org`, both with the "OpenSkylines" user agent,
tiles cached for a week, search only on Enter (at most one a second), and the
OpenStreetMap attribution on the map. That is within their usage policies
for light use; both addresses are settings, to point at other servers for
heavy use.
