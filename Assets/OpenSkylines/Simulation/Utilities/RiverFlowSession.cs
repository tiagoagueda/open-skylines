using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Import;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Zoning;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// The rivers of the game in progress (issue #393): the
    /// <see cref="RiverFlow"/> network over the open map's river lines,
    /// worked out the first time it is asked for after a map opens. The
    /// utility system adds up the weather every solve
    /// (<see cref="AddWeather"/>) and the rivers move on every
    /// <see cref="StepHours"/> game hours; the land's sealing and tree cover
    /// are read again each calendar month. Without river lines (invented
    /// maps, tests) <see cref="Current"/> is null and river producers keep
    /// the stand-in seasonal curve (<see cref="StandInClimate.RiverFlowPermille"/>).
    /// Saved by <see cref="RiverFlowSaveSection"/>. Main thread.
    /// </summary>
    public static class RiverFlowSession
    {
        /// <summary>Game hours between steps of the rivers.</summary>
        public const double StepHours = 3d;

        static RiverFlow s_Flow;
        static TerrainMap s_Map;
        static bool s_Built;
        static bool s_Started;
        static RiverWeather s_Pending;
        static long s_CoverMonth = long.MinValue;
        static readonly List<RiverExchange> s_Exchanges = new List<RiverExchange>();

        /// <summary>The rivers over the open map; null without a map or river lines.</summary>
        public static RiverFlow Current
        {
            get
            {
                TerrainMap map = MapSession.Current;
                if (map == null) return null;
                if (!s_Built || s_Map != map)
                {
                    Build(map);
                }

                return s_Flow;
            }
        }

        static void Build(TerrainMap map)
        {
            s_Map = map;
            s_Built = true;
            s_Started = false;
            s_Pending = default;
            s_CoverMonth = long.MinValue;
            s_Exchanges.Clear();

            var lines = new List<RiverLine>(map.WaterLines.Count);
            foreach (WaterLine line in map.WaterLines)
            {
                if (line.Points == null || line.Points.Length < 2) continue;
                var xs = new float[line.Points.Length];
                var zs = new float[line.Points.Length];
                for (int p = 0; p < xs.Length; p++)
                {
                    xs[p] = line.Points[p].x;
                    zs[p] = line.Points[p].y;
                }

                lines.Add(new RiverLine(line.Width, xs, zs));
            }

            if (lines.Count == 0)
            {
                s_Flow = null;
                return;
            }

            MapDefinition d = map.Definition;
            // The map's real mean flows replace the width estimate of rivers coming in from beyond it (#581); the same files give the same network everywhere.
            s_Flow = new RiverFlow(lines, d.Min.x, d.Min.y, d.Width, d.Length, d.SeaLevel, (x, z) => map.BaseHeightAt(new float2(x, z)), map.RiverMeans);
        }

        /// <summary>
        /// Adds the weather of the last <paramref name="elapsedMs"/> and, once
        /// <see cref="StepHours"/> have gathered, moves the rivers on with the
        /// exchanges last set. <paramref name="waterMmPerHour"/> is rain and
        /// melting snow reaching the ground.
        /// </summary>
        public static void AddWeather(EntityManager em, long nowMs, long elapsedMs, double waterMmPerHour, double temperatureC)
        {
            RiverFlow flow = Current;
            if (flow == null) return;

            if (!s_Started)
            {
                flow.WarmStart(StandInClimate.RiverFlowPermille(nowMs));
                s_Started = true;
            }

            long month = GameCalendar.MonthNumber(nowMs);
            if (month != s_CoverMonth)
            {
                s_CoverMonth = month;
                RefreshCover(em, flow);
            }

            s_Pending.Add(elapsedMs / (double)GameCalendar.MsPerHour, waterMmPerHour, temperatureC);
            if (s_Pending.Hours >= StepHours)
            {
                flow.Step(s_Pending, EdgePermille(nowMs), s_Exchanges, GameCalendar.YearOf(nowMs));
                s_Pending = default;
            }
        }

        /// <summary>
        /// What rivers bring in from beyond the map, thousandths of their
        /// mean: the season (<see cref="StandInClimate.RiverFlowPermille"/>),
        /// less in a drought, whose land upstream is as dry (issue #351,
        /// <see cref="OpenSkylines.Core.Disasters.Drought.EdgePermille"/>).
        /// </summary>
        public static int EdgePermille(long nowMs) =>
            (int)((long)StandInClimate.RiverFlowPermille(nowMs) * OpenSkylines.Core.Disasters.DroughtSession.Current.EdgePermille / 1000);

        /// <summary>Sealing from the heat island layer (its sealed-ground warming), tree cover from the tree cover layer.</summary>
        static void RefreshCover(EntityManager em, RiverFlow flow)
        {
            TerrainMap map = MapSession.Current;
            NumberLayer heat = HeatIslandSession.Layer(em);
            NumberLayer trees = GreenCover.TreeCover(map.NumberLayers);
            flow.RefreshCover((x, z) =>
            {
                float sealedShare = heat == null || heat.IsEmpty ? 0f : heat.Sample(x, z) / HeatIsland.SealedHere;
                float treeShare = trees == null || trees.IsEmpty ? 0f : trees.Sample(x, z);
                return (sealedShare, treeShare);
            });
        }

        /// <summary>What intakes take and outfalls put into the rivers, for the next step (replaces the last set).</summary>
        public static void SetExchanges(IEnumerable<RiverExchange> exchanges)
        {
            s_Exchanges.Clear();
            if (exchanges != null) s_Exchanges.AddRange(exchanges);
        }

        /// <summary>The flow of the river nearest a point, m³/s; false without rivers or none within <paramref name="maxDistance"/>.</summary>
        public static bool TryFlowAt(float x, float z, float maxDistance, out double m3s)
        {
            RiverFlow flow = Current;
            m3s = 0d;
            return flow != null && flow.TryFlowAt(x, z, maxDistance, out m3s);
        }

        /// <summary>The stretch nearest a point, or -1.</summary>
        public static int ReachAt(float x, float z, float maxDistance) => Current?.ReachAt(x, z, maxDistance) ?? -1;

        /// <summary>Writes whether the rivers have started, the weather gathered, the month the cover was read, the exchanges and the water account.</summary>
        public static void Write(BinaryWriter w)
        {
            RiverFlow flow = Current;
            w.Write(flow != null);
            if (flow == null) return;
            w.Write(s_Started);
            s_Pending.Write(w);
            w.Write(s_CoverMonth);
            w.Write(s_Exchanges.Count);
            foreach (RiverExchange e in s_Exchanges)
            {
                w.Write(e.Reach);
                w.Write(e.M3PerS);
            }

            flow.Write(w);
        }

        /// <summary>Reads what <see cref="Write"/> wrote; false when it was for other rivers (they start afresh).</summary>
        public static bool Read(BinaryReader r)
        {
            Reset();
            RiverFlow flow = Current;
            if (!r.ReadBoolean()) return true;

            bool started = r.ReadBoolean();
            RiverWeather pending = RiverWeather.Read(r);
            long coverMonth = r.ReadInt64();
            int count = global::OpenSkylines.Core.Saving.BoundedRead.Count(r, 12, what: "the river exchanges");
            var exchanges = new List<RiverExchange>(count);
            for (int i = 0; i < count; i++)
            {
                exchanges.Add(new RiverExchange(r.ReadInt32(), r.ReadDouble()));
            }

            if (flow == null)
            {
                RiverFlow.Skip(r);
                return false;
            }

            if (!flow.Read(r)) return false;
            s_Started = started;
            s_Pending = pending;
            s_CoverMonth = coverMonth;
            s_Exchanges.AddRange(exchanges);
            return true;
        }

        /// <summary>Forget the rivers (a new game, tests); worked out again when next asked for.</summary>
        public static void Reset()
        {
            s_Flow = null;
            s_Map = null;
            s_Built = false;
            s_Started = false;
            s_Pending = default;
            s_CoverMonth = long.MinValue;
            s_Exchanges.Clear();
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }
}
