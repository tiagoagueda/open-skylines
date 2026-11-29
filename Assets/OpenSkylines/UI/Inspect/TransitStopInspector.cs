using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Inspects a stop or station (issue #721): a click on it shows the lines
    /// calling there, each in its colour with its number and the name the
    /// player gave it.
    /// </summary>
    public sealed class TransitStopInspector : IInspector
    {
        public static readonly TransitStopInspector Instance = new TransitStopInspector();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install() => InspectPanel.Register(Instance);

        /// <summary>How near a click on the ground must be to a stop to pick it, metres.</summary>
        const float PickRadius = 5f;

        public bool TryPick(EntityManager em, Ray ray, float groundDistance, out InspectTarget target, out float distance)
        {
            target = default;
            distance = float.MaxValue;
            if (float.IsInfinity(groundDistance) || groundDistance <= 0f) return false;
            Vector3 p = ray.GetPoint(groundDistance);
            float best = PickRadius;
            Entity found = Entity.Null;
            foreach ((Entity e, TransportFacility f) in TransportEditor.Facilities(em))
            {
                TransportFacilityType type = TransportCatalog.Type(f.Type.ToString());
                float d = math.distance(f.Position.xz, new float2(p.x, p.z));
                if (type != null && type.IsStop && d < best)
                {
                    best = d;
                    found = e;
                }
            }

            if (found == Entity.Null) return false;
            target = new InspectTarget(found);
            // Before the road it stands beside, behind whatever stands in front of the ground.
            distance = groundDistance + 0.25f;
            return true;
        }

        public bool Exists(EntityManager em, in InspectTarget target) =>
            target.Entity != Entity.Null && em.Exists(target.Entity) && em.HasComponent<TransportFacility>(target.Entity);

        public void Fill(EntityManager em, in InspectTarget target, InspectView view)
        {
            Entity stop = target.Entity;
            TransportFacility facility = em.GetComponentData<TransportFacility>(stop);
            TransportFacilityType type = TransportCatalog.Type(facility.Type.ToString());
            view.Title(IconKind.BusStop, type != null ? Translations.T(type.Name) : facility.Type.ToString());
            view.GoTo(facility.Position);
            view.Lens("transit.lines");

            view.Section(IconKind.BusLine, Translations.T("Lines calling here"));
            List<(Entity e, BusLine line)> lines = TransportEditor.Lines(em);
            lines.Sort((a, b) => a.line.Number.CompareTo(b.line.Number));
            int calling = 0;
            foreach ((Entity e, BusLine line) in lines)
            {
                bool here = false;
                foreach (BusLineStop s in em.GetBuffer<BusLineStop>(e, true)) here |= s.Stop == stop;
                if (!here) continue;
                calling++;
                (float r, float g, float b) = LineColours.Rgb(line.ColourRgb);
                string label = LineLabels.Of(line.Number.ToString(Translations.Culture), TransitLineNames.Get(em, e));
                var chip = Ui.Raw(label, "os-line-badge");
                chip.enableRichText = false; // a player's text, shown as typed
                chip.style.backgroundColor = new Color(r, g, b);
                chip.style.color = LineColours.Dark(line.ColourRgb) ? Color.black : Color.white;
                var row = Ui.Box("os-row", "os-inspect-row");
                row.Add(chip);
                view.Add(row);
            }

            if (calling == 0) view.Note(Translations.T("No line calls here yet."));
        }
    }
}
