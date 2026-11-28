using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Politics
{
    /// <summary>Why a command was refused by <see cref="MunicipalChecks.Check"/>.</summary>
    public enum MunicipalRefusal : byte
    {
        /// <summary>Allowed.</summary>
        None,

        /// <summary>The issuer's offices do not give the permission.</summary>
        Missing,

        /// <summary>Their territorial office gives it, but not where the command acts.</summary>
        OutsideTerritory,

        /// <summary>It acts on another municipality's land, whose own government the issuer is not part of.</summary>
        OtherMunicipality,

        /// <summary>A neighbour's player asked for something city-wide that acts on the governed municipality's town (a service level, a policy), not on their own budget or politics.</summary>
        NotForNeighboursYet,
    }

    /// <summary>
    /// A place a command acts at, for the check: the territory layer's value
    /// there (the municipality's number) and the district (or a
    /// <see cref="GovernedPlace"/> value).
    /// </summary>
    public readonly struct MunicipalPlace
    {
        public readonly byte Municipality;
        public readonly int District;

        public MunicipalPlace(byte municipality, int district)
        {
            Municipality = municipality;
            District = district;
        }
    }

    /// <summary>
    /// The permission check once neighbours have governments of their own
    /// (issue #442): a command acts on the municipalities its places lie in
    /// (a placed command), or on its issuer's municipality (any other), and
    /// each permission is checked against the government of the
    /// municipality acted on. A neighbour's player acts only on their own
    /// municipality's land, and a governed municipality's player on a
    /// player-run neighbour's land only through that neighbour's government
    /// (so not at all, unless they hold an office there). Land of a
    /// neighbour nobody governs as a player is checked as the governed
    /// municipality's, as before. A neighbour's player may give city-wide
    /// only what acts on their own budget and politics (a tax, a loan, a
    /// vote: <c>worksInNeighbour</c>); anything else city-wide acts on the
    /// governed municipality's town and is refused. The game's
    /// own permissions (<c>game.*</c>, the host's) are checked in their own
    /// government. Pure: reads <see cref="GovernanceSession"/>.
    /// </summary>
    public static class MunicipalChecks
    {
        /// <summary>
        /// Whether <paramref name="issuer"/> may do a command needing
        /// <paramref name="permissions"/> at <paramref name="places"/> (null or
        /// empty: not placed, city-wide). Returns <see cref="MunicipalRefusal.None"/>
        /// or why not, with the permission refused in <paramref name="refused"/>.
        /// <paramref name="acting"/>: the municipality it is done for when the
        /// command names one (the game's duties in a neighbour's offices), 0 for
        /// the issuer's own. <paramref name="worksInNeighbour"/>: a city-wide
        /// command that acts only on the municipality's own budget or politics
        /// (a tax, a fee, a loan, a vote), which a neighbour's player may do in
        /// theirs (issue #442).
        /// </summary>
        public static MunicipalRefusal Check(int issuer, IReadOnlyList<string> permissions, IReadOnlyList<MunicipalPlace> places, out string refused,
            byte acting = 0, bool worksInNeighbour = false)
        {
            refused = null;
            if (issuer == GovernanceActors.Rules || permissions == null || permissions.Count == 0)
            {
                return MunicipalRefusal.None;
            }

            byte own = acting != 0 ? acting : GovernanceSession.MunicipalityOf(issuer);
            if (places == null || places.Count == 0)
            {
                foreach (string p in permissions)
                {
                    if (string.IsNullOrEmpty(p))
                    {
                        continue;
                    }

                    if (own != GovernanceSession.HomeMunicipality && !worksInNeighbour && !p.StartsWith("game.", StringComparison.Ordinal))
                    {
                        refused = p;
                        return MunicipalRefusal.NotForNeighboursYet;
                    }

                    MunicipalRefusal why = In(GovernanceSession.For(own) ?? GovernanceSession.Current, issuer, p, GovernedPlace.CityWide);
                    if (why != MunicipalRefusal.None)
                    {
                        refused = p;
                        return why;
                    }
                }

                return MunicipalRefusal.None;
            }

            foreach (MunicipalPlace place in places)
            {
                byte target = GovernanceSession.IsNeighbour(place.Municipality) && GovernanceSession.For(place.Municipality) != null
                    ? place.Municipality
                    : GovernanceSession.HomeMunicipality;
                GovernanceState government = GovernanceSession.For(target);
                foreach (string p in permissions)
                {
                    if (string.IsNullOrEmpty(p))
                    {
                        continue;
                    }

                    if (target != own)
                    {
                        // Someone else's land: their government's to allow (a neighbour's player is never the governed municipality's).
                        if (own != GovernanceSession.HomeMunicipality || (government != null && !government.AllowsAt(issuer, p, place.District)))
                        {
                            refused = p;
                            return MunicipalRefusal.OtherMunicipality;
                        }

                        continue;
                    }

                    MunicipalRefusal why = In(government, issuer, p, place.District);
                    if (why != MunicipalRefusal.None)
                    {
                        refused = p;
                        return why;
                    }
                }
            }

            return MunicipalRefusal.None;
        }

        static MunicipalRefusal In(GovernanceState government, int issuer, string permission, int place)
        {
            if (government == null || government.AllowsAt(issuer, permission, place))
            {
                return MunicipalRefusal.None;
            }

            return government.Allows(issuer, permission) ? MunicipalRefusal.OutsideTerritory : MunicipalRefusal.Missing;
        }

        /// <summary>The refusal, translated, for the timeline.</summary>
        public static string Explain(MunicipalRefusal why, string permission)
        {
            switch (why)
            {
                case MunicipalRefusal.OutsideTerritory:
                    return GovernanceText.OutsideTerritory(permission);
                case MunicipalRefusal.OtherMunicipality:
                    return Translations.T("That is another municipality's land, and its own government's to decide.");
                case MunicipalRefusal.NotForNeighboursYet:
                    return Translations.T("This acts on the main municipality's whole town; in yours, act on your own land, your budget and your assembly.");
                default:
                    return GovernanceText.Missing(permission);
            }
        }
    }
}
