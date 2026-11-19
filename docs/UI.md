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
- **Every in-game command is documented** (Tiago, 19 November 2026): console
  commands, keyboard and mouse controls and command-line switches live in
  [COMMANDS.md](COMMANDS.md), updated in the same commit as the change. A
  test fails when a console command is missing from it.
- **The UI never changes the simulation directly.** It reads it (the
  `SimClock` singleton, `MapSession`, `GameSession`) and acts through
  commands (`CommandQueue.Enqueue`), exactly like a tool. The only exceptions
  are the two moments a world is set up or thrown away, in `GameFlow`:
  starting a game (reset the clocks to the setup's seed, date and pace) and
  returning to the menu (dispose the ECS world and create a fresh one).
- **Game speed is local.** Pause and 1×/2×/4× change how many ticks run per
  real second (`GameSpeed`), never what a tick does. The calendar pace does
  change results, so it is a command (`SetCalendarPaceCommand`).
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
| `Core/Setup/DisplayUnits.cs` | Metric or imperial text for lengths, areas, volumes. Display only |
| `Core/Setup/WebMercator.cs` | Map-tile maths for the place picker |
| `Core/Localization/Translations.cs` | `Translations.T("English")`, PO file reader |
| `Core/Notifications/NotificationFeed.cs` | The one timeline: `NotificationFeed.Post(...)`, filter by importance and area |
| `UI/Common` | Shared panel and stylesheet, builders (`Ui.Text`, `Ui.Button`...), vector icons, tooltips, user settings |
| `UI/Menu` | Start menu: new game (real place, generated, existing map), load, mods, settings |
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

An overlay registered with `Coming = "..."` is listed but disabled; the HUD
lists the planned map modes this way. Notifications come from anywhere with
`NotificationFeed.Post(calendarMs, area, importance, title, body, location)`;
an entry with a location moves the camera there when clicked. Advisors (M2)
should check `UserSettings.Current.IsAdvisorMuted(area)` before posting.

Saved games and scenarios appear on the load page once `GameCatalog.ListSaves`,
`ListScenarios` and `Open` are set by save and load (M1) and scenarios (M3).

## Translations

English text is the key. Wrap every visible string in `Translations.T(...)`
or build it with `Ui.Text`/`Ui.Button` (which translate and re-translate on a
language change). Translations are gettext PO files:
`StreamingAssets/Languages/<code>.po` ships with the game,
`<persistent data>/Languages/<code>.po` is for community files and wins. The
header `Language-Name` is what the settings page shows. A test checks that
every shipped translation keeps the `{0}` placeholders of its English text.

## Settings

Four tabs, all saved in `settings.json` and applied at once:

- **General**: language, units, interface size, advisors, notification filter, map data servers.
- **Graphics**: full screen, resolution, vertical sync, frame rate limit, quality preset, render scale, shadow distance, antialiasing. Render scale, shadows and antialiasing change the URP asset, so they only apply in a player build; the editor keeps the project's asset untouched.
- **Sound**: master volume (the audio listener) and per-channel volumes in `GameAudio` (city sounds, ambience, interface) for the systems that will make sounds; mute in the background.
- **Music**: on or off, volume, shuffle. `MusicPlayer` plays `.ogg`, `.mp3` and `.wav` files from `StreamingAssets/Music` and `<persistent data>/Music`.

## Console

**Ctrl+Shift+C** opens and closes the console, in the menu and in a city.
Enter runs a command, Up and Down walk the history, Tab completes, Esc
closes. `help` lists the commands: `cheats on|off`, `pause`, `speed`,
`pace day|week|month`, `date`, `notify`, `version`, `clear`.

- **Cheats are hidden by default.** The cheats section of the new-game
  screen appears only after `cheats on`; the choice is saved in
  `settings.json`. While they are hidden, a new game starts with no cheats,
  whatever was ticked before.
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
| `-osuipage new\|load\|mods\|settings` | Open a menu page |
| `-osuitab real\|generated\|existing` | Open a new-game tab |
| `-osuitab graphics\|sound\|music` | Open a settings tab (with `-osuipage settings`) |
| `-osuiconsole "command"` | Open the console and run a command |
| `-osuistart` | Press Start on the new-game page |
| `-osuishot file.png` | Screenshot of the menu after a few seconds, then quit |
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
