using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Utilities;
using Unity.Entities;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// A gas well's running state (issue #256, <see cref="GasWells"/>): the gas
    /// it has given since it last took from the deposits, and what was left
    /// in its reach then, from which its rate follows until the next. Added by
    /// <see cref="UtilitySystem"/> at a well's first solve, saved by
    /// <see cref="GasWellSaveSection"/>.
    /// </summary>
    public struct GasWellState : IComponentData
    {
        /// <summary>Gas given but not yet taken out of the deposits, tonnes.</summary>
        public double PendingTonnes;

        /// <summary>Natural gas left within reach when last measured, tonnes.</summary>
        public double RemainingTonnes;

        /// <summary>Whether <see cref="RemainingTonnes"/> has been measured (false before the well's first solve).</summary>
        public bool Measured;
    }

    /// <summary>
    /// The gas wells' running state (issue #256): on each well's facility
    /// (saved by <see cref="UtilitySaveSection"/>, read before this). A save
    /// without it measures every well afresh at its first solve. What the
    /// wells took out is in the deposits' saved extraction layers.
    /// </summary>
    [SaveSection]
    public sealed class GasWellSaveSection : SaveSection
    {
        public override string Id => "utilities.gas-wells";
        public override int Version => 1;

        /// <summary>After the utility networks (150).</summary>
        public override int Order => 152;

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            List<Entity> wells = w.Owned(ComponentType.ReadOnly<GasWellState>(), ComponentType.ReadOnly<UtilityFacility>());
            w.Out.Write(wells.Count);
            foreach (Entity e in wells)
            {
                GasWellState s = em.GetComponentData<GasWellState>(e);
                w.WriteEntity(e);
                w.Out.Write(s.PendingTonnes);
                w.Out.Write(s.RemainingTonnes);
                w.Out.Write(s.Measured);
            }
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Entity e = r.ReadEntity();
                var s = new GasWellState { PendingTonnes = r.In.ReadDouble(), RemainingTonnes = r.In.ReadDouble(), Measured = r.In.ReadBoolean() };
                if (e == Entity.Null || !em.Exists(e))
                {
                    continue;
                }

                if (em.HasComponent<GasWellState>(e)) em.SetComponentData(e, s);
                else em.AddComponentData(e, s);
            }
        }
    }
}
