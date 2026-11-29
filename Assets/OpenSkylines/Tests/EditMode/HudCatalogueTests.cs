using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Presentation.Tools;
using OpenSkylines.Presentation.Transport;
using OpenSkylines.Scripting;
using OpenSkylines.UI;
using UnityEngine;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Every type in a catalogue has a way into the HUD (issue #603), or is on
    /// <see cref="NoHudEntry"/> with the reason, so that neither a new type nor
    /// a package's can be left unbuildable without someone noticing. It lists
    /// the tools with the HUD's own code, over the types of every core.*
    /// package, and looks for each type's entry. Zones nothing is built in
    /// (<see cref="ZoneRules.AllowsBuildings"/>: natural and protected land)
    /// need no entry, by rule: there is nothing to build.
    /// </summary>
    public class HudCatalogueTests
    {
        /// <summary>Types with no HUD entry on purpose, "catalogue:id", each with why.</summary>
        static readonly Dictionary<string, string> NoHudEntry = new Dictionary<string, string>
        {
            ["utility:power.solar"] = "Retired: the drawn solar plant took its place. One in an older city stays and works.",
        };

        readonly List<(string key, bool listed)> m_Types = new List<(string, bool)>();
        readonly List<ModPackage> m_Packages = new List<ModPackage>();
        GameObject m_Tools;

        [OneTimeSetUp]
        public void List()
        {
            var clock = SimClock.Create(42, GameCalendar.DefaultStartMs);
            var errors = new List<string>();
            foreach (string folder in Directory.GetDirectories(Path.Combine(Application.streamingAssetsPath, "Packages"), "core.*").OrderBy(f => f, StringComparer.Ordinal))
            {
                m_Packages.Add(ModPackage.Open(folder));
            }

            m_Tools = new GameObject("HUD catalogue test");
            HudRegistry.Clear();
            Transport();
            Utilities(clock, errors);
            RoadsAndRail(errors);
            Services(clock, errors);
            Zones(clock);
        }

        [OneTimeTearDown]
        public void Restore()
        {
            TransportHud.Unlist();
            HudRegistry.Clear();
            UtilityCatalog.UseBuiltIn();
            RoadPresets.ResetToBuiltIn();
            RailPresets.ResetToBuiltIn();
            UnityEngine.Object.DestroyImmediate(m_Tools);
            foreach (ModPackage package in m_Packages) package.Dispose();
            m_Packages.Clear();
        }

        [Test]
        public void EveryCatalogueTypeHasAHudEntryOrAReason()
        {
            Assert.That(m_Types.Where(t => !t.listed && !NoHudEntry.ContainsKey(t.key)).Select(t => t.key), Is.Empty,
                "give each a HUD entry, or a line in NoHudEntry saying why it has none");
        }

        [Test]
        public void TheListNamesRealTypesThatHaveNoEntry()
        {
            foreach (KeyValuePair<string, string> entry in NoHudEntry)
            {
                Assert.That(m_Types.Any(t => t.key == entry.Key), Is.True, entry.Key + " names no type: take it off the list");
                Assert.That(m_Types.Any(t => t.key == entry.Key && t.listed), Is.False, entry.Key + " has a HUD entry now: take it off the list");
                Assert.That(entry.Value, Is.Not.Empty, entry.Key + " needs its reason");
            }
        }

        [Test]
        public void EveryCatalogueIsReallyRead()
        {
            foreach (string catalogue in new[]
            {
                "facility", "ferry", "monorail", "cablecar", "airtour", "streetlift", "funicular", "airport", "helicopter",
                "utility", "road", "rail", "service", "zone",
            })
            {
                Assert.That(m_Types.Any(t => t.key.StartsWith(catalogue + ":", StringComparison.Ordinal)), Is.True, catalogue + " has no types");
            }
        }

        void Add(string catalogue, string id, bool listed) => m_Types.Add((catalogue + ":" + id, listed));

        static bool Tool(string id) => HudRegistry.Tools.Any(t => t.Id == id);

        static bool Option(string id) => HudRegistry.Options.Any(o => o.Id == id);

        void Transport()
        {
            TransportHud.Register(m_Tools.AddComponent<TransportTool>());
            RopewayHud.Register(m_Tools.AddComponent<RopewayTool>());
            FerryHud.Register(m_Tools.AddComponent<FerryTool>());
            AirTourHud.Register(m_Tools.AddComponent<AirTourTool>());
            PathToolsHud.Register(m_Tools.AddComponent<PathTool>());
            TransportHud.ListAll();

            void Each(string catalogue, IEnumerable<string> ids)
            {
                foreach (string id in ids) Add(catalogue, id, Tool("transport." + id));
            }

            TransportContent c = TransportContent.Current;
            Each("facility", TransportCatalog.Types.Select(t => t.Id));
            Each("ferry", FerryCatalog.Types.Select(t => t.Id));
            Each("monorail", MonorailCatalog.Types.Select(t => t.Id));
            Each("cablecar", RopewayCatalog.Types.Select(t => t.Id));
            Each("airtour", AirTourCatalog.Types.Select(t => t.Id));
            Each("streetlift", StreetLifts.Types.Select(t => t.Id));
            Each("funicular", Funiculars.Types.Select(t => t.Id));
            Each("airport", c.Airports.All.Select(t => t.Id));
            Each("helicopter", c.Helicopters.All.Select(t => t.Id));
        }

        void Utilities(SimClock clock, List<string> errors)
        {
            UtilityCatalog.Use(UtilityContent.Load(m_Packages, clock, errors));
            UtilityHud.Relist();

            // A family's button, and in a family of several a named button for each.
            bool Listed(string id)
            {
                string family = UtilityFamilies.FamilyOfType(id);
                if (family == null || !HudRegistry.Tools.Any(t => t.Family == family)) return false;
                return UtilityFamilies.Members(family).Count < 2 ||
                       HudRegistry.Options.Any(o => o.Family == family && o.Id.EndsWith("." + id, StringComparison.Ordinal));
            }

            foreach (string id in UtilityCatalog.Lines.Select(l => l.Id).Concat(UtilityCatalog.Facilities.Select(f => f.Id)))
            {
                Add("utility", id, Listed(id));
            }
        }

        void RoadsAndRail(List<string> errors)
        {
            RoadPresetLoader.Load(m_Packages, errors);
            Hud.RegisterRoadPresets(null);
            Hud.RegisterTracks(null);

            foreach (string id in RoadPresets.Ids)
            {
                Add("road", id, RoadPresets.Get(id).Network == TrackNetwork.Road ? Option("road.preset." + id) : Option("track.preset." + id));
            }

            // Railway presets are far too many for a button each: the Tracks menu has one per kind and rack system
            // and one per package preset, and the picker's rows (#612) change one thing about the track in hand.
            // So a preset is listed when a button picks it, or the rows lead to it from one.
            RailRules rules = RailRules.Current;
            var reached = new HashSet<string>();
            foreach (HudMenuOption option in HudRegistry.Options)
            {
                foreach (string prefix in new[] { "track.preset.", "track.package." })
                {
                    if (!option.Id.StartsWith(prefix, StringComparison.Ordinal)) continue;
                    string id = option.Id.Substring(prefix.Length);
                    if (RailPresets.Get(id) != null) reached.Add(id);
                }
            }

            var open = new Queue<string>(reached);
            while (open.Count > 0)
            {
                RailCrossSection from = RailPresets.Get(open.Dequeue());
                var next = new List<string>();
                for (int tracks = 1; tracks <= 4; tracks++) next.Add(RailPicker.With(from, rules, tracks: tracks));
                foreach (Electrification e in (Electrification[])Enum.GetValues(typeof(Electrification))) next.Add(RailPicker.With(from, rules, electrification: e));
                foreach (PowerSystem power in RailPicker.PowerSystems(rules)) next.Add(RailPicker.With(from, rules, power: power));
                foreach ((int gauge, int second) in RailPicker.Gauges(rules)) next.Add(RailPicker.With(from, rules, gauge: (gauge, second)));
                foreach (string id in next)
                {
                    if (id != null && reached.Add(id)) open.Enqueue(id);
                }
            }

            foreach (string id in RailPresets.Ids)
            {
                Add("rail", id, reached.Contains(id));
            }
        }

        void Services(SimClock clock, List<string> errors)
        {
            ServiceRegistry registry = ServiceContent.LoadRegistry(m_Packages, clock, errors);
            ServicesHud.RegisterTypes(null, registry);
            foreach (ServiceCategory category in registry.Categories)
            {
                foreach (ServiceType type in registry.TypesOf(category.Id))
                {
                    Add("service", type.Id, Option("services.type." + type.Id));
                }
            }
        }

        void Zones(SimClock clock)
        {
            IReadOnlyList<ZoneRules> before = ZoneCatalog.Zones;
            ConstructionRules construction = ZoneCatalog.Construction;
            try
            {
                // Every shipped ruleset's zones: each replaces the others in a game, so each is listed on its own.
                foreach (ModPackage package in m_Packages.Where(p => p.Id.StartsWith("core.rules", StringComparison.Ordinal)))
                {
                    ModResolution resolution = ModResolver.Resolve(m_Packages, new[] { new ModRequest(package.Id) });
                    foreach (Ruleset ruleset in Ruleset.LoadAll(resolution.LoadOrder, clock))
                    {
                        ZoneCatalog.Set(ruleset.Zones, ruleset.Construction);
                        foreach (HudTool old in HudRegistry.Tools.Where(t => t.Id.StartsWith("zoning.zone.", StringComparison.Ordinal)).ToList())
                        {
                            HudRegistry.Unregister(old.Id);
                        }

                        ZoningHud.RegisterZones(null, null);
                        foreach (ZoneRules zone in ZoneCatalog.Zones.Where(z => z.AllowsBuildings))
                        {
                            Add("zone", zone.Id, Tool("zoning.zone." + zone.Id));
                        }

                        ruleset.Dispose();
                    }
                }
            }
            finally
            {
                ZoneCatalog.Set(before, construction);
            }
        }
    }
}
