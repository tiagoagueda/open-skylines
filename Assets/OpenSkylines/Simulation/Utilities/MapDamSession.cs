using System;
using System.Collections.Generic;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Import;
using OpenSkylines.Core.Underground;
using Unity.Entities;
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
        public static void PlaceOnce(DamWorks works, long nowMs) => PlaceOnce(works, nowMs, default, false);

        /// <summary>As <see cref="PlaceOnce(DamWorks, long)"/>; with a world, each placed dam's working parts too (#582, <see cref="PlaceParts"/>).</summary>
        public static void PlaceOnce(DamWorks works, long nowMs, EntityManager em, bool hasWorld)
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
                OsmDams.ApplyPurposes(dam.Rules, site.Purposes);   // run for what it is mapped for (#582), saved with the dam's rules
                if (hasWorld) PlaceParts(em, dam, site);
                s_Info[dam.Id] = new MapDamInfo { OsmId = site.OsmId, Name = site.Name, Purposes = site.Purposes };
            }

            UnityEngine.Debug.Log($"OpenSkylines: {order.Count} of the map's {sites.Count} dams work as dams");
        }

        /// <summary>
        /// A real dam's working parts (issue #582, <see cref="MapDamReadout.PartSites"/>): a mapped powerhouse
        /// becomes a hydro power station at the foot of the wall, which the hydro model links to the dam and runs on
        /// its water (#396); a drinking water reservoir an intake tower in the lake, which draws through the dam's
        /// water account (#397). Placed as the map's own (no cost, whoever owns the layer); like any plant they work
        /// once lines or mains join them to the city. Where one cannot stand, it is logged and the readout says what
        /// the dam was mapped with.
        /// </summary>
        static void PlaceParts(EntityManager em, Dam dam, MapDamSite site)
        {
            // The station sized from the mapped output (plant:output:electricity), the 40 MW one when untagged.
            foreach ((string typeId, float x, float z, float yaw) in MapDamReadout.PartSites(dam, site.Purposes, site.PowerMW))
            {
                OpenSkylines.Core.Utilities.FacilityType type = OpenSkylines.Core.Utilities.UtilityCatalog.Facility(typeId);
                if (type == null) continue;
                Unity.Entities.Entity placed = UtilityEditor.PlaceFacility(em, type, new float3(x, 0f, z), yaw, editor: true, 0, out string reason, out _);
                if (placed == Unity.Entities.Entity.Null && typeId != MapDamReadout.PowerhouseType && type.Kind == OpenSkylines.Core.Networks.UtilityKind.Power)
                {
                    // A smaller type that cannot stand at the foot (a run-of-river plant needs the river): the dam's own station.
                    OpenSkylines.Core.Utilities.FacilityType station = OpenSkylines.Core.Utilities.UtilityCatalog.Facility(MapDamReadout.PowerhouseType);
                    if (station != null) placed = UtilityEditor.PlaceFacility(em, station, new float3(x, 0f, z), yaw, editor: true, 0, out reason, out _);
                }

                if (placed == Unity.Entities.Entity.Null)
                {
                    UnityEngine.Debug.Log($"OpenSkylines: dam {dam.Id}'s {typeId} could not be placed ({reason}); its readout keeps what it was mapped with");
                }
            }

            if ((site.Purposes & MapDamPurposes.Irrigation) != 0) PlaceIrrigation(dam);
        }

        /// <summary>
        /// A real irrigation dam's outlet (issue #582): an irrigation scheme fed from the dam (#398), its main canal
        /// down the valley below the wall (<see cref="MapDamReadout.IrrigationCanal"/>), serving the farm fields
        /// within its reach; the map's own, free to build (its upkeep as any scheme's). Saved with the schemes.
        /// </summary>
        static void PlaceIrrigation(Dam dam)
        {
            TerrainMap map = MapSession.Current;
            if (map == null) return;
            MapDefinition d = map.Definition;
            List<(float x, float z)> course = MapDamReadout.IrrigationCanal(dam, d.SamplesX, d.SamplesZ, d.Min.x, d.Min.y, d.CellSize, (i, j) => map.Sample(0, i, j));
            var canal = new float2[course.Count];
            for (int k = 0; k < canal.Length; k++) canal[k] = new float2(course[k].x, course[k].z);
            OpenSkylines.Core.Farming.IrrigationScheme planned = Zoning.IrrigationSession.Plan(OpenSkylines.Core.Farming.IrrigationSource.Reservoir, dam.Id, canal, 0f, out string reason);
            if (planned == null)
            {
                UnityEngine.Debug.Log($"OpenSkylines: dam {dam.Id}'s irrigation outlet could not be laid out ({reason}); its readout keeps what it was mapped with");
                return;
            }

            Zoning.IrrigationSession.Build(planned, GameCalendar.DayNumber(dam.DoneMs));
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
