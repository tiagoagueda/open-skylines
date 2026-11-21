using System;
using System.Linq;
using System.Text;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Bridges;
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
                Usage = "[list | <preset> | parking|bikes|sidewalks|median|narrow on|off | surface <lane> <surface> | utility <kind> on|off | speed <km/h> | slope [terrain|adapt|elevated] | bridge [auto|viaduct|girder|arch|cable|suspension] | height [<m>]]",
                Help = "Chooses and composes the cross-section the road tool builds, how it meets the ground (slope), the bridge type of elevated roads, and how high new road ends stand. Without arguments, shows it.",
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

            if (word == "bridge")
            {
                return Bridge(args.Length > 1 ? args[1].ToLowerInvariant() : null);
            }

            if (word == "height")
            {
                return Height(args.Length > 1 ? args[1] : null);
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
                _ => null,
            };

            if (mode == null)
            {
                return Translations.T("Slopes: terrain, adapt, elevated.");
            }

            RoadTool.SetVertical(mode.Value);
            return RoadTool.VerticalName(mode.Value);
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
                _ => null,
            };

            if (style == null)
            {
                return Translations.T("Bridges: auto, viaduct, girder, arch, cable, suspension.");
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
                    return Translations.T("Height in metres above the ground, 0 to {0}.", RoadShape.MaxElevation);
                }

                RoadTool.Elevation = metres;
            }

            return Translations.T("New road ends {0} above the ground.", DisplayUnits.Length(RoadTool.Elevation));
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
