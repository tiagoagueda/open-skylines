# Camera, follow mode and photo mode

The city camera, following things, the citizen cam, photo mode, screenshots
and bookmarks. Every key and command is in [COMMANDS.md](COMMANDS.md).

## The camera

`Presentation/Cameras/RtsCameraController.cs`, with the maths in
`RtsCameraMath.cs` (unit tested in `RtsCameraMathTests`).

- **Mouse first.** Middle-drag grabs the ground: the point under the pointer
  stays under it. Right-drag turns (sideways) and tilts (up and down). The
  wheel zooms towards the point under the cursor, so a few notches over a
  street land on that street.
- **Street level to the region.** The distance runs from 4 m to enough to see
  the whole map (300 km at most). The pitch follows the distance by default
  (`RtsCameraMath.AutoPitch`: 6° at 4 m, 28° at 60 m, 55° at 1.5 km, 75° at
  30 km, 85° at 200 km), and the player's tilt is kept as an offset from it,
  so zooming never undoes a tilt and Home brings the default back.
- **Hugs the terrain.** The focus point rides on the ground (smoothed so bumps
  do not jolt the view). The camera keeps a clearance above the ground that
  grows with distance (`GroundClearance`: eye level in the street), and the
  line of sight to the focus is lifted over hills in between. It rises at once
  and settles back gently.
- **Smooth.** Everything eases towards its target with framerate-independent
  damping (`RtsCameraMath.Damp`).

`CameraView` (focus, yaw, distance, tilt) is a whole view; `CurrentView`,
`GoTo(view)` (smooth) and `SetView` (instant, for scripts) use it.

### Settings

Settings, Camera (`UserSettings`, put in force in `CameraPreferences`, which
is Unity-free and tested in `CameraPreferencesTests`; they belong to the
player, not the save):

- **Pan speed**, **turn sensitivity** and **zoom speed**, 25 % to 300 % of
  normal. Pan speed is for the keys and screen edges (a middle-drag keeps the
  ground under the pointer); turn sensitivity for turning and tilting with the
  mouse and the keys; zoom speed for the wheel and the zoom keys.
- **Edge scrolling**, on by default. Whatever the setting, the edges never pan
  in photo mode, while picking something to follow, with the window in the
  background, or during a scripted screenshot (`-osscreenshot`, `-osuishot`);
  in the editor only if the camera's `Edge Scroll In Editor` is ticked
  (`CameraPreferences.EdgeScrollAllowed`).
- **Invert turning**, **invert tilt** (right-drag) and **invert zoom** (the
  wheel). The keys are not inverted.

**Reduced motion** (Settings, General; `MotionComfort`): bookmarks, "go to"
and jumps from notifications and lists cut to the place instead of flying or
gliding there; following starts at the target with no glide; and the chase
view swings round a turning target much more gently. The player's own panning,
turning and zooming keep their light smoothing, and the cinematic camera,
which the player starts, plays as recorded. It also tones down lightning (see
[SKY.md](SKY.md)).

Not yet: rebinding the camera's keys, a smoothing setting, and reduced motion
for the interface's own transitions.

## Following things

`Core/Cameras/CameraTargets.cs` is the seam for every system that has things
to follow:

```csharp
public interface ICameraTarget
{
    string Name { get; }            // English, or a proper name
    CameraTargetKind Kind { get; }  // Vehicle, Citizen, Building, Other
    bool IsValid { get; }           // false once despawned or demolished
    float3 Position { get; }        // where the wheels or feet touch the ground
    float3 Forward { get; }         // heading on the ground; zero for a building
    float Height { get; }           // to frame it
    float EyeHeight { get; }        // eyes or driver's seat, for the first-person view
}

public interface ICameraTargetSource
{
    bool TryPick(float3 origin, float3 direction, float maxDistance,
                 out ICameraTarget target, out float distanceAlongRay);
    ICameraTarget Any(CameraTargetKind kind, float3 near, uint seed);
}

CameraTargets.Register(source);   // in OnEnable; Unregister in OnDisable
```

The camera reads a target every frame, so a target should be a cheap view over
the system's own state (an entity and a lookup), not a copy kept up to date.
`TryPick` answers clicks (F, the follow button); `Any` gives "a citizen near
here" for the citizen cam and the `follow` command. `CameraTargets.DistanceToRay`
helps sources that pick by bounding spheres. `FixedCameraTarget` is a target
with settable values (a building lot, a test).

The real city's sources are in `UI/Camera/CityCameraTargets.cs` (issue #92),
registered when the game starts. They pick with the inspectors' own hit tests
(`VehicleInspector`, `BuildingInspector`, stopped by the ground), so the
camera follows what a click would inspect:

- **Vehicles** (`Vehicle`): every vehicle in traffic and every line's vehicle,
  as `VehicleCameraTarget` (the inspector's Follow button uses the same
  class). A line's vehicle is followed by its run, so the camera stays on it
  at each stop; it is gone when its trip ends or it goes back to the depot.
  Eyes: the driver's seat (1.2 m in a car, 2.3 m in anything bigger).
