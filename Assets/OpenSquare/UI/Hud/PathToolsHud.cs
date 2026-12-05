using System.Collections.Generic;
using System.Linq;
using OpenSquare.Commands;
using OpenSquare.Core;
using OpenSquare.Core.Air;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Farming;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Networks;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Transit;
using OpenSquare.Core.Transport;
using OpenSquare.Presentation.Tools;
using OpenSquare.Simulation.Transport;
using OpenSquare.Simulation.Utilities;
using OpenSquare.Simulation.Zoning;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.UI
{
    /// <summary>
    /// Click tools for what only the console built before (issue #569), all
    /// on one <see cref="PathTool"/>: monorails and street lifts with the
    /// public transport tools, airports' runways, oil pipelines with the gas
    /// tools, irrigation canals with the water tools, and walls, levees,
    /// quays and canals in a menu of their own. Each spec checks and prices
    /// its points with the same code as its console command and builds with
    /// the same command. In the current HUD's registry; the M12 redesign
    /// places them in the dock (#461, #419).
    /// </summary>
    public static partial class PathToolsHud
    {
        static string Money(long cents) => DisplayUnits.Money(cents / 100.0);

        static bool Editor => GameSession.IsScenarioEditor;

        static float2[] Line(IReadOnlyList<float3> points) => points.Select(p => p.xz).ToArray();

        public static void Register(PathTool tool)
        {
            if (tool == null)
            {
                return;
            }

            HudTool PathHudTool(PathToolSpec spec, string group, int order, [Localised] string name, IconKind icon, string feature, int firstYear = 0) => new HudTool
            {
                Id = spec.Id, Group = group, Order = order, Name = name, Icon = icon, Feature = feature,
                Refusal = firstYear > 0 ? () => TransportHud.EraRefusal(firstYear) : (System.Func<string>)null,
                IsActive = () => tool.Is(spec.Id),
                Toggle = () =>
                {
                    if (tool.Is(spec.Id)) tool.Leave();
                    else tool.Select(spec);
                },
                Hint = () => tool.Hint(),
            };

            void AddPathTool(PathToolSpec spec, string group, int order, [Localised] string name, IconKind icon, string feature = null) =>
                HudRegistry.Register(PathHudTool(spec, group, order, name, icon, feature));

            string buses = Translations.Mark("Buses");
            // One tool per catalogue type (#610): funiculars (#611) between their two stations, monorails,
            // street lifts, airports and, from pad to pad, helicopter lines (#425).
            foreach (FunicularType t in Funiculars.Types)
            {
                TransportHud.List(TransportGroups.Of(t), PathHudTool(Funicular(t.Id), buses, 41, t.Name, IconKind.Mountain, null, t.FirstYear));
            }

            foreach (MonorailType t in MonorailCatalog.Types)
            {
                TransportHud.List(TransportGroups.Of(t), PathHudTool(Monorail(t.Id), buses, 42, t.Name, IconKind.Train, MonorailEditor.Feature, t.FirstYear));
            }

            foreach (StreetLiftType t in StreetLifts.Types)
            {
                TransportHud.List(TransportGroups.Of(t), PathHudTool(Lift(t.Id), buses, 43, t.Name, IconKind.Raise, null, t.FirstYear));
            }

            foreach (AirportType t in Airports.Types)
            {
                TransportHud.List(TransportGroups.Of(t), PathHudTool(Airport(t.Id), buses, 44, t.Name, IconKind.Departures, null));
            }

            foreach (HelicopterServiceType t in TransportContent.Current.Helicopters.All)
            {
                TransportHud.List(TransportGroups.Of(t), PathHudTool(HeliLine(t.Id), buses, 45, t.Name, IconKind.Departures, null, t.FirstYear));
            }

            AddPathTool(RemoveFunicular(), buses, 41, "Take up a funicular", IconKind.Remove);
            // Robotaxi service areas (#423): draw, paint or erase where the operator picks up and drops off, or give it the whole municipality.
            AddPathTool(RobotaxiPolygon(), buses, 46, "Robotaxi service area: draw", IconKind.DrawArea);
            AddPathTool(RobotaxiBrush(true), buses, 46, "Robotaxi service area: paint", IconKind.Paint);
            AddPathTool(RobotaxiBrush(false), buses, 46, "Robotaxi service area: erase", IconKind.Remove);
            AddPathTool(RobotaxiWhole(), buses, 46, "Robotaxi service area: whole municipality", IconKind.District);
            RobotaxiOptions(buses);
            // Flight corridors (#425): lines over the town the helicopters may follow over its dense parts.
            AddPathTool(HeliCorridor(), buses, 45, "Helicopter flight corridor", IconKind.Departures);
            AddPathTool(RemoveHeliCorridor(), buses, 45, "Remove a helicopter flight corridor", IconKind.Remove);
            AddPathTool(RemoveMonorail(), buses, 45, "Take down a monorail", IconKind.Remove, MonorailEditor.Feature);
            AddPathTool(RemoveLift(), buses, 45, "Take down a street lift", IconKind.Remove);
            AddPathTool(CloseAirport(), buses, 45, "Close an airport", IconKind.Remove);
            AirportOptions(buses);

            string gas = Translations.Mark("Gas");
            // Their diameters are in the tool's hint, in the player's units (#776).
            AddPathTool(Pipeline("oil.crude_300"), gas, 60, "Crude oil pipeline", IconKind.Gas);
            AddPathTool(Pipeline("oil.crude_600"), gas, 60, "Large crude oil pipeline", IconKind.Gas);
            AddPathTool(Pipeline("oil.products_250"), gas, 60, "Oil products pipeline", IconKind.Gas);
            AddPathTool(RemovePipeline(), gas, 61, "Take out an oil pipeline", IconKind.Remove);

            AddPathTool(Irrigation(), Translations.Mark("Water"), 32, "Irrigation canal", IconKind.Water);
            AddPathTool(RemoveIrrigation(), Translations.Mark("Water"), 33, "Remove an irrigation canal", IconKind.Remove);

            string waterworks = Translations.Mark("Walls and canals");
            HudRegistry.Register(new HudMenu { Group = waterworks, Name = "Walls and canals", Icon = IconKind.Water });
            AddPathTool(Wall(WallKind.FloodWall), waterworks, 70, "Flood wall", IconKind.Building);
            AddPathTool(Wall(WallKind.Levee), waterworks, 70, "Levee", IconKind.Mountain);
            AddPathTool(Wall(WallKind.Retaining), waterworks, 70, "Retaining wall", IconKind.Building);
            AddPathTool(Wall(WallKind.Quay), waterworks, 70, "Quay", IconKind.Water);
            AddPathTool(Canal(CanalUse.Navigation), waterworks, 71, "Navigation canal", IconKind.Water);
            AddPathTool(Canal(CanalUse.Drainage), waterworks, 71, "Drainage channel", IconKind.StormDrain);
            AddPathTool(Canal(CanalUse.MillRace), waterworks, 71, "Mill race: water led to a mill", IconKind.Water);
            AddPathTool(Canal(CanalUse.StormChannel), waterworks, 71, "Storm channel: also carries floodwater", IconKind.StormDrain);
            AddPathTool(ReshapeCanal(), waterworks, 71, "Reshape a canal: its width and depth at a point", IconKind.Ruler);
            AddPathTool(AddGate(), waterworks, 72, "Add a flood gate to a wall", IconKind.Link);
            AddPathTool(SwitchGates(), waterworks, 72, "Open or close a wall's gates", IconKind.Link);
            AddPathTool(RepairWall(), waterworks, 72, "Repair a breached wall", IconKind.Construction);
            AddPathTool(RemoveWall(), waterworks, 73, "Remove a wall, levee or quay", IconKind.Remove);
            AddPathTool(RemoveCanal(), waterworks, 73, "Remove a canal", IconKind.Remove);
            WaterworksOptions(waterworks);

            // A second deck on a bridge or tunnel (issue #34), in the road tool's cross-section.
            AddPathTool(Deck(Core.Roads.Bridges.StructureLevel.Beside, false), "Roads", 20, "Second deck: beside, on the right", IconKind.RoadModule);
            AddPathTool(Deck(Core.Roads.Bridges.StructureLevel.Beside, true), "Roads", 20, "Second deck: beside, on the left", IconKind.RoadModule);
            AddPathTool(Deck(Core.Roads.Bridges.StructureLevel.Below, false), "Roads", 20, "Second deck: below", IconKind.Lower);
            AddPathTool(Deck(Core.Roads.Bridges.StructureLevel.Above, false), "Roads", 20, "Second deck: above", IconKind.Raise);
        }

        // ---------- Public transport ----------

        /// <summary>How near a click must be to a pad's middle to pick it, metres.</summary>
        const float PadPickMetres = 60f;

        static HeliAirspace s_Airspace;
        static float s_AirspaceAt = float.NegativeInfinity;

        /// <summary>The town as helicopters see it for the line tool's preview (#425), built again every few seconds (the command plans afresh).</summary>
        static HeliAirspace Airspace(EntityManager em)
        {
            if (s_Airspace == null || UnityEngine.Time.unscaledTime - s_AirspaceAt > 5f)
            {
                s_Airspace = HeliShuttleSystem.BuildAirspace(em);
                s_AirspaceAt = UnityEngine.Time.unscaledTime;
            }

            return s_Airspace;
        }

        static PathToolSpec HeliLine(string typeId) => new PathToolSpec
        {
            Id = "transport." + typeId,
            MaxPoints = 2,
            HalfWidth = 2f,
            Instructions = Translations.Mark("Click the pad it leaves from, then the pad it flies to: a heliport, a rooftop helipad or the airport."),
            Check = (em, points, _) =>
            {
                HeliShuttleSystem system = HeliShuttleSystem.Of(em.World);
                HelicopterServiceType type = OpenSquare.Core.Transport.TransportContent.Current.Helicopters.Find(typeId);
                if (system == null || type == null) return (Translations.Mark("This kind of helicopter service is not in the loaded content."), null);
                if (points.Count == 0 || !system.NearestPad(em, points[0].x, points[0].z, PadPickMetres, out HeliPad from)) return (Translations.Mark("Click on a helipad."), null);
                if (points.Count < 2) return (null, null);
                if (!system.NearestPad(em, points[1].x, points[1].z, PadPickMetres, out HeliPad to)) return (Translations.Mark("Click on a helipad."), null);
                string reason = HeliShuttles.Refusal(from, to, type);
                if (reason != null) return (reason, null);
                // The way it would fly over the town (#425), shown on the map by the overlay.
                HeliRoute route = HeliCorridors.Plan(Airspace(em), from, to, TransitRules.Current.Helicopters);
                if (!route.Ok) return (route.Refusal, null);
                if (route.Km > type.RangeKm) return (Translations.Mark("The pads are beyond the craft's range."), null);
                double km = route.Km;
                string quote = Translations.T("{0}, up to {1} flights a day each way, {2} a seat.", DisplayUnits.Kilometres(km * 1000.0, "0.0"),
                    type.DeparturesPerDay, Money(type.FareCents(km)));
                if (route.ViaCorridor) quote += " " + Translations.T("Round the dense town along a corridor.");
                else if (route.High) quote += " " + Translations.T("Over the dense town at {0}, {1} minutes longer.", DisplayUnits.Height(route.CruiseM), (int)math.ceil(route.ExtraMinutes));
                return (null, quote);
            },
            Overlay = (em, points) =>
            {
                HeliShuttleSystem system = HeliShuttleSystem.Of(em.World);
                if (system == null || points.Count < 2 || !system.NearestPad(em, points[0].x, points[0].z, PadPickMetres, out HeliPad from)
                    || !system.NearestPad(em, points[1].x, points[1].z, PadPickMetres, out HeliPad to) || from.Id == to.Id)
                {
                    return null;
                }

                HeliRoute route = HeliCorridors.Plan(Airspace(em), from, to, TransitRules.Current.Helicopters);
                var segments = new List<(float2, float2)>(CorridorSegments(em));
                for (int i = 1; i < route.Points.Count; i++)
                {
                    segments.Add((new float2(route.Points[i - 1].x, route.Points[i - 1].z), new float2(route.Points[i].x, route.Points[i].z)));
                }

                return segments;
            },
            OverlayHalfWidth = 6f,
            Make = (points, _) =>
            {
                EntityManager em = World.DefaultGameObjectInjectionWorld.EntityManager;
                HeliShuttleSystem system = HeliShuttleSystem.Of(em.World);
                long a = system != null && system.NearestPad(em, points[0].x, points[0].z, PadPickMetres, out HeliPad from) ? from.Id : 0;
                long b = system != null && points.Count > 1 && system.NearestPad(em, points[1].x, points[1].z, PadPickMetres, out HeliPad to) ? to.Id : 0;
                return new AddHeliLineCommand(typeId, a, b);
            },
            Result = c => c is AddHeliLineCommand add && (add.Number > 0 || add.Reason != null)
                ? add.Reason != null ? Translations.T(add.Reason) : Translations.T("Helicopter line {0} is open.", add.Number)
                : null,
        };

        /// <summary>The flight corridors the player drew (#425), as segments for the overlay.</summary>
        static List<(float2 a, float2 b)> CorridorSegments(EntityManager em)
        {
            var segments = new List<(float2, float2)>();
            HeliShuttleSystem system = HeliShuttleSystem.Of(em.World);
            if (system == null) return segments;
            foreach (KeyValuePair<int, List<(float x, float z)>> c in system.Lines.Corridors.All)
            {
                for (int i = 1; i < c.Value.Count; i++) segments.Add((new float2(c.Value[i - 1].x, c.Value[i - 1].z), new float2(c.Value[i].x, c.Value[i].z)));
            }

            return segments;
        }

        static PathToolSpec HeliCorridor() => new PathToolSpec
        {
            Id = "transport.heli.corridor",
            MaxPoints = HeliCorridorSet.MaxPoints,
            HalfWidth = 4f,
            Instructions = Translations.Mark("Click a flight corridor's line over the town, point by point; Enter draws it. Helicopter lines may follow it over the dense town."),
            Check = (em, points, _) =>
            {
                float metres = 0f;
                for (int i = 1; i < points.Count; i++) metres += math.distance(points[i - 1].xz, points[i].xz);
                if (metres < HeliCorridorSet.MinLengthM) return (Translations.T("A flight corridor is at least {0} long.", DisplayUnits.Length(HeliCorridorSet.MinLengthM)), null);
                return (null, Translations.T("A corridor {0} long.", DisplayUnits.Length(metres)));
            },
            Make = (points, _) => new AddHeliCorridorCommand(Line(points)),
            Result = c => c is AddHeliCorridorCommand add && (add.Number > 0 || add.Reason != null)
                ? add.Reason != null ? Translations.T(add.Reason) : Translations.T("Flight corridor {0} is drawn.", add.Number)
                : null,
            Overlay = (em, _) => CorridorSegments(em),
        };

        static PathToolSpec RemoveHeliCorridor() => new PathToolSpec
        {
            Id = "transport.heli.corridor.remove",
            HalfWidth = 4f,
            Instructions = Translations.Mark("Click a flight corridor to take it away."),
            Pick = (em, at) =>
            {
                HeliShuttleSystem system = HeliShuttleSystem.Of(em.World);
                int n = system?.Lines.Corridors.Nearest(at.x, at.z, 100f) ?? 0;
                if (n == 0) return (null, null);
                return (Translations.T("Take away flight corridor {0}.", n), new RemoveHeliCorridorCommand(n));
            },
            Result = c => c is RemoveHeliCorridorCommand rm && rm.Removed ? Translations.T("Flight corridor {0} is taken away.", rm.Number) : null,
            Overlay = (em, _) => CorridorSegments(em),
        };

        static PathToolSpec Funicular(string typeId) => new PathToolSpec
        {
            Id = "transport." + typeId,
            MaxPoints = 2,
            HalfWidth = FunicularLines.ClearHalfWidthM,
            Instructions = Translations.Mark("Click one station, then the other: the lower becomes the bottom station. The track runs straight between them."),
            Check = (em, points, _) =>
            {
                FunicularType type = Funiculars.Type(typeId);
                if (type == null) return (Translations.Mark("This kind of funicular is not in the loaded content."), null);
                string reason = FunicularLines.Check(em, type, points[0], points[1], Editor, out FunicularProfile p, out float3 _, out float3 _);
                if (reason != null) return (reason, null);
                return (null, Translations.T("{0} of track climbing {1}, {2} % on average, {3} riders an hour, {4}.",
                    DisplayUnits.Length(p.LengthM), DisplayUnits.Height(p.RiseM), DisplayUnits.Number(p.AverageGradientPct, "0.#"),
                    Funiculars.CapacityPerHour(type, p.LengthM), Money(Funiculars.BuildCostCents(type, p))));
            },
            Make = (points, _) => new PlaceFunicularCommand(typeId, points[0], points[1]),
            Result = c => c is PlaceFunicularCommand place && (place.Placed != Entity.Null || place.Reason != null)
                ? place.Reason != null ? Translations.T(place.Reason) : Translations.T("The funicular is open.") + Cost(place.CostCents)
                : null,
        };

        static PathToolSpec Monorail(string typeId) => new PathToolSpec
        {
            Id = "transport." + typeId,
            Bends = true,
            HalfWidth = 1.5f,
            Instructions = Translations.Mark("Click the stations in order; Shift-click for a bend that is not a station. Enter builds the line; right click takes a point back."),
            Check = (em, points, stops) =>
            {
                MonorailType type = MonorailCatalog.Type(typeId);
                if (type == null) return (Translations.Mark("This kind of monorail is not in the loaded content."), null);
                string reason = MonorailEditor.Check(em, type, points, stops, Editor, out MonorailLayout layout);
                if (reason != null) return (reason, null);
                double cycle = Monorails.CycleSeconds(type, layout.SectionMetres);
                int trains = Monorails.DefaultTrains(type, cycle);
                return (null, Translations.T("{0} of beam, {1} stations, {2} trains, {3}.", DisplayUnits.Length(layout.BeamMetres), layout.Stations, trains,
                    Money(layout.BuildCents(type, trains))));
            },
            Make = (points, stops) => new AddMonorailLineCommand(typeId, points, stops),
            Result = c => c is AddMonorailLineCommand add && (add.Line != Entity.Null || add.Reason != null)
                ? add.Reason != null ? Translations.T(add.Reason) : Translations.T("Monorail {0} is open.", add.Number) + Cost(add.CostCents)
                : null,
        };

        static PathToolSpec Lift(string typeId) => new PathToolSpec
        {
            Id = "transport." + typeId,
            MaxPoints = 2,
            HalfWidth = 1.5f,
            Instructions = Translations.Mark("Click the two streets it links, one below and one above: the shaft rises from the lower, the footbridge lands on the upper."),
            Check = (em, points, _) =>
            {
                StreetLiftType type = StreetLifts.Type(typeId);
                if (type == null) return (Translations.Mark("This kind of street lift is not in the loaded content."), null);
                string reason = StreetLiftEditor.Check(em, type, points[0], points[1]);
                if (reason != null) return (reason, null);
                (float3 bottom, float3 top) = StreetLiftEditor.Ends(points[0], points[1]);
                return (null, Translations.T("{0} up, {1} of footbridge, {2}.", DisplayUnits.Height(top.y - bottom.y), DisplayUnits.Length(math.distance(bottom.xz, top.xz)),
                    Money(StreetLiftEditor.CostCents(type, points[0], points[1]))));
            },
            Make = (points, _) => new PlaceStreetLiftCommand(typeId, points[0], points[1]),
            Result = c => c is PlaceStreetLiftCommand lift && (lift.Placed != Entity.Null || lift.Reason != null)
                ? lift.Reason != null ? Translations.T(lift.Reason) : Translations.T("The street lift is built.") + Cost(lift.CostCents)
                : null,
        };

        /// <summary>The runway's middle, heading (degrees clockwise from north) and length from its two ends.</summary>
        static (float2 centre, float heading, float length) Runway(IReadOnlyList<float3> points)
        {
            float2 a = points[0].xz, b = points[1].xz;
            float2 d = b - a;
            float heading = math.degrees(math.atan2(d.x, d.y));
            if (heading < 0f) heading += 360f;
            return ((a + b) * 0.5f, heading, math.length(d));
        }

        static PathToolSpec Airport(string typeId) => new PathToolSpec
        {
            Id = "transport." + typeId,
            MaxPoints = 2,
            HalfWidth = 22f,
            Instructions = Translations.Mark("Click the two ends of the runway: its length and heading follow and the ground is levelled under it. The submenu says which side of it the terminal goes."),
            Check = (em, points, _) =>
            {
                AirportType type = Airports.Type(typeId);
                if (type == null) return (Translations.Mark("This kind of airport is not in the loaded content."), null);
                (float2 centre, float heading, float length) = Runway(points);
                string reason = AirportEditor.Check(em, type, centre, heading, length, s_AirportSide, Editor, out AirportLayout layout);
                if (reason != null) return (reason, null);
                return (null, Translations.T("Runway {0}, {1}, {2} stands, {3}.", layout.Runway.Name, DisplayUnits.Height(layout.Runway.LengthM), type.Stands,
                    Money(Airports.BuildCostCents(type, (int)layout.Runway.LengthM))));
            },
            Make = (points, _) =>
            {
                (float2 centre, float heading, float length) = Runway(points);
                return new PlaceAirportCommand(typeId, centre, heading, length, s_AirportSide);
            },
            Result = c => c is PlaceAirportCommand place && (place.Placed != 0 || place.Reason != null)
                ? place.Reason != null ? Translations.T(place.Reason) : Translations.T("The airport is built.") + Cost(place.CostCents)
                : null,
        };

        // ---------- Pipelines and water ----------

        static PathToolSpec Pipeline(string typeId) => new PathToolSpec
        {
            Id = "economy." + typeId,
            MaxPoints = 2,
            HalfWidth = 1f,
            Instructions = Translations.Mark("Click the two ends of the pipeline: an end within {0} of another pipeline's joins it, and one at the map's edge connects to the outside. The oil companies build and pay for it."),
            InstructionValues = () => new object[] { DisplayUnits.Length(25) },
            Check = (em, points, _) =>
            {
                PipelineType type = OilPipelines.Type(typeId);
                if (type == null) return (Translations.Mark("There is no such kind of pipeline."), null);
                if (MapSession.HasMap && (!OnMap(points[0].xz) || !OnMap(points[1].xz)))
                {
                    return (Translations.Mark("That is off the map."), null);
                }

                float length = math.distance(points[0].xz, points[1].xz);
                if (length < OilPipelines.MinLengthM) return (Translations.T("A pipeline needs its ends at least {0} apart.", DisplayUnits.Length(OilPipelines.MinLengthM)), null);
                return (null, Translations.T("{0}: {1}, up to {2} a day.", type.Label, DisplayUnits.Length(length), DisplayUnits.Mass(type.CapacityKgPerDay / 1000.0, "#,0")));
            },
            Make = (points, _) => new BuildOilPipelineCommand(typeId, points[0].xz, points[1].xz),
            Result = c => c is BuildOilPipelineCommand build && (build.Built != null || build.Reason != null)
                ? build.Reason != null ? Translations.T(build.Reason) : Translations.T("Pipeline {0} is laid.", build.Built.Id)
                : null,
        };

        /// <summary>An outlet at a dam when the first point is at one, else an intake on a river at it.</summary>
        static (IrrigationSource source, int dam, float2[] canal) Scheme(IReadOnlyList<float3> points)
        {
            Dam dam = ReservoirWaterSession.DamAt(points[0].xz, 150f);
            if (dam != null)
            {
                return (IrrigationSource.Reservoir, dam.Id, points.Skip(1).Select(p => p.xz).ToArray());
            }

            return (IrrigationSource.River, 0, Line(points));
        }

        static PathToolSpec Irrigation() => new PathToolSpec
        {
            Id = "water.irrigation",
            HalfWidth = 1.5f,
            Instructions = Translations.Mark("Click the start, at a dam or on a river, then the canal's course; Enter builds it. Farm fields within {0} of it are watered."),
            InstructionValues = () => new object[] { DisplayUnits.Length(300) },
            Check = (em, points, _) =>
            {
                (IrrigationSource source, int dam, float2[] canal) = Scheme(points);
                IrrigationScheme planned = IrrigationSession.Plan(source, dam, canal, 0f, out string reason);
                if (reason != null) return (reason, null);
                return (null, Translations.T("{0} of canal, {1}.", DisplayUnits.Length(planned.LengthM), Money(planned.CostCents)));
            },
            Make = (points, _) =>
            {
                (IrrigationSource source, int dam, float2[] canal) = Scheme(points);
                return new BuildIrrigationCommand(source, dam, canal);
            },
            Result = c => c is BuildIrrigationCommand build && (build.Built != 0 || build.Reason != null)
                ? build.Reason != null ? Translations.T(build.Reason) : Translations.T("Irrigation scheme {0} is built.", build.Built) + Cost(build.CostCents)
                : null,
        };

        static (BuildWallCommand command, WallPlan plan) WallOf(WallKind kind, float2[] line, bool plan)
        {
            switch (kind)
            {
                case WallKind.Retaining:
                    return (new BuildWallCommand(WallKind.Retaining, line, float.NaN, float.NaN, null, s_RetainLeft),
                        plan ? WaterworksSession.PlanWall(WallKind.Retaining, null, line, float.NaN, float.NaN, s_RetainLeft, float.NaN, Editor) : null);
                case WallKind.Quay:
                    return (new BuildWallCommand(WallKind.Quay, line, float.NaN, s_QuayDepthM),
                        plan ? WaterworksSession.PlanWall(WallKind.Quay, null, line, float.NaN, s_QuayDepthM, true, float.NaN, Editor) : null);
                default:
                    float crest = WaterworksSession.CrestFor(line, HeightFor(kind));
                    return (new BuildWallCommand(kind, line, crest), plan ? WaterworksSession.PlanWall(kind, null, line, crest, float.NaN, true, float.NaN, Editor) : null);
            }
        }

        static PathToolSpec Wall(WallKind kind) => new PathToolSpec
        {
            Id = "waterworks.wall." + kind.ToString().ToLowerInvariant(),
            HalfWidth = kind == WallKind.Levee ? 4f : 1f,
            Instructions = Translations.Mark("Click the wall's line, point by point; Enter builds it. Right click takes a point back."),
            Check = (em, points, _) =>
            {
                WallPlan plan = WallOf(kind, Line(points), true).plan;
                if (plan == null) return (Translations.Mark("No map is open."), null);
                if (plan.Reason != null) return (plan.Reason, null);
                return (null, Translations.T("{0} long, up to {1} high, {2}.", DisplayUnits.Length(plan.LengthM), DisplayUnits.Height(plan.MaxHeightM), Money(plan.CostCents)));
            },
            Make = (points, _) => WallOf(kind, Line(points), false).command,
            Result = c => c is BuildWallCommand build && (build.Built != 0 || build.Reason != null)
                ? build.Reason != null ? Translations.T(build.Reason) : Translations.T("Wall {0} is built.", build.Built) + Cost(build.CostCents)
                : null,
        };

        static (float[] widths, float[] depths, CanalBank bank) CanalShape(CanalUse use) =>
            (new[] { s_CanalWidthM }, new[] { s_CanalDepthM }, s_CanalWalled ? CanalBank.Walled : CanalBank.Earth);

        static PathToolSpec Canal(CanalUse use) => new PathToolSpec
        {
            Id = "waterworks.canal." + use.ToString().ToLowerInvariant(),
            HalfWidth = 3f,
            Instructions = Translations.Mark("Click the canal's course from the water it fills from; Enter digs it. Locks or weirs go where the ground needs them."),
            Check = (em, points, _) =>
            {
                (float[] widths, float[] depths, CanalBank bank) = CanalShape(use);
                CanalPlan plan = WaterworksSession.PlanCanal(Line(points), widths, depths, bank, use, Editor);
                if (plan == null) return (Translations.Mark("No map is open."), null);
                if (plan.Reason != null) return (plan.Reason, null);
                return (null, Translations.T("{0} long, {1} locks or weirs, {2}.", DisplayUnits.Length(plan.LengthM), plan.Locks.Count, Money(plan.CostCents)));
            },
            Make = (points, _) =>
            {
                (float[] widths, float[] depths, CanalBank bank) = CanalShape(use);
                return new DigCanalCommand(Line(points), widths, depths, bank, use);
            },
            Result = c => c is DigCanalCommand dig && (dig.Built != 0 || dig.Reason != null)
                ? dig.Reason != null ? Translations.T(dig.Reason) : Translations.T("Canal {0} is dug.", dig.Built) + Cost(dig.CostCents)
                : null,
        };

        static bool OnMap(float2 p)
        {
            float2 min = MapSession.Current.Definition.Min, max = MapSession.Current.Definition.Max;
            return p.x >= min.x && p.y >= min.y && p.x <= max.x && p.y <= max.y;
        }

        static string Cost(long cents) => cents > 0 ? " " + Money(cents) : string.Empty;
    }
}
