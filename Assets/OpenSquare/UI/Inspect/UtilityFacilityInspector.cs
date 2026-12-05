using System;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Networks;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Utilities;
using OpenSquare.Presentation.Utilities;
using OpenSquare.Simulation.Utilities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSquare.UI
{
    /// <summary>
    /// Inspects a utility facility with no card of its own (wind farms' parts
    /// and drawn solar plants have theirs): what it gives or passes now, what
    /// it needs to work, ticked (issue #609), whether a district hangs on it
    /// alone (issue #738), and a button to pull it down.
    /// </summary>
    public sealed class UtilityFacilityInspector : IInspector
    {
        public static readonly UtilityFacilityInspector Instance = new UtilityFacilityInspector();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install() => InspectPanel.Register(Instance);

        /// <summary>Tallest the box picked is, metres: pylons and chimneys do not take clicks meant for what stands behind.</summary>
        const float PickHeight = 12f;

        static bool Handles(FacilityType type) =>
            type != null && type.Role != FacilityRole.Consumer && !type.SolarSite && !WindFarms.IsTurbine(type) && !WindFarms.IsSubstation(type);

        public bool TryPick(EntityManager em, Ray ray, float groundDistance, out InspectTarget target, out float distance)
        {
            target = default;
            distance = float.MaxValue;
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityFacility>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<UtilityFacility> facilities = query.ToComponentDataArray<UtilityFacility>(Allocator.Temp);
            Vector3 o = ray.origin, d = ray.direction;
            float ground = !float.IsInfinity(groundDistance) && groundDistance > 0f ? groundDistance : float.MaxValue;
            bool found = false;
            for (int i = 0; i < facilities.Length; i++)
            {
                UtilityFacility f = facilities[i];
                FacilityType type = UtilityCatalog.Facility(f.Type.ToString());
                if (!Handles(type)) continue;
                float half = math.max(2f, type.Size * 0.5f);
                float t = InspectMaths.RayBox(o.x, o.y, o.z, d.x, d.y, d.z, f.Position.x, f.Position.z, math.sin(f.Yaw), math.cos(f.Yaw),
                    half, half, f.Position.y, f.Position.y + math.min(PickHeight, UtilityView.FacilityHeight(type)));
                if (!InspectMaths.InFrontOfGround(t, ground) || t >= distance) continue;
                distance = t;
                target = new InspectTarget(entities[i]);
                found = true;
            }

            return found;
        }

        public bool Exists(EntityManager em, in InspectTarget target) =>
            em.Exists(target.Entity) && em.HasComponent<UtilityFacility>(target.Entity);

        public void Fill(EntityManager em, in InspectTarget target, InspectView view)
        {
            UtilityFacility facility = em.GetComponentData<UtilityFacility>(target.Entity);
            FacilityType type = UtilityCatalog.Facility(facility.Type.ToString());
            if (type == null) return;
            view.Title(IconKind.Utilities, type.ShownName);
            view.GoTo(facility.Position);

            UtilityStatus.Facilities.TryGetValue(target.Entity, out FacilityStatus status);
            if (type.Role != FacilityRole.Reservoir && type.Kind == UtilityKind.Power)
            {
                view.Row(IconKind.PowerLine, Translations.T("Now: {0}", DisplayUnits.Number(Math.Abs(status.Output) / 1_000_000.0, "0.0") + " MW"));
            }
            else if (type.Kind == UtilityKind.Water || UtilityCatalog.IsGravity(type.Kind))
            {
                view.Row(IconKind.Water, Translations.T("Now: {0}", DisplayUnits.SmallFlow(Math.Abs(status.Output) / 1000.0, "0.0")));
            }

            if (status.Tripped)
            {
                view.Row(IconKind.Warning, Translations.T("Tripped: more passed through it than it can carry."), null, FactTone.Warning);
            }

            SinglePointRows(target.Entity, view);
            NeedsChecklist.Facility(em, target.Entity, facility, type, view);
            WindFarmInspector.PullDownRow(em, facility.Position, view);
        }

        /// <summary>Says how much hangs on this element alone (issue #738).</summary>
        internal static void SinglePointRows(Entity element, InspectView view)
        {
            foreach (DistrictSinglePoint p in UtilityStatus.SinglePoints)
            {
                if (p.Element != element) continue;
                view.Row(IconKind.Warning, p.Utility switch
                    {
                        UtilityKind.Power => Translations.T("{0} homes and jobs lose electricity if this fails: there is no other way to them.", p.Point.Units),
                        UtilityKind.Gas => Translations.T("{0} homes and jobs lose gas if this fails: there is no other way to them.", p.Point.Units),
                        UtilityKind.Heating => Translations.T("{0} homes and jobs lose district heat if this fails: there is no other way to them.", p.Point.Units),
                        UtilityKind.Fibre or UtilityKind.Copper or UtilityKind.Coax => Translations.T("{0} homes and jobs lose their telecom line if this fails: there is no other way to them.", p.Point.Units),
                        _ => Translations.T("{0} homes and jobs lose water if this fails: there is no other way to them.", p.Point.Units),
                    },
                    null, FactTone.Warning);
            }
        }
    }
}
