using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Services;
using OpenSkylines.Simulation.People;
using Unity.Entities;

namespace OpenSkylines.Simulation.Services
{
    /// <summary>Singleton holding the world's post (<see cref="PostalLedger"/>, issue #296).</summary>
    public sealed class PostalState : IComponentData
    {
        public PostalLedger Ledger = new PostalLedger();
    }

    /// <summary>
    /// The post (issue #296, docs/design/SERVICES.md "Post"). At the start of
    /// each month, once coverage is assigned (<see cref="ServiceMonthSystem"/>):
    /// mail from every home and firm goes to the post office serving it, the
    /// share the city's sorting centres can sort is worked out, and each
    /// office's stops are cut into delivery rounds (<see cref="PostalRules.Plan"/>).
    /// Every day each round is one call for a post van
    /// (<see cref="ServiceDispatcher"/>, kind <see cref="PostalRules.RoundKind"/>);
    /// a van that does the round delivers the day's mail. Last month's mail
    /// delivered on time is each office's reliability, which scales what its
    /// <c>post</c> points add to quality of life (<see cref="ServiceCityLife"/>).
    /// Saved by <see cref="PostalSaveSection"/>.
    /// </summary>
    [UpdateInGroup(typeof(PeopleSystemGroup))]
    [UpdateAfter(typeof(ServiceMonthSystem))]
    public partial class PostalSystem : SystemBase
    {
        ServiceDispatcher m_Handled;

        protected override void OnCreate() => RequireForUpdate<SimClock>();

        protected override void OnUpdate()
        {
            ServiceDispatcher dispatcher = ServiceDispatchSystem.Of(World);
            if (dispatcher != null && dispatcher != m_Handled)
            {
                dispatcher.Handle(PostalRules.RoundKind, new RoundHandler(EntityManager));
                m_Handled = dispatcher;
            }

            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!clock.StartedNewDay) return;
            CompleteDependency();
            if (clock.StartedNewMonth) PlanMonth(EntityManager, clock, dispatcher);
            ReleaseDay(EntityManager, clock, dispatcher);
        }

        /// <summary>Ends the month gone and plans the new one's rounds. Public so tests can run it.</summary>
        public static void PlanMonth(EntityManager em, SimClock clock, ServiceDispatcher dispatcher)
        {
            PostalLedger ledger = PostalStore.Of(em);
            ServiceRegistry registry = ServiceRegistry.Current;
            ServiceCoverageMap map = ServiceBuildings.Coverage(em);
            List<ServicePoint> points = ServiceBuildings.Points(em);
            var offices = new List<ServicePoint>();
            long sortingCapacity = 0;
            foreach (ServicePoint p in points)
            {
                ServiceType t = registry.Find(p.TypeKey);
                if (t == null || t.CategoryId != PostalRules.Category || !p.Open) continue;
                if (t.Demand == ServiceDemand.Mail) sortingCapacity += EconomyMath.MulDiv(t.Capacity, p.StaffingBp, EconomyMath.BasisPoints);
                else offices.Add(p);
            }

            var stops = new SortedDictionary<long, MailStop>();
            void Add(float x, float z, int items)
            {
                long key = ServiceSite.KeyOf(x, z);
                if (!stops.TryGetValue(key, out MailStop s))
                {
                    s = new MailStop { Key = key, X = x, Z = z, Office = map.ServedBy(x, z, PostalRules.Category) };
                }

                s.Items += items;
                stops[key] = s;
            }

            foreach (ServiceSite site in ServiceMonthSystem.Sites(em))
            {
                Add(site.X, site.Z, PostalRules.HouseholdItems(site.Households));
            }

            EconomyWorld economy = EconomySession.Current;
            if (economy != null)
            {
                foreach (Firm f in economy.Firms) // in id order
                {
                    if (f.State == FirmState.Active) Add(f.Position.X, f.Position.Z, PostalRules.FirmItems(f.Workers));
                }
            }

            long mail = 0, unserved = 0;
            var list = new List<MailStop>(stops.Count);
            foreach (MailStop s in stops.Values)
            {
                mail += s.Items;
                if (s.Office == 0) unserved += s.Items;
                list.Add(s);
            }

            CalendarDate date = clock.Date;
            int next = ledger.NextRoundId;
            List<PostRound> rounds = PostalRules.Plan(list, offices, GameCalendar.DaysInMonth(date.Year, date.Month), ref next);
            ledger.NextRoundId = next;
            List<long> late = ledger.StartMonth(rounds, mail, unserved, PostalRules.SortedShareBp(sortingCapacity, mail - unserved));
            if (dispatcher == null) return;
            foreach (long job in late) dispatcher.Cancel(job, clock.Tick);
        }

