using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Utilities;
using Unity.Entities;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// A battery or pumped-storage plant's state (issue #248, <see cref="PowerStorage"/>):
    /// the energy it holds and what it gave and took at the last solve. Added
    /// by <see cref="UtilitySystem"/> at the plant's first solve (a new plant
    /// starts empty), saved by <see cref="PowerStorageSaveSection"/>.
    /// </summary>
    public struct PowerStorageState : IComponentData
    {
        /// <summary>Energy it holds that it can give back, watt-hours.</summary>
        public long StoredWh;

        /// <summary>What it can hold now, watt-hours (<see cref="PowerStorage.EnergyRatingWh"/>), for the panel.</summary>
        public long EnergyWh;

        /// <summary>Electricity it gave at the last solve, watts.</summary>
        public long OutputW;

        /// <summary>Electricity it took in to charge at the last solve, watts.</summary>
        public long ChargeW;
    }

    /// <summary>
    /// The storage plants' state (issue #248): each plant's stored energy and
    /// what it gave and took at the last solve, on the plant's facility (saved
    /// by <see cref="UtilitySaveSection"/>, read before this). A save without
    /// it starts every storage plant empty.
    /// </summary>
    [SaveSection]
    public sealed class PowerStorageSaveSection : SaveSection
    {
        public override string Id => "utilities.power-storage";
        public override int Version => 1;

        /// <summary>After the utility networks (150) and the power plants (152).</summary>
        public override int Order => 154;

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            List<Entity> plants = w.Owned(ComponentType.ReadOnly<PowerStorageState>(), ComponentType.ReadOnly<UtilityFacility>());
            w.Out.Write(plants.Count);
            foreach (Entity e in plants)
            {
                PowerStorageState s = em.GetComponentData<PowerStorageState>(e);
                w.WriteEntity(e);
                w.Out.Write(s.StoredWh);
                w.Out.Write(s.EnergyWh);
                w.Out.Write(s.OutputW);
                w.Out.Write(s.ChargeW);
            }
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Entity e = r.ReadEntity();
                var s = new PowerStorageState
                {
                    StoredWh = r.In.ReadInt64(),
                    EnergyWh = r.In.ReadInt64(),
                    OutputW = r.In.ReadInt64(),
                    ChargeW = r.In.ReadInt64(),
                };

                if (e == Entity.Null || !em.Exists(e))
                {
                    continue;
                }

                if (em.HasComponent<PowerStorageState>(e)) em.SetComponentData(e, s);
                else em.AddComponentData(e, s);
            }
        }
    }
}
