using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Services;
using OpenSkylines.Simulation.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Disasters
{
    /// <summary>
    /// How a damaged thing shows (issue #360): on a building, service
    /// building, road segment or utility line while it has a damage record
    /// (<see cref="DisasterDamage"/>). Kept in step at each blow and each day;
    /// not saved (worked out again from the records on loading).
    /// </summary>
    public struct DamageMark : IComponentData
    {
        public DamageState State;

        /// <summary>Every hazard that damaged it since it was last whole.</summary>
        public DisasterHazard Cause;

        /// <summary>Damage left to repair, 0 to 100.</summary>
        public byte SeverityPercent;

        /// <summary>How far its repair has come, 0 to 100.</summary>
        public byte RepairedPercent;
    }

    /// <summary>
    /// The shared damage model on the city's entities (issue #360;
    /// docs/design/DISASTERS.md, "Damage, rebuilding and recovery funds").
    /// Disasters hit things with <see cref="Hit"/>, <see cref="At"/> or
    /// <see cref="Where"/>; the records are the game's <see cref="City"/>
    /// (<see cref="CityDamage"/>, pure). What damage does: a building's
    /// condition falls and, out of use, it is emptied as an abandoned one is;
    /// a service building closes; a road segment is closed for repair works
    /// (half at a time while it is only damaged); a utility line out of use
    /// is cut (<see cref="IsCut"/>, read by the network solve).
    /// <see cref="DamageSystem"/> moves the repairs on once a game day and
    /// makes whole what they finish. Main thread only.
    /// </summary>
    public static class DisasterDamage
    {
        /// <summary>Budget lines the city's repairs are paid on.</summary>
        public const string BuildingsLine = "damage:buildings", RoadsLine = "damage:roads", NetworksLine = "damage:networks";

        /// <summary>The budget income line of the state's refunds is this plus the rule's id.</summary>
        public const string RefundLinePrefix = "recovery:";

        /// <summary>A viaduct's or bridge's metre costs this many times a road's on the ground.</summary>
        public const int StructureFactor = 5;

        static readonly CityDamage s_City = new CityDamage();
        static readonly HashSet<Entity> s_Cut = new HashSet<Entity>();
        static TerrainMap s_Map;

        /// <summary>The open game's damage records. Reset with a new map.</summary>
        public static CityDamage City
        {
            get
            {
                CheckMap();
                return s_City;
            }
        }

        /// <summary>Whether a utility line is cut by damage: the network solve leaves it out.</summary>
        public static bool IsCut(Entity line) => s_Cut.Count > 0 && s_Cut.Contains(line);

        /// <summary>No damage anywhere (a new game, a save without the section, tests).</summary>
        public static void Reset()
        {
            s_City.Clear();
            s_Cut.Clear();
            s_Map = MapSession.HasMap ? MapSession.Current : null;
        }

        static void CheckMap()
        {
            TerrainMap map = MapSession.HasMap ? MapSession.Current : null;
            if (map != s_Map) Reset();
        }

        // ------------------------------------------------------------------ hitting things

        /// <summary>
        /// Damages one thing by its entity: a building, a service building, a
        /// road segment or a utility line (anything else is passed over).
        /// <paramref name="severityPermille"/> is the share of it the blow
        /// ruins; with <paramref name="raise"/> the damage left is raised to it
        /// instead of combined with it. Applies what the damage does at once.
        /// </summary>
        public static DamageOutcome Hit(EntityManager em, Entity entity, int severityPermille, DisasterHazard cause, int disasterId = 0, bool raise = false)
        {
            if (!TryDescribe(em, entity, out DamageHit hit)) return default;
            hit.SeverityPermille = severityPermille;
            hit.Cause = cause;
            hit.DisasterId = disasterId;
            return Apply(em, entity, hit, raise);
        }

        /// <summary>
        /// Damages everything of <paramref name="targets"/> within
        /// <paramref name="radiusM"/> of (x, z): <paramref name="intensityPermille"/>
        /// at the centre falling smoothly to nothing at the radius, times each
        /// thing's vulnerability to the cause (<see cref="DamageRules.VulnerabilityPermille"/>).
        /// </summary>
        public static DamageSummary At(EntityManager em, float x, float z, float radiusM, int intensityPermille, DisasterHazard cause,
            int disasterId = 0, DamageTargets targets = DamageTargets.All)
        {
            if (!(radiusM > 0f) || intensityPermille <= 0) return default;
            float r2 = radiusM * radiusM;
            return Where(em, (px, pz) =>
            {
                float dx = px - x, dz = pz - z, d2 = dx * dx + dz * dz;
                if (d2 >= r2) return 0;
                float fall = 1f - math.sqrt(d2) / radiusM;
                return (int)math.round(intensityPermille * fall * fall * (3f - 2f * fall));
            }, cause, disasterId, targets, x - radiusM, z - radiusM, x + radiusM, z + radiusM);
        }

        /// <summary>
        /// Damages everything of <paramref name="targets"/> by the intensity
        /// (0 to 1000) <paramref name="intensityAt"/> gives at its point (a
        /// building's centre, a segment's or line's middle), times its
        /// vulnerability to the cause. Things in persistent-id order, so the
        /// same blow does the same everywhere. A bounding box, when given,
        /// skips what lies outside it without asking.
        /// </summary>
        public static DamageSummary Where(EntityManager em, Func<float, float, int> intensityAt, DisasterHazard cause, int disasterId = 0,
            DamageTargets targets = DamageTargets.All, float minX = float.NegativeInfinity, float minZ = float.NegativeInfinity,
            float maxX = float.PositiveInfinity, float maxZ = float.PositiveInfinity)
        {
            var summary = new DamageSummary();
            if (intensityAt == null) return summary;
            foreach ((ulong _, Entity e, DamageHit described) in Things(em, targets))
            {
                DamageHit hit = described;
                if (hit.X < minX || hit.X > maxX || hit.Z < minZ || hit.Z > maxZ) continue;
                int intensity = intensityAt(hit.X, hit.Z);
                if (intensity <= 0) continue;
                hit.SeverityPermille = (int)Math.Min(1000L, (long)intensity * DamageRules.VulnerabilityPermille(hit.Target, cause) / 1000);
                if (hit.SeverityPermille <= 0) continue;
                hit.Cause = cause;
                hit.DisasterId = disasterId;
                summary.Add(Apply(em, e, hit, false));
            }

            return summary;
        }

        /// <summary>The damage state of a thing (Intact when it has no record).</summary>
        public static DamageState StateOf(EntityManager em, Entity entity) => RecordOf(em, entity)?.State ?? DamageState.Intact;

        /// <summary>A thing's damage record, or null when it is whole.</summary>
        public static DamageRecord RecordOf(EntityManager em, Entity entity)
        {
            if (!TryTarget(em, entity, out DamageTarget target)) return null;
            ulong id = PersistentIds.Of(em, entity);
            return id == 0 ? null : City.Record(target, id);
        }

        /// <summary>What kind of damageable thing an entity is.</summary>
        public static bool TryTarget(EntityManager em, Entity e, out DamageTarget target)
        {
            target = default;
            if (e == Entity.Null || !em.Exists(e)) return false;
            if (em.HasComponent<Building>(e)) target = DamageTarget.Building;
            else if (em.HasComponent<ServiceBuilding>(e)) target = DamageTarget.Service;
            else if (em.HasComponent<RoadSegment>(e)) target = DamageTarget.Road;
            else if (em.HasComponent<UtilityLine>(e)) target = DamageTarget.Line;
            else return false;
            return true;
        }

        /// <summary>
        /// A building is going, however it goes (demolished by the player, an
        /// area bulldoze, an expropriation or a dam's clearing, redeveloped,
        /// cleared as a ruin, dug out by a meteor): call it before the entity
        /// is destroyed or starts coming down. Its damage record is settled
        /// as <see cref="CityDamage.Forget"/> does: the repair stops, the
        /// instalments already paid stay paid (and count for the state's
        /// refunds), what was left is no longer owed.
        /// </summary>
        public static void BuildingGoing(EntityManager em, Entity e)
        {
            if (em.HasComponent<PersistentId>(e)) City.Forget(DamageTarget.Building, em.GetComponentData<PersistentId>(e).Value);
            if (em.HasComponent<DamageMark>(e)) em.RemoveComponent<DamageMark>(e);
        }

        /// <summary>Whether this is a building coming down, which damage and repairs leave alone.</summary>
        static bool ComingDown(EntityManager em, Entity e) => em.HasComponent<Building>(e) && em.HasComponent<UnderDemolition>(e);

        /// <summary>Settles the records of buildings already coming down (a save made before <see cref="BuildingGoing"/> dropped them), before a day's repairs are paid.</summary>
        internal static void SettleComingDown(EntityManager em, Dictionary<DamageKey, Entity> byKey)
        {
            List<(DamageKey key, Entity e)> going = null;
            foreach (DamageRecord r in City.Records)
            {
                if (byKey.TryGetValue(r.Key, out Entity e) && ComingDown(em, e)) (going ??= new List<(DamageKey, Entity)>()).Add((r.Key, e));
            }

            if (going == null) return;
            foreach ((DamageKey _, Entity e) in going) BuildingGoing(em, e);
        }

        /// <summary>A thing as the damage model sees it: where, how big, what it is worth, who pays. False for anything else, or a building not finished.</summary>
        static bool TryDescribe(EntityManager em, Entity e, out DamageHit hit)
        {
            hit = default;
            if (!TryTarget(em, e, out DamageTarget target)) return false;
            if (em.HasComponent<UnderConstruction>(e) || em.HasComponent<UnderDemolition>(e)) return false;
            hit.Target = target;
            switch (target)
            {
                case DamageTarget.Building:
                {
                    Building b = em.GetComponentData<Building>(e);
                    hit.X = b.Footprint.Centre.x;
                    hit.Z = b.Footprint.Centre.y;
                    hit.Size = math.max(b.FloorArea, b.Footprint.Area);
                    hit.CityPays = em.HasComponent<BuildingOwner>(e) && em.GetComponentData<BuildingOwner>(e).Kind == OwnerKind.Municipality;
                    break;
                }
                case DamageTarget.Service:
                {
                    ServiceBuilding s = em.GetComponentData<ServiceBuilding>(e);
                    hit.X = s.Position.x;
                    hit.Z = s.Position.y;
                    hit.Size = 1000f;
                    ServiceType type = ServiceRegistry.Current?.Find(s.TypeKey);
                    hit.ValueCents = type != null ? Math.Max(0, type.BuildCostCents) : 0;
                    hit.CityPays = true;
                    break;
                }
                case DamageTarget.Road:
                {
                    RoadSegment s = em.GetComponentData<RoadSegment>(e);
                    float3 mid = s.Curve.Position(0.5f);
                    hit.X = mid.x;
                    hit.Z = mid.z;
                    hit.Size = math.max(1f, s.Length);
                    long value = DamageRules.ValueCents(DamageTarget.Road, hit.Size);
                    hit.ValueCents = s.Vertical.Elevates() ? value * StructureFactor : value;
                    hit.CityPays = true;
                    break;
                }
                default:
                {
                    UtilityLine l = em.GetComponentData<UtilityLine>(e);
                    float3 a = em.Exists(l.A) && em.HasComponent<UtilityPoint>(l.A) ? em.GetComponentData<UtilityPoint>(l.A).Position : float3.zero;
                    float3 c = em.Exists(l.B) && em.HasComponent<UtilityPoint>(l.B) ? em.GetComponentData<UtilityPoint>(l.B).Position : a;
                    hit.X = (a.x + c.x) * 0.5f;
                    hit.Z = (a.z + c.z) * 0.5f;
                    hit.Size = math.max(1f, l.Length);
                    hit.CityPays = true;
                    break;
                }
            }

            return true;
        }

        /// <summary>Every damageable thing of the targets, described, in (kind, persistent id) order.</summary>
        static List<(ulong id, Entity e, DamageHit hit)> Things(EntityManager em, DamageTargets targets)
        {
            var all = new List<(ulong id, Entity e, DamageHit hit)>();
            if (DamageRules.Reaches(targets, DamageTarget.Building)) Collect(em, ComponentType.ReadOnly<Building>(), all);
            if (DamageRules.Reaches(targets, DamageTarget.Service)) Collect(em, ComponentType.ReadOnly<ServiceBuilding>(), all);
            if (DamageRules.Reaches(targets, DamageTarget.Road)) Collect(em, ComponentType.ReadOnly<RoadSegment>(), all);
            if (DamageRules.Reaches(targets, DamageTarget.Line)) Collect(em, ComponentType.ReadOnly<UtilityLine>(), all);
            all.Sort((a, b) => a.hit.Target != b.hit.Target ? a.hit.Target.CompareTo(b.hit.Target) : a.id.CompareTo(b.id));
            return all;
        }

        static void Collect(EntityManager em, ComponentType type, List<(ulong id, Entity e, DamageHit hit)> into)
        {
            using EntityQuery query = em.CreateEntityQuery(type, ComponentType.ReadOnly<PersistentId>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                if (TryDescribe(em, entities[i], out DamageHit hit)) into.Add((ids[i].Value, entities[i], hit));
            }
        }

        static DamageOutcome Apply(EntityManager em, Entity e, DamageHit hit, bool raise)
        {
            hit.Id = PersistentIds.Assign(em, e);
            long day = Today(em);
            int conditionBefore = hit.Target == DamageTarget.Building ? ConditionOf(em, e) : -1;
            CityDamage city = City;
            DamageOutcome o = raise ? city.RaiseTo(hit, day) : city.Damage(hit, day);
            if (!o.Worse) return o;
            DamageRecord r = o.Record;
            if (r.Before < 0 && conditionBefore >= 0) r.Before = conditionBefore;
            Effects(em, e, r, day);
            Mark(em, e, r);
            if (o.NowUnusable && r.Target == DamageTarget.Building) BuildingPlacement.Bump(em);
            return o;
        }

        // ------------------------------------------------------------------ what damage does

        /// <summary>Applies a record's damage to its entity: condition, emptying, closing, road works, a cut line.</summary>
        internal static void Effects(EntityManager em, Entity e, DamageRecord r, long day)
        {
            if (ComingDown(em, e)) return;
            bool outOfUse = r.State >= DamageState.Unusable;
            switch (r.Target)
            {
                case DamageTarget.Building:
                {
                    BuildingCondition c = em.HasComponent<BuildingCondition>(e)
                        ? em.GetComponentData<BuildingCondition>(e)
                        : new BuildingCondition { ConditionPermille = (short)Math.Max(0, r.Before) };
                    int before = r.Before >= 0 ? r.Before : c.ConditionPermille;
                    c.ConditionPermille = (short)Math.Min(c.ConditionPermille, DamageRules.ConditionAfter(before, r.SeverityPermille));
                    if (outOfUse && !r.Closed && !c.Abandoned)
                    {
                        c.Abandoned = true;
                        r.Closed = true;
                        if (em.HasComponent<FirmSiteSlot>(e)) em.RemoveComponent<FirmSiteSlot>(e);
                    }

                    if (em.HasComponent<BuildingCondition>(e)) em.SetComponentData(e, c);
                    else em.AddComponentData(e, c);
                    // What the building's condition is left at: if it rises above this the owner rebuilt it meanwhile.
                    if (r.Before < 0) r.Before = before;
                    break;
                }
                case DamageTarget.Service:
                {
                    ServiceBuilding s = em.GetComponentData<ServiceBuilding>(e);
                    if (outOfUse && !r.Closed && s.Open)
                    {
                        ServiceBuildings.SetOpen(em, s.Id, false);
                        r.Closed = true;
                    }

                    break;
                }
                case DamageTarget.Road:
                    StartRoadWorks(em, e, r, day);
                    break;
                case DamageTarget.Line:
                    if (outOfUse)
                    {
                        s_Cut.Add(e);
                        r.Closed = true;
                    }

                    break;
            }
        }

        /// <summary>Closes a damaged segment for the repair: all of it once out of use, else half at a time; works last the assessment and the repair.</summary>
        static void StartRoadWorks(EntityManager em, Entity e, DamageRecord r, long day)
        {
            int days = (int)Math.Max(1, r.StartDay - day + r.WorkDaysLeft);
            bool phased = r.State < DamageState.Unusable;
            if (RoadWorksSystem.Start(em, e, RoadWorksKind.DamageRepair, days, phased, TerraformContext.Game))
            {
                r.Closed = true;
                RoadNetworkEditor.Touch(em, em.GetComponentData<RoadSegment>(e).Start);
            }
        }

        /// <summary>A repaired thing made whole again.</summary>
        internal static void Restore(EntityManager em, Entity e, DamageRecord r, int year)
        {
            if (ComingDown(em, e)) return;
            switch (r.Target)
            {
                case DamageTarget.Building:
                {
                    if (!em.HasComponent<BuildingCondition>(e)) break;
                    BuildingCondition c = em.GetComponentData<BuildingCondition>(e);
                    bool rebuilt = r.PeakPermille >= DamageRules.DestroyedFrom;
                    c.ConditionPermille = (short)Math.Max(c.ConditionPermille, rebuilt ? BuildingAgeing.Full : Math.Max(0, r.Before));
                    if (rebuilt) c.RenovatedYear = (short)math.clamp(year, 1, short.MaxValue);
                    if (r.Closed && c.Abandoned)
                    {
                        c.Abandoned = false;
                        Building b = em.GetComponentData<Building>(e);
                        if (!em.HasComponent<FirmSiteSlot>(e) && b.Zone != 0 && b.FloorArea - b.HousingArea >= BuildingPlacement.MinFirmFloorArea)
                        {
                            em.AddComponentData(e, new FirmSiteSlot { Id = BuildingPlacement.Bump(em, true), FirmId = -1 });
                        }

                        BuildingPlacement.Bump(em);
                    }

                    em.SetComponentData(e, c);
                    break;
                }
                case DamageTarget.Service:
                    if (r.Closed) ServiceBuildings.SetOpen(em, em.GetComponentData<ServiceBuilding>(e).Id, true);
                    break;
                case DamageTarget.Line:
                    s_Cut.Remove(e);
                    break;
            }

            if (em.HasComponent<DamageMark>(e)) em.RemoveComponent<DamageMark>(e);
        }

        internal static void Mark(EntityManager em, Entity e, DamageRecord r)
        {
            var mark = new DamageMark
            {
                State = r.State,
                Cause = r.Cause,
                SeverityPercent = (byte)math.clamp(r.SeverityPermille / 10, 0, 100),
                RepairedPercent = (byte)math.clamp(r.RepairedPercent, 0, 100),
            };
            if (em.HasComponent<DamageMark>(e)) em.SetComponentData(e, mark);
            else em.AddComponentData(e, mark);
        }

        static int ConditionOf(EntityManager em, Entity e)
        {
            if (em.HasComponent<BuildingCondition>(e)) return em.GetComponentData<BuildingCondition>(e).ConditionPermille;
            Building b = em.GetComponentData<Building>(e);
            int year = GameCalendar.YearOf(Clock(em).CalendarMs);
            return BuildingAgeing.InitialCondition(b.BuiltYear > 0 ? year - b.BuiltYear : -1);
        }

        /// <summary>The world's clock (default when it has none yet).</summary>
        public static SimClock Clock(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            return q.TryGetSingleton(out SimClock clock) ? clock : default;
        }

        /// <summary>The game day (<see cref="SimClock.DayNumber"/>) blows are dated with.</summary>
        public static long Today(EntityManager em) => Clock(em).DayNumber;

        /// <summary>Every damageable entity by (kind, persistent id), for the daily step and loading.</summary>
        internal static Dictionary<DamageKey, Entity> ByKey(EntityManager em)
        {
            var byKey = new Dictionary<DamageKey, Entity>();
            Add(em, ComponentType.ReadOnly<Building>(), DamageTarget.Building, byKey);
            Add(em, ComponentType.ReadOnly<ServiceBuilding>(), DamageTarget.Service, byKey);
            Add(em, ComponentType.ReadOnly<RoadSegment>(), DamageTarget.Road, byKey);
            Add(em, ComponentType.ReadOnly<UtilityLine>(), DamageTarget.Line, byKey);
            return byKey;
        }

        static void Add(EntityManager em, ComponentType type, DamageTarget target, Dictionary<DamageKey, Entity> into)
        {
            using EntityQuery query = em.CreateEntityQuery(type, ComponentType.ReadOnly<PersistentId>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++) into[new DamageKey(target, ids[i].Value)] = entities[i];
        }

        /// <summary>
        /// Brings the entities in line with the records: marks on the damaged,
        /// none on the rest, the cut lines; forgets records whose thing is
        /// gone or was rebuilt by its owner meanwhile. On loading and once a day.
        /// </summary>
        internal static void Sync(EntityManager em, Dictionary<DamageKey, Entity> byKey)
        {
            CityDamage city = City;
            s_Cut.Clear();
            var live = new HashSet<Entity>();
            List<DamageKey> forget = null;
            foreach (DamageRecord r in city.Records)
            {
                if (!byKey.TryGetValue(r.Key, out Entity e) || ComingDown(em, e) || RebuiltByOwner(em, e, r))
                {
                    (forget ??= new List<DamageKey>()).Add(r.Key);
                    continue;
                }

                live.Add(e);
                if (r.Target == DamageTarget.Line && r.State >= DamageState.Unusable) s_Cut.Add(e);
                Mark(em, e, r);
            }

            if (forget != null)
            {
                foreach (DamageKey k in forget) city.Forget(k.Target, k.Id);
            }

            using EntityQuery marked = em.CreateEntityQuery(ComponentType.ReadOnly<DamageMark>());
            using NativeArray<Entity> entities = marked.ToEntityArray(Allocator.Temp);
            foreach (Entity e in entities)
            {
                if (!live.Contains(e)) em.RemoveComponent<DamageMark>(e);
            }
        }

        /// <summary>
        /// A building whose owner renovated or rehabilitated it (#269) since
        /// the damage: in use, its condition above what the damage left of it
        /// (which only falls while the repair goes on, by wear).
        /// </summary>
        static bool RebuiltByOwner(EntityManager em, Entity e, DamageRecord r)
        {
            if (r.Target != DamageTarget.Building || !em.HasComponent<BuildingCondition>(e)) return false;
            BuildingCondition c = em.GetComponentData<BuildingCondition>(e);
            int left = DamageRules.ConditionAfter(Math.Max(0, r.Before), r.PeakPermille);
            return !c.Abandoned && c.ConditionPermille > left + 1;
        }

        /// <summary>The recovery rule of the rules in force.</summary>
        internal static RecoveryRule RuleOf(IFiscalRules rules) => rules is IRecoveryRules r ? r.Recovery : RecoveryRule.Default;

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Reset();
            s_Map = null;
        }
    }

    /// <summary>
    /// Repairs over time and the recovery funds (issue #360): once a game day
    /// (catching up days missed, up to <see cref="MaxCatchUpDays"/>) the
    /// city's damage records are stepped (<see cref="CityDamage.Step"/>), the
    /// city and owners paying a day of each repair; finished ones are made
    /// whole (<see cref="DisasterDamage"/>), and the player hears when the
    /// state declares a calamity, when it refunds and when an event's repairs end.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(DisasterSystem))]
    public sealed partial class DamageSystem : SystemBase
    {
        /// <summary>Most game days stepped at once after a jump.</summary>
        public const int MaxCatchUpDays = 60;

        /// <summary>Lets tests stop the daily step.</summary>
        public static bool Enabled = true;

        readonly Purse m_Purse = new Purse();

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!Enabled || !clock.StartedNewDay) return;
            CityDamage city = DisasterDamage.City;
            if (city.Count == 0 && !AnyOpen(city)) return;
            CompleteDependency();
            Run(EntityManager, clock);
        }

        static bool AnyOpen(CityDamage city)
        {
            foreach (DamageEvent e in city.Events)
            {
                if (!e.Over) return true;
            }

            return false;
        }

        /// <summary>The days since the last step, up to today.</summary>
        public void Run(EntityManager em, in SimClock clock)
        {
            CityDamage city = DisasterDamage.City;
            city.Rule = DisasterDamage.RuleOf(EconomySession.Current?.Budget?.Rules ?? EconomySession.Rules);
            long today = clock.DayNumber;
            long from = city.LastStepDay == long.MinValue ? today : Math.Max(city.LastStepDay + 1, today - MaxCatchUpDays + 1);
            Dictionary<DamageKey, Entity> byKey = DisasterDamage.ByKey(em);
            DisasterDamage.SettleComingDown(em, byKey);
            m_Purse.Begin(em, byKey);
            int year = GameCalendar.YearOf(clock.CalendarMs);
            int waiting = 0;
            for (long day = from; day <= today; day++)
            {
                DamageDay d = city.Step(day, m_Purse);
                waiting = d.Waiting;
                foreach (DamageRecord r in d.Repaired)
                {
                    if (byKey.TryGetValue(r.Key, out Entity e) && em.Exists(e)) DisasterDamage.Restore(em, e, r, year);
                }

                foreach (DamageRecord r in d.Changed)
                {
                    if (byKey.TryGetValue(r.Key, out Entity e) && em.Exists(e)) DisasterDamage.Effects(em, e, r, day);
                }

                Notify(clock.CalendarMs, city, d);
            }

            // Road works that ended while the repair still waited for money start again.
            foreach (DamageRecord r in city.Records)
            {
                if (r.Target == DamageTarget.Road && byKey.TryGetValue(r.Key, out Entity e) && !em.HasComponent<RoadWorks>(e))
                {
                    DisasterDamage.Effects(em, e, r, today);
                }
            }

            DisasterDamage.Sync(em, byKey);
            // Whether it was said is the city's damage state, saved with it (issue #535), not this system's.
            if (waiting > 0 && !city.WaitingNoticed)
            {
                NotificationFeed.Post(clock.CalendarMs, NotificationArea.Finance, Importance.Warning, Translations.T("Repairs on hold"),
                    Translations.T("The city cannot pay for the repairs after the disaster: the works wait until there is money for them."));
            }

            city.WaitingNoticed = waiting > 0;
        }

        static void Notify(long nowMs, CityDamage city, DamageDay d)
        {
            RecoveryRule rule = city.Rule;
            foreach (DamageEvent e in d.Declared)
            {
                NotificationFeed.Post(nowMs, NotificationArea.Finance, Importance.Notable, Translations.T("Calamity declared"),
                    Translations.T("The state declares a calamity: its {0} will refund {1} % of the city's repairs, the first payment in {2} days.",
                        Translations.T(rule.Name ?? string.Empty), rule.PublicShareBp / 100, Math.Max(0, rule.DelayDays)),
                    new float3(e.X, 0f, e.Z));
            }

            if (d.RefundedCents > 0)
            {
                NotificationFeed.Post(nowMs, NotificationArea.Finance, Importance.Info, Translations.T("Recovery funds received"),
                    Translations.T("The state refunded {0} of the city's disaster repairs.", MunicipalBudget.Money(d.RefundedCents)));
            }

            foreach (DamageEvent e in d.Ended)
            {
                if (e.Damaged == 0) continue;
                NotificationFeed.Post(nowMs, NotificationArea.Planning, Importance.Info, Translations.T("Rebuilding done"),
                    Translations.T("Everything the disaster damaged is repaired: {0} things, {1} of them destroyed, for {2}; the state refunded {3}.",
                        e.Damaged, e.Destroyed, MunicipalBudget.Money(e.CityPaidCents + e.OwnersPaidCents), MunicipalBudget.Money(e.RefundedCents)),
                    new float3(e.X, 0f, e.Z));
            }
        }

        /// <summary>The money side: the city's budget, owners' accounts.</summary>
        sealed class Purse : IDamagePurse
        {
            EntityManager m_Em;
            Dictionary<DamageKey, Entity> m_ByKey;

            public void Begin(EntityManager em, Dictionary<DamageKey, Entity> byKey)
            {
                m_Em = em;
                m_ByKey = byKey;
            }

            public bool TryPay(DamageRecord record, long cents)
            {
                MunicipalBudget budget = EconomySession.Current?.Budget;
                if (budget == null) return true;
                if (!budget.CanAfford(cents)) return false;
                string line = record.Target == DamageTarget.Road ? DisasterDamage.RoadsLine
                    : record.Target == DamageTarget.Line ? DisasterDamage.NetworksLine
                    : DisasterDamage.BuildingsLine;
                budget.Pay(line, cents);
                return true;
            }

            public void OwnersPay(DamageRecord record, long cents)
            {
                if (m_ByKey == null || !m_ByKey.TryGetValue(record.Key, out Entity e) || !m_Em.Exists(e) || !m_Em.HasComponent<BuildingOwner>(e)) return;
                BuildingOwner owner = m_Em.GetComponentData<BuildingOwner>(e);
                if (!BuildingOwnership.KeepsAccount(owner.Kind)) return;
                owner.BalanceCents -= cents;
                m_Em.SetComponentData(e, owner);
            }

            public void Refund(RecoveryRule rule, long cents) =>
                EconomySession.Current?.Budget?.Receive(DisasterDamage.RefundLinePrefix + (rule.Id ?? "state"), cents);

            public void AidOwners(RecoveryRule rule, long cents)
            {
                // The state pays owners directly: outside the city's budget, counted on the event.
            }
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Enabled = true;
    }

    /// <summary>
    /// Damage in saved games (issue #360): <see cref="CityDamage.Write"/>,
    /// whose records name things by persistent id. After everything it
    /// names (buildings, service buildings, roads, utility lines); the marks,
    /// cut lines and closures are worked out again. A save without it has no damage.
    /// </summary>
    [SaveSection]
    public sealed class DamageSaveSection : SaveSection
    {
        public override string Id => "disasters.damage";
        public override int Version => CityDamage.SaveVersion;
        public override int Order => 610;

        public override void Write(SaveWriter w) => DisasterDamage.City.Write(w.Out);

        public override void Read(SaveReader r)
        {
            DisasterDamage.Reset();
            DisasterDamage.City.Read(r.In, r.Version);
            DisasterDamage.Sync(r.EntityManager, DisasterDamage.ByKey(r.EntityManager));
        }

        public override void ReadMissing(SaveReader r)
        {
            DisasterDamage.Reset();
            DisasterDamage.Sync(r.EntityManager, DisasterDamage.ByKey(r.EntityManager));
        }
    }
}
