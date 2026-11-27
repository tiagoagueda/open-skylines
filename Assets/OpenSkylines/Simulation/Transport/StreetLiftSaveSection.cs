using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Public street lifts (<see cref="StreetLift"/>): type, foot, top landing
    /// and price, in persistent-id order. Their links into the walking network
    /// are derived again when traffic builds its lanes, which it does after this
    /// section (Order 167, before <c>traffic.agents</c>), so saved pedestrians
    /// on a lift find its walkway. A save without it opens with no lifts.
    /// </summary>
    [SaveSection]
    public sealed class StreetLiftSaveSection : SaveSection
    {
        public override string Id => "transport.lifts";
        public override int Version => 1;
        public override int Order => 167;

        public override ComponentType[] OwnedComponents => new[] { ComponentType.ReadOnly<StreetLift>() };

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            List<Entity> lifts = w.Owned(ComponentType.ReadOnly<StreetLift>());
            w.Out.Write(lifts.Count);
            foreach (Entity e in lifts)
            {
                StreetLift l = em.GetComponentData<StreetLift>(e);
                w.WriteOwned(e);
                w.Out.Write(l.Type.ToString());
                w.Write(l.Bottom);
                w.Write(l.Top);
                w.Out.Write(l.CostCents);
            }
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Entity e = r.ReadEntity();
                var lift = new StreetLift
                {
                    Type = new FixedString64Bytes(r.In.ReadString()),
                    Bottom = r.ReadFloat3(),
                    Top = r.ReadFloat3(),
                    CostCents = r.In.ReadInt64(),
                };
                if (e != Entity.Null)
                {
                    em.AddComponentData(e, lift);
                }
            }

            StreetLiftEditor.Touch();
        }

        public override void ReadMissing(SaveReader r) => StreetLiftEditor.Touch();
    }
}
