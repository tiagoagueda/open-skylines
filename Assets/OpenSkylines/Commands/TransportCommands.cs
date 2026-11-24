using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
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
            if (type != null && !Editor)
            {
                long estimate = TransportEditor.CostCents(type, Position, Levels);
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
                    budget.ReportProject("transport", cost);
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
    /// </summary>
    public sealed class AddBusLineCommand : ISimCommand
    {
        public readonly float3 Depot;
        public readonly float3[] Stops;
        public readonly int Buses;
        public readonly float Radius;
        public readonly bool Editor;

        public Entity Line { get; private set; }
        public int Number { get; private set; }
        public string Reason { get; private set; }

        public AddBusLineCommand(float3 depot, IEnumerable<float3> stops, int buses, float radius = 15f)
            : this(depot, stops, buses, radius, GameSession.IsScenarioEditor)
        {
        }

        /// <summary>With <paramref name="editor"/>, as the scenario editor: whoever owns the network.</summary>
        public AddBusLineCommand(float3 depot, IEnumerable<float3> stops, int buses, float radius, bool editor)
        {
            Depot = depot;
            Stops = new List<float3>(stops).ToArray();
            Buses = buses;
            Radius = radius;
            Editor = editor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Line = TransportEditor.AddLine(entityManager, Depot, Stops, Buses, Radius, Editor, out string reason);
            Reason = reason;
            Number = Line == Entity.Null ? 0 : entityManager.GetComponentData<BusLine>(Line).Number;
        }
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
    /// off-peak; both 0 for the standard one). Null leaves a setting alone.
    /// </summary>
    public sealed class SetBusLineServiceCommand : ISimCommand
    {
        public readonly int Number;
        public readonly LineShape? Shape;
        public readonly string VehicleType;
        public readonly string Operator;
        public readonly int? PeakMinutes;
        public readonly int? OffPeakMinutes;

        public string Reason { get; private set; }

        public SetBusLineServiceCommand(int number, LineShape? shape = null, string vehicleType = null, string operatorId = null, int? peakMinutes = null, int? offPeakMinutes = null)
        {
            Number = number;
            Shape = shape;
            VehicleType = vehicleType;
            Operator = operatorId;
            PeakMinutes = peakMinutes;
            OffPeakMinutes = offPeakMinutes;
        }

        public void Apply(EntityManager entityManager, ulong tick) =>
            Reason = TransportEditor.SetLineService(entityManager, Number, Shape, VehicleType, Operator, PeakMinutes, OffPeakMinutes);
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
