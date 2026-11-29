using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Air;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Traffic;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Placing and removing airports (issue #219, docs/AVIATION.md): the
    /// checks against the map and what is built, and the edits, on the
    /// world's <see cref="AirportBook"/>. Called by the commands, so edits
    /// replay the same.
    /// </summary>
    public static class AirportEditor
    {
        /// <summary>The terminal's forecourt needs a road within this many metres.</summary>
        public const float ForecourtReachM = 80f;

        /// <summary>The airports of a world (empty when its system does not run, as in some tests).</summary>
        public static AirportBook Book(EntityManager em) => AirportSystem.Of(em.World)?.Book ?? s_Empty;

        static readonly AirportBook s_Empty = new AirportBook();

        /// <summary>The airport's ground as a rectangle on the map.</summary>
        public static Rect2 Footprint(AirportLayout layout)
        {
            AirportArea a = layout.Area;
            return new Rect2(new float2(a.CentreX, a.CentreZ), new float2(a.ForwardX, a.ForwardZ), new float2(a.HalfWidth, a.HalfLength));
        }

        /// <summary>
        /// Lays out an airport of <paramref name="type"/> with its runway's
        /// middle at <paramref name="centre"/>, on <paramref name="headingDeg"/>,
        /// <paramref name="lengthM"/> long (whole pieces, within the type's
        /// range), the terminal on <paramref name="side"/> (+1 right of the
        /// heading, -1 left), and says why it cannot be built there
        /// (untranslated), or null.
        /// </summary>
        public static string Check(EntityManager em, AirportType type, float2 centre, float headingDeg, float lengthM, int side, bool editor, out AirportLayout layout)
        {
            layout = null;
            if (type == null)
            {
                return Translations.Mark("Unknown airport type.");
            }

            int length = Airports.ClampRunway(type, lengthM);
            var flat = new AirportRunway(centre.x, centre.y, headingDeg, length, type.RunwayWidthM, 0f, 0f);
            var ground = new List<float>();
            int steps = Math.Max(1, (int)Math.Ceiling(length / Airports.SurveyStepM));
            for (int i = 0; i <= steps; i++)
            {
                flat.ToWorld(-length * 0.5f + length * i / (float)steps, 0f, out float x, out float z);
                ground.Add(MapSession.HasMap ? MapSession.GroundHeight(x, z) : 0f);
            }

            string profile = Airports.CheckProfile(type, length, ground);
            if (profile != null)
            {
                return profile;
            }

            (float ea, float eb) = Airports.Grade(ground);
            var runway = new AirportRunway(centre.x, centre.y, headingDeg, length, type.RunwayWidthM, ea, eb);
            layout = new AirportLayout(type, runway, side);
            Rect2 footprint = Footprint(layout);

            if (MapSession.HasMap)
            {
                TerrainMap map = MapSession.Current;
                foreach ((float x, float z) in layout.Area.Corners())
                {
                    if (!map.Definition.Contains(new float2(x, z)))
                    {
                        return Translations.Mark("Outside the map.");
                    }
                }

                // The ground it takes, every 50 m: no water, no protected land.
                AirportArea area = layout.Area;
                for (float a = -area.HalfLength; a <= area.HalfLength + 0.01f; a += 50f)
                {
                    for (float c = -area.HalfWidth; c <= area.HalfWidth + 0.01f; c += 50f)
                    {
                        var p = new float2(area.CentreX + area.ForwardX * a + area.RightX * c, area.CentreZ + area.ForwardZ * a + area.RightZ * c);
                        if (map.IsWater(p))
                        {
                            return Translations.Mark("An airport cannot stand in the water.");
                        }

                        string refusal = ProtectedAreas.BuildingRefusal(map, p, ProtectedBuilding.Transport, editor);
                        if (refusal != null)
                        {
                            return refusal;
                        }
                    }
                }
            }

            foreach (Airport other in Book(em).All)
            {
                AirportLayout o = other.Layout;
                if (o != null && o.Area.Overlaps(layout.Area))
                {
                    return Translations.Mark("Another airport is in the way.");
                }
            }

            if (TransportEditor.OverlapsRoad(em, footprint))
            {
                return Translations.Mark("A road or railway runs through it.");
            }

            if (TransportEditor.OverlapsBuilding(em, footprint))
            {
                return Translations.Mark("Buildings are in the way.");
            }

            if (TransportEditor.OverlapsUtility(em, footprint))
            {
                return Translations.Mark("Something else stands here.");
            }

            foreach ((Entity _, TransportFacility f) in TransportEditor.Facilities(em))
            {
                Core.Transport.TransportFacilityType ft = Core.Transport.TransportCatalog.Type(f.Type.ToString());
                if (ft != null && Rect2.Overlap(footprint, f.Footprint(ft)))
                {
                    return Translations.Mark("Something else stands here.");
                }
            }

            if (HeightRefusal(layout) is string tooTall)
            {
                return tooTall;
            }

            (float fx, float fz) = layout.Forecourt;
            float fy = MapSession.HasMap ? MapSession.GroundHeight(fx, fz) : 0f;
            if (RoadNetworkEditor.FindSegment(em, new float3(fx, fy, fz), ForecourtReachM, out _, TrackNetwork.Road) == Entity.Null)
            {
                return Translations.Mark("The terminal's forecourt, on the side away from the runway, needs a road.");
            }

            return null;
        }

        /// <summary>
        /// Why an airport laid out so may not be built under the height limits
        /// already on the map (issue #573: another airport's cones, a heliport's,
        /// a protected view), with the wording the service tool gives a
        /// building, or null: each of its buildings (the control tower, the
        /// terminal, the fire station, the hangar, the jet bridges) to its
        /// model's height on the lowest ground under it. Its own cones are set
        /// once it is built, round what it has.
        /// </summary>
        public static string HeightRefusal(AirportLayout layout)
        {
            if (layout == null || !MapSession.HasMap || MapSession.Current.HeightLimits.IsEmpty) return null;
            Core.Assets.AssetCatalog catalog = Core.Assets.AssetCatalog.Current;
            if (catalog == null) return null;
            foreach (AirportPiece p in layout.Pieces)
            {
                if (p.OnRunway) continue;
                Core.Assets.AssetDefinition d = catalog.Find(p.AssetId)?.Definition;
                if (d == null || d.WidthMetres <= 0 || d.DepthMetres <= 0 || d.HeightMetres <= 0) continue;
                float yaw = math.radians(p.YawDeg);
                var footprint = new Rect2(new float2(p.X, p.Z), new float2(math.sin(yaw), math.cos(yaw)), new float2((float)d.WidthMetres, (float)d.DepthMetres) * 0.5f);
                if (OverheadStructures.FootprintHeightLimitRefusal(footprint, (float)d.HeightMetres) is string refusal)
                {
                    return refusal;
                }
            }

            return null;
        }

        /// <summary>What building it would cost, cents, or 0 when it cannot be built there.</summary>
        public static long CostCents(EntityManager em, AirportType type, float2 centre, float headingDeg, float lengthM, int side) =>
            Check(em, type, centre, headingDeg, lengthM, side, true, out AirportLayout layout) == null ? Airports.BuildCostCents(type, (int)layout.Runway.LengthM) : 0;

        /// <summary>Builds an airport; null and a reason (untranslated) when it cannot go there.</summary>
        public static Airport Place(EntityManager em, AirportType type, float2 centre, float headingDeg, float lengthM, int side, ulong tick, bool editor, out string reason, out long costCents)
        {
            costCents = 0;
            AirportSystem system = AirportSystem.Of(em.World);
            if (system == null)
            {
                reason = Translations.Mark("No city is open.");
                return null;
            }

            reason = Check(em, type, centre, headingDeg, lengthM, side, editor, out AirportLayout layout);
            if (reason != null)
            {
                return null;
            }

            long cost = Airports.BuildCostCents(type, (int)layout.Runway.LengthM);
            costCents = editor ? 0 : cost;

            // Built over its construction time (#570); the scenario editor's stand ready.
            long opens = long.MinValue;
            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>()))
            {
                if (!editor && type.ConstructionDays > 0 && q.TryGetSingleton(out SimClock clock))
                {
                    opens = clock.DayNumber + OpenSkylines.Core.Setup.ConstructionSpeeds.Days(type.ConstructionDays, OpenSkylines.Core.Setup.GameSetup.Current.ConstructionSpeed);
                }
            }

            return system.Book.Add(new Airport
            {
                TypeId = type.Id,
                Runway = layout.Runway,
                Side = layout.Side,
                CostCents = costCents,
                OpenedTick = tick,
                OpensDay = opens,
            });
        }

        /// <summary>Closes the airport whose ground holds a point (within <paramref name="radius"/>). Returns its type id, or null.</summary>
        public static string Remove(EntityManager em, float2 p, float radius)
        {
            AirportSystem system = AirportSystem.Of(em.World);
            Airport a = system?.Book.FindAt(p.x, p.y, radius);
            if (a == null)
            {
                return null;
            }

            system.Book.Remove(a.Number);
            return a.TypeId;
        }
    }

    /// <summary>
    /// The ports and airports as the external connections read them (issue
    /// #223): the airports from the <see cref="AirportBook"/>, the ports from
    /// whatever reports them (<see cref="Ports"/>, the ports' own
    /// <see cref="ISeaAirSites"/>; none until they do).
    /// </summary>
    public sealed class CitySeaAirSites : ISeaAirSites
    {
        public AirportBook Airports;
        public ISeaAirSites Ports;

        public int Version => unchecked((Airports?.Version ?? 0) * 31 + (Ports?.Version ?? 0));

        public void GetPorts(List<PortSite> into) => Ports?.GetPorts(into);

        public void GetAirports(List<AirportSite> into) => Airports?.GetSites(into);
    }

    /// <summary>
    /// The city's airports (issue #219): keeps the <see cref="AirportBook"/>,
    /// reports the airports to the external connections
    /// (<see cref="CitySeaAirSites"/>) and their runways' obstacle limitation
    /// surfaces to the map's height limits (issue #119), opens them when their
    /// construction time is over, and keeps their upkeep and staff's wages on
    /// the budget as the recurring cost <c>transport.airports</c> (issue #570,
    /// <see cref="AirportCharges"/>).
    /// Saved by <see cref="AirportSaveSection"/>.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    public sealed partial class AirportSystem : SystemBase
    {
        public const string UpkeepId = "transport.airports";

        uint m_Revision = uint.MaxValue;
        int m_Staff = -1;
        MunicipalBudget m_Budget;
        TerrainMap m_Map;
        readonly HashSet<int> m_Limited = new HashSet<int>();

        public AirportBook Book { get; } = new AirportBook();

        public static AirportSystem Of(World world) => world == null || !world.IsCreated ? null : world.GetExistingSystemManaged<AirportSystem>();

        protected override void OnUpdate()
        {
            // Airports open when their construction time is over (#570).
            if (SystemAPI.TryGetSingleton(out SimClock clock)) Book.Advance(clock.DayNumber);
            ReportSites();
            EconomyWorld economy = EconomySession.Current;
            MunicipalBudget budget = economy?.Budget;
            TerrainMap map = MapSession.HasMap ? MapSession.Current : null;
            bool changed = Book.Revision != m_Revision;
            if (changed || map != m_Map)
            {
                SetHeightLimits(map, map != m_Map);
                m_Map = map;
            }

            // Upkeep and the staff's wages (#570), again when the airports or the staff change.
            int staff = economy?.PublicStaff.Version ?? 0;
            if (budget != null && (changed || budget != m_Budget || staff != m_Staff))
            {
                budget.SetRecurring(UpkeepId, Translations.Mark("Airports: upkeep and staff"), AirportCharges.MonthlyCents(Book, economy.PublicStaff.MonthlyWagesCents));
                m_Budget = budget;
                m_Staff = staff;
            }

            m_Revision = Book.Revision;
        }

        /// <summary>Puts the airports into the external connections' sites, beside any ports already there.</summary>
        void ReportSites()
        {
            RoadExternalConnections connections = World.GetExistingSystemManaged<TrafficSystem>()?.ExternalConnections;
            if (connections == null)
            {
                return;
            }

            if (connections.Sites is CitySeaAirSites city)
            {
                city.Airports = Book;
            }
            else
            {
                connections.Sites = new CitySeaAirSites { Airports = Book, Ports = connections.Sites };
            }
        }

        /// <summary>Each airport's runway as an airport cone (issue #119): set for every airport, lifted for closed ones.</summary>
        void SetHeightLimits(TerrainMap map, bool newMap)
        {
            if (map == null)
            {
                m_Limited.Clear();
                return;
            }

            HeightLimitSet limits = map.HeightLimits;
            if (newMap)
            {
                m_Limited.Clear();
            }

            var now = new HashSet<int>();
            foreach (Airport a in Book.All)
            {
                AirportType type = a.Type;
                if (type == null) continue;
                AerodromeClass kind = type.CodeNumber >= 4 && type.PrecisionApproach ? AerodromeClass.International : AerodromeClass.Regional;
                a.Runway.End(0, out float x0, out float z0, out float _);
                a.Runway.End(1, out float x1, out float z1, out float _);
                limits.SetAirport((ulong)a.Number, kind, a.Runway.Elevation, new[] { (x0, z0, x1, z1) });
                now.Add(a.Number);
            }

            foreach (int gone in m_Limited)
            {
                if (!now.Contains(gone)) limits.RemoveAirport((ulong)gone);
            }

            m_Limited.Clear();
            m_Limited.UnionWith(now);
        }

        /// <summary>Look again at everything next update (a loaded game).</summary>
        public void Resync() => m_Revision = uint.MaxValue;
    }

    /// <summary>
    /// Airports in saved games (issue #219, <see cref="AirportBook.Write"/>):
    /// the next number, then each airport's number, type, runway (middle,
    /// heading, length, width, the heights of its ends), side, price and the
    /// tick it opened. The layout and capacity follow from these. A save
    /// without it had no airports.
    /// </summary>
    [SaveSection]
    public sealed class AirportSaveSection : SaveSection
    {
        public override string Id => "transport.airports";
        public override int Version => AirportBook.SaveVersion;

        /// <summary>After the transport facilities (160) and the underground stations (162).</summary>
        public override int Order => 164;

        public override void Write(SaveWriter w)
        {
            (AirportSystem.Of(w.EntityManager.World)?.Book ?? new AirportBook()).Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            AirportSystem system = AirportSystem.Of(r.EntityManager.World);
            (system?.Book ?? new AirportBook()).Read(r.In, r.Version);
            system?.Resync();
        }

        public override void ReadMissing(SaveReader r)
        {
            AirportSystem system = AirportSystem.Of(r.EntityManager.World);
            if (system == null) return;
            system.Book.Clear();
            system.Resync();
        }
    }
}
