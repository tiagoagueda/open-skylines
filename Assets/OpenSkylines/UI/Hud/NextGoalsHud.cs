using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Presentation.Cameras;
using OpenSkylines.Scripting;
using OpenSkylines.Simulation.Services;
using OpenSkylines.Simulation.Utilities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The sandbox's next-goal card, bottom left (docs/UI.md "Next-goal
    /// card"): up to three soft suggestions from the city's state
    /// (<see cref="NextGoals"/>), each dismissable, the card too. It steps
    /// aside for a tutorial and for the selected card. Reads only; never
    /// changes the simulation and is not saved.
    /// </summary>
    public sealed class NextGoalsHud : MonoBehaviour
    {
        public const string PanelId = "next-goals";
        const float LookEverySeconds = 5f;

        readonly HashSet<string> m_Dismissed = new HashSet<string>();
        VisualElement m_Root;
        float m_NextLook;
        string m_Shown;
        bool m_Closed;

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
            if (FindAnyObjectByType<RtsCameraController>() == null || FindAnyObjectByType<NextGoalsHud>() != null)
            {
                return;
            }

            new GameObject("Next goals UI").AddComponent<NextGoalsHud>();
        }

        void Start()
        {
            m_Root = Ui.Box("os-panel", "os-goals", "os-col", "os-hidden");
            HudLayout.Place(m_Root, HudSlot.Tutorial);
            HudRegistry.Register(new HudPanel { Id = PanelId, Root = m_Root });
            m_NextLook = Time.unscaledTime + 2f;
            Translations.Changed += Redraw;
        }

        void OnDestroy() => Translations.Changed -= Redraw;

        void Redraw()
        {
            m_Shown = null;
            m_NextLook = 0f;
        }

        bool Wanted() =>
            !m_Closed && UserSettings.Current.SandboxGoalCard && GameSetup.Current?.Mode == GameMode.Sandbox && !GameSession.IsScenarioEditor &&
            TutorialSession.Active == null && HudLayout.Occupant(HudSlot.Selected) == null;

        void Update()
        {
            if (m_Root == null) return;
            if (!Wanted())
            {
                m_Root.SetShown(false);
                return;
            }

            if (Time.unscaledTime >= m_NextLook)
            {
                m_NextLook = Time.unscaledTime + LookEverySeconds;
                Look();
            }

            m_Root.SetShown(!string.IsNullOrEmpty(m_Shown));
        }

        void Look()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return;
            List<NextGoal> goals = NextGoals.Suggest(Read(world.EntityManager), m_Dismissed);

            // Built again only when what it says changes, so a button is not replaced under the pointer.
            string shown = string.Join("\n", goals.ConvertAll(g => g.Id + " " + g.Text));
            if (shown == m_Shown) return;
            m_Shown = shown;
            Build(goals);
        }

        void Build(List<NextGoal> goals)
        {
            m_Root.Clear();
            var header = Ui.Box("os-row");
            header.Add(Ui.Text("Ideas for what next", "os-goals-title", "os-grow"));
            header.Add(Ui.IconButton(IconKind.Close, "Hide these ideas (Settings turns them off for good)", () => m_Closed = true, "os-quiet"));
            m_Root.Add(header);

            foreach (NextGoal goal in goals)
            {
                NextGoal g = goal;
                var row = Ui.Box("os-row", "os-goals-row");
                row.Add(new Icon(g.Icon).Classes("os-lead-sm"));
                row.Add(Ui.Raw(g.Text, "os-goals-text", "os-grow"));
                if (g.Place.HasValue)
                {
                    CityBlock block = g.Place.Value;
                    var show = new Button(() =>
                    {
                        RtsCameraController camera = FindAnyObjectByType<RtsCameraController>();
                        if (camera != null) camera.JumpTo(new float3(block.X, 0f, block.Z));
                    });
                    show.AddToClassList("os-icon-button");
                    show.AddToClassList("os-quiet");
                    show.Add(new Icon("eye"));
                    Ui.LocaliseTooltip(show, "Show me");
                    row.Add(show);
                }

                row.Add(Ui.IconButton(IconKind.Close, "Not this one", () =>
                {
                    m_Dismissed.Add(g.Id);
                    Redraw();
                }, "os-quiet"));
                m_Root.Add(row);
            }
        }

        static double Stat(string name, double otherwise) => RuleStats.Has(name) ? RuleStats.ReadForScript(name) : otherwise;

        static CityFacts Read(EntityManager em)
        {
            CityFacts city = CityFacts.Empty;
            city.RoadMetres = Stat("road_length_m", 0);
            city.Residents = (int)Stat("population", 0);
            city.Buildings = (int)Stat("buildings", 0);
            city.TransitLines = (int)Stat("transit_lines", 0);
            city.Districts = (int)Stat("districts", 0);
            city.Unemployment = Stat("unemployment_rate", 0);
            city.PowerSupplied = Stat("power_supplied", 1);
            city.WaterSupplied = Stat("water_supplied", 1);
            city.SewageCollected = Stat("sewage_collected", 1);

            // Before the first solve of the networks nothing is known to be missing.
            bool solved = UtilityStatus.Revision != 0;
            HookupNetworks applicable = UnconnectedBuildingSystem.Applicable;
            city.HasPower = !solved || (applicable & HookupNetworks.Power) != 0;
            city.HasWater = !solved || (applicable & HookupNetworks.Water) != 0;
            if (UnconnectedBuildingSystem.Count > 0) ReadUnconnected(em, ref city);
            ReadServices(em, ref city);
            return city;
        }

        /// <summary>Where the buildings never connected stand, from the middle of all of them.</summary>
        static void ReadUnconnected(EntityManager em, ref CityFacts city)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityHookup>(), ComponentType.ReadOnly<UtilityConsumer>());
            using NativeArray<UtilityHookup> hookups = query.ToComponentDataArray<UtilityHookup>(Allocator.Temp);
            using NativeArray<UtilityConsumer> consumers = query.ToComponentDataArray<UtilityConsumer>(Allocator.Temp);
            if (hookups.Length == 0) return;

            double2 all = default, power = default, water = default, sewage = default;
            int noPower = 0, noWater = 0, noSewer = 0;
            for (int i = 0; i < hookups.Length; i++)
            {
                double2 at = consumers[i].Position.xz;
                all += at;
                HookupNetworks missing = hookups[i].Missing;
                if ((missing & HookupNetworks.Power) != 0) { power += at; noPower++; }
                if ((missing & HookupNetworks.Water) != 0) { water += at; noWater++; }
                if ((missing & HookupNetworks.Sewage) != 0) { sewage += at; noSewer++; }
            }

            double2 middle = all / hookups.Length;
            CityBlock Block(double2 sum, int count)
            {
                if (count == 0) return default;
                double2 at = sum / count;
                return new CityBlock { Count = count, X = (float)at.x, Z = (float)at.y, East = (float)(at.x - middle.x), North = (float)(at.y - middle.y) };
            }

            city.NoPower = Block(power, noPower);
            city.NoWater = Block(water, noWater);
            city.NoSewer = Block(sewage, noSewer);
        }

        static void ReadServices(EntityManager em, ref CityFacts city)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<ServiceBuilding>());
            using NativeArray<ServiceBuilding> buildings = query.ToComponentDataArray<ServiceBuilding>(Allocator.Temp);
            ServiceRegistry registry = ServiceRegistry.Current;
            // A category the loaded packages do not have is not asked for.
            city.HasFire = registry.FindCategory("fire") == null;
            city.HasHealth = registry.FindCategory("health") == null;
            city.HasPolice = registry.FindCategory("police") == null;
            city.HasParks = registry.FindCategory("parks") == null;
            foreach (ServiceBuilding b in buildings)
            {
                switch (registry.Find(b.TypeKey)?.CategoryId)
                {
                    case "fire": city.HasFire = true; break;
                    case "health":
                    case "hospitals": city.HasHealth = true; break;
                    case "police": city.HasPolice = true; break;
                    case "parks": city.HasParks = true; break;
                }
            }
        }
    }
}
