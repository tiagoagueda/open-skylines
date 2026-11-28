using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;

namespace OpenSkylines.Simulation.Economy
{
    /// <summary>
    /// The city's oil pipelines (issue #255, <see cref="OilPipelines"/>) for the
    /// map open now. A new map starts with none; <c>economy.pipelines</c> saves
    /// and reads them. <c>EconomySystem</c> hands them to the economy, which
    /// trades crude oil and fuel through them.
    /// </summary>
    public static class OilPipelineSession
    {
        static OilPipelines s_Pipelines;
        static TerrainMap s_Map;

        /// <summary>The pipelines of the map open now (made empty for a new map).</summary>
        public static OilPipelines Current
        {
            get
            {
                TerrainMap map = MapSession.Current;
                if (s_Pipelines == null || s_Map != map)
                {
                    s_Pipelines = new OilPipelines();
                    s_Map = map;
                    Bound(s_Pipelines);
                }

                return s_Pipelines;
            }
        }

        /// <summary>The pipelines read from a save, for the map open now.</summary>
        public static void Set(OilPipelines pipelines)
        {
            s_Pipelines = pipelines ?? new OilPipelines();
            s_Map = MapSession.Current;
            Bound(s_Pipelines);
        }

        public static void Reset() => Set(null);

        /// <summary>The map's edges, where pipelines leave the map.</summary>
        static void Bound(OilPipelines pipelines)
        {
            if (!MapSession.HasMap) return;
            var min = MapSession.Current.Definition.Min;
            var max = MapSession.Current.Definition.Max;
            pipelines.SetBounds(new MapPoint((int)min.x, (int)min.y), new MapPoint((int)max.x, (int)max.y));
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Pipelines = null;
            s_Map = null;
        }
    }

    /// <summary>
    /// The oil pipelines (issue #255, <see cref="OilPipelines.Write"/>): the
    /// format, the next id, the version, then each segment's id, type, ends and
    /// day built, then what each network moved today and everything carried. A
    /// save without this section is from before pipelines: the city has none.
    /// </summary>
    [SaveSection]
    public sealed class OilPipelineSaveSection : SaveSection
    {
        public override string Id => "economy.pipelines";
        public override int Version => 1;

        /// <summary>After the map (its edges are the pipelines' outside connections).</summary>
        public override int Order => 173;

        public override void Write(SaveWriter w) => OilPipelineSession.Current.Write(w.Out);

        public override void Read(SaveReader r) => OilPipelineSession.Set(OilPipelines.Read(r.In));

        public override void ReadMissing(SaveReader r) => OilPipelineSession.Set(null);
    }
}
