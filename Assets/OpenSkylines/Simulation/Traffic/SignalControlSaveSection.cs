using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Traffic;
using Unity.Entities;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// Actuated and adaptive signals in saved games (issue #162): each controlled
    /// junction's stage, phase and when it ends, and adaptive control's splits and the
    /// flows counted this cycle (<see cref="SignalControl.Write"/>). Read after the
    /// traffic (<see cref="TrafficSaveSection"/>, 520) and its pre-emptions (521), on the
    /// traffic it loaded. A save without it had none running: they start where their
    /// fixed-time plan is.
    /// </summary>
    [SaveSection]
    public sealed class SignalControlSaveSection : SaveSection
    {
        public override string Id => "traffic.signal-control";
        public override int Version => SignalControl.SaveVersion;

        /// <summary>Just after the traffic it belongs to.</summary>
        public override int Order => 522;

        public override void Write(SaveWriter w)
        {
            TrafficSim sim = w.EntityManager.World?.GetExistingSystemManaged<TrafficSystem>()?.Sim;
            w.Out.Write(sim != null);
            sim?.SignalControl.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            if (!r.In.ReadBoolean())
            {
                return;
            }

            TrafficSim sim = r.EntityManager.World?.GetExistingSystemManaged<TrafficSystem>()?.Sim;
            var control = sim?.SignalControl ?? new SignalControl(); // no traffic: read past it
            control.Read(r.In, r.Version);
            sim?.CheckSignalControl();
        }
    }
}
