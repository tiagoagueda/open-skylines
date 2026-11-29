using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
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
    /// A promise shown as a goal (issue #657), on the next-goal card and in the
    /// politics panel's campaign tab: what was promised, a progress bar and the
    /// figures behind it (<see cref="PoliticsWorld.ProgressOf"/>).
    /// </summary>
    public static class PromiseGoalView
    {
        public static VisualElement Build(PoliticsWorld politics, Promise promise)
        {
            PromiseProgress progress = politics.ProgressOf(promise);
            bool open = promise.Status == PromiseStatus.Open;
            var box = Ui.Box("os-col", "os-promise-goal");

            var row = Ui.Box("os-row", "os-goals-row");
            IconKind icon = promise.Status == PromiseStatus.Kept ? IconKind.Check : promise.Status == PromiseStatus.Broken ? IconKind.Close
                : promise.Status == PromiseStatus.Lapsed ? IconKind.Minus : PoliticsHud.TopicIcon(promise.Spec.Topic);
            row.Add(new Icon(icon).Classes("os-icon-sm", "os-lead-sm"));
            if (promise.CoalitionTerm) row.Add(new Icon(IconKind.Handshake) { tooltip = Translations.T("Coalition agreement") }.Classes("os-icon-sm", "os-lead-sm"));
            row.Add(Ui.Raw(promise.Spec.Describe(), "os-goals-text", "os-grow"));
            Label due = Ui.Raw(GameDates.Day(promise.DueDay * GameCalendar.MsPerDay), "os-tiny", "os-dim");
            due.tooltip = Translations.T("Judged by this day at the latest");
            row.Add(due);
            box.Add(row);

            var track = Ui.Box("os-politics-bar", "os-promise-bar");
            var fill = Ui.Box("os-politics-bar-fill", progress.Met ? "os-politics-good" : promise.Status == PromiseStatus.Broken ? "os-politics-bad" : "os-politics-mid");
            fill.style.width = Length.Percent(progress.Bp / 100f);
            track.Add(fill);
            if (open && progress.Holding) track.tooltip = Translations.T("The bar is the time it has held; it is kept if it holds to the end");
            box.Add(track);

            string detail = open && promise.PartyId != politics.MayorPartyId
                ? Translations.T("{0} (it counts once your party governs)", progress.Detail)
                : progress.Detail;
            box.Add(Ui.Raw(detail, "os-tiny", "os-dim", "os-politics-why"));
            return box;
        }
    }

    /// <summary>
    /// The sandbox's next-goal card, bottom left (docs/UI.md "Next-goal
    /// card"): up to three soft suggestions from the city's state
    /// (<see cref="NextGoals"/>), each dismissable, the card too. It steps
    /// aside for a tutorial and for the selected card. In any game, above the
    /// suggestions, the player's party's open promises as goals with progress
    /// bars (issue #657). Reads only; never changes the simulation and is not
    /// saved.
    /// </summary>
    public sealed class NextGoalsHud : MonoBehaviour
    {
        public const string PanelId = "next-goals";
        const float LookEverySeconds = 5f;

        /// <summary>The most promises the card lists; the politics panel has them all.</summary>
        const int PromisesShown = 4;

        readonly HashSet<string> m_Dismissed = new HashSet<string>();
        VisualElement m_Root;
        float m_NextLook;
        string m_Shown;
        bool m_Closed;
        bool m_PromisesClosed;
        bool m_IdeasWanted;
        int m_OpenPromises;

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

        static bool RoomForCard() =>
            !GameSession.IsScenarioEditor && TutorialSession.Active == null && HudLayout.Occupant(HudSlot.Selected) == null;

        bool IdeasWanted() => !m_Closed && UserSettings.Current.SandboxGoalCard && GameSetup.Current?.Mode == GameMode.Sandbox;

        void Update()
        {
            if (m_Root == null) return;
            if (!RoomForCard())
            {
                m_Root.SetShown(false);
                return;
            }

            // Turning the ideas off (or hiding them) takes them away at once; a promise made or judged shows at once too.
            bool ideas = IdeasWanted();
            int promises = m_PromisesClosed ? 0 : OpenPromiseCount();
            if (ideas != m_IdeasWanted || promises != m_OpenPromises)
            {
                m_IdeasWanted = ideas;
                m_OpenPromises = promises;
                Redraw();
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
            List<NextGoal> goals = m_IdeasWanted ? NextGoals.Suggest(Read(world.EntityManager), m_Dismissed) : new List<NextGoal>();

            using System.IDisposable local = GovernanceSession.EnterMunicipality(GovernanceSession.LocalMunicipality);
            PoliticsWorld politics = PoliticsSession.Current;
            List<Promise> promises = m_OpenPromises > 0 && politics != null ? politics.OpenPlayerPromises() : new List<Promise>();

            // Built again only when what it says changes, so a button is not replaced under the pointer.
            var says = new List<string>(goals.ConvertAll(g => g.Id + " " + g.Text));
            foreach (Promise p in promises)
            {
                PromiseProgress progress = politics.ProgressOf(p);
                says.Add(p.Id + " " + p.Spec.Describe() + " " + progress.Bp / 100 + " " + progress.Detail + " " + politics.PlayerIsMayor);
            }

            string shown = string.Join("\n", says);
            if (shown == m_Shown) return;
            m_Shown = shown;
            m_Root.Clear();
            if (promises.Count > 0) BuildPromises(politics, promises);
            if (goals.Count > 0) Build(goals);
        }

        /// <summary>The player's party's open promises in the running politics, 0 without politics.</summary>
        static int OpenPromiseCount()
        {
            // The local player's own politics (a neighbour's player has its own, issue #442).
            using System.IDisposable local = GovernanceSession.EnterMunicipality(GovernanceSession.LocalMunicipality);
            PoliticsWorld politics = PoliticsSession.Current;
            if (politics == null) return 0;
            int open = 0;
            foreach (Promise p in politics.Promises)
            {
                if (p.PartyId == politics.PlayerPartyId && p.Status == PromiseStatus.Open) open++;
            }

            return open;
        }

        void BuildPromises(PoliticsWorld politics, List<Promise> promises)
        {
            var header = Ui.Box("os-row");
            header.Add(Ui.Text("Your promises", "os-goals-title", "os-grow"));
            header.Add(Ui.IconButton(IconKind.Close, "Hide your promises here (the politics panel keeps them)", () => m_PromisesClosed = true, "os-quiet"));
            m_Root.Add(header);
            for (int i = 0; i < promises.Count && i < PromisesShown; i++)
            {
                m_Root.Add(PromiseGoalView.Build(politics, promises[i]));
            }

            if (promises.Count > PromisesShown)
            {
                m_Root.Add(Ui.Raw(Translations.N(promises.Count - PromisesShown, "and {0} more in the politics panel", "and {0} more in the politics panel"),
                    "os-tiny", "os-dim"));
            }
        }

        void Build(List<NextGoal> goals)
        {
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
