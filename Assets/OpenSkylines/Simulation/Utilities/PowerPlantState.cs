using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Utilities;
using Unity.Entities;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// A dispatched power plant's running state (issue #247, <see cref="PowerPlants"/>):
    /// what it gave at the last solve, from which its ramp starts at the next,
    /// and whether its gas reached it. Added by <see cref="UtilitySystem"/> at a
    /// plant's first solve, saved by <see cref="PowerPlantSaveSection"/>.
    /// </summary>
    public struct PowerPlantState : IComponentData
    {
        /// <summary>Electricity it gave at the last solve, watts.</summary>
        public long OutputW;

        /// <summary>Gas plants: the gas network could not give it what it burnt at the last solve, so it gives nothing at the next.</summary>
        public bool FuelShort;
    }

    /// <summary>
    /// The dispatched power plants' running state (issue #247): each plant's
    /// output at the last solve and whether its gas was short, on the plant's
    /// facility (saved by <see cref="UtilitySaveSection"/>, read before this).
    /// A save without it starts every plant cold.
    /// </summary>
    [SaveSection]
    public sealed class PowerPlantSaveSection : SaveSection
    {
        public override string Id => "utilities.power-plants";
        public override int Version => 1;

        /// <summary>After the utility networks (150) and the solar plants (151).</summary>
        public override int Order => 152;

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            List<Entity> plants = w.Owned(ComponentType.ReadOnly<PowerPlantState>(), ComponentType.ReadOnly<UtilityFacility>());
            w.Out.Write(plants.Count);
            foreach (Entity e in plants)
            {
                PowerPlantState s = em.GetComponentData<PowerPlantState>(e);
                w.WriteEntity(e);
                w.Out.Write(s.OutputW);
                w.Out.Write(s.FuelShort);
            }
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Entity e = r.ReadEntity();
                var s = new PowerPlantState { OutputW = r.In.ReadInt64(), FuelShort = r.In.ReadBoolean() };
                if (e == Entity.Null || !em.Exists(e))
                {
                    continue;
                }

                if (em.HasComponent<PowerPlantState>(e)) em.SetComponentData(e, s);
                else em.AddComponentData(e, s);
            }
        }
    }
}
