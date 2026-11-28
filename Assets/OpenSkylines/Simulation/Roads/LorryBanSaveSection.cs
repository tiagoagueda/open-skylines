using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// Saves the roads' own heavy-traffic bans (issue #167, <see cref="LorryBans"/>, kept with the
    /// map): each banned road's persistent id and its ban, in id order, leaving out roads that are
    /// gone. District bans are policies, saved with them (<c>politics.policies</c>). A save from
    /// before has no bans.
    /// </summary>
    [SaveSection]
    public sealed class LorryBanSaveSection : SaveSection
    {
        public override string Id => "traffic.lorry_bans";
        public override int Version => LorryBans.Version;

        /// <summary>After the roads, before the traffic (the lanes are rebuilt with the bans on the next tick).</summary>
        public override int Order => 158;

        public override void Write(SaveWriter w)
        {
            var kept = new LorryBans();
            if (MapSession.HasMap)
            {
                EntityManager em = w.EntityManager;
                using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>());
                using NativeArray<Entity> segments = query.ToEntityArray(Allocator.Temp);
                var roads = new HashSet<ulong>();
                foreach (Entity e in segments)
                {
                    roads.Add(LaneNetworkSystem.SegmentKey(em, e));
                }

                foreach (KeyValuePair<ulong, LorryBan> e in MapSession.Current.LorryBans.Roads)
                {
                    if (roads.Contains(e.Key)) kept.SetRoad(e.Key, e.Value);
                }
            }

            kept.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            LorryBans bans = MapSession.HasMap ? MapSession.Current.LorryBans : new LorryBans();
            bans.Read(r.In, r.Version);
        }

        public override void ReadMissing(SaveReader r)
        {
            if (MapSession.HasMap) MapSession.Current.LorryBans.Clear();
        }
    }
}
