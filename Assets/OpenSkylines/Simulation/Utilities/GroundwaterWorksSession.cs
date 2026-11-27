using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Underground;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Underground;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// Digging below the water table in the game in progress (issue #234):
    /// the <see cref="GroundwaterWorks"/> on the groundwater field's cells,
    /// fed with the city's basements and underground works each utility solve.
    /// The utility system pumps them before the groundwater moves and settles
    /// the ground after; the groundwater works save section stores it. A new
    /// groundwater field (another map, a load) starts it again.
    /// </summary>
    public static class GroundwaterWorksSession
    {
        /// <summary>Least time between two notices of the same kind, calendar milliseconds (a day; a week for dewatering).</summary>
        const long NoticeGapMs = 86_400_000L;

        static GroundwaterWorks s_Works;
        static GroundwaterField s_Field;
        static IGroundwaterGeology s_GeologyKey;
        static ISettlementGeology s_Settlement;
        static ISettlementGeology s_Override;
        static readonly Dictionary<WorksEventKind, long> s_LastNotice = new Dictionary<WorksEventKind, long>();

        /// <summary>The works over the groundwater field of the open map.</summary>
        public static GroundwaterWorks Works
        {
            get
            {
                GroundwaterField field = GroundwaterSession.Field;
                if (s_Works == null || s_Field != field)
                {
                    s_Works = new GroundwaterWorks(field);
                    s_Field = field;
                }

                return s_Works;
            }
        }

        /// <summary>What the ground says about settlement and inflow: an override (tests), the map's geology, or the stand-in.</summary>
        public static ISettlementGeology Geology
        {
            get
            {
                if (s_Override != null)
                {
                    return s_Override;
                }

                IGroundwaterGeology g = GroundwaterSession.Geology;
                if (s_Settlement == null || g != s_GeologyKey)
                {
                    s_GeologyKey = g;
                    s_Settlement = g is GeologyGroundwater gg ? new GeologySettlement(gg.Model) : new StandInSettlement();
                    s_Works?.GeologyChanged();
                }

                return s_Settlement;
            }
        }

        /// <summary>Uses this ground instead of the map's (tests); null goes back to the map's.</summary>
        public static void Override(ISettlementGeology geology)
        {
            s_Override = geology;
            s_Works?.GeologyChanged();
        }

        /// <summary>Nothing sunk, nothing tracked (a new game, a save from before this existed, tests).</summary>
        public static void Reset()
        {
            s_Works = null;
            s_Field = null;
            s_Settlement = null;
            s_GeologyKey = null;
            s_LastNotice.Clear();
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Override = null;
            Reset();
        }

        /// <summary>A building's key in the works: its plot key, kept apart from the keys of other works.</summary>
        public static ulong KeyOf(in Building b) => b.PlotKey & ~(1UL << 63);

        /// <summary>
        /// Pumps the city's works for <paramref name="elapsedMs"/>: what they
        /// draw from the ground is added to <paramref name="pumping"/> before the
        /// groundwater steps. Buildings in <paramref name="unpowered"/>, and
        /// those being demolished, have their pumps stopped.
        /// </summary>
        public static void Pump(EntityManager em, long now, long elapsedMs, HashSet<Entity> unpowered, List<GroundwaterFlux> pumping)
        {
            List<WorksSite> sites = Collect(em, now, unpowered);
            Works.Pump(elapsedMs / 1000, GroundwaterSession.Field, Geology, sites, pumping);
            Notify(now, Works.Events);
        }

        /// <summary>Settles the ground after the groundwater has stepped, and tells the player where it is damaging things.</summary>
        public static void Settle(long now, long elapsedMs)
        {
            Works.Settle(elapsedMs / 1000, GroundwaterSession.Field, Geology);
            Notify(now, Works.Events, WorksEventKind.SettlementDamage);
        }

        /// <summary>Every basement and underground work below which the ground may be wet, in a fixed order.</summary>
        public static List<WorksSite> Collect(EntityManager em, long now, HashSet<Entity> unpowered)
        {
            var sites = new List<WorksSite>();
            using (EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Building>()))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    Building b = em.GetComponentData<Building>(e);
                    long left = 0;
                    if (em.HasComponent<UnderConstruction>(e))
                    {
                        left = math.max(1L, (em.GetComponentData<UnderConstruction>(e).EndMs - now) / 1000);
                    }

                    bool powered = (unpowered == null || !unpowered.Contains(e)) && !em.HasComponent<UnderDemolition>(e);
                    WorksSite site = Site(UndergroundIndex.Foundation(e.Index, b), KeyOf(b), left, powered);
                    sites.Add(site);
                }
            }

            uint kinds = ClashCheck.Mask(UndergroundKind.CarPark) | ClashCheck.Mask(UndergroundKind.Tunnel)
                | ClashCheck.Mask(UndergroundKind.Station) | ClashCheck.Mask(UndergroundKind.Gallery);
            foreach (UndergroundVolume v in UndergroundIndex.Collect(em, null, kinds))
            {
                float x = (v.A.X + v.B.X) * 0.5f, z = (v.A.Z + v.B.Z) * 0.5f;
                sites.Add(Site(v, GroundwaterWorks.KeyOf(v.Kind, x, z, v.Bottom), 0, true));
            }

            return sites;
        }

        static WorksSite Site(in UndergroundVolume v, ulong key, long buildSecondsLeft, bool powered)
        {
            float length = math.max(1f, v.Length), width = math.max(1f, v.HalfWidth * 2f);
            return new WorksSite
            {
                Key = key,
                Kind = v.Kind,
                X = (v.A.X + v.B.X) * 0.5f,
                Z = (v.A.Z + v.B.Z) * 0.5f,
                BottomY = v.Bottom,
                AreaM2 = length * width,
                PerimeterM = 2f * (length + width),
                BuildSecondsLeft = buildSecondsLeft,
                Powered = powered,
            };
        }

        static void Notify(long now, IReadOnlyList<WorksEvent> events, WorksEventKind? only = null)
        {
            int dewatering = 0, flooded = 0, dried = 0, settled = 0;
            float3? dewateringAt = null, floodedAt = null, driedAt = null, settledAt = null;
            foreach (WorksEvent e in events)
            {
                if (only.HasValue && e.Kind != only.Value) continue;
                var at = new float3(e.X, MapHeight(e.X, e.Z), e.Z);
                switch (e.Kind)
                {
                    case WorksEventKind.DewateringStarted: dewatering++; dewateringAt ??= at; break;
                    case WorksEventKind.Flooded: flooded++; floodedAt ??= at; break;
                    case WorksEventKind.Dried: dried++; driedAt ??= at; break;
                    case WorksEventKind.SettlementDamage: settled++; settledAt ??= at; break;
                }
            }

            if (flooded > 0 && Due(WorksEventKind.Flooded, now, NoticeGapMs))
            {
                NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Warning, Translations.T("Basements flooding"),
                    Translations.T("Groundwater is seeping into {0} basements or underground works: their pumps have stopped or the water table has risen above them.", flooded), floodedAt);
            }

            if (dried > 0 && Due(WorksEventKind.Dried, now, NoticeGapMs))
            {
                NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Info, Translations.T("Basements pumped dry"),
                    Translations.T("{0} flooded basements or underground works are dry again.", dried), driedAt);
            }

            if (settled > 0 && Due(WorksEventKind.SettlementDamage, now, NoticeGapMs))
            {
                NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Warning, Translations.T("Ground sinking"),
                    Translations.T("The lowered water table is drying out soft ground: it is sinking and cracking buildings and streets in {0} places. See the groundwater map.", settled), settledAt);
            }

            if (dewatering > 0 && Due(WorksEventKind.DewateringStarted, now, 7 * NoticeGapMs))
            {
                NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Info, Translations.T("Digging below the water table"),
                    Translations.T("{0} new digs are pumped dry while they are built, lowering the water table around them.", dewatering), dewateringAt);
            }
        }

        static bool Due(WorksEventKind kind, long now, long gap)
        {
            if (s_LastNotice.TryGetValue(kind, out long last) && now - last < gap && now >= last)
            {
                return false;
            }

            s_LastNotice[kind] = now;
            return true;
        }

        static float MapHeight(float x, float z) =>
            OpenSkylines.Core.Terrain.MapSession.HasMap ? OpenSkylines.Core.Terrain.MapSession.GroundHeight(x, z) : 0f;
    }
}
