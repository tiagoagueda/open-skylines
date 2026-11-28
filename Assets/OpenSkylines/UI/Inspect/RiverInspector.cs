using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The river's info panel as a selected card (issue #581; MAPS.md "River
    /// flow"): a click on a river with no tool in hand shows the stretch
    /// under it (<see cref="RiverReach"/>, <see cref="RiverFlowSession"/>):
    /// its flow now against its yearly mean and the lowest of the year, the
    /// land that drains to it, what intakes take, whether a dam regulates it,
    /// and links to the stretch it flows into and to the dams on it, so the
    /// card's trail follows the river down. <see cref="InspectTarget.Id"/> is
    /// the stretch's index.
    /// </summary>
    public sealed class RiverInspector : IInspector
    {
        public static readonly RiverInspector Instance = new RiverInspector();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install() => InspectPanel.Register(Instance);

        /// <summary>How far from a river's line a click still picks it, metres, beyond half its width.</summary>
        const float PickMargin = 15f;

        public static void Open(int reach)
        {
            InspectPanel panel = Object.FindAnyObjectByType<InspectPanel>();
            if (panel != null) panel.Show(Instance, new InspectTarget(Entity.Null, reach));
        }

        public bool TryPick(EntityManager em, Ray ray, float groundDistance, out InspectTarget target, out float distance)
        {
            target = default;
            distance = float.MaxValue;
            RiverFlow flow = RiverFlowSession.Current;
            if (flow == null || flow.Count == 0 || float.IsInfinity(groundDistance) || groundDistance <= 0f) return false;
            Vector3 p = ray.GetPoint(groundDistance);
            int r = flow.ReachAt(p.x, p.z, 60f);
            if (r < 0 || !Near(flow.Reach(r), new float2(p.x, p.z), flow.Reach(r).Width * 0.5f + PickMargin))
            {
                // On a reservoir, away from the drowned line: the river it holds back (#581), followed across the lake.
                r = ReservoirReach(flow, p.x, p.z);
                if (r < 0) return false;
            }

            target = new InspectTarget(Entity.Null, r);
            // Behind everything else there: a bridge, a boat, a dam or a quay is picked first.
            distance = groundDistance + 1f;
            return true;
        }

        /// <summary>The stretch a dam's reservoir at the point holds back, or -1 where no reservoir is wet there.</summary>
        static int ReservoirReach(RiverFlow flow, float x, float z)
        {
            TerrainMap map = MapSession.Current;
            DamWorks dams = DamSession.Current;
            if (map == null || dams == null) return -1;
            (int body, _) = map.PlayWaterBodyAt(x, z);
            if (body == 0) return -1;
            foreach (Dam d in dams.Dams)
            {
                if (d.BodyId == body) return DamSession.ReachOf(d, flow);
            }

            return -1;
        }

        static bool Near(RiverReach reach, float2 p, float within)
        {
            for (int i = 1; i < reach.PointCount; i++)
            {
                float2 a = new float2(reach.PointX(i - 1), reach.PointZ(i - 1)), b = new float2(reach.PointX(i), reach.PointZ(i));
                float2 ab = b - a;
                float t = math.lengthsq(ab) < 1e-6f ? 0f : math.saturate(math.dot(p - a, ab) / math.lengthsq(ab));
                if (math.distance(p, a + t * ab) <= within) return true;
            }

            return reach.PointCount == 1 && math.distance(p, new float2(reach.StartX, reach.StartZ)) <= within;
        }

        public bool Exists(EntityManager em, in InspectTarget target)
        {
            RiverFlow flow = RiverFlowSession.Current;
            return flow != null && target.Id >= 0 && target.Id < flow.Count;
        }

        static string Flow(double m3s) => Translations.T("{0} m³/s", DisplayUnits.Number(m3s, "0.##"));

        public void Fill(EntityManager em, in InspectTarget target, InspectView view)
        {
            RiverFlow flow = RiverFlowSession.Current;
            if (flow == null) return;
            int index = (int)target.Id;
            RiverReach reach = flow.Reach(index);
            string name = string.IsNullOrEmpty(reach.KnownName) ? Translations.T("River") : reach.KnownName;
            view.Title(IconKind.Water, Translations.T("{0}, stretch {1}", name, index + 1),
                Translations.T("{0} wide, {1} long", DisplayUnits.Length(reach.Width), DisplayUnits.Length(reach.LengthM)));
            int mid = reach.PointCount / 2;
            if (reach.PointCount > 0)
            {
                float x = reach.PointX(mid), z = reach.PointZ(mid);
                view.GoTo(new float3(x, MapSession.GroundHeight(x, z), z));
            }

            view.Lens(RiverFlowOverlay.Id);

            double now = reach.FlowM3s, mean = reach.YearlyMeanM3s, lowest = reach.LowestM3s;
            FactTone tone = mean > 0 && now < mean * 0.25 ? FactTone.Bad
                : mean > 0 && now < mean * 0.5 ? FactTone.Warning
                : mean > 0 && now > mean * 3 ? FactTone.Warning : FactTone.Normal;
            view.Row(IconKind.Water, Translations.T("Flowing now: {0}", Flow(now)), Translations.T("What passes this stretch's lower end."), tone);
            view.Row(IconKind.Calendar, Translations.T("Yearly mean: {0}", Flow(mean)));
            view.Row(IconKind.Lower, Translations.T("Lowest of the year: {0}", Flow(lowest)));
            if (mean > 0) view.Note(Translations.T("Now {0} of its mean.", DisplayUnits.Permille((int)math.round(math.min(9999.0, now / mean * 1000.0)))));

            // Where its mean comes from (#581): the map's real figure, or the model's estimate.
            RiverMeanSource source = flow.LineSource(index);
            if (source == RiverMeanSource.MapData)
            {
                view.Row(IconKind.Info, Translations.T("Its inflow from beyond the map is the real mean flow the map gives: {0}.", Flow(reach.KnownMeanM3s)));
            }
            else if (!double.IsNaN(reach.KnownMeanM3s))
            {
                view.Row(IconKind.Info, Translations.T("The map gives its real mean flow as {0}; the flow here is the model's, from the rain over its catchment.", Flow(reach.KnownMeanM3s)));
            }
            else if (source == RiverMeanSource.Width)
            {
                view.Row(IconKind.Info, Translations.T("No real mean flow on the map: its inflow from beyond the map is estimated from its width, and the rest from the rain over its catchment."));
            }
            else
            {
                view.Row(IconKind.Info, Translations.T("No real mean flow on the map: estimated from the rain over its catchment."));
            }

            // Through a reservoir (#581): the river carries on across the lake; the card and the flow mode follow it.
            TerrainMap map = MapSession.Current;
            if (map != null && reach.PointCount > 0)
            {
                var xs = new float[reach.PointCount];
                var zs = new float[reach.PointCount];
                for (int k = 0; k < xs.Length; k++)
                {
                    xs[k] = reach.PointX(k);
                    zs[k] = reach.PointZ(k);
                }

                int[] drowned = RiverMap.Drowned(xs, zs, map.PlayWaterBodyAt);
                foreach (int body in RiverMap.BodiesCrossed(drowned))
                {
                    Dam lake = null;
                    if (DamSession.Current != null)
                    {
                        foreach (Dam d in DamSession.Current.Dams)
                        {
                            if (d.BodyId == body) lake = d;
                        }
                    }

                    if (lake != null)
                    {
                        int id = lake.Id;
                        Link(view.Row(IconKind.Water, Translations.T("Runs through the reservoir of {0}", DamInspector.DamName(lake)), Translations.T("Click to look at the dam")),
                            () => DamInspector.Open(id));
                    }
                    else
                    {
                        view.Row(IconKind.Rain, Translations.T("Under standing water here (a flood or a lake)"));
                    }
                }
            }

            view.Section(IconKind.Groundwater, Translations.T("Where its water comes from"));
            view.Row(IconKind.Mountain, Translations.T("Land draining to it: {0}, {1} of it on this stretch", DisplayUnits.Area(reach.UpstreamM2), DisplayUnits.Area(reach.CatchmentM2)));
            view.Row(IconKind.Import, Translations.T("From upstream: {0}; from its own land: {1}", Flow(reach.InflowM3s), Flow(reach.LocalM3s)));
            if (reach.EdgeMeanM3s > 0) view.Row(IconKind.Globe, Translations.T("It comes in from beyond the map with a mean of {0}.", Flow(reach.EdgeMeanM3s)));
            if (reach.TakenM3s > 0) view.Row(IconKind.Pump, Translations.T("Intakes take {0}.", Flow(reach.TakenM3s)));
            view.Row(IconKind.Building, Translations.T("Sealed ground {0}, trees {1}", DisplayUnits.Permille((int)math.round(reach.SealedShare * 1000f)),
                DisplayUnits.Permille((int)math.round(reach.TreeShare * 1000f))), Translations.T("Sealed ground sends rain straight off; trees catch some of it."));

            // Links: the dams on it and the stretch it flows into; the card's trail follows the river down.
            DamWorks dams = DamSession.Current;
            if (dams != null)
            {
                foreach (Dam d in dams.Dams)
                {
                    if (DamSession.ReachOf(d, flow) != index) continue;
                    int id = d.Id;
                    Link(view.Row(IconKind.Water, reach.Regulated
                        ? Translations.T("Regulated by {0}", DamInspector.DamName(d))
                        : Translations.T("Dam on it: {0}", DamInspector.DamName(d)), Translations.T("Click to look at the dam")), () => DamInspector.Open(id));
                }
            }

            if (reach.Down >= 0 && reach.Down < flow.Count)
            {
                int down = reach.Down;
                Link(view.Row(IconKind.Next, Translations.T("Flows into stretch {0}", down + 1), Translations.T("Click to follow the river down")), () => Open(down));
            }
            else
            {
                view.Row(IconKind.Next, Translations.T("Leaves the map or reaches the sea here"));
            }
        }

        static void Link(VisualElement row, System.Action open)
        {
            row.Add(new Icon(IconKind.Next).Classes("os-lead-sm"));
            row.RegisterCallback<ClickEvent>(_ => open());
        }
    }
}
