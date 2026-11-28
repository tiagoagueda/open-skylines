using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using Unity.Entities;

namespace OpenSkylines.Simulation.Underground
{
    /// <summary>
    /// The boxes of underground stations (<see cref="UndergroundStation"/>,
    /// issue #203): by station (a transport facility, saved with the others),
    /// the rails' level and the box's width, then each stair head's place and
    /// facing (<see cref="StationEntrance"/>). After the transport facilities,
    /// whose stations it refers to; a save without it opens with no
    /// underground stations' boxes (there were none before it).
    /// </summary>
    [SaveSection]
    public sealed class UndergroundStationSaveSection : SaveSection
    {
        public override string Id => "underground.stations";
        public override int Version => 1;
        public override int Order => 162;

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            List<Entity> stations = w.Owned(ComponentType.ReadOnly<UndergroundStation>());
            w.Out.Write(stations.Count);
            foreach (Entity e in stations)
            {
                UndergroundStation s = em.GetComponentData<UndergroundStation>(e);
                w.WriteEntity(e);
                w.Out.Write(s.RailLevel);
                w.Out.Write(s.BoxWidth);
                if (em.HasBuffer<StationEntrance>(e))
                {
                    DynamicBuffer<StationEntrance> entrances = em.GetBuffer<StationEntrance>(e, true);
                    w.Out.Write(entrances.Length);
                    foreach (StationEntrance x in entrances)
                    {
                        w.Write(x.Position);
                        w.Out.Write(x.Yaw);
                    }
                }
                else
                {
                    w.Out.Write(0);
                }
            }
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Entity e = r.ReadEntity();
                var s = new UndergroundStation { RailLevel = r.In.ReadSingle(), BoxWidth = r.In.ReadSingle() };
                int n = r.ReadCount(16, 4096, "a station's entrances");
                var entrances = new StationEntrance[n];
                for (int k = 0; k < n; k++)
                {
                    entrances[k] = new StationEntrance { Position = r.ReadFloat3(), Yaw = r.In.ReadSingle() };
                }

                if (e == Entity.Null || !em.Exists(e))
                {
                    continue;
                }

                em.AddComponentData(e, s);
                DynamicBuffer<StationEntrance> buffer = em.AddBuffer<StationEntrance>(e);
                foreach (StationEntrance x in entrances)
                {
                    buffer.Add(x);
                }
            }
        }
    }
}
