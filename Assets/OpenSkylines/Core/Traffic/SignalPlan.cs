using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace OpenSkylines.Core.Traffic
{
    // SignalPhase is in SignalPreemption.cs (Unity-free, linked into the .NET tests).

    /// <summary>One stage of a signal cycle: the movements that may go, and for how long.</summary>
    public sealed class SignalStage
    {
        /// <summary>Movements with right of way during this stage (green arrow, walk).</summary>
        public readonly List<int> Protected = new();

        /// <summary>Movements that may go but give way to protected ones (a left turn on a plain green).</summary>
        public readonly List<int> Permitted = new();

        public int GreenTicks;

        /// <summary>Shortest and longest green under actuated or adaptive control (issue #162); 0 for the defaults (<see cref="MinGreen"/>, <see cref="MaxGreen"/>).</summary>
        public int MinGreenTicks;
        public int MaxGreenTicks;

        /// <summary>The shortest green when none is set: 7 s, never more than the planned green.</summary>
        public int MinGreen => MinGreenTicks > 0 ? MinGreenTicks : math.max(1, math.min(GreenTicks, 7 * SimConstants.TicksPerSecond));

        /// <summary>The longest green when none is set: twice the planned green.</summary>
        public int MaxGreen => math.max(MinGreen, MaxGreenTicks > 0 ? MaxGreenTicks : 2 * GreenTicks);
    }

    /// <summary>
    /// Fixed-time traffic signals: stages in order, each followed by amber and
    /// all-red clearance. Times are in movement-clock ticks, so the lights keep
    /// their real timing at every pace.
    /// </summary>
    public sealed class SignalPlan
    {
        public readonly List<SignalStage> Stages = new();
        public int AmberTicks = 3 * SimConstants.TicksPerSecond;
        public int AllRedTicks = 2 * SimConstants.TicksPerSecond;

        /// <summary>Shifts the cycle, so neighbouring signals can be coordinated (a green wave).</summary>
        public int OffsetTicks;

        /// <summary>
        /// Fixed time (<see cref="StateAt"/>), or actuated or adaptive control, which the
        /// traffic runs with a <see cref="SignalControl"/> (issue #162).
        /// </summary>
        public SignalMode Mode;

        /// <summary>The plan's timing as <see cref="SignalControl"/> reads it; <paramref name="lanesOf"/> counts the lanes a stage lets go.</summary>
        public SignalTiming Timing(Func<SignalStage, int> lanesOf)
        {
            SignalTiming timing = SignalTiming.Of(Mode, Stages.Count, AmberTicks, AllRedTicks);
            for (int i = 0; i < Stages.Count; i++)
            {
                SignalStage stage = Stages[i];
                timing.Green[i] = math.max(1, stage.GreenTicks);
                timing.Min[i] = stage.MinGreen;
                timing.Max[i] = stage.MaxGreen;
                timing.Lanes[i] = lanesOf != null ? lanesOf(stage) : 1;
            }

            return timing;
        }

        public int CycleTicks
        {
            get
            {
                int total = 0;
                foreach (SignalStage stage in Stages)
                {
                    total += stage.GreenTicks + AmberTicks + AllRedTicks;
                }

                return math.max(total, 1);
            }
        }

        /// <summary>Stage, phase and ticks left in that phase at <paramref name="tick"/>.</summary>
        public (int stage, SignalPhase phase, int ticksLeft) StateAt(ulong tick)
        {
            if (Stages.Count == 0)
            {
                return (0, SignalPhase.AllRed, int.MaxValue);
            }

            int cycle = CycleTicks;
            int t = (int)((tick + (ulong)(OffsetTicks % cycle + cycle)) % (ulong)cycle);
            for (int i = 0; i < Stages.Count; i++)
            {
                SignalStage stage = Stages[i];
                if (t < stage.GreenTicks)
                {
                    return (i, SignalPhase.Green, stage.GreenTicks - t);
                }

                t -= stage.GreenTicks;
                if (t < AmberTicks)
                {
                    return (i, SignalPhase.Amber, AmberTicks - t);
                }

                t -= AmberTicks;
                if (t < AllRedTicks)
                {
                    return (i, SignalPhase.AllRed, AllRedTicks - t);
                }

                t -= AllRedTicks;
            }

            return (Stages.Count - 1, SignalPhase.AllRed, 1);
        }

        /// <summary>
        /// A default plan for any intersection: approaches facing each other share a
        /// stage. Straight and right turns are protected, left turns and U-turns are
        /// permitted (they give way to oncoming traffic), and pedestrians cross every
        /// road the stage leaves alone.
        /// </summary>
        public static SignalPlan Opposing(TrafficNetwork network, int intersection, float greenSeconds = 25f)
        {
            Intersection node = network.Intersections[intersection];

            // Group incoming vehicle lanes into approaches by heading.
            var approaches = new List<(float2 heading, List<int> turns)>();
            foreach (int turnId in node.Turns)
            {
                Turn turn = network.Turns[turnId];
                if (turn.IsWalking)
                {
                    continue;
                }

                float2 heading = network.Lanes[turn.FromLane].Path.EndHeading;
                int found = -1;
                for (int i = 0; i < approaches.Count; i++)
                {
                    if (math.dot(approaches[i].heading, heading) > 0.9f)
                    {
                        found = i;
                        break;
                    }
                }

                if (found < 0)
                {
                    approaches.Add((heading, new List<int>()));
                    found = approaches.Count - 1;
                }

                approaches[found].turns.Add(turnId);
            }

            // Pair approaches that face each other.
            var plan = new SignalPlan();
            var used = new bool[approaches.Count];
            for (int i = 0; i < approaches.Count; i++)
            {
                if (used[i])
                {
                    continue;
                }

                used[i] = true;
                var stage = new SignalStage { GreenTicks = (int)math.round(greenSeconds * SimConstants.TicksPerSecond) };
                AddApproach(network, stage, approaches[i].turns);
                for (int j = i + 1; j < approaches.Count; j++)
                {
                    if (!used[j] && math.dot(approaches[i].heading, approaches[j].heading) < -0.9f)
                    {
                        used[j] = true;
                        AddApproach(network, stage, approaches[j].turns);
                        break;
                    }
                }

                plan.Stages.Add(stage);
            }

            // Pedestrians walk alongside the stage's straight traffic, across every road
            // it doesn't cross; turning vehicles that cross their path give way to them.
            foreach (SignalStage stage in plan.Stages)
            {
                var walks = new List<int>();
                foreach (int turnId in node.Turns)
                {
                    Turn turn = network.Turns[turnId];
                    if (turn.Kind != TurnKind.Crosswalk)
                    {
                        continue;
                    }

                    bool clear = true;
                    foreach (int vehicleTurn in stage.Protected)
                    {
                        if (network.Turns[vehicleTurn].Kind == TurnKind.Straight && turn.ConflictsWith(vehicleTurn))
                        {
                            clear = false;
                            break;
                        }
                    }

                    if (clear)
                    {
                        walks.Add(turnId);
                    }
                }

                for (int i = stage.Protected.Count - 1; i >= 0; i--)
                {
                    int vehicleTurn = stage.Protected[i];
                    foreach (int walk in walks)
                    {
                        if (network.Turns[walk].ConflictsWith(vehicleTurn))
                        {
                            stage.Protected.RemoveAt(i);
                            stage.Permitted.Add(vehicleTurn);
                            break;
                        }
                    }
                }

                stage.Protected.AddRange(walks);
            }

            return plan;
        }

        static void AddApproach(TrafficNetwork network, SignalStage stage, List<int> turns)
        {
            foreach (int turnId in turns)
            {
                TurnKind kind = network.Turns[turnId].Kind;
                (kind == TurnKind.Left || kind == TurnKind.UTurn ? stage.Permitted : stage.Protected).Add(turnId);
            }
        }

        /// <summary>Whether the plan lets <paramref name="turn"/> go in stage <paramref name="stage"/>, and how.</summary>
        public bool Allows(int stage, int turn, out bool isProtected)
        {
            SignalStage s = Stages[stage];
            isProtected = s.Protected.Contains(turn);
            return isProtected || s.Permitted.Contains(turn);
        }

        /// <summary>Checks every listed movement exists at the intersection.</summary>
        public void Validate(TrafficNetwork network, int intersection)
        {
            foreach (SignalStage stage in Stages)
            {
                foreach (int turn in stage.Protected)
                {
                    Check(turn);
                }

                foreach (int turn in stage.Permitted)
                {
                    Check(turn);
                }
            }

            void Check(int turn)
            {
                if (turn < 0 || turn >= network.Turns.Count || network.Turns[turn].Intersection != intersection)
                {
                    throw new ArgumentException($"Turn {turn} is not at intersection {intersection}.");
                }
            }
        }
    }
}
