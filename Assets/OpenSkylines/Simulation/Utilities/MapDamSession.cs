using System;
using System.Collections.Generic;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Import;
using OpenSkylines.Core.Underground;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>What a dam that came with a real map was in OpenStreetMap (issue #400).</summary>
    public sealed class MapDamInfo
    {
        public long OsmId;
        public string Name;

        /// <summary>What its tags say it is for: the parts #396, #397 and #398 may give it.</summary>
        public MapDamPurposes Purposes;
    }

    /// <summary>
    /// Real maps' dams in the game (issue #400): once per game, at the first
    /// utility solve, the dams stored with an imported map
    /// (<see cref="OsmDams.FileName"/>) are planned over the map's ground
    /// (<see cref="OsmDams.Plan"/>) and added to <see cref="DamSession"/>
    /// finished and working, their reservoirs full at the mapped level. One
    /// dam per reservoir: where several are mapped on one water (a main dam
    /// and saddle dams) the highest is the working one. Who owns each follows
    /// the ruleset as for any dam (<see cref="DamSession.StateOwned"/>). From
    /// then on they are the game's dams, saved in <c>utilities.dams</c>; this
    /// keeps whether the map's dams were placed and what each was in
    /// OpenStreetMap (<see cref="MapDamSaveSection"/>). Games saved before
    /// keep their lakes. Main thread.
    /// </summary>
    public static class MapDamSession
    {
        static DamWorks s_Works;
        static bool s_Placed;
        static readonly Dictionary<int, MapDamInfo> s_Info = new Dictionary<int, MapDamInfo>();

        static void Bind(DamWorks works)
        {
            if (ReferenceEquals(works, s_Works)) return;
            s_Works = works;
            s_Placed = false;
            s_Info.Clear();
        }

        /// <summary>What a dam was in OpenStreetMap, or null when it was built in the game.</summary>
        public static MapDamInfo Info(Dam dam)
        {
            Bind(DamSession.Current);
            return dam != null && s_Info.TryGetValue(dam.Id, out MapDamInfo info) ? info : null;
        }

        /// <summary>Places the map's dams the first time the game's dams move on (from <see cref="DamSession.Step"/>).</summary>
        public static void PlaceOnce(DamWorks works, long nowMs)
        {
            Bind(works);
            if (s_Placed || works == null) return;
            s_Placed = true;

            TerrainMap map = MapSession.Current;
            if (map == null) return;
            List<MapDamSite> sites;
            try
            {
                sites = OsmDams.Load(MapSession.Folder);
            }
            catch (Exception e) when (e is System.IO.IOException || e is System.IO.InvalidDataException)
            {
                UnityEngine.Debug.LogWarning($"OpenSkylines: the map's dams could not be read ({e.Message}); its reservoirs stay lakes");
                return;
            }

            if (sites.Count == 0) return;

            MapDefinition d = map.Definition;
            RiverFlow flow = RiverFlowSession.Current;
            var chosen = new Dictionary<long, (MapDamSite site, DamPlan plan)>();
            var order = new List<long>();
            foreach (MapDamSite site in sites)
            {
                double mean = double.NaN;
                if (flow != null)
                {
                    float2 a = new float2(site.Xs[0], site.Zs[0]), b = new float2(site.Xs[site.Xs.Length - 1], site.Zs[site.Zs.Length - 1]);
                    float2 middle = (a + b) * 0.5f;
                    int reach = flow.ReachAt(middle.x, middle.y, math.max(60f, math.distance(a, b) * 0.5f));
                    if (reach >= 0) mean = flow.Reach(reach).YearlyMeanM3s;
                }

                DamPlan plan = OsmDams.Plan(site, d.SamplesX, d.SamplesZ, d.Min.x, d.Min.y, d.CellSize, (i, j) => map.Sample(0, i, j), GroundModel.Current, mean);
                string label = site.Name != null ? $"{site.Kind} {site.OsmId} ({site.Name})" : $"{site.Kind} {site.OsmId}";
                if (plan.Reason != null)
                {
                    UnityEngine.Debug.Log($"OpenSkylines: {label} cannot work as a dam here ({plan.Reason}); its water stays a lake");
                    continue;
                }

                if (works.At(plan.BedX, plan.BedZ, 40f) != null) continue;
                if (!chosen.TryGetValue(site.ReservoirId, out var held))
                {
                    order.Add(site.ReservoirId);
                }
                else if (held.plan.HeightM >= plan.HeightM)
                {
                    continue;
                }

                chosen[site.ReservoirId] = (site, plan);
            }

            foreach (long reservoir in order)
            {
                (MapDamSite site, DamPlan plan) = chosen[reservoir];
                Dam dam = works.Add(plan, nowMs - plan.BuildDays * GameCalendar.MsPerDay, startFull: true);
                s_Info[dam.Id] = new MapDamInfo { OsmId = site.OsmId, Name = site.Name, Purposes = site.Purposes };
            }

            UnityEngine.Debug.Log($"OpenSkylines: {order.Count} of the map's {sites.Count} dams work as dams");
        }

        // ------------------------------------------------------------------ saving

        public static void Write(System.IO.BinaryWriter w)
        {
            DamWorks works = DamSession.Current;
            Bind(works);
            w.Write(s_Placed);
            var kept = new List<KeyValuePair<int, MapDamInfo>>();
            foreach (KeyValuePair<int, MapDamInfo> kv in s_Info)
            {
                if (works?.Get(kv.Key) != null) kept.Add(kv);
            }

            kept.Sort((a, b) => a.Key.CompareTo(b.Key));
            w.Write(kept.Count);
            foreach (KeyValuePair<int, MapDamInfo> kv in kept)
            {
                w.Write(kv.Key);
                w.Write(kv.Value.OsmId);
                w.Write(kv.Value.Name ?? "");
                w.Write((byte)kv.Value.Purposes);
            }
        }

        public static void Read(System.IO.BinaryReader r)
        {
            Bind(DamSession.Current);
            s_Info.Clear();
            s_Placed = r.ReadBoolean();
            int count = r.ReadInt32();
            for (int k = 0; k < count; k++)
            {
                int id = r.ReadInt32();
                var info = new MapDamInfo { OsmId = r.ReadInt64(), Name = r.ReadString(), Purposes = (MapDamPurposes)r.ReadByte() };
                if (info.Name.Length == 0) info.Name = null;
                s_Info[id] = info;
            }
        }

        /// <summary>A game saved before real maps had dams: its reservoirs stay lakes.</summary>
        public static void ReadMissing()
        {
            Bind(DamSession.Current);
            s_Info.Clear();
            s_Placed = true;
        }

        public static void Reset()
        {
            s_Works = null;
            s_Placed = false;
            s_Info.Clear();
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }

    /// <summary>
    /// Real maps' dams (issue #400, <see cref="MapDamSession"/>): whether the
    /// map's dams were placed in this game and what each was in
    /// OpenStreetMap. After the dams (<c>utilities.dams</c>). A save without it
    /// is from before: the map's reservoirs stay lakes.
    /// </summary>
    [SaveSection]
    public sealed class MapDamSaveSection : SaveSection
    {
        public override string Id => "utilities.map-dams";
        public override int Version => 1;

        /// <summary>After the dams (158).</summary>
        public override int Order => 159;

        public override void Write(SaveWriter w) => MapDamSession.Write(w.Out);

        public override void Read(SaveReader r) => MapDamSession.Read(r.In);

        public override void ReadMissing(SaveReader r) => MapDamSession.ReadMissing();
    }
}