        /// <summary>Sends today's rounds out: one van call each.</summary>
        public static void ReleaseDay(EntityManager em, SimClock clock, ServiceDispatcher dispatcher)
        {
            PostalLedger ledger = PostalStore.Of(em);
            List<PostRound> send = ledger.ReleaseDay();
            if (dispatcher == null)
            {
                return; // no vans anywhere: the day's mail is due and not delivered
            }

            ulong ticksPerDay = (ulong)(GameCalendar.MsPerDay / System.Math.Max(1, clock.CalendarMsPerTick));
            foreach (PostRound r in send)
            {
                long job = dispatcher.Call(new ServiceCall
                {
                    Category = PostalRules.Category,
                    Kind = PostalRules.RoundKind,
                    X = r.X,
                    Z = r.Z,
                    ServiceSeconds = r.ServiceSeconds,
                    Target = r.Id,
                    Amount = r.DailyItems,
                    ExpiresAfterTicks = ticksPerDay,
                }, clock.Tick);
                ledger.Released(r.Id, job);
            }
        }

        /// <summary>Hears how the rounds went. Code, not state: registered again whenever the system runs on a new dispatcher.</summary>
        sealed class RoundHandler : ServiceJobHandler
        {
            readonly EntityManager m_Em;

            public RoundHandler(EntityManager em) => m_Em = em;

            public override void Completed(ServiceDispatcher dispatcher, ServiceJob job, ulong tick) => PostalStore.Of(m_Em).Delivered(job.Id);

            public override void Failed(ServiceDispatcher dispatcher, ServiceJob job, ServiceJobEnd why, ulong tick) => PostalStore.Of(m_Em).Failed(job.Id);
        }
    }

    /// <summary>The world's post.</summary>
    public static class PostalStore
    {
        public static PostalLedger Of(EntityManager em) => State(em).Ledger;

        internal static PostalState State(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(PostalState));
            if (!q.IsEmpty) return em.GetComponentData<PostalState>(q.GetSingletonEntity());
            Entity e = em.CreateEntity();
            em.SetName(e, "Post"); // i18n-ignore: entity name for the debugger
            var state = new PostalState();
            em.AddComponentData(e, state);
            return state;
        }

        internal static void Replace(EntityManager em, PostalLedger ledger) => State(em).Ledger = ledger ?? new PostalLedger();
    }

    /// <summary>
    /// The post in saved games (<see cref="PostalLedger.Write"/>): this month's
    /// rounds and the van call each has out, mail due and delivered per office,
    /// last month's reliability, the totals. After the service vehicles (545),
    /// whose job ids it refers to. A save without it has no rounds planned
    /// until the next month, and every office at full reliability.
    /// </summary>
    [SaveSection]
    public sealed class PostalSaveSection : SaveSection
    {
        public override string Id => "services.post";
        public override int Version => PostalLedger.SaveVersion;
        public override int Order => 548;

        public override void Write(SaveWriter w) => PostalStore.Of(w.EntityManager).Write(w.Out);

        public override void Read(SaveReader r) => PostalStore.Replace(r.EntityManager, PostalLedger.Read(r.In, r.Version));

        public override void ReadMissing(SaveReader r) => PostalStore.Replace(r.EntityManager, new PostalLedger());
    }
}
