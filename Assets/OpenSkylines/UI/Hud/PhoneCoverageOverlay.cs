using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Presentation.Terrain;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Transport;
using OpenSkylines.Simulation.Utilities;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The street phone coverage map mode (issue #578): along every street,
    /// footway, cycle track, tram track and railway, and along monorail beams,
    /// cable car ropes and ferry ways, what a mobile phone gets
    /// there at the busy hour, from no signal (red) through calls only to a
    /// hundred megabits or more (deep green). The masts on the air and how
    /// full their cells are come from the last telecom solve
    /// (<see cref="UtilityStatus.PhoneCoverage"/>), so a street whose cell is
    /// crowded shows slow. A derived number layer of 16 m cells, painted along
    /// the traffic network's lanes (<see cref="TelecomCoverage.PaintAlong"/>),
    /// redrawn when the networks are solved again or the lanes change, at most
    /// every two seconds. It only reads the simulation.
    /// </summary>
    public static class PhoneCoverageOverlay
    {
        static readonly NumberRamp s_Ramp = TelecomCoverage.Ramp();

        static NumberLayer s_Layer;
        static MapLegend s_Legend;
        static TelecomCoverage s_BuiltCoverage;
        static TrafficNetwork s_BuiltNetwork;
        static TerrainMap s_BuiltFor;
        static float s_BuiltAt = float.MinValue;
        static string s_Note = string.Empty;

        static bool Shown => s_Layer != null && TerrainRenderer.NumberOverlay == s_Layer && TerrainRenderer.Overlay == null;

        /// <summary>Lists the map mode with the overlays and hosts its legend over the city.</summary>
        public static void Register()
        {
            HudRegistry.Register(new HudOverlay
            {
                Id = "phone-coverage", Name = "Mobile coverage in the streets", Icon = IconKind.RadioTower,
                IsShown = () => Shown,
                Show = Show,
            });

            if (s_Legend == null)
            {
                s_Legend = new MapLegend(IconKind.RadioTower, "Mobile coverage in the streets", () => Show(false), lens: "phone-coverage");
                s_Legend.SetEntries(NumberLegend.Entries(s_Ramp, v => Translations.TC("phone coverage", TelecomCoverage.BandNames[Mathf.Clamp(Mathf.RoundToInt(v), 1, TelecomCoverage.Bands)]),
                    rows: TelecomCoverage.Bands));
                s_Legend.Root.schedule.Execute(Refresh).Every(250);
                s_Legend.Root.SetShown(false);
            }

            HudRegistry.Register(new HudPanel { Id = "phone-coverage.legend", Root = s_Legend.Root });
        }

        static void Show(bool shown)
        {
            if (shown)
            {
                if (!MapSession.HasMap) return;
                Rebuild();
                TerrainRenderer.ShowNumbers(s_Layer, s_Ramp);
            }
            else if (Shown)
            {
                TerrainRenderer.HideNumbers(s_Layer);
            }

            Refresh();
        }

        static TrafficNetwork Network()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            return world != null && world.IsCreated ? TrafficSystem.Of(world)?.Network : null;
        }

        static void Refresh()
        {
            bool shown = Shown && MapSession.HasMap;
            s_Legend.Root.SetShown(shown);
            if (!shown) return;

            bool changed = s_BuiltFor != MapSession.Current || s_BuiltCoverage != UtilityStatus.PhoneCoverage || s_BuiltNetwork != Network();
            if (changed && Time.realtimeSinceStartup - s_BuiltAt > 2f)
            {
                Rebuild();
                TerrainRenderer.ShowNumbers(s_Layer, s_Ramp);
            }

            s_Legend.SetNote(s_Note);
            s_Legend.Refresh();
        }

        /// <summary>The lanes phones travel along: streets, footways, cycle tracks and the tracks of trams and trains (not parking bays or shoulders).</summary>
        static IEnumerable<IReadOnlyList<(float x, float z)>> Paths(TrafficNetwork network)
        {
            if (network == null) yield break;
            var points = new List<(float x, float z)>();
            foreach (Lane lane in network.Lanes)
            {
                if (lane == null || lane.Path == null || lane.Kind == LaneKind.Parking || lane.Kind == LaneKind.Shoulder) continue;
                points.Clear();
                for (int k = 0; k < lane.Path.PointCount; k++) points.Add((lane.Path[k].x, lane.Path[k].z));
                yield return points;
            }
        }

        /// <summary>The lines that are not lanes of the traffic network: monorail beams, cable car ropes (station to tower to station) and ferry ways over the water.</summary>
        static List<IReadOnlyList<(float x, float z)>> OtherLines()
        {
            var lines = new List<IReadOnlyList<(float x, float z)>>();
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return lines;
            EntityManager em = world.EntityManager;

            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<MonorailBeamPoint>()))
            using (NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    DynamicBuffer<MonorailBeamPoint> b = em.GetBuffer<MonorailBeamPoint>(e, true);
                    var line = new List<(float x, float z)>(b.Length);
                    for (int k = 0; k < b.Length; k++) line.Add((b[k].Position.x, b[k].Position.z));
                    lines.Add(line);
                }
            }

            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<CableCarSupport>()))
            using (NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    DynamicBuffer<CableCarSupport> b = em.GetBuffer<CableCarSupport>(e, true);
                    var line = new List<(float x, float z)>(b.Length);
                    for (int k = 0; k < b.Length; k++) line.Add((b[k].Position.x, b[k].Position.z));
                    lines.Add(line);
                }
            }

            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<FerryRoutePoint>()))
            using (NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    DynamicBuffer<FerryRoutePoint> b = em.GetBuffer<FerryRoutePoint>(e, true);
                    var line = new List<(float x, float z)>(b.Length);
                    for (int k = 0; k < b.Length; k++) line.Add((b[k].Position.x, b[k].Position.y));
                    lines.Add(line);
                }
            }

            return lines;
        }

        static IEnumerable<IReadOnlyList<(float x, float z)>> AllPaths(TrafficNetwork network)
        {
            foreach (IReadOnlyList<(float x, float z)> p in Paths(network)) yield return p;
            foreach (IReadOnlyList<(float x, float z)> p in OtherLines()) yield return p;
        }

        /// <summary>Paints the coverage along the lanes and words the note.</summary>
        static void Rebuild()
        {
            TerrainMap terrain = MapSession.Current;
            s_Layer = terrain.NumberLayers.GetOrCreateMetres(TelecomCoverage.LayerName, NumberLayerKind.Derived, cellMetres: 16f, baseline: 0f, min: 0f,
                max: TelecomCoverage.Bands);
            TelecomCoverage coverage = UtilityStatus.PhoneCoverage;
            TrafficNetwork network = Network();
            TelecomCoverageCount count = coverage == null ? null : coverage.PaintAlong(s_Layer, AllPaths(network));
            if (coverage == null) s_Layer.Clear();

            s_BuiltFor = terrain;
            s_BuiltCoverage = coverage;
            s_BuiltNetwork = network;
            s_BuiltAt = Time.realtimeSinceStartup;
            s_Note = Note(coverage, count);
        }

        static string Note(TelecomCoverage coverage, TelecomCoverageCount count)
        {
            if (coverage == null) return Translations.T("The networks have not been checked yet.");
            if (count == null || count.Cells == 0) return Translations.T("No streets or tracks yet.");
            if (count.ByBand[TelecomCoverage.NoSignal] == count.Cells) return Translations.T("No mobile signal anywhere: build mobile masts (Telecommunications).");

            TelecomTotals t = UtilityStatus.Telecom;
            return Translations.T("Of the streets and tracks, {0} % have no signal; best network: 5G on {1} %, 4G on {2} %, 3G on {3} %, 2G on {4} %. Phones in the street at the busy hour: {5}, {6} of them with no signal; travelling in traffic and on transit: {7}.",
                count.Percent(count.ByBand[TelecomCoverage.NoSignal]), count.Percent(count.Nr), count.Percent(count.Lte), count.Percent(count.Umts), count.Percent(count.Gsm),
                t.StreetPhones, t.StreetNoSignal, coverage.TravellerPhones);
        }

#if UNITY_5_3_OR_NEWER
        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Layer = null;
            s_Legend = null;
            s_BuiltCoverage = null;
            s_BuiltNetwork = null;
            s_BuiltFor = null;
            s_BuiltAt = float.MinValue;
            s_Note = string.Empty;
        }
#endif
    }
}
