using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Economy
{
    /// <summary>A resident working outside the city (issue #302): where they work, by which road or railway they leave, and their pay.</summary>
    public struct OutsideJob
    {
        public long PersonId;
        public int HouseholdId;
        public SkillLevel Skill;
        public long MonthlyWageCents;

        /// <summary>The region (a neighbouring municipality, or any summed region with jobs) they work in.</summary>
        public int RegionId;

        /// <summary>The link (<see cref="ExternalLinkView.Id"/>) they leave the map by, and where it is: their trips to work end there.</summary>
        public int LinkId;
        public MapPoint Gate;

        /// <summary>Their home when hired, to find another link if theirs goes.</summary>
        public MapPoint Home;

        /// <summary>The job id the people model carries for them (<see cref="OutsideJobs.JobIdOf"/>).</summary>
        public int JobId => OutsideJobs.JobIdOf(RegionId);
    }

    /// <summary>
    /// Residents who commute out to jobs in the regions (issue #302; docs/ECONOMY.md,
    /// "Commuting out"): the mirror of the in-commuters. A resident the city's firms
    /// and services could not hire takes a job in a region with work at their level
    /// (or one below) when the trip is short enough: across the map to the region's
    /// road or railway nearest home, plus a fixed leg beyond the edge. Their wage
    /// counts in their household's income; no firm of the city pays it, and it
    /// raises no business tax. Kept and saved by the <see cref="EconomyWorld"/>
    /// (economy save version 9), in hiring order.
    /// </summary>
    public sealed class OutsideJobs
    {
        /// <summary>Job ids from here up to <see cref="PublicStaff.JobIdBase"/> are jobs outside, one per region; firms' ids stay below.</summary>
        public const int JobIdBase = 1 << 28;

        /// <summary>Jobs a region's firms fill from the city, per thousand of its jobs, by skill level.</summary>
        public static readonly int[] PerThousandJobs = { 20, 20, 10, 4 };

        readonly List<OutsideJob> m_Workers = new List<OutsideJob>();

        public static bool IsJob(int jobId) => jobId >= JobIdBase && jobId < PublicStaff.JobIdBase;

        public static int JobIdOf(int regionId) => JobIdBase + regionId;

        /// <summary>The region of an outside job id, or -1.</summary>
        public static int RegionOf(int jobId) => IsJob(jobId) ? jobId - JobIdBase : -1;

        /// <summary>Jobs at a skill level a region with <paramref name="regionJobs"/> jobs offers the city's residents.</summary>
        public static int Capacity(int regionJobs, SkillLevel skill) => (int)((long)Math.Max(0, regionJobs) * PerThousandJobs[(int)skill] / 1000);

        /// <summary>Everyone working outside, in hiring order.</summary>
        public IReadOnlyList<OutsideJob> Workers => m_Workers;

        public int Count => m_Workers.Count;

        /// <summary>Changes whenever someone is hired, let go or paid differently. Not saved.</summary>
        public int Version { get; internal set; }

        /// <summary>Residents working in a region (all levels, or one).</summary>
        public int CountIn(int regionId, SkillLevel? skill = null)
        {
            int n = 0;
            foreach (OutsideJob j in m_Workers)
            {
                if (j.RegionId == regionId && (skill == null || j.Skill == skill.Value)) n++;
            }

            return n;
        }

        /// <summary>Residents of a skill level working outside.</summary>
        public int CountAt(SkillLevel skill)
        {
            int n = 0;
            foreach (OutsideJob j in m_Workers)
            {
                if (j.Skill == skill) n++;
            }

            return n;
        }

        /// <summary>Their wages a month, in cents.</summary>
        public long MonthlyWagesCents
        {
            get
            {
                long sum = 0;
                foreach (OutsideJob j in m_Workers) sum += j.MonthlyWageCents;
                return sum;
            }
        }

        internal List<OutsideJob> List => m_Workers;

        internal void Clear() => m_Workers.Clear();

        internal void Write(BinaryWriter w)
        {
            w.Write(m_Workers.Count);
            foreach (OutsideJob j in m_Workers)
            {
                w.Write(j.PersonId);
                w.Write(j.HouseholdId);
                w.Write((byte)j.Skill);
                w.Write(j.MonthlyWageCents);
                w.Write(j.RegionId);
                w.Write(j.LinkId);
                EconomyWorld.WritePoint(w, j.Gate);
                EconomyWorld.WritePoint(w, j.Home);
            }
        }

        internal void Read(BinaryReader r)
        {
            m_Workers.Clear();
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                var j = new OutsideJob
                {
                    PersonId = r.ReadInt64(),
                    HouseholdId = r.ReadInt32(),
                    Skill = (SkillLevel)r.ReadByte(),
                    MonthlyWageCents = r.ReadInt64(),
                    RegionId = r.ReadInt32(),
                    LinkId = r.ReadInt32(),
                    Gate = EconomyWorld.ReadPoint(r),
                    Home = EconomyWorld.ReadPoint(r),
                };
                if ((int)j.Skill < GoodDef.SkillCount) m_Workers.Add(j);
            }

            Version++;
        }
    }

    /// <summary>The economy's side of commuting out (issue #302): hiring after the city's employers, leaving, pay, saves.</summary>
    public sealed partial class EconomyWorld
    {
        /// <summary>Residents working in the regions.</summary>
        public OutsideJobs OutsideJobs { get; } = new OutsideJobs();

        /// <summary>Jobs a region still offers the city's residents at a skill level.</summary>
        public int OutsideJobsOpen(ExternalRegion region, SkillLevel skill) =>
            region == null ? 0 : Math.Max(0, OutsideJobs.Capacity(region.Jobs, skill) - OutsideJobs.CountIn(region.Id, skill));

        /// <summary>
        /// The link a resident leaves by to work in a region: of the region's roads and
        /// railways that carry commuters both ways, the nearest their home in a straight
        /// line (ties to the lower id), or null.
        /// </summary>
        ExternalLink OutCommuterLink(int regionId, MapPoint home) => CommuterLink(regionId, home);

        /// <summary>
        /// Before the day's hiring: residents whose region offers fewer jobs than before
        /// (a neighbour shrinking, or one the player came to govern) lose the last hired;
        /// those whose road or railway went leave by the next one of their region, or
        /// lose the job when there is none.
        /// </summary>
        void CheckOutsideJobs()
        {
            List<OutsideJob> list = OutsideJobs.List;
            if (list.Count == 0) return;
            var kept = new int[m_Regions.Count * GoodDef.SkillCount];
            var keep = new bool[list.Count];

            // Earliest hired keep their jobs up to what each region offers now.
            for (int i = 0; i < list.Count; i++)
            {
                OutsideJob j = list[i];
                if (j.RegionId < 0 || j.RegionId >= m_Regions.Count) continue;
                int slot = j.RegionId * GoodDef.SkillCount + (int)j.Skill;
                if (kept[slot] >= OutsideJobs.Capacity(m_Regions[j.RegionId].Jobs, j.Skill)) continue;
                kept[slot]++;
                keep[i] = true;
            }

            bool changed = false;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                OutsideJob j = list[i];
                if (keep[i])
                {
                    ExternalLink l = LinkById(j.LinkId);
                    if (l != null && l.CarriesCommuters && l.Serves(j.RegionId)) continue;
                    ExternalLink other = OutCommuterLink(j.RegionId, j.Home);
                    if (other != null)
                    {
                        j.LinkId = other.Id;
                        j.Gate = other.View.Position;
                        list[i] = j;
                        EmployOutside(j);
                        changed = true;
                        continue;
                    }
                }

                list.RemoveAt(i);
                if (j.HouseholdId >= 0) Services.Households.SetEmployment(j.PersonId, -1, default, 0);
                changed = true;
            }

            if (changed) OutsideJobs.Version++;
        }

        ExternalLink LinkById(int id)
        {
            foreach (ExternalLink l in m_Links)
            {
                if (l.Id == id) return l;
            }

            return null;
        }

        /// <summary>
        /// After the city's employers have hired: each resident still looking (in
        /// person-id order) takes the best job the regions offer within reach: at
        /// their own level before one below, then the higher wage, the shorter
        /// trip, the lower region id. A region's wage is what it pays (never under
        /// the minimum wage). Deterministic: the seekers, regions and links are in
        /// a fixed order.
        /// </summary>
        /// <summary>
        /// Issue #550: before the residents still looking are matched to the
        /// regions' jobs, the trips from all their homes to each road or railway
        /// they would leave by are asked in one search a link
        /// (<see cref="ICommutesTo"/>), instead of one search a home and region.
        /// Links in their fixed order, homes in person-id order; a link with
        /// only a few homes is left to the one-by-one questions.
        /// </summary>
        void AskOutCommutesByLink(SeekerGrid[] grids, int[] open, int maxSeconds)
        {
            if (!(Services.Travel is ICommutesTo)) return;
            var homes = new Dictionary<ExternalLink, (List<MapPoint> list, HashSet<MapPoint> seen)>();
            for (int i = 0; i < m_Seekers.Count; i++)
            {
                JobSeeker seeker = m_Seekers[i];
                if (seeker.HouseholdId < 0 || grids[(int)seeker.Skill].IsTaken(i)) continue;
                int own = (int)seeker.Skill, below = Math.Max(0, own - 1);
                for (int r = 0; r < m_Regions.Count; r++)
                {
                    if (open[r * GoodDef.SkillCount + own] <= 0 && open[r * GoodDef.SkillCount + below] <= 0) continue;
                    ExternalLink l = OutCommuterLink(r, seeker.Home);
                    if (l == null) continue;
                    if (!homes.TryGetValue(l, out var set)) homes[l] = set = (new List<MapPoint>(), new HashSet<MapPoint>());
                    if (set.seen.Add(seeker.Home)) set.list.Add(seeker.Home);
                }
            }

            foreach (ExternalLink l in m_Links)
            {
                if (!homes.TryGetValue(l, out var set) || set.list.Count < BatchMinHomes) continue;
                m_BatchFroms.Clear();
                m_BatchFroms.AddRange(set.list);
                BatchTo(l.View.Position, maxSeconds);
            }
        }

        void HireOutCommuters(SeekerGrid[] grids)
        {
            if (m_Links.Count == 0 || m_Seekers.Count == 0) return;
            int regions = m_Regions.Count;
            var open = new int[regions * GoodDef.SkillCount];
            int total = 0;
            foreach (ExternalRegion r in m_Regions)
            {
                for (int s = 0; s < GoodDef.SkillCount; s++)
                {
                    int n = OutsideJobsOpen(r, (SkillLevel)s);
                    open[r.Id * GoodDef.SkillCount + s] = n;
                    total += n;
                }
            }

            if (total == 0) return;
            long minimum = Budget.Rules.MinimumWageMonthCents;
            int beyond = Math.Max(0, Tuning.OutCommuteBeyondEdgeSeconds);
            var links = new ExternalLink[regions];
            var seconds = new int[regions];
            bool hired = false;
            AskOutCommutesByLink(grids, open, Math.Max(0, Tuning.MaxOutCommuteSeconds - beyond));
            for (int i = 0; i < m_Seekers.Count && total > 0; i++)
            {
                JobSeeker seeker = m_Seekers[i];
                if (seeker.HouseholdId < 0 || grids[(int)seeker.Skill].IsTaken(i)) continue;

                // Each region with work at their level (or one below) once: its road or railway nearest home and the whole trip.
                int own = (int)seeker.Skill, below = Math.Max(0, own - 1);
                for (int r = 0; r < regions; r++)
                {
                    links[r] = null;
                    if (open[r * GoodDef.SkillCount + own] <= 0 && open[r * GoodDef.SkillCount + below] <= 0) continue;
                    ExternalLink l = OutCommuterLink(r, seeker.Home);
                    if (l == null) continue;
                    int t = CommuteSecondsToday(seeker.Home, l.View.Position); // asked once per home and link (issue #550)
                    if (t < 0 || (long)t + beyond > Tuning.MaxOutCommuteSeconds) continue;
                    links[r] = l;
                    seconds[r] = t + beyond;
                }

                int bestRegion = -1, bestSkill = -1, bestSeconds = 0;
                long bestWage = 0;
                for (int s = own; s >= below && bestRegion < 0; s--)
                {
                    for (int r = 0; r < regions; r++)
                    {
                        if (links[r] == null || open[r * GoodDef.SkillCount + s] <= 0) continue;
                        long wage = Math.Max(minimum, m_Regions[r].WageCents[s]);
                        if (bestRegion >= 0 && (wage < bestWage || wage == bestWage && seconds[r] >= bestSeconds)) continue;
                        bestRegion = r;
                        bestSkill = s;
                        bestWage = wage;
                        bestSeconds = seconds[r];
                    }
                }

                if (bestRegion < 0) continue;
                grids[(int)seeker.Skill].Take(i);
                open[bestRegion * GoodDef.SkillCount + bestSkill]--;
                total--;
                ExternalLink gate = links[bestRegion];
                var job = new OutsideJob
                {
                    PersonId = seeker.PersonId, HouseholdId = seeker.HouseholdId, Skill = (SkillLevel)bestSkill, MonthlyWageCents = bestWage,
                    RegionId = bestRegion, LinkId = gate.Id, Gate = gate.View.Position, Home = seeker.Home,
                };
                OutsideJobs.List.Add(job);
                EmployOutside(job);
                hired = true;
            }

            if (hired) OutsideJobs.Version++;
        }

        /// <summary>
        /// Tells the people model the person works outside: their workplace is the link they
        /// leave by, and their shift there starts the leg beyond the edge before office hours.
        /// </summary>
        void EmployOutside(OutsideJob j)
        {
            Services.Households.SetEmployment(j.PersonId, j.JobId, j.Gate, j.MonthlyWageCents);
            if (Services.Households is IWorkShifts shifts)
            {
                int start = OpeningHours.For(IndustryKind.Office).ShiftStartMinute(j.PersonId, false) - Math.Max(0, Tuning.OutCommuteBeyondEdgeSeconds) / 60;
                shifts.SetShiftStart(j.PersonId, Math.Max(0, Math.Min(24 * 60 - 1, start)));
            }
        }

        /// <summary>A resident who left a job outside (died, retired, moved away); true if the job was one.</summary>
        bool FreeLeftOutsideJob(JobLeaver l)
        {
            if (!OutsideJobs.IsJob(l.FirmId)) return false;
            List<OutsideJob> list = OutsideJobs.List;
            int i = list.FindIndex(j => j.PersonId == l.PersonId);
            if (i >= 0)
            {
                list.RemoveAt(i);
                OutsideJobs.Version++;
            }

            return true;
        }

        /// <summary>Wages from outside reach the households, net of the local income tax like any resident's.</summary>
        void PayOutCommuters(List<TaxRate> incomeTaxes, List<TaxRate> incomeShares)
        {
            foreach (OutsideJob j in OutsideJobs.List)
            {
                CreditWage(new Employee { PersonId = j.PersonId, HouseholdId = j.HouseholdId, Skill = j.Skill, MonthlyWageCents = j.MonthlyWageCents, RegionId = j.RegionId }, incomeTaxes, incomeShares);
            }
        }

        /// <summary>
        /// At the month's end: a region's pay rises reach those working there (cuts only new
        /// hires); and, for each skill level with jobs open in the city, as many residents
        /// working outside (last hired first) leave to look in the city: the next morning the
        /// city's employers hire before the regions do.
        /// </summary>
        void CloseOutsideJobsMonth()
        {
            List<OutsideJob> list = OutsideJobs.List;
            if (list.Count == 0) return;
            long minimum = Budget.Rules.MinimumWageMonthCents;
            for (int i = 0; i < list.Count; i++)
            {
                OutsideJob j = list[i];
                if (j.RegionId < 0 || j.RegionId >= m_Regions.Count) continue;
                long wage = Math.Max(minimum, m_Regions[j.RegionId].WageCents[(int)j.Skill]);
                if (wage <= j.MonthlyWageCents) continue;
                j.MonthlyWageCents = wage;
                list[i] = j;
                EmployOutside(j);
                OutsideJobs.Version++;
            }

            var back = new int[GoodDef.SkillCount];
            for (int s = 0; s < back.Length; s++) back[s] = Math.Max(0, Labour[s].Vacancies);
            for (int i = list.Count - 1; i >= 0; i--)
            {
                OutsideJob j = list[i];
                if (back[(int)j.Skill] <= 0) continue;
                back[(int)j.Skill]--;
                list.RemoveAt(i);
                if (j.HouseholdId >= 0) Services.Households.SetEmployment(j.PersonId, -1, default, 0);
                OutsideJobs.Version++;
            }
        }

        /// <summary>Residents working outside, by skill level, into <see cref="SkillMarket.OutCommuters"/>.</summary>
        void CountOutCommuters()
        {
            for (int s = 0; s < GoodDef.SkillCount; s++) Labour[s].OutCommuters = 0;
            foreach (OutsideJob j in OutsideJobs.List) Labour[(int)j.Skill].OutCommuters++;
        }
    }
}
