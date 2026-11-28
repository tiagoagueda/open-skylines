using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Underground;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Traffic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Underground
{
    /// <summary>
    /// The state of tunnel operations of the game in progress (issue #235): the day last checked
    /// and the fires so far. Saved at the end of <c>core.tunnels</c> (v5); a save from before
    /// starts afresh from when it was loaded.
    /// </summary>
    public static class TunnelOperationsSession
    {
        static TerrainMap s_Map;

        /// <summary>Calendar day last checked (long.MinValue before the first).</summary>
        public static long LastDay { get; set; } = long.MinValue;

        /// <summary>Fires in the city's tunnels since the game started, by <see cref="TunnelFireKind"/>.</summary>
        public static readonly int[] Fires = new int[4];

        /// <summary>What repairs after fires have cost the city, cents.</summary>
        public static long RepairsPaidCents { get; set; }

        /// <summary>Starts afresh when another map opened (a new game); a loaded game's section has set the state already.</summary>
        public static void FollowMap()
        {
            TerrainMap map = MapSession.HasMap ? MapSession.Current : null;
            if (map != s_Map)
            {
                Reset();
            }
        }

        public static void Reset()
        {
            LastDay = long.MinValue;
            Array.Clear(Fires, 0, Fires.Length);
            RepairsPaidCents = 0;
            s_Map = MapSession.HasMap ? MapSession.Current : null;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }

    /// <summary>
    /// Running the road tunnels (issue #235, docs/TUNNELS.md "Dangerous goods, fires and closures"):
    /// their dangerous-goods categories (<see cref="CategoryOf"/>, which the lane network closes
    /// to the loads each keeps out), fires (rolled once a calendar day from the traffic through
    /// each tunnel, <see cref="TunnelFires"/>), and maintenance closures (<see cref="TunnelMaintenance"/>,
    /// as road works of kind <see cref="RoadWorksKind.TunnelMaintenance"/>). A fire closes the
    /// whole tunnel for hours (<see cref="RoadTunnel.ClosedUntilMs"/>, checked every game second);
    /// a major fire closes it for repairs (<see cref="RoadWorksKind.TunnelFireRepair"/>), paid by
    /// the road's owner. A tunnel is the tunnelled segments joined end to end. Deterministic:
    /// tunnels in persistent-id order, rolls hashed from the world seed, the day and the tunnel.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(SimTickBeginGroup))]
    [UpdateBefore(typeof(LaneNetworkSystem))]
    public partial class TunnelOperationsSystem : SystemBase
    {
        /// <summary>The budget line repairs after tunnel fires are paid on.</summary>
        public const string RepairsLine = "repairs:tunnels";

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            RequireForUpdate(GetEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadWrite<RoadTunnel>()));
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!clock.StartedNewDay && clock.Tick % SimConstants.TicksPerSecond != 0)
            {
                return;
            }

            CompleteDependency();
            TunnelOperationsSession.FollowMap();
            Reopen(EntityManager, clock.CalendarMs);

            long day = GameCalendar.DayNumber(clock.CalendarMs);
            long last = TunnelOperationsSession.LastDay;
            if (last != long.MinValue && day <= last)
            {
                return;
            }

            TunnelOperationsSession.LastDay = day;
            if (last == long.MinValue)
            {
                return; // the first day seen: nothing is rolled for the day already under way
            }

            Step(EntityManager, clock.CalendarMs, clock.WorldSeed, TunnelRules.Current, EconomySession.Current?.Budget);
        }

        /// <summary>A road or rail tunnel: its segments joined end to end underground.</summary>
        public sealed class Tunnel
        {
            /// <summary>Its segments, in persistent-id order.</summary>
            public readonly List<Entity> Segments = new List<Entity>();

            /// <summary>The least persistent id of its segments: tells it apart, in rolls and in order.</summary>
            public ulong Key;

            public float Length;

            /// <summary>How the first segment was built (method, layout, category, state).</summary>
            public RoadTunnel Built;

            /// <summary>It carries road traffic (not only a railway).</summary>
            public bool Road;

            /// <summary>Two or more lanes each way, or twin bores: works and closures can keep half open.</summary>
            public bool Twin;

            /// <summary>The road's owner is the municipality (it pays the repairs).</summary>
            public bool Municipal;

            /// <summary>A segment is still being built.</summary>
            public bool UnderConstruction;

            /// <summary>The middle of its first segment, for notifications.</summary>
            public float3 At;

            /// <summary>The section's speed limit, km/h.</summary>
            public float SpeedKmh;
        }

        /// <summary>Every tunnel, in key order.</summary>
        public static List<Tunnel> Tunnels(EntityManager em)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<RoadTunnel>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            var ordered = new List<(ulong id, Entity e)>(entities.Length);
            foreach (Entity e in entities) ordered.Add((PersistentIds.Of(em, e), e));
            ordered.Sort((a, b) => a.id != b.id ? a.id.CompareTo(b.id) : a.e.Index.CompareTo(b.e.Index));

            var seen = new HashSet<Entity>();
            var tunnels = new List<Tunnel>();
            foreach ((ulong id, Entity first) in ordered)
            {
                if (!seen.Add(first))
                {
                    continue;
                }

                var tunnel = new Tunnel { Key = id, Built = em.GetComponentData<RoadTunnel>(first) };
                var members = new List<(ulong id, Entity e)>();
                var open = new Stack<Entity>();
                open.Push(first);
                while (open.Count > 0)
                {
                    Entity e = open.Pop();
                    members.Add((PersistentIds.Of(em, e), e));
                    RoadSegment s = em.GetComponentData<RoadSegment>(e);
                    foreach (Entity n in new[] { s.Start, s.End })
                    {
                        if (!em.HasBuffer<NodeSegment>(n)) continue;
                        DynamicBuffer<NodeSegment> arms = em.GetBuffer<NodeSegment>(n, isReadOnly: true);
                        for (int i = 0; i < arms.Length; i++)
                        {
                            Entity next = arms[i].Segment;
                            if (em.HasComponent<RoadTunnel>(next) && em.HasComponent<RoadSegment>(next) && seen.Add(next)) open.Push(next);
                        }
                    }
                }

                members.Sort((a, b) => a.id != b.id ? a.id.CompareTo(b.id) : a.e.Index.CompareTo(b.e.Index));
                foreach ((ulong mid, Entity e) in members)
                {
                    tunnel.Segments.Add(e);
                    tunnel.Key = Math.Min(tunnel.Key, mid);
                    RoadSegment s = em.GetComponentData<RoadSegment>(e);
                    tunnel.Length += s.Length;
                    if (em.GetComponentData<RoadTunnel>(e).UnderConstruction) tunnel.UnderConstruction = true;
                    CrossSection section = SegmentCrossSection.Read(em, e);
                    if (CarriesRoadTraffic(section))
                    {
                        if (!tunnel.Road)
                        {
                            tunnel.Road = true;
                            tunnel.At = s.Curve.Position(0.5f);
                            tunnel.SpeedKmh = section.SpeedLimit * 3.6f;
                            tunnel.Municipal = RoadCosts.OwnerOf(section) == TransportOwner.Municipal;
                        }

                        tunnel.Twin |= LanesEachWay(section) > TunnelRules.Current.SingleBoreMaxLanesEachWay;
                    }
                }

                tunnel.Twin |= tunnel.Built.Layout == TunnelLayout.TwinBore;
                if (!tunnel.Road && tunnel.Segments.Count > 0)
                {
                    tunnel.At = em.GetComponentData<RoadSegment>(tunnel.Segments[0]).Curve.Position(0.5f);
                }

                tunnels.Add(tunnel);
            }

            tunnels.Sort((a, b) => a.Key.CompareTo(b.Key));
            return tunnels;
        }

        /// <summary>The tunnel a segment is part of, or null when it is not in one.</summary>
        public static Tunnel TunnelOf(EntityManager em, Entity segment)
        {
            if (segment == Entity.Null || !em.Exists(segment) || !em.HasComponent<RoadTunnel>(segment))
            {
                return null;
            }

            foreach (Tunnel t in Tunnels(em))
            {
                if (t.Segments.Contains(segment)) return t;
            }

            return null;
        }

        /// <summary>
        /// The road tunnel with a segment nearest <paramref name="point"/> (on the map, whatever
        /// the depth) within <paramref name="radius"/>, or null. Roads over it do not count.
        /// </summary>
        public static Tunnel FindRoadTunnel(EntityManager em, float3 point, float radius)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<RoadTunnel>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            Entity best = Entity.Null;
            float bestDistance = radius;
            foreach (Entity e in entities)
            {
                Bezier3 curve = em.GetComponentData<RoadSegment>(e).Curve;
                float d = math.sqrt(Bezier3.DistanceSqXZ(curve.Position(curve.ClosestT(point)), point));
                if (d <= bestDistance && (best == Entity.Null || d < bestDistance || e.Index < best.Index) && CarriesRoadTraffic(SegmentCrossSection.Read(em, e)))
                {
                    bestDistance = d;
                    best = e;
                }
            }

            return best == Entity.Null ? null : TunnelOf(em, best);
        }

        /// <summary>Whether a cross-section has lanes cars and lorries drive on (a railway in a tunnel has none).</summary>
        public static bool CarriesRoadTraffic(CrossSection section)
        {
            if (section?.Lanes == null) return false;
            foreach (LaneSpec lane in section.Lanes)
            {
                if ((lane.Type.Allowed() & (VehicleMask.Car | VehicleMask.Lorry)) != 0) return true;
            }

            return false;
        }

        /// <summary>The most driving lanes a cross-section has in one direction.</summary>
        static int LanesEachWay(CrossSection section)
        {
            int forward = 0, backward = 0;
            foreach (LaneSpec lane in section.Lanes)
            {
                if (lane.Type != LaneType.Driving) continue;
                if (lane.Direction == LaneDirection.Backward) backward++;
                else forward++;
            }

            return Math.Max(forward, backward);
        }

        /// <summary>Whether the tunnel crosses under water, for its category: an immersed tube does (other methods are not told apart yet).</summary>
        static bool UnderWater(Tunnel t) => t.Built.Method == DigMethod.ImmersedTube;

        /// <summary>A tunnel's dangerous-goods category in force: its own, or the rules' by length and water.</summary>
        public static TunnelAdr CategoryOf(Tunnel t, TunnelRules rules = null) =>
            t == null || !t.Road ? TunnelAdr.Auto : TunnelDangerousGoods.Resolve(t.Built.Adr, rules ?? TunnelRules.Current, t.Length, UnderWater(t));

        /// <summary>
        /// Every road tunnel segment's category in force (<see cref="CategoryOf"/>), for the lane
        /// network: segments not listed are not in a road tunnel, or allow every load.
        /// </summary>
        public static Dictionary<Entity, TunnelAdr> Categories(EntityManager em)
        {
            var categories = new Dictionary<Entity, TunnelAdr>();
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadTunnel>());
            if (query.IsEmpty)
            {
                return categories;
            }

            foreach (Tunnel t in Tunnels(em))
            {
                TunnelAdr adr = CategoryOf(t);
                if (adr <= TunnelAdr.A) continue;
                foreach (Entity e in t.Segments) categories[e] = adr;
            }

            return categories;
        }

        /// <summary>The segments a fire has closed now (whole, for hours). In entity order.</summary>
        public static List<Entity> ClosedByFire(EntityManager em)
        {
            var closed = new List<Entity>();
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<RoadTunnel>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            foreach (Entity e in entities)
            {
                if (em.GetComponentData<RoadTunnel>(e).ClosedByFire) closed.Add(e);
            }

            closed.Sort((a, b) => a.Index.CompareTo(b.Index));
            return closed;
        }

        /// <summary>Opens the tunnels whose fire closure is over. Returns how many segments opened.</summary>
        public static int Reopen(EntityManager em, long nowMs)
        {
            List<Entity> closed = ClosedByFire(em);
            int opened = 0;
            Entity node = Entity.Null;
            float3? at = null;
            foreach (Entity e in closed)
            {
                RoadTunnel t = em.GetComponentData<RoadTunnel>(e);
                if (nowMs < t.ClosedUntilMs) continue;
                t.ClosedUntilMs = 0;
                t.Fire = TunnelFireKind.None;
                em.SetComponentData(e, t);
                RoadSegment s = em.GetComponentData<RoadSegment>(e);
                node = s.Start;
                at ??= s.Curve.Position(0.5f);
                opened++;
            }

            if (opened > 0)
            {
                RoadNetworkEditor.Touch(em, node);
                NotificationFeed.Post(nowMs, NotificationArea.Transport, Importance.Info, Translations.T("Tunnel open again"),
                    Translations.T("The fire is out and the tunnel has been cleaned and checked."), at);
            }

            return opened;
        }

        /// <summary>
        /// One day's step: schedules and starts maintenance closures, rolls fires. Public for tests.
        /// <paramref name="budget"/> null: nothing is paid.
        /// </summary>
        public static void Step(EntityManager em, long nowMs, uint seed, TunnelRules rules, MunicipalBudget budget)
        {
            rules ??= TunnelRules.Current;
            long day = GameCalendar.DayNumber(nowMs);
            Entity touched = Entity.Null;
            foreach (Tunnel t in Tunnels(em))
            {
                if (t.UnderConstruction || !t.Road)
                {
                    continue;
                }

                bool underWorks = false, onFire = false;
                long next = 0;
                foreach (Entity e in t.Segments)
                {
                    underWorks |= em.HasComponent<RoadWorks>(e);
                    RoadTunnel rt = em.GetComponentData<RoadTunnel>(e);
                    onFire |= rt.ClosedByFire;
                    if (rt.NextMaintenanceDay != 0 && (next == 0 || rt.NextMaintenanceDay < next)) next = rt.NextMaintenanceDay;
                    if (rt.Fire == TunnelFireKind.Major && !em.HasComponent<RoadWorks>(e))
                    {
                        rt.Fire = TunnelFireKind.None; // repaired
                        em.SetComponentData(e, rt);
                    }
                }

                // Maintenance.
                if (TunnelMaintenance.Needs(rules, t.Length))
                {
                    if (next == 0)
                    {
                        SetNextMaintenance(em, t, TunnelMaintenance.FirstDay(rules, day, t.Key));
                    }
                    else if (TunnelMaintenance.Due(next, day) && !underWorks && !onFire)
                    {
                        if (CloseForWorks(em, t, TunnelMaintenance.ClosureDays(rules, t.Length), t.Twin))
                        {
                            underWorks = true;
                            touched = t.Segments[0];
                            NotificationFeed.Post(nowMs, NotificationArea.Transport, Importance.Info, Translations.T("Tunnel closed for maintenance"),
                                t.Twin ? Translations.T("Half the lanes are closed while the tunnel is cleaned, its equipment tested and its lining inspected.")
                                    : Translations.T("The tunnel is closed while it is cleaned, its equipment tested and its lining inspected."), t.At);
                        }

                        SetNextMaintenance(em, t, TunnelMaintenance.NextDay(rules, day));
                    }
                }

                // Fires: none while it is closed or worked on.
                if (underWorks || onFire)
                {
                    continue;
                }

                VehicleKm(t, rules, out double light, out double heavy);
                TunnelFireKind fire = TunnelFires.Roll(rules, seed, day, t.Key, light, heavy, CategoryOf(t, rules));
                if (fire != TunnelFireKind.None && Ignite(em, t, fire, nowMs, rules, budget))
                {
                    touched = t.Segments[0];
                }
            }

            if (touched != Entity.Null)
            {
                // Bumps the road network's version: the lanes are rebuilt with the closures.
                RoadNetworkEditor.Touch(em, em.GetComponentData<RoadSegment>(touched).Start);
            }
        }

        /// <summary>The vehicle-kilometres a day through a tunnel, light and heavy, from the mean traffic counted on its segments (<see cref="NoiseSession.Average"/>).</summary>
        public static void VehicleKm(Tunnel t, TunnelRules rules, out double light, out double heavy)
        {
            light = heavy = 0.0;
            double speed = t.SpeedKmh > 0f ? t.SpeedKmh : rules.OneWaySpeedLimitKmh;
            foreach (Entity e in t.Segments)
            {
                if (!NoiseSession.Average.TryGetValue(e, out SegmentTraffic traffic)) continue;
                light += TunnelFires.VehicleKmPerDay(traffic.Light, speed);
                heavy += TunnelFires.VehicleKmPerDay(traffic.Heavy, speed);
            }
        }

        static void SetNextMaintenance(EntityManager em, Tunnel t, long next)
        {
            foreach (Entity e in t.Segments)
            {
                RoadTunnel rt = em.GetComponentData<RoadTunnel>(e);
                rt.NextMaintenanceDay = next;
                em.SetComponentData(e, rt);
            }
        }

        /// <summary>
        /// Closes a tunnel for maintenance works of <paramref name="days"/>, all of it or (with
        /// <paramref name="phased"/>) half its lanes at a time. Whether it is now under works (false
        /// when works take no time: the instant-construction cheat, no calendar). The caller
        /// commits the road network (<see cref="RoadNetworkEditor.Touch"/>).
        /// </summary>
        public static bool CloseForWorks(EntityManager em, Tunnel t, int days, bool phased)
        {
            bool any = false;
            foreach (Entity e in t.Segments)
            {
                any |= RoadWorksSystem.Start(em, e, RoadWorksKind.TunnelMaintenance, days, phased, TerraformContext.Game);
            }

            return any;
        }

        /// <summary>
        /// A fire breaks out in a tunnel (rolled, or set off by a scenario or the console): a car's
        /// or a lorry's closes it for hours; a major fire closes it for repairs, paid by its owner
        /// (the city on <see cref="RepairsLine"/>; the state's roads at the state's expense).
        /// Returns whether anything changed; the caller commits the road network.
        /// </summary>
        public static bool Ignite(EntityManager em, Tunnel t, TunnelFireKind fire, long nowMs, TunnelRules rules, MunicipalBudget budget)
        {
            if (t == null || fire == TunnelFireKind.None || t.Segments.Count == 0)
            {
                return false;
            }

            rules ??= TunnelRules.Current;
            int kind = Math.Min((int)fire, TunnelOperationsSession.Fires.Length - 1);
            TunnelOperationsSession.Fires[kind]++;
            if (fire != TunnelFireKind.Major)
            {
                long until = nowMs + (long)Math.Round(TunnelFires.ClosureHours(rules, fire) * GameCalendar.MsPerHour);
                foreach (Entity e in t.Segments)
                {
                    RoadTunnel rt = em.GetComponentData<RoadTunnel>(e);
                    rt.Fire = fire;
                    rt.ClosedUntilMs = Math.Max(Math.Max(rt.ClosedUntilMs, until), 1);
                    em.SetComponentData(e, rt);
                }

                NotificationFeed.Post(nowMs, NotificationArea.Transport, Importance.Warning, Translations.T("Fire in a tunnel"),
                    fire == TunnelFireKind.Car
                        ? Translations.T("A car caught fire in a tunnel. It is closed while the fire is put out and the tunnel cleaned.")
                        : Translations.T("A lorry caught fire in a tunnel. It is closed while the fire is put out, the tunnel cleaned and its equipment checked."), t.At);
                return true;
            }

            bool ventilated = t.Length >= rules.MechanicalVentilationFrom;
            float damaged = TunnelFires.DamagedLength(rules, t.Length, ventilated);
            int days = TunnelFires.RepairDays(rules, damaged);
            long cost = TunnelFires.RepairCostCents(rules, damaged);
            if (t.Municipal && budget != null && cost > 0)
            {
                budget.Pay(RepairsLine, cost); // an emergency: paid whether or not the city can afford it
                TunnelOperationsSession.RepairsPaidCents += cost;
            }

            foreach (Entity e in t.Segments)
            {
                if (RoadWorksSystem.Start(em, e, RoadWorksKind.TunnelFireRepair, days, phased: false, TerraformContext.Game))
                {
                    RoadTunnel rt = em.GetComponentData<RoadTunnel>(e);
                    rt.Fire = TunnelFireKind.Major;
                    em.SetComponentData(e, rt);
                }
            }

            NotificationFeed.Post(nowMs, NotificationArea.Transport, Importance.Critical, Translations.T("Major fire in a tunnel"),
                Translations.T("A lorry's load burnt in a tunnel and damaged {0} of its lining. It is closed for {1} days of repairs.",
                    DisplayUnits.Length(damaged), days), t.At);
            return true;
        }

        /// <summary>Sets a tunnel's dangerous-goods category on all its segments. Whether it changed; the caller commits the road network.</summary>
        public static bool SetCategory(EntityManager em, Tunnel t, TunnelAdr adr)
        {
            adr = TunnelDangerousGoods.Clean(adr);
            bool changed = false;
            foreach (Entity e in t.Segments)
            {
                RoadTunnel rt = em.GetComponentData<RoadTunnel>(e);
                if (rt.Adr == adr) continue;
                rt.Adr = adr;
                em.SetComponentData(e, rt);
                changed = true;
            }

            return changed;
        }
    }
}
