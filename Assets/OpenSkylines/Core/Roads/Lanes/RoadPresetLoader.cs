using System.Collections.Generic;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Rail;

namespace OpenSkylines.Core.Roads.Lanes
{
    /// <summary>
    /// Registers the road and railway presets of every package of a game, in
    /// load order (a later package replaces a preset with the same id), from
    /// the files its manifest lists under <c>roads</c>
    /// (<see cref="RoadPresetFile"/>). The base game's road presets are the
    /// package <c>core.roads</c>; <see cref="RoadPresets.BuiltIn"/> keeps the
    /// same presets for when no package is loaded (tests, an empty content
    /// folder). Railway presets are composed from the ruleset in force
    /// (<see cref="RailPresets"/>); packages add their own after them.
    /// </summary>
    public static class RoadPresetLoader
    {
        /// <summary>
        /// Forgets presets of earlier games, then registers every package's.
        /// A broken preset is left out and reported in <paramref name="errors"/>,
        /// not the package. Returns how many presets were registered.
        /// </summary>
        public static int Load(IEnumerable<ModPackage> loadOrder, List<string> errors)
        {
            RoadPresets.ResetToBuiltIn();
            RailPresets.ResetToBuiltIn();
            int count = 0;
            foreach (ModPackage package in loadOrder)
            {
                foreach (string path in package.Manifest.Roads)
                {
                    string where = $"{package.Id}: {path}";
                    string text;
                    try
                    {
                        if (!package.Exists(path))
                        {
                            errors.Add($"{where} is listed under roads but is not in the package");
                            continue;
                        }

                        text = package.ReadText(path);
                    }
                    catch (ModException e)
                    {
                        errors.Add($"{where}: {e.Message}");
                        continue;
                    }

                    count += Register(where, text, errors);
                }
            }

            return count;
        }

        /// <summary>Registers the presets of one file's text; returns how many were.</summary>
        public static int Register(string where, string text, List<string> errors)
        {
            var roads = new List<RoadPresetData>();
            var rails = new List<RailCrossSection>();
            RoadPresetFile.Parse(where, text, roads, rails, errors);
            int count = 0;
            foreach (RoadPresetData data in roads)
            {
                var problems = new List<string>();
                CrossSection section = ToCrossSection(data, problems);
                List<RoadSupplement> starter = ToStarter(data, problems);
                if (section != null && starter != null)
                {
                    problems.AddRange(RoadPresets.Register(section, starter));
                }

                Report(where, data.Id, problems, errors, ref count);
            }

            foreach (RailCrossSection rail in rails)
            {
                Report(where, rail.Id, RailPresets.Register(rail), errors, ref count);
            }

            return count;
        }

        static void Report(string where, string id, List<string> problems, List<string> errors, ref int count)
        {
            if (problems.Count == 0)
            {
                count++;
                return;
            }

            errors.Add($"{where}: {id}: {string.Join("; ", problems)}");
        }

        /// <summary>The preset's starter lines (issue #638), or null (with the problem) for a word that names no utility line.</summary>
        public static List<RoadSupplement> ToStarter(RoadPresetData data, List<string> problems)
        {
            var starter = new List<RoadSupplement>();
            foreach (string word in data.Starter)
            {
                if (!RoadSupplements.TryParse(word, out RoadSupplement line) || RoadSupplements.Module(line).kind == Networks.UtilityKind.None)
                {
                    problems.Add($"starter '{word}' is not a utility line");
                    return null;
                }

                if (!starter.Contains(line)) starter.Add(line);
            }

            return starter;
        }

        /// <summary>The cross-section a preset file describes, or null (with the problems) when a supplement or wire is unknown.</summary>
        public static CrossSection ToCrossSection(RoadPresetData data, List<string> problems)
        {
            var lanes = new List<LaneSpec>();
            foreach (PresetLane lane in data.Lanes)
            {
                lanes.Add(new LaneSpec(lane.Type, lane.Direction, lane.Width, lane.Surface, lane.Turns));
            }

            // The kerb layout first: the "parking" supplement lays its strips out as deep as the layout needs.
            var section = new CrossSection(data.Id, data.Name, data.Class, data.SpeedLimit, lanes)
            {
                TrackGaugeMm = data.TrackGaugeMm, Kerb = data.Kerb, BusStops = data.BusStops,
            };
            foreach (string word in data.Supplements)
            {
                if (!RoadSupplements.TryParse(word, out RoadSupplement supplement))
                {
                    problems.Add($"supplement '{word}' is unknown");
                    return null;
                }

                if (!RoadSupplements.AppliesTo(section, supplement))
                {
                    problems.Add($"supplement '{word}' does not apply to this road");
                    return null;
                }

                section = RoadSupplements.Apply(section, supplement, true);
            }

            foreach (string word in data.Overhead)
            {
                section.Overhead |= word switch
                {
                    "trolleybus" => OverheadWires.Trolleybus,
                    "tram" => OverheadWires.TramCatenary,
                    "rail" => OverheadWires.RailCatenary,
                    "third-rail" => OverheadWires.ThirdRail,
                    _ => OverheadWires.None,
                };
            }

            return section;
        }
    }
}
