using System.Collections.Generic;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Networks;
using OpenSquare.Core.Notifications;
using OpenSquare.Core.Politics;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Terrain.Layers;
using OpenSquare.Core.Utilities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Simulation.Utilities
{
    /// <summary>
    /// Redundancy warnings in the utility solve (issue #738, <see cref="Redundancy"/>):
    /// after each solve, the substations, pumps, works and mains that a
    /// district's electricity or water hangs on alone. They go to
    /// <see cref="UtilityStatus.SinglePoints"/> (the selected card says so) and,
    /// when a district first comes to hang on one, to the timeline. Output
    /// only, and not saved: a loaded game's repeat of the last solve takes up
    /// what was already warned about and posts nothing.
    /// </summary>
    public partial class UtilitySystem
    {
        /// <summary>Utility and district pairs warned about at the last solve.</summary>
        readonly HashSet<(UtilityKind kind, byte district)> m_SinglePointWarned = new HashSet<(UtilityKind, byte)>();

        void WarnSinglePoints(long now, UtilityKind kind, UtilityGraph graph, System.Func<int, bool> firm, int[] consumerOf,
            NativeArray<UtilityConsumer> consumers, Dictionary<int, (SinglePointKind kind, Entity element)> elements)
        {
            var units = new int[graph.Consumers.Count];
            var district = new byte[graph.Consumers.Count];
            var building = new int[graph.Consumers.Count];
            for (int i = 0; i < consumerOf.Length; i++)
            {
                int c = consumerOf[i];
                if (c < 0) continue;
                units[c] = consumers[i].Units;
                district[c] = MapSession.HasMap ? DistrictLayer.At(MapSession.Current, consumers[i].Position.xz) : (byte)0;
                building[c] = i;
            }

            List<SinglePoint> found = Redundancy.Find(graph, firm, units, district,
                link => elements.TryGetValue(link, out (SinglePointKind kind, Entity element) e) ? e.kind : SinglePointKind.None);

            var hanging = new HashSet<byte>();
            foreach (SinglePoint p in found)
            {
                float3 at = consumers[building[p.Consumer]].Position;
                UtilityStatus.SinglePoints.Add(new DistrictSinglePoint { Utility = kind, Point = p, Element = elements[p.Link].element, At = at });
                hanging.Add(p.District);
                if (m_SinglePointWarned.Add((kind, p.District)) && !m_ResultsOnly)
                {
                    PostSinglePoint(now, kind, p, at);
                }
            }

            // A district that no longer hangs on one is warned about again if it comes to.
            m_SinglePointWarned.RemoveWhere(w => w.kind == kind && !hanging.Contains(w.district));
        }

        static void PostSinglePoint(long now, UtilityKind kind, in SinglePoint p, float3 at)
        {
            string name = p.District != 0 && MapSession.HasMap ? MapSession.Current.Districts.Find(p.District)?.Name : null;
            LocalText title = p.Kind switch
            {
                SinglePointKind.Substation => name != null ? new LocalText(Translations.Mark("{0} hangs on a single substation"), name)
                    : new LocalText(Translations.Mark("A neighbourhood hangs on a single substation")),
                SinglePointKind.Pump => name != null ? new LocalText(Translations.Mark("{0} hangs on a single pump"), name)
                    : new LocalText(Translations.Mark("A neighbourhood hangs on a single pump")),
                SinglePointKind.TreatmentWorks => name != null ? new LocalText(Translations.Mark("{0} hangs on a single treatment works"), name)
                    : new LocalText(Translations.Mark("A neighbourhood hangs on a single treatment works")),
                _ when kind == UtilityKind.Power => name != null ? new LocalText(Translations.Mark("{0} hangs on a single power line"), name)
                    : new LocalText(Translations.Mark("A neighbourhood hangs on a single power line")),
                _ when kind == UtilityKind.Gas => name != null ? new LocalText(Translations.Mark("{0} hangs on a single gas main"), name)
                    : new LocalText(Translations.Mark("A neighbourhood hangs on a single gas main")),
                _ when kind == UtilityKind.Heating => name != null ? new LocalText(Translations.Mark("{0} hangs on a single heating main"), name)
                    : new LocalText(Translations.Mark("A neighbourhood hangs on a single heating main")),
                _ when kind != UtilityKind.Water => name != null ? new LocalText(Translations.Mark("{0} hangs on a single telecom cable"), name)
                    : new LocalText(Translations.Mark("A neighbourhood hangs on a single telecom cable")),
                _ => name != null ? new LocalText(Translations.Mark("{0} hangs on a single water main"), name)
                    : new LocalText(Translations.Mark("A neighbourhood hangs on a single water main")),
            };
            string body = kind switch
            {
                UtilityKind.Power => Translations.T("If it fails, {0} homes and jobs lose electricity. A second way in keeps them on.", p.Units),
                UtilityKind.Gas => Translations.T("If it fails, {0} homes and jobs lose gas. A second way in keeps them supplied.", p.Units),
                UtilityKind.Heating => Translations.T("If it fails, {0} homes and jobs lose district heat. A second way in keeps them warm.", p.Units),
                UtilityKind.Fibre or UtilityKind.Copper or UtilityKind.Coax => Translations.T("If it fails, {0} homes and jobs lose their telecom line. A second way in keeps them connected.", p.Units),
                _ => Translations.T("If it fails, {0} homes and jobs lose water. A second way in keeps them supplied.", p.Units),
            };
            NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Warning, title, body, at);
        }

        /// <summary>
        /// Both networks' warnings, and the graphs of this solve kept for the
        /// selected card's checklist (<see cref="UtilityNeedsState"/>).
        /// </summary>
        void KeepGraphsAndWarn(long now, List<FacilityRef> facilities, NativeArray<UtilityConsumer> consumers,
            Builder power, PowerResult pr, int[] powerConsumer, Dictionary<Entity, int> transformerLink,
            Builder water, int[] waterConsumer, Dictionary<Entity, int> pumpLink,
            Dictionary<UtilityKind, Builder> flows, Dictionary<UtilityKind, PowerResult> flowResult,
            Dictionary<Entity, (UtilityKind kind, int link)> lineLink, List<((Entity, UtilityKind, ushort) key, UtilityKind kind, int link)> moduleLink,
            Dictionary<UtilityKind, int[]> flowConsumer)
        {
            UtilityStatus.Graphs.Clear();
            UtilityStatus.Graphs[UtilityKind.Power] = (power.Graph, pr);
            UtilityStatus.Graphs[UtilityKind.Water] = (water.Graph, null);
            foreach (KeyValuePair<UtilityKind, Builder> kv in flows)
            {
                UtilityStatus.Graphs[kv.Key] = (kv.Value.Graph, flowResult[kv.Key]);
            }

            var powerElements = new Dictionary<int, (SinglePointKind, Entity)>();
            var waterElements = new Dictionary<int, (SinglePointKind, Entity)>();
            var flowElements = new Dictionary<UtilityKind, Dictionary<int, (SinglePointKind, Entity)>>();
            foreach (UtilityKind k in flows.Keys) flowElements[k] = new Dictionary<int, (SinglePointKind, Entity)>();
            Dictionary<int, (SinglePointKind, Entity)> Of(UtilityKind k) => k == UtilityKind.Power ? powerElements : k == UtilityKind.Water ? waterElements
                : flowElements.TryGetValue(k, out Dictionary<int, (SinglePointKind, Entity)> d) ? d : null;
            foreach (KeyValuePair<Entity, (UtilityKind kind, int link)> kv in lineLink)
            {
                Dictionary<int, (SinglePointKind, Entity)> of = Of(kv.Value.kind);
                if (of != null) of[kv.Value.link] = (SinglePointKind.Main, kv.Key);
            }

            foreach (((Entity segment, UtilityKind, ushort) key, UtilityKind kind, int link) in moduleLink)
            {
                Dictionary<int, (SinglePointKind, Entity)> of = Of(kind);
                if (of != null) of[link] = (SinglePointKind.Main, key.segment);
            }

            foreach (KeyValuePair<Entity, int> kv in transformerLink) powerElements[kv.Value] = (SinglePointKind.Substation, kv.Key);
            foreach (KeyValuePair<Entity, int> kv in pumpLink)
            {
                waterElements[kv.Value] = (water.Graph.Links[kv.Value].Treats ? SinglePointKind.TreatmentWorks : SinglePointKind.Pump, kv.Key);
            }

            // Sources that stay when the weather turns: not the sun, the wind or a battery, nor the rooftops' surplus (no tag).
            var passing = new HashSet<int>();
            foreach (FacilityRef f in facilities)
            {
                if (f.Type.Output == OutputProfile.Solar || f.Type.Output == OutputProfile.Wind || f.Type.Output == OutputProfile.Storage)
                {
                    passing.Add(f.Entity.Index);
                }
            }

            UtilityStatus.SinglePoints.Clear();
            WarnSinglePoints(now, UtilityKind.Power, power.Graph,
                s => power.Graph.Sources[s].Tag != -1 && !passing.Contains(power.Graph.Sources[s].Tag), powerConsumer, consumers, powerElements);
            WarnSinglePoints(now, UtilityKind.Water, water.Graph, s => water.Graph.Sources[s].Tag != -1, waterConsumer, consumers, waterElements);
            // Gas, district heating and the telecom networks (issue #829): every source is a facility, and all stay when the weather turns.
            foreach (KeyValuePair<UtilityKind, Builder> kv in flows)
            {
                if (!flowConsumer.TryGetValue(kv.Key, out int[] byBuilding)) continue;
                UtilityGraph g = kv.Value.Graph;
                WarnSinglePoints(now, kv.Key, g, s => g.Sources[s].Tag != -1, byBuilding, consumers, flowElements[kv.Key]);
            }
        }
    }

    /// <summary>One element a district's electricity or water hangs on at the last solve (issue #738).</summary>
    public struct DistrictSinglePoint
    {
        public UtilityKind Utility;
        public SinglePoint Point;

        /// <summary>The facility, the drawn line or the road segment it is.</summary>
        public Entity Element;

        /// <summary>A building behind it.</summary>
        public float3 At;
    }
}
