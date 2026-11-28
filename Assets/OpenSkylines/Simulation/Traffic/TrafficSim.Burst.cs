using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// The car-following step in Burst (#565; docs/PERFORMANCE.md, "Traffic step"), behind a
    /// switch that is off by default. Each tick the ticked vehicles' inputs to the Intelligent
    /// Driver Model (speed, gap and the leader's speed, the profile's constants) are gathered into
    /// a native array; a Burst job works out every acceleration from them with the very formula
    /// the managed step uses (<see cref="IdmMath.Accel"/>: additions, products, quotients, a
    /// square root and maxima only, so with no fused multiply-add and no reassociation, Burst's
    /// <see cref="FloatMode.Strict"/>, it can give the managed floats bit for bit); the rest of the
    /// step stays managed. Saves, replays and multiplayer peers must all run the same way, so the
    /// switch is a build-wide default (<see cref="BurstMovementByDefault"/>), turned on only once
    /// <c>TrafficBurstTests</c> has shown, on the machines that matter, that both ways agree.
    /// </summary>
    public sealed partial class TrafficSim
    {
        /// <summary>
        /// Whether new traffic works out car following in Burst. Off: the managed step, the reference.
        /// The same for every machine of a game (a build setting, not a player's), so not saved.
        /// </summary>
        public static bool BurstMovementByDefault = false;

        /// <summary>Whether this traffic works out car following in Burst (<see cref="BurstMovementByDefault"/>; tests set it to compare).</summary>
        public bool BurstMovement { get; set; } = BurstMovementByDefault;

        /// <summary>The car-following inputs of one ticked vehicle.</summary>
        IdmInput IdmInputOf(TrafficAgent agent)
        {
            AgentProfile p = agent.Profile;
            int trav = agent.CurrentStep.Traversable;
            float v = agent.Speed;
            float v0 = FreeSpeed(agent, trav);
            (float gap, float leaderSpeed, bool vehicle) = GapAhead(agent);
            var input = new IdmInput
            {
                Accel = p.Accel,
                Decel = p.Decel,
                MinGap = p.MinGap,
                Headway = p.Headway,
                HeadwayFactor = HeadwayOf(agent.Mode, trav),
                V = v,
                LeaderSpeed = leaderSpeed,
                Gap = gap,
                Free = 1f - math.pow(v / v0, 4f), // math.pow is not the same in Burst: worked out here
                Desired = float.NaN,
            };

            if (!float.IsPositiveInfinity(gap) && vehicle && p.MovingBlockMargin > 0f)
            {
                // A metro train on moving blocks (#205): its desired gap comes from its braking, worked out here.
                input.Desired = Core.Rail.MovingBlock.DesiredGap(v, leaderSpeed, p.Accel, p.Decel, p.MovingBlockMargin);
            }

            return input;
        }

        /// <summary>
        /// <see cref="MoveTicked"/>'s first half in Burst: every ticked agent's acceleration, from
        /// everyone's positions at the start of the tick, into <c>m_Accel</c>.
        /// </summary>
        void AccelerationsInBurst(int count)
        {
            var inputs = new NativeArray<IdmInput>(count, Allocator.TempJob);
            var accels = new NativeArray<float>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            var vehicle = new NativeArray<bool>(count, Allocator.TempJob);
            try
            {
                for (int i = 0; i < count; i++)
                {
                    TrafficAgent agent = m_Agents[m_Active[i]];
                    if (agent.Ticked && !agent.Finished && agent.IsVehicle)
                    {
                        inputs[i] = IdmInputOf(agent);
                        vehicle[i] = true;
                    }
                }

                new IdmJob { Inputs = inputs, Accel = accels }.Schedule(count, 64).Complete();

                for (int i = 0; i < count; i++)
                {
                    TrafficAgent agent = m_Agents[m_Active[i]];
                    if (agent.Ticked && !agent.Finished)
                    {
                        m_Accel[i] = vehicle[i] ? math.min(accels[i], LetInAccel(agent)) : 0f; // LetInAccel: TrafficSim.LaneChanges.cs
                    }
                }
            }
            finally
            {
                inputs.Dispose();
                accels.Dispose();
                vehicle.Dispose();
            }
        }

        [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard, CompileSynchronously = true)]
        struct IdmJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<IdmInput> Inputs;
            [WriteOnly] public NativeArray<float> Accel;

            public void Execute(int index) => Accel[index] = IdmMath.Accel(Inputs[index]);
        }
    }

    /// <summary>One vehicle's inputs to the Intelligent Driver Model, as the managed step reads them (blittable, for Burst).</summary>
    public struct IdmInput
    {
        public float Accel;
        public float Decel;
        public float MinGap;
        public float Headway;
        public float HeadwayFactor;
        public float V;
        public float LeaderSpeed;

        /// <summary>Bumper gap to the obstacle ahead; positive infinity for none.</summary>
        public float Gap;

        /// <summary>1 - (v / v0)^4, worked out by the caller.</summary>
        public float Free;

        /// <summary>The desired gap when the caller worked it out (moving blocks), else NaN.</summary>
        public float Desired;
    }

    /// <summary>The Intelligent Driver Model's acceleration, shared by the managed step and the Burst job (#565).</summary>
    public static class IdmMath
    {
        /// <summary>
        /// Acceleration towards the free speed behind the gap ahead, in the managed step's exact
        /// order of operations (do not reorder: the floats must stay the same).
        /// </summary>
        public static float Accel(in IdmInput x)
        {
            if (x.Gap == float.PositiveInfinity)
            {
                return x.Accel * x.Free;
            }

            float s = math.max(x.Gap, 0.01f);
            float desired = !math.isnan(x.Desired)
                ? x.Desired
                : x.MinGap + math.max(0f, x.V * x.Headway * x.HeadwayFactor + x.V * (x.V - x.LeaderSpeed) / (2f * math.sqrt(x.Accel * x.Decel)));
            float accel = x.Accel * (x.Free - (desired / s) * (desired / s));
            return math.max(accel, -9f);
        }
    }
}
