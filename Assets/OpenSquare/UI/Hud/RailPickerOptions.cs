using System;
using System.Collections.Generic;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Rail;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Roads.Lanes;
using OpenSquare.Core.Setup;
using OpenSquare.Presentation.Tools;

namespace OpenSquare.UI
{
    /// <summary>
    /// The rail picker's rows in the Tracks menu (issue #612): the number of
    /// tracks, the electrification, the power system and the gauge of the
    /// railway in hand, and the tram track's gauge (also in the Roads menu,
    /// for a street with tram track in it). A row offers only what the
    /// ruleset gives the kind of line (<see cref="RailPicker"/>), each choice a
    /// built preset, and shows while track of that network is in hand. Below
    /// them, the presets packages add. Choosing changes the road tool's
    /// cross-section, as the preset buttons do; track is built through the
    /// command queue.
    /// </summary>
    static class RailPickerOptions
    {
        const string Group = "Tracks";

        static CrossSection s_For;
        static RailRules s_Rules;
        static RailCrossSection s_Rail;

        /// <summary>The railway preset in hand, or null (tram track, a road, the gauge changer). Read once per section chosen.</summary>
        static RailCrossSection InHand()
        {
            if (!ReferenceEquals(s_For, RoadTool.Section) || !ReferenceEquals(s_Rules, RailRules.Current))
            {
                s_For = RoadTool.Section;
                s_Rules = RailRules.Current;
                s_Rail = RailSections.RailOf(s_For);
            }

            return s_Rail;
        }

        static bool TramInHand() => RoadTool.Section != null && RoadTool.Section.Network == TrackNetwork.Tram;

        /// <summary>A street with tram track in it in hand: a road that trams share (<see cref="TrackNetwork.Road"/>).</summary>
        static bool StreetTramInHand() =>
            RoadTool.Section != null && RoadTool.Section.Network == TrackNetwork.Road && RoadTool.Section.Has(LaneType.LightRail);

