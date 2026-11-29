using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Utilities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Disasters
{
    /// <summary>
    /// The tsunamis of the game in progress (issue #352): the world
    /// <see cref="TsunamiKind"/> acts on. The sea is the map's own (tidal
    /// fixed water), the tide the map's; the waves stand as
    /// <see cref="WaterBodyKind.Flood"/> bodies in the map's play-time water,
    /// so flood walls, levees and quays hold them (and overtop or breach,
    /// <see cref="WaterworksSession"/>) and flood damage reads them
    /// (<see cref="DamSafetySession.WaveSurfaceAt"/>, <see cref="HasWater"/>).
    /// The warning is the city's warnings' (<see cref="WarningSession"/>):
    /// a tsunami announces the coast it reaches, station by station, with the
    /// time the waves get there. People are the households at home where the
    /// water comes. An earthquake under the sea (<see cref="Earthquakes.Happened"/>)
    /// sets one off (<see cref="TsunamiSystem"/>). Each tsunami's state is
    /// saved with its disaster (<c>disasters</c>). Main thread.
    /// </summary>
    public sealed class TsunamiSession : ITsunamiWorld, ITsunamiCasualties
    {
        /// <summary>Random stream of who a tsunami's water takes, hurts or lets get away (issue #580). Never reuse it.</summary>
        public const uint CasualtyStream = 0x75A7_0580u;

        static readonly TsunamiSession s_World = new TsunamiSession();
        static EntityManager s_Em;
        static bool s_HasEm;

        // The households at home, read once a step: (sample i, j, people).
        static readonly List<(int i, int j, int people)> s_Homes = new List<(int i, int j, int people)>();
        static int s_Step, s_HomesStep = -1;

        /// <summary>The game's world.</summary>
        public static TsunamiSession Instance => s_World;

        /// <summary>Whether a tsunami's waves stand on the map now (flood damage reads its water).</summary>
        public static bool HasWater => MapSession.HasMap && TsunamiKind.AnyWater(DisasterSession.Scheduler);

        /// <summary>Links the world to the simulation (each step, before the disasters move on).</summary>
        internal static void Attach(EntityManager em)
        {
            s_Em = em;
            s_HasEm = true;
            s_Step++;
            TsunamiKind.World = s_World;
        }

        /// <summary>An earthquake struck: one under the sea may set off a tsunami.</summary>
        internal static void OnQuake(Earthquake quake)
        {
            DisasterScheduler scheduler = DisasterSession.Scheduler;
            if (scheduler == null || quake == null) return;
            TsunamiKind.World = s_World;
            Disaster cause = quake.Id > 0 && quake.Id <= int.MaxValue ? scheduler.Get((int)quake.Id) : null;
            if (cause != null && cause.KindId != DisasterIds.Earthquake) cause = null;
            TsunamiKind.FromEarthquake(scheduler, quake, cause, quake.TimeMs);
        }

        // ------------------------------------------------------------------ the world

        static TerrainMap Map => MapSession.HasMap ? MapSession.Current : null;

        public PlayWater Water => Map?.PlayWater;

        public bool IsSea(int i, int j)
        {
            TerrainMap map = Map;
            if (map == null) return false;
            float surface = map.FixedWaterSample(0, i, j);
            return map.Definition.IsTidal(surface) && map.Sample(0, i, j) < surface;
        }

        public float SeaLevel => Map?.Definition.SeaLevel ?? 0f;

        public float TideRiseM => Map?.Definition.Tide.MaxRise ?? 0f;

        public float TideAtM(long calendarMs)
        {
            TerrainMap map = Map;
            return map == null ? 0f : map.Definition.Tide.Offset(calendarMs / 3_600_000.0);
        }

        /// <summary>The coast the waves reach, station by station, with the time after the first wave each gets there.</summary>
        public void Announce(Disaster d, Tsunami t, long nowMs)
        {
            TsunamiStation first = t.First;
            PlayWater water = Water;
            if (first == null || water == null) return;
            float cell = water.CellSize;
            var path = new List<WarningPoint>(t.Stations.Count);
            foreach (TsunamiStation s in t.Stations)
            {
                if (s == first) continue;
                path.Add(new WarningPoint { X = s.X, Z = s.Z, RadiusM = math.max(200f, s.Radius * cell), AfterMs = (long)((s.ArrivalS - first.ArrivalS) * 1000d) });
            }

            WarningSession.Centre.Announce(DisasterIds.Tsunami, d.Id, WarningClock.Calendar, first.X, first.Z, math.max(200f, first.Radius * cell),
                d.ImpactMs, nowMs, WarningSession.Network, path);
        }

        public WarningReach ReachAt(float x, float z) => WarningSession.ReachAt(x, z);

        public void PeopleUnder(int bodyId, float level, List<(int people, float depthM)> into)
        {
            TerrainMap map = Map;
            if (map == null || bodyId <= 0) return;
            ReadHomes(map);
            PlayWater water = map.PlayWater;
            foreach ((int i, int j, int people) in s_Homes)
            {
                float fill = water.FillLevelAt(i, j, out int owner);
                if (owner != bodyId || !(fill < level)) continue;
                into.Add((people, math.max(0f, level - map.Sample(0, i, j))));
            }
        }

        static void ReadHomes(TerrainMap map)
        {
            if (s_HomesStep == s_Step) return;
            s_HomesStep = s_Step;
            s_Homes.Clear();
            if (!s_HasEm || s_Em.World == null || !s_Em.World.IsCreated) return;
            PlayWater water = map.PlayWater;
            using EntityQuery query = s_Em.CreateEntityQuery(ComponentType.ReadOnly<Household>(), ComponentType.ReadOnly<Person>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Household> households = query.ToComponentDataArray<Household>(Allocator.Temp);
            for (int k = 0; k < households.Length; k++)
            {
                Household h = households[k];
                if (h.HomeId < 0) continue;
                int people = s_Em.GetBuffer<Person>(entities[k], true).Length;
                if (people > 0) s_Homes.Add((water.CellX(h.HomePosition.x), water.CellZ(h.HomePosition.z), people));
            }
        }

        public DisasterToll Damage(Disaster d, TsunamiStation s, float level)
        {
            TerrainMap map = Map;
            if (map == null || s.BodyId <= 0 || !s_HasEm || s_Em.World == null || !s_Em.World.IsCreated) return default;
            PlayWater water = map.PlayWater;
            float r = s.Radius * water.CellSize;
            int body = s.BodyId;
            DamageSummary hit = DisasterDamage.Where(s_Em, (px, pz) =>
            {
                int i = water.CellX(px), j = water.CellZ(pz);
                float fill = water.FillLevelAt(i, j, out int owner);
                if (owner != body || !(fill < level)) return 0;
                return TsunamiResponse.ForcePermille(level - map.Sample(0, i, j));
            }, DisasterHazard.Water | DisasterHazard.Impact, d.Id, DamageTargets.All, s.X - r, s.Z - r, s.X + r, s.Z + r);
            return hit.Toll;
        }

        /// <summary>
        /// The people where station <paramref name="s"/>'s largest wave stands
        /// at <paramref name="level"/>, from the households (issue #580): each out
        /// of the way by the station's share, else dead or hurt by the depth at
        /// home (<see cref="TsunamiResponse"/>). The station's own sample of
        /// salt, so a person under two stations' water is drawn for each.
        /// </summary>
        public DisasterToll TakeCasualties(Disaster d, TsunamiStation s, float level, long nowMs)
        {
            TerrainMap map = Map;
            if (map == null || s.BodyId <= 0 || !s_HasEm || s_Em.World == null || !s_Em.World.IsCreated) return default;
            PlayWater water = map.PlayWater;
            int body = s.BodyId;
            double awayShare = s.EvacuatedShare;
            SimClock clock = DisasterDamage.Clock(s_Em);
            ulong salt = (ulong)(uint)s.BodyId;
            // Where each is by the time of day: at home, at work or school under the water; those out are not counted.
            CasualtyCount c = DisasterCasualties.Take(s_Em, d.Id, CasualtyStream, salt, clock, spot =>
                {
                    float depth = spot.Where == Whereabouts.Out ? 0f : DepthAt(map, water, body, level, spot.X, spot.Z);
                    return depth > 0f ? new CasualtyChance(TsunamiResponse.FatalShare(depth), TsunamiResponse.InjuredShare(depth)) : default;
                },
                awayShareAt: spot => spot.Where != Whereabouts.Out && DepthAt(map, water, body, level, spot.X, spot.Z) > 0f ? awayShare : 0d);
            return c.Toll;
        }

        /// <summary>The station's water over a point, metres (0 where it does not come).</summary>
        static float DepthAt(TerrainMap map, PlayWater water, int body, float level, float x, float z)
        {
            int i = water.CellX(x), j = water.CellZ(z);
            float fill = water.FillLevelAt(i, j, out int owner);
            if (owner != body || !(fill < level)) return 0f;
            return math.max(0f, level - map.Sample(0, i, j));
        }

        public float FloodDepthM(float x, float z)
        {
            TerrainMap map = Map;
            if (map == null) return 0f;
            float surface = DamSafetySession.WaveSurfaceAt(x, z);
            if (float.IsNaN(surface)) return 0f;
            return math.max(0f, surface - map.HeightAt(new float2(x, z)));
        }

        public void Notice(Disaster d, Tsunami t, TsunamiNotice what, long nowMs)
        {
            TsunamiStation first = t.First;
            var where = first != null ? new float3(first.X, 0f, first.Z) : new float3(d.Place.X, 0f, d.Place.Z);
            Importance importance = what == TsunamiNotice.Over ? Importance.Info : Importance.Critical;
            bool warning = what == TsunamiNotice.Coming || (what == TsunamiNotice.FirstWave && !d.Warned);
            NotificationFeed.Post(nowMs, NotificationArea.Environment, importance, TsunamiReadout.Title(what), TsunamiReadout.Body(t, what, d.Toll, d.Warned), where,
                alert: warning ? AlertKind.DisasterWarning : AlertKind.None);
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_HasEm = false;
            s_Em = default;
            s_Homes.Clear();
            s_Step = 0;
            s_HomesStep = -1;
            TsunamiKind.World = s_World;
        }
    }

    /// <summary>
    /// Links the tsunamis to the simulation (issue #352,
    /// <see cref="TsunamiSession"/>): each step, before the disasters move on,
    /// and the earthquakes' event, which sets off a tsunami for one under the sea.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateBefore(typeof(DisasterSystem))]
    public sealed partial class TsunamiSystem : SystemBase
    {
        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            Earthquakes.Happened -= TsunamiSession.OnQuake;
            Earthquakes.Happened += TsunamiSession.OnQuake;
        }

        protected override void OnDestroy() => Earthquakes.Happened -= TsunamiSession.OnQuake;

        protected override void OnUpdate()
        {
            CompleteDependency();
            TsunamiSession.Attach(EntityManager);
        }
    }
}
