using System.Collections.Generic;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Terrain;
using OpenSquare.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// Street names over the map at close zoom (issue #627): each street's
    /// name once per stretch of it (<see cref="Spacing"/> metres of street),
    /// along the road and turned to its way there, never upside down. The
    /// nearest few are shown. A setting hides them
    /// (<see cref="UserSettings.ShowStreetNames"/>). Reads only.
    /// </summary>
    public static class StreetLabels
    {
        /// <summary>Metres of street between two of its names.</summary>
        const float Spacing = 400f;

        /// <summary>How far from the camera a name is still shown, metres: close zoom only.</summary>
        const float MaxDistance = 700f;

        /// <summary>Most names shown at once.</summary>
        const int MaxShown = 40;

        const float RefreshSeconds = 2f;

        /// <summary>A place a name goes: the segment whose name it shows, the point, and points a little ahead and behind for its way.</summary>
        struct Anchor
        {
            public Entity Segment;
            public float3 At, Ahead, Behind;
        }

        static VisualElement s_Layer;
        static float s_RefreshAt;
        static uint s_Version = uint.MaxValue;
        static int s_Segments = -1;
        static readonly List<Anchor> s_Anchors = new List<Anchor>();
        static readonly List<Label> s_Labels = new List<Label>();
        static readonly List<(float distance, int anchor)> s_Near = new List<(float, int)>();

        public static void Register()
        {
            if (s_Layer == null)
            {
                s_Layer = Ui.Box("os-street-labels");
                s_Layer.pickingMode = PickingMode.Ignore;
                s_Layer.style.position = Position.Absolute;
                s_Layer.style.left = s_Layer.style.top = s_Layer.style.right = s_Layer.style.bottom = 0;
                // Under the toolbar and the panels.
                s_Layer.RegisterCallback<AttachToPanelEvent>(_ => s_Layer.schedule.Execute(() => s_Layer.SendToBack()));
                s_Layer.schedule.Execute(Place).Every(0);
            }

            s_RefreshAt = 0f;
            s_Version = uint.MaxValue;
            HudRegistry.Register(new HudPanel { Id = "streets.labels", Root = s_Layer });
        }

        /// <summary>Where the names go: walked along each street in order, one every <see cref="Spacing"/> metres, the first half a spacing in.</summary>
        static void Gather(EntityManager em)
        {
            s_Anchors.Clear();
            var entities = new List<Entity>();
            StreetNetwork network = StreetEditor.Snapshot(em, entities);
            var streets = new SortedSet<uint>();
            foreach (StreetNetwork.Piece p in network.Pieces)
            {
                if (p.Street != 0) streets.Add(p.Street);
            }

            foreach (uint street in streets)
            {
                List<(int piece, bool forward)> order = network.Ordered(street);
                float total = 0f;
                foreach ((int piece, bool forward) step in order) total += network.Pieces[step.piece].Length;
                // A short street gets one name, at its middle; a long one, one per stretch.
                float next = total < Spacing ? total * 0.5f : Spacing * 0.5f;
                float walked = 0f;
                foreach ((int piece, bool forward) in order)
                {
                    float length = network.Pieces[piece].Length;
                    while (next <= walked + length && length > 0f)
                    {
                        float along = (next - walked) / length;
                        float t = forward ? along : 1f - along;
                        Bezier3 curve = em.GetComponentData<RoadSegment>(entities[piece]).Curve;
                        s_Anchors.Add(new Anchor
                        {
                            Segment = entities[piece],
                            At = curve.Position(t) + new float3(0f, 0.5f, 0f),
                            Ahead = curve.Position(math.min(1f, t + 0.01f)),
                            Behind = curve.Position(math.max(0f, t - 0.01f)),
                        });
                        next += Spacing;
                    }

                    walked += length;
                }
            }
        }

        static void Place()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            Camera camera = Camera.main;
            bool on = UserSettings.Current.ShowStreetNames && MapSession.HasMap && world != null && world.IsCreated && camera != null && s_Layer.panel != null;
            if (!on)
            {
                Hide(0);
                return;
            }

            EntityManager em = world.EntityManager;
            if (Time.unscaledTime >= s_RefreshAt)
            {
                s_RefreshAt = Time.unscaledTime + RefreshSeconds;
                using EntityQuery networkQuery = em.CreateEntityQuery(ComponentType.ReadOnly<RoadNetwork>());
                using EntityQuery segmentQuery = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<RoadStreet>());
                uint version = networkQuery.TryGetSingleton(out RoadNetwork network) ? network.Version : 0u;
                int segments = segmentQuery.CalculateEntityCount();
                // Rebuilt when the roads change or new roads are given their street.
                if (version != s_Version || segments != s_Segments || s_Anchors.Count == 0)
                {
                    s_Version = version;
                    s_Segments = segments;
                    Gather(em);
                }
            }

            // The nearest names in front of the camera.
            Vector3 eye = camera.transform.position;
            s_Near.Clear();
            for (int i = 0; i < s_Anchors.Count; i++)
            {
                float3 p = s_Anchors[i].At;
                float distance = math.distance(p, (float3)eye);
                if (distance > MaxDistance) continue;
                Vector3 viewport = camera.WorldToViewportPoint(p);
                if (viewport.z <= 0f || viewport.x < -0.05f || viewport.x > 1.05f || viewport.y < -0.05f || viewport.y > 1.05f) continue;
                s_Near.Add((distance, i));
            }

            s_Near.Sort((a, b) => a.distance.CompareTo(b.distance));
            int shown = math.min(MaxShown, s_Near.Count);
            for (int k = 0; k < shown; k++)
            {
                Anchor anchor = s_Anchors[s_Near[k].anchor];
                Label label = LabelAt(k);
                string name = StreetNameEditor.Get(em, anchor.Segment);
                if (label.text != name) label.text = name;
                label.style.display = name.Length > 0 ? DisplayStyle.Flex : DisplayStyle.None;

                // Turned to the road's way on the screen, and never upside down.
                Vector2 at = s_Layer.WorldToLocal(RuntimePanelUtils.CameraTransformWorldToPanel(s_Layer.panel, anchor.At, camera));
                Vector2 a = s_Layer.WorldToLocal(RuntimePanelUtils.CameraTransformWorldToPanel(s_Layer.panel, anchor.Ahead, camera));
                Vector2 b = s_Layer.WorldToLocal(RuntimePanelUtils.CameraTransformWorldToPanel(s_Layer.panel, anchor.Behind, camera));
                float angle = math.degrees(math.atan2(a.y - b.y, a.x - b.x));
                if (angle > 90f) angle -= 180f;
                else if (angle < -90f) angle += 180f;
                label.style.rotate = new Rotate(new Angle(angle, AngleUnit.Degree));

                float width = label.resolvedStyle.width;
                float height = label.resolvedStyle.height;
                label.style.left = at.x - (float.IsNaN(width) ? 0f : width * 0.5f);
                label.style.top = at.y - (float.IsNaN(height) ? 0f : height * 0.5f);
            }

            Hide(shown);
        }

        static Label LabelAt(int index)
        {
            while (s_Labels.Count <= index)
            {
                Label label = Ui.Raw(string.Empty, "os-street-label");
                label.pickingMode = PickingMode.Ignore;
                label.style.position = Position.Absolute;
                s_Layer.Add(label);
                s_Labels.Add(label);
            }

            return s_Labels[index];
        }

        static void Hide(int from)
        {
            for (int i = from; i < s_Labels.Count; i++) s_Labels[i].style.display = DisplayStyle.None;
        }

        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Layer = null;
            s_Anchors.Clear();
            s_Labels.Clear();
            s_Near.Clear();
            s_Version = uint.MaxValue;
            s_Segments = -1;
        }
    }
}
