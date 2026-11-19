# In-game commands

Every command the player can give the game: console commands, keyboard and
mouse controls, and the developer switches of the game's command line.
**Keep this file up to date in the same commit as any change to them.** A test
(`CommandsDocTests`) fails when a console command is missing here.

## Console

Open and close with **Ctrl+Shift+C**, in the menu or in a city. Enter runs a
command, Up and Down walk the history, Tab completes a command name, Esc
closes. Commands are not case sensitive.

| Command | What it does | Where it acts |
| --- | --- | --- |
| `help [command]` | Lists the commands, or explains one | Console |
| `clear` | Empties the console | Console |
| `cheats [on\|off]` | Shows or hides the cheats on the new-game screen (hidden by default, saved in `settings.json`); without an argument, says whether they are shown and which cheats the running game has | This computer |
| `pause` | Pauses or resumes the game | This computer (game speed) |
| `speed <1-16>` | Sets the game speed; 1, 2 and 4 are also on the top bar | This computer (game speed) |
| `pace day\|week\|month` | Calendar time per hour of play: 1 day, 1 week or 1 month | Simulation, through the command queue (`SetCalendarPaceCommand`) |
| `date` | Shows the calendar date, the simulation tick and the pace | Read only |
| `notify info\|notable\|warning\|critical <text>` | Posts a test notification to the timeline | Notification timeline |
| `language [code]` | Lists the languages, or switches to one (`language en-GB`, `language pt-PT`), saved in `settings.json`. `language qps-ploc` is a made-up test language: translated text comes out accented and in brackets, so anything still in plain English skipped the translations | This computer |
| `music [next\|previous\|pause\|list\|play <number>\|rescan]` | Controls the music player; without an argument, says what is playing. `list` numbers the playlist for `play` | This computer |
| `sound [list [prefix]\|play <id>\|ambience\|reload]` | Lists the sounds of the loaded packages (and their problems), plays one, shows the ambience levels playing now, or reads the sound packages again | This computer |
| `version` | Shows the game and Unity versions | Read only |
| `save [name]` | Saves the city; without a name, under the map's name and date | Saves folder |
| `load <name>` | Opens a saved game, by its name or file | Leaves the city and opens the save |
| `saves` | Lists the saved games, newest first | Read only |
| `autosave [minutes\|off]` | Shows or sets the minutes of play between autosaves (saved in `settings.json`) | This computer |
| `statehash` | Shows a hash of the whole simulation state, to compare two runs (see [SAVES.md](SAVES.md)) | Read only |
| `time [hh:mm\|+hours]` | Shows the time, the sun's height, sunrise, sunset, the moon's phase and the season; with a time (`time 21:30`) or a number of hours (`time +3`), moves the calendar forward to it, never back | Simulation, through the command queue (`AdvanceCalendarCommand`) |
| `weather [kind] [hours]` | Shows the weather; with a kind (`clear`, `cloudy`, `fog`, `rain`, `heavyrain`, `snow`, `storm`, `wind`, `heat`, `cold`) forces it for some calendar hours (6 by default); `weather auto` hands it back to the simulation | Simulation, through the command queue (`SetWeatherCommand`) |
| `climate` | Shows the map's climate, this month's normals and whether climate change is on | Read only |
| `traffic demo [size] [trips]` | Lays a demo street grid (default 4 by 4, 100 m blocks) with lanes, sidewalks and signals where the camera looks, and adds trips (default 400, cars and pedestrians) | Simulation, through the command queue (`StartTrafficDemoCommand`) |
| `traffic detail all\|none\|view` | Where traffic moves every tick: everywhere, nowhere (events only), or within 400 m of where the camera looks | Simulation, through the command queue (`SetTrafficDetailCommand`) |
| `traffic stats` | Agents moving (every tick or by events), arrivals, mean trip time, gridlocks and removals | Read only |
| `traffic clear` | Removes the traffic and its lane network | Simulation, through the command queue (`ClearTrafficCommand`) |

