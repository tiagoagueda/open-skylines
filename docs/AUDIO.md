# Sound and music

How the game sounds: the mixer, the ambience that follows the camera, the
interface sounds, the music player, and how packages add or replace any of it.
Everything here is presentation: sound never changes the simulation.

Code: `Assets/OpenSkylines/Presentation/Audio/` (mixer, catalog, ambience,
music, other apps' music), `UI/Common/UiSounds.cs` (interface), `UI/Hud/MusicWidget.cs` and the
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

## Vehicles

`VehicleSoundPlayer` gives the vehicles near the camera their own sound: eight
looping voices (on the Effects channel), each following one of the loudest
vehicles heard. Ten times a second it reads the traffic (`TrafficSim.GetPose`,
read only), works out how each vehicle is heard (`VehicleSoundRules`) and
hands out the voices (`VehicleVoiceMixer`); volume, pitch and stereo position
glide in between, so it costs little however big the city.

- **Kind**: car, lorry (a road vehicle 7.5 m or longer), bus, tram (and
  trolleybus) or train, each with its own loop `vehicle.<kind>`. Bicycles are
  quiet.
- **Speed**: standing, an engine idles low and quiet and an electric vehicle
  barely hums; the faster it goes, the louder and higher the loop plays (pitch
  1 at the kind's cruising speed). While the game is paused vehicles idle.
- **Distance**: full level within 12 m, then falling as 1/distance and fading
  to nothing at the kind's range (cars 150 m, lorries 220 m, buses and trams
  200 m, trains 450 m), measured from the camera itself. From high up nothing
  is near enough, and the ambience's traffic layer is the city's hum.
- **Voices** stay with their vehicle while it is at least 70 % as loud as the
  quietest of the loudest, so they do not jump from car to car; a voice handed
  to another vehicle fades out quickly first, and each vehicle starts its loop
  at a random point so two never sound in step.

Without a package file the loops are synthesised at load from noise and sine
waves (`VehicleSynth`, CC0: engine harmonics pulsing like the cylinders,
tyre and wheel rumble, an electric whine for trams, rail-joint clacks for
trains), two seconds each and seamless. A package replaces one by giving the
id a file (best a seamless loop recorded at a steady cruising speed), or
silences it with an empty list. The rules, the voice picking and the
synthesis are Unity-free and tested in `Tests/EditMode/VehicleSoundsTests.cs`.

Later, perhaps: horns and brakes as one-shots, sirens for the emergency
services, electric cars with their own whine, Doppler shift for fast trains.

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
a music button that opens a mini player beside it: the track's name, then
previous, play/pause and next (it stays open or closed as left for the rest
of the session); the Music
settings tab shows the playlist, where tracks can be left out
(`UserSettings.ExcludedMusic`) or played at once with a click. The console
command `music` does the same.

## Music from other apps

Many players listen to their own music while they build. The same top bar
buttons can pause and skip the music **another app** is playing (Spotify, a
browser tab, foobar2000, VLC, Rhythmbox, Apple Music...), through the
operating system, so it never takes an alt-tab. The Music tab's **music
source** chooses (`UserSettings.MusicSource`, console `music source`):

| Source | Pictogram | The controls play |
| --- | --- | --- |
| Game music (default) | `music` | the game's playlist, as above |
| System media | `headphones` | the other app's music, whenever the system can reach it |
| Automatic | `sparkles` | the other app's music while it plays; the game's playlist otherwise |

While the controls point at the other app, the top bar's music button turns
into headphones, the mini player shows the title, artist and app, and the game's own
music waits, paused where it was (`MusicPlayer.Yielding`), so two tracks
never play at once. In Automatic, pausing the other app from the game keeps
the controls on it (so play resumes it); pausing it in the app itself hands
back to the game's music after a couple of seconds. The Music volume does not
reach other apps.

Code: `Presentation/Audio/SystemMedia/`. `SystemMedia` runs one backend
(`IExternalMediaSession`) on a worker thread that polls it twice a second and
carries out the button presses, so a slow app never stalls a frame; the main
thread reads the latest `ExternalMediaInfo` from `MusicPlayer.Update`. The
decisions (which source, which player) are in `SystemMediaRules`, tested in
`Tests/EditMode/SystemMediaTests.cs`. Everything but `SystemMedia` itself is
Unity-free and also builds in `DotNet/OpenSkylines.Pure`. No native plugins:
each backend calls the system's own libraries through P/Invoke.

| System | Backend | What works |
| --- | --- | --- |
| Windows 10 1809+, 11 | `WindowsMediaSession`: the Global System Media Transport Controls (the sessions the volume flyout shows), called through the WinRT ABI (`RoGetActivationFactory` and vtable slots from `Windows.Media.winmd`), since Mono cannot call WinRT | Previous, play/pause, next; title, artist, app; follows the session Windows calls current |
| Older Windows | `WindowsMediaKeys`: presses the media keys (`keybd_event`) | The buttons; no track information |
| Linux | `MprisMediaSession`: MPRIS 2 on the D-Bus session bus, through `libdbus-1.so.3` | Previous, play/pause, next; title, artist, app; follows the player that plays, else the last one that played. Works on X11 and Wayland, and with Flatpak and Snap apps |
| macOS | `MacMediaKeys`: posts the play, next and previous media key events (`NSEvent`, `CGEventPost`) | The buttons, once the player allows the game under Privacy & Security, Accessibility; no track information |

macOS's system-wide now-playing information is the private MediaRemote
framework, closed to third-party apps since macOS 15.4, so it is not used; it
may be tried later as an optional experiment, never in a way that could
block notarisation. With media keys only, Automatic cannot tell whether
anything plays and keeps the game's music.

When nothing works (no D-Bus session, an unknown system, an error), the
controls play the game's music exactly as before: nothing shows in the HUD,
one line goes to the log, and `music source` and the Music tab say why.

Later, perhaps: seeking and the other app's volume, a picker when several
apps play, album art, and pausing the other app while the game is paused or
minimised (opt-in).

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
| `vehicle.car`, `.truck`, `.bus`, `.tram`, `.train` | Loops of the vehicles near the camera, pitched by speed (synthesised in the game unless a package gives a file) |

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
