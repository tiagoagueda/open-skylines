using System;
using System.Linq;
using System.Text;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Setup;
using OpenSkylines.Presentation.Tools;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;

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
                Usage = "[list | <preset> | parking|bikes|sidewalks|median|narrow on|off | surface <lane> <surface> | utility <kind> on|off | speed <km/h> | slope [terrain|adapt|elevated|tunnel] | dig [auto|cut|tbm|blast|immersed] | bores [auto|one|twin]]",
                Help = "Chooses and composes the cross-section the road tool builds, and how it meets the ground (slope). Without arguments, shows it.",
                Run = Road,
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
                case "speed" when args.Length > 1 && float.TryParse(args[1], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float kmh) && kmh > 0f:
                    next = current.WithSpeedLimit(kmh / 3.6f);
                    break;
            }

            if (next == null)
            {
                string id = args[0].Contains('.') ? args[0] : "core." + args[0];
                CrossSection preset = RoadPresets.Get(id, GameSetup.Current.TrafficSides.Road);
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

        static ushort DefaultRating(UtilityKind kind) => kind switch
        {
            UtilityKind.Water => 150,   // 150 mm main
            UtilityKind.Power => 4,     // 400 V low voltage
            UtilityKind.Sewage => 300,
            _ => 0,
        };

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
