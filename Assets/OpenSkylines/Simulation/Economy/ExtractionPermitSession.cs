using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;

namespace OpenSkylines.Simulation.Economy
{
    /// <summary>
    /// The game's environmental permits (issue #136, <see cref="ExtractionPermits"/>)
    /// for the map open now. A new map starts with none; <c>geology.permits</c>
    /// saves and reads them. <c>FirmSitesHookupSystem</c> hands them to the
    /// economy's extraction sites and gives the sites working in a save from
    /// before permits theirs.
    /// </summary>
    public static class ExtractionPermitSession
    {
        static ExtractionPermits s_Permits;
        static TerrainMap s_Map;

        /// <summary>The permits of the map open now (made empty for a new map).</summary>
        public static ExtractionPermits Current
        {
            get
            {
                TerrainMap map = MapSession.Current;
                if (s_Permits == null || s_Map != map)
                {
                    s_Permits = new ExtractionPermits();
                    s_Map = map;
                }

                return s_Permits;
            }
        }

        /// <summary>The permits read from a save, for the map open now.</summary>
        public static void Set(ExtractionPermits permits)
        {
            s_Permits = permits ?? new ExtractionPermits();
            s_Map = MapSession.Current;
        }

        public static void Reset() => Set(null);

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Permits = null;
            s_Map = null;
        }
    }

    /// <summary>
    /// The environmental permits (issue #136, <see cref="ExtractionPermits.Write"/>):
    /// the format, the next id, then each permit's id, resource, centre,
    /// radius, day granted and whether it was grandfathered. A save without
    /// this section is from before permits: the extraction sites working in it
    /// are given permits over their premises on the first tick
    /// (<see cref="ExtractionPermits.FromOlderSave"/>), so they carry on.
    /// </summary>
    [SaveSection]
    public sealed class ExtractionPermitSaveSection : SaveSection
    {
        public override string Id => "geology.permits";
        public override int Version => 1;

        /// <summary>After the map and the surveys.</summary>
        public override int Order => 172;

        public override void Write(SaveWriter w) => ExtractionPermitSession.Current.Write(w.Out);

        public override void Read(SaveReader r) => ExtractionPermitSession.Set(ExtractionPermits.Read(r.In));

        public override void ReadMissing(SaveReader r) => ExtractionPermitSession.Set(ExtractionPermits.FromOlderSave());
    }
}
