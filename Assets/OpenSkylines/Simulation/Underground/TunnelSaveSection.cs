using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Underground;
using Unity.Entities;

namespace OpenSkylines.Simulation.Underground
{
    /// <summary>
    /// How each road tunnel was built (<see cref="RoadTunnel"/>): its dig
    /// method and bore layout, by segment. After the roads, whose segments it
    /// refers to.
    /// </summary>
    [SaveSection]
    public sealed class TunnelSaveSection : SaveSection
    {
        public override string Id => "core.tunnels";
        // v3: RoadTunnel.Stretch (the segment split from its approaches at the portals).
        // v4: RoadTunnel.WorksStartMs and WorksDays (construction over time).
        // v5: RoadTunnel.Adr, Fire, ClosedUntilMs and NextMaintenanceDay (dangerous goods, fires, maintenance; issue #235).
        public override int Version => 5;
        public override int Order => 105;

        public override void Write(SaveWriter w)
        {
            List<Entity> segments = w.Owned(ComponentType.ReadOnly<RoadTunnel>());
            w.Out.Write(segments.Count);
            foreach (Entity segment in segments)
            {
                RoadTunnel t = w.EntityManager.GetComponentData<RoadTunnel>(segment);
                w.WriteEntity(segment);
                w.Out.Write((byte)t.Method);
                w.Out.Write((byte)t.Layout);
                w.Out.Write(t.UpkeepPerYearCents);
                w.Out.Write(t.LoadKw);
                w.Out.Write(t.Stretch);
                w.Out.Write(t.WorksStartMs);
                w.Out.Write(t.WorksDays);
                w.Out.Write((byte)t.Adr);
                w.Out.Write((byte)t.Fire);
                w.Out.Write(t.ClosedUntilMs);
                w.Out.Write(t.NextMaintenanceDay);
            }

            // v5: tunnel operations (issue #235): the day last checked, the fires so far, what their repairs cost.
            w.Out.Write(TunnelOperationsSession.LastDay);
            w.Out.Write(TunnelOperationsSession.Fires.Length);
            foreach (int n in TunnelOperationsSession.Fires) w.Out.Write(n);
            w.Out.Write(TunnelOperationsSession.RepairsPaidCents);
        }

        public override void Read(SaveReader r)
        {
            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Entity segment = r.ReadEntity();
                var t = new RoadTunnel { Method = (DigMethod)r.In.ReadByte(), Layout = (TunnelLayout)r.In.ReadByte() };
                if (r.Version >= 2)
                {
                    t.UpkeepPerYearCents = r.In.ReadInt64();
                    t.LoadKw = r.In.ReadSingle();
                }

                if (r.Version >= 3)
                {
                    t.Stretch = r.In.ReadBoolean();
                }

                if (r.Version >= 4)
                {
                    // Older tunnels were built at once: open.
                    t.WorksStartMs = r.In.ReadInt64();
                    t.WorksDays = r.In.ReadInt32();
                }

                if (r.Version >= 5)
                {
                    // Older tunnels follow the rules' category, are not on fire and are scheduled for maintenance when next checked.
                    t.Adr = TunnelDangerousGoods.Clean((TunnelAdr)r.In.ReadByte());
                    t.Fire = (TunnelFireKind)r.In.ReadByte();
                    t.ClosedUntilMs = r.In.ReadInt64();
                    t.NextMaintenanceDay = r.In.ReadInt64();
                }

                if (segment != Entity.Null && r.EntityManager.Exists(segment))
                {
                    r.EntityManager.AddComponentData(segment, t);
                }
            }

            TunnelOperationsSession.Reset();
            if (r.Version >= 5)
            {
                TunnelOperationsSession.LastDay = r.In.ReadInt64();
                int kinds = r.In.ReadInt32();
                if (kinds < 0 || kinds > 64)
                {
                    throw new System.IO.InvalidDataException($"The save counts {kinds} kinds of tunnel fire.");
                }

                for (int k = 0; k < kinds; k++)
                {
                    int n = r.In.ReadInt32();
                    if (k < TunnelOperationsSession.Fires.Length) TunnelOperationsSession.Fires[k] = n;
                }

                TunnelOperationsSession.RepairsPaidCents = r.In.ReadInt64();
            }
        }

        /// <summary>A save without tunnels' section: tunnel operations start afresh.</summary>
        public override void ReadMissing(SaveReader r) => TunnelOperationsSession.Reset();
    }
}
