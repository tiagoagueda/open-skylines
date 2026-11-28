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

        /// <summary>
        /// The works and their field when they exist already, else nulls (#572: the roads read the
        /// settlement under them without making either).
        /// </summary>
        public static (GroundwaterWorks works, GroundwaterField field) Existing =>
            s_Works != null && s_Field != null && s_Field == GroundwaterSession.Field ? (s_Works, s_Field) : (null, null);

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
            s_BuildingsByKey.Clear();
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
            Damage(em, Works.Events);
            Notify(now, Works.Events);
        }

        /// <summary>How much of its condition a building loses when settlement damages it to a class, thousandths (issue #572): slight 50, moderate 150, severe 350.</summary>
        public static int ConditionLossPermille(SettlementClass reached) => reached switch
        {
            SettlementClass.Slight => 50,
            SettlementClass.Moderate => 150,
            SettlementClass.Severe => 350,
            _ => 0,
        };

        /// <summary>What a basement flooding costs its building, thousandths of its condition.</summary>
        public const int FloodConditionLossPermille = 30;

        /// <summary>
        /// What damage does (issue #572): the city pays the repairs to its own
        /// works (the bill in <see cref="GroundwaterWorks.RepairCents"/>); a
        /// building damaged by settlement or a flooded basement loses condition
        /// (<see cref="BuildingCondition"/>), which its owner must renovate.
        /// </summary>
        static void Damage(EntityManager em, IReadOnlyList<WorksEvent> events)
        {
            long bill = Works.RepairCents;
            if (bill > 0)
            {
                OpenSkylines.Core.Economy.EconomySession.Current?.Budget?.Pay("repairs:ground", bill);
            }

            foreach (WorksEvent e in events)
            {
                int loss = e.Kind == WorksEventKind.WorksDamaged
                    ? ConditionLossPermille(e.Class) - ConditionLossPermille(e.Before)
                    : e.Kind == WorksEventKind.Flooded ? FloodConditionLossPermille : 0;
                if (loss <= 0 || !s_BuildingsByKey.TryGetValue(e.Key, out Entity building) || !em.Exists(building)
                    || !em.HasComponent<BuildingCondition>(building))
                {
                    continue;
                }

                BuildingCondition c = em.GetComponentData<BuildingCondition>(building);
                c.ConditionPermille = (short)math.max(0, c.ConditionPermille - loss);
                em.SetComponentData(building, c);
            }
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
            s_BuildingsByKey.Clear();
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
                    // Two buildings on one plot key: the lower entity index, as every machine sorts them alike.
                    if (!s_BuildingsByKey.TryGetValue(site.Key, out Entity had) || e.Index < had.Index) s_BuildingsByKey[site.Key] = e;
                }
            }

            // The city's own works (issue #572): a mall as its builder chose to keep it dry; a tunnel's pumps on the tunnel's own supply.
            var mitigations = new Dictionary<int, GroundMitigation>();
            foreach ((Entity e, UndergroundMall m) in UndergroundMallEditor.Malls(em))
            {
                mitigations[e.Index] = m.Mitigation;
            }

            Dictionary<int, GroundMitigation> chosen = UndergroundMitigation.ByIndex(em);
            HashSet<int> darkTunnels = TunnelPower.UnpoweredIndices();
            uint kinds = ClashCheck.Mask(UndergroundKind.CarPark) | ClashCheck.Mask(UndergroundKind.Tunnel)
                | ClashCheck.Mask(UndergroundKind.Station) | ClashCheck.Mask(UndergroundKind.Gallery);
            foreach (UndergroundVolume v in UndergroundIndex.Collect(em, null, kinds))
            {
                float x = (v.A.X + v.B.X) * 0.5f, z = (v.A.Z + v.B.Z) * 0.5f;
                bool powered = v.Kind != UndergroundKind.Tunnel || !darkTunnels.Contains(v.Owner.Index);
                WorksSite site = Site(v, GroundwaterWorks.KeyOf(v.Kind, x, z, v.Bottom), 0, powered);
                site.CityPays = true;
                if (v.Kind == UndergroundKind.Station && v.Owner.Detail == UndergroundMalls.OwnerDetail)
                {
                    if (mitigations.TryGetValue(v.Owner.Index, out GroundMitigation mitigation)) site.Mitigation = mitigation;
                }
                else if ((v.Kind == UndergroundKind.CarPark || v.Kind == UndergroundKind.Station)
                    && chosen.TryGetValue(v.Owner.Index, out GroundMitigation choice))
                {
                    // An underground car park or station, as its builder chose (issue #572).
                    site.Mitigation = choice;
                }

                sites.Add(site);
            }

            return sites;
        }

        /// <summary>The buildings by their key in the works, from the last <see cref="Collect"/>: who bears the damage an event reports.</summary>
        static readonly Dictionary<ulong, Entity> s_BuildingsByKey = new Dictionary<ulong, Entity>();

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
            int dewatering = 0, flooded = 0, dried = 0, settled = 0, damaged = 0;
            long repairs = 0;
            float3? dewateringAt = null, floodedAt = null, driedAt = null, settledAt = null, damagedAt = null;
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
                    case WorksEventKind.WorksDamaged: damaged++; damagedAt ??= at; repairs += e.RepairCents; break;
                    case WorksEventKind.FloodRepaired: repairs += e.RepairCents; damagedAt ??= at; break;
                }
            }

            // Every repair bill is told of, whatever the gap: it is money spent.
            if (damaged > 0 || repairs > 0)
            {
                string body = repairs > 0
                    ? Translations.T("Settlement or flooding damaged {0} buildings and works; repairing the city's own costs {1}. Owners of damaged buildings bear their own repairs.",
                        damaged, OpenSkylines.Core.Economy.MunicipalBudget.Money(repairs))
                    : Translations.T("Settlement damaged {0} buildings: their walls crack and they lose condition until their owners renovate.", damaged);
                NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Warning, Translations.T("Ground damage"), body, damagedAt);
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
