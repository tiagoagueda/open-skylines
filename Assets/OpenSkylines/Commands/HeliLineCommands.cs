using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Opens a helicopter shuttle line (issue #425) of <see cref="Type"/> (a
    /// <c>helicopters</c> type) between two pads (<see cref="HeliShuttleSystem.Pads"/>:
    /// a placed asset's id, or an airport's negative id). Refused, with
    /// <see cref="Reason"/>, when a pad or the type is unknown or the hop is not one
    /// a shuttle flies (<see cref="HeliShuttles.Refusal"/>), or when no flight corridor goes
    /// round the dense town and the rules forbid flying over it (<see cref="HeliCorridors.Plan"/>).
    /// </summary>
    public sealed class AddHeliLineCommand : ISimCommand
    {
        public readonly string Type;
        public readonly long FromPad;
        public readonly long ToPad;

        public int Number { get; private set; }
        public string Reason { get; private set; }

        public AddHeliLineCommand(string type, long fromPad, long toPad)
        {
            Type = type;
            FromPad = fromPad;
            ToPad = toPad;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            HeliShuttleSystem system = HeliShuttleSystem.Of(entityManager.World);
            HelicopterServiceType type = Type == null ? null : TransportContent.Current.Helicopters.Find(Type);
            if (system == null || type == null)
            {
                Reason = Translations.Mark("There is no such helicopter service.");
                return;
            }

            Dictionary<long, HeliPad> pads = system.Pads(entityManager, out _);
            if (!pads.TryGetValue(FromPad, out HeliPad from) || !pads.TryGetValue(ToPad, out HeliPad to))
            {
                Reason = Translations.Mark("There is no helipad there.");
                return;
            }

            // The way it flies over the town (#425): round the dense town along a corridor, high over it, or refused, as the rules say.
            HeliRoute route = HeliShuttles.Refusal(from, to, type) == null ? HeliShuttleSystem.Route(entityManager, from, to) : null;
            Number = system.Lines.Add(Type, from, to, type, out string reason, route);
            Reason = reason;
        }
    }

    /// <summary>Closes a helicopter shuttle line, by number.</summary>
    public sealed class RemoveHeliLineCommand : ISimCommand
    {
        public readonly int Number;

        public bool Removed { get; private set; }

        public RemoveHeliLineCommand(int number)
        {
            Number = number;
        }

        public void Apply(EntityManager entityManager, ulong tick) => Removed = HeliShuttleSystem.Of(entityManager.World)?.Lines.Remove(Number) ?? false;
    }

    /// <summary>Sets a helicopter shuttle line's colour (0xRRGGBB; 0 for its number's), by number (#828). Permission <c>transport.lines</c>.</summary>
    public sealed class SetHeliLineColourCommand : ISimCommand, IValidatedCommand
    {
        public readonly int Number;
        public readonly int Colour;

        public bool Done { get; private set; }

        public SetHeliLineColourCommand(int number, int colour)
        {
            Number = number;
            Colour = colour;
        }

        public string Validate() => CommandLimits.First(
            CommandLimits.Range("Number", Number, 1, int.MaxValue),
            CommandLimits.Range("Colour", Colour, 0, 0xFFFFFF));

        public void Apply(EntityManager entityManager, ulong tick) =>
            Done = HeliShuttleSystem.Of(entityManager.World)?.Lines.SetColour(Number, Colour) ?? false;
    }

    /// <summary>
    /// Draws a flight corridor (issue #425): a line over the town helicopters may follow
    /// over the dense cells, as they follow rivers and main roads (<see cref="HeliCorridorSet"/>).
    /// Lines are planned along it from their next day. Refused, with <see cref="Reason"/>,
    /// for fewer than two or more than 64 points, shorter than 200 m, or a 65th corridor.
    /// Permission <c>transport.lines</c>.
    /// </summary>
    public sealed class AddHeliCorridorCommand : ISimCommand, IValidatedCommand
    {
        public const float MaxCoordinate = 1_000_000f;

        public readonly Unity.Mathematics.float2[] Points;

        public int Number { get; private set; }
        public string Reason { get; private set; }

        public AddHeliCorridorCommand(Unity.Mathematics.float2[] points)
        {
            Points = points;
        }

        public string Validate()
        {
            string problem = CommandLimits.First(CommandLimits.Given("Points", Points), CommandLimits.Count("Points", Points, HeliCorridorSet.MaxPoints),
                Points != null && Points.Length < 2 ? "a corridor needs two points" : null);
            if (problem != null) return problem;
            foreach (Unity.Mathematics.float2 p in Points)
            {
                problem = CommandLimits.First(CommandLimits.Range("X", p.x, -MaxCoordinate, MaxCoordinate), CommandLimits.Range("Z", p.y, -MaxCoordinate, MaxCoordinate));
                if (problem != null) return problem;
            }

            return null;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            HeliShuttleSystem system = HeliShuttleSystem.Of(entityManager.World);
            if (system == null || Points == null)
            {
                Reason = Translations.Mark("A flight corridor needs from two to 64 points.");
                return;
            }

            var points = new List<(float x, float z)>();
            foreach (Unity.Mathematics.float2 p in Points) points.Add((p.x, p.y));
            Number = system.Lines.Corridors.Add(points, out string reason);
            Reason = reason;
        }
    }

    /// <summary>Takes away a flight corridor the player drew (issue #425), by number. Permission <c>transport.lines</c>.</summary>
    public sealed class RemoveHeliCorridorCommand : ISimCommand, IValidatedCommand
    {
        public readonly int Number;

        public bool Removed { get; private set; }

        public RemoveHeliCorridorCommand(int number)
        {
            Number = number;
        }

        public string Validate() => CommandLimits.Range("Number", Number, 1, int.MaxValue);

        public void Apply(EntityManager entityManager, ulong tick) => Removed = HeliShuttleSystem.Of(entityManager.World)?.Lines.Corridors.Remove(Number) ?? false;
    }
}
