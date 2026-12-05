using System;
using System.Collections.Generic;
using OpenSquare.Core.Localization;

namespace OpenSquare.UI
{
    /// <summary>
    /// The line every map mode's legend ends with: how to improve what it
    /// shows (issue #685). One entry a legend, keyed by the lens id the legend
    /// gives (<c>new MapLegend(..., lens: "noise")</c>, usually the
    /// <c>HudOverlay</c>'s id). A new map mode adds its entry here and passes
    /// its id; <c>LensHelpTests</c> fails for a legend without one. A map
    /// mode with no legend has its line in <see cref="NoLegend"/>, and the
    /// overlay menu shows it in the button's tooltip (as it does every
    /// map mode's). Say what
    /// the player can do in this game, in one sentence, in words that hold in
    /// any region. Unity-free.
    /// </summary>
    public static class LensHelp
    {
        static readonly Dictionary<string, string> s_Help = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["accessibility"] = Translations.Mark("To improve: bring workplaces nearer to homes, and link them with public transport and direct paths for walking and cycling."),
            ["accidents"] = Translations.Mark("To improve: where crashes gather, lower the speed limit or change the junction."),
            ["contamination"] = Translations.Mark("To improve: clean up dirty ground, and keep heavy industry, waste plants and fuel stores away from homes and farms."),
            ["crime"] = Translations.Mark("To improve: cover the area with police, bring jobs to those looking for work, and restore or replace abandoned and run-down buildings."),
            ["demand"] = Translations.Mark("To improve: zone more land, along roads with services, for the uses wanted most."),
            ["displacement"] = Translations.Mark("To improve: zone more homes so rents ease, take buildings into social housing, and avoid demolishing homes people live in."),
            ["districts"] = Translations.Mark("To use: give a district its own policies where one place needs different rules from the rest."),
            ["fibre"] = Translations.Mark("To improve: lay fibre along the streets where homes and firms are not yet on it, and connect the buildings beside it."),
            ["fire-risk"] = Translations.Mark("To improve: cover the area with fire stations, and break up woods and dense blocks with roads or open ground."),
            ["flood-depth"] = Translations.Mark("To improve: build flood walls or levees, add storm drains against rain, and keep new buildings off low ground."),
            ["gas"] = Translations.Mark("To improve: extend the gas mains to the homes and firms that are off them, and add regulators or LNG where supply runs short."),
            ["geology"] = Translations.Mark("To use: the ground stays as it is, so choose where to build and how deep to dig by what lies there."),
            ["groundwater"] = Translations.Mark("To improve: pump less where the water table falls, and keep wells and sources away from pollution and dirty ground."),
            ["heat"] = Translations.Mark("To improve: plant trees and add parks or water among the buildings that run hot."),
            ["heating"] = Translations.Mark("To improve: add heat plants near the cold districts, and connect the buildings along the heat mains."),
            ["height-limits"] = Translations.Mark("To use: build lower under these limits, or put tall buildings outside them."),
            ["landslide"] = Translations.Mark("To improve: keep buildings off the riskiest slopes, ease steep ground by terraforming, and keep the woods that hold it."),
            ["landuse"] = Translations.Mark("To use: plan each area for what it should become, keeping homes apart from heavy industry."),
            ["landvalue"] = Translations.Mark("To improve: bring services, parks and daily needs within reach, and cut noise, dirty air and crime."),
            ["noise"] = Translations.Mark("To improve: lower speed limits, move through traffic and lorries away from homes, or build noise walls."),
            ["opinion"] = Translations.Mark("To improve: where people are unhappy, find their reasons in a household's card and put those right first."),
            ["parking"] = Translations.Mark("To improve: where it is full, add car parks or kerb parking, charge for the kerb, or give drivers good public transport."),
            ["parking-walk"] = Translations.Mark("To improve: add a car park or kerb parking near the doors with long walks or no space."),
            ["power"] = Translations.Mark("To improve: add power, wind or solar and storage where the grid runs short, and connect the homes that are dark."),
            ["phone-coverage"] = Translations.Mark("To improve: add mobile masts near weak or busy streets, and move to newer generations as they arrive."),
            ["rent"] = Translations.Mark("To improve: zone more homes so rents ease, bring better paid jobs within reach, or add social housing."),
            ["pollution"] = Translations.Mark("To improve: keep industry and burning power plants away and downwind from homes, and take traffic off the streets people live on."),
            ["resource-amounts"] = Translations.Mark("To use: survey before you build, and open new works where plenty is left."),
            ["response-times"] = Translations.Mark("To improve: put stations nearer the slow districts, give them enough vehicles and ease the traffic on their way."),
            ["river-flow"] = Translations.Mark("To improve: dams can hold floods back and release water in dry spells; keep buildings off the flood plain."),
            ["sewage"] = Translations.Mark("To improve: connect homes to the sewers, and add treatment works where the sewage has none nearby."),
            ["services"] = Translations.Mark("To improve: place service buildings near the homes left out, on roads that reach them, and keep them funded."),
            ["soil"] = Translations.Mark("To improve: rest worn fields or rotate their crops, and keep contamination away from farmland."),
            ["storm"] = Translations.Mark("To improve: add storm drains and outlets where streets flood, and keep them clear of silt."),
            ["telecom"] = Translations.Mark("To improve: add exchanges and masts where internet and television are weak, and connect the homes left out."),
            ["traffic"] = Translations.Mark("To improve: give slow places another route or more room, adjust their junctions, and move trips to public transport, walking and cycling."),
            ["trees"] = Translations.Mark("To improve: plant trees along streets and add parks where there is little green."),
            ["walkability"] = Translations.Mark("To improve: put shops, jobs, schools, healthcare and leisure within a 15-minute walk of homes, with direct footpaths."),
            ["water-pollution"] = Translations.Mark("To improve: connect sewers to treatment works and keep untreated outfalls away from intakes and shores."),
            ["transit-lines"] = Translations.Mark("To improve: give slow lines priority at junctions, and add stops where homes and jobs are far from a line."),
            ["unconnected"] = Translations.Mark("To improve: connect the buildings that are on no network, starting with the homes that have no water or power."),
            ["water"] = Translations.Mark("To improve: add waterworks or storage where pressure is low, and replace the pipes where water is lost."),
            ["wellbeing"] = Translations.Mark("To improve: look at the weakest part in the breakdown where the camera looks, and put that right first."),

