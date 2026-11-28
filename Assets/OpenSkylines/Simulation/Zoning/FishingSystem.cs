using OpenSkylines.Core;
using OpenSkylines.Core.Fishing;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Simulation.Economy;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Zoning
{
    /// <summary>The fishing grounds of the map open now (issue #218; <see cref="FishingGrounds"/>). Main thread.</summary>
    public static class FishingSession
    {
        static FishingGrounds s_Grounds;
        static TerrainMap s_Map;

        /// <summary>
        /// Where fishing boats can moor at the ports and piers (issue #213),
        /// set by whoever owns them; null: fleets land at the shore by their
        /// premises where the water is deep enough. Not saved: derived.
        /// </summary>
        public static IFishingHarbours Harbours { get; set; }

        /// <summary>The grounds of the map open now, made empty (not yet laid out) for a new map; null with no map.</summary>
        public static FishingGrounds Current
        {
            get
            {
                if (!MapSession.HasMap) return null;
                TerrainMap map = MapSession.Current;
                MapDefinition d = map.Definition;
                if (s_Grounds == null || s_Map != map || !s_Grounds.Covers(d.Min.x, d.Min.y, d.Width, d.Length))
                {
                    s_Grounds = new FishingGrounds(d.Min.x, d.Min.y, d.Width, d.Length);
                    s_Map = map;
                }

                return s_Grounds;
            }
        }

        /// <summary>The grounds read from a save, for the map open now (null: lay them out afresh).</summary>
        public static void Set(FishingGrounds grounds)
        {
            s_Grounds = grounds;
            s_Map = MapSession.HasMap ? MapSession.Current : null;
        }

        public static void Reset() => Set(null);

        /// <summary>The water at a point of a map as the grounds read it: depth, whether it is the sea, whether in a nature reserve.</summary>
        public static WaterSample WaterAt(TerrainMap map, float x, float z)
        {
            var p = new float2(x, z);
            float depth = map.WaterDepthAt(p);
            if (!(depth > 0f)) return default;
            bool sea = map.Definition.IsTidal(map.WaterSurfaceAt(p));
            bool reserve = (ProtectedAreas.At(map, p) & ProtectedKind.Nature) != 0 || map.LandUsePlan.At(p) == (byte)LandUse.Protected;
            return new WaterSample(depth, sea, reserve);
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Grounds = null;
            s_Map = null;
            Harbours = null;
        }
    }

    /// <summary>
    /// Fish stocks and fishing (issue #218; docs/design/FISHING.md). The
    /// grounds follow the map's water (a reservoir filling, a basin dug, a
    /// marine reserve drawn), at the latest on the next growth day; every 7
    /// days the stocks grow back. Fishing fleets catch from the grounds within
    /// a day's steaming of where they land the catch, through the economy's
    /// natural resources (<see cref="FishingResources"/>, hooked up by
    /// <c>FirmSitesHookupSystem</c>). Saved by <see cref="FishingSaveSection"/>.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(SimTickBeginGroup))]
    [UpdateBefore(typeof(EconomySystem))]
    public partial class FishingSystem : SystemBase
    {
        /// <summary>Lets tests stop it.</summary>
        public static bool Enabled = true;

        FishingGrounds m_Synced;
        uint m_Water, m_Ground, m_Protected, m_Plan;

        protected override void OnCreate() => RequireForUpdate<SimClock>();

        protected override void OnUpdate()
        {
            if (!Enabled || !MapSession.HasMap) return;
            long today = SystemAPI.GetSingleton<SimClock>().DayNumber;
            FishingGrounds grounds = FishingSession.Current;
            TerrainMap map = MapSession.Current;
            bool waterChanged = grounds != m_Synced || map.WaterRevision != m_Water || map.DeltaRevision != m_Ground ||
                                map.ProtectedCells.Revision != m_Protected || map.LandUsePlan.Revision != m_Plan;

            // Laying the grounds out samples the whole map, so after the first time it waits for a growth day;
            // a loaded game (which syncs on its first tick) then grows exactly as the saved one would.
            if (!grounds.Seeded || grounds != m_Synced || (waterChanged && grounds.GrowthDue(today)))
            {
                grounds.Sync((x, z) => FishingSession.WaterAt(map, x, z));
                m_Synced = grounds;
                m_Water = map.WaterRevision;
                m_Ground = map.DeltaRevision;
                m_Protected = map.ProtectedCells.Revision;
                m_Plan = map.LandUsePlan.Revision;
            }

            grounds.StepDay(today);
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Enabled = true;
    }

    /// <summary>
    /// The fishing grounds (issue #218, <see cref="FishingGrounds.Write"/>):
    /// the grid's extent, the last day stocks grew, whether they were laid
    /// out, the fish landed all game, then every ground by index with its
    /// kind, reserve, water share, depth, capacity and stock. A save without
    /// it (from before #218) lays the grounds out afresh on the first tick.
    /// </summary>
    [SaveSection]
    public sealed class FishingSaveSection : SaveSection
    {
        public override string Id => "fishing.grounds";
        public override int Version => 1;

        /// <summary>After the map's plan, the farm fields and the forests.</summary>
        public override int Order => 418;

        public override void Write(SaveWriter w)
        {
            FishingGrounds grounds = FishingSession.Current;
            w.Out.Write(grounds != null);
            grounds?.Write(w.Out);
        }

        public override void Read(SaveReader r) => FishingSession.Set(r.In.ReadBoolean() ? FishingGrounds.Read(r.In) : null);

        public override void ReadMissing(SaveReader r) => FishingSession.Reset();
    }
}
