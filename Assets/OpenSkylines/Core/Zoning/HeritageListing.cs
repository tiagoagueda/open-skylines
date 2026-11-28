using System;
using System.Collections.Generic;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Core.Zoning
{
    /// <summary>
    /// Heritage protection (issue #277; docs/design/LAND.md, "Heritage"): a
    /// building is protected when it is listed on its own (a listed building
    /// or monument, <c>HeritageListed</c> on its entity) or stands in a
    /// protected heritage area (<see cref="ProtectedKind.Heritage"/> in the
    /// protected-areas layer, issue #118). A protected building is not the
    /// developers' to replace (no redevelopment), takes no rooftop panels,
    /// and comes down in a game only through politics (decision kind
    /// <c>heritage_demolition</c>, <c>HeritageDemolition</c>, issue
    /// #324). Listing a building in a game is part of the urban plan (a
    /// <c>land_use_plan_change</c>); lifting a listing is as grave as
    /// demolition and goes the same way (<c>heritage_demolition</c>). The
    /// scenario editor lists and delists freely. Pure.
    /// </summary>
    public static class HeritageListing
    {
        /// <summary>Whether a building is protected: listed on its own, or standing on land of these kinds that includes heritage.</summary>
        public static bool IsProtected(bool listed, ProtectedKind kinds) => listed || (kinds & ProtectedKind.Heritage) != 0;

        /// <summary>
        /// Whether an OpenStreetMap building's tags make it a listed building:
        /// any <c>heritage</c> value (the level of protection: 1 world
        /// heritage, 2 national, 4 regional...) or <c>listed_status</c>
        /// (England's grades), but not "no". <c>historic=*</c> alone is not
        /// enough: old is not the same as protected.
        /// </summary>
        public static bool ListedByTags(IReadOnlyDictionary<string, string> tags)
        {
            if (tags == null) return false;
            return Listed(tags.TryGetValue("heritage", out string heritage) ? heritage : null)
                || Listed(tags.TryGetValue("listed_status", out string status) ? status : null);
        }

        static bool Listed(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            string v = value.Trim().ToLowerInvariant();
            return v != "no" && v != "none" && v != "unlisted";
        }

        /// <summary>Why the player's listing or delisting does nothing (English, marked), or null: there must be a building, standing, not already so.</summary>
        public static string ListingRefusal(bool hasBuilding, bool comingDown, bool listedNow, bool list)
        {
            if (!hasBuilding) return Translations.Mark("There is no building there.");
            if (comingDown) return Translations.Mark("The building is already coming down.");
            if (listedNow && list) return Translations.Mark("The building is already listed.");
            if (!listedNow && !list) return Translations.Mark("The building is not listed.");
            return null;
        }

        /// <summary>Why a protected building may not be pulled down without approval (English, marked).</summary>
        public static string DemolitionRefusal(bool listed) => listed
            ? Translations.Mark("A listed building: it comes down only once politics approves.")
            : Translations.Mark("A building in a protected heritage area: it comes down only once politics approves.");

        /// <summary>
        /// The proposal to list the building at <paramref name="at"/>, built
        /// in <paramref name="builtYear"/> (0 when unknown): a change to the
        /// urban plan (kind <c>land_use_plan_change</c>). Conservationists and
        /// neighbours favour it (the townscape stays); growth does not (the
        /// owner can no longer rebuild). <paramref name="payload"/> is the
        /// command to carry out once enacted.
        /// </summary>
        public static ProposalRequest ListRequest(int sponsor, int builtYear, MapPoint at, object payload)
        {
            var city = new int[Topics.Count];
            var local = new int[Topics.Count];
            city[(int)Topic.Pollution] = 200;   // the townscape, which residents count with their surroundings
            local[(int)Topic.Pollution] = 800;
            local[(int)Topic.Housing] = -200;  // nothing bigger goes up there
            return new ProposalRequest
            {
                Kind = Decisions.LandUsePlanChange,
                Title = builtYear > 0 ? "List a building of {0} as heritage" : "List a historic building as heritage",
                TitleArgs = builtYear > 0 ? new object[] { builtYear } : Array.Empty<object>(),
                HasLocation = true,
                Location = at,
                RadiusM = 300,
                SponsorParty = sponsor,
                Stance = new Ideology(0, 20, -30, 0),
                CityImpactBp = city,
                LocalImpactBp = local,
                Payload = payload,
            };
        }

        /// <summary>
        /// The proposal to lift the listing of the building at
        /// <paramref name="at"/> (kind <c>heritage_demolition</c>: once lifted
        /// it can be pulled down or rebuilt like any other). Always contested.
        /// A building that also stands in a protected heritage area stays
        /// protected by the area. <paramref name="payload"/> is the command
        /// to carry out once enacted.
        /// </summary>
        public static ProposalRequest DelistRequest(int sponsor, int builtYear, MapPoint at, object payload)
        {
            var city = new int[Topics.Count];
            var local = new int[Topics.Count];
            city[(int)Topic.Pollution] = -200;
            local[(int)Topic.Pollution] = -1_200;
            local[(int)Topic.Housing] = 200;
            return new ProposalRequest
            {
                Kind = Decisions.HeritageDemolition,
                Title = builtYear > 0 ? "Lift the listing of a building of {0}" : "Lift the listing of a historic building",
                TitleArgs = builtYear > 0 ? new object[] { builtYear } : Array.Empty<object>(),
                HasLocation = true,
                Location = at,
                RadiusM = 300,
                SponsorParty = sponsor,
                Stance = new Ideology(0, -20, 40, 0),
                CityImpactBp = city,
                LocalImpactBp = local,
                Contested = true,
                Payload = payload,
            };
        }
    }
}
