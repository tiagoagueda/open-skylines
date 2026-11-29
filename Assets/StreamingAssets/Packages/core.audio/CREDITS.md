# Credits: core.audio

Every file in this package, its author, where it comes from and its licence.
Only CC0, public-domain and CC BY files are allowed; nothing from another game.

## Made for OpenSkylines (CC0 1.0)

Synthesised from noise and sine waves by `Tools/audio/synth.py` (no recordings),
dedicated to the public domain under CC0 1.0
(https://creativecommons.org/publicdomain/zero/1.0/):
`sounds/ui/notify-warning.ogg`, `sounds/ui/notify-critical.ogg`, `sounds/city/*`,
`sounds/alerts/*` (sirens and the level crossing bell; the horns are
`ambience/traffic-detail-*.ogg`),
`ambience/wind.ogg`, `ambience/sea.ogg`, `ambience/crowd.ogg`,
`ambience/traffic.ogg`, `ambience/industry.ogg`, `ambience/rain.ogg` (with the thunder `ambience/rain-detail-*.ogg`), every `ambience/*-detail-*.ogg`
and `ambience/insects-detail.ogg`, and the music tracks
`music/harbour-morning.ogg`, `music/long-avenue.ogg`, `music/lights-at-dusk.ogg`.

The vehicle loops (`vehicle.car`, `.truck`, `.bus`, `.tram`, `.train`) have no
files: the game synthesises them from noise and sine waves when it starts
(`VehicleSynth` in `Presentation/Audio/VehicleSounds.cs`), CC0 1.0 as well.

## Interface sounds

`sounds/ui/kenney/*.ogg`: from "Interface Sounds" 1.0 by Kenney
(https://kenney.nl/assets/interface-sounds), CC0 1.0. Licence file alongside.

## Field recordings

Cut into seamless loops (a stretch of the recording, its end crossfaded into
its start, high-passed and levelled) by `Tools/audio/loop_recordings.py`.

| File | Recording | Author | Source | Licence |
| --- | --- | --- | --- | --- |
| `ambience/water-river.ogg` | "stream-river-water-up-close" | jackthemurray | https://commons.wikimedia.org/wiki/File:433589_jackthemurray_stream-river-water-up-close.wav (from https://freesound.org/people/jackthemurray/sounds/433589/) | CC0 1.0 |
| `ambience/birds-dawn.ogg` | "Dawn chorus at Glencairnie big bungalow Craigmore" | DivyaCM | https://commons.wikimedia.org/wiki/File:Dawn_chorus_at_Glencairnie_big_bungalow_Craigmore_DM.ogg | CC BY 4.0 (https://creativecommons.org/licenses/by/4.0/) |
| `ambience/birds-breeze.ogg` | "Gentle breeze and birds singing" | ezwa (pdsounds.org) | https://commons.wikimedia.org/wiki/File:Gentle_breeze_and_birds_singing.ogg | Public domain |
| `ambience/insects-pond.ogg` | "Nature sounds ambience in a Dordogne pond" | Glaneur de sons (Freesound) | https://commons.wikimedia.org/wiki/File:Nature_sounds_ambience_in_a_Dordogne_pond.ogg | CC BY 3.0 (https://creativecommons.org/licenses/by/3.0/) |

## Music

By Kevin MacLeod (https://incompetech.com), licensed under Creative Commons
Attribution 3.0 (https://creativecommons.org/licenses/by/3.0/). Unchanged.

| File | Title | Source |
| --- | --- | --- |
| `music/local-forecast-slower.mp3` | "Local Forecast - Slower" | https://commons.wikimedia.org/wiki/File:Local_Forecast_-_Slower_(ISRC_USUAN1300011).mp3 |
| `music/easy-lemon.mp3` | "Easy Lemon" | https://commons.wikimedia.org/wiki/File:Easy_Lemon_(ISRC_USUAN1200076).mp3 |
| `music/airport-lounge.mp3` | "Airport Lounge" | https://commons.wikimedia.org/wiki/File:Airport_Lounge_(ISRC_USUAN1100806).mp3 |

"Local Forecast - Slower", "Easy Lemon" and "Airport Lounge" Kevin MacLeod
(incompetech.com). Licensed under Creative Commons: By Attribution 3.0.

Packages that add or replace sounds should carry a `CREDITS.md` like this one.
