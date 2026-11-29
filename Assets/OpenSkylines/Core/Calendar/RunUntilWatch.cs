using OpenSkylines.Core.Notifications;

namespace OpenSkylines.Core.Calendar
{
    /// <summary>
    /// The rule of "run until something needs me" (issues #635 and #710):
    /// while armed, the first notification of at least <see cref="Minimum"/>
    /// importance ends the run. Plain state; the game wires it to the timeline
    /// and the speed (<c>Simulation.RunUntil</c>). Not simulation state: not
    /// saved, and nothing in a tick reads it.
    /// </summary>
    public sealed class RunUntilWatch
    {
        public bool Armed { get; private set; }

        /// <summary>The least important notification that ends the run.</summary>
        public Importance Minimum { get; private set; } = Importance.Warning;

        public void Arm(Importance minimum)
        {
            Minimum = minimum;
            Armed = true;
        }

        public void Disarm() => Armed = false;

        /// <summary>
        /// A notification arrived. True when it ends the run (which disarms
        /// it). <paramref name="wanted"/> false leaves it running, for what
        /// the player has muted.
        /// </summary>
        public bool Offer(Importance importance, bool wanted = true)
        {
            if (!Armed || !wanted || importance < Minimum)
            {
                return false;
            }

            Armed = false;
            return true;
        }
    }
}