Commands that change the simulation always go through the command queue, so
games stay deterministic and replay the same. Systems add commands with
`ConsoleCommands.Register` (see [UI.md](UI.md)); add them here too.

## Keyboard and mouse

### Anywhere

| Keys | Action |
| --- | --- |
| Ctrl+Shift+C | Open or close the console |
| Esc | Close the console; in the menu, back to the main menu page |

### In a city

| Keys | Action |
| --- | --- |
| W A S D, arrow keys | Move the camera |
| Mouse at the screen edge | Move the camera |
| Middle button drag | Move the camera |
| Q, E | Turn the camera |
| Right button drag | Turn the camera |
| Mouse wheel, - and = (also on the keypad) | Zoom |
| Shift (held) | Move the camera faster |
| Space | Pause or resume |
| , and . | Slower or faster game speed (1×, 2×, 4×) |
| F6 | Change the calendar pace (1 day, 1 week or 1 month per hour) |
| Esc | Cancel the current road or tool; with no tool on, open the pause menu |
| F10 | Open or close the pause menu |
| F5 | Quicksave (to the save called Quicksave) |
| F8 | Open the quicksave |
| 1 | Road tool (straight) |
| 2 | Road tool (curved) |
| 3 | Bulldoze |
| Right click | Cancel the road being drawn; again, leave the tool |
| 4, 5, 6, 7, 8 | Terrain: raise, lower, flatten, smooth, restore the original ground |
| [ and ] | Smaller or bigger brush (terrain, land-use painting) |
| L | Show or hide the land-use plan |
| P | Open or close the politics panel (assembly, parties, opinion, proposals, campaign) |
| F9 | Switch between scenario-editor and game pricing (developer stand-in) |
| F3 | Developer overlay: frame time, tick, map and terrain streaming |

While the console or any text field has the focus, these keys are ignored.

### Place picker (new game, a real place)

| Keys | Action |
| --- | --- |
| Drag | Move the map |
| Mouse wheel | Zoom |
| Shift + drag, or the draw button then drag | Draw the area of the new map |
| Click | Move the area there, keeping its size |
| Enter in the search box | Search for a place |

## Command-line switches (developers)

Given to the game's executable, for scripted checks.

| Switch | Effect |
| --- | --- |
| `-osmap folder` | Open a map folder and skip the menu |
| `-osnewmap width,length[,seed]` | A new invented map, sizes in metres; skips the menu |
| `-osrealmap lat,lon,width,length[,name]` | A real place, downloaded and built on first use; skips the menu |
| `-osdemo` | Build a small demo town; skips the menu |
| `-oscamera x,z,yaw,distance` | Start the camera there, relative to the start point |
| `-oscameraat x,z,yaw,distance` | The same, in map coordinates |
| `-osscreenshot file.png` | Screenshot of the city after a few seconds, then quit |
| `-osscreenshotdelay seconds` | Wait before that screenshot (default 3) |
| `-oseditor` | Scenario-editor pricing (terraforming is free) |
| `-oslanduse` | Start with the land-use plan shown |
| `-osterraformdemo` | Raise a mound and dig a terrace by the start point |
| `-osdate yyyy-mm-dd` | Move the calendar forward to that date once the city runs |
| `-ostime hh:mm` | Move the calendar forward to that time of day (with `-osdate`, on that date) |
| `-osweather kind` | Force the weather for a day (the kinds of the `weather` command) |
| `-osuipage new\|load\|mods\|settings` | Open a menu page |
| `-osuitab real\|generated\|existing` | Open a new-game tab |
| `-osuitab graphics\|sound\|music` | Open a settings tab (with `-osuipage settings`) |
| `-osuiconsole "command"` | Open the console and run a command |
| `-osuistart` | Press Start on the new-game page |
| `-osuishot file.png` | Screenshot of the menu after a few seconds, then quit |

Unity's own switches work too, for example
`-screen-fullscreen 0 -screen-width 1600 -screen-height 900`.
