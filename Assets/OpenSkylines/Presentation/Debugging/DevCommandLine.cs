using System;
using System.Collections;
using System.Globalization;
using OpenSkylines.Commands;
using OpenSkylines.Core.Cameras;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Presentation.Cameras;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Debugging
{
    /// <summary>
    /// Developer switches read from the player's command line, for scripted
    /// checks without a person at the keyboard:
    ///
    ///   -osdemo                      build a small demo town (grid, curve, diagonal)
    ///   -oscamera x,z,yaw,distance[,tilt]   start the camera at this view (x, z relative to the start point; tilt in degrees on the automatic pitch)
    ///   -oscameraat x,z,yaw,distance[,tilt] the same, in map coordinates
    ///   -ossurfacedemo               a row of streets, one per carriageway surface, with junctions, north of the start point (with -osdemo)
    ///   -osscreenshot file.png       save a screenshot after a few seconds, then quit
    ///   -osmap / -osnewmap           which map to open (see MapBootstrap)
    ///   -oseditor                    scenario editor pricing (terraforming is free)
    ///   -oslanduse                   start with the land-use plan overlay shown
    ///   -osterraformdemo             raise a mound and dig a terrace by the start point
    ///   -oscamerademo                cars, people and a tower to follow, until traffic and people arrive
    ///   -osfollow kind[,view]        follow a vehicle, citizen or building (view: orbit, chase or eyes)
    ///   -oszoningdemo                plan, zone and build up the demo town (with -osdemo), some still being built
    ///   -ospropdemo                  rows of trees, lamps and benches along the demo town's middle street, and traffic
    ///   -ostransportdemo             car parks, a bus depot, stops, a bus line and car trips in the demo town (with -osdemo)
    ///   -ostunneldemo                a hill 600 m west of the start point with a road tunnel through it and a street over it
    ///   -osunderground mode[,depth]  start in the underground view: xray, or slice with a depth in metres
    ///
    /// Example: OpenSkylines.exe -osdemo -osscreenshot demo.png -screen-width 1600 -screen-height 900
    /// </summary>
    public sealed class DevCommandLine : MonoBehaviour
    {
        public static bool Has(string flag) => Array.IndexOf(Environment.GetCommandLineArgs(), flag) >= 0;

        public static string Value(string flag)
        {
            string[] args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, flag);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        public static bool AnyActive => Has("-osdemo") || Has("-osscreenshot") || Has("-oscamera") || Has("-osfollow");

        /// <summary>A screenshot is scripted from the command line: the camera must not edge-scroll away from its view.</summary>
        public static bool ScriptedView => Has("-osscreenshot") || Has("-osuishot");

        /// <summary>
        /// East of the start point: a tram street over a hump (so the wires need
        /// another mast pair at the crest) and a straight trolleybus avenue.
        /// </summary>
        static void WireDemo(float3 start)
        {
            float2 hump = start.xz + new float2(650f, -40f);
            for (int k = 0; k < 6; k++)
            {
                CommandQueue.Enqueue(new TerraformCommand(new OpenSkylines.Core.Terrain.TerraformBrush
                {
                    Centre = hump, Radius = 70f, Strength = 2f,
                    Operation = OpenSkylines.Core.Terrain.TerraformOperation.Raise,
                }, OpenSkylines.Core.Terrain.TerraformContext.ScenarioEditor));
            }

            CommandQueue.Enqueue(new BuildRoadCommand(
                Bezier3.Line(new float3(start.x + 500f, 0f, start.z - 40f), new float3(start.x + 800f, 0f, start.z - 40f)),
                OpenSkylines.Core.Terrain.TerraformContext.ScenarioEditor, OpenSkylines.Core.Roads.Lanes.RoadPresets.Get(OpenSkylines.Core.Roads.Lanes.RoadPresets.TramStreet)));
            CommandQueue.Enqueue(new BuildRoadCommand(
                Bezier3.Line(new float3(start.x + 500f, 0f, start.z + 40f), new float3(start.x + 800f, 0f, start.z + 40f)),
                OpenSkylines.Core.Terrain.TerraformContext.ScenarioEditor, OpenSkylines.Core.Roads.Lanes.RoadPresets.Get(OpenSkylines.Core.Roads.Lanes.RoadPresets.TrolleybusAvenue)));
        }

        /// <summary>
        /// East of the start point, beside the wire demo: a double-track commuter
        /// railway with a local street crossing it on the level and a branch
        /// leaving it at its west end through a switch; and tram track on grass
        /// carrying on from the west end of the wire demo's tram street.
        /// </summary>
        static void RailDemo(float3 start)
        {
            var rules = OpenSkylines.Core.Rail.RailRules.Current;
            string railway = OpenSkylines.Core.Rail.RailPresets.DefaultId(OpenSkylines.Core.Rail.RailKind.Commuter, 2,
                OpenSkylines.Core.Rail.Electrification.Overhead, rules);
            var context = OpenSkylines.Core.Terrain.TerraformContext.ScenarioEditor;
            CrossSection Preset(string id) => OpenSkylines.Core.Roads.Lanes.RoadPresets.Get(id);
            float3 P(float x, float z) => new float3(start.x + x, 0f, start.z + z);
            // A level corridor first: a railway climbs only a few in a thousand, and the ground here falls to the coast.
            for (int pass = 0; pass < 6; pass++)
            {
                for (float x = 120f; x <= 880f; x += 40f)
                {
                    CommandQueue.Enqueue(new TerraformCommand(new OpenSkylines.Core.Terrain.TerraformBrush
                    {
                        Centre = P(x, 165f).xz, Radius = 75f, Strength = 1f, TargetHeight = start.y,
                        Operation = OpenSkylines.Core.Terrain.TerraformOperation.Flatten,
                    }, context));
                }
            }

            CommandQueue.Enqueue(new BuildRoadCommand(Bezier3.Line(P(450f, 160f), P(650f, 160f)), context, Preset(railway)));
            CommandQueue.Enqueue(new BuildRoadCommand(Bezier3.Line(P(650f, 160f), P(850f, 160f)), context, Preset(railway)));
            // A street crossing the railway on the level at 60 degrees, not square: barriers follow each arm.
            CommandQueue.Enqueue(new BuildRoadCommand(Bezier3.Line(P(610f, 90f), P(690f, 230f)), context,
                Preset(OpenSkylines.Core.Roads.Lanes.RoadPresets.LocalStreet)));
            // West of the line's end: on straight, and a branch curving away through the switch (650 m radius at its tightest,
            // as a commuter line's least is 190 m).
            CommandQueue.Enqueue(new BuildRoadCommand(Bezier3.Line(P(450f, 160f), P(320f, 160f)), context, Preset(railway)));
            CommandQueue.Enqueue(new BuildRoadCommand(Bezier3.FromQuadratic(P(450f, 160f), P(300f, 160f), P(130f, 230f)), context, Preset(railway)));
            // Tram track on grass carrying on from the west end of the wire demo's tram street.
            CommandQueue.Enqueue(new BuildRoadCommand(Bezier3.FromQuadratic(P(500f, -40f), P(420f, -40f), P(400f, 40f)), context,
                Preset(OpenSkylines.Core.Roads.Lanes.RoadPresets.TramTrack)));
        }

        /// <summary>On the rail demo's line: a train depot, two stations and a commuter line of two trains between them.</summary>
        static IEnumerator RailLineDemo(float3 start)
        {
            EntityManager em = World.DefaultGameObjectInjectionWorld.EntityManager;
            float3 P(float x, float z) => new float3(start.x + x, 0f, start.z + z);
            // The railway is built through the command queue: wait for it (the state's, so all is placed as the scenario editor).
            for (float waited = 0f; waited < 20f; waited += Time.unscaledDeltaTime)
            {
                Entity rail = Simulation.Roads.RoadNetworkEditor.FindSegment(em, P(780f, 160f), 30f, out _, TrackNetwork.Rail);
                if (rail != Entity.Null && Simulation.Roads.RoadNetworkEditor.FindSegment(em, P(380f, 160f), 30f, out _, TrackNetwork.Rail) != Entity.Null) break;
                yield return null;
            }

            (string type, float3 near)[] places = { ("rail.depot", P(380f, 110f)), ("rail.station", P(540f, 205f)), ("rail.station", P(780f, 115f)) };
            var at = new System.Collections.Generic.List<float3>();
            foreach ((string type, float3 near) in places)
            {
                Core.Transport.TransportFacilityType t = Core.Transport.TransportCatalog.Type(type);
                if (Simulation.Transport.TransportEditor.BesideNearestRoad(em, t, near, 80f, out float3 position, out float yaw))
                {
                    CommandQueue.Enqueue(new PlaceTransportFacilityCommand(type, position, yaw, 0, editor: true));
                    at.Add(position);
                }
            }

            for (int frame = 0; frame < 10; frame++) yield return null;
            if (at.Count == 3)
            {
                CommandQueue.Enqueue(new AddBusLineCommand(at[0], new[] { at[1], at[2] }, 2, 5f, editor: true));
                // Where the line's trains are, every 10 s for a minute: the log shows them leave the depot and call at the stations.
                for (int report = 0; report < 6; report++)
                {
                    yield return new WaitForSecondsRealtime(10f);
                    var buses = World.DefaultGameObjectInjectionWorld.GetExistingSystemManaged<Simulation.Transport.TransportSystem>()?.Buses;
                    var sim = World.DefaultGameObjectInjectionWorld.GetExistingSystemManaged<Simulation.Traffic.TrafficSystem>()?.Sim;
                    if (buses == null || sim == null) continue;
                    foreach (Simulation.Transport.BusService.Line line in buses.Lines)
                    {
                        if (line.Travel != Core.Traffic.TravelMode.Train) continue;
                        var runs = new System.Collections.Generic.List<string>();
                        foreach (Simulation.Transport.BusService.Run run in line.Runs)
                        {
                            if (run.Agent >= 0 && sim.Agents[run.Agent] is Simulation.Traffic.TrafficAgent agent && !agent.Finished)
                            {
                                sim.GetPose(agent, out float3 pos, out _);
                                runs.Add($"moving at ({pos.x - start.x:0},{pos.z - start.z:0}) {agent.Speed * 3.6f:0} km/h");
                            }
                            else
                            {
                                runs.Add($"standing at stop {run.At} lane {run.Lane}, leaves in {((long)run.ReadyTick - (long)sim.Tick) / (float)Core.SimConstants.TicksPerSecond:0} s");
                            }
                        }

                        Debug.Log($"OpenSkylines: -osraildemo line {line.Number} {line.Type.Id} stops={string.Join(",", line.Round.ConvertAll(p => p.Lane))} headway={line.HeadwayNow} calls={buses.Stats.StopCalls} legs={buses.Stats.Legs} noRoute={buses.Stats.NoRoute} lost={buses.Stats.Lost}: {string.Join("; ", runs)}");
                    }
                }
            }
            else
            {
                Debug.LogWarning($"OpenSkylines: -osraildemo placed {at.Count} of 3 rail facilities");
            }
        }

        /// <summary>
        /// North of the start point (issue #589): five local streets side by side, 100 m apart, with
        /// their carriageways in asphalt, concrete, setts, gravel and earth; each crossed by a short
        /// street of its own surface (a junction plate of that surface) and all crossed by one asphalt
        /// street further north (plates where the best-made surface wins: asphalt).
        /// </summary>
        static void SurfaceDemo(float3 start)
        {
            var context = OpenSkylines.Core.Terrain.TerraformContext.ScenarioEditor;
            CrossSection street = OpenSkylines.Core.Roads.Lanes.RoadPresets.Get(OpenSkylines.Core.Roads.Lanes.RoadPresets.LocalStreet);
            float3 P(float x, float z) => new float3(start.x + x, 0f, start.z + z);
            Surface[] surfaces = { Surface.Asphalt, Surface.Concrete, Surface.Setts, Surface.Gravel, Surface.Dirt };
            for (int i = 0; i < surfaces.Length; i++)
            {
                CrossSection section = street.SetSurface(LaneType.Driving, surfaces[i]);
                float x = -200f + i * 100f;
                CommandQueue.Enqueue(new BuildRoadCommand(Bezier3.Line(P(x, 400f), P(x, 640f)), context, section));
                CommandQueue.Enqueue(new BuildRoadCommand(Bezier3.Line(P(x - 40f, 460f), P(x + 40f, 460f)), context, section));
            }

            CommandQueue.Enqueue(new BuildRoadCommand(Bezier3.Line(P(-260f, 580f), P(260f, 580f)), context, street));
        }

        /// <summary>A hill west of the start point, a tunnelled road through it, and a street with its utility lines over the top.</summary>
        static void TunnelDemo(float3 start)
        {
            float2 hill = start.xz + new float2(-600f, 0f);
            for (int k = 0; k < 25; k++)
            {
                CommandQueue.Enqueue(new TerraformCommand(new OpenSkylines.Core.Terrain.TerraformBrush
                {
                    Centre = hill, Radius = 140f, Strength = 2f,
                    Operation = OpenSkylines.Core.Terrain.TerraformOperation.Raise,
                }, OpenSkylines.Core.Terrain.TerraformContext.ScenarioEditor));
            }

            CommandQueue.Enqueue(new BuildRoadCommand(
                Bezier3.Line(new float3(hill.x - 330f, 0f, hill.y), new float3(hill.x + 330f, 0f, hill.y)),
                OpenSkylines.Core.Terrain.TerraformContext.ScenarioEditor, null, OpenSkylines.Core.Roads.RoadVerticalMode.ConstantSlopeTunnel));
            CommandQueue.Enqueue(new BuildRoadCommand(
                Bezier3.Line(new float3(hill.x - 40f, 0f, hill.y - 260f), new float3(hill.x - 40f, 0f, hill.y + 260f)),
                OpenSkylines.Core.Terrain.TerraformContext.ScenarioEditor));
        }

        IEnumerator Start()
        {
            if (Has("-osdemo"))
            {
                EnqueueDemoTown(Terrain.MapBootstrap.StartPoint);
            }

            if (Has("-osterraformdemo"))
            {
                // A raised mound and a flattened terrace next to the start point.
                float3 c = Terrain.MapBootstrap.StartPoint;
                for (int k = 0; k < 20; k++)
                {
                    CommandQueue.Enqueue(new TerraformCommand(new OpenSkylines.Core.Terrain.TerraformBrush
                    {
                        Centre = c.xz + new float2(-150f, 0f), Radius = 90f, Strength = 2f,
                        Operation = OpenSkylines.Core.Terrain.TerraformOperation.Raise,
                    }, OpenSkylines.Core.GameSession.TerraformContext));
                    CommandQueue.Enqueue(new TerraformCommand(new OpenSkylines.Core.Terrain.TerraformBrush
                    {
                        Centre = c.xz + new float2(150f, 0f), Radius = 90f, Strength = 0.5f, TargetHeight = c.y - 20f,
                        Operation = OpenSkylines.Core.Terrain.TerraformOperation.Flatten,
                    }, OpenSkylines.Core.GameSession.TerraformContext));
                }
            }

            if (Has("-oscamerademo"))
            {
                CameraDemoTargets.Spawn(Terrain.MapBootstrap.StartPoint);
            }

            if (Has("-oszoningdemo"))
            {
                yield return ZoningDemo(Terrain.MapBootstrap.StartPoint);
            }

            if (Has("-ossitedemo"))
            {
                // On top of the zoning demo: demolish every third building and move the demolitions on, so every stage of both kinds of site shows.
                if (!Has("-oszoningdemo")) yield return ZoningDemo(Terrain.MapBootstrap.StartPoint);
                yield return null;
                World sites = World.DefaultGameObjectInjectionWorld;
                var plots = OpenSkylines.Simulation.Zoning.PlotService.Get(sites.EntityManager, OpenSkylines.Core.Terrain.MapSession.Current);
                if (plots != null)
                {
                    for (int i = 0; i < plots.Plots.Count; i += 3)
                    {
                        CommandQueue.Enqueue(new DemolishBuildingCommand(plots.Plots[i].Area.Centre));
                    }
                }

                yield return null;
                CommandQueue.Enqueue(new AdvanceConstructionCommand(90));
                yield return null;
            }

            if (Has("-ospropdemo"))
            {
                PropDemo(Terrain.MapBootstrap.StartPoint);
            }

            if (Has("-ostransportdemo"))
            {
                yield return TransportDemo(Terrain.MapBootstrap.StartPoint);
            }

            if (Has("-osmotiondemo"))
            {
                gameObject.AddComponent<MotionDemo>();
            }

            if (Has("-osraildemo"))
            {
                RailDemo(Terrain.MapBootstrap.StartPoint);
                StartCoroutine(RailLineDemo(Terrain.MapBootstrap.StartPoint));
            }

            if (Has("-oswiredemo"))
            {
                WireDemo(Terrain.MapBootstrap.StartPoint);
            }

            if (Has("-ostunneldemo"))
            {
                TunnelDemo(Terrain.MapBootstrap.StartPoint);
            }

            if (Has("-ossurfacedemo"))
            {
                SurfaceDemo(Terrain.MapBootstrap.StartPoint);
            }

            string underground = Value("-osunderground");
            if (underground != null)
            {
                string[] parts = underground.Split(',');
                if (parts[0] == "slice")
                {
                    float depth = parts.Length > 1 && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float dd) ? dd : 6f;
                    Underground.UndergroundView.SetSlice(depth);
                }
                else
                {
                    Underground.UndergroundView.SetMode(OpenSkylines.Core.Underground.UndergroundViewMode.XRay);
                }
            }

            string camera = Value("-oscamera");
            if (camera != null)
            {
                float[] v = Array.ConvertAll(camera.Split(','), s => float.Parse(s, CultureInfo.InvariantCulture));
                // Relative to the start point, so the same view works on any map.
                float3 start = Terrain.MapBootstrap.StartPoint;
                SetCameraView(start + new float3(v[0], 0f, v[1]), v);
            }

            string at = Value("-oscameraat");
            if (at != null)
            {
                float[] v = Array.ConvertAll(at.Split(','), s => float.Parse(s, CultureInfo.InvariantCulture));
                SetCameraView(new float3(v[0], 0f, v[1]), v);
            }

            string follow = Value("-osfollow");
            if (follow != null)
            {
                // A frame later, so demo targets and the camera exist.
                yield return null;
                FollowFromCommandLine(follow);
            }

            string screenshot = Value("-osscreenshot");
            if (screenshot == null)
            {
                yield break;
            }

            float wait = float.TryParse(Value("-osscreenshotdelay"), NumberStyles.Float, CultureInfo.InvariantCulture, out float d) ? d : 3f;
            yield return new WaitForSecondsRealtime(wait);
            yield return new WaitForEndOfFrame();
            var texture = new Texture2D(Screen.width, Screen.height, TextureFormat.RGB24, false);
            texture.ReadPixels(new Rect(0, 0, Screen.width, Screen.height), 0, 0);
            texture.Apply();
            System.IO.File.WriteAllBytes(screenshot, texture.EncodeToPNG());
            Destroy(texture);
            Debug.Log($"OpenSkylines: screenshot saved to {screenshot}");
            yield return new WaitForSecondsRealtime(1f);
            Application.Quit();
        }

        /// <summary>
        /// -oscamera / -oscameraat values: x, z, yaw, distance and an optional fifth, the tilt in
        /// degrees added to the automatic pitch (negative looks up towards the horizon, so a
        /// view from far off at about -54 shows the sky: the stars and the moon).
        /// </summary>
        static void SetCameraView(float3 focus, float[] v)
        {
            var camera = FindAnyObjectByType<RtsCameraController>();
            if (camera == null)
            {
                return;
            }

            camera.SetView(focus, v[2], v[3]);
            if (v.Length > 4)
            {
                CameraView view = camera.CurrentView;
                view.Tilt = v[4];
                camera.Pose(view);
            }
        }

        static void FollowFromCommandLine(string value)
        {
            string[] parts = value.Split(',');
            if (!Enum.TryParse(parts[0], true, out CameraTargetKind kind))
            {
                Debug.LogWarning($"OpenSkylines: -osfollow: unknown kind '{parts[0]}'");
                return;
            }

            var camera = FindAnyObjectByType<RtsCameraController>();
            ICameraTarget target = camera == null ? null : CameraTargets.Any(kind, camera.Focus, 1);
            if (target == null)
            {
                Debug.LogWarning($"OpenSkylines: -osfollow: nothing of kind {kind} to follow");
                return;
            }

            FollowView? view = parts.Length > 1 && Enum.TryParse(parts[1], true, out FollowView v) ? v : (FollowView?)null;
            camera.Follow(target, view);
        }

        /// <summary>
        /// Plans and zones the land around the start point (town centre in the
        /// middle, houses to the west, flats to the north, shops to the east,
        /// light industry to the south), starts a building on every plot and
        /// moves the sites back up to two years, so the town is part built.
        /// </summary>
        static IEnumerator ZoningDemo(float3 centre)
        {
            yield return null;
            yield return null;
            void Plan(float2 offset, float radius, OpenSkylines.Core.Terrain.Layers.LandUse use) =>
                CommandQueue.Enqueue(new ChangeLandUsePlanCommand(centre.xz + offset, radius, use,
                    OpenSkylines.Core.Zoning.PlanAuthority.ScenarioEditor, inScenarioEditor: true));
            void Zone(float2 offset, float radius, string id) => CommandQueue.Enqueue(new PaintZoneCommand(centre.xz + offset, radius, id));

            Plan(float2.zero, 600f, OpenSkylines.Core.Terrain.Layers.LandUse.Residential);
            Plan(new float2(240f, 0f), 160f, OpenSkylines.Core.Terrain.Layers.LandUse.Commercial);
            Plan(new float2(0f, -260f), 150f, OpenSkylines.Core.Terrain.Layers.LandUse.IndustrialLight);
            Zone(new float2(-250f, 0f), 200f, "residential_low");
            Zone(new float2(0f, 250f), 180f, "residential_medium");
            Zone(new float2(60f, 180f), 70f, "residential_high");
            Zone(new float2(240f, 0f), 160f, "commercial");
            Zone(new float2(0f, -260f), 150f, "industrial_light");
            Zone(float2.zero, 130f, "mixed_centre");
            yield return null;
            yield return null;

            World world = World.DefaultGameObjectInjectionWorld;
            var layout = OpenSkylines.Simulation.Zoning.PlotService.Get(world.EntityManager, OpenSkylines.Core.Terrain.MapSession.Current);
            if (layout != null)
            {
                for (int i = OpenSkylines.Simulation.Zoning.PlotService.OccupiedCount; i < layout.Plots.Count; i++)
                {
                    CommandQueue.Enqueue(new PlaceBuildingCommand(layout.Plots[i].Area.Centre));
                }
            }

            yield return null;
            CommandQueue.Enqueue(new AdvanceConstructionCommand(730));
            yield return null;
        }

        /// <summary>Package props along the demo grid's street at x = 60 m from the start point, each kind in a row, and a traffic demo grid 700 m west to show the vehicle models.</summary>
        static void PropDemo(float3 centre)
        {
            void Row(string id, float side, float spacing, float yaw)
            {
                var points = new System.Collections.Generic.List<float2>();
                var yaws = new System.Collections.Generic.List<float>();
                for (float z = -110f; z <= 110f; z += spacing)
                {
                    points.Add(centre.xz + new float2(60f + side, z));
                    yaws.Add(yaw);
                }

                CommandQueue.Enqueue(new PlaceAssetsCommand(id, points.ToArray(), yaws.ToArray()));
            }

            Row("core.europe-starter/tree-plane", -14f, 12f, 0f);
            Row("core.europe-starter/street-lamp-heritage", -9f, 24f, 90f);
            Row("core.europe-starter/park-bench", -11f, 24f, 90f);
            Row("core.europe-starter/tree-birch", 14f, 10f, 0f);
            Row("core.europe-starter/street-lamp-column", 9f, 30f, 270f);
            Row("core.europe-starter/litter-bin", 10f, 30f, 270f);
            // Traffic on a demo grid of its own beside the town, to show the vehicle models.
            CommandQueue.Enqueue(new StartTrafficDemoCommand(centre + new float3(-700f, 0f, 0f), 3, 600));
        }

        /// <summary>A few blocks, a curve through them and a diagonal: every kind of junction the tool makes.</summary>
        /// <summary>
        /// Car parks, a depot, stops and a line in the demo town's grid (blocks of
        /// 120 m around the centre), then car trips that park, for scripted checks.
        /// </summary>
        static IEnumerator TransportDemo(float3 centre)
        {
            // Two frames, so the demo town's roads are built.
            yield return null;
            yield return null;
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null)
            {
                yield break;
            }

            EntityManager em = world.EntityManager;
            centre.y = 0f;
            void Beside(string type, float2 offset, int levels = 0)
            {
                Core.Transport.TransportFacilityType t = Core.Transport.TransportCatalog.Type(type);
                if (Simulation.Transport.TransportEditor.BesideNearestRoad(em, t, centre + new float3(offset.x, 0f, offset.y), 150f, out float3 at, out float yaw))
                {
                    CommandQueue.Enqueue(new PlaceTransportFacilityCommand(type, at, yaw, levels));
                }
            }

            Beside("parking.garage", new float2(-120f, -30f));
            Beside("parking.underground", new float2(-120f, 30f), 3);
            Beside("parking.surface", new float2(0f, 100f));
            Beside("bus.depot", new float2(120f, -10f));
            float3[] stops = { centre + new float3(-100f, 0f, -50f), centre + new float3(30f, 0f, -50f), centre + new float3(100f, 0f, 50f), centre + new float3(-30f, 0f, 70f) };
            foreach (float3 stop in stops)
            {
                CommandQueue.Enqueue(new PlaceTransportFacilityCommand(stop.z > 0f ? "bus.shelter" : "bus.stop", stop));
            }

            yield return null;
            yield return null;
            Entity depot = Simulation.Transport.TransportEditor.FindFacility(em, centre + new float3(120f, 0f, -10f), 60f,
                t => t.Kind == Core.Transport.TransportFacilityKind.BusDepot);
            var stopAt = new System.Collections.Generic.List<float3>();
            foreach (float3 stop in stops)
            {
                Entity e = Simulation.Transport.TransportEditor.FindFacility(em, stop, 20f, t => t.Kind == Core.Transport.TransportFacilityKind.BusStop);
                if (e != Entity.Null)
                {
                    stopAt.Add(em.GetComponentData<Simulation.Transport.TransportFacility>(e).Position);
                }
            }

            if (depot != Entity.Null && stopAt.Count >= 2)
            {
                CommandQueue.Enqueue(new AddBusLineCommand(em.GetComponentData<Simulation.Transport.TransportFacility>(depot).Position, stopAt, 3, 2f));
            }

            CommandQueue.Enqueue(new AddRandomTripsCommand(400));
        }

        public static void EnqueueDemoTown(float3 centre)
        {
            centre.y = 0f;
            CommandQueue.Enqueue(new BuildRoadGridCommand(centre, 3, 120f));
            CommandQueue.Enqueue(new BuildRoadCommand(Bezier3.FromQuadratic(
                centre + new float3(-300f, 0f, -100f), centre + new float3(0f, 0f, 340f), centre + new float3(300f, 0f, -100f))));
            CommandQueue.Enqueue(BuildRoadCommand.Straight(centre + new float3(180f, 0f, 180f), centre + new float3(330f, 0f, 330f)));
            CommandQueue.Enqueue(BuildRoadCommand.Straight(centre + new float3(-180f, 0f, -60f), centre + new float3(-320f, 0f, -20f)));
        }
    }
}
