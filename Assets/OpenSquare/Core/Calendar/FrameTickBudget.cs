namespace OpenSquare.Core.Calendar
{
    /// <summary>
    /// How long one frame may go on running simulation ticks (issue #635). At
    /// the fast speeds (8×, 16×) a city whose ticks are slow cannot have every
    /// tick the speed asks for without stalling the picture, and a slower frame
    /// asks for more ticks still. So after <see cref="GuaranteedTicks"/> a
    /// frame stops once its ticks have taken <see cref="Seconds"/>, and the
    /// game runs slower than asked instead. It changes only how many ticks a
    /// frame runs, never what a tick does, so it cannot desync a replay or a
    /// multiplayer game.
    /// </summary>
    public static class FrameTickBudget
    {
        /// <summary>Real time a frame's ticks may take: with rendering, about 30 frames a second (docs/PERFORMANCE.md).</summary>
        public const double Seconds = 0.020;

        /// <summary>Ticks a frame always may run, whatever they take: all that 1× ever asks for.</summary>
        public const int GuaranteedTicks = 4;

        /// <summary>Whether a frame that has run <paramref name="ticksRun"/> ticks in <paramref name="elapsedSeconds"/> may run another.</summary>
        public static bool MayRunAnother(int ticksRun, double elapsedSeconds) => ticksRun < GuaranteedTicks || elapsedSeconds < Seconds;
    }

    /// <summary>
    /// The speed the game actually reaches (issue #828, from #635): ticks run
    /// against real time over the last couple of seconds, as a multiple of the
    /// 1× rate. When <see cref="FrameTickBudget"/> holds a heavy city back at
    /// 8× or 16× this is below the speed asked for, and the speed button says so.
    /// Only a reading; it changes nothing the simulation does.
    /// </summary>
    public sealed class SpeedMeter
    {
        /// <summary>Real seconds the reading looks back over.</summary>
        public const double WindowSeconds = 2.0;

        /// <summary>Real seconds needed before there is a reading at all.</summary>
        public const double MinSeconds = 0.5;

        /// <summary>A speed this share of the asked one or more counts as reached.</summary>
        public const double ReachedShare = 0.9;

        double m_Seconds;
        double m_Ticks;
        int m_Asked;

        /// <summary>Notes a frame that took <paramref name="realSeconds"/> and ran <paramref name="ticks"/> ticks, at the speed asked for.</summary>
        public void Record(double realSeconds, int ticks, int asked)
        {
            if (asked != m_Asked)
            {
                Reset();
                m_Asked = asked;
            }

            if (realSeconds <= 0)
            {
                return;
            }

            m_Seconds += realSeconds;
            m_Ticks += ticks;
            if (m_Seconds > WindowSeconds)
            {
                double keep = WindowSeconds / m_Seconds;
                m_Seconds *= keep;
                m_Ticks *= keep;
            }
        }

        /// <summary>Forgets the reading (paused, or a new speed).</summary>
        public void Reset()
        {
            m_Seconds = 0;
            m_Ticks = 0;
        }

        /// <summary>The speed reached, as a multiple of 1×, or null before there is enough of a reading.</summary>
        public double? Reached => m_Seconds < MinSeconds ? (double?)null : m_Ticks / (m_Seconds * SimConstantsRate);

        /// <summary>Ticks per second at 1× (<see cref="SimConstants.TicksPerSecond"/>).</summary>
        const double SimConstantsRate = SimConstants.TicksPerSecond;

        /// <summary>The speed reached when it falls clearly short of <paramref name="asked"/>, else null.</summary>
        public double? HeldBack(int asked)
        {
            double? reached = Reached;
            return reached.HasValue && m_Asked == asked && reached.Value < asked * ReachedShare ? reached : null;
        }
    }
}
