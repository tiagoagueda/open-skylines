using System;
using System.Linq;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Transport;
using OpenSkylines.Presentation.Tools;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Console commands for roads: pick the preset the road tool builds and
    /// compose its cross-section, and look at the lane network. Choosing a
    /// cross-section is local to this computer; building with it goes through
    /// the command queue like any road.
    /// </summary>
    static class RoadConsoleCommands
    {
        public static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "road",
                Usage = "[list | cost [metres] | <preset> | parking|bikes|sidewalks|median|narrow on|off | <supplement> on|off | parking parallel|angled|perpendicular | bays disabled|ev|loading|taxi|police|ambulance <per 100 m> | charger ac|ac22|dc|dc150 | surface <lane> <surface> | utility <kind> on|off | gauge standard|metre|<mm> | speed <km/h> | slope [terrain|adapt|elevated|tunnel] | bridge [auto|viaduct|girder|arch|cable|suspension|bascule|swing|lift] | height [<m>] | dig [auto|cut|tbm|blast|immersed] | bores [auto|one|twin] | services [road|own|utilities|energy|all] | roundabout [compact|single|two-lane|turbo|signalised] [here]]",
                Help = "Chooses and composes the cross-section the road tool builds, how it meets the ground (slope), the bridge type of elevated roads, and how high new road ends stand; roundabout picks the roundabout size, or places one where the camera looks (here). cost prices it (default 100 m) and shows the network's upkeep. Supplements: water, gas, fibre, lv, mv, sewer, storm, heating, bus, wide, narrow-pavements, trees, tram, trolleybus. Without arguments, shows it.",
                Run = Road,
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "junction",
                Usage = "[auto | none | priority | stop | lights | toll <euros> | gantry <euros> | green <s> | offset <s|auto> | arm <n> major|yield|stop|auto | crossing <n> marked|unmarked|none|auto | reset]",
                Help = "Shows or sets how the junction where the camera looks is controlled, and each road's sign and crossing (roads numbered as shown). toll and gantry along a road make a node there.",
                Run = Junction,
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "structure",
                Usage = "[add <preset> right|left|below|above]",
                Help = "Shows what the bridge or tunnel where the camera looks carries, or adds a deck to it (issue #34): a railway or road beside its own deck (right or left, a barrier between; in a tunnel, a second cell), or on a second level below or above it (bridges only). The new deck has its own ends: lay its approaches with the road tool.",
                Run = Structure,
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "lanes",
                Help = "Counts the lanes, turns and junctions of the lane network, by how junctions are controlled.",
                Run = _ => Lanes(),
            });
        }

        static string Describe(CrossSection section)
        {
            var text = new StringBuilder();
            text.Append($"{Translations.T(section.Name ?? section.Id)} · {section.TotalWidth:0.##} m · {section.SpeedLimit * 3.6f:0} km/h\n");
            text.Append(section.ToString());
            if (section.Modules.Count > 0)
            {
                text.Append("\n" + string.Join(", ", section.Modules.Select(m => m.ToString())));
            }

            return text.ToString();
        }

        /// <summary>The price of a length of the chosen road by item, its upkeep, its owner, and the whole network's upkeep.</summary>
        static string Cost(CrossSection section, float metres)
        {
            var text = new StringBuilder();
            RoadCostEstimate build = RoadCosts.Build(section, metres);
            RoadCostEstimate upkeep = RoadCosts.UpkeepPerYear(section, metres);
            text.Append(Translations.T("{0} of {1}: {2} to build, {3} a year to keep.", DisplayUnits.Length(metres),
                Translations.T(section.Name ?? section.Id), DisplayUnits.Money(build.Total / 100.0), DisplayUnits.Money(upkeep.Total / 100.0)));
            foreach (RoadCostItem item in RoadCostEstimate.Items)
            {
                if (build[item] > 0)
                {
                    text.Append($"\n  {Translations.T(RoadCostEstimate.Name(item))}: {DisplayUnits.Money(build[item] / 100.0)} · {DisplayUnits.Money(upkeep[item] / 100.0)}");
                }
            }

            text.Append("\n" + (RoadCosts.IsState(section)
                ? Translations.T("The state's road: only the central government (god mode) builds, changes or removes it, and pays for it.")
                : Translations.T("The municipality's road.")));
            RoadTotals totals = RoadCosts.Totals;
            text.Append("\n" + Translations.T("Network: the city's {0}, {1} a year; the state's and others' {2}, {3} a year.",
                DisplayUnits.Length(totals.MunicipalMetres), DisplayUnits.Money(totals.MunicipalUpkeepPerYearCents / 100.0),
                DisplayUnits.Length(totals.OtherMetres), DisplayUnits.Money(totals.OtherUpkeepPerYearCents / 100.0)));
            return text.ToString();
        }

        static string Road(string[] args)
        {
            if (args.Length == 0)
            {
                return Describe(RoadTool.Section);
            }

            string word = args[0].ToLowerInvariant();
            if (word == "slope")
            {
                return Slope(args.Length > 1 ? args[1].ToLowerInvariant() : null);
            }

            if (word == "roundabout")
            {
                return Roundabout(args.Skip(1).Select(a => a.ToLowerInvariant()).ToArray());
            }

            if (word == "cost")
            {
                float metres = 100f;
                if (args.Length > 1 && !float.TryParse(args[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out metres))
                {
                    return Translations.T("Usage: road cost [metres]");
                }

                return Cost(RoadTool.Section, Mathf.Max(1f, metres));
            }

            if (word == "bridge")
            {
                return Bridge(args.Length > 1 ? args[1].ToLowerInvariant() : null);
            }

            if (word == "height")
            {
                return Height(args.Length > 1 ? args[1] : null);
            }

            // Retaining walls instead of slopes (#571).
            if (word == "walls")
            {
                string arg = args.Length > 1 ? args[1].ToLowerInvariant() : null;
                if (arg == "on" || arg == "yes") RoadTool.Walls = true;
                else if (arg == "off" || arg == "no") RoadTool.Walls = false;
                else if (arg != null) return Translations.T("Usage: road walls [on|off]");
                return RoadTool.Walls
                    ? Translations.T("New roads hold their cuttings and embankments with retaining walls.")
                    : Translations.T("New roads have sloped cuttings and embankments.");
            }

            if (word == "services")
            {
                return Services(args.Length > 1 ? args[1].ToLowerInvariant() : null);
            }

            if (word == "bores")
            {
                return Bores(args.Length > 1 ? args[1].ToLowerInvariant() : null);
            }

            if (word == "dig")
            {
                return Dig(args.Length > 1 ? args[1].ToLowerInvariant() : null);
            }

            if (word == "list")
            {
                return string.Join("\n", RoadPresets.Ids.Select(id => $"{id} · {RoadPresets.Get(id).TotalWidth:0.##} m"));
            }

            CrossSection current = RoadTool.Section;
            bool? on = args.Length > 1 ? args[1].ToLowerInvariant() switch
            {
                "on" or "yes" or "1" => true,
                "off" or "no" or "0" => false,
                _ => (bool?)null,
            } : null;

            CrossSection next = null;
            switch (word)
            {
                case "parking" when on.HasValue:
                    next = current.WithParking(RoadSide.Both, on.Value);
                    break;
                case "parking" when args.Length > 1 && KerbParkingChoices.TryParseLayout(args[1], out ParkingLayout layout):
                    next = KerbParkingChoices.SetLayout(current, layout);
                    break;
                case "bays" when args.Length > 2 && KerbParkingChoices.TryParseUse(args[1], out BayUse use) && int.TryParse(args[2], out int perHundred):
                    next = KerbParkingChoices.SetReserved(current, use, perHundred);
                    break;
                case "charger" when args.Length > 1 && KerbParkingChoices.TryParseCharger(args[1], out ChargerKind charger):
                    next = KerbParkingChoices.SetCharger(current, charger);
                    break;
                case "bikes" when on.HasValue:
                    next = current.WithBikeLanes(RoadSide.Both, on.Value);
                    break;
                case "sidewalks" when on.HasValue:
                    next = current.WithSidewalks(RoadSide.Both, on.Value);
                    break;
                case "median" when on.HasValue:
                    next = current.WithMedian(on.Value);
                    break;
                case "narrow" when on.HasValue:
                    next = current.Narrow(on.Value);
                    break;
                case "surface" when args.Length > 2 &&
                    Enum.TryParse(args[1], true, out LaneType laneType) && Enum.TryParse(args[2], true, out Surface surface):
                    next = current.SetSurface(laneType, surface);
                    break;
                case "utility" when args.Length > 2 && Enum.TryParse(args[1], true, out UtilityKind kind):
                    bool lay = args[2].ToLowerInvariant() is "on" or "yes" or "1";
                    next = current.WithModule(kind, lay, DefaultRating(kind));
                    break;
                case "gauge" when args.Length > 1 && TryGauge(args[1], out int gaugeMm):
                    next = current.WithTrackGauge(gaugeMm);
                    break;
                case "speed" when args.Length > 1 && float.TryParse(args[1], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float kmh) && kmh > 0f:
                    next = current.WithSpeedLimit(kmh / 3.6f);
                    break;
            }

            if (next == null && on.HasValue && RoadSupplements.TryParse(word, out RoadSupplement supplement))
            {
                next = RoadSupplements.Apply(current, supplement, on.Value);
            }

            if (next == null)
            {
                string id = args[0].Contains('.') ? args[0] : "core." + args[0];
                CrossSection preset = RoadPresets.Get(id, GameSetup.Current.TrafficSides);
                if (preset == null)
                {
                    return Translations.T("No such preset or change. Try: road list");
                }

                next = preset;
            }

            var problems = next.Validate();
            if (problems.Count > 0)
            {
                return string.Join("\n", problems);
            }

            RoadTool.Section = next;
            return Describe(next);
        }

        /// <summary>A track gauge from a name (standard, metre, iberian) or millimetres; 0 is standard.</summary>
        static bool TryGauge(string word, out int gaugeMm)
        {
            switch (word.ToLowerInvariant())
            {
                case "standard": gaugeMm = 0; return true;
                case "metre" or "meter": gaugeMm = 1000; return true;
                case "iberian": gaugeMm = 1668; return true;
            }

            return int.TryParse(word, out gaugeMm) && gaugeMm >= 600 && gaugeMm <= 1700;
        }

        /// <summary>Shows or sets how the road tool's roads meet the ground.</summary>
        static string Slope(string word)
        {
            RoadVerticalMode? mode = word switch
            {
                null => RoadTool.Vertical,
                "terrain" or "follow" => RoadVerticalMode.FollowTerrain,
                "adapt" or "cut" or "fill" or "graded" => RoadVerticalMode.ConstantSlopeGraded,
                "elevated" or "viaduct" or "bridge" => RoadVerticalMode.ConstantSlopeElevated,
                "tunnel" => RoadVerticalMode.ConstantSlopeTunnel,
                _ => null,
            };

            if (mode == null)
            {
                return Translations.T("Slopes: terrain, adapt, elevated, tunnel.");
            }

            RoadTool.SetVertical(mode.Value);
            return RoadTool.VerticalName(mode.Value);
        }

        /// <summary>Shows or picks the roundabout size; with "here", places one where the camera looks.</summary>
        static string Roundabout(string[] args)
        {
            bool here = args.Contains("here");
            string sizeWord = args.FirstOrDefault(a => a != "here");
            if (sizeWord != null)
            {
                if (!RoundaboutDesign.TryParse(sizeWord, out RoundaboutSize size))
                {
                    return Translations.T("Roundabouts: compact, single, two-lane, turbo, signalised.");
                }

                RoadTool.RoundaboutSize = size;
            }

            RoundaboutSpec spec = RoundaboutDesign.Spec(RoadTool.RoundaboutSize);
            string what = Translations.T("{0}, {1} across.", Translations.T(RoundaboutDesign.Name(spec.Size)), DisplayUnits.Length(spec.InscribedDiameter));
            if (!here)
            {
                return what;
            }

            CommandQueue.Enqueue(new BuildRoundaboutCommand(ViewCentre(), spec.Size)
            {
                AsState = Core.Politics.GovernanceSession.LocalMay(Core.Politics.Permissions.StateGrid),
            });
            return what + " " + Translations.T("Placing it where the camera looks.");
        }

        /// <summary>Shows or sets the bridge type the road tool's elevated roads are built with.</summary>
        static string Bridge(string word)
        {
            BridgeStyle? style = word switch
            {
                null => RoadTool.Bridge,
                "auto" => BridgeStyle.Auto,
                "viaduct" or "beam" => BridgeStyle.Viaduct,
                "girder" or "box" => BridgeStyle.Girder,
                "arch" => BridgeStyle.Arch,
                "cable" or "cable-stayed" or "stayed" => BridgeStyle.CableStayed,
                "suspension" => BridgeStyle.Suspension,
                "bascule" => BridgeStyle.Bascule,
                "swing" => BridgeStyle.Swing,
                "lift" or "vertical-lift" => BridgeStyle.VerticalLift,
                _ => null,
            };

            if (style == null)
            {
                return Translations.T("Bridges: auto, viaduct, girder, arch, cable, suspension, bascule, swing, lift.");
            }

            RoadTool.Bridge = style.Value;
            return RoadTool.BridgeName(style.Value);
        }

        /// <summary>Shows or sets how high above the ground new road ends stand (constant slopes only).</summary>
        static string Height(string word)
        {
            if (word != null)
            {
                if (!float.TryParse(word, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float metres))
                {
                    return Translations.T("Height in metres above the ground, 0 to {0}; in tunnel mode down to -{1}, below the ground.", RoadShape.MaxElevation, RoadShape.MaxDepth);
                }

                RoadTool.Elevation = metres;
            }

            return RoadTool.ElevationText();
        }

        /// <summary>Shows or sets how the road tool's tunnels are dug.</summary>
        static string Dig(string word)
        {
            switch (word)
            {
                case null:
                    return RoadTool.DigName(RoadTool.Dig);
                case "auto":
                    RoadTool.Dig = null;
                    break;
                case "cut":
                    RoadTool.Dig = Core.Underground.DigMethod.CutAndCover;
                    break;
                case "tbm" or "bore":
                    RoadTool.Dig = Core.Underground.DigMethod.TunnelBoring;
                    break;
                case "blast":
                    RoadTool.Dig = Core.Underground.DigMethod.DrillAndBlast;
                    break;
                case "immersed" or "tube":
                    RoadTool.Dig = Core.Underground.DigMethod.ImmersedTube;
                    break;
                default:
                    return Translations.T("Dig methods: auto, cut, tbm, blast, immersed.");
            }

            return RoadTool.DigName(RoadTool.Dig);
        }

        /// <summary>Shows or sets how the bores of the road tool's tunnels are laid out.</summary>
        static string Bores(string word)
        {
            switch (word)
            {
                case null:
                    break;
                case "auto":
                    RoadTool.Layout = Core.Underground.TunnelLayout.Auto;
                    break;
                case "one" or "single":
                    RoadTool.Layout = Core.Underground.TunnelLayout.SingleBore;
                    break;
                case "twin" or "two":
                    RoadTool.Layout = Core.Underground.TunnelLayout.TwinBore;
                    break;
                default:
                    return Translations.T("Bore layouts: auto, one, twin.");
            }

            return RoadTool.LayoutName(RoadTool.Layout);
        }

        /// <summary>Shows or sets the utility lines the road tool's tunnels carry.</summary>
        static string Services(string word)
        {
            switch (word)
            {
                case null:
                    break;
                case "road" or "none":
                    RoadTool.Services = TunnelServices.AsTheRoad;
                    break;
                case "own":
                    RoadTool.Services = TunnelServices.Own;
                    break;
                case "utilities":
                    RoadTool.Services = TunnelServices.Utilities;
                    break;
                case "energy":
                    RoadTool.Services = TunnelServices.Energy;
                    break;
                case "all":
                    RoadTool.Services = TunnelServices.All;
                    break;
                default:
                    return Translations.T("Tunnel services: road, own, utilities, energy, all.");
            }

            return TunnelServicePresets.Name(RoadTool.Services) + ".";
        }

        static ushort DefaultRating(UtilityKind kind) => kind switch
        {
            UtilityKind.Water => 150,   // 150 mm main
            UtilityKind.Power => 4,     // 400 V low voltage
            UtilityKind.Sewage => 300,
            _ => 0,
        };

        // ------------------------------------------------------------ junctions

        static EntityManager? Em
        {
            get
            {
                World world = World.DefaultGameObjectInjectionWorld;
                return world != null && world.IsCreated ? world.EntityManager : (EntityManager?)null;
            }
        }

        /// <summary>Where the camera looks, on the ground.</summary>
        static float3 ViewCentre()
        {
            Camera camera = Camera.main;
            if (camera == null)
            {
                return float3.zero;
            }

            var ray = new Ray(camera.transform.position, camera.transform.forward);
            if (Core.Terrain.MapSession.HasMap && Core.Terrain.MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit))
            {
                return new float3(hit.x, 0f, hit.z);
            }

            var ground = new Plane(Vector3.up, Vector3.zero);
            return ground.Raycast(ray, out float distance) ? (float3)ray.GetPoint(distance) : new float3(camera.transform.position.x, 0f, camera.transform.position.z);
        }

        /// <summary>What the structure where the camera looks carries, or a deck added to it (#34).</summary>
        static string Structure(string[] args)
        {
            if (Em == null)
            {
                return Translations.T("No city is open.");
            }

            EntityManager em = Em.Value;
            float3 view = ViewCentre();
            Entity segment = RoadNetworkEditor.FindSegment(em, view, RoadSpec.SnapRadius, out _);
            if (segment == Entity.Null)
            {
                return Translations.T("No road or railway where the camera looks.");
            }

            if (args.Length == 0)
            {
                Entity host = RoadNetworkEditor.IsCarriedDeck(em, segment, out SharedStructure carried) ? carried.Host : segment;
                if (!RoadNetworkEditor.StructureRange(em, host, out _, out _, out bool tunnel) && host == segment)
                {
                    return Translations.T("There is no bridge or tunnel there to carry it.");
                }

                var text = new StringBuilder();
                text.Append(tunnel ? Translations.T("Tunnel carrying:") : Translations.T("Bridge carrying:"));
                text.Append($"\n  {Translations.T(SegmentCrossSection.Read(em, host).Name ?? "")}");
                using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<SharedStructure>());
                using Unity.Collections.NativeArray<Entity> decks = query.ToEntityArray(Unity.Collections.Allocator.Temp);
                foreach (Entity deck in decks)
                {
                    SharedStructure share = em.GetComponentData<SharedStructure>(deck);
                    if (share.Host != host) continue;
                    string where = share.Level switch
                    {
                        StructureLevel.Below => Translations.T("below, {0} lower", DisplayUnits.Length(-share.Offset)),
                        StructureLevel.Above => Translations.T("above, {0} higher", DisplayUnits.Length(share.Offset)),
                        _ => share.Offset < 0f ? Translations.T("beside, on the left") : Translations.T("beside, on the right"),
                    };
                    text.Append($"\n  {Translations.T(SegmentCrossSection.Read(em, deck).Name ?? "")} · {where}");
                }

                return text.ToString();
            }

            if (args[0].ToLowerInvariant() != "add" || args.Length < 3)
            {
                return Translations.T("Usage: structure [add <preset> right|left|below|above]");
            }

            CrossSection section = RoadPresets.Get(args[1], GameSetup.Current.TrafficSides);
            if (section == null)
            {
                return Translations.T("No preset called {0}.", args[1]);
            }

            StructureLevel level;
            bool left = false;
            switch (args[2].ToLowerInvariant())
            {
                case "right": level = StructureLevel.Beside; break;
                case "left": level = StructureLevel.Beside; left = true; break;
                case "below": level = StructureLevel.Below; break;
                case "above": level = StructureLevel.Above; break;
                default: return Translations.T("Usage: structure [add <preset> right|left|below|above]");
            }

            CommandQueue.Enqueue(new AddStructureDeckCommand(view, section, level, left));
            return Translations.T("Adding a deck to the structure where the camera looks.");
        }

        static string Junction(string[] args)
        {
            if (Em == null)
            {
                return Translations.T("No city is open.");
            }

            EntityManager em = Em.Value;
            float3 view = ViewCentre();
            Entity node = RoadNetworkEditor.FindNode(em, view, SetJunctionCommand.Radius);
            string word = args.Length > 0 ? args[0].ToLowerInvariant() : string.Empty;

            // Tolls may go along a road, where there is no node yet.
            if ((word == "toll" || word == "gantry") && args.Length > 1 && TryNumber(args[1], out float euros))
            {
                JunctionSettings toll = JunctionSettings.Of(word == "toll" ? IntersectionControl.TollBarrier : IntersectionControl.TollGantry);
                toll.TollCents = (int)math.round(euros * 100f);
                CommandQueue.Enqueue(new SetJunctionCommand(view, toll, alongRoad: true));
                return Translations.T("Putting a toll where the camera looks.");
            }

            if (node == Entity.Null)
            {
                return Translations.T("No junction where the camera looks.");
            }

            float3 at = em.GetComponentData<RoadNode>(node).Position;
            JunctionSettings settings = JunctionEditor.Get(em, node);
            DynamicBuffer<NodeSegment> links = em.GetBuffer<NodeSegment>(node, isReadOnly: true);
            var roads = new Entity[links.Length];
            for (int i = 0; i < roads.Length; i++)
            {
                roads[i] = links[i].Segment;
            }

            switch (word)
            {
                case "":
                    return DescribeJunction(em, node, settings, roads);
                case "reset":
                    CommandQueue.Enqueue(new ResetJunctionCommand(at));
                    return Translations.T("Back to the game's choice.");
                case "auto":
                    settings.Override = false;
                    break;
                case "none":
                case "priority":
                case "stop":
                case "lights":
                    settings.Override = true;
                    settings.Control = word switch
                    {
                        "none" => IntersectionControl.Uncontrolled,
                        "priority" => IntersectionControl.Priority,
                        "stop" => IntersectionControl.AllWayStop,
                        _ => IntersectionControl.Signal,
                    };
                    break;
                case "green" when args.Length > 1 && TryNumber(args[1], out float green):
                    settings.GreenMs = (int)math.round(green * 1000f);
                    break;
                case "fixed":
                case "actuated":
                case "adaptive":
                    // Issue #162: how the lights time their stages.
                    settings.Mode = word == "actuated" ? Core.Traffic.SignalMode.Actuated
                        : word == "adaptive" ? Core.Traffic.SignalMode.Adaptive
                        : Core.Traffic.SignalMode.FixedTime;
                    break;
                case "offset" when args.Length > 1:
                    settings.OffsetMs = TryNumber(args[1], out float offset) ? (int)math.round(offset * 1000f) : -1;
                    break;
                case "arm":
                case "crossing":
                {
                    if (args.Length < 3 || !int.TryParse(args[1], out int armNumber) || armNumber < 1 || armNumber > roads.Length)
                    {
                        return Translations.T("Give a road number from 1 to {0}; type junction to see them.", roads.Length);
                    }

                    Entity segment = roads[armNumber - 1];
                    ArmSettings arm = JunctionEditor.GetArm(em, node, segment);
                    string value = args[2].ToLowerInvariant();
                    if (word == "arm")
                    {
                        arm.OverrideRule = value != "auto";
                        arm.Rule = value switch { "major" => ApproachRule.Major, "stop" => ApproachRule.Stop, _ => ApproachRule.Yield };
                    }
                    else
                    {
                        arm.Crossing = value switch
                        {
                            "marked" => CrossingRule.Marked,
                            "unmarked" => CrossingRule.Unmarked,
                            "none" => CrossingRule.None,
                            _ => CrossingRule.Auto,
                        };
                    }

                    RoadSegment data = em.GetComponentData<RoadSegment>(segment);
                    float3 towards = at + math.normalizesafe(RoadGeometry.ArmDirection(data.Curve, data.Start == node)) * 20f;
                    CommandQueue.Enqueue(new SetJunctionArmCommand(at, towards, arm));
                    return Translations.T("Road {0}: {1}.", armNumber, arm.ToString());
                }

                default:
                    return Translations.T("Use: junction, junction auto|none|priority|stop|lights, fixed|actuated|adaptive, green <s>, offset <s|auto>, arm <n> major|yield|stop|auto, crossing <n> marked|unmarked|none|auto, toll <euros>, gantry <euros>, reset.");
            }

            if (settings.Override && !JunctionSettings.Allowed(settings.Control, JunctionArms.VehicleArms(em, node)))
            {
                return Translations.T("That does not fit a junction of {0} roads.", JunctionArms.VehicleArms(em, node));
            }

            CommandQueue.Enqueue(new SetJunctionCommand(at, settings));
            return settings.ToString();
        }

        static string DescribeJunction(EntityManager em, Entity node, JunctionSettings settings, Entity[] roads)
        {
            var text = new StringBuilder();
            LaneNetworkSingleton lanes = LaneNetworkSystem.Get(em);
            int j = lanes?.Nodes == null ? -1 : System.Array.IndexOf(lanes.Nodes, node);
            string inForce = j >= 0 && j < lanes.Network.Junctions.Length ? lanes.Network.Junctions[j].Control.ToString() : "?";
            text.Append(settings.Override ? $"{settings} (set)" : $"{inForce} (auto)");
            for (int i = 0; i < roads.Length; i++)
            {
                RoadSegment data = em.GetComponentData<RoadSegment>(roads[i]);
                float3 d = RoadGeometry.ArmDirection(data.Curve, data.Start == node);
                float heading = (math.degrees(math.atan2(d.x, d.z)) + 360f) % 360f;
                text.Append($"\n{i + 1}: {heading:0}° · {SegmentCrossSection.Read(em, roads[i]).Name} · {JunctionEditor.GetArm(em, node, roads[i])}");
            }

            return text.ToString();
        }

        static bool TryNumber(string text, out float value) =>
            float.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value);

        static string Lanes()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            LaneNetworkSingleton singleton = world == null ? null : LaneNetworkSystem.Get(world.EntityManager);
            if (singleton == null)
            {
                return Translations.T("No roads yet.");
            }

            LaneNetwork network = singleton.Network;
            var byControl = network.Junctions.GroupBy(j => j.Control).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}");
            return $"{network.Lanes.Length} lanes · {network.Turns.Length} turns · {network.Conflicts.Length / 2} conflicts\n" +
                   $"{network.Junctions.Length} junctions: {string.Join(", ", byControl)}";
        }
    }
}
