using OpenSquare.Core;
using Unity.Collections;
using Unity.Core;
using Unity.Entities;

namespace OpenSquare.Simulation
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
    /// Game speed and pause. Speed decides how many ticks run per real second,
    /// never what a tick does, so it cannot desync a replay.
    ///
    /// In a multiplayer session the pace is shared (<see cref="Shared"/>): it
    /// changes only through a command applied at the same tick everywhere
    /// (<see cref="ApplyShared"/>), the speed button and keys ask for one
    /// (<see cref="RequestPace"/>), and local writes to <see cref="Paused"/>
    /// or <see cref="Multiplier"/> (a menu that pauses, photo mode) change
    /// nothing: a live game does not stop for one player's menu.
    /// </summary>
    public static class GameSpeed
    {
        /// <summary>The speeds the UI offers, as tick-rate multipliers.</summary>
        public static readonly int[] Steps = { 1, 2, 4, 8, 16 };

        /// <summary>Highest multiplier accepted.</summary>
        public const int MaxMultiplier = 16;

        /// <summary>The fastest of <see cref="Steps"/>.</summary>
        public static int Fastest => Steps[Steps.Length - 1];

        /// <summary>The speed this machine actually reaches (#828), measured by the tick loop; the HUD shows it when it falls short.</summary>
        public static readonly Core.Calendar.SpeedMeter Reached = new Core.Calendar.SpeedMeter();

        /// <summary>
        /// The player chose a pace (the speed button or keys, <see cref="Set"/>)
        /// or the pace was reset (a new or loaded game): what runs on the old
        /// pace's account, as <see cref="RunUntil"/>, ends.
        /// </summary>
        public static event System.Action Chosen;

        /// <summary>A multiplayer game's pace command applied: paused, multiplier. Raised inside a tick.</summary>
        public static event System.Action<bool, int> SharedPaceApplied;

        static int s_Multiplier = 1;
        static bool s_Paused;
        static bool s_SharedPaused;
        static int s_SharedMultiplier = 1;

        /// <summary>A multiplayer session sets the pace for everyone (docs/MULTIPLAYER.md, "Pace").</summary>
        public static bool Shared { get; private set; }

        /// <summary>
        /// Set by the multiplayer runtime: the local player asks for a pace
        /// (paused, multiplier). It travels as a command; nothing changes until
        /// that command applies.
        /// </summary>
        public static System.Action<bool, int> RequestPace;

        /// <summary>Tick-rate multiplier while running (1 = 30 ticks per second).</summary>
        public static int Multiplier
        {
            get => Shared ? s_SharedMultiplier : s_Multiplier;
            set
            {
                if (!Shared)
                {
                    s_Multiplier = Clamp(value);
                }
            }
        }

        public static bool Paused
        {
            get => Shared ? s_SharedPaused : s_Paused;
            set
            {
                if (!Shared)
                {
                    s_Paused = value;
                }
            }
        }

        static int Clamp(int value) => value < 1 ? 1 : value > MaxMultiplier ? MaxMultiplier : value;

        /// <summary>Starts sharing the pace (a session began): paused, at 1x, until a command says otherwise.</summary>
        public static void BeginShared()
        {
            Shared = true;
            s_SharedPaused = true;
            s_SharedMultiplier = 1;
        }

        /// <summary>Back to this machine's own pace (the session ended), paused.</summary>
        public static void EndShared()
        {
            Shared = false;
            RequestPace = null;
            s_Paused = true;
        }

        /// <summary>The shared pace, from the pace command (the same tick on every machine).</summary>
        public static void ApplyShared(bool paused, int multiplier)
        {
            s_SharedPaused = paused;
            s_SharedMultiplier = Clamp(multiplier);
            SharedPaceApplied?.Invoke(paused, s_SharedMultiplier);
        }

        /// <summary>
        /// Sets the pace as the player does: at once on this machine, or, in a
        /// multiplayer game, as a request to everyone
        /// (<see cref="RequestPace"/>; call it outside simulation ticks there,
        /// or the command counts as the simulation's own and stays here).
        /// </summary>
        public static void Set(bool paused, int multiplier)
        {
            Chosen?.Invoke();
            if (Shared)
            {
                RequestPace?.Invoke(paused, Clamp(multiplier));
                return;
            }

            s_Paused = paused;
            s_Multiplier = Clamp(multiplier);
        }

        /// <summary>Ticks per real second right now, 0 when paused.</summary>
        public static int TicksPerRealSecond => Paused ? 0 : SimConstants.TicksPerSecond * Multiplier;

        public static void TogglePause() => Set(!Paused, Multiplier);

        /// <summary>Moves one step up or down <see cref="Steps"/>, and unpauses.</summary>
        public static void Step(int direction)
        {
            int i = System.Array.IndexOf(Steps, Multiplier);
            if (i < 0)
            {
                i = 0;
            }

            i = System.Math.Clamp(i + direction, 0, Steps.Length - 1);
            Set(false, Steps[i]);
        }

        /// <summary>
        /// The top bar's one speed button: paused, then each of <see cref="Steps"/>,
        /// then paused again (<paramref name="direction"/> -1 goes the other way).
        /// A speed set from the console off the steps (3, 12) counts as the
        /// nearest step below it.
        /// </summary>
        public static void Cycle(int direction)
        {
            int? target = CycleTarget(direction);
            Set(target == null, target ?? Multiplier);
        }

        /// <summary>What <see cref="Cycle"/> would choose next, without changing anything: null for paused, else the multiplier.</summary>
        public static int? CycleTarget(int direction)
        {
            int position = Paused ? 0 : 1 + StepIndex(Multiplier);
            int count = Steps.Length + 1;
            position = ((position + System.Math.Sign(direction)) % count + count) % count;
            return position == 0 ? (int?)null : Steps[position - 1];
        }

        static int StepIndex(int multiplier)
        {
            int index = 0;
            for (int i = 0; i < Steps.Length; i++)
            {
                if (Steps[i] <= multiplier) index = i;
            }

            return index;
        }

        /// <summary>This machine's own pace back to 1x, running. A shared pace is left alone.</summary>
        public static void Reset()
        {
            Chosen?.Invoke();
            s_Multiplier = 1;
            s_Paused = false;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Chosen = null;
            SharedPaceApplied = null;
            Reset();
            Shared = false;
            RequestPace = null;
            s_SharedPaused = false;
            s_SharedMultiplier = 1;
        }
    }

    /// <summary>
    /// Where a multiplayer session holds the simulation to the network
    /// (docs/MULTIPLAYER.md, "The game loop"). Null outside a session.
    /// </summary>
    public static class SimTickGate
    {
        /// <summary>
        /// Asked before each tick the clock wants to run: false while the
        /// session does not yet hold that tick's turn (the tick waits; the
        /// frame ends). True means the tick runs now, its commands queued.
        /// </summary>
        public static System.Func<bool> BeforeTick;

        /// <summary>Extra ticks this frame may run to catch up with the others (asked once a frame).</summary>
        public static System.Func<int> CatchUpTicks;

        /// <summary>
        /// True while a simulation tick is running (between the group's start
        /// and end). Commands queued then come from the simulation itself, the
        /// same on every machine; commands queued outside it come from this
        /// machine's player.
        /// </summary>
        public static bool InTick { get; set; }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            BeforeTick = null;
            CatchUpTicks = null;
            InTick = false;
        }
    }

    /// <summary>
    /// Fixed-rate catch-up updates, scaled by <see cref="GameSpeed"/>. Every tick
    /// sees a delta time of exactly <see cref="SimConstants.TickSeconds"/>, so the
    /// movement clock stays real-time per tick whatever the speed. If the game
    /// falls far behind (a long frame, a breakpoint), the backlog is dropped
    /// instead of running hundreds of ticks in one frame; a frame also stops
    /// once its ticks have used <see cref="FrameTickBudget"/>, so a fast speed
    /// on a heavy city runs slower than asked rather than stalling.
    /// </summary>
    public unsafe sealed class SimTickRateManager : IRateManager
    {
        /// <summary>Most ticks run in one frame at 1x; scales with the speed multiplier.</summary>
        public const int MaxTicksPerFramePerSpeed = 4;

        double m_Accumulated;
        long m_TicksRun;
        long m_FrameStarted;
        double m_FrameDelta;
        int m_MeteredSpeed;
        int m_TicksThisFrame;
        int m_ExtraThisFrame;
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
            SimTickGate.InTick = false;
            if (m_DidPushTime)
            {
                group.World.PopTime();
            }

            if (!m_InFrame)
            {
                // First call this frame: add the frame's real time, scaled by speed.
                m_InFrame = true;
                m_FrameStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                m_TicksThisFrame = 0;
                m_ExtraThisFrame = 0;
                m_FrameDelta = group.World.Time.DeltaTime;
                if (!GameSpeed.Paused)
                {
                    double delta = group.World.Time.DeltaTime;
                    if (delta > 0.25)
                    {
                        delta = 0.25;
                    }

                    m_Accumulated += delta * GameSpeed.Multiplier;

                    // Multiplayer: behind the others, run extra ticks to catch up.
                    m_ExtraThisFrame = System.Math.Max(0, SimTickGate.CatchUpTicks?.Invoke() ?? 0);
                    m_Accumulated += m_ExtraThisFrame * SimConstants.TickSeconds;
                }
            }

            int maxTicks = MaxTicksPerFramePerSpeed * GameSpeed.Multiplier + m_ExtraThisFrame;
            // Asked before the multiplayer gate: a tick the gate has granted must run.
            double spent = (System.Diagnostics.Stopwatch.GetTimestamp() - m_FrameStarted) / (double)System.Diagnostics.Stopwatch.Frequency;
            bool frameFull = m_TicksThisFrame >= maxTicks || !Core.Calendar.FrameTickBudget.MayRunAnother(m_TicksThisFrame, spent);
            bool gateRefused = false;
            if (!GameSpeed.Paused && m_Accumulated >= SimConstants.TickSeconds && !frameFull && SimTickGate.BeforeTick != null && !SimTickGate.BeforeTick())
            {
                // Multiplayer: the tick's turn is not here yet. Keep at most a frame's worth of backlog.
                gateRefused = true;
                double cap = maxTicks * (double)SimConstants.TickSeconds;
                if (m_Accumulated > cap)
                {
                    m_Accumulated = cap;
                }
            }

            if (gateRefused || GameSpeed.Paused || m_Accumulated < SimConstants.TickSeconds || frameFull)
            {
                if (!gateRefused && frameFull && m_Accumulated > SimConstants.TickSeconds)
                {
                    // Too far behind: drop the backlog rather than spiral.
                    m_Accumulated = 0;
                }

                if (m_DidPushTime)
                {
                    group.World.RestoreGroupAllocator(m_OldGroupAllocators);
                    m_DidPushTime = false;
                }

                MeterFrame();
                m_InFrame = false;
                return false;
            }

            m_Accumulated -= SimConstants.TickSeconds;
            m_TicksThisFrame++;
            m_TicksRun++;
            SimTickGate.InTick = true;

            group.World.PushTime(new TimeData(m_TicksRun * (double)SimConstants.TickSeconds, SimConstants.TickSeconds));
            if (!m_DidPushTime)
            {
                m_DidPushTime = true;
                m_OldGroupAllocators = group.World.CurrentGroupAllocators;
                group.World.SetGroupAllocator(group.RateGroupAllocators);
            }

            return true;
        }

        // The frame's ticks against its real time (#828); a pause or another speed starts the count again.
        void MeterFrame()
        {
            int speed = GameSpeed.Paused ? 0 : GameSpeed.Multiplier;
            if (speed != m_MeteredSpeed)
            {
                m_MeteredSpeed = speed;
                GameSpeed.Reached.Reset();
            }

            if (speed > 0)
            {
                GameSpeed.Reached.Frame(m_TicksThisFrame, System.Math.Min(m_FrameDelta, 0.25)); // a long hitch (a load) is not the pace
            }
        }
    }
}
