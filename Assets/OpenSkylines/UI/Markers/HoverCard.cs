using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Underground;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The short card on the building or road the cursor rests on (issue
    /// #663): what it is, its homes or jobs (a road's length) and its most
    /// urgent problem, from the same data and in the same words as the inspect
    /// panel, which a click opens for the rest. It shows only while a click
    /// would inspect (<see cref="InspectPanel.ClickIsFree"/>) and the pointer
    /// and the camera are still; the city is searched once each time they come
    /// to rest, and the card is worded again once a second.
    /// </summary>
    public sealed class HoverCard
    {
        const float RestSeconds = 0.25f;
        const float RefreshSeconds = 1f;
        const float StillPixels = 3f;

        /// <summary>Gap between the pointer and the card, panel units.</summary>
        const float Gap = 18f;

        readonly ProblemReader m_Reader;
        Vector2 m_Pointer;
        Vector3 m_CameraAt;
        Quaternion m_CameraTurn;
        float m_RestedAt;
        float m_NextRefresh;
        bool m_Picked;
        IInspector m_Inspector;
        InspectTarget m_Target;

        public VisualElement Root { get; }

        public HoverCard(ProblemReader reader)
        {
            m_Reader = reader;
            Root = Ui.Box("os-panel", "os-col", "os-hover-card", "os-hidden");
            Root.pickingMode = PickingMode.Ignore;
        }

        public void Hide()
        {
            m_Inspector = null;
            m_Picked = false;
            m_RestedAt = Time.unscaledTime;
            Root.SetShown(false);
        }

        public void Update(World world, Camera camera, long nowMs)
        {
            Mouse mouse = Mouse.current;
            if (mouse == null || !Application.isFocused)
            {
                Hide();
                return;
            }

            Vector2 pointer = mouse.position.ReadValue();
            Transform at = camera.transform;
            bool held = mouse.leftButton.isPressed || mouse.rightButton.isPressed || mouse.middleButton.isPressed;
            bool outside = pointer.x < 0f || pointer.y < 0f || pointer.x > Screen.width || pointer.y > Screen.height;
            if (held || outside || (pointer - m_Pointer).sqrMagnitude > StillPixels * StillPixels
                || (at.position - m_CameraAt).sqrMagnitude > 0.25f || Quaternion.Angle(at.rotation, m_CameraTurn) > 0.2f)
            {
                m_Pointer = pointer;
                m_CameraAt = at.position;
                m_CameraTurn = at.rotation;
                Hide();
                return;
            }

            float time = Time.unscaledTime;
            if (!m_Picked)
            {
                if (time - m_RestedAt < RestSeconds) return;
                m_Picked = true;
                m_NextRefresh = 0f;
                if (!InspectPanel.ClickIsFree(pointer)) return;
                EntityManager manager = world.EntityManager;
                Ray ray = camera.ScreenPointToRay(pointer);
                float ground = InspectPanel.GroundDistance(ray, camera.farClipPlane, out float3 _);
                // The nearest of everything, as a click: a vehicle in front of a road gets no road card.
                if (InspectPanel.TryPickNearest(manager, ray, ground, out IInspector inspector, out InspectTarget target)
                    && (inspector is BuildingInspector || inspector is RoadInspector))
                {
                    m_Inspector = inspector;
                    m_Target = target;
                }
            }

            if (m_Inspector == null) return;
            if (time >= m_NextRefresh)
            {
                m_NextRefresh = time + RefreshSeconds;
                // A tool taken by its key, or a panel opened under the pointer, ends it.
                if (!InspectPanel.ClickIsFree(pointer) || !m_Inspector.Exists(world.EntityManager, m_Target))
                {
                    m_Inspector = null;
                    Root.SetShown(false);
                    return;
                }

                m_Reader.FollowRoads(world);
                Root.Clear();
                if (m_Inspector is BuildingInspector) FillBuilding(world.EntityManager, m_Target.Entity, nowMs);
                else FillRoad(world.EntityManager, m_Target.Entity, nowMs);
                CityMarkers.PassClicks(Root);
                Root.SetShown(true);
                Root.BringToFront();
            }

            Place(pointer);
        }

        void FillBuilding(EntityManager em, Entity e, long nowMs)
        {
            Building b = em.GetComponentData<Building>(e);
            ZoneRules zone = ZoneCatalog.FromValue(b.Zone);
            Heading(IconKind.Building, zone != null ? Translations.T(zone.Name) : Translations.T("Building"));
            Line(Translations.T("{0} · {1}", Translations.T(BuildingFacts.Use((int)b.MainUse)),
                Translations.N(b.Floors, "{0} storey", "{0} storeys")), "os-dim");
            if (b.Homes > 0) Line(Translations.N(b.Homes, "{0} home", "{0} homes"));
            if (b.Jobs > 0) Line(Translations.N(b.Jobs, "{0} job", "{0} jobs"));

            if (em.HasComponent<UnderDemolition>(e))
            {
                UnderDemolition site = em.GetComponentData<UnderDemolition>(e);
                Line(Translations.T("Being demolished"), "os-lines-warn");
                DaysLeft(site.EndMs, nowMs);
                return;
            }

            if (em.HasComponent<UnderConstruction>(e))
            {
                UnderConstruction site = em.GetComponentData<UnderConstruction>(e);
                Line(BuildingPermitRules.AwaitingPermit(site.StartMs, nowMs)
                    ? Translations.T("Waiting for its building permit")
                    : Translations.T(BuildingFacts.Phase(SiteStages.Construction(b.SiteShape, site.Progress(nowMs)).Phase)), "os-lines-warn");
                DaysLeft(site.EndMs, nowMs);
                return;
            }

            ProblemInput input = m_Reader.Read(em, e, b);
            BuildingProblem problems = ProblemFacts.Detect(input);
            Show(ProblemFacts.Describe(ProblemFacts.Top(problems), input));
            int more = ProblemFacts.Count(problems) - 1;
            if (more > 0) Line(Translations.N(more, "and {0} more problem", "and {0} more problems"), "os-dim");
        }

        void FillRoad(EntityManager em, Entity segment, long nowMs)
        {
            string name = StreetNameEditor.Get(em, segment);
            CrossSection section = SegmentCrossSection.Read(em, segment);
            RoadSegment data = em.GetComponentData<RoadSegment>(segment);
            Heading(IconKind.Road, name.Length > 0 ? name : Translations.T("Unnamed road"));
            if (section != null)
            {
                Line(Translations.T("{0}, {1} km/h", Translations.T(section.Name ?? "Road"), DisplayUnits.Number(math.round(section.SpeedLimit * 3.6f))), "os-dim");
            }

            Line(Translations.T("{0} long", DisplayUnits.Length(data.Length)));

            RoadTunnel tunnel = em.HasComponent<RoadTunnel>(segment) ? em.GetComponentData<RoadTunnel>(segment) : default;
            if (tunnel.UnderConstruction)
            {
                Line(Translations.T("Tunnel being built: closed to traffic"), "os-lines-warn");
                DaysLeft(TunnelConstructionSystem.EndMs(tunnel), nowMs);
            }
            else if (em.HasComponent<RoadWorks>(segment))
            {
                RoadWorks works = em.GetComponentData<RoadWorks>(segment);
                Line(Translations.T(ProblemFacts.RoadWorks(works.Kind)), "os-lines-warn");
                Line(works.Phased ? Translations.T("Half the road is closed at a time") : Translations.T("Closed to traffic"), "os-dim");
                DaysLeft(works.EndMs, nowMs);
            }
            else if (tunnel.ClosedByFire)
            {
                Line(Translations.T("Tunnel closed by a fire"), "os-econ-bad");
            }
            else if (RoadWearSession.SpeedLossPermilleOf(segment) > 0)
            {
                Line(Translations.T("Worn surface: traffic is slowed"), "os-lines-warn");
            }
            else
            {
                Line(Translations.T("No problems"), "os-econ-good");
            }
        }

        void Heading(IconKind icon, string text)
        {
            var row = Ui.Box("os-row", "os-hover-heading");
            row.Add(new Icon(icon).Classes("os-icon-md", "os-lead-sm"));
            row.Add(Ui.Raw(text, "os-hover-title"));
            Root.Add(row);
        }

        void Line(string text, string style = null)
        {
            Label label = Ui.Raw(text, "os-hover-line");
            if (style != null) label.AddToClassList(style);
            Root.Add(label);
        }

        void Show(Fact fact) => Line(Translations.T(fact.English), fact.Tone switch
        {
            FactTone.Good => "os-econ-good",
            FactTone.Warning => "os-lines-warn",
            FactTone.Bad => "os-econ-bad",
            _ => null,
        });

        void DaysLeft(long endMs, long nowMs) => Line(Translations.N(SiteProgress.DaysLeft(endMs, nowMs), "{0} day left", "{0} days left"), "os-dim");

        /// <summary>Beside the pointer, kept on screen.</summary>
        void Place(Vector2 screen)
        {
            VisualElement parent = Root.parent;
            if (Root.panel == null || parent == null) return;
            Vector2 local = parent.WorldToLocal(RuntimePanelUtils.ScreenToPanel(Root.panel, new Vector2(screen.x, Screen.height - screen.y)));
            float width = Root.resolvedStyle.width, height = Root.resolvedStyle.height;
            if (float.IsNaN(width)) width = 0f;
            if (float.IsNaN(height)) height = 0f;
            float x = local.x + Gap, y = local.y + Gap;
            if (x + width > parent.layout.width) x = local.x - Gap - width;
            if (y + height > parent.layout.height) y = local.y - Gap - height;
            Root.style.left = Mathf.Max(4f, x);
            Root.style.top = Mathf.Max(4f, y);
        }
    }
}