- **People** (`Citizen`): pedestrians in traffic, and residents on a household
  trip by bike or car (`HouseholdTraffic.IsHouseholdTrip`), as
  `PersonCameraTarget`. Clicks pick people on foot; riders and drivers are
  picked with their vehicles. Eyes at 1.65 m on foot, 1.6 m on a bike, 1.2 m
  at the wheel. A person is followed by the traffic agent carrying them, so
  the camera lets go when that agent's trip ends (at the lane by the door; a
  car that cruises for a space goes on as a new agent).
- **Buildings** (`Building`): every building entity, as
  `BuildingCameraTarget`, at the middle of its footprint, as tall as it stands
  (at least 4 m for a site); named by its zone. Gone when demolished.

`Any` answers with one of the eight nearest to the view, the seed choosing
which (`CameraTargetChoice`, Unity-free, `CameraTargetChoiceTests`), so C
again moves to someone else close by. The same thing always comes back as
the same target object. Targets drawn as a traffic agent implement
`Presentation/Traffic/ITrafficAgentTarget`, and `TrafficPresenter` leaves that
agent out while the camera looks through its eyes. Not done yet: the body of
a line's vehicle standing at a stop is still drawn in the Eyes view, and a
household trip is not followed across its legs (the walk from the lane to the
door, or a car's new agent after cruising).

`Presentation/Debugging/CameraDemoTargets.cs` is a complete small example
(`camera demo`, `-oscamerademo`); its stand-ins are still useful on an empty
map.

Views (`FollowView`):

| View | What it does | Default for |
| --- | --- | --- |
| Orbit | Circles the target; mouse turns and tilts freely | Buildings |
| Chase | Behind the target, turning with it; a look around drifts back | Vehicles, people |
| Eyes | From the target's eyes; right-drag looks around, within a neck's reach | Citizen cam |

In the Eyes view a source should hide the target's own model (check
`RtsCameraController.View` and `Target`, or listen to `FollowChanged`), or the
body fills the screen; `CameraDemoTargets` shows how.

Following never lags: the camera keeps an offset from the target that shrinks
to zero, so a fast car stays in the middle of the screen. Panning (keys, edges,
middle-drag) or Esc stops following; a target that becomes invalid stops it too
and raises `RtsCameraController.TargetLost`. `FollowChanged` fires on every
change, for the UI.

## Citizen cam

C looks through the eyes of a resident near the view (`CameraTargets.Any`
with `Citizen`); C again picks another. Zooming all the way in on a followed
person or vehicle also gets into their eyes, and zooming out steps back
behind them.

## Photo mode

`UI/Camera/PhotoMode.cs`. F11 opens it: the game pauses, the HUD goes away and
a small panel sets the field of view, depth of field (URP Bokeh on a volume of
its own; focus on what the camera looks at, or by hand), exposure, time of day,
weather and the picture size. The camera may tilt up to the sky. Everything is
put back on leaving.

Time and weather belong to the sky and weather system: `SkyPresenter`
(`Presentation/Sky/SkyPresenter.cs`) registers them in
`Presentation/Cameras/PhotoModeControls.cs` when it starts:

