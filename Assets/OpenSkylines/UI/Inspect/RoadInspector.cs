using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Setup;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Inspects a road (issue #566): a click on a street shows its name, its
    /// class, speed limit and length, and renames it (the whole street, as far
    /// as its segments share the old name) through <see cref="RenameStreetCommand"/>.
    /// It picks only where nothing else is nearer (a building, a vehicle).
    /// </summary>
    public sealed class RoadInspector : IInspector
    {
        public static readonly RoadInspector Instance = new RoadInspector();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install() => InspectPanel.Register(Instance);

        /// <summary>How far from a road's centre line a click on the ground still picks it, metres.</summary>
        const float PickRadius = 6f;

        TextField m_Name;
        InspectTarget m_Shown;

        public bool TryPick(EntityManager em, Ray ray, float groundDistance, out InspectTarget target, out float distance)
        {
            target = default;
            distance = float.MaxValue;
            if (float.IsInfinity(groundDistance) || groundDistance <= 0f) return false;
            Vector3 p = ray.GetPoint(groundDistance);
            Entity segment = RoadNetworkEditor.FindSegment(em, new float3(p.x, p.y, p.z), PickRadius, out _);
            if (segment == Entity.Null) return false;
            target = new InspectTarget(segment);
            // A little behind the ground, so whatever stands on the road (a vehicle, a stop) is picked first.
            distance = groundDistance + 0.5f;
            return true;
        }

        public bool Exists(EntityManager em, in InspectTarget target) =>
            target.Entity != Entity.Null && em.Exists(target.Entity) && em.HasComponent<RoadSegment>(target.Entity);

        public void Fill(EntityManager em, in InspectTarget target, InspectView view)
        {
            Entity segment = target.Entity;
            string name = StreetNameEditor.Get(em, segment);
            CrossSection section = SegmentCrossSection.Read(em, segment);
            RoadSegment data = em.GetComponentData<RoadSegment>(segment);
            view.Title(IconKind.Road, name.Length > 0 ? name : Translations.T("Unnamed road"),
                section != null ? Translations.T("{0}, {1} km/h", Translations.T(section.Name ?? "Road"), DisplayUnits.Number(math.round(section.SpeedLimit * 3.6f))) : null);
            view.Row(IconKind.Road, Translations.T("{0} long", DisplayUnits.Length(data.Length)));
            view.GoTo(data.Curve.Position(0.5f));
            view.Lens("traffic");
            view.Edit("road.upgrade");   // build mode on it (#412): the road tool's upgrade
            view.Role("road.upgrade");

            // The name field keeps what the player is typing across the panel's refreshes.
            bool fresh = m_Name == null || !m_Shown.Same(target);
            m_Name ??= new TextField { maxLength = StreetNames.MaxChars };
            if (fresh) m_Name.SetValueWithoutNotify(name);
            m_Shown = target;
            float3 at = data.Curve.Position(0.5f);
            VisualElement row = view.Row(IconKind.Tag, Translations.T("Name"));
            m_Name.AddToClassList("os-grow");
            row.Add(m_Name);
            row.Add(Ui.Button("Rename", () => CommandQueue.Enqueue(new RenameStreetCommand(at, m_Name.value))));
            view.Note(Translations.T("Renaming names the whole street: every road joined to it that had the same name."));
        }
    }
}
