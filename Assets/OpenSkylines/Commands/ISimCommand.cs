using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// One player action (place road, zone, bulldoze, set tax...). Tools never
    /// change simulation state directly: they build a command and enqueue it, and
    /// the simulation applies it at the start of the next tick.
    ///
    /// Commands must be deterministic: given the same world state they must make
    /// the same change. That is what makes undo, replays and lockstep possible.
    /// </summary>
    public interface ISimCommand
    {
        /// <summary>Applies the command. Called on the main thread at a tick boundary.</summary>
        void Apply(EntityManager entityManager, ulong tick);
    }

    /// <summary>
    /// A command with limits of its own (a count, a radius, arrays that go
    /// together). Its constructor keeps to them, but a command decoded from a
    /// peer's bytes is made without one (issue #500), so the limits are
    /// checked again here: by <see cref="Net.CommandCodec.Decode"/>, which
    /// refuses the bytes, and by <see cref="ApplyCommandsSystem"/> before it
    /// applies any command. Reads the command's own fields only, never the
    /// world, so every machine answers alike.
    /// </summary>
    public interface IValidatedCommand
    {
        /// <summary>Null when the command keeps to its limits; otherwise why not (English, for the log).</summary>
        string Validate();
    }

    /// <summary>Checks shared by <see cref="IValidatedCommand.Validate"/> implementations.</summary>
    public static class CommandLimits
    {
        /// <summary>Null when <paramref name="value"/> is a number from <paramref name="min"/> to <paramref name="max"/> (NaN is not).</summary>
        public static string Range(string what, float value, float min, float max) =>
            value >= min && value <= max ? null : $"{what} {value} is not from {min} to {max}";

        public static string Range(string what, double value, double min, double max) =>
            value >= min && value <= max ? null : $"{what} {value} is not from {min} to {max}";

        public static string Range(string what, long value, long min, long max) =>
            value >= min && value <= max ? null : $"{what} {value} is not from {min} to {max}";

        /// <summary>Null when a collection (an array, a list) is there (unless <paramref name="nullable"/>) with at most <paramref name="max"/> items.</summary>
        public static string Count<T>(string what, System.Collections.Generic.IReadOnlyCollection<T> items, int max, bool nullable = true)
        {
            if (items == null)
            {
                return nullable ? null : $"{what} is missing";
            }

            return items.Count <= max ? null : $"{what} has {items.Count} items, more than {max}";
        }

        /// <summary>Null when the value is given.</summary>
        public static string Given(string what, object value) => value != null ? null : $"{what} is missing";

        /// <summary>The first problem of several, or null.</summary>
        public static string First(params string[] problems)
        {
            foreach (string p in problems)
            {
                if (p != null) return p;
            }

            return null;
        }

        /// <summary>
        /// Why <paramref name="command"/> breaks its limits, or null (also for
        /// a command with none). A Validate that throws counts as refused.
        /// </summary>
        public static string Problem(ISimCommand command)
        {
            if (!(command is IValidatedCommand validated))
            {
                return null;
            }

            try
            {
                return validated.Validate();
            }
            catch (System.Exception e)
            {
                return $"its check failed: {e.GetType().Name}";
            }
        }
    }
}
