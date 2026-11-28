using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Traffic;
using Unity.Entities;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// Signal pre-emption in saved games (issue #157): the junctions whose signals an
    /// emergency vehicle has called green, where each is in its clearance, green or
    /// release (<see cref="SignalPreemption.Write"/>); since version 2 (#430), then the
    /// junctions serving a tram or a bus (transit signal priority) or cooling down after
    /// one, in the same layout. Read right after the traffic (<see cref="TrafficSaveSection"/>,
    /// 520), on the traffic it loaded. A save without it had no junction pre-empted; one
    /// of version 1 had none serving transit.
    /// </summary>
    [SaveSection]
    public sealed class SignalPreemptionSaveSection : SaveSection
    {
        public override string Id => "traffic.preemption";

        /// <summary>1: emergency pre-emptions; 2: and transit signal priority (#430).</summary>
        public override int Version => 2;

        /// <summary>Just after the traffic it belongs to.</summary>
        public override int Order => 521;

        public override void Write(SaveWriter w)
        {
            TrafficSim sim = w.EntityManager.World?.GetExistingSystemManaged<TrafficSystem>()?.Sim;
            w.Out.Write(sim != null);
            if (sim == null)
            {
                return;
            }

            sim.Preemption.Write(w.Out);
            sim.TransitServed.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            if (!r.In.ReadBoolean())
            {
                return;
            }

            TrafficSim sim = r.EntityManager.World?.GetExistingSystemManaged<TrafficSystem>()?.Sim;
            var preemption = sim?.Preemption ?? new SignalPreemption(); // no traffic: read past it
            preemption.Read(r.In, SignalPreemption.SaveVersion);
            sim?.CheckPreemptions();
            if (r.Version >= 2)
            {
                SignalPreemption served = sim?.TransitServed ?? TransitPriority.NewServed();
                served.Read(r.In, SignalPreemption.SaveVersion);
                sim?.CheckTransitServed();
            }
            else
            {
                sim?.TransitServed.Clear();
            }
        }
    }
}
