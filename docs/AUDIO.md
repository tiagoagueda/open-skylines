# Sound and music

How the game sounds: the mixer, the ambience that follows the camera, the
interface sounds, the music player, and how packages add or replace any of it.
Everything here is presentation: sound never changes the simulation.

Code: `Assets/OpenSkylines/Presentation/Audio/` (mixer, catalog, ambience,
music), `UI/Common/UiSounds.cs` (interface), `UI/Hud/MusicWidget.cs` and the
Sound and Music tabs of `UI/Menu/SettingsPage.cs`. Tests: `Tests/EditMode/AudioTests.cs`.

## Mixer

`Resources/Audio/GameMixer.mixer`, loaded by `GameAudio`:

```
Master ─┬─ World ─┬─ Effects     city sounds: traffic, industry, building work
        │         └─ Ambience    wind, sea, rivers, birds, insects, crowds
        ├─ Interface             clicks and alerts
        └─ Music
```

Each group has an exposed volume (`MasterVolume`, `EffectsVolume`,
`AmbienceVolume`, `InterfaceVolume`, `MusicVolume`) set from the Sound and
Music settings. The World group has a low-pass filter (`WorldLowpass`) that
muffles the city while the game is paused, and more under the pause menu
(`GameAudio.Muffle`, `AudioSystem.CoveredByMenu`); interface sounds and music
stay clear. Every `AudioSource` is routed with `GameAudio.Route(source,
channel)`. Sound stops while the window is in the background if the player
chose so.

## Playing a sound

```csharp
GameSounds.Play("city.bulldoze");                 // by id, from anywhere
GameSounds.Play("ui.error", volume: 0.8f, pan: -0.3f);
```

Unknown ids play nothing, and nothing plays in tests. The channel comes from
the id: `ui.*` is the interface, `ambience.*` the ambience, anything else a
city sound. A sound with several files plays one of them at random.

Player commands can have a sound without any code: the `[commands]` table
of an `audio.toml` maps a command's class name to a sound id, played when the
command is applied (once per stroke for brushes).

## Ambience

`AmbiencePlayer` keeps one loop per `AmbienceLayer` (wind, sea, water, birds,
insects, crowd, traffic, industry, rain) and sets their volumes four times a second
from `AmbienceListener`, which samples a 9 × 9 grid of places around the
point the camera looks at (wider as it rises), weighted towards the centre.
At each place every source adds what is heard there:

| Source | Hears |
| --- | --- |
| `TerrainAmbience` | the sea (tidal water) and rivers and lakes, from the map's water |
| `LandUseAmbience` | birds by day and insects at night on natural, protected, park, farm and unplanned land (fewer near roads); industry on industrial and transport land |
| `ActivityAmbience` | crowds and traffic from `AmbienceSources.Activity` |

The share of places where a layer is heard sets its volume, and where they lie
(left or right of the camera) its stereo position. Close to the ground every
layer is at its full level; from high up the crowds and nature fade, the city
becomes a hum and the wind rises (more over hills and the open sea). The hour
of the game day matters: traffic follows the morning and evening rush, birds
sing by day, insects at night. The weather (`WeatherReport`, from the sky
system) sets the rain and the strength of the wind; rain keeps birds and
crowds quieter, and thunder claps follow the lightning strikes of a storm.

Each layer can also have a detail sound played now and then on top, more often
the louder the layer: gulls over the sea, a bird, a frog, a horn, a clang.

**Stand-ins.** People and vehicles do not exist yet. Until they do,
`PlannedActivity` estimates them: vehicles wherever there are roads (from the
road network, `AmbienceSources.Roads`), people where the plan allows homes,
shops or parks next to a road. The people and traffic systems replace it:

```csharp
AmbienceSources.Activity = new MyActivity();      // implements ICityActivity: People(xz), Vehicles(xz)
AmbienceSources.Register(new StadiumAmbience());  // an extra IAmbienceSource, heard on top
```

The console command `sound ambience` shows the levels playing.

## Interface sounds