        /// <param name="pick">Puts a preset in the road tool (the Tracks menu's own way).</param>
        /// <param name="era">Why a preset's track is not built yet in the game's year, or null.</param>
        public static void Register(Action<string> pick, Func<string, string> era)
        {
            RailRules rules = RailRules.Current;
            for (int n = 1; n <= 4; n++)
            {
                int tracks = n;
                (string _, string name, string _) = RailPresets.NameParts(RailKind.Commuter, tracks, Electrification.None);
                Axis("tracks." + tracks, "rail-tracks", 110 + tracks, name, tracks == 1 ? "minus" : tracks == 2 ? "equal" : tracks == 3 ? "menu" : "rows-3",
                    () => Translations.T(name), rail => RailPicker.With(rail, RailRules.Current, tracks: tracks), rail => rail.TrackCount == tracks, pick, era);
            }

            foreach (Electrification e in (Electrification[])Enum.GetValues(typeof(Electrification)))
            {
                Electrification electrification = e;
                (string _, string _, string name) = RailPresets.NameParts(RailKind.Commuter, 2, electrification);
                Axis("electrification." + (int)e, "rail-electrification", 120 + (int)e, name,
                    e == Electrification.None ? "fuel" : e == Electrification.Overhead ? "cable" : "zap",
                    () => Translations.T(name), rail => RailPicker.With(rail, RailRules.Current, electrification: electrification),
                    rail => rail.Electrification == electrification, pick, era);
            }

            List<PowerSystem> systems = RailPicker.PowerSystems(rules);
            for (int i = 0; i < systems.Count; i++)
            {
                PowerSystem system = systems[i];
                Axis("power." + system.IdPart, "rail-power", 130 + i, Translations.Mark("Power system"), "plug",
                    () => system.ToString(), rail => RailPicker.With(rail, RailRules.Current, power: system), rail => rail.Power == system, pick, era);
            }

            List<(int gauge, int second)> gauges = RailPicker.Gauges(rules);
            for (int i = 0; i < gauges.Count; i++)
            {
                (int gauge, int second) = gauges[i];
                Axis("gauge." + gauge + "." + second, "rail-gauge", 150 + i,
                    second > 0 ? Translations.Mark("Dual gauge: three or four rails, for trains of either") : Translations.Mark("Track gauge"), "ruler",
                    () => second > 0 ? Translations.T("{0} + {1}", DisplayUnits.Millimetres(gauge), DisplayUnits.Millimetres(second)) : DisplayUnits.Millimetres(gauge),
                    rail => RailPicker.With(rail, RailRules.Current, gauge: (gauge, second)),
                    rail => rail.GaugeMm == gauge && rail.SecondGaugeMm == second, pick, era);
            }

            List<int> tramGauges = RailPicker.TramGauges(rules);
            for (int i = 0; i < tramGauges.Count; i++)
            {
                int gauge = tramGauges[i];
                HudRegistry.Register(new HudMenuOption
                {
                    Id = "track.tram-gauge." + gauge, Group = Group, Row = "tram-gauge", Order = 170 + i,
                    Name = Translations.Mark("Tram track gauge: a tram only runs on track of its own gauge"), LucideIcon = "ruler",
                    Label = () => DisplayUnits.Millimetres(gauge),
                    Shown = TramInHand,
                    IsSelected = () => TramInHand() && Gauge(RoadTool.Section) == gauge,
                    Select = () =>
                    {
                        if (TramInHand()) RoadTool.Section = RoadTool.Section.WithTrackGauge(gauge);
                    },
                });
            }

            // The same gauges for a street's tram track, in the Roads menu (#829): a street with tram lines is a road.
            for (int i = 0; i < tramGauges.Count; i++)
            {
                int gauge = tramGauges[i];
                HudRegistry.Register(new HudMenuOption
                {
                    Id = "road.tram-gauge." + gauge, Group = "Roads", Row = "tram-gauge", Order = 420 + i,
                    Name = Translations.Mark("Tram track gauge: a tram only runs on track of its own gauge"), LucideIcon = "ruler",
                    Label = () => DisplayUnits.Millimetres(gauge),
                    Shown = StreetTramInHand,
                    IsSelected = () => StreetTramInHand() && Gauge(RoadTool.Section) == gauge,
                    Select = () =>
                    {
                        if (StreetTramInHand()) RoadTool.Section = RoadTool.Section.WithTrackGauge(gauge);
                    },
                });
            }

            // The presets packages add (their own formations), by name.
            int at = 0;
            foreach (string packaged in RailPresets.PackageIds)
            {
                string id = packaged;
                CrossSection preset = RoadPresets.Get(id);
                if (preset == null) continue;
                string name = preset.Name ?? id;
                HudRegistry.Register(new HudMenuOption
                {
                    Id = "track.package." + id, Group = Group, Row = "rail-packages", Order = 180 + at++,
                    Name = name, LucideIcon = "package",
                    Label = () => Translations.T(name),
                    IsSelected = () => RoadTool.Section != null && RoadTool.Section.Id == id,
                    Permission = () => RoadCosts.PermissionFor(preset, null),
                    AsksState = () => era(id) == null && Presentation.Tools.RoadTool.AsksTheState(preset), // #608
                    Refusal = () => era(id),
                    Select = () => pick(id),
                });
            }
        }

        static int Gauge(CrossSection section) => section.TrackGaugeMm > 0 ? section.TrackGaugeMm : RailRules.StandardGaugeMm;

        /// <summary>One choice of one axis: shown when the rules offer the railway in hand that, and picking the preset which has it.</summary>
        static void Axis(string id, string row, int order, [Localised] string name, string icon, Func<string> label, Func<RailCrossSection, string> target,
            Func<RailCrossSection, bool> chosen, Action<string> pick, Func<string, string> era)
        {
            // The preset the button picks, worked out again only when the track in hand changes.
            RailCrossSection from = null;
            string to = null;
            CrossSection built = null;
            string Target()
            {
                RailCrossSection rail = InHand();
                if (!ReferenceEquals(rail, from))
                {
                    from = rail;
                    to = rail == null ? null : target(rail);
                    built = to == null ? null : RoadPresets.Get(to);
                }

                return to;
            }

            HudRegistry.Register(new HudMenuOption
            {
                Id = "track.rail." + id, Group = Group, Row = row, Order = order,
                Name = name, LucideIcon = icon, Label = label,
                Shown = () => Target() != null,
                IsSelected = () => InHand() is RailCrossSection rail && chosen(rail),
                // Main lines are the state's in most rulesets, as with the preset buttons.
                Permission = () => Target() != null && built != null ? RoadCosts.PermissionFor(built, null) : null,
                AsksState = () => Target() is string preset && built != null && era(preset) == null && RoadTool.AsksTheState(built), // #608
                Refusal = () => Target() is string preset ? era(preset) : null,
                Select = () =>
                {
                    if (Target() is string preset) pick(preset);
                },
            });
        }
    }
}