- **Time of day** (`time`, 00:00 to 23:59, to the minute) and **day of the
  year** (`date`, 1 January to 31 December of the city's current year), which
  move the sun and moon along their real paths for the map's place, with the
  season's grass, the street lamps and the lit windows following.
- **Weather** (`weather`): As it is, Clear, Cloudy, Rain, Snow or Fog. The look
  comes from `WeatherModel.Preview`, the console's forced weather applied to a
  copy of the current hour with the ground made to match (wet streets in rain,
  snow lying in snow, dry under a clear sky). Clouds, fog and rain or snow
  ease in over a few seconds as they do in play.

**Light presets** (issue #786) are one-click buttons: Sunrise, Golden morning,
High noon, Golden evening, Sunset, Blue hour and City lights. Each sets the
time of day and a clear sky; the sliders then show what was set and can be
changed. A preset is a height of the sun, on its way up or down (5° for the
golden ones, -5° for blue hour, -12° for City lights), not an hour, so it
falls where the map's place and the previewed day put it
(`Core/Sky/PhotoLightPresets.cs`, Unity-free, `PhotoLightPresetsTests`). Where
the sun never gets that high or low that day, the nearest moment is used. With
reduced motion the new sky appears at once instead of easing in. The sky
system registers them as `PhotoPreset`s, as any system may register its own.

This is a preview in the view only. On `PhotoModeControls.Opened` the sky
starts from the city's own moment and weather; on `Closed` it snaps back to
them. The calendar clock and the simulated weather are never changed, so
nothing in the city (traffic, demand, solar panels) feels the picture's
weather, and nothing needs putting back. (The `-osdate`, `-ostime` and
`-osweather` developer switches are different: they move the real calendar
and force the real weather through commands, for scripted screenshots.)
Ambient sounds still follow the real weather.

```csharp
PhotoModeControls.Register(new PhotoChoice
{
    Id = "weather", Name = "Weather", Icon = "cloud-sun",
    Options = new[] { "As it is", "Clear", "Cloudy", "Rain", "Snow", "Fog" },
    Get = () => m_PreviewWeather, Set = i => m_PreviewWeather = i,
});
PhotoModeControls.Opened += BeginPreview;   // start from the city's sky
PhotoModeControls.Closed += EndPreview;     // and go back to it
```

A registered `time` slider replaces photo mode's stand-in (which only turns
the sun, for scenes without the sky); a registered `weather` choice replaces
the "coming" row. Any other slider or choice (cloud cover, season, street
lights) is listed too. Icons are Lucide names that
`Tools/lucide/generate_icons.py` includes.

## Cinematic camera

`Presentation/Cameras/CinematicCamera.cs`, with the path maths in
`Core/Cameras/CinematicPath.cs` (Unity-free, unit tested in
`CinematicPathTests`). Camera paths for cinematic shots: record keyframes,
play them back as one smooth move.

- **Recording.** In photo mode the panel's "Cinematic camera" rows add the
  current view as the next keyframe (+), take the last one back (−) or clear
  them all. A keyframe is a whole `CameraView` (focus, yaw, distance, tilt) and
  a time; keyframes are spaced evenly, 4 s apart by default (the clock slider,
  0.5 to 30 s; the console allows up to 60). Up to 64 per path.
- **Playback.** Play hides the panel and moves the camera along the path; Esc
  stops it (a second Esc leaves photo mode). The camera ignores the mouse and
  keys meanwhile (`RtsCameraController.Scripted`) and is put on each frame's
  view with no smoothing (`RtsCameraController.Pose`); it still keeps its
  clearance over the ground. The game stays paused unless the gauge button
  lets the city run while the path plays, so traffic and people move through
  the shot; it pauses again when playback stops.
- **Smooth.** Each value follows a cubic Hermite curve through the keyframes,
  with slopes from the neighbouring keyframes and their real times
  (Catmull-Rom), so the speed never jumps at a keyframe. The move starts and
  ends gently. Yaw turns the short way round; the distance moves on a log
  scale, so zooming from the street to the whole city goes at an even pace.
- **Loop.** The loop button closes the path: after the last keyframe the
  camera flies back to the first (one more gap) and goes round again, with no
  stop at the seam.
- **Console.** `cinematic` lists the keyframes; `cinematic add|undo|clear|play|stop|loop`,
  `cinematic go <n>` (fly to keyframe n, to check it) and
  `cinematic seconds <s>` work anywhere in a city. Played outside photo mode
  the interface stays on screen.
- **Saved.** The path travels with the saved game (`camera.cinematic`,
  `CinematicSaveSection.cs`); a new game starts with none.

Not yet: editing or moving a single keyframe in the middle, a different time
per keyframe from the panel (the data and the save already carry one),
field of view and depth of field per keyframe, following a target along the
path, and recording the playback to a video file.

## Screenshots

`Presentation/Cameras/Screenshots.cs`. F12 hides the interface for one frame
and saves a PNG to `<persistent data>/Screenshots/<city> <date time>.png`;
Shift+F12 keeps the interface. `Screenshots.SuperSize` (photo mode's picture
size) shoots at 2 or 4 times the screen. `HideInterface` and `Saved` are the
events the UI listens to.

## Bookmarks

`Presentation/Cameras/CameraBookmarks.cs`. Ctrl+1..9 saves the view, Alt+1..9
flies back. Nine per game: a saved game carries its own (the
`camera.bookmarks` section, `CameraBookmarksSaveSection.cs`, see
[SAVES.md](SAVES.md)). Each map also keeps the last ones used on it, on this
computer, in `<persistent data>/Bookmarks/<map>.json`; a new game on that map
starts with those, and so does a save made before saves carried bookmarks.
Tools ignore their digit keys while Ctrl or Alt is held
(`ToolCoordinator.PlainKeys`).

## Viewpoints

The Camera group's **Viewpoints** button opens a panel
(`UI/Hud/ViewpointsPanel.cs`, issue #790). **Mark this view** marks the place
in the middle of the screen, with the camera's heading, distance and tilt and
an optional name. A viewpoint's name in the list flies the camera back to that
view (a cut with reduced motion); the button beside it removes it. A city
keeps up to 64.

Unlike bookmarks, viewpoints are places in the city: marked and removed by
commands (`AddViewpointCommand`, `RemoveViewpointCommand`; planning's
`planning.districts`), shared by all players and saved (`people.viewpoints`).
Residents go to see them (see [PEOPLE.md](PEOPLE.md), "Every day: plans and
trips"); one with no street within 400 m only serves the camera, and the panel
says so.

Not yet: viewpoints drawn on the map, renaming or moving one, outsiders and
tourists visiting them, a visit adding to wellbeing, and a count of who went.
