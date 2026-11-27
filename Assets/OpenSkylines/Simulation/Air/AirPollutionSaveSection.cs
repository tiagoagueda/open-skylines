using OpenSkylines.Core.Saving;

namespace OpenSkylines.Simulation.Air
{
    /// <summary>
    /// Saves the calendar hour the air was last stepped (<see cref="AirPollutionSession"/>),
    /// so a loaded city's air steps on exactly as the saved one's would. The
    /// field itself is a saved number layer, written by <c>core.number-layers</c>.
    /// A save without this section starts stepping from the hour it opens at.
    /// </summary>
    [SaveSection]
    public sealed class AirPollutionSaveSection : SaveSection
    {
        public override string Id => "environment.air";
        public override int Version => 1;

        /// <summary>After the number layers and the roads; nothing reads it but the air.</summary>
        public override int Order => 170;

        public override void Write(SaveWriter w)
        {
            w.Out.Write(AirPollutionSession.LastHour);
        }

        public override void Read(SaveReader r)
        {
            AirPollutionSession.Reset();
            AirPollutionSession.LastHour = r.In.ReadInt64();
        }

        public override void ReadMissing(SaveReader r) => AirPollutionSession.Reset();
    }
}
