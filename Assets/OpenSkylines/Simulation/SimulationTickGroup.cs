using OpenSkylines.Core;
using Unity.Collections;
using Unity.Core;
using Unity.Entities;

namespace OpenSkylines.Simulation
{
    /// <summary>
    /// Runs every simulation system on a fixed tick, independent of frame rate.
    /// At 1x speed it runs <see cref="SimConstants.TicksPerSecond"/> ticks per
    /// real second; <see cref="GameSpeed"/> multiplies that or pauses it. If a
    /// frame is slow, the group runs several ticks to catch up.
    ///
    /// Order inside the group:
    ///   1. <see cref="SimTickBeginGroup"/>: player commands are applied here.
    ///   2. Simulation systems (traffic, economy, ...), in their own sub-groups.
    ///   3. <see cref="SimClockSystem"/> (OrderLast): advances both clocks.
    ///
    /// Systems that only need to run every few seconds should live in a sub-group
    /// that checks <see cref="SimClock.Tick"/>, not use their own timers.
    /// Calendar-driven systems (daily, monthly) check
    /// <see cref="SimClock.StartedNewDay"/> and its siblings.
    /// </summary>
    [UpdateInGroup(typeof(SimulationSystemGroup))]
    public partial class SimulationTickGroup : ComponentSystemGroup
    {
        protected override void OnCreate()
        {
            base.OnCreate();
            RateManager = new SimTickRateManager();
        }
    }

    /// <summary>First thing in every tick. Commands from the player are applied here.</summary>
    [UpdateInGroup(typeof(SimulationTickGroup), OrderFirst = true)]
    public partial class SimTickBeginGroup : ComponentSystemGroup
    {
    }

    /// <summary>
    /// Game speed and pause. Local to this machine: speed decides how many ticks
    /// run per real second, never what a tick does, so it cannot desync a
    /// replay. (In multiplayer the host will set it for everyone.)
    /// </summary>
    public static class GameSpeed
    {
        /// <summary>The speeds the UI offers, as tick-rate multipliers.</summary>
        public static readonly int[] Steps = { 1, 2, 4 };

        /// <summary>Highest multiplier accepted, for debugging and benchmarks.</summary>
        public const int MaxMultiplier = 16;

        static int s_Multiplier = 1;

        /// <summary>Tick-rate multiplier while running (1 = 30 ticks per second).</summary>
        public static int Multiplier
        {
            get => s_Multiplier;
            set => s_Multiplier = value < 1 ? 1 : value > MaxMultiplier ? MaxMultiplier : value;
        }

        public static bool Paused { get; set; }

        /// <summary>Ticks per real second right now, 0 when paused.</summary>
        public static int TicksPerRealSecond => Paused ? 0 : SimConstants.TicksPerSecond * s_Multiplier;

        public static void TogglePause() => Paused = !Paused;

        /// <summary>Moves one step up or down <see cref="Steps"/>, and unpauses.</summary>
        public static void Step(int direction)
        {
            int i = System.Array.IndexOf(Steps, s_Multiplier);
            if (i < 0)
            {
                i = 0;
            }

            i = System.Math.Clamp(i + direction, 0, Steps.Length - 1);
            s_Multiplier = Steps[i];
            Paused = false;
        }

        public static void Reset()
        {
            s_Multiplier = 1;
            Paused = false;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }

    /// <summary>
    /// Fixed-rate catch-up updates, scaled by <see cref="GameSpeed"/>. Every tick
    /// sees a delta time of exactly <see cref="SimConstants.TickSeconds"/>, so the
    /// movement clock stays real-time per tick whatever the speed. If the game
    /// falls far behind (a long frame, a breakpoint), the backlog is dropped
    /// instead of running hundreds of ticks in one frame.
    /// </summary>
    public unsafe sealed class SimTickRateManager : IRateManager
    {
        /// <summary>Most ticks run in one frame at 1x; scales with the speed multiplier.</summary>
        public const int MaxTicksPerFramePerSpeed = 4;

        double m_Accumulated;
        long m_TicksRun;
        int m_TicksThisFrame;
        bool m_InFrame;
        bool m_DidPushTime;
        DoubleRewindableAllocators* m_OldGroupAllocators;

        public float Timestep
        {
            get => SimConstants.TickSeconds;
            set { }
        }

        public bool ShouldGroupUpdate(ComponentSystemGroup group)
        {
            if (m_DidPushTime)
            {
                group.World.PopTime();
            }

            if (!m_InFrame)
            {
                // First call this frame: add the frame's real time, scaled by speed.
                m_InFrame = true;
                m_TicksThisFrame = 0;
                if (!GameSpeed.Paused)
                {
                    double delta = group.World.Time.DeltaTime;
                    if (delta > 0.25)
                    {
                        delta = 0.25;
                    }

                    m_Accumulated += delta * GameSpeed.Multiplier;
                }
            }

            int maxTicks = MaxTicksPerFramePerSpeed * GameSpeed.Multiplier;
            if (GameSpeed.Paused || m_Accumulated < SimConstants.TickSeconds || m_TicksThisFrame >= maxTicks)
            {
                if (m_TicksThisFrame >= maxTicks && m_Accumulated > SimConstants.TickSeconds)
                {
                    // Too far behind: drop the backlog rather than spiral.
                    m_Accumulated = 0;
                }

                if (m_DidPushTime)
                {
                    group.World.RestoreGroupAllocator(m_OldGroupAllocators);
                    m_DidPushTime = false;
                }

                m_InFrame = false;
                return false;
            }

            m_Accumulated -= SimConstants.TickSeconds;
            m_TicksThisFrame++;
            m_TicksRun++;

            group.World.PushTime(new TimeData(m_TicksRun * (double)SimConstants.TickSeconds, SimConstants.TickSeconds));
            if (!m_DidPushTime)
            {
                m_DidPushTime = true;
                m_OldGroupAllocators = group.World.CurrentGroupAllocators;
                group.World.SetGroupAllocator(group.RateGroupAllocators);
            }

            return true;
        }
    }
}
