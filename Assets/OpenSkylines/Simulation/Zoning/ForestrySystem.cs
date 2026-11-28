using System;
using OpenSkylines.Core;
using OpenSkylines.Core.Forestry;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Simulation.Economy;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Zoning
{
    /// <summary>The forest stands of the map open now (issue #311; <see cref="ForestStands"/>). Main thread.</summary>
    public static class ForestrySession
    {
        static ForestStands s_Stands;
        static TerrainMap s_Map;

        /// <summary>The stands of the map open now, made empty (not yet laid out) for a new map; null with no map.</summary>
        public static ForestStands Current
        {
            get
            {
                if (!MapSession.HasMap) return null;
                TerrainMap map = MapSession.Current;
                NumberLayer extent = GreenCover.TreeCover(map.NumberLayers);
                if (s_Stands == null || s_Map != map || !s_Stands.Covers(extent.OriginX, extent.OriginZ, extent.Width, extent.Length))
                {
                    s_Stands = new ForestStands(extent.OriginX, extent.OriginZ, extent.Width, extent.Length);
                    s_Map = map;
                }

                return s_Stands;
            }
        }

        /// <summary>The stands read from a save, for the map open now (null: lay them out afresh).</summary>
        public static void Set(ForestStands stands)
        {
            s_Stands = stands;
            s_Map = MapSession.HasMap ? MapSession.Current : null;
        }

        public static void Reset() => Set(null);

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Stands = null;
            s_Map = null;
        }
    }

    /// <summary>
    /// Vegetation growth and forestry (issue #311; docs/design/FORESTRY.md).
    /// Each day: the stands follow the land-use plan when it changed (woods on
    /// natural land, reserves on protected land; land newly left to nature
    /// regrows from bare ground), and every 30 days the trees grow by the soil
    /// under them. Forestry firms fell the mature stands within reach of their
    /// yard and replant them, through the economy's natural resources
    /// (<see cref="ForestResources"/>, hooked up by <c>FirmSitesHookupSystem</c>);
    /// the tree cover layer follows the stands (<c>GreenCoverSession</c>).
    /// Saved by <see cref="ForestrySaveSection"/>.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(SimTickBeginGroup))]
    [UpdateBefore(typeof(EconomySystem))]
    public partial class ForestrySystem : SystemBase
    {
        /// <summary>Lets tests stop it.</summary>
        public static bool Enabled = true;

        uint m_PlanRevision;
        ForestStands m_Synced;

        protected override void OnCreate() => RequireForUpdate<SimClock>();

        protected override void OnUpdate()
        {
            if (!Enabled || !MapSession.HasMap) return;
            long today = SystemAPI.GetSingleton<SimClock>().DayNumber;
            ForestStands stands = ForestrySession.Current;
            TerrainMap map = MapSession.Current;
            CategoryLayer plan = map.LandUsePlan;
            bool planChanged = stands != m_Synced || plan.Revision != m_PlanRevision;

            // On a growth day the layout first catches up with the plan and the soil, then the trees grow:
            // a loaded game (which syncs on its first tick) then grows exactly as the saved one would.
            bool due = stands.GrowthDue(today);
            if (due || planChanged || !stands.Seeded)
            {
                Climate climate = SkySession.Climate;
                NumberLayer soil = SoilFertilitySession.Layer(map);
                float half = ForestStands.CellMetres * 0.5f;
                Func<float, float, float> fertility = null;
                if (soil != null) fertility = (x, z) => soil.Mean(new LayerArea(x - half, z - half, x + half, z + half));
                stands.Sync((x, z) => plan.At(new float2(x, z)), fertility, climate);
                m_Synced = stands;
                m_PlanRevision = plan.Revision;
            }

            stands.StepDay(today);
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Enabled = true;
    }

    /// <summary>
    /// The forest stands (issue #311, <see cref="ForestStands.Write"/>): the
    /// grid's extent, the last day the trees grew, whether they were laid out,
    /// what was felled all game, then every stand by index with its use, kind,
    /// age, standing timber and site factor. A save without it (from before
    /// #311) lays the woods out afresh, uneven-aged, on the first day.
    /// </summary>
    [SaveSection]
    public sealed class ForestrySaveSection : SaveSection
    {
        public override string Id => "forestry.stands";
        public override int Version => 1;

        /// <summary>After the map's plan and the farm fields.</summary>
        public override int Order => 417;

        public override void Write(SaveWriter w)
        {
            ForestStands stands = ForestrySession.Current;
            w.Out.Write(stands != null);
            stands?.Write(w.Out);
        }

        public override void Read(SaveReader r) => ForestrySession.Set(r.In.ReadBoolean() ? ForestStands.Read(r.In) : null);

        public override void ReadMissing(SaveReader r) => ForestrySession.Reset();
    }
}
