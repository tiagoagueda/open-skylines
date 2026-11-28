using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenSkylines.Core.Politics
{
    /// <summary>What a tier of government is, whatever a country calls it.</summary>
    public enum LevelKind : byte
    {
        /// <summary>The national government (Portugal's Governo, France's État).</summary>
        State,

        /// <summary>A region (a CCDR or autonomous region, a French région).</summary>
        Region,

        /// <summary>Between region and town (a French département, a Portuguese distrito).</summary>
        Province,

        /// <summary>An association of municipalities (an área metropolitana, an intercommunalité).</summary>
        Intermunicipal,

        /// <summary>The municipality: where the player governs.</summary>
        Municipality,

        /// <summary>Below the municipality (a freguesia, a commune déléguée, a borough).</summary>
        SubMunicipal,
    }

    /// <summary>How an office is filled.</summary>
    public enum OfficeFilling : byte
    {
        /// <summary>By the voters, directly or through an elected body (the mayor, a councillor).</summary>
        Election,

        /// <summary>Chosen by the holder of another office (a treasurer, a vereador with a pelouro, a préfet).</summary>
        Appointment,

        /// <summary>Held by whoever holds another office (a parish president sitting in the municipal assembly).</summary>
        ExOfficio,
    }

    /// <summary>Who may play an office.</summary>
    public enum Playability : byte
    {
        /// <summary>Always run by the game (the AI).</summary>
        No,

        /// <summary>A human may hold it in a normal game.</summary>
        Yes,

        /// <summary>Only with the god-mode cheat (the central government).</summary>
        GodMode,
    }

    /// <summary>One tier of government: the state, a region, the municipality, a parish...</summary>
    public sealed class GovernmentTier
    {
        public string Id { get; internal set; }
        public string Name { get; internal set; }
        public LevelKind Kind { get; internal set; }

        /// <summary>The tier above, or null for the top.</summary>
        public string Parent { get; internal set; }
    }

    /// <summary>A body of several members (an assembly, a council, a cabinet).</summary>
    public sealed class GovernmentBody
    {
        public string Id { get; internal set; }
        public string Name { get; internal set; }
        public string Level { get; internal set; }

        /// <summary>The ruleset's elected body that fills it (<c>elections.bodies[].id</c>), or null when it is not elected by the game's elections.</summary>
        public string Elections { get; internal set; }
    }

    /// <summary>
    /// An office a person holds: the mayor, the treasurer, a vereador, the
    /// préfet. Its permissions are what its holder may do in the game.
    /// </summary>
    public sealed class OfficeDefinition
    {
        public string Id { get; internal set; }
        public string Name { get; internal set; }

        /// <summary>Lucide icon name, for the pictogram-first UI.</summary>
        public string Icon { get; internal set; }

        public string Level { get; internal set; }

        /// <summary>The body the office belongs to or presides, or null.</summary>
        public string Body { get; internal set; }

        public OfficeFilling Filling { get; internal set; }

        /// <summary>For <see cref="OfficeFilling.Election"/>: the body whose vote fills it, or null for a direct election.</summary>
        public string ElectedBy { get; internal set; }

        /// <summary>For <see cref="OfficeFilling.Appointment"/>: the office whose holder appoints.</summary>
        public string AppointedBy { get; internal set; }

        /// <summary>For <see cref="OfficeFilling.ExOfficio"/>: the office whose holder holds this one too.</summary>
        public string HolderOf { get; internal set; }

        /// <summary>The body whose members the holder must be chosen from, or null (recorded for the AI and the UI).</summary>
        public string ChosenFrom { get; internal set; }

        /// <summary>The office above in the chain of command, or null at the top. Defaults to <see cref="AppointedBy"/>.</summary>
        public string ReportsTo { get; internal set; }

        /// <summary>
        /// Offices whose holder may remove this one's holder. Defaults: the
        /// appointer for an appointed office; nobody for an elected one (only
        /// the voters or a motion remove it).
        /// </summary>
        public IReadOnlyList<string> DismissedBy { get; internal set; } = Array.Empty<string>();

        /// <summary>An appointment must be approved through politics first (decision kind <c>office_appointment</c>).</summary>
        public bool AppointmentVote { get; internal set; }

        /// <summary>A dismissal must be approved through politics first (decision kind <c>office_dismissal</c>).</summary>
        public bool DismissalVote { get; internal set; }

        /// <summary>The head of government at its level (the mayor, the maire, the presidente da câmara).</summary>
        public bool Head { get; internal set; }

        public Playability Playable { get; internal set; }

        /// <summary>How many people may hold it at once (vereadores, councillors).</summary>
        public int MaxHolders { get; internal set; } = 1;

        /// <summary>Grants every holder has (ids, <c>area.*</c> or <c>*</c>).</summary>
        public IReadOnlyList<string> Grants { get; internal set; } = Array.Empty<string>();

        /// <summary>
        /// Grants the appointer may hand to each holder on top of
        /// <see cref="Grants"/> (a pelouro, a délégation), within what the
        /// appointer may do. Empty: nothing is delegated.
        /// </summary>
        public IReadOnlyList<string> Delegable { get; internal set; } = Array.Empty<string>();

        public bool Delegated => Delegable.Count > 0;

        /// <summary>
        /// Each holder serves one territory of the municipality (a parish, a
        /// commune déléguée, a district: one of the map's districts) and acts
        /// on the map only there (issue #327). Default: true for an office of
        /// a <see cref="LevelKind.SubMunicipal"/> level. <see cref="MaxHolders"/>
        /// then counts per territory.
        /// </summary>
        public bool Territorial { get; internal set; }
    }

    /// <summary>
    /// The government hierarchy a ruleset uses: its tiers, bodies and
    /// offices, who fills each office, who answers to whom, and what each
    /// office may do. Read from a governance script (see docs/GOVERNANCE.md);
    /// immutable once read.
    /// </summary>
    public sealed class GovernanceDefinition
    {
        public string Id { get; internal set; }
        public string Name { get; internal set; }
        public string Description { get; internal set; } = string.Empty;

        /// <summary>ISO country code, or empty for a generic hierarchy.</summary>
        public string Country { get; internal set; } = string.Empty;

        public IReadOnlyList<GovernmentTier> Levels { get; internal set; } = Array.Empty<GovernmentTier>();
        public IReadOnlyList<GovernmentBody> Bodies { get; internal set; } = Array.Empty<GovernmentBody>();
        public IReadOnlyList<OfficeDefinition> Offices { get; internal set; } = Array.Empty<OfficeDefinition>();

        /// <summary>The tier the player governs (a municipality).</summary>
        public string PlayerLevel { get; internal set; }

        /// <summary>The head office of <see cref="PlayerLevel"/>: what winning the election gives.</summary>
        public string HeadOffice { get; internal set; }

        /// <summary>The office a player holds out of power (an elected councillor), or null.</summary>
        public string OppositionOffice { get; internal set; }

        /// <summary>The head office of the state, given to the player in god mode, or null.</summary>
        public string StateOffice { get; internal set; }

        /// <summary>Every permission valid in this hierarchy: the game's and the script's own, sorted.</summary>
        public IReadOnlyList<string> KnownPermissions { get; internal set; } = Permissions.Builtin;

        public GovernmentTier Level(string id) => Levels.FirstOrDefault(l => l.Id == id);
        public GovernmentBody Body(string id) => Bodies.FirstOrDefault(b => b.Id == id);
        public OfficeDefinition Office(string id) => Offices.FirstOrDefault(o => o.Id == id);

        /// <summary>The offices that report to <paramref name="officeId"/>, directly or not, in script order.</summary>
        public IEnumerable<OfficeDefinition> Below(string officeId) => Offices.Where(o => o.Id != officeId && IsAbove(officeId, o.Id));

        /// <summary>True when <paramref name="upper"/> is above <paramref name="lower"/> in the chain of command.</summary>
        public bool IsAbove(string upper, string lower)
        {
            string at = Office(lower)?.ReportsTo;
            for (int guard = 0; at != null && guard < Offices.Count; guard++)
            {
                if (at == upper)
                {
                    return true;
                }

                at = Office(at)?.ReportsTo;
            }

            return false;
        }

        /// <summary>The tiers from the top down to <paramref name="levelId"/>.</summary>
        public IEnumerable<GovernmentTier> PathTo(string levelId)
        {
            var path = new List<GovernmentTier>();
            for (GovernmentTier t = Level(levelId); t != null && path.Count <= Levels.Count; t = Level(t.Parent))
            {
                path.Add(t);
            }

            path.Reverse();
            return path;
        }

        /// <summary>The permissions an office's grants cover (not counting delegation).</summary>
        public List<string> PermissionsOf(OfficeDefinition office) => Permissions.Expand(office.Grants, KnownPermissions);
    }
}
