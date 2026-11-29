using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// A funicular (<see cref="Funiculars"/>): its two stations, the track
    /// between them as surveyed when it was built, and the day's riders and
    /// money. Where the cars are is worked out from the movement clock and
    /// <see cref="OpenedTick"/>, so it needs no saving. Part of the save format
    /// (<see cref="FunicularSaveSection"/>).
    /// </summary>
    public struct Funicular : IComponentData
    {
        /// <summary>Type id from <see cref="Funiculars.Types"/>.</summary>
        public FixedString64Bytes Type;

        /// <summary>Its number, from 1, never shared while it stands: its line in the journey planner (<see cref="PeopleMovers.LineId"/>).</summary>
        public int Number;

        /// <summary>The bottom and top stations, on the ground.</summary>
        public float3 Bottom;
        public float3 Top;

        /// <summary>Track along the slope, metres; height climbed, metres; the steepest stretch, percent.</summary>
        public float LengthM;
        public float RiseM;
        public float SteepestPct;

        /// <summary>The movement tick it opened: car A then stood at the bottom.</summary>
        public ulong OpenedTick;

        /// <summary>What it cost to build, cents (0 when the scenario editor placed it).</summary>
        public long CostCents;

        /// <summary>The day so far and yesterday: riders (trips whose journey rode it), fares of journeys starting on it and running costs (cents).</summary>
        public int RidersToday;
        public int RidersYesterday;
        public long FaresToday;
        public long FaresYesterday;
        public long CostToday;
        public long CostYesterday;

        /// <summary>Its colour in the lines panel, 0xRRGGBB; 0 for its number's.</summary>
        public int Colour;

        public readonly int ColourRgb => LineColours.Of(Colour, Number);

        public readonly FunicularType TypeInfo => Funiculars.Type(Type.ToString());
    }

    /// <summary>
    /// Every change to funiculars, and what the simulation and the view ask
    /// of them. Called by the commands, so edits replay the same. A line runs
    /// straight across the map between its stations; it may not cross water,
    /// buildings, another funicular or protected land at its stations, and its
    /// profile must suit its type (<see cref="Funiculars.Check"/>).
    /// </summary>
    public static class FunicularLines
    {
        /// <summary>Changes whenever a funicular is built, taken up or loaded (the journey planner's network follows it).</summary>
        public static uint Version { get; internal set; }

        /// <summary>Half the width kept clear along the track, metres.</summary>
        public const float ClearHalfWidthM = 3f;

        /// <summary>Every funicular, in persistent-id order (entity order for those without one).</summary>
        public static List<(Entity entity, Funicular line)> All(EntityManager em)
        {
            var result = new List<(Entity, Funicular)>();
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Funicular>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Funicular> lines = query.ToComponentDataArray<Funicular>(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                result.Add((entities[i], lines[i]));
            }

            result.Sort((a, b) =>
            {
                int c = PersistentIds.Of(em, a.Item1).CompareTo(PersistentIds.Of(em, b.Item1));
                return c != 0 ? c : a.Item1.Index.CompareTo(b.Item1.Index);
            });
            return result;
        }

        static float GroundAt(float3 p) => MapSession.HasMap ? MapSession.GroundHeight(p.x, p.z) : p.y;

        /// <summary>The funicular of this number, or <see cref="Entity.Null"/>.</summary>
        public static Entity FindLine(EntityManager em, int number)
        {
            foreach ((Entity e, Funicular f) in All(em))
            {
                if (f.Number == number) return e;
            }

            return Entity.Null;
        }

        /// <summary>Sets a funicular's colour (0xRRGGBB; 0 for its number's). Returns whether there was one.</summary>
        public static bool SetColour(EntityManager em, int number, int colour)
        {
            Entity e = FindLine(em, number);
            if (e == Entity.Null) return false;
            Funicular f = em.GetComponentData<Funicular>(e);
            f.Colour = colour & 0xFFFFFF;
            em.SetComponentData(e, f);
            Version++;
            return true;
        }

        /// <summary>Tells the panel and the journey planner a funicular changed (renamed).</summary>
        public static void Touch() => Version++;

        /// <summary>
        /// Surveys a line between two points: the lower end becomes the bottom
        /// station. Without a map the ground is the straight line between the
        /// points' heights (tests).
        /// </summary>
        public static FunicularProfile Survey(FunicularType type, float3 a, float3 b, out float3 bottom, out float3 top)
        {
            a.y = GroundAt(a);
            b.y = GroundAt(b);
            bottom = a.y <= b.y ? a : b;
            top = a.y <= b.y ? b : a;
            float horizontal = math.distance(bottom.xz, top.xz);
            int steps = math.max(1, (int)math.ceil(horizontal / Funiculars.SampleStepM));
            var ground = new float[steps + 1];
            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps;
                float3 p = math.lerp(bottom, top, t);
                ground[i] = MapSession.HasMap ? MapSession.GroundHeight(p.x, p.z) : p.y;
            }

            ground[0] = bottom.y;
            ground[steps] = top.y;
            return Funiculars.Profile(type, ground, horizontal);
        }

        /// <summary>Shortest distance from a point to the segment a-b on the map.</summary>
        public static float DistanceToSegment(float2 p, float2 a, float2 b)
        {
            float2 ab = b - a;
            float len2 = math.lengthsq(ab);
            float t = len2 > 0f ? math.saturate(math.dot(p - a, ab) / len2) : 0f;
            return math.distance(p, a + ab * t);
        }

        static bool SegmentsCross(float2 a, float2 b, float2 c, float2 d, float clearance)
        {
            // Close enough at either end, or crossing outright.
            if (DistanceToSegment(a, c, d) < clearance || DistanceToSegment(b, c, d) < clearance ||
                DistanceToSegment(c, a, b) < clearance || DistanceToSegment(d, a, b) < clearance)
            {
                return true;
            }

            static float Cross(float2 u, float2 v) => u.x * v.y - u.y * v.x;
            float d1 = Cross(b - a, c - a), d2 = Cross(b - a, d - a), d3 = Cross(d - c, a - c), d4 = Cross(d - c, b - c);
            return ((d1 > 0f && d2 < 0f) || (d1 < 0f && d2 > 0f)) && ((d3 > 0f && d4 < 0f) || (d3 < 0f && d4 > 0f));
        }

        /// <summary>Why a funicular cannot go between these points (untranslated), or null if it can; the survey and the stations as they would be.</summary>
        public static string Check(EntityManager em, FunicularType type, float3 a, float3 b, bool editor, out FunicularProfile profile, out float3 bottom, out float3 top)
        {
            profile = default;
            bottom = a;
            top = b;
            if (type == null)
            {
                return Translations.Mark("Unknown funicular type.");
            }

            profile = Survey(type, a, b, out bottom, out top);
            if (MapSession.HasMap)
            {
                TerrainMap map = MapSession.Current;
                int steps = math.max(1, (int)math.ceil(profile.HorizontalM / Funiculars.SampleStepM));
                for (int i = 0; i <= steps; i++)
                {
                    float2 p = math.lerp(bottom.xz, top.xz, i / (float)steps);
                    if (!map.Definition.Contains(p))
                    {
                        return Translations.Mark("Outside the map.");
                    }

                    if (map.IsWater(p))
                    {
                        return Translations.Mark("Cannot cross the water.");
                    }
                }

                foreach (float3 station in new[] { bottom, top })
                {
                    string refusal = Core.Terrain.Layers.ProtectedAreas.BuildingRefusal(map, station.xz, Core.Terrain.Layers.ProtectedBuilding.Transport, editor);
                    if (refusal != null)
                    {
                        return refusal;
                    }
                }
            }

            string fit = Funiculars.Check(type, profile);
            if (fit != null)
            {
                return fit;
            }

            if (BuildingInTheWay(em, bottom.xz, top.xz))
            {
                return Translations.Mark("Buildings are in the way.");
            }

            foreach ((Entity _, Funicular other) in All(em))
            {
                if (SegmentsCross(bottom.xz, top.xz, other.Bottom.xz, other.Top.xz, 2f * ClearHalfWidthM))
                {
                    return Translations.Mark("Another funicular is in the way.");
                }
            }

            return HeightRefusal(type, bottom, top);
        }

        /// <summary>A station's size where its type has no model, metres: across, and its height (the length is the car's and a little).</summary>
        const float StandInStationWidth = 8f, StandInStationHeight = 6f;

        /// <summary>
        /// Why the stations of a line from <paramref name="bottom"/> to
        /// <paramref name="top"/> may not stand under the height limits (issue
        /// #573), with the wording the service tool gives a building, or null:
        /// each round its berth (a car's length in from the end, as
        /// <c>FunicularView</c> draws it), to its model's size. The track lies
        /// on the ground, as a road on the ground does, and is not checked.
        /// </summary>
        public static string HeightRefusal(FunicularType type, float3 bottom, float3 top)
        {
            if (type == null || !MapSession.HasMap || MapSession.Current.HeightLimits.IsEmpty) return null;
            float2 d = top.xz - bottom.xz;
            float2 up = math.lengthsq(d) > 1e-4f ? math.normalize(d) : new float2(0f, 1f);
            Core.Assets.AssetDefinition model = Core.Assets.AssetCatalog.Current?.Find(type.StationAsset ?? string.Empty)?.Definition;
            bool sized = model != null && model.WidthMetres > 0 && model.DepthMetres > 0 && model.HeightMetres > 0;
            var half = sized ? new float2((float)model.WidthMetres, (float)model.DepthMetres) * 0.5f : new float2(StandInStationWidth, type.CarLengthM + 4f) * 0.5f;
            float height = sized ? (float)model.HeightMetres : StandInStationHeight;
            foreach ((float3 end, float2 outward) in new[] { (bottom, -up), (top, up) })
            {
                var footprint = new Rect2(end.xz - outward * type.CarLengthM, up, half);
                if (OpenSkylines.Simulation.Roads.OverheadStructures.FootprintHeightLimitRefusal(footprint, height) is string refusal)
                {
                    return refusal;
                }
            }

            return null;
        }

        static bool BuildingInTheWay(EntityManager em, float2 a, float2 b)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Building>());
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            float length = math.distance(a, b);
            int steps = math.max(1, (int)math.ceil(length / 2f));
            foreach (Building bd in buildings)
            {
                Rect2 f = bd.Footprint;
                float reach = math.length(f.HalfSize) + ClearHalfWidthM;
                if (DistanceToSegment(f.Centre, a, b) > reach)
                {
                    continue;
                }

                for (int i = 0; i <= steps; i++)
                {
                    if (TransportEditor.DistanceToRect(f, math.lerp(a, b, i / (float)steps)) < ClearHalfWidthM)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>What building a funicular between these points would cost, cents, or 0 when it cannot be built.</summary>
        public static long CostCents(EntityManager em, FunicularType type, float3 a, float3 b) =>
            Check(em, type, a, b, true, out FunicularProfile p, out float3 _, out float3 _) == null ? Funiculars.BuildCostCents(type, p) : 0;

        /// <summary>Builds a funicular; Entity.Null and a reason (untranslated) when it cannot go there.</summary>
        public static Entity Place(EntityManager em, FunicularType type, float3 a, float3 b, ulong tick, bool editor, out string reason, out long costCents)
        {
            costCents = 0;
            reason = Check(em, type, a, b, editor, out FunicularProfile profile, out float3 bottom, out float3 top);
            if (reason != null)
            {
                return Entity.Null;
            }

            long cost = Funiculars.BuildCostCents(type, profile);
            costCents = editor ? 0 : cost;
            Entity e = em.CreateEntity();
            PersistentIds.Assign(em, e);
            var line = new Funicular
            {
                Type = new FixedString64Bytes(type.Id),
                Bottom = bottom,
                Top = top,
                LengthM = profile.LengthM,
                RiseM = profile.RiseM,
                SteepestPct = profile.SteepestGradientPct,
                OpenedTick = tick,
                CostCents = costCents,
            };
            foreach ((Entity _, Funicular other) in All(em))
            {
                line.Number = math.max(line.Number, other.Number);
            }

            line.Number++;
            em.AddComponentData(e, line);
            Version++;
            return e;
        }

        /// <summary>The funicular whose track passes within <paramref name="radius"/> of a point, nearest first (the older on a tie), or Entity.Null.</summary>
        public static Entity Find(EntityManager em, float3 p, float radius)
        {
            Entity best = Entity.Null;
            float bestDistance = radius;
            foreach ((Entity e, Funicular f) in All(em))
            {
                float d = DistanceToSegment(p.xz, f.Bottom.xz, f.Top.xz);
                if (d <= bestDistance && (best == Entity.Null || d < bestDistance))
                {
                    bestDistance = d;
                    best = e;
                }
            }

            return best;
        }

        /// <summary>Takes up the funicular at a point. Returns the type id removed, or null.</summary>
        public static string Remove(EntityManager em, float3 p, float radius)
        {
            Entity e = Find(em, p, radius);
            if (e == Entity.Null)
            {
                return null;
            }

            string type = em.GetComponentData<Funicular>(e).Type.ToString();
            em.DestroyEntity(e);
            Version++;
            return type;
        }

        /// <summary>A point on the track <paramref name="along"/> metres from the bottom station, on the ground for a street line, on the grade otherwise.</summary>
        public static float3 PointAlong(in Funicular f, float along)
        {
            float t = f.LengthM > 0f ? math.saturate(along / f.LengthM) : 0f;
            float3 p = math.lerp(f.Bottom, f.Top, t);
            FunicularType type = f.TypeInfo;
            if (type != null && type.Street && MapSession.HasMap)
            {
                p.y = MapSession.GroundHeight(p.x, p.z);
            }

            return p;
        }

        /// <summary>Where the cars are at a movement tick.</summary>
        public static FunicularState StateAt(in Funicular f, ulong tick)
        {
            double seconds = tick >= f.OpenedTick ? (tick - f.OpenedTick) / (double)SimConstants.TicksPerSecond : 0;
            return Funiculars.StateAt(f.TypeInfo, f.LengthM, seconds);
        }
    }

    /// <summary>
    /// Funiculars in service: their two stations and the line between them in
    /// the journey planner's network (<see cref="IPeopleMover"/>, so trips
    /// choose them as a leg like any other line, a car leaving each end every
    /// trip from 07:00 to 23:00), the riders and fares of those journeys, and
    /// each service hour's running costs; at midnight the day becomes
    /// yesterday. Everything follows the saved lines and the clock, so it
    /// replays the same.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    public sealed partial class FunicularSystem : SystemBase, IPeopleMover
    {
        const long MsPerHour = 3_600_000;

        uint m_Version = uint.MaxValue;
        int m_Count = -1;
        int m_Hour = -1;
        TransitGraph m_Graph = new TransitGraph();
        readonly Dictionary<int, Entity> m_Lines = new Dictionary<int, Entity>();

        public PeopleMoverKind Kind => PeopleMoverKind.Funicular;

        public TransitGraph Graph
        {
            get
            {
                Keep();
                return m_Graph;
            }
        }

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            Keep();
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            long from = GameCalendar.FloorDiv(clock.PreviousCalendarMs, MsPerHour);
            long to = GameCalendar.FloorDiv(clock.CalendarMs, MsPerHour);
            if (to <= from || m_Lines.Count == 0)
            {
                return;
            }

            // A jump of more than two days (a pace change, a loaded game) books only the last two.
            from = math.max(from, to - 48);
            EntityManager em = EntityManager;
            MunicipalBudget budget = EconomySession.Current?.Budget;
            foreach ((Entity e, Funicular line) in FunicularLines.All(em))
            {
                Funicular f = line;
                FunicularType type = f.TypeInfo;
                if (type == null)
                {
                    continue;
                }

                for (long h = from + 1; h <= to; h++)
                {
                    int finished = (int)(((h - 1) % 24 + 24) % 24);
                    if (Funiculars.InService(finished))
                    {
                        long built = f.CostCents > 0 ? f.CostCents : Funiculars.BuildCostCents(type, new FunicularProfile { LengthM = f.LengthM, RiseM = f.RiseM });
                        long cost = Funiculars.HourCostCents(type, f.LengthM, built);
                        f.CostToday += cost;
                        budget?.Pay(BusService.OperatingCostLine, cost);
                    }

                    if (((h % 24) + 24) % 24 == 0)
                    {
                        f.RidersYesterday = f.RidersToday;
                        f.FaresYesterday = f.FaresToday;
                        f.CostYesterday = f.CostToday;
                        f.RidersToday = 0;
                        f.FaresToday = f.CostToday = 0;
                    }
                }

                em.SetComponentData(e, f);
            }
        }

        /// <summary>Forget what was built from the lines (a game was loaded).</summary>
        public void Invalidate()
        {
            m_Version = uint.MaxValue;
            m_Hour = -1;
        }

        // The graph follows the lines; the headways follow the hour of the day.
        void Keep()
        {
            EntityManager em = EntityManager;
            using EntityQuery lines = em.CreateEntityQuery(ComponentType.ReadOnly<Funicular>());
            int count = lines.CalculateEntityCount();
            if (FunicularLines.Version != m_Version || count != m_Count)
            {
                m_Version = FunicularLines.Version;
                m_Count = count;
                m_Hour = -1;
                Rebuild();
            }

            using EntityQuery query = em.CreateEntityQuery(typeof(SimClock));
            if (!query.TryGetSingleton(out SimClock clock))
            {
                return;
            }

            int hour = (int)(clock.MsOfDay / MsPerHour);
            if (hour == m_Hour)
            {
                return;
            }

            m_Hour = hour;
            foreach (TransitGraph.Line gl in m_Graph.Lines)
            {
                int number = PeopleMovers.NumberOf(gl.Id);
                gl.HeadwaySeconds = 0;
                if (m_Lines.TryGetValue(number, out Entity e) && em.Exists(e))
                {
                    Funicular f = em.GetComponentData<Funicular>(e);
                    gl.HeadwaySeconds = Funiculars.HeadwaySeconds(f.TypeInfo, f.LengthM, hour);
                }
            }
        }

        void Rebuild()
        {
            EntityManager em = EntityManager;
            var g = new TransitGraph();
            m_Lines.Clear();
            foreach ((Entity e, Funicular f) in FunicularLines.All(em))
            {
                FunicularType type = f.TypeInfo;
                if (type == null || f.Number <= 0 || f.Number >= PeopleMovers.LineIdsPerKind || m_Lines.ContainsKey(f.Number))
                {
                    continue;
                }

                long bottom = PeopleMovers.StationKey(PeopleMoverKind.Funicular, f.Number, 0);
                long top = PeopleMovers.StationKey(PeopleMoverKind.Funicular, f.Number, 1);
                g.AddStop(bottom, f.Bottom.x, f.Bottom.z);
                g.AddStop(top, f.Top.x, f.Top.z);
                g.AddLine(Funiculars.GraphLine(PeopleMovers.LineId(PeopleMoverKind.Funicular, f.Number), type, f.LengthM, bottom, top, 0));
                m_Lines[f.Number] = e;
            }

            m_Graph = g;
        }

        public bool Runs(int lineId) =>
            PeopleMovers.KindOf(lineId) == PeopleMoverKind.Funicular && m_Lines.ContainsKey(PeopleMovers.NumberOf(lineId));

        /// <summary>The city runs its funiculars itself: the fares are its income.</summary>
        public void ChargeFare(int lineId, long cents)
        {
            if (cents <= 0 || !m_Lines.TryGetValue(PeopleMovers.NumberOf(lineId), out Entity e) || !EntityManager.Exists(e))
            {
                return;
            }

            Funicular f = EntityManager.GetComponentData<Funicular>(e);
            f.FaresToday += cents;
            EntityManager.SetComponentData(e, f);
            EconomySession.Current?.Budget?.Receive(BusService.FareIncomeLine, cents);
        }

        public void CountRiders(int lineId, int riders)
        {
            if (riders <= 0 || !m_Lines.TryGetValue(PeopleMovers.NumberOf(lineId), out Entity e) || !EntityManager.Exists(e))
            {
                return;
            }

            Funicular f = EntityManager.GetComponentData<Funicular>(e);
            f.RidersToday += riders;
            EntityManager.SetComponentData(e, f);
        }

        /// <summary>The funiculars of a world, or null when it has none.</summary>
        public static FunicularSystem Of(World world) => world?.GetExistingSystemManaged<FunicularSystem>();
    }
}