`UiSounds.Attach` listens on the root of every UI document (`Ui.CreateDocument`
calls it), so every screen has sounds without doing anything: hover and click
on buttons and list items, check boxes on and off, slider ticks, drop-down
choices. The pause menu plays `ui.open` and `ui.close`. Notifications play
`ui.notify.<importance>` when the player's timeline filter would show them.
Add the class `os-silent` to an element to keep it and its children quiet.

## Music

`MusicPlayer` plays a playlist: the tracks of the loaded packages, then the
player's own .ogg, .mp3 and .wav files in `<persistent data>/Music` (and
`StreamingAssets/Music`). Tracks fade in and out with a pause between them,
in order or shuffled (each track once before any repeats). The top bar has
previous, play/pause and next (the title is in the tooltip); the Music
settings tab shows the playlist, where tracks can be left out
(`UserSettings.ExcludedMusic`) or played at once with a click. The console
command `music` does the same.

## Sounds in packages

Any package can carry an `audio.toml` at its root (read by `AudioCatalog`):

```toml
[sounds]                 # id = file, or a list of files to pick from at random
"ui.click" = ["sounds/click-1.ogg", "sounds/click-2.ogg"]
"ambience.sea" = "ambience/my-sea.ogg"
"ambience.traffic.detail" = []          # an empty list silences a sound

[gain]                   # optional, 0 to 2
"ui.click" = 0.6

[music]                  # file = title
"music/fado-da-cidade.ogg" = "Fado da cidade"

[playlist]
replace = true           # drop the music of the packages loaded before this one

[commands]               # command class name = sound id
BulldozeRoadCommand = "city.bulldoze"
```

Files are .ogg (best), .wav or .mp3, inside the package. Packages are read in
load order, so a mod replaces a base sound by using its id; a sound mod should
`[dependencies] "core.audio" = ">=1.0"` so it loads after the base sounds.
Problems (a missing file, a wrong value) are logged, listed on the Sound
settings tab and by `sound list`, and skip only their entry. Ambience loops
should loop seamlessly and be 20 to 60 seconds long; mono or stereo both work.

**Licences.** Only CC0 or CC BY files, never anything taken from another game.
Every package with sounds carries a `CREDITS.md` naming the author, source and
licence of each file.

### Sound ids of the base game

| Id | When |
| --- | --- |
| `ui.hover`, `ui.click`, `ui.toggle.on`, `ui.toggle.off`, `ui.slider`, `ui.select` | Interface controls |
| `ui.open`, `ui.close` | The pause menu |
| `ui.notify.info`, `ui.notify.notable`, `ui.notify.warning`, `ui.notify.critical` | A notification arrives |
| `ui.error` | Something cannot be done |
| `city.road.build`, `city.bulldoze`, `city.terraform` | Road built, road removed, ground shaped (through `[commands]`) |
| `ambience.wind`, `.sea`, `.water`, `.birds`, `.insects`, `.crowd`, `.traffic`, `.industry`, `.rain` | Ambience loops |
| `ambience.<layer>.detail` | Occasional sounds on top of a layer; `ambience.rain.detail` is thunder |

## The base sounds

The package `core.audio` (`StreamingAssets/Packages/core.audio`) holds every
base sound; its `CREDITS.md` names the author, source and licence of each:

- interface clicks and alerts from Kenney's "Interface Sounds" (CC0);
- river, birds and pond loops cut from field recordings on Wikimedia Commons
  (CC0, public domain, CC BY) by `Tools/audio/loop_recordings.py`, which picks
  the steadiest stretch and crossfades its end into its start (the recordings
  are not in the repository; the script lists them);
- three tracks by Kevin MacLeod (CC BY 3.0, his name in the track titles);
- everything else synthesised from noise and sine waves by
  `Tools/audio/synth.py` (CC0): wind, sea, crowd, traffic, industry, rain and thunder, the
  detail sounds, the city action sounds, two alerts and three music tracks.
  It is deterministic; run it from the repository root (numpy and ffmpeg with
  libvorbis).

Better recordings can replace any of these later through the same ids.
