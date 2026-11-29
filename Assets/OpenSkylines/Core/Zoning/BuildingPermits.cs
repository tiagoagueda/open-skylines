using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Zoning
{
    /// <summary>One band of the permit times: buildings up to this floor area wait this long for their permit.</summary>
    public readonly struct PermitTier
    {
        /// <summary>Gross floor area (basements included) up to which this band applies, m²; <see cref="int.MaxValue"/> for no limit.</summary>
        public readonly int UpToM2;

        /// <summary>Calendar days from the application to the permit.</summary>
        public readonly int Days;

        public PermitTier(int upToM2, int days)
        {
            UpToM2 = upToM2;
            Days = days;
        }
    }

    /// <summary>
    /// Building permits (issue #323), from the ruleset's <c>building_permits</c>:
    /// before a private building site starts, the developer applies to the
    /// municipality and waits for the permit (a licence under Portugal's RJUE,
    /// a <i>permis de construire</i> in France). The wait goes by the
    /// building's gross floor area in bands; the application pays the
    /// municipality a fee per square metre (at least <see cref="MinFeeCents"/>).
    /// Rulesets without the table have no permit step (<see cref="None"/>):
    /// their construction base days include it. Integer arithmetic only, so
    /// sites start on the same day on every machine.
    /// </summary>
    public sealed class BuildingPermitRules
    {
        /// <summary>No permit step and no fee: rulesets that leave <c>building_permits</c> out.</summary>
        public static readonly BuildingPermitRules None = new BuildingPermitRules(Array.Empty<PermitTier>(), 0, 0);

        /// <summary>The municipal budget's income line for permit fees (a fee, so current revenue).</summary>
        public const string FeeLine = "fee:building_permits";

        readonly PermitTier[] m_Tiers;

        /// <summary>The bands, smallest first; the last has no limit. Empty for no permit step.</summary>
        public IReadOnlyList<PermitTier> Tiers => m_Tiers;

        /// <summary>The fee per square metre of gross floor area, in hundredths of a cent (1 € = 10 000).</summary>
        public readonly long FeeCentiCentsPerM2;

        /// <summary>The smallest fee for any application, in cents.</summary>
        public readonly long MinFeeCents;

        /// <summary>
        /// The rules from bands (each with a higher limit than the one before,
        /// the last with none) and the fee. Throws on bands that do not rise
        /// or a last band with a limit, as a ruleset error.
        /// </summary>
        public BuildingPermitRules(IReadOnlyList<PermitTier> tiers, long feeCentiCentsPerM2, long minFeeCents)
        {
            m_Tiers = new PermitTier[tiers?.Count ?? 0];
            int previous = 0;
            for (int i = 0; i < m_Tiers.Length; i++)
            {
                PermitTier t = tiers[i];
                if (t.Days < 0) throw new ArgumentException("permit days cannot be negative");
                if (t.UpToM2 <= previous) throw new ArgumentException("'up_to_m2' floor areas must rise from one band to the next");
                if (t.UpToM2 == int.MaxValue && i != m_Tiers.Length - 1) throw new ArgumentException("only the last band may have no 'up_to_m2'");
                previous = t.UpToM2;
                m_Tiers[i] = t;
            }

            if (m_Tiers.Length > 0 && m_Tiers[m_Tiers.Length - 1].UpToM2 != int.MaxValue)
            {
                throw new ArgumentException("the last band must have no 'up_to_m2'");
            }

            FeeCentiCentsPerM2 = Math.Max(0, feeCentiCentsPerM2);
            MinFeeCents = Math.Max(0, minFeeCents);
        }

        /// <summary>The same permit time for every building.</summary>
        public static BuildingPermitRules Flat(int days, long feeCentiCentsPerM2 = 0, long minFeeCents = 0) =>
            new BuildingPermitRules(new[] { new PermitTier(int.MaxValue, days) }, feeCentiCentsPerM2, minFeeCents);

        /// <summary>True when buildings need a permit (or pay for one) under these rules.</summary>
        public bool Required => m_Tiers.Length > 0 || FeeCentiCentsPerM2 > 0 || MinFeeCents > 0;

        /// <summary>Days a building of this gross floor area waits for its permit; 0 without a permit step.</summary>
        public int Days(int grossFloorAreaM2)
        {
            int area = Math.Max(0, grossFloorAreaM2);
            foreach (PermitTier t in m_Tiers)
            {
                if (area <= t.UpToM2) return t.Days;
            }

            return 0;
        }

        /// <summary>The application fee for a building of this gross floor area, in cents (rounded down; never below <see cref="MinFeeCents"/> when the rules charge one).</summary>
        public long FeeCents(int grossFloorAreaM2)
        {
            if (!Required) return 0;
            long fee = (long)Math.Max(0, grossFloorAreaM2) * FeeCentiCentsPerM2 / 100;
            return Math.Max(fee, MinFeeCents);
        }

        /// <summary>
        /// When a site applied for at <paramref name="appliedMs"/> may start
        /// work: the permit's days later, scaled by the game's construction
        /// <paramref name="speed"/> (at once with <paramref name="instant"/>,
        /// the instant-construction cheat).
        /// </summary>
        public long StartMs(long appliedMs, int grossFloorAreaM2, bool instant = false,
            Setup.ConstructionSpeed speed = Setup.ConstructionSpeed.Realistic) =>
            instant ? appliedMs : appliedMs + Setup.ConstructionSpeeds.Days(Days(grossFloorAreaM2), speed) * Calendar.GameCalendar.MsPerDay;

        /// <summary>A site whose work starts at <paramref name="startMs"/> is still waiting for its permit at <paramref name="nowMs"/>.</summary>
        public static bool AwaitingPermit(long startMs, long nowMs) => nowMs < startMs;
    }
}
