using OpenSkylines.Core;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Terrain;
using Unity.Entities;

namespace OpenSkylines.Simulation.Economy
{
    /// <summary>
    /// The game's resource surveys (issue #133, <see cref="ResourceSurveys"/>):
    /// the ones under way, for the map open now. A new map starts with none;
    /// <c>geology.surveys</c> saves and reads them.
    /// </summary>
    public static class ResourceSurveySession
    {
        static ResourceSurveys s_Surveys;
        static TerrainMap s_Map;

        /// <summary>The surveys of the map open now (made empty for a new map).</summary>
        public static ResourceSurveys Current
        {
            get
            {
                TerrainMap map = MapSession.Current;
                if (s_Surveys == null || s_Map != map)
                {
                    s_Surveys = new ResourceSurveys();
                    s_Map = map;
                }

                return s_Surveys;
            }
        }

        /// <summary>The surveys read from a save, for the map open now.</summary>
        public static void Set(ResourceSurveys surveys)
        {
            s_Surveys = surveys ?? new ResourceSurveys();
            s_Map = MapSession.Current;
        }

        public static void Reset() => Set(null);

        /// <summary>The map's deposits, or null with no map or geology.</summary>
        public static ResourceDeposits Deposits =>
            MapSession.HasMap && MapGeology.Current != null ? ResourceDeposits.Of(MapGeology.Current, MapSession.Current.NumberLayers) : null;

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Surveys = null;
            s_Map = null;
        }
    }

    /// <summary>
    /// Moves the resource surveys on once a calendar day: each records the
    /// cells it has got through by then (<see cref="ResourceSurveys.Step"/>).
    /// Keeps no state of its own.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    public partial class ResourceSurveySystem : SystemBase
    {
        /// <summary>Lets tests stop it.</summary>
        public static bool Enabled = true;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!Enabled || !clock.StartedNewDay || !MapSession.HasMap) return;
            ResourceSurveys surveys = ResourceSurveySession.Current;
            if (surveys.Jobs.Count == 0) return;
            ResourceDeposits deposits = ResourceSurveySession.Deposits;
            if (deposits == null) return;
            CompleteDependency();
            surveys.Step(deposits, clock.DayNumber);
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Enabled = true;
    }
}
