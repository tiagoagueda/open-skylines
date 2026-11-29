using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Rules;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Setup;
using OpenSkylines.Presentation.Cameras;
using OpenSkylines.Presentation.Tools;
using Unity.Entities;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Puts the public services on the toolbar (issue #278,
    /// docs/design/SERVICES.md): one button that opens a menu with place and
    /// pull down, then a row per service category listing its types (the
    /// pictogram of the category or the building, the cost beside it), and
    /// the heading with a button to turn it. Tells the tool the scenario's
    /// locks (who runs what is <see cref="ServiceOwnership"/>'s), and adds
    /// the service building inspector to the click-to-inspect panel.
    /// </summary>
    public sealed class ServicesHud : MonoBehaviour
    {
        public const string Group = "Services";
        public const int Order = 28;

        ServiceTool m_Tool;
        ServiceRegistry m_RegisteredRegistry;
        int m_RegisteredVersion = -1;
        int m_RegisteredAssets = -1;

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
            if (FindAnyObjectByType<RtsCameraController>() == null || FindAnyObjectByType<ServicesHud>() != null) return;
            new GameObject("Services UI").AddComponent<ServicesHud>();
        }

        void Update()
        {
            InspectPanel.Register(ServiceBuildingInspector.Instance);
            ServiceTool.Refusal = Refusal;
            if (m_Tool == null)
            {
                m_Tool = FindAnyObjectByType<ServiceTool>();
                if (m_Tool == null) return;
            }

            // The HUD clears its entries when a city closes; a new game brings new packages and services.
            ServiceRegistry registry = ServiceRegistry.Current;
            if (!HudRegistry.Tools.Any(t => t.Group == Group) || registry != m_RegisteredRegistry ||
                registry.Version != m_RegisteredVersion || AssetCatalog.Generation != m_RegisteredAssets)
            {
                Register(registry);
            }
        }

        void Register(ServiceRegistry registry)
        {
            ServiceTool tool = m_Tool;
            m_RegisteredRegistry = registry;
            m_RegisteredVersion = registry.Version;
            m_RegisteredAssets = AssetCatalog.Generation;
            foreach (HudTool old in HudRegistry.Tools.Where(t => t.Group == Group).ToList()) HudRegistry.Unregister(old.Id);
            foreach (HudMenuOption old in HudRegistry.Options.Where(o => o.Group == Group).ToList()) HudRegistry.UnregisterOption(old.Id);

            HudRegistry.Register(new HudMenu { Group = Group, Name = "Public services", Icon = IconKind.Hospital });
            HudRegistry.Register(new HudTool
            {
                Id = "services.place", Group = Group, Order = Order, Name = "Place a public service building", Icon = IconKind.Hospital,
                IsActive = () => tool != null && tool.IsOn(ServiceTool.Mode.Place),
                Toggle = () => tool.Toggle(ServiceTool.Mode.Place),
                Hint = () => tool.Hint(),
            });
            HudRegistry.Register(new HudTool
            {
                Id = "services.remove", Group = Group, Order = Order, Name = "Pull down a public service building", Icon = IconKind.Bulldoze,
                IsActive = () => tool != null && tool.IsOn(ServiceTool.Mode.Remove),
                Toggle = () => tool.Toggle(ServiceTool.Mode.Remove),
                Hint = () => tool.Hint(),
            });

            RegisterTypes(tool, registry);

            HudRegistry.Register(new HudMenuOption
            {
                Id = "services.turn", Group = Group, Row = "precision", Order = 100_000, Name = "Turn 15° (R; Shift+R turns 1°)",
                LucideIcon = "rotate-ccw", Value = () => tool.Yaw.ToString("0.#", CultureInfo.InvariantCulture) + "°",
                Select = () => tool.Turn(ServiceTool.CoarseTurn),
            });
            HudRegistry.Register(new HudMenuOption
            {
                Id = "services.face", Group = Group, Row = "precision", Order = 100_001, Name = "Face the nearest road (O)",
                LucideIcon = "signpost", IsSelected = () => tool.FacesRoad, Select = () => tool.FaceRoad(),
            });
        }

        /// <summary>A row per category, in the registry's order; each type shows what it costs to build.</summary>
        public static void RegisterTypes(ServiceTool tool, ServiceRegistry registry)
        {
            int row = 0;
            foreach ((ServiceCategory category, List<ServiceType> types) in ServicePlacement.Menu(registry))
            {
                int order = row++ * 100;
                foreach (ServiceType type in types)
                {
                    string typeId = type.Id;
                    long cost = type.BuildCostCents;
                    HudRegistry.Register(new HudMenuOption
                    {
                        Id = "services.type." + typeId, Group = Group, Row = "category." + category.Id, Order = order++,
                        Name = type.Name, LucideIcon = IconOf(type, category), Feature = FeatureOf(type),
                        // Greyed with the reason rather than refused after the click (#602); a state service also names the state's permission.
                        Refusal = EntryRefusal(type),
                        Permission = () => GameSession.IsScenarioEditor || ServiceOwnership.PlayerRuns(type.CategoryId) ? null : Core.Politics.Permissions.StateServices,
                        IsSelected = () => tool.TypeId == typeId && tool.IsOn(ServiceTool.Mode.Place),
                        Select = () => tool.Pick(typeId),
                        AsksState = () => ServiceTool.Asks(type, ServiceTool.AssetOf(type)),
                        // The dock's data (#600): a tab per service category.
                        Tab = category.Id, Family = "services." + category.Id, Price = () => HudPrice.Each(cost),
                        Value = () => cost > 0 ? DisplayUnits.Money(cost / 100.0) : null,
                    });
                }
            }
        }

        /// <summary>The type's <see cref="ServiceTool.EntryRefusal"/>, asked afresh twice a second: it looks the calendar and the assets up.</summary>
        static System.Func<string> EntryRefusal(ServiceType type)
        {
            float next = 0f;
            string reason = null;
            return () =>
            {
                if (Time.unscaledTime >= next)
                {
                    next = Time.unscaledTime + 0.5f;
                    reason = ServiceTool.EntryRefusal(type, GameSession.IsScenarioEditor);
                }

                return reason;
            };
        }

        /// <summary>The pictogram of a type: its building's, else its category's, else a public building.</summary>
        static string IconOf(ServiceType type, ServiceCategory category)
        {
            string asset = ServiceTool.AssetOf(type)?.Definition.Icon;
            if (!string.IsNullOrEmpty(asset) && LucideIcons.Shapes.ContainsKey(asset)) return asset;
            if (!string.IsNullOrEmpty(category.Icon) && LucideIcons.Shapes.ContainsKey(category.Icon)) return category.Icon;
            return "building-2";
        }

        /// <summary>
        /// The feature a scenario locks the type with: <c>service.</c> and its
        /// category, which is named after the ruleset's service entry
        /// ("service.police", "service.health"; docs/design/SERVICES.md).
        /// </summary>
        static string FeatureOf(ServiceType type) => Features.Service(type.CategoryId);

        /// <summary>Why the player may not build a type beyond who runs it (marked English), or null: the scenario's locks.</summary>
        static string Refusal(ServiceType type)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world != null && world.IsCreated && !RulesStateAccess.IsUnlocked(world.EntityManager, FeatureOf(type)))
            {
                return Translations.Mark("Not unlocked yet in this scenario.");
            }

            return null;
        }
    }
}
