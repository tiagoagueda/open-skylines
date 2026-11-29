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
    /// basement levels of an underground car park (0: the default);
    /// <see cref="Mitigation"/> how an underground car park or station is kept
    /// dry below the water table, the player's choice (issue #572), with its
    /// premium on the price.
    /// </summary>
    public sealed class PlaceTransportFacilityCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy (issue #500).</summary>
        public string Validate() => CommandLimits.First(CommandLimits.Range("Levels", Levels, 0, TransportCatalog.MaxUndergroundLevels),
            Core.Underground.GroundMitigations.IsKnown(Mitigation) ? null : "Mitigation is not one the game knows");

        public readonly string Type;
        public readonly float3 Position;
        public readonly float Yaw;
        public readonly int Levels;
        public readonly Core.Underground.GroundMitigation Mitigation;
        [Net.RulesOnly] public readonly bool Editor;

        public Entity Placed { get; private set; }
        public string Reason { get; private set; }
        public long CostCents { get; private set; }

        public PlaceTransportFacilityCommand(string type, float3 position, float yaw = 0f, int levels = 0,
            Core.Underground.GroundMitigation mitigation = Core.Underground.GroundMitigation.Auto)
            : this(type, position, yaw, levels, GameSession.IsScenarioEditor, mitigation)
        {
        }

        public PlaceTransportFacilityCommand(string type, float3 position, float yaw, int levels, bool editor,
            Core.Underground.GroundMitigation mitigation = Core.Underground.GroundMitigation.Auto)
        {
            Type = type;
            Position = position;
            Yaw = yaw;
            Levels = math.clamp(levels, 0, TransportCatalog.MaxUndergroundLevels);
            Editor = editor;
            Mitigation = Core.Underground.GroundMitigations.IsKnown(mitigation) ? mitigation : Core.Underground.GroundMitigation.Auto;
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
                long estimate = TransportEditor.CostCents(entityManager, type, Position, Yaw, Levels, Mitigation);
                MunicipalBudget budget = EconomySession.Current?.Budget;
                if (budget != null && !budget.CanAfford(estimate))
                {
                    Reason = Translations.Mark("The city cannot afford it.");
                    return;
                }
            }

            Placed = TransportEditor.Place(entityManager, type, Position, Yaw, Levels, Editor, out string reason, out long cost, Mitigation);
            Reason = reason;
            if (Placed != Entity.Null && cost > 0)
            {
                CostCents = cost;
                MunicipalBudget budget = EconomySession.Current?.Budget;
                if (budget != null)
                {
                    budget.Pay("construction:transport", cost);
                    budget.ReportProject(cost, new ProjectSite(type.Name, Position.x, Position.z), ProjectTags.ForTransport(type.Kind));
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
    /// from the depot. <see cref="Kind"/> is the kind of line the player chose
    /// in the line tool (metro, commuter rail, intercity, high-speed...), null
    /// for automatic (<see cref="LineKinds"/>).
    ///
    /// While politics runs, a player's new line goes through it first
    /// (decision kind <c>transit_line</c>): where the ruleset wants a vote, the
    /// command becomes a proposal (<see cref="Proposed"/>) and its approved
    /// copy opens the line once enacted. The scenario editor and approved
    /// copies open it at once.
    /// </summary>
    public sealed class AddBusLineCommand : ISimCommand, IProposalPayload, IIssuedCommand
    {
        /// <summary>Who issued it (set by ApplyCommandsSystem): its proposal, when it goes to politics, is their party's (issue #546).</summary>
        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        public readonly float3 Depot;
        public readonly float3[] Stops;
        public readonly int Buses;
        public readonly float Radius;
        [Net.RulesOnly] public readonly bool Editor;

        /// <summary>Already approved by politics: open without asking.</summary>
        [Net.RulesOnly] public readonly bool Approved;

        /// <summary>The kind of line chosen, or null for automatic (the depot's usual kind, or what the track takes).</summary>
        public readonly TransitMode? Kind;

        public Entity Line { get; private set; }
        public int Number { get; private set; }
        public string Reason { get; private set; }

        /// <summary>Politics took it as a proposal: no line yet; <see cref="Reason"/> says so.</summary>
        public bool Proposed { get; private set; }

        public AddBusLineCommand(float3 depot, IEnumerable<float3> stops, int buses, float radius = 15f, TransitMode? kind = null)
            : this(depot, stops, buses, radius, GameSession.IsScenarioEditor, kind: kind)
        {
        }

        /// <summary>With <paramref name="editor"/>, as the scenario editor: whoever owns the network.</summary>
        public AddBusLineCommand(float3 depot, IEnumerable<float3> stops, int buses, float radius, bool editor, bool approved = false, TransitMode? kind = null)
        {
            Depot = depot;
            Stops = new List<float3>(stops).ToArray();
            Buses = buses;
            Radius = radius;
            Editor = editor;
            Approved = approved;
            Kind = kind;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!Approved && !Editor && PoliticsSession.Current != null && !PoliticalGate.TransitLine(this))
            {
                Proposed = true;
                Reason = Translations.Mark("Proposed: the line opens once it is approved.");
                return;
            }

            Line = TransportEditor.AddLine(entityManager, Depot, Stops, Buses, Radius, Editor, out string reason, Kind);
            Reason = reason;
            Number = Line == Entity.Null ? 0 : entityManager.GetComponentData<BusLine>(Line).Number;
            if (Line != Entity.Null && !Editor)
            {
                // A new line keeps the promise of one (issue #316).
                PoliticsSession.Current?.ReportBuilt(PromiseTags.Transit);
            }

            if (Approved && reason != null)
            {
                // Approved some time ago: the player is no longer at the tool to read why it could not open.
                NotificationFeed.Post(RulesCommandUtil.CalendarMs(entityManager), NotificationArea.Politics, Importance.Warning,
                    Translations.T("The approved transit line could not open"), Translations.T(reason), source: "politics");
            }
        }

        public AddBusLineCommand AsApproved() => new AddBusLineCommand(Depot, Stops, Buses, Radius, Editor, approved: true, kind: Kind);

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
            // Layout 2 (line kinds): the kind, 0 for automatic, else the mode + 1. Layout 1 ends before it.
            o.Write(Kind.HasValue ? (byte)((byte)Kind.Value + 1) : (byte)0);
        }

        [ProposalPayloadReader("transport.line")]
        static AddBusLineCommand ReadPayload(BinaryReader i)
        {
            float3 depot = ReadPoint(i);
            var stops = new float3[global::OpenSkylines.Core.Saving.BoundedRead.Count(i, 12, what: "a line's stops")];
            for (int k = 0; k < stops.Length; k++) stops[k] = ReadPoint(i);
            int buses = i.ReadInt32();
            float radius = i.ReadSingle();
            bool editor = i.ReadBoolean(), approved = i.ReadBoolean();
            // Saved before line kinds: no kind byte, an automatic line.
            byte kind = i.BaseStream.Position < i.BaseStream.Length ? i.ReadByte() : (byte)0;
            return new AddBusLineCommand(depot, stops, buses, radius, editor, approved, kind == 0 ? null : (TransitMode?)(kind - 1));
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
    /// Names a line (issue #721): a bus, tram, metro or train line, a
    /// monorail, or a ferry, cable car, funicular or helicopter shuttle line
    /// (#828), by its number; an empty name takes it off. The name is shown
    /// on stops, the map and the line's card, and is cleaned like a street's
    /// (<see cref="Core.Roads.StreetNames.Clean"/>: control characters
    /// dropped, at most <see cref="Core.Roads.StreetNames.MaxChars"/>
    /// characters). A line's colour has its own commands
    /// (<see cref="SetBusLineServiceCommand"/>, <c>SetMonorailColourCommand</c>).
    /// </summary>
    public sealed class SetTransitLineNameCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>Longest name a command may carry before it is cleaned, characters (a peer's copy is checked again).</summary>
        public const int MaxSentChars = 256;

        public readonly NamedLineKind Kind;
        public readonly int Number;
        public readonly string Name;

        /// <summary>Why it did nothing, in English for the UI to translate; null when applied.</summary>
        public string Reason { get; private set; }

        public SetTransitLineNameCommand(NamedLineKind kind, int number, string name)
        {
            Kind = kind;
            Number = number;
            Name = Core.Roads.StreetNames.Clean(name);
        }

        public string Validate() => CommandLimits.First(
            Kind <= NamedLineKind.Helicopter ? null : "Kind is not one the game knows",
            Name != null && Name.Length <= MaxSentChars ? null : "Name is missing or too long",
            Name == Core.Roads.StreetNames.Clean(Name) ? null : "Name has characters a line name may not");

        public void Apply(EntityManager entityManager, ulong tick) => Reason = TransitLineNames.Rename(entityManager, Kind, Number, Name);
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

    /// <summary>
    /// Gives a line a mixed fleet (issue #190): besides its own vehicle type,
    /// these types and how many of each (empty: all of its own). Its own type
    /// runs the rest of its vehicles. See <see cref="TransportEditor.SetLineMix"/>.
    /// </summary>
    public sealed class SetBusLineMixCommand : ISimCommand
    {
        public readonly int Number;
        public readonly (string type, int count)[] Mix;

        public string Reason { get; private set; }

        public SetBusLineMixCommand(int number, IEnumerable<(string type, int count)> mix)
        {
            Number = number;
            Mix = mix == null ? new (string, int)[0] : new List<(string, int)>(mix).ToArray();
        }

        public void Apply(EntityManager entityManager, ulong tick) => Reason = TransportEditor.SetLineMix(entityManager, Number, Mix);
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

    /// <summary>
    /// Sends a coach line out of the map by the road end at the map edge
    /// nearest <see cref="At"/>, to a town <see cref="DistanceKm"/> beyond (0:
    /// the line's, or the default); null <see cref="At"/> keeps it in town (#185).
    /// </summary>
    public sealed class SetBusLineOutsideCommand : ISimCommand
    {
        public readonly int Number;
        public readonly float3? At;
        public readonly int DistanceKm;

        public string Reason { get; private set; }

        public SetBusLineOutsideCommand(int number, float3? at, int distanceKm = 0)
        {
            Number = number;
            At = at;
            DistanceKm = distanceKm;
        }

        public void Apply(EntityManager entityManager, ulong tick) => Reason = TransportEditor.SetLineOutside(entityManager, Number, At, DistanceKm);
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

    /// <summary>
    /// Buys transit vehicles of one type for an operator's fleet (the
    /// municipal company's by default), idle until a line of that type needs
    /// them (issue #188). Lines also buy what they lack on their own; this is
    /// for stocking up. Refused, with <see cref="Reason"/>, when the vehicle is
    /// not on sale or the city cannot afford it.
    /// </summary>
    public sealed class BuyTransitVehiclesCommand : ISimCommand
    {
        public readonly string VehicleType;
        public readonly string Operator;
        public readonly int Count;

        public string Reason { get; private set; }

        public BuyTransitVehiclesCommand(string vehicleType, int count = 1, string operatorId = null)
        {
            VehicleType = vehicleType;
            Count = count;
            Operator = operatorId;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            TransportSystem transport = TransportSystem.Of(entityManager.World);
            Reason = transport == null ? Translations.Mark("There is no transport here.") : transport.BuyVehicles(VehicleType, Operator, Count);
        }
    }

    /// <summary>
    /// Sells fleet vehicles by fleet number (issue #188); the city is paid what
    /// its own are worth. A line that loses one buys a new one in its place, so
    /// selling an old vehicle in service replaces it.
    /// </summary>
    public sealed class SellTransitVehiclesCommand : ISimCommand
    {
        public readonly int[] Vehicles;

        public int Sold { get; private set; }
        public long Cents { get; private set; }

        public SellTransitVehiclesCommand(IEnumerable<int> vehicles)
        {
            Vehicles = new List<int>(vehicles).ToArray();
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            TransportSystem transport = TransportSystem.Of(entityManager.World);
            if (transport != null)
            {
                (int sold, long cents) = transport.SellVehicles(Vehicles);
                Sold = sold;
                Cents = cents;
            }
        }
    }

    /// <summary>
    /// Auto-replace (issue #719): from the next day on, the city's worn
    /// vehicles of <see cref="From"/> are sold and <see cref="To"/> (the same
    /// type, or another that fits its lines) bought in their place; a null or
    /// empty <see cref="To"/> keeps them. Refused, with <see cref="Reason"/>,
    /// when the model does not fit or is not on sale.
    /// </summary>
    public sealed class SetFleetRenewalCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The longest vehicle type id a command may carry.</summary>
        public const int MaxIdChars = 128;

        public readonly string From;
        public readonly string To;

        public string Reason { get; private set; }

        public SetFleetRenewalCommand(string from, string to)
        {
            From = from;
            To = to;
        }

        public string Validate() => CommandLimits.First(
            From != null && From.Length <= MaxIdChars ? null : "From is missing or too long",
            To == null || To.Length <= MaxIdChars ? null : "To is too long");

        public void Apply(EntityManager entityManager, ulong tick)
        {
            TransportSystem transport = TransportSystem.Of(entityManager.World);
            Reason = transport == null ? Translations.Mark("There is no transport here.") : transport.SetRenewal(From, To);
        }
    }
}
