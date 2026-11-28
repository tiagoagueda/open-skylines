using System.Collections.Generic;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Transit;
using OpenSkylines.Presentation.Tools;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The robotaxi service area tools (issue #423; docs/TRANSIT.md "On-demand
    /// mobility"), with the public transport tools: draw a polygon, paint or
    /// erase with a brush, or give the service the whole municipality. Each
    /// sends a <see cref="SetServiceAreaCommand"/> for the robotaxi service
    /// chosen in the options row; while one is open the area's edge is drawn
    /// on the map, and the brush's ring round the cursor (<c>[</c> and
    /// <c>]</c> resize it).
    /// </summary>
    public static partial class PathToolsHud
    {
        /// <summary>The brush's radius, metres: <c>[</c> and <c>]</c> step it through these.</summary>
        static float s_RobotaxiBrushMetres = 200f;
        static readonly float[] s_RobotaxiBrushes = { 50f, 100f, 200f, 400f, 800f, 1_500f };

        static void ResizeRobotaxiBrush(int step)
        {
            int at = System.Array.IndexOf(s_RobotaxiBrushes, s_RobotaxiBrushMetres);
            if (at < 0) at = 2;
            s_RobotaxiBrushMetres = s_RobotaxiBrushes[math.clamp(at + step, 0, s_RobotaxiBrushes.Length - 1)];
        }

        /// <summary>Which robotaxi service the tools act on, of the loaded content's in its order (the options row cycles it).</summary>
        static int s_RobotaxiIndex;

        static List<MobilityServiceType> RobotaxiTypes()
        {
            var list = new List<MobilityServiceType>();
            foreach (MobilityServiceType t in MobilityCatalog.Types)
            {
                if (t != null && t.Kind == MobilityKind.Robotaxi) list.Add(t);
            }

            return list;
        }

        /// <summary>The robotaxi service the tools act on, or null when the content has none.</summary>
        static MobilityServiceType RobotaxiType()
        {
            List<MobilityServiceType> all = RobotaxiTypes();
            return all.Count == 0 ? null : all[((s_RobotaxiIndex % all.Count) + all.Count) % all.Count];
        }

        /// <summary>The options row: the service the area tools act on, click for the next.</summary>
        static void RobotaxiOptions(string group)
        {
            WorksOption(group, "robotaxi", 410, "transport.robotaxi.option.service", "The robotaxi service whose area the tools draw: click for the next",
                IconKind.Transport, () => RobotaxiType() is MobilityServiceType t ? Translations.T(t.Name) : Translations.T("none"), () => s_RobotaxiIndex++);
        }

        static ServiceArea s_OutlineArea;
        static uint s_OutlineVersion;
        static List<(float2 a, float2 b)> s_Outline;

        /// <summary>The robotaxi service area's edge, for the tools' overlay; nothing while it serves the whole municipality.</summary>
        static IReadOnlyList<(float2 a, float2 b)> RobotaxiOutline(EntityManager em)
        {
            MobilityServiceType type = RobotaxiType();
            ServiceArea area = type == null ? null : OnDemandSystem.Of(em.World)?.Mobility.Area(type.Id);
            if (area == null) return null;
            if (!ReferenceEquals(area, s_OutlineArea) || area.Version != s_OutlineVersion || s_Outline == null)
            {
                s_OutlineArea = area;
                s_OutlineVersion = area.Version;
                s_Outline = new List<(float2, float2)>();
                foreach ((float x0, float z0, float x1, float z1) in area.Outline()) s_Outline.Add((new float2(x0, z0), new float2(x1, z1)));
            }

            return s_Outline;
        }

        static string AreaResult(ISimCommand c) => c is SetServiceAreaCommand set && (set.Changed >= 0 || set.Reason != null)
            ? set.Reason != null ? Translations.T(set.Reason) : Translations.T("The robotaxi service area changed: {0} cells.", set.Changed)
            : null;

        static string AreaSummary(EntityManager em, MobilityServiceType type)
        {
            OnDemandMobility mobility = OnDemandSystem.Of(em.World)?.Mobility;
            ServiceArea area = mobility?.Area(type.Id);
            return area == null
                ? Translations.T("{0} serves the whole municipality.", Translations.T(type.Name))
                : Translations.T("{0} serves {1} km²; {2} rides refused outside it.", Translations.T(type.Name),
                    area.SquareKm.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture), mobility.Service(type.Id)?.Stats.OutsideArea ?? 0);
        }

        static PathToolSpec RobotaxiPolygon() => new PathToolSpec
        {
            Id = "transport.robotaxi.area.draw",
            MinPoints = 3,
            MaxPoints = OnDemandMobility.MaxAreaCorners,
            HalfWidth = 2f,
            Instructions = Translations.Mark("Click the corners of an area the robotaxis serve; Enter adds it. Rides must start and end in the service area."),
            Check = (em, points, _) =>
            {
                MobilityServiceType type = RobotaxiType();
                if (type == null) return (Translations.Mark("There is no robotaxi service in the loaded content."), null);
                // The polygon's area (shoelace), km².
                double twice = 0;
                for (int i = 0; i < points.Count; i++)
                {
                    float3 a = points[i], b = points[(i + 1) % points.Count];
                    twice += (double)a.x * b.z - (double)b.x * a.z;
                }

                string km2 = (System.Math.Abs(twice) / 2.0 / 1_000_000.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                return (null, Translations.T("{0} km² more.", km2) + " " + AreaSummary(em, type));
            },
            Make = (points, _) => RobotaxiType() is MobilityServiceType t ? new SetServiceAreaCommand(t.Id, ServiceAreaEdit.AddPolygon, Line(points)) : null,
            Result = AreaResult,
            Overlay = (em, _) => RobotaxiOutline(em),
        };

        static PathToolSpec RobotaxiBrush(bool paint) => new PathToolSpec
        {
            Id = paint ? "transport.robotaxi.area.paint" : "transport.robotaxi.area.erase",
            HalfWidth = 4f,
            Instructions = paint
                ? Translations.Mark("Click to add the ground inside the ring to the robotaxis' service area; [ and ] resize the brush.")
                : Translations.Mark("Click to take the ground inside the ring out of the robotaxis' service area; [ and ] resize the brush."),
            Pick = (em, at) =>
            {
                MobilityServiceType type = RobotaxiType();
                if (type == null) return (Translations.T("There is no robotaxi service in the loaded content."), null);
                return (AreaSummary(em, type) + " " + Translations.T("Brush {0}.", DisplayUnits.Length(s_RobotaxiBrushMetres)),
                    new SetServiceAreaCommand(type.Id, paint ? ServiceAreaEdit.Paint : ServiceAreaEdit.Erase, new[] { at.xz }, s_RobotaxiBrushMetres));
            },
            HoverRing = () => s_RobotaxiBrushMetres,
            ResizeRing = ResizeRobotaxiBrush,
            Result = AreaResult,
            Overlay = (em, _) => RobotaxiOutline(em),
        };

        static PathToolSpec RobotaxiWhole() => new PathToolSpec
        {
            Id = "transport.robotaxi.area.whole",
            HalfWidth = 4f,
            Instructions = Translations.Mark("Click anywhere to let the robotaxis serve the whole municipality again."),
            Pick = (em, at) =>
            {
                MobilityServiceType type = RobotaxiType();
                if (type == null) return (Translations.T("There is no robotaxi service in the loaded content."), null);
                return (AreaSummary(em, type), new SetServiceAreaCommand(type.Id, ServiceAreaEdit.WholeMunicipality, null));
            },
            Result = AreaResult,
            Overlay = (em, _) => RobotaxiOutline(em),
        };
    }
}
