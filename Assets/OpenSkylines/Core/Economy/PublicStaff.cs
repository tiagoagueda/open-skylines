using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Economy
{
    /// <summary>
    /// The jobs one public service building offers (issue #299): where it is,
    /// how many posts of each skill it wants filled now (its type's staff at
    /// its service level, split by the type's skill mix), and its hours.
    /// The services simulation hands these to <see cref="EconomyWorld.SetPublicPosts"/>.
    /// </summary>
    public struct PublicPost
    {
        /// <summary>The service building's id (never reused).</summary>
        public int Id;
        public MapPoint Position;

        /// <summary>Posts wanted per <see cref="SkillLevel"/>; <see cref="GoodDef.SkillCount"/> long.</summary>
        public int[] Posts;

        /// <summary>When staff work there; a default value means office hours.</summary>
        public OpeningHours Hours;
    }

    /// <summary>A public service building as an employer: its posts and the people in them.</summary>
    public sealed class PublicEmployer
    {
        public int Id { get; internal set; }
        public MapPoint Position { get; internal set; }

        /// <summary>Posts wanted per skill level.</summary>
        public int[] Posts { get; } = new int[GoodDef.SkillCount];

        public OpeningHours Hours { get; internal set; }

        public List<Employee> Employees { get; } = new List<Employee>();

        /// <summary>The job id people working here carry (<see cref="PublicStaff.JobIdBase"/> plus the building's id).</summary>
        public int JobId => PublicStaff.JobIdBase + Id;

        public int Workers => Employees.Count;

        public int PostsTotal
        {
            get
            {
                int n = 0;
                foreach (int p in Posts) n += p;
                return n;
            }
        }

        public int WorkersAt(SkillLevel skill)
        {
            int n = 0;
            foreach (Employee e in Employees)
            {
                if (e.Skill == skill) n++;
            }

            return n;
        }

        /// <summary>The wages of everyone working here, a month, in cents.</summary>
        public long MonthlyWagesCents
        {
            get
            {
                long sum = 0;
                foreach (Employee e in Employees) sum += e.MonthlyWageCents;
                return sum;
            }
        }

        /// <summary>Minute of the day this person's shift starts here.</summary>
        public int ShiftStartMinute(long personId)
        {
            OpeningHours hours = Hours.IsSet ? Hours : OpeningHours.For(IndustryKind.Office);
            return hours.ShiftStartMinute(personId, false);
        }
    }

    /// <summary>
    /// The staff of the city's public services, hired from the same labour
    /// market as the firms (issue #299, docs/design/SERVICES.md "Staff and
    /// upkeep"): each building's posts, by skill, and who fills them. Kept and
    /// saved by the <see cref="EconomyWorld"/> (economy save version 6), which
    /// hires for it each morning before the firms, pays the wages at the
    /// month's end and lays staff off when posts go.
    /// </summary>
    public sealed class PublicStaff
    {
        /// <summary>Job ids at or above this are posts at public service buildings; firms' ids stay below.</summary>
        public const int JobIdBase = 1 << 29;

        readonly SortedDictionary<int, PublicEmployer> m_Employers = new SortedDictionary<int, PublicEmployer>();

        /// <summary>Whether a job id (<see cref="JobLeaver.FirmId"/>, a person's job) is a post at a public service building.</summary>
        public static bool IsJob(int jobId) => jobId >= JobIdBase;

        /// <summary>The building id of a public job id, or -1.</summary>
        public static int BuildingOf(int jobId) => IsJob(jobId) ? jobId - JobIdBase : -1;

        /// <summary>Changes whenever posts or staff change, so the wages can be booked again. Not saved.</summary>
        public int Version { get; internal set; }

        /// <summary>Every employer, by building id.</summary>
        public IEnumerable<PublicEmployer> Employers => m_Employers.Values;

        public int Count => m_Employers.Count;

        public PublicEmployer Find(int buildingId) => m_Employers.TryGetValue(buildingId, out PublicEmployer e) ? e : null;

        /// <summary>People at work at a building now; 0 for one without posts.</summary>
        public int Workers(int buildingId) => Find(buildingId)?.Workers ?? 0;

        /// <summary>A building's wages a month, in cents.</summary>
        public long MonthlyWagesCents(int buildingId) => Find(buildingId)?.MonthlyWagesCents ?? 0;

        /// <summary>Everyone at work in public services.</summary>
        public int TotalWorkers
        {
            get
            {
                int n = 0;
                foreach (PublicEmployer e in m_Employers.Values) n += e.Workers;
                return n;
            }
        }

        internal PublicEmployer GetOrAdd(int id)
        {
            if (!m_Employers.TryGetValue(id, out PublicEmployer e))
            {
                e = new PublicEmployer { Id = id };
                m_Employers[id] = e;
            }

            return e;
        }

        internal void Remove(int id) => m_Employers.Remove(id);

        internal void Clear() => m_Employers.Clear();

        internal void Write(BinaryWriter w)
        {
            w.Write(m_Employers.Count);
            foreach (PublicEmployer e in m_Employers.Values)
            {
                w.Write(e.Id);
                EconomyWorld.WritePoint(w, e.Position);
                w.Write(GoodDef.SkillCount);
                foreach (int p in e.Posts) w.Write(p);
                w.Write(e.Hours.OpenMinute);
                w.Write(e.Hours.CloseMinute);
                w.Write(e.Hours.Days);
                w.Write(e.Employees.Count);
                foreach (Employee s in e.Employees)
                {
                    w.Write(s.PersonId);
                    w.Write(s.HouseholdId);
                    w.Write((byte)s.Skill);
                    w.Write(s.MonthlyWageCents);
                    w.Write(s.RegionId);
                }
            }
        }

        internal void Read(BinaryReader r)
        {
            m_Employers.Clear();
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                var e = new PublicEmployer { Id = r.ReadInt32(), Position = EconomyWorld.ReadPoint(r) };
                int skills = r.ReadInt32();
                for (int s = 0; s < skills; s++)
                {
                    int posts = r.ReadInt32();
                    if (s < e.Posts.Length) e.Posts[s] = Math.Max(0, posts);
                }

                short open = r.ReadInt16(), close = r.ReadInt16();
                byte days = r.ReadByte();
                e.Hours = new OpeningHours { OpenMinute = open, CloseMinute = close, Days = days };
                int staff = r.ReadInt32();
                for (int k = 0; k < staff; k++)
                {
                    var s = new Employee
                    {
                        PersonId = r.ReadInt64(),
                        HouseholdId = r.ReadInt32(),
                        Skill = (SkillLevel)r.ReadByte(),
                        MonthlyWageCents = r.ReadInt64(),
                        RegionId = r.ReadInt32(),
                    };
                    if ((int)s.Skill < GoodDef.SkillCount) e.Employees.Add(s);
                }

                m_Employers[e.Id] = e;
            }

            Version++;
        }
    }

    /// <summary>The economy's side of public service staff (issue #299): posts, hiring, wages, layoffs.</summary>
    public sealed partial class EconomyWorld
    {
        /// <summary>The staff of the public services: posts by building and who fills them.</summary>
        public PublicStaff PublicStaff { get; } = new PublicStaff();

        readonly HashSet<int> m_PostIds = new HashSet<int>();
        readonly List<int> m_GoneEmployers = new List<int>();

        /// <summary>
        /// Sets every public service building's posts: buildings not in
        /// <paramref name="posts"/> (pulled down, closed) lay their staff off;
        /// a building with fewer posts of a skill than people lays off the
        /// last hired. New posts are filled from the next morning's hiring.
        /// Deterministic: the result does not depend on the list's order.
        /// </summary>
        public void SetPublicPosts(IReadOnlyList<PublicPost> posts)
        {
            m_PostIds.Clear();
            bool changed = false;
            var ordered = new List<PublicPost>(posts ?? Array.Empty<PublicPost>());
            ordered.Sort((a, b) => a.Id.CompareTo(b.Id));
            foreach (PublicPost p in ordered)
            {
                if (p.Id < 0 || !m_PostIds.Add(p.Id)) continue;
                PublicEmployer e = PublicStaff.Find(p.Id);
                if (e == null)
                {
                    e = PublicStaff.GetOrAdd(p.Id);
                    changed = true;
                }

                if (!e.Position.Equals(p.Position) || !e.Hours.Equals(p.Hours)) changed = true;
                e.Position = p.Position;
                e.Hours = p.Hours;
                for (int s = 0; s < GoodDef.SkillCount; s++)
                {
                    int want = p.Posts != null && s < p.Posts.Length ? Math.Max(0, p.Posts[s]) : 0;
                    if (e.Posts[s] != want) changed = true;
                    e.Posts[s] = want;
                }

                changed |= TrimPublicStaff(e);
            }

            m_GoneEmployers.Clear();
            foreach (PublicEmployer e in PublicStaff.Employers)
            {
                if (!m_PostIds.Contains(e.Id)) m_GoneEmployers.Add(e.Id);
            }

            foreach (int id in m_GoneEmployers)
            {
                PublicEmployer e = PublicStaff.Find(id);
                Array.Clear(e.Posts, 0, e.Posts.Length);
                TrimPublicStaff(e);
                PublicStaff.Remove(id);
                changed = true;
            }

            if (changed)
            {
                PublicStaff.Version++;
                CountEmployed();
            }
        }

        /// <summary>Lays off, last hired first, the staff of each skill beyond the posts; true if anyone went.</summary>
        bool TrimPublicStaff(PublicEmployer e)
        {
            bool any = false;
            for (int i = e.Employees.Count - 1; i >= 0; i--)
            {
                Employee s = e.Employees[i];
                if (e.WorkersAt(s.Skill) <= e.Posts[(int)s.Skill]) continue;
                e.Employees.RemoveAt(i);
                ReleaseWorker(s);
                any = true;
            }

            return any;
        }

        /// <summary>A worker let go: a resident looks for work again, an in-commuter goes back to the region's pool.</summary>
        void ReleaseWorker(Employee e)
        {
            if (e.HouseholdId >= 0) Services.Households.SetEmployment(e.PersonId, -1, default, 0);
            else if (e.RegionId >= 0 && e.RegionId < m_Regions.Count) m_Regions[e.RegionId].CommutersAvailable[(int)e.Skill]++;
        }

        /// <summary>A resident who left a public post (died, retired, moved away); true if the job was one.</summary>
        bool FreeLeftPublicJob(JobLeaver l)
        {
            if (!PublicStaff.IsJob(l.FirmId)) return false;
            PublicEmployer e = PublicStaff.Find(PublicStaff.BuildingOf(l.FirmId));
            if (e == null) return true;
            int i = e.Employees.FindIndex(s => s.PersonId == l.PersonId);
            if (i >= 0)
            {
                e.Employees.RemoveAt(i);
                PublicStaff.Version++;
            }

            return true;
        }

        /// <summary>Fills the public posts, buildings in id order, before the firms hire; adds the posts left open to <paramref name="vacancies"/>.</summary>
        void HirePublicStaff(SeekerGrid[] grids, long maxM, int[] vacancies)
        {
            foreach (PublicEmployer e in PublicStaff.Employers)
            {
                for (int s = 0; s < GoodDef.SkillCount; s++)
                {
                    var skill = (SkillLevel)s;
                    int open = e.Posts[s] - e.WorkersAt(skill);
                    for (; open > 0; open--)
                    {
                        if (!HireAt(e.Position, e.Employees, skill, grids, maxM, null, e)) break;
                        PublicStaff.Version++;
                    }

                    vacancies[s] += Math.Max(0, open);
                }
            }
        }

        /// <summary>Tells the people model the person works at a public service building, and when their shift starts.</summary>
        void EmployPublic(long personId, PublicEmployer e, long monthlyWageCents)
        {
            Services.Households.SetEmployment(personId, e.JobId, e.Position, monthlyWageCents);
            if (Services.Households is IWorkShifts shifts) shifts.SetShiftStart(personId, e.ShiftStartMinute(personId));
        }

        /// <summary>Public staff count with the employed and the in-commuters of their skill.</summary>
        void CountPublicEmployed()
        {
            foreach (PublicEmployer e in PublicStaff.Employers)
            {
                foreach (Employee s in e.Employees)
                {
                    if (s.HouseholdId >= 0) Labour[(int)s.Skill].Employed++;
                    else Labour[(int)s.Skill].InCommuters++;
                }
            }
        }

        /// <summary>In-commuters to public posts use the links too.</summary>
        void CountPublicLinkCommuters()
        {
            foreach (PublicEmployer e in PublicStaff.Employers)
            {
                foreach (Employee s in e.Employees)
                {
                    if (s.HouseholdId >= 0 || s.RegionId < 0) continue;
                    ExternalLink l = CommuterLink(s.RegionId, e.Position);
                    if (l != null) l.Commuters++;
                }
            }
        }

        /// <summary>
        /// The month's wages of public staff: residents are paid net of the
        /// local income tax, like firms' workers. The budget pays for them
        /// through the services' monthly cost (<c>services.&lt;category&gt;</c>,
        /// booked from <see cref="PublicStaff"/> by the services simulation),
        /// not here, so the services department's share and cuts apply.
        /// </summary>
        void PayPublicStaff(List<TaxRate> incomeTaxes, List<TaxRate> incomeShares)
        {
            foreach (PublicEmployer e in PublicStaff.Employers)
            {
                foreach (Employee s in e.Employees) CreditWage(s, incomeTaxes, incomeShares);
            }
        }

        /// <summary>Pay rises reach public staff too; cuts only reach new hires.</summary>
        void RaisePublicWages()
        {
            foreach (PublicEmployer e in PublicStaff.Employers)
            {
                for (int i = 0; i < e.Employees.Count; i++)
                {
                    Employee s = e.Employees[i];
                    long market = Labour[(int)s.Skill].WageCents;
                    if (market <= s.MonthlyWageCents) continue;
                    s.MonthlyWageCents = market;
                    e.Employees[i] = s;
                    PublicStaff.Version++;
                    if (s.HouseholdId >= 0) EmployPublic(s.PersonId, e, market);
                }
            }
        }
    }
}
