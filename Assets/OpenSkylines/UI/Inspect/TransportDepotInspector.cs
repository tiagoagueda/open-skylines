using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Inspects a bus, tram or train depot: a click on its site shows what it
    /// needs before its lines run, ticked (issue #609). Stops and stations,
    /// coach terminals among them, have <see cref="TransitStopInspector"/>.
    /// </summary>
    public sealed class TransportDepotInspector : IInspector
    {
        public static readonly TransportDepotInspector Instance = new TransportDepotInspector();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install() => InspectPanel.Register(Instance);

        /// <summary>The height of the box picked, metres.</summary>
        const float PickHeight = 8f;

        public bool TryPick(EntityManager em, Ray ray, float groundDistance, out InspectTarget target, out float distance)
        {
            target = default;
            distance = float.MaxValue;
            Vector3 o = ray.origin, d = ray.direction;
            float ground = !float.IsInfinity(groundDistance) && groundDistance > 0f ? groundDistance : float.MaxValue;
            bool found = false;
            foreach ((Entity e, TransportFacility f) in TransportEditor.Facilities(em))
            {
                TransportFacilityType type = TransportCatalog.Type(f.Type.ToString());
                // An underground depot is picked at its stair head, its footprint on the surface.
                if (type == null || !type.IsDepot || type.IsStop) continue;
                float t = InspectMaths.RayBox(o.x, o.y, o.z, d.x, d.y, d.z, f.Position.x, f.Position.z, f.Forward.x, f.Forward.y,
                    type.Width * 0.5f, type.Depth * 0.5f, f.Position.y, f.Position.y + PickHeight);
                if (!InspectMaths.InFrontOfGround(t, ground) || t >= distance) continue;
                distance = t;
                target = new InspectTarget(e);
                found = true;
            }

            return found;
        }

        public bool Exists(EntityManager em, in InspectTarget target) =>
            target.Entity != Entity.Null && em.Exists(target.Entity) && em.HasComponent<TransportFacility>(target.Entity);

        public void Fill(EntityManager em, in InspectTarget target, InspectView view)
        {
            TransportFacility facility = em.GetComponentData<TransportFacility>(target.Entity);
            TransportFacilityType type = TransportCatalog.Type(facility.Type.ToString());
            view.Title(IconKind.BusDepot, type != null ? Translations.T(type.Name) : facility.Type.ToString());
            view.GoTo(facility.Position);
            view.Lens("transit.lines");
            NeedsChecklist.Transport(em, target.Entity, facility, type, view);
        }
    }
}
