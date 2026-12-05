using System.Collections.Generic;
using System.Linq;
using OpenSquare.Core;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Underground;
using OpenSquare.Core.Zoning;
using OpenSquare.Presentation.Cameras;
using OpenSquare.Presentation.Underground;
using OpenSquare.Simulation.Roads;
using OpenSquare.Simulation.Underground;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// The markers over the city: an icon over each building with a problem
    /// (issue #662), a bar with the days left over each building site and road
    /// works (issue #670), and the card on what the cursor rests on
    /// (<see cref="HoverCard"/>, issue #663). A window (City group) filters
    /// them. Only reads the simulation.
    ///
    /// The cost stays bounded in a big city: <see cref="BuildingsPerFrame"/>
    /// buildings are looked at each frame, in rounds at least
    /// <see cref="RoundSeconds"/> apart; which markers are drawn is picked a
    /// few times a second (<see cref="MarkerSelector"/>: near the camera, on
    /// screen, not on top of each other); only those, from pools of fixed
    /// size, are moved each frame. The layer is a HUD panel, so photo mode and
    /// screenshots hide it with the rest of the interface.
    /// </summary>
    public sealed class CityMarkers : MonoBehaviour
    {
        public const string ToolId = "city.markers";

        const int BuildingsPerFrame = 200;
        const float RoundSeconds = 1f;
        const float PickSeconds = 0.2f;
        const float SiteSeconds = 0.5f;

        const int MaxIcons = 150;
        const float IconDistance = 1200f;
        const float IconSpacing = 30f;

        // Far out (issue #828): above this height icons are grouped, by cells of this many screen units, and seen from further.
        const float ClusterHeight = 350f;
        const float ClusterCell = 70f;
        const float FarIconDistance = 3500f;
        const int MaxBars = 40;
        const float BarDistance = 2000f;
        const float BarSpacing = 90f;

        struct Trouble
        {
            public float3 At;
            public BuildingProblem Problems;

            /// <summary>Those of them that are only warnings: their icon is amber.</summary>
            public BuildingProblem Warnings;
        }

        struct Site
        {
            public float3 At;
            public long StartMs, EndMs;
        }

        sealed class Badge
        {
            public VisualElement Root, Disc;
            public Icon Icon;
            public Label More;
            public float3 At;
        }

        sealed class Bar
        {
            public VisualElement Root, Fill;
            public Label Days;
            public float3 At;
            public int ShownDays = -1;
        }

        readonly ProblemReader m_Reader = new ProblemReader();
        readonly MarkerSelector m_Selector = new MarkerSelector();
        readonly List<MarkerSelector.Candidate> m_Candidates = new List<MarkerSelector.Candidate>();
        readonly List<int> m_Chosen = new List<int>();
        readonly List<MarkerClusters.Cluster> m_Clusters = new List<MarkerClusters.Cluster>();
        readonly List<int> m_Members = new List<int>();
        readonly List<MarkerSelector.Candidate> m_ClusterCandidates = new List<MarkerSelector.Candidate>();
        System.Func<float, float, float> m_Ground;
        readonly List<Badge> m_Badges = new List<Badge>();
        readonly List<Bar> m_Bars = new List<Bar>();
        readonly List<Site> m_Sites = new List<Site>();
        List<Trouble> m_Troubles = new List<Trouble>();
        List<Trouble> m_Found = new List<Trouble>();

        World m_World;
        EntityQuery m_Buildings, m_Constructions, m_Demolitions, m_Works, m_Tunnels, m_Clock;
        NativeArray<Entity> m_Round;
        int m_Cursor;
        float m_NextRound, m_NextPick, m_NextSites;
        int m_BadgesShown, m_BarsShown;

        VisualElement m_Layer;
        PanelFrame m_Window;
        HoverCard m_Hover;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            InstallInActiveScene();
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => InstallInActiveScene();

        static void InstallInActiveScene()
        {
            if (FindAnyObjectByType<RtsCameraController>() == null || FindAnyObjectByType<CityMarkers>() != null)
            {
                return;
            }

            new GameObject("City markers").AddComponent<CityMarkers>();
        }

        void Start()
        {
            m_Layer = Ui.Box("os-fill");
            m_Layer.pickingMode = PickingMode.Ignore;
            // Under the toolbar and the panels.
            m_Layer.RegisterCallback<AttachToPanelEvent>(_ => m_Layer.schedule.Execute(() => m_Layer.SendToBack()));

            m_Hover = new HoverCard(m_Reader);

            m_Window = new PanelFrame(ToolId, HudSlot.Manage, IconKind.Eye, "Markers over the city");
            m_Window.Root.AddToClassList("os-markers-window");
            BuildWindow();

            Register();
            HudRegistry.Changed += RegisterIfCleared;
        }

        void OnDestroy()
        {
            HudRegistry.Changed -= RegisterIfCleared;
            m_Window?.Dispose();
            EndRound();
        }

        // The HUD clears its registry when a city ends; put ours back for the next one.
        void RegisterIfCleared()
        {
            if (HudRegistry.Tools.All(t => t.Id != ToolId)) Register();
        }

        void Register()
        {
            // The tool first: registering raises Changed, and it is what RegisterIfCleared looks for.
            HudRegistry.Register(new HudTool
            {
                Id = ToolId, Group = "City", Order = 96, Name = "Markers over the city", Icon = IconKind.Eye,
                IsActive = () => m_Window.IsOpen,
                Toggle = () =>
                {
                    if (m_Window.IsOpen) m_Window.Close();
                    else m_Window.Open();
                },
            });
            HudRegistry.Register(new HudPanel { Id = "markers.layer", Root = m_Layer });
            HudRegistry.Register(new HudPanel { Id = "markers.hover", Root = m_Hover.Root });
            HudRegistry.Register(new HudPanel { Id = ToolId, Root = m_Window.Root });
        }

        // ---------- The filter window ----------

        void BuildWindow()
        {
            VisualElement body = m_Window.Body;
            body.Add(FilterRow(IconKind.Warning, "Problem icons over buildings",
                () => UserSettings.Current.ShowProblemIcons, on => UserSettings.Current.ShowProblemIcons = on));
            foreach (BuildingProblem problem in ProblemFacts.ByUrgency)
            {
                BuildingProblem kind = problem;
                VisualElement row = FilterRow(IconOf(kind), ProblemFacts.Name(kind),
                    () => (UserSettings.Current.HiddenProblems & (int)kind) == 0,
                    on => UserSettings.Current.HiddenProblems = on
                        ? UserSettings.Current.HiddenProblems & ~(int)kind
                        : UserSettings.Current.HiddenProblems | (int)kind);
                row.AddToClassList("os-markers-kind");
                body.Add(row);
            }

            body.Add(FilterRow(IconKind.Construction, "Days left over building sites and road works",
                () => UserSettings.Current.ShowSiteProgress, on => UserSettings.Current.ShowSiteProgress = on));
            body.Add(FilterRow(IconKind.Info, "Facts about what is under the cursor",
                () => UserSettings.Current.ShowHoverCard, on => UserSettings.Current.ShowHoverCard = on));
            body.Add(FilterRow(IconKind.Road, "Street names along the streets",
                () => UserSettings.Current.ShowStreetNames, on => UserSettings.Current.ShowStreetNames = on));
        }

        VisualElement FilterRow(IconKind icon, [Localised] string english, System.Func<bool> get, System.Action<bool> set)
        {
            var row = Ui.Box("os-row", "os-markers-row");
            row.Add(new Icon(icon).Classes("os-lead-sm"));
            row.Add(Ui.Text(english, "os-grow", "os-wrap"));
            var toggle = Ui.Checkbox(value: get());
            toggle.RegisterValueChangedCallback(e =>
            {
                set(e.newValue);
                UserSettings.Current.Save();
                m_NextPick = 0f;
            });
            row.Add(toggle);
            return row;
        }

        static IconKind IconOf(BuildingProblem problem) => problem switch
        {
            BuildingProblem.Abandoned => IconKind.Vacant,
            BuildingProblem.NoRoadAccess => IconKind.Road,
            BuildingProblem.NoPower => IconKind.Electric,
            BuildingProblem.NoWater => IconKind.Water,
            BuildingProblem.NoSewage => IconKind.Sewage,
            BuildingProblem.NoWorkers => IconKind.Jobs,
            BuildingProblem.NoCustomers => IconKind.Shop,
            _ => IconKind.Warning,
        };

        // ---------- Each frame ----------

        void LateUpdate()
        {
            if (m_Layer == null) return;
            World world = World.DefaultGameObjectInjectionWorld;
            Camera camera = Camera.main;
            if (world == null || !world.IsCreated || camera == null || !MapSession.HasMap)
            {
                EndRound();
                m_Layer.SetShown(false);
                m_Hover.Hide();
                return;
            }

            m_Ground ??= MapSession.GroundHeight;
            if (world != m_World) Follow(world);
            EntityManager em = world.EntityManager;
            long now = m_Clock.TryGetSingleton(out SimClock clock) ? clock.CalendarMs : 0;

            bool shown = !PhotoModeControls.IsOpen && UndergroundView.Mode == UndergroundViewMode.Off;
            m_Layer.SetShown(shown);
            if (!shown || m_Layer.panel == null)
            {
                m_Hover.Hide();
                return;
            }

            UserSettings settings = UserSettings.Current;
            if (settings.ShowHoverCard) m_Hover.Update(world, camera, now);
            else m_Hover.Hide();

            if (settings.ShowProblemIcons) Scan(world);
            if (settings.ShowSiteProgress && Time.unscaledTime >= m_NextSites)
            {
                m_NextSites = Time.unscaledTime + SiteSeconds;
                GatherSites(em);
            }

            if (Time.unscaledTime >= m_NextPick)
            {
                m_NextPick = Time.unscaledTime + PickSeconds;
                PickIcons(camera, settings);
                PickBars(camera, settings, now);
            }

            for (int i = 0; i < m_BadgesShown; i++) Move(m_Badges[i].Root, m_Badges[i].At, camera);
            for (int i = 0; i < m_BarsShown; i++) Move(m_Bars[i].Root, m_Bars[i].At, camera);
        }

        void Follow(World world)
        {
            EndRound();
            m_World = world;
            m_Troubles.Clear();
            m_Sites.Clear();
            EntityManager em = world.EntityManager;
            m_Buildings = em.CreateEntityQuery(ComponentType.ReadOnly<Building>());
            m_Constructions = em.CreateEntityQuery(ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<UnderConstruction>());
            m_Demolitions = em.CreateEntityQuery(ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<UnderDemolition>());
            m_Works = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<RoadWorks>());
            m_Tunnels = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<RoadTunnel>());
            m_Clock = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
        }

        // ---------- Problems, a few buildings a frame ----------

        void Scan(World world)
        {
            EntityManager em = world.EntityManager;
            if (!m_Round.IsCreated)
            {
                if (Time.unscaledTime < m_NextRound) return;
                m_NextRound = Time.unscaledTime + RoundSeconds;
                m_Reader.FollowRoads(world);
                m_Round = m_Buildings.ToEntityArray(Allocator.Persistent);
                m_Cursor = 0;
                m_Found.Clear();
            }

            int end = math.min(m_Round.Length, m_Cursor + BuildingsPerFrame);
            for (; m_Cursor < end; m_Cursor++)
            {
                Entity e = m_Round[m_Cursor];
                if (!em.Exists(e) || !em.HasComponent<Building>(e) || em.HasComponent<UnderConstruction>(e) || em.HasComponent<UnderDemolition>(e)) continue;
                Building b = em.GetComponentData<Building>(e);
                ProblemInput input = m_Reader.Read(em, e, b);
                BuildingProblem problems = ProblemFacts.Detect(input);
                if (problems == BuildingProblem.None) continue;
                m_Found.Add(new Trouble
                {
                    At = new float3(b.Footprint.Centre.x, b.GroundLevel + math.max(b.Height, 4f) + 3f, b.Footprint.Centre.y),
                    Problems = problems,
                    Warnings = ProblemFacts.Warnings(problems, input),
                });
            }

            if (m_Cursor >= m_Round.Length)
            {
                // The round is done: what it found takes the place of the last round's.
                (m_Troubles, m_Found) = (m_Found, m_Troubles);
                EndRound();
            }
        }

        void EndRound()
        {
            if (m_Round.IsCreated) m_Round.Dispose();
        }

        // ---------- Sites and road works ----------

        void GatherSites(EntityManager em)
        {
            m_Sites.Clear();
            using (NativeArray<Entity> entities = m_Constructions.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    UnderConstruction c = em.GetComponentData<UnderConstruction>(e);
                    AddBuildingSite(em.GetComponentData<Building>(e), c.StartMs, c.EndMs);
                }
            }

            using (NativeArray<Entity> entities = m_Demolitions.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    UnderDemolition d = em.GetComponentData<UnderDemolition>(e);
                    AddBuildingSite(em.GetComponentData<Building>(e), d.StartMs, d.EndMs);
                }
            }

            using (NativeArray<Entity> entities = m_Works.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    RoadWorks works = em.GetComponentData<RoadWorks>(e);
                    AddRoadSite(em.GetComponentData<RoadSegment>(e), works.StartMs, works.EndMs);
                }
            }

            using (NativeArray<Entity> entities = m_Tunnels.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    RoadTunnel t = em.GetComponentData<RoadTunnel>(e);
                    if (t.UnderConstruction) AddRoadSite(em.GetComponentData<RoadSegment>(e), t.WorksStartMs, TunnelConstructionSystem.EndMs(t));
                }
            }
        }

        void AddBuildingSite(in Building b, long startMs, long endMs) =>
            m_Sites.Add(new Site { At = new float3(b.Footprint.Centre.x, b.GroundLevel + math.max(b.Height, 4f) + 6f, b.Footprint.Centre.y), StartMs = startMs, EndMs = endMs });

        void AddRoadSite(in RoadSegment segment, long startMs, long endMs)
        {
            float3 at = segment.Curve.Position(0.5f);
            // Over the ground where the road is in a tunnel.
            at.y = math.max(at.y, MapSession.GroundHeight(at.x, at.z)) + 5f;
            m_Sites.Add(new Site { At = at, StartMs = startMs, EndMs = endMs });
        }

        // ---------- Which are drawn ----------

        void Consider(int index, float3 at, float maxDistance, Camera camera, bool hideBehindHills = false)
        {
            float distance = math.distancesq(at, (float3)camera.transform.position);
            if (distance > maxDistance * maxDistance) return;
            Vector3 screen = camera.WorldToViewportPoint(at);
            if (screen.z <= 0f || screen.x < -0.02f || screen.x > 1.02f || screen.y < -0.02f || screen.y > 1.02f) return;
            if (hideBehindHills)
            {
                Vector3 eye = camera.transform.position;
                if (TerrainOcclusion.Blocked(eye.x, eye.y, eye.z, at.x, at.y, at.z, m_Ground)) return;
            }

            // In units of a 1080-high screen, like the interface.
            m_Candidates.Add(new MarkerSelector.Candidate { Index = index, Distance = distance, X = screen.x * camera.aspect * 1080f, Y = screen.y * 1080f });
        }

        void PickIcons(Camera camera, UserSettings settings)
        {
            m_Candidates.Clear();
            var mask = (BuildingProblem)((int)BuildingProblem.All & ~settings.HiddenProblems);
            Vector3 eye = camera.transform.position;
            bool far = eye.y - MapSession.GroundHeight(eye.x, eye.z) > ClusterHeight;
            if (settings.ShowProblemIcons)
            {
                float reach = far ? FarIconDistance : IconDistance;
                for (int i = 0; i < m_Troubles.Count; i++)
                {
                    if ((m_Troubles[i].Problems & mask) != 0) Consider(i, m_Troubles[i].At, reach, camera, hideBehindHills: true);
                }
            }

            // Far out, the icons close together on screen become one with a count; a lone one stays itself.
            m_Clusters.Clear();
            m_Members.Clear();
            if (far)
            {
                MarkerClusters.Group(m_Candidates, ClusterCell, m_Clusters, m_Members);
                m_ClusterCandidates.Clear();
                for (int c = 0; c < m_Clusters.Count; c++)
                {
                    MarkerClusters.Cluster cluster = m_Clusters[c];
                    m_ClusterCandidates.Add(new MarkerSelector.Candidate { Index = c, Distance = cluster.Distance, X = cluster.X, Y = cluster.Y });
                }

                m_Selector.Select(m_ClusterCandidates, MaxIcons, IconSpacing, m_Chosen);
            }
            else
            {
                m_Selector.Select(m_Candidates, MaxIcons, IconSpacing, m_Chosen);
            }

            for (int k = 0; k < m_Chosen.Count; k++)
            {
                if (k == m_Badges.Count) m_Badges.Add(NewBadge());
                Badge badge = m_Badges[k];
                MarkerClusters.Cluster group = far ? m_Clusters[m_Chosen[k]] : default;
                if (far && group.Count > 1)
                {
                    ShowCluster(badge, group, mask);
                    continue;
                }

                Trouble trouble = m_Troubles[far ? m_Members[group.Start] : m_Chosen[k]];
                BuildingProblem showing = trouble.Problems & mask;
                BuildingProblem top = ProblemFacts.Top(showing);
                badge.At = trouble.At;
                badge.Icon.Kind = IconOf(top);
                badge.Disc.EnableInClassList("os-marker-urgent", (trouble.Warnings & top) == 0);
                int more = ProblemFacts.Count(showing) - 1;
                badge.More.text = more > 0 ? "+" + more : string.Empty;
                badge.More.SetShown(more > 0);
                badge.Root.SetShown(true);
            }

            for (int k = m_Chosen.Count; k < m_Badges.Count; k++) m_Badges[k].Root.SetShown(false);
            m_BadgesShown = m_Chosen.Count;
        }

        // A cluster: a warning with the number of buildings, in the middle of them; red when any has an urgent problem.
        void ShowCluster(Badge badge, in MarkerClusters.Cluster group, BuildingProblem mask)
        {
            float3 sum = float3.zero;
            bool urgent = false;
            for (int m = group.Start; m < group.Start + group.Count; m++)
            {
                Trouble t = m_Troubles[m_Members[m]];
                sum += t.At;
                BuildingProblem top = ProblemFacts.Top(t.Problems & mask);
                if ((t.Warnings & top) == 0) urgent = true;
            }

            badge.At = sum / group.Count;
            badge.Icon.Kind = IconKind.Warning;
            badge.Disc.EnableInClassList("os-marker-urgent", urgent);
            badge.More.text = group.Count.ToString();
            badge.More.SetShown(true);
            badge.Root.SetShown(true);
        }

        void PickBars(Camera camera, UserSettings settings, long now)
        {
            m_Candidates.Clear();
            if (settings.ShowSiteProgress)
            {
                for (int i = 0; i < m_Sites.Count; i++) Consider(i, m_Sites[i].At, BarDistance, camera);
            }

            m_Selector.Select(m_Candidates, MaxBars, BarSpacing, m_Chosen);
            for (int k = 0; k < m_Chosen.Count; k++)
            {
                Site site = m_Sites[m_Chosen[k]];
                if (k == m_Bars.Count) m_Bars.Add(NewBar());
                Bar bar = m_Bars[k];
                bar.At = site.At;
                bar.Fill.style.width = Length.Percent(SiteProgress.Fraction(site.StartMs, site.EndMs, now) * 100f);
                int days = SiteProgress.DaysLeft(site.EndMs, now);
                // Worded afresh each time: the language may have changed.
                bar.Days.text = Translations.N(days, "{0} day left", "{0} days left");
                bar.Root.SetShown(true);
            }

            for (int k = m_Chosen.Count; k < m_Bars.Count; k++) m_Bars[k].Root.SetShown(false);
            m_BarsShown = m_Chosen.Count;
        }

        Badge NewBadge()
        {
            var badge = new Badge { Root = Anchor(), Disc = Ui.Box("os-marker-badge"), Icon = new Icon(IconKind.Warning).Classes("os-icon-md"), More = Ui.Raw(string.Empty, "os-marker-more") };
            badge.Disc.Add(badge.Icon);
            badge.Disc.Add(badge.More);
            badge.Root.Add(badge.Disc);
            PassClicks(badge.Root);
            m_Layer.Add(badge.Root);
            return badge;
        }

        Bar NewBar()
        {
            var bar = new Bar { Root = Anchor(), Fill = Ui.Box("os-marker-fill"), Days = Ui.Raw(string.Empty, "os-marker-days") };
            var box = Ui.Box("os-marker-site");
            var track = Ui.Box("os-marker-track");
            track.Add(bar.Fill);
            box.Add(bar.Days);
            box.Add(track);
            bar.Root.Add(box);
            PassClicks(bar.Root);
            m_Layer.Add(bar.Root);
            return bar;
        }

        static VisualElement Anchor()
        {
            VisualElement anchor = Ui.Box("os-marker");
            anchor.usageHints = UsageHints.DynamicTransform;
            return anchor;
        }

        /// <summary>Clicks and the pointer go through an element and everything in it to the city.</summary>
        internal static void PassClicks(VisualElement element)
        {
            element.pickingMode = PickingMode.Ignore;
            foreach (VisualElement child in element.Children()) PassClicks(child);
        }

        void Move(VisualElement element, float3 at, Camera camera)
        {
            bool inFront = camera.WorldToViewportPoint(at).z > 0f;
            element.style.visibility = inFront ? Visibility.Visible : Visibility.Hidden;
            if (!inFront) return;
            Vector2 local = m_Layer.WorldToLocal(RuntimePanelUtils.CameraTransformWorldToPanel(m_Layer.panel, at, camera));
            element.style.translate = new Translate(local.x, local.y);
        }
    }
}
