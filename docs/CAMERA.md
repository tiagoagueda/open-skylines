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

**Traffic** registers a source for its vehicles (Kind `Vehicle`, eye height
the driver's seat), **people** for citizens (`Citizen`, eyes at about 1.65 m),
and **zoning/buildings** for buildings (`Building`, height of the building).
`Presentation/Debugging/CameraDemoTargets.cs` is a complete small example, and
stands in for all three until they land (`camera demo`, `-oscamerademo`).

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
