using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// Road incidents in saved games (issue #580, <see cref="RoadIncidentLog.Write"/>):
    /// the vehicles stopped in their lanes by crashes or flood water, by agent,
    /// with when each is cleared, where it stands, the water over it and what
    /// of its people has been drawn, and the totals. Read after the traffic
    /// (<see cref="TrafficSaveSection"/>, 520) on the traffic it loaded;
    /// incidents whose vehicle is no longer on the road are dropped. A save
    /// without it had none.
    /// </summary>
    [SaveSection]
    public sealed class RoadIncidentsSaveSection : SaveSection
    {
        public override string Id => "traffic.incidents";

        /// <summary>2: the log's format 3, with the places of past incidents (<see cref="AccidentHistory"/>).</summary>
        public override int Version => 2;

        /// <summary>After the traffic (520), its pre-emptions (521) and signal control (522).</summary>
        public override int Order => 523;

        public override void Write(SaveWriter w)
        {
            TrafficSim sim = w.EntityManager.World?.GetExistingSystemManaged<TrafficSystem>()?.Sim;
            w.Out.Write(sim != null);
            sim?.Incidents.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            if (!r.In.ReadBoolean())
            {
                return;
            }

            RoadIncidentLog log = RoadIncidentLog.Read(r.In);
            r.EntityManager.World?.GetExistingSystemManaged<TrafficSystem>()?.Sim?.RestoreIncidents(log);
        }

        public override void ReadMissing(SaveReader r) =>
            r.EntityManager.World?.GetExistingSystemManaged<TrafficSystem>()?.Sim?.RestoreIncidents(null);
    }
}
