using System;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Core.Services
{
    /// <summary>
    /// Service staff as real jobs (issue #299, docs/design/SERVICES.md "Staff
    /// and upkeep"): a building's posts by skill level, which the economy fills
    /// from the labour market (<see cref="EconomyWorld.SetPublicPosts"/>); its
    /// staffing from the people actually at work; and its running costs apart
    /// from the wages, which the city pays for the staff it hired.
    /// </summary>
    public static class ServiceStaffing
    {
        /// <summary>A public service's staff when its type says nothing: a fifth basic, two fifths skilled, three tenths professional, a tenth expert.</summary>
        public static readonly int[] DefaultSkillsMilli = { 200, 400, 300, 100 };

        /// <summary>Share of a type's upkeep that is staff wages when its type says nothing: 70 %.</summary>
        public const int DefaultStaffShareBp = 7000;

        /// <summary>Null when the type's staff mix and wage share are sound, else why not (for content authors, not translated).</summary>
        public static string Check(ServiceType t)
        {
            if (t.StaffShareBp < 0 || t.StaffShareBp > EconomyMath.BasisPoints) return $"service '{t.Id}': staff share must be 0 to 1";
            int[] mix = t.StaffSkillsMilli;
            if (mix == null || mix.Length != GoodDef.SkillCount) return $"service '{t.Id}': staff skills need {GoodDef.SkillCount} shares";
            int sum = 0;
            foreach (int m in mix)
            {
                if (m < 0) return $"service '{t.Id}': staff skill shares must not be negative";
                sum += m;
            }

            return sum == 1000 ? null : $"service '{t.Id}': staff skill shares must add up to 1";
        }

        /// <summary>
        /// The posts a building of <paramref name="type"/> wants at
        /// <paramref name="staffingBp"/> of its staff (<see cref="ServiceUpkeep.Staffed"/>),
        /// by skill level, split by its mix with the largest remainders (lower
        /// skill first on ties), so they always add up.
        /// </summary>
        public static int[] Posts(ServiceType type, int staffingBp)
        {
            var posts = new int[GoodDef.SkillCount];
            int total = ServiceUpkeep.Staffed(type, staffingBp);
            if (total <= 0) return posts;
            int[] mix = type.StaffSkillsMilli != null && type.StaffSkillsMilli.Length == GoodDef.SkillCount ? type.StaffSkillsMilli : DefaultSkillsMilli;
            var remainder = new long[GoodDef.SkillCount];
            int given = 0;
            for (int s = 0; s < posts.Length; s++)
            {
                long exact = (long)total * Math.Max(0, mix[s]);
                posts[s] = (int)(exact / 1000);
                remainder[s] = exact % 1000;
                given += posts[s];
            }

            for (int left = total - given; left > 0; left--)
            {
                int best = -1;
                for (int s = 0; s < posts.Length; s++)
                {
                    if (mix[s] > 0 && (best < 0 || remainder[s] > remainder[best])) best = s;
                }

                if (best < 0) best = 0;
                posts[best]++;
                remainder[best] = -1;
            }

            return posts;
        }

        /// <summary>
        /// A building's staffing from the people at work: <paramref name="workers"/>
        /// over its type's staff, at most <paramref name="levelBp"/> (what the
        /// service level pays for). A type without staff runs at the level.
        /// </summary>
        public static int StaffingBp(ServiceType type, int levelBp, int workers)
        {
            int level = Math.Max(0, Math.Min(EconomyMath.BasisPoints, levelBp));
            if (type == null || type.Staff <= 0) return level;
            long bp = EconomyMath.MulDiv(Math.Max(0, workers), EconomyMath.BasisPoints, type.Staff);
            return (int)Math.Min(level, bp);
        }

        /// <summary>A type's running cost a month apart from the staff's wages: its upkeep less its <see cref="ServiceType.StaffShareBp"/>.</summary>
        public static long RunningCostCents(ServiceType type) =>
            type == null ? 0 : type.UpkeepCentsPerMonth - EconomyMath.MulDiv(type.UpkeepCentsPerMonth, Math.Max(0, Math.Min(EconomyMath.BasisPoints, type.StaffShareBp)), EconomyMath.BasisPoints);

        /// <summary>
        /// When a type's staff work: around the clock for the emergency and
        /// residential services (vehicles, hospital beds, prisons), school
        /// hours on weekdays for schools and day care, office hours otherwise.
        /// </summary>
        public static OpeningHours Hours(ServiceType type)
        {
            if (type == null) return OpeningHours.For(IndustryKind.Office);
            if (type.Vehicles != null || type.Beds > 0 || type.Demand == ServiceDemand.Inmates) return OpeningHours.Always;
            switch (type.Demand)
            {
                case ServiceDemand.Pupils:
                case ServiceDemand.PrimaryPupils:
                case ServiceDemand.SecondaryPupils:
                case ServiceDemand.Infants:
                case ServiceDemand.Students:
                    return new OpeningHours(8 * 60, 18 * 60, OpeningHours.Weekdays);
                default:
                    return OpeningHours.For(IndustryKind.Office);
            }
        }

        /// <summary>The posts of a building, for the economy: none when it is closed.</summary>
        public static PublicPost Post(int id, float x, float z, ServiceType type, bool open, int levelBp) => new PublicPost
        {
            Id = id,
            Position = new MapPoint((int)Math.Round(x, MidpointRounding.AwayFromZero), (int)Math.Round(z, MidpointRounding.AwayFromZero)),
            Posts = open && type != null ? Posts(type, levelBp) : new int[GoodDef.SkillCount],
            Hours = Hours(type),
        };
    }
}
