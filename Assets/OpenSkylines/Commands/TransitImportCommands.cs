using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using NVector2 = System.Numerics.Vector2;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Opens real lines on the map (issue #186): lines read from the map's GTFS
    /// feeds or OpenStreetMap routes (<see cref="RealLines.LoadFolder"/>) are
    /// fitted to the streets and tracks already built (<see cref="RealLines.Plan"/>):
    /// each stop goes beside the nearest road (a tram stop beside tram track,
    /// a station beside railway track), reusing a stop or station already
    /// there; each line runs from the nearest depot of its kind with room for
    /// it, or from a new one placed near its first or last stop; then it gets
    /// its shape, the first vehicle of its mode, its colour and its headways.
    /// A line that cannot run (a stop or depot that will not go anywhere, no
    /// path between its stops) is left out, with its reason counted.
    ///
    /// Like the streets it runs on, it is the existing city: placed as the
    /// scenario editor places, at no cost and without a vote. The lines and
    /// stops are ordinary ones, saved as any others; a line keeps the game's
    /// number, not its real one.
    /// </summary>
    public sealed class ImportTransitLinesCommand : ISimCommand, IGovernedCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Given("Lines", Lines);

        public readonly IReadOnlyList<RealLine> Lines;

        /// <summary>Lines opened and refused; stops and depots placed; what planning left out.</summary>
        public int Opened { get; private set; }
        public int Refused { get; private set; }
        public int StopsPlaced { get; private set; }
        public int DepotsPlaced { get; private set; }
        public RealLinePlan Plan { get; private set; }

        /// <summary>Why lines were refused, each reason once, untranslated (marked).</summary>
        public readonly List<string> Reasons = new List<string>();

        public string Permission => Permissions.TransportLines;

        /// <summary>Posts what it did as a notification (asked for from the console; the city import posts its own).</summary>
        public bool Notify;

        /// <summary>How far a stop may be from a road (a station from railway track) to be placed, metres.</summary>
        public const float RoadReach = 60f, TrackReach = 150f;

        public ImportTransitLinesCommand(IReadOnlyList<RealLine> lines) => Lines = lines ?? new List<RealLine>();

        /// <summary>The real lines of a map's folder, projected onto it; empty when the map is not of a real place or has none.</summary>
        public static List<RealLine> LoadForMap(string folder, in MapDefinition map) =>
            string.IsNullOrEmpty(folder) || !map.IsGeographic ? new List<RealLine>() : RealLines.LoadFolder(folder, map.CentreLatitude, map.CentreLongitude);

        /// <summary>Queues the open map's real lines (the <c>transit import</c> console command). Returns the command, or null when the map has none.</summary>
        public static ImportTransitLinesCommand EnqueueFromMap()
        {
            if (!MapSession.HasMap) return null;
            List<RealLine> lines = LoadForMap(MapSession.Folder, MapSession.Current.Definition);
            if (lines.Count == 0) return null;
            var command = new ImportTransitLinesCommand(lines) { Notify = true };
            CommandQueue.EnqueueFromRules(command);
            return command;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!MapSession.HasMap) return;
            float2 min = MapSession.Current.Definition.Min, max = MapSession.Current.Definition.Max;
            EntityManager em = entityManager;
            Plan = RealLines.Plan(Lines, new NVector2(min.x + 1f, min.y + 1f), new NVector2(max.x - 1f, max.y - 1f), (p, mode) => Snap(em, p, mode));
            foreach (PlannedLine planned in Plan.Lines)
            {
                string reason = Open(em, planned);
                if (reason == null)
                {
                    Opened++;
                    continue;
                }

                Refused++;
                if (!Reasons.Contains(reason)) Reasons.Add(reason);
            }

            if (Notify)
            {
                string body = Translations.T("{0} public transport lines opened, {1} could not run.", Opened, Refused);
                if (Reasons.Count > 0) body += " " + string.Join(" ", Reasons.ConvertAll(r => Translations.T(r)));
                NotificationFeed.Post(RulesCommandUtil.CalendarMs(entityManager), NotificationArea.Planning, Importance.Notable,
                    Translations.T("Real public transport lines"), body, source: "import");
            }
        }

        static bool Rail(TransitMode mode) => TrainRoutes.KindOf(mode) != null;

        static float3 At(NVector2 p) => new float3(p.X, 0f, p.Y);

        /// <summary>
        /// Where a stop of a mode can go for a real stop at p: a few metres from
        /// the nearest road (with tram track, for trams) or railway, on p's
        /// side, so the stop tool puts it beside it; null when there is none near.
        /// </summary>
        static NVector2? Snap(EntityManager em, NVector2 p, TransitMode mode)
        {
            bool rail = Rail(mode);
            float3 point = At(p);
            float t;
            Entity segment = rail
                ? RoadNetworkEditor.FindSegment(em, point, TrackReach, out t, TrackNetwork.Rail)
                : RoadNetworkEditor.FindSegment(em, point, RoadReach, out t);
            if (segment == Entity.Null) return null;
            if (!rail && TransportEditor.IsRailway(em, segment)) return null;
            if (mode == TransitMode.Tram && !TransportEditor.HasTramTrack(em, segment)) return null;
            float3 on = em.GetComponentData<RoadSegment>(segment).Curve.Position(t);
            float2 away = point.xz - on.xz;
            float d = math.length(away);
            float2 side = d > 0.01f ? away / d : new float2(0f, 1f);
            float2 xz = on.xz + side * math.min(math.max(d, 1f), rail ? 20f : 8f);
            return new NVector2(xz.x, xz.y);
        }

        string Open(EntityManager em, PlannedLine planned)
        {
            TransitMode mode = planned.Line.Mode;
            bool rail = Rail(mode);
            TransportFacilityKind stopKind = rail ? TransportFacilityKind.RailStation : TransportFacilityKind.BusStop;
            float share = RealLines.ShareRadius(mode);
            var stops = new List<float3>();
            TransitVehicleType firstTrain = rail ? TransitVehicleCatalog.DefaultFor(mode) : null;
            foreach (NVector2 p in planned.Stops)
            {
                // A station its trains do not fit is passed over (#209): a longer one goes beside it.
                Entity stop = TransportEditor.FindFacility(em, At(p), share, t => t.Kind == stopKind && (!rail || RailStations.Fits(t, firstTrain)));
                if (stop != Entity.Null && mode == TransitMode.Tram && !TransportEditor.BesideTramTrack(em, stop)) stop = Entity.Null;
                if (stop == Entity.Null) stop = PlaceStop(em, p, rail, mode);
                if (stop == Entity.Null) continue;
                float3 at = em.GetComponentData<TransportFacility>(stop).Position;
                if (stops.Count == 0 || math.distance(stops[stops.Count - 1], at) > 0.5f) stops.Add(at);
            }

            if (stops.Count < 2) return Translations.Mark("Its stops could not be placed.");

            TransportFacilityKind depotKind = rail ? TransportFacilityKind.RailDepot : mode == TransitMode.Tram ? TransportFacilityKind.TramDepot : TransportFacilityKind.BusDepot;
            int vehicles = planned.Vehicles;
            bool newDepot = false;
            Entity depot = NearestDepot(em, depotKind, stops[0], vehicles);
            if (depot == Entity.Null)
            {
                depot = PlaceDepot(em, depotKind, stops[0]);
                if (depot == Entity.Null) depot = PlaceDepot(em, depotKind, stops[stops.Count - 1]);
                if (depot == Entity.Null) return Translations.Mark("There was no room for its depot.");
                newDepot = true;
                DepotsPlaced++;
            }

            float3 depotAt = em.GetComponentData<TransportFacility>(depot).Position;
            vehicles = math.clamp(vehicles, 1, math.max(1, TransportEditor.FreeBays(em, depot)));
            // Its own kind of line (metro, intercity...) first; else whatever its depot runs.
            Entity line = TransportEditor.AddLine(em, depotAt, stops, vehicles, 0.5f, true, out string reason, mode);
            if (line == Entity.Null) line = TransportEditor.AddLine(em, depotAt, stops, vehicles, 0.5f, true, out reason);
            if (line == Entity.Null)
            {
                if (newDepot)
                {
                    TransportEditor.Remove(em, depotAt, 0.5f);
                    DepotsPlaced--;
                }

                return reason ?? Translations.Mark("The line could not open.");
            }

            int number = em.GetComponentData<BusLine>(line).Number;
            RealLine real = planned.Line;

            // Each setting on its own: one the line cannot take (a vehicle not made yet, a two-way line with a
            // stop it cannot turn at) leaves the others.
            if (real.Shape != LineShape.Loop) TransportEditor.SetLineService(em, number, real.Shape, null, null, null, null, null);
            TransitVehicleType current = TransitVehicleCatalog.Type(em.GetComponentData<BusLine>(line).VehicleType.ToString());
            if (current == null || current.Mode != mode)
            {
                TransitVehicleType wanted = TransitVehicleCatalog.DefaultFor(mode);
                if (wanted != null) TransportEditor.SetLineService(em, number, null, wanted.Id, null, null, null, null);
            }

            int peak = real.PeakMinutes > 0 ? real.PeakMinutes : real.OffPeakMinutes;
            int offPeak = real.OffPeakMinutes > 0 ? real.OffPeakMinutes : real.PeakMinutes;
            int? colour = real.Colour > 0 ? real.Colour : (int?)null;
            if (peak > 0 || colour != null)
            {
                TransportEditor.SetLineService(em, number, null, null, null, peak > 0 ? peak : (int?)null, offPeak > 0 ? offPeak : (int?)null, colour);
            }

            return null;
        }

        Entity PlaceStop(EntityManager em, NVector2 p, bool rail, TransitMode mode)
        {
            Entity placed;
            if (rail)
            {
                TransportFacilityType type = RailStations.ForMode(mode); // long enough for the line's trains (#209)
                if (type == null || !TransportEditor.BesideNearestRoad(em, type, At(p), TrackReach, out float3 position, out float yaw)) return Entity.Null;
                placed = TransportEditor.Place(em, type, position, yaw, 0, true, out _, out _);
            }
            else
            {
                // Place snaps a stop beside the road itself.
                placed = TransportEditor.Place(em, TransportCatalog.Type("bus.stop"), At(p), 0f, 0, true, out _, out _);
            }

            if (placed != Entity.Null) StopsPlaced++;
            return placed;
        }

        /// <summary>The depot of a kind nearest a point with room for the line's vehicles (at least one when none has room for all).</summary>
        static Entity NearestDepot(EntityManager em, TransportFacilityKind kind, float3 near, int vehicles)
        {
            Entity best = Entity.Null;
            float bestDistance = float.MaxValue;
            foreach ((Entity e, TransportFacility f) in TransportEditor.Facilities(em))
            {
                TransportFacilityType type = TransportCatalog.Type(f.Type.ToString());
                if (type == null || type.Kind != kind || TransportEditor.FreeBays(em, e) < vehicles) continue;
                float d = math.distance(f.Position.xz, near.xz);
                if (d < bestDistance)
                {
                    best = e;
                    bestDistance = d;
                }
            }

            return best;
        }

        /// <summary>A new depot near a stop: tried in rings further and further out, the first place it fits.</summary>
        static Entity PlaceDepot(EntityManager em, TransportFacilityKind kind, float3 near)
        {
            string id = kind switch
            {
                TransportFacilityKind.RailDepot => "rail.depot",
                TransportFacilityKind.TramDepot => "tram.depot",
                _ => "bus.depot",
            };
            TransportFacilityType type = TransportCatalog.Type(id);
            if (type == null) return Entity.Null;
            float reach = kind == TransportFacilityKind.RailDepot ? TrackReach : RoadReach;
            foreach (float radius in new[] { 60f, 120f, 240f, 480f })
            {
                for (int k = 0; k < 8; k++)
                {
                    float angle = k * math.PI / 4f;
                    float3 p = near + new float3(math.cos(angle), 0f, math.sin(angle)) * radius;
                    if (!TransportEditor.BesideNearestRoad(em, type, p, reach, out float3 position, out float yaw)) continue;
                    Entity placed = TransportEditor.Place(em, type, position, yaw, 0, true, out _, out _);
                    if (placed != Entity.Null) return placed;
                }
            }

            return Entity.Null;
        }
    }
}
