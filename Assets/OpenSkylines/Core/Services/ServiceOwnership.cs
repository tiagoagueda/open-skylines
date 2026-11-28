using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Core.Services
{
    /// <summary>Who runs a public service under the ruleset in force (its <c>services</c> table).</summary>
    public enum ServiceOwner : byte
    {
        Municipality,
        Shared,
        Intermunicipal,
        State,
        Private,
    }

    /// <summary>
    /// Who runs each public service, from the ruleset's <c>services</c> table
    /// (issue #282, docs/GOVERNANCE.md), and so which permission the service
    /// commands need: the municipality's, shared and intermunicipal services
    /// need <see cref="Permissions.ServicesBuild"/> to build and
    /// <see cref="Permissions.ServicesLevel"/> to run; services the state (or
    /// a private concession) runs need <see cref="Permissions.StateServices"/>,
    /// which only god mode's offices hold. A service category takes the
    /// owner of the ruleset entry with its id (<c>police</c>, <c>fire</c>,
    /// <c>health</c>...); a category the ruleset does not name is the
    /// municipality's. A <c>municipal_option</c> (a municipal police next to
    /// the national one) makes it the municipality's to build too.
    /// </summary>
    public sealed class ServiceOwnership
    {
        /// <summary>The ruleset in force's, or null (no ruleset: every service is the municipality's).</summary>
        public static ServiceOwnership Current;

        /// <summary>God mode: the player acts as the state too, so state-run services are theirs to build and run.</summary>
        public static bool GodMode;

        readonly Dictionary<string, (ServiceOwner owner, bool municipalOption)> m_Rules =
            new Dictionary<string, (ServiceOwner, bool)>(StringComparer.Ordinal);

        readonly Dictionary<string, int> m_ShareBp = new Dictionary<string, int>(StringComparer.Ordinal);

        /// <summary>
        /// Declares who runs a service. <paramref name="municipalCostShareBp"/>
        /// is the share of its costs the city pays (the ruleset's
        /// <c>municipal_cost_share</c>; default by owner: the municipality's
        /// all, shared and intermunicipal half, the state's and private ones
        /// nothing). With a <paramref name="municipalOption"/> the city builds
        /// its own (a municipal police) and pays for all of it, except for a
        /// shared service, which keeps its share.
        /// </summary>
        public void Set(string id, ServiceOwner owner, bool municipalOption = false, int municipalCostShareBp = -1)
        {
            if (string.IsNullOrEmpty(id)) return;
            m_Rules[id] = (owner, municipalOption);
            int share = municipalCostShareBp >= 0 ? municipalCostShareBp : DefaultShareBp(owner);
            if (municipalOption && owner != ServiceOwner.Shared) share = EconomyMath.BasisPoints;
            m_ShareBp[id] = Math.Max(0, Math.Min(EconomyMath.BasisPoints, share));
        }

        static int DefaultShareBp(ServiceOwner owner) => owner switch
        {
            ServiceOwner.Municipality => EconomyMath.BasisPoints,
            ServiceOwner.Shared => EconomyMath.BasisPoints / 2,
            ServiceOwner.Intermunicipal => EconomyMath.BasisPoints / 2,
            _ => 0,
        };

        /// <summary>The share of the service's costs the city's budget pays, in basis points (all for one the ruleset does not name).</summary>
        public int MunicipalShareBp(string id)
        {
            if (NationalAssets.TryService(id, out ServiceOwner traded))
            {
                // God mode bought or sold it (issue #330): the new owner's usual share; a municipal option still makes the city's own its own.
                return HasMunicipalOption(id) && traded != ServiceOwner.Shared ? EconomyMath.BasisPoints : DefaultShareBp(traded);
            }

            return id != null && m_ShareBp.TryGetValue(id, out int bp) ? bp : EconomyMath.BasisPoints;
        }

        /// <summary>
        /// What of <paramref name="cents"/> spent on a category (upkeep, a
        /// building) the city pays under the ruleset in force: the rest is
        /// the state's or the operator's, in god mode too.
        /// </summary>
        public static long CityCost(string categoryId, long cents) =>
            EconomyMath.MulDiv(cents, (Current ?? s_None).MunicipalShareBp(categoryId), EconomyMath.BasisPoints);

        // No ruleset: every service is the municipality's, unless god mode traded it.
        static readonly ServiceOwnership s_None = new ServiceOwnership();

        /// <summary>Who runs the category: the ruleset's entry, unless god mode bought or sold it (<see cref="NationalAssets"/>, issue #330).</summary>
        public ServiceOwner OwnerOf(string id) =>
            NationalAssets.TryService(id, out ServiceOwner traded) ? traded
            : id != null && m_Rules.TryGetValue(id, out var r) ? r.owner : ServiceOwner.Municipality;

        /// <summary>Who runs the category under the ruleset in force (the municipality without one) and god mode's deals.</summary>
        public static ServiceOwner OwnerIn(string id) => (Current ?? s_None).OwnerOf(id);

        /// <summary>True when the ruleset has an entry for the category.</summary>
        public bool Names(string id) => id != null && m_Rules.ContainsKey(id);

        public bool HasMunicipalOption(string id) => id != null && m_Rules.TryGetValue(id, out var r) && r.municipalOption;

        /// <summary>True when the state (or a private concession) runs it and the municipality may not run its own.</summary>
        public bool IsStateRun(string id)
        {
            if (id == null || HasMunicipalOption(id)) return false;
            ServiceOwner owner = OwnerOf(id);
            return owner == ServiceOwner.State || owner == ServiceOwner.Private;
        }

        /// <summary>True when the category's service is the state's under the ruleset in force (and god mode's deals).</summary>
        public static bool StateRun(string categoryId) => (Current ?? s_None).IsStateRun(categoryId);

        public static bool StateRun(ServiceType type) => type != null && StateRun(type.CategoryId);

        /// <summary>What building, removing or replacing a building of <paramref name="type"/> needs.</summary>
        public static string BuildPermission(ServiceType type) => StateRun(type) ? Permissions.StateServices : Permissions.ServicesBuild;

        /// <summary>What running a category (opening, closing, its service level) needs.</summary>
        public static string LevelPermission(string categoryId) => StateRun(categoryId) ? Permissions.StateServices : Permissions.ServicesLevel;

        /// <summary>
        /// True when the player may build and run the category's service at
        /// all: the municipality's, or the state's in god mode. Checked by the
        /// commands themselves, so a game without governance keeps the rule too.
        /// </summary>
        public static bool PlayerRuns(string categoryId) => GodMode || !StateRun(categoryId);
    }

    /// <summary>
    /// The service level of each category (issue #282): the share of its
    /// buildings' staff the city pays for, 0 to 10 000 basis points, 10 000
    /// (full service) unless set (<c>SetServiceLevelCommand</c>, permission
    /// <see cref="Permissions.ServicesLevel"/>). It scales the category's
    /// upkeep and, on top of the services department's own level, its
    /// buildings' staffing, and so their capacity and effects. Saved
    /// (<c>services.levels</c>).
    /// </summary>
    public sealed class ServiceLevels
    {
        public const int FullBp = EconomyMath.BasisPoints;

        readonly SortedDictionary<string, int> m_Bp = new SortedDictionary<string, int>(StringComparer.Ordinal);

        /// <summary>Changes with every level set, so the upkeep is booked again.</summary>
        public int Version { get; private set; }

        public int LevelBp(string categoryId) =>
            categoryId != null && m_Bp.TryGetValue(categoryId, out int bp) ? bp : FullBp;

        /// <summary>Sets a category's level, clamped to 0..10 000; false when nothing changed.</summary>
        public bool Set(string categoryId, int levelBp)
        {
            if (string.IsNullOrEmpty(categoryId)) return false;
            int bp = Math.Max(0, Math.Min(FullBp, levelBp));
            if (LevelBp(categoryId) == bp) return false;
            if (bp == FullBp) m_Bp.Remove(categoryId);
            else m_Bp[categoryId] = bp;
            Version++;
            return true;
        }

        /// <summary>The categories not at full service, by id.</summary>
        public IEnumerable<KeyValuePair<string, int>> Reduced => m_Bp;

        /// <summary>A building's staffing: the department's level times the category's.</summary>
        public int StaffingBp(string categoryId, int departmentBp) =>
            (int)EconomyMath.MulDiv(Math.Max(0, Math.Min(FullBp, departmentBp)), LevelBp(categoryId), FullBp);

        /// <summary>A monthly upkeep at the category's level.</summary>
        public long Upkeep(string categoryId, long cents) => EconomyMath.MulDiv(cents, LevelBp(categoryId), FullBp);

        public void Write(BinaryWriter o)
        {
            o.Write(m_Bp.Count);
            foreach (KeyValuePair<string, int> e in m_Bp)
            {
                o.Write(e.Key);
                o.Write(e.Value);
            }
        }

        public static ServiceLevels Read(BinaryReader i)
        {
            var levels = new ServiceLevels();
            int count = i.ReadInt32();
            for (int k = 0; k < count; k++)
            {
                string id = i.ReadString();
                levels.Set(id, i.ReadInt32());
            }

            return levels;
        }
    }
}
