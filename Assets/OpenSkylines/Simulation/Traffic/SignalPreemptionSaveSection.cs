using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Traffic;
using Unity.Entities;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// Signal pre-emption in saved games (issue #157): the junctions whose signals an
    /// emergency vehicle has called green, where each is in its clearance, green or
    /// release (<see cref="SignalPreemption.Write"/>). Read right after the traffic
    /// (<see cref="TrafficSaveSection"/>, 520), on the traffic it loaded. A save without
    /// it had no junction pre-empted.
    /// </summary>
    [SaveSection]
    public sealed class SignalPreemptionSaveSection : SaveSection
    {
        public override string Id => "traffic.preemption";
        public override int Version => SignalPreemption.SaveVersion;

        /// <summary>Just after the traffic it belongs to.</summary>
        public override int Order => 521;

        public override void Write(SaveWriter w)
        {
            TrafficSim sim = w.EntityManager.World?.GetExistingSystemManaged<TrafficSystem>()?.Sim;
            w.Out.Write(sim != null);
            sim?.Preemption.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            if (!r.In.ReadBoolean())
            {
                return;
            }

            TrafficSim sim = r.EntityManager.World?.GetExistingSystemManaged<TrafficSystem>()?.Sim;
            var preemption = sim?.Preemption ?? new SignalPreemption(); // no traffic: read past it
            preemption.Read(r.In, r.Version);
            sim?.CheckPreemptions();
        }
    }
}
