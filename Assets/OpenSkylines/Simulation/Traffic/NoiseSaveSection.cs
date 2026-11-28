using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Traffic;
using Unity.Entities;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// Saves what the traffic noise is built from (<see cref="NoiseSession"/>):
    /// the hour last counted, how many hourly counts are pending, and each
    /// segment's mean traffic and pending counts, in persistent-id order. The
    /// noise layers are derived and not saved: <see cref="NoiseSystem"/>
    /// rebuilds them from this on the first tick, the same as the saved game
    /// had them. A save from before starts with no noise (it builds up over
    /// the first hours).
    /// </summary>
    [SaveSection]
    public sealed class NoiseSaveSection : SaveSection
    {
        public override string Id => "traffic.noise";
        public override int Version => 1;

        /// <summary>After the roads and the road wear.</summary>
        public override int Order => 161;

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            w.Out.Write(NoiseSession.LastHour);
            w.Out.Write(NoiseSession.PendingCounts);
            WriteSegments(w, em, NoiseSession.Average);
            WriteSegments(w, em, NoiseSession.Pending);
        }

        static void WriteSegments(SaveWriter w, EntityManager em, IReadOnlyDictionary<Entity, SegmentTraffic> segments)
        {
            var roads = new List<(ulong id, Entity e)>();
            foreach (Entity e in segments.Keys)
            {
                if (em.Exists(e))
                {
                    roads.Add((PersistentIds.Of(em, e), e));
                }
            }

            roads.Sort((a, b) => a.id.CompareTo(b.id));
            w.Out.Write(roads.Count);
            foreach ((ulong _, Entity e) in roads)
            {
                SegmentTraffic t = segments[e];
                w.WriteEntity(e);
                w.Out.Write(t.Light);
                w.Out.Write(t.Heavy);
                w.Out.Write(t.Trains);
                w.Out.Write(t.Trams);
            }
        }

        static Dictionary<Entity, SegmentTraffic> ReadSegments(SaveReader r)
        {
            int count = r.ReadCount(8 + 4 * 4, what: "the noisy segments");
            var segments = new Dictionary<Entity, SegmentTraffic>(count);
            for (int i = 0; i < count; i++)
            {
                Entity e = r.ReadEntity();
                var t = new SegmentTraffic(r.In.ReadSingle(), r.In.ReadSingle(), r.In.ReadSingle(), r.In.ReadSingle());
                if (e != Entity.Null)
                {
                    segments[e] = t;
                }
            }

            return segments;
        }

        public override void Read(SaveReader r)
        {
            NoiseSession.Reset();
            long lastHour = r.In.ReadInt64();
            int pendingCounts = r.In.ReadInt32();
            Dictionary<Entity, SegmentTraffic> average = ReadSegments(r);
            Dictionary<Entity, SegmentTraffic> pending = ReadSegments(r);
            NoiseSession.Set(average, pending, pendingCounts, lastHour);
        }

        public override void ReadMissing(SaveReader r) => NoiseSession.Reset();
    }
}
