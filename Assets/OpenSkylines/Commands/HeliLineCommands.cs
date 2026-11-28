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
    /// a shuttle flies (<see cref="HeliShuttles.Refusal"/>).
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

            Number = system.Lines.Add(Type, from, to, type, out string reason);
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
}
