using System;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Core.Rail
{
    /// <summary>
    /// Moving-block signalling for metros (#205), like CBTC: instead of one train per
    /// block of track, a metro train may follow the one ahead into the same block,
    /// keeping its braking distance and a safety margin behind that train's tail.
    /// <para>
    /// Only metro lines (<see cref="TransitMode.Metro"/>) work this way, and only on
    /// one-way track that is not a single-track section. A block a train of another
    /// kind holds is held whole, as under fixed blocks, and a metro train asking
    /// for track a fixed-block train holds waits like any other, so trains of both
    /// kinds share track safely where metro and other lines meet. A metro train
    /// standing in a block (at a platform) keeps the rest of the block ahead of it:
    /// a follower may only come up behind it, to its margin short of its tail, and
    /// wait there until it leaves.
    /// </para>
    /// </summary>
    public static class MovingBlock
    {
        /// <summary>Metres a moving-block train keeps behind the tail of the train ahead beyond its braking distance (position uncertainty and overlap).</summary>
        public const float MarginMetres = 50f;

        /// <summary>Whether a line's trains run on moving blocks: metro lines.</summary>
        public static bool Uses(TransitMode mode) => mode == TransitMode.Metro;

        /// <summary>Metres a train at <paramref name="speed"/> (m/s) needs to stop braking at <paramref name="decel"/> (m/s²).</summary>
        public static float BrakingDistance(float speed, float decel) =>
            speed <= 0f ? 0f : speed * speed / (2f * Math.Max(0.1f, decel));

        /// <summary>The gap a moving-block train keeps to the tail of the train ahead: its braking distance plus <paramref name="margin"/>.</summary>
        public static float SafeGap(float speed, float decel, float margin = MarginMetres) =>
            margin + BrakingDistance(speed, decel);

        /// <summary>
        /// The gap a moving-block train aims for in the car-following model: <see cref="SafeGap"/>,
        /// plus the intelligent-driver term for closing on a slower train ahead, so it eases off
        /// smoothly instead of braking hard at the last moment.
        /// </summary>
        public static float DesiredGap(float speed, float leaderSpeed, float accel, float decel, float margin = MarginMetres)
        {
            float closing = speed * (speed - leaderSpeed) / (2f * (float)Math.Sqrt(Math.Max(0.01f, accel * decel)));
            return margin + Math.Max(0f, BrakingDistance(speed, decel) + closing);
        }

        /// <summary>
        /// The shortest time between two trains passing one point at <paramref name="speed"/>
        /// on moving blocks: the follower's front must stay its safe gap behind the leader's tail.
        /// </summary>
        public static float HeadwaySeconds(float speed, float decel, float trainLength, float margin = MarginMetres) =>
            speed <= 0f ? float.PositiveInfinity : (trainLength + SafeGap(speed, decel, margin)) / speed;

        /// <summary>
        /// The same under fixed blocks of <paramref name="blockMetres"/>: the follower may enter a
        /// block only once the leader's tail has left it, and must be able to stop short of it, so
        /// it runs a block plus its braking distance plus a train length behind.
        /// </summary>
        public static float FixedBlockHeadwaySeconds(float speed, float decel, float trainLength, float blockMetres) =>
            speed <= 0f ? float.PositiveInfinity : (trainLength + blockMetres + BrakingDistance(speed, decel)) / speed;

        /// <summary>What a train asking for a block knows about one other train that holds it.</summary>
        public struct Holder
        {
            /// <summary>The holder runs on moving blocks (a metro train).</summary>
            public bool MovingBlock;

            /// <summary>The holder is on its way (not standing at a platform or a passing place).</summary>
            public bool Moving;

            /// <summary>The holder is already on the asker's way, ahead of it, so the asker can only come up behind it.</summary>
            public bool AheadOnWay;

            /// <summary>The holder's leg ends in this block: it will stand there.</summary>
            public bool StopsInBlock;

            /// <summary>The asker's leg ends in this block, short of where the holder stands or will stand (its tail, less the margin).</summary>
            public bool AskerStopsShort;

            /// <summary>The holder is behind the asker, clear of its tail, on the track the asker sets off on: it can only follow.</summary>
            public bool BehindAsker;
        }

        /// <summary>
        /// Whether a moving-block train may share a block with <paramref name="holder"/>: the block
        /// is <paramref name="shareable"/> (one-way, not a single-track section), the holder too runs
        /// on moving blocks, and either it is behind the asker, or it is on its way ahead of the asker
        /// and will not stand in the block where the asker would run into it, or it stands there and
        /// the asker stops short of it.
        /// </summary>
        public static bool MayShare(bool shareable, Holder holder) =>
            shareable && holder.MovingBlock &&
            (holder.BehindAsker ||
             (holder.Moving ? holder.AheadOnWay && (!holder.StopsInBlock || holder.AskerStopsShort) : holder.AskerStopsShort));

        /// <summary>
        /// Where a follower waits behind a train that stands, or will stand, with its tail at
        /// <paramref name="tail"/> metres along the lane: the margin and a metre short of it, or -1 when
        /// that is not ahead of <paramref name="from"/> (the follower's front, or -1 coming from another lane).
        /// </summary>
        public static float WaitBehind(float tail, float from, float margin = MarginMetres)
        {
            float at = tail - margin - 1f;
            return at > from + 1f && at > 0f ? at : -1f;
        }
    }
}
