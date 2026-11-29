using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Funiculars (<see cref="Funicular"/>): type, number, stations, the track
    /// as surveyed, the tick it opened (where the cars are follows from it),
    /// what it cost, and today's and yesterday's riders, fares and costs, and from
    /// version 2 its colour (#828). A save without it opens with no funiculars.
    /// </summary>
    [SaveSection]
    public sealed class FunicularSaveSection : SaveSection
    {
        public override string Id => "transport.funiculars";
        public override int Version => 2;

        /// <summary>After the transport facilities (160) and the malls (165).</summary>
        public override int Order => 166;

        public override ComponentType[] OwnedComponents => new[] { ComponentType.ReadOnly<Funicular>() };

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            List<Entity> lines = w.Owned(ComponentType.ReadOnly<Funicular>());
            w.Out.Write(lines.Count);
            foreach (Entity e in lines)
            {
                Funicular f = em.GetComponentData<Funicular>(e);
                w.WriteOwned(e);
                w.Out.Write(f.Type.ToString());
                w.Out.Write(f.Number);
                w.Write(f.Bottom);
                w.Write(f.Top);
                w.Out.Write(f.LengthM);
                w.Out.Write(f.RiseM);
                w.Out.Write(f.SteepestPct);
                w.Out.Write(f.OpenedTick);
                w.Out.Write(f.CostCents);
                w.Out.Write(f.RidersToday);
                w.Out.Write(f.RidersYesterday);
                w.Out.Write(f.FaresToday);
                w.Out.Write(f.FaresYesterday);
                w.Out.Write(f.CostToday);
                w.Out.Write(f.CostYesterday);
                w.Out.Write(f.Colour);
            }
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Entity e = r.ReadEntity();
                em.AddComponentData(e, new Funicular
                {
                    Type = new FixedString64Bytes(r.In.ReadString()),
                    Number = r.In.ReadInt32(),
                    Bottom = r.ReadFloat3(),
                    Top = r.ReadFloat3(),
                    LengthM = r.In.ReadSingle(),
                    RiseM = r.In.ReadSingle(),
                    SteepestPct = r.In.ReadSingle(),
                    OpenedTick = r.In.ReadUInt64(),
                    CostCents = r.In.ReadInt64(),
                    RidersToday = r.In.ReadInt32(),
                    RidersYesterday = r.In.ReadInt32(),
                    FaresToday = r.In.ReadInt64(),
                    FaresYesterday = r.In.ReadInt64(),
                    CostToday = r.In.ReadInt64(),
                    CostYesterday = r.In.ReadInt64(),
                    // Object initialisers run in order: read after the day's figures.
                    Colour = r.Version >= 2 ? r.In.ReadInt32() : 0,
                });
            }

            FunicularLines.Version++;
            r.EntityManager.World.GetExistingSystemManaged<FunicularSystem>()?.Invalidate();
        }
    }
}
