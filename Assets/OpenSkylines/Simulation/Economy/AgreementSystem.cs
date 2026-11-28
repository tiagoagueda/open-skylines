using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Territory;
using Unity.Entities;

namespace OpenSkylines.Simulation.Economy
{
    /// <summary>
    /// Agreements with the neighbours and the region (issue #336), once a
    /// budget month closes: each agreement in force that month pays or is
    /// paid on its budget line (<see cref="Agreements.Line"/>; transit and
    /// construction shares from that month's spending), the agreements whose
    /// term is over end, and neighbours may come to the city with an
    /// agreement of their own (<see cref="AgreementBook.Approach"/>). Each is
    /// posted to the timeline. Nothing runs in the scenario editor or before
    /// the economy has closed a month.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(EconomySystem))]
    public sealed partial class AgreementSystem : SystemBase
    {
        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            if (GameSession.IsScenarioEditor || !MapSession.HasMap) return;
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget == null || budget.History.Count == 0) return;
            BudgetMonth closed = budget.History[budget.History.Count - 1];
            long month = (closed.Year - 1970) * 12L + closed.Month - 1;
            TerrainMap map = MapSession.Current;
            AgreementBook existing = AgreementSession.Of(map);
            if (existing != null && month <= existing.SettledThrough) return;

            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            NeighbourSet neighbours = NeighbourSession.Of(map);
            if (existing == null && (neighbours == null || neighbours.Summed.Count == 0)) return; // nobody to agree with yet
            AgreementBook book = existing ?? AgreementSession.For(map, clock.WorldSeed);

            // A neighbour merged into the city (issue #337) is gone from the set: its agreements end, unpaid for the month.
            if (neighbours != null)
            {
                foreach (Agreement a in book.ForgetPartnersGone(n => neighbours.Find(n) != null))
                {
                    NotificationFeed.Post(clock.CalendarMs, NotificationArea.Politics, Importance.Info,
                        Translations.T("Agreement {0} ends", a.Id),
                        Translations.T("The partner is now part of the municipality: {0}.", Agreements.Describe(a.Terms)), null, "agreements");
                }
            }

            foreach (AgreementPayment p in book.Settle(month, closed.Expenses, partner => ServedPermille(map, partner)))
            {
                if (p.Cents > 0) budget.Receive(p.Line, p.Cents);
                else budget.Pay(p.Line, -p.Cents);
            }

            TakePartnersWaste(book.WasteTonnes(AgreementSide.CityProvides, month));
            // Waste the city sends a partner never fills its own landfills (issue #579).
            OpenSkylines.Simulation.Services.WasteFacilitySystem.Of(World)?.SendAway(book.WasteTonnes(AgreementSide.PartnerProvides, month) * 1_000_000L);

            int people = EconomySession.Current.Services.Households.Population;
            foreach (Agreement a in book.Expire(month + 1))
            {
                NotificationFeed.Post(clock.CalendarMs, NotificationArea.Politics, Importance.Info,
                    Translations.T("Agreement with {0} has run its term", PartnerName(neighbours, a.Terms.Partner)),
                    Translations.T("It ended as agreed: {0}. Relations with the partner are better for it.", Agreements.Describe(a.Terms)), null, "agreements");
            }

