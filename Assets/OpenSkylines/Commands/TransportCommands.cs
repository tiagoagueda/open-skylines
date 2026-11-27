using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Transport;
using OpenSkylines.Core.Transit;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Places a car park, a bus depot or a bus stop (stops snap beside the
    /// nearest road). The municipality pays the ruleset's price; refused, with
    /// <see cref="Reason"/>, where another level owns it, the city cannot
    /// afford it, or the ground is taken. <see cref="Levels"/> is the number of
    /// basement levels of an underground car park (0: the default).
    /// </summary>
    public sealed class PlaceTransportFacilityCommand : ISimCommand
    {
        public readonly string Type;
        public readonly float3 Position;
        public readonly float Yaw;
        public readonly int Levels;
        public readonly bool Editor;

        public Entity Placed { get; private set; }
        public string Reason { get; private set; }
        public long CostCents { get; private set; }

        public PlaceTransportFacilityCommand(string type, float3 position, float yaw = 0f, int levels = 0)
            : this(type, position, yaw, levels, GameSession.IsScenarioEditor)
        {
        }

        public PlaceTransportFacilityCommand(string type, float3 position, float yaw, int levels, bool editor)
        {
            Type = type;
            Position = position;
            Yaw = yaw;
            Levels = levels;
            Editor = editor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            TransportFacilityType type = TransportCatalog.Type(Type);
            if (type != null && Core.Terrain.MapSession.HasMap)
            {
                // Protected areas (issue #118): stops go anywhere; the scenario editor may build anywhere.
                var building = type.Kind == TransportFacilityKind.BusStop ? Core.Terrain.Layers.ProtectedBuilding.Stop : Core.Terrain.Layers.ProtectedBuilding.Transport;
                Reason = Core.Terrain.Layers.ProtectedAreas.BuildingRefusal(Core.Terrain.MapSession.Current, Position.xz, building, Editor);
                if (Reason != null) return;
            }

            if (type != null && !Editor)
            {
                long estimate = TransportEditor.CostCents(entityManager, type, Position, Yaw, Levels);
                MunicipalBudget budget = EconomySession.Current?.Budget;
                if (budget != null && !budget.CanAfford(estimate))
                {
                    Reason = Translations.Mark("The city cannot afford it.");
                    return;
                }
            }

            Placed = TransportEditor.Place(entityManager, type, Position, Yaw, Levels, Editor, out string reason, out long cost);
            Reason = reason;
            if (Placed != Entity.Null && cost > 0)
            {
                CostCents = cost;
                MunicipalBudget budget = EconomySession.Current?.Budget;
                if (budget != null)
                {
                    budget.Pay("construction:transport", cost);
                    budget.ReportProject(cost, ProjectTags.ForTransport(type.Kind));
                }
            }
        }
    }

    /// <summary>Removes the car park, depot or stop at a point, with the lines that can no longer run. Addressed by position so replays do not depend on entity ids.</summary>
    public sealed class RemoveTransportFacilityCommand : ISimCommand
    {
        public readonly float3 Point;
        public readonly float Radius;

        /// <summary>Type id of what was removed, or null.</summary>
        public string Removed { get; private set; }

        public RemoveTransportFacilityCommand(float3 point, float radius = 4f)
        {
            Point = point;
            Radius = radius;
        }

        public void Apply(EntityManager entityManager, ulong tick) => Removed = TransportEditor.Remove(entityManager, Point, Radius);
    }

    /// <summary>
    /// Opens a bus line from the depot at one point through the stops at
    /// others, in order and back round to the first, with a number of buses
    /// from the depot.
    ///
    /// While politics runs, a player's new line goes through it first
    /// (decision kind <c>transit_line</c>): where the ruleset wants a vote, the
    /// command becomes a proposal (<see cref="Proposed"/>) and its approved
    /// copy opens the line once enacted. The scenario editor and approved
    /// copies open it at once.
    /// </summary>
    public sealed class AddBusLineCommand : ISimCommand, IProposalPayload
    {
        public readonly float3 Depot;
        public readonly float3[] Stops;
        public readonly int Buses;
        public readonly float Radius;
        public readonly bool Editor;

        /// <summary>Already approved by politics: open without asking.</summary>
        public readonly bool Approved;

        public Entity Line { get; private set; }
        public int Number { get; private set; }
        public string Reason { get; private set; }

        /// <summary>Politics took it as a proposal: no line yet; <see cref="Reason"/> says so.</summary>
        public bool Proposed { get; private set; }

        public AddBusLineCommand(float3 depot, IEnumerable<float3> stops, int buses, float radius = 15f)
            : this(depot, stops, buses, radius, GameSession.IsScenarioEditor)
        {
        }

        /// <summary>With <paramref name="editor"/>, as the scenario editor: whoever owns the network.</summary>
        public AddBusLineCommand(float3 depot, IEnumerable<float3> stops, int buses, float radius, bool editor, bool approved = false)
        {
            Depot = depot;
            Stops = new List<float3>(stops).ToArray();
            Buses = buses;
            Radius = radius;
            Editor = editor;
            Approved = approved;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!Approved && !Editor && PoliticsSession.Current != null && !PoliticalGate.TransitLine(this))
            {
                Proposed = true;
                Reason = Translations.Mark("Proposed: the line opens once it is approved.");
                return;
            }

            Line = TransportEditor.AddLine(entityManager, Depot, Stops, Buses, Radius, Editor, out string reason);
            Reason = reason;
            Number = Line == Entity.Null ? 0 : entityManager.GetComponentData<BusLine>(Line).Number;
            if (Approved && reason != null)
            {
                // Approved some time ago: the player is no longer at the tool to read why it could not open.
                NotificationFeed.Post(RulesCommandUtil.CalendarMs(entityManager), NotificationArea.Politics, Importance.Warning,
                    Translations.T("The approved transit line could not open"), Translations.T(reason), source: "politics");
            }
        }

        public AddBusLineCommand AsApproved() => new AddBusLineCommand(Depot, Stops, Buses, Radius, Editor, approved: true);

        // Kept in saved games while its proposal is open (PoliticalGate.TransitLine): bus, tram and train lines alike.
        public string PayloadId => "transport.line";

        public void WritePayload(BinaryWriter o)
        {
            WritePoint(o, Depot);
            o.Write(Stops.Length);
            foreach (float3 s in Stops) WritePoint(o, s);
            o.Write(Buses);
            o.Write(Radius);
            o.Write(Editor);
            o.Write(Approved);
        }

        [ProposalPayloadReader("transport.line")]
        static AddBusLineCommand ReadPayload(BinaryReader i)
        {
            float3 depot = ReadPoint(i);
            var stops = new float3[i.ReadInt32()];
            for (int k = 0; k < stops.Length; k++) stops[k] = ReadPoint(i);
            return new AddBusLineCommand(depot, stops, i.ReadInt32(), i.ReadSingle(), i.ReadBoolean(), i.ReadBoolean());
        }

        static void WritePoint(BinaryWriter o, float3 p)
        {
            o.Write(p.x);
            o.Write(p.y);
            o.Write(p.z);
        }

        static float3 ReadPoint(BinaryReader i) => new float3(i.ReadSingle(), i.ReadSingle(), i.ReadSingle());
    }

    /// <summary>Sets how many buses a line runs.</summary>
    public sealed class SetBusLineBusesCommand : ISimCommand
    {
        public readonly int Number;
        public readonly int Buses;

        public string Reason { get; private set; }

        public SetBusLineBusesCommand(int number, int buses)
        {
            Number = number;
            Buses = buses;
        }

        public void Apply(EntityManager entityManager, ulong tick) => Reason = TransportEditor.SetLineBuses(entityManager, Number, Buses);
    }

    /// <summary>
    /// Changes how a bus line runs: its shape (loop or there and back), bus
    /// type, operator and timetable (minutes between buses at peak and
    /// off-peak; both 0 for the standard one) and its colour on the map
    /// (0xRRGGBB; 0 for its number's). Null leaves a setting alone.
    /// </summary>
    public sealed class SetBusLineServiceCommand : ISimCommand
    {
        public readonly int Number;
        public readonly LineShape? Shape;
        public readonly string VehicleType;
        public readonly string Operator;
        public readonly int? PeakMinutes;
        public readonly int? OffPeakMinutes;
        public readonly int? Colour;

        public string Reason { get; private set; }

        public SetBusLineServiceCommand(int number, LineShape? shape = null, string vehicleType = null, string operatorId = null, int? peakMinutes = null, int? offPeakMinutes = null,
            int? colour = null)
        {
            Number = number;
            Shape = shape;
            VehicleType = vehicleType;
            Operator = operatorId;
            PeakMinutes = peakMinutes;
            OffPeakMinutes = offPeakMinutes;
            Colour = colour;
        }

        public void Apply(EntityManager entityManager, ulong tick) =>
            Reason = TransportEditor.SetLineService(entityManager, Number, Shape, VehicleType, Operator, PeakMinutes, OffPeakMinutes, Colour);
    }

    /// <summary>
    /// Gives a line its own timetable, period by period for weekdays,
    /// Saturdays and Sundays (null: back to the standard one). The command
    /// keeps its own copy, so later edits to the caller's timetable do not
    /// change what it does.
    /// </summary>
    public sealed class SetBusLineTimetableCommand : ISimCommand
    {
        public readonly int Number;
        public readonly Timetable Timetable;

        public string Reason { get; private set; }

        public SetBusLineTimetableCommand(int number, Timetable timetable)
        {
            Number = number;
            Timetable = timetable?.Clone();
        }

        public void Apply(EntityManager entityManager, ulong tick) => Reason = TransportEditor.SetLineTimetable(entityManager, Number, Timetable);
    }

    /// <summary>Gives a line a new list of stops, in order, by position: to add, drop or reorder stops.</summary>
    public sealed class SetBusLineStopsCommand : ISimCommand
    {
        public readonly int Number;
        public readonly float3[] Stops;
        public readonly float Radius;

        public string Reason { get; private set; }

        public SetBusLineStopsCommand(int number, IEnumerable<float3> stops, float radius = 4f)
        {
            Number = number;
            Stops = new List<float3>(stops).ToArray();
            Radius = radius;
        }

        public void Apply(EntityManager entityManager, ulong tick) => Reason = TransportEditor.SetLineStops(entityManager, Number, Stops, Radius);
    }

    /// <summary>Closes a bus line; its buses finish the leg they are on and go no further.</summary>
    public sealed class RemoveBusLineCommand : ISimCommand
    {
        public readonly int Number;

        public bool Removed { get; private set; }

        public RemoveBusLineCommand(int number)
        {
            Number = number;
        }

        public void Apply(EntityManager entityManager, ulong tick) => Removed = TransportEditor.RemoveLine(entityManager, Number);
    }
}
