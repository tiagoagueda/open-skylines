using OpenSkylines.Core.Saving;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// Saves the movable bridges (#39, <see cref="MovableBridgeSession"/>): the
    /// second last stepped and every bridge with its site, opening rules, phase,
    /// how open it is, the boats that asked it to open and its counts, in id
    /// order, so a loaded city opens and shuts its bridges exactly as the saved
    /// one would. The sites are found on the map again after loading and matched
    /// by their keys (the road segment's persistent id, the placed asset's id).
    /// A save from before has no movable bridges yet: they are found shut.
    /// </summary>
    [SaveSection]
    public sealed class MovableBridgeSaveSection : SaveSection
    {
        public override string Id => "roads.movable-bridges";
        public override int Version => 1;

        /// <summary>After the roads and placed assets, before the traffic (whose barriers it sets).</summary>
        public override int Order => 160;

        public override void Write(SaveWriter w)
        {
            w.Out.Write(MovableBridgeSession.LastSecond);
            MovableBridgeSession.Bridges.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            MovableBridgeSession.Reset();
            long last = r.In.ReadInt64();
            MovableBridgeSession.Bridges.Read(r.In);
            MovableBridgeSession.LastSecond = last;
        }

        public override void ReadMissing(SaveReader r) => MovableBridgeSession.Reset();
    }
}