            List<AgreementTerms> approaches = book.Approach(month + 1, Agreements.Neighbours(neighbours), people);
            foreach (AgreementTerms t in approaches)
            {
                NotificationFeed.Post(clock.CalendarMs, NotificationArea.Politics, Importance.Notable,
                    Translations.T("{0} proposes an agreement", PartnerName(neighbours, t.Partner)),
                    Translations.T("It offers {0}. The offer stands for {1} months; see 'agreements'.", Agreements.Describe(t), AgreementBook.OfferMonths), null, "agreements");
            }
        }

        /// <summary>
        /// The waste the city agreed to take (issue #579) goes into its own
        /// facilities, as its trucks' loads do: its landfills fill with what
        /// is not recycled, composted or burnt (the partner's lorries bring it
        /// to the first landfill, so no haul is the city's). What finds no room
        /// is exported in bulk, at the city's cost, as its own waste would be.
        /// </summary>
        void TakePartnersWaste(long tonnes)
        {
            OpenSkylines.Core.Services.WasteFacilities facilities = OpenSkylines.Simulation.Services.WasteFacilitySystem.Of(World);
            if (tonnes <= 0 || facilities == null) return;
            float x = 0f, z = 0f;
            foreach (OpenSkylines.Core.Services.WasteFacilitySite site in facilities.Sites)
            {
                if (site.Kind == OpenSkylines.Core.Services.WasteFacilityKind.Landfill)
                {
                    x = site.X;
                    z = site.Z;
                    break;
                }
            }

            facilities.Accept(new OpenSkylines.Core.Services.WasteLoad { Depot = -1, X = x, Z = z, Grams = tonnes * 1_000_000L });
        }

        /// <summary>A line serves a neighbour when one of its stops is within this of its land, metres.</summary>
        public const float ServesWithinMetres = 500f;

        /// <summary>
        /// The share of the city's transit lines that serve <paramref name="partner"/>
        /// (issue #579), thousandths: those with a stop on its land or within
        /// <see cref="ServesWithinMetres"/> of it. A partner the territory draws
        /// no shape for, or a city with no lines, counts every line (1000).
        /// </summary>
        int ServedPermille(TerrainMap map, byte partner)
        {
            Municipality land = map?.Territory?.Find(partner);
            if (land == null || !land.HasShape) return 1000;
            EntityManager em = EntityManager;
            int lines = 0, serving = 0;
            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<Transport.BusLine>(), ComponentType.ReadOnly<Transport.BusLineStop>()))
            using (Unity.Collections.NativeArray<Entity> all = q.ToEntityArray(Unity.Collections.Allocator.Temp))
            {
                foreach (Entity line in all)
                {
                    lines++;
                    DynamicBuffer<Transport.BusLineStop> stops = em.GetBuffer<Transport.BusLineStop>(line, true);
                    for (int k = 0; k < stops.Length; k++)
                    {
                        Entity stop = stops[k].Stop;
                        if (!em.HasComponent<Transport.TransportFacility>(stop)) continue;
                        Unity.Mathematics.float3 p = em.GetComponentData<Transport.TransportFacility>(stop).Position;
                        if (land.Contains(p.x, p.z) || land.DistanceTo(p.x, p.z) <= ServesWithinMetres)
                        {
                            serving++;
                            break;
                        }
                    }
                }
            }

            return lines == 0 ? 1000 : serving * 1000 / lines;
        }

        static string PartnerName(NeighbourSet neighbours, byte number)
        {
            if (number == AgreementBook.Region) return Translations.T("the region");
            string name = neighbours?.Find(number)?.Name;
            return string.IsNullOrEmpty(name) ? Translations.T("neighbouring municipality {0}", number) : name;
        }
    }

    /// <summary>
    /// The agreements with the neighbours and the region (issue #336) as
    /// <see cref="AgreementBook.Write"/> writes them: the seed, the next
    /// number, the last month settled, relations with each partner, the
    /// agreements in force (terms, start, what was paid under a ceiling) and
    /// the talks under way. A save made before agreements existed opens with
    /// none.
    /// </summary>
    [SaveSection]
    public sealed class AgreementSaveSection : SaveSection
    {
        public override string Id => "politics.agreements";
        public override int Version => AgreementBook.SaveVersion;

        /// <summary>After the neighbours (6) and the utility trade (168).</summary>
        public override int Order => 169;

        public override void Write(SaveWriter w)
        {
            AgreementBook book = MapSession.HasMap ? AgreementSession.Of(MapSession.Current) : null;
            w.Out.Write(book != null);
            book?.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            if (r.In.ReadBoolean()) AgreementSession.Set(MapSession.Current, AgreementBook.Read(r.In, r.Version));
            else AgreementSession.Clear();
        }

        public override void ReadMissing(SaveReader r) => AgreementSession.Clear();
    }
}