            // Map modes with no legend: the line is in the overlay button's tooltip only.
            ["power"] = Translations.Mark("To improve: join dark buildings to a substation through powered lines, and build plants or links enough for the peak."),
            ["water"] = Translations.Mark("To improve: run mains from a pumping station or treatment works to the dry buildings, and add sources before demand passes them."),
            ["sewage"] = Translations.Mark("To improve: connect buildings to sewers that fall to a treatment works, and enlarge the works before it overflows."),
            ["storm"] = Translations.Mark("To improve: lay storm drains under the streets that flood, leading downhill to an outfall or a pond."),
            ["gas"] = Translations.Mark("To improve: run gas mains from a supply to the streets without them, with a regulator where the pressure falls."),
            ["fibre"] = Translations.Mark("To improve: run fibre from an exchange along the streets left out."),
            ["telecom"] = Translations.Mark("To improve: bring fibre or cable to the streets with slow internet or no television."),
            ["heating"] = Translations.Mark("To improve: run heat pipes from a heating plant to the dense blocks near it."),
            ["groundwater"] = Translations.Mark("To use: sink wells where the water table is high and clean, and keep deep basements and tunnels above it."),
            ["unconnected"] = Translations.Mark("To improve: bring electricity, water and sewers from the nearest network to the buildings shown."),
            ["resources"] = Translations.Mark("To use: survey before you build, and open quarries and mines where the richest deposits lie."),
            ["territory"] = Translations.Mark("To use: build within your municipality; across the border the neighbour decides."),
            ["protected"] = Translations.Mark("To use: keep building off protected land, or build only what its protection allows."),
            ["transit.lines"] = Translations.Mark("To improve: add lines where homes and jobs are far from a stop, and more vehicles where lines are full."),
            ["underground"] = Translations.Mark("To use: cut deeper or shallower to see pipes, tunnels and basements at each depth."),
        };

        /// <summary>Map modes with no legend: their line shows only in the overlay button's tooltip.</summary>
        public static readonly IReadOnlyList<string> NoLegend = new[]
        {
            "power", "water", "sewage", "storm", "gas", "fibre", "telecom", "heating", "groundwater", "unconnected",
            "resources", "territory", "protected", "transit.lines", "underground",
        };

        /// <summary>The ids that have a line.</summary>
        public static IEnumerable<string> Lenses => s_Help.Keys;

        /// <summary>The line for a lens, English marked for translation; null for an unknown id.</summary>
        public static string For(string lensId) => lensId != null && s_Help.TryGetValue(lensId, out string help) ? help : null;
    }
}
