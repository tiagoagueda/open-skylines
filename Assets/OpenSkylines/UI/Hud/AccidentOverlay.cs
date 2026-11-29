using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;
using Unity.Entities;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The accident blackspots map mode (issue #683; docs/design/DISASTERS.md
    /// "Accident blackspots"): a disc where the road incidents of late
    /// happened (<see cref="AccidentHistory"/>), wider and redder the more of
    /// them at one place, with a dark centre where someone was killed
    /// (<see cref="AccidentSpotsView"/> draws them). The legend counts them.
    /// It only reads the traffic's incident log.
    /// </summary>
    public static class AccidentOverlay
    {
        public const string Id = "accidents";

        // The discs' colours, also the materials': one incident, two or three, four or more, a death.
        internal static readonly Color[] Colours =
        {
            new Color32(0xF5, 0xD5, 0x47, 0xFF), new Color32(0xF2, 0x8C, 0x28, 0xFF), new Color32(0xC6, 0x28, 0x28, 0xFF),
            new Color32(0x1C, 0x10, 0x10, 0xFF),
        };

        internal const int DeathBucket = 3;

        static MapLegend s_Legend;
        static AccidentSpotsView s_View;
        static bool s_Shown;
        static AccidentHistory s_Of;
        static uint s_Revision;
        static List<AccidentSpot> s_Spots = new List<AccidentSpot>();

        public static bool Shown => s_Shown;

        /// <summary>The places to mark, worst first; the same list until the history changes.</summary>
        internal static List<AccidentSpot> Spots()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            AccidentHistory history = world != null && world.IsCreated ? TrafficSystem.Of(world)?.Incidents.History : null;
            if (history == s_Of && (history == null || history.Revision == s_Revision)) return s_Spots;
            s_Of = history;
            s_Revision = history?.Revision ?? 0u;
            s_Spots = history?.Spots() ?? new List<AccidentSpot>();
            return s_Spots;
        }

        /// <summary>Lists the map mode with the overlays and hosts its legend over the city.</summary>
        public static void Register()
        {
            HudRegistry.Register(new HudOverlay
            {
                Id = Id, Name = "Accident blackspots", Icon = IconKind.Warning,
                IsShown = () => s_Shown,
                Show = Show,
            });

            // Registered again (a new HUD): the old legend leaves the screen.
            s_Legend?.Root.RemoveFromHierarchy();
            s_Legend = new MapLegend(IconKind.Warning, "Accident blackspots", () => Show(false), lens: Id);
            string language = null;
            var legend = s_Legend;

            void Update()
            {
                if (s_Shown && !MapSession.HasMap) s_Shown = false;
                legend.Root.SetShown(s_Shown);
                if (!s_Shown) return;
                if (language != Translations.Language)
                {
                    language = Translations.Language;
                    legend.SetEntries(Entries());
                }

                legend.SetNote(Note(Spots()));
                legend.Refresh();
            }

            legend.Root.schedule.Execute(Update).Every(500);
            legend.Root.SetShown(false);
            HudRegistry.Register(new HudPanel { Id = Id + ".legend", Root = legend.Root });
        }

        static void Show(bool shown)
        {
            s_Shown = shown && MapSession.HasMap;
            if (s_Shown && s_View == null) s_View = new GameObject("Accident blackspots view").AddComponent<AccidentSpotsView>();
            s_Legend?.Root.SetShown(s_Shown);
        }

        static string Note(List<AccidentSpot> spots)
        {
            if (spots.Count == 0)
            {
                return Translations.T("No road incidents recorded yet: they show here as they happen.");
            }

            int incidents = 0, blackspots = 0, deaths = 0;
            foreach (AccidentSpot s in spots)
            {
                incidents += s.Count;
                deaths += s.Fatal;
                if (AccidentHistory.LevelOf(s.Count) == AccidentSpotLevel.Blackspot) blackspots++;
            }

            return Translations.T("Incidents of late: {0}, of them deadly crashes: {1}. Blackspots: {2}.",
                DisplayUnits.Count(incidents), DisplayUnits.Count(deaths), DisplayUnits.Count(blackspots));
        }

        static IEnumerable<MapLegend.Entry> Entries()
        {
            yield return new MapLegend.Entry { Colour = Colours[(int)AccidentSpotLevel.Blackspot], Name = Translations.T("Blackspot: four or more incidents") };
            yield return new MapLegend.Entry { Colour = Colours[(int)AccidentSpotLevel.Repeated], Name = Translations.T("Two or three incidents") };
            yield return new MapLegend.Entry { Colour = Colours[(int)AccidentSpotLevel.Once], Name = Translations.T("One incident") };
            yield return new MapLegend.Entry { Colour = Colours[DeathBucket], Name = Translations.T("Dark centre: someone was killed there") };
        }

        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Legend = null;
            s_View = null;
            s_Shown = false;
            s_Of = null;
            s_Revision = 0u;
            s_Spots = new List<AccidentSpot>();
        }
    }
}
