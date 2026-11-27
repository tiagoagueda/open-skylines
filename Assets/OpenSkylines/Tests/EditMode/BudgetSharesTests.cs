using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Tests
{
    /// <summary>Issue #313: the budget shared out between departments, each spending within its share.</summary>
    public class BudgetSharesTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1);
        const long Month = 31 * EconomyMath.MsPerDay;

        /// <summary>A budget with no transfers, so the operating budget is what the test puts in; costs in every department.</summary>
        static MunicipalBudget Budget(List<string> notes = null)
        {
            var rules = new FixedFiscalRules();
            rules.TransferList.Clear();
            var b = new MunicipalBudget(rules, Start);
            if (notes != null) b.Notify = (_, title, _, args) => notes.Add(string.Format(title, args));
            b.SetRecurring("roads", "Roads and streets", 10_000_00);
            b.SetRecurring("transport.facilities", "Car parks, bus depots and stops", 6_000_00);
            b.SetRecurring("transit.fleet", "Buses: leasing and insurance", 4_000_00);
            b.SetRecurring("utilities.running", "Utility works", 20_000_00);
            b.SetRecurring("waste", "Waste collection", 3_000_00);
            return b;
        }

        static long Close(MunicipalBudget b, ref long now, long revenue)
        {
            b.Receive("tax:income", revenue);
            b.CloseMonth(now += Month, 0, _ => true);
            return now;
        }

        static long Spent(BudgetMonth m, string line) => m.Expenses.TryGetValue(line, out long v) ? v : 0;

        [Test]
        public void EachCostBelongsToADepartment()
        {
            Assert.AreEqual(0, Departments.ForCost("roads"));
            Assert.AreEqual(0, Departments.ForCost("roads.tunnels"));
            Assert.AreEqual(1, Departments.ForCost("transport.facilities"));
            Assert.AreEqual(1, Departments.ForCost("transit.fleet"));
            Assert.AreEqual(2, Departments.ForCost("utilities.bought"));
            Assert.AreEqual(3, Departments.ForCost("waste"));
            Assert.AreEqual(3, Departments.ForCost("roadside"), "only the id or the id and a dot");
            Assert.AreEqual(Departments.Count, Departments.All.Select(d => d.Id).Distinct().Count());
        }

        [Test]
        public void WithoutSharesEveryDepartmentPaysWhatItNeeds()
        {
            MunicipalBudget b = Budget();
            long now = Start;
            Close(b, ref now, 1_000_00);
            BudgetMonth m = b.History.Last();
            Assert.AreEqual(10_000_00, Spent(m, "upkeep:roads"));
            Assert.AreEqual(6_000_00, Spent(m, "upkeep:transport.facilities"));
            Assert.AreEqual(4_000_00, Spent(m, "upkeep:transit.fleet"));
            Assert.AreEqual(20_000_00, Spent(m, "upkeep:utilities.running"));
            Assert.AreEqual(3_000_00, Spent(m, "upkeep:waste"));
            Assert.IsFalse(b.HasShares);
            Assert.IsTrue(b.Spending.All(s => s.AllocationCents == -1 && !s.Over && s.ServiceLevelBp == 10_000));
        }

        [Test]
        public void DepartmentsSpendWithinTheirShareByTheirRule()
        {
            var notes = new List<string>();
            MunicipalBudget b = Budget(notes);
            long now = Start;
            Close(b, ref now, 100_000_00);
            Assert.AreEqual(100_000_00, b.OperatingBudgetCents, "last year's revenue a month");

            // Roads 5 000, transport 5 000, utilities 10 000, services 10 000 a month.
            Assert.IsNull(b.SetBudgetShares(new[] { 500, 500, 1000, 1000 }));
            Assert.AreEqual(5_000_00, b.AllocationCents(Departments.Roads));
            Close(b, ref now, 100_000_00);
            BudgetMonth m = b.History.Last();

            // Roads put maintenance off.
            Assert.AreEqual(5_000_00, Spent(m, "upkeep:roads"));
            DepartmentSpending roads = b.Spending[0];
            Assert.AreEqual(5_000_00, roads.BacklogCents);
            Assert.IsTrue(roads.Over);

            // Transport cuts its service: pays in id order up to its share.
            Assert.AreEqual(4_000_00, Spent(m, "upkeep:transit.fleet"));
            Assert.AreEqual(1_000_00, Spent(m, "upkeep:transport.facilities"));
            Assert.AreEqual(5_000, b.ServiceLevelBp(Departments.Transport));
            Assert.AreEqual(0, b.Spending[1].BacklogCents, "a cut service is not made up later");

            // Utilities overspend, with a warning; services stay within theirs.
            Assert.AreEqual(20_000_00, Spent(m, "upkeep:utilities.running"));
            Assert.IsTrue(b.Spending[2].Over);
            Assert.AreEqual(20_000_00, b.Spending[2].SpentCents);
            Assert.AreEqual(3_000_00, Spent(m, "upkeep:waste"));
            Assert.IsFalse(b.Spending[3].Over);
            Assert.AreEqual(3, notes.Count, "one warning per department going over");

            // A bigger roads share catches up on the backlog; no new warnings for those still over.
            Assert.IsNull(b.SetBudgetShares(new[] { 2000, 500, 1000, 1000 }));
            Close(b, ref now, 100_000_00);
            m = b.History.Last();
            Assert.AreEqual(10_000_00, Spent(m, "upkeep:roads"));
            Assert.AreEqual(5_000_00, Spent(m, "backlog:roads"));
            Assert.AreEqual(0, b.Spending[0].BacklogCents);
            Assert.IsFalse(b.Spending[0].Over);
            Assert.AreEqual(3, notes.Count);

            // Stopping the shares: everything is paid again.
            Assert.IsNull(b.SetBudgetShares(null));
            Close(b, ref now, 100_000_00);
            Assert.AreEqual(6_000_00, Spent(b.History.Last(), "upkeep:transport.facilities"));
            Assert.AreEqual(10_000, b.ServiceLevelBp(Departments.Transport));
        }

        [Test]
        public void SharesMustBeOnePerDepartmentAndAtMostTheWhole()
        {
            MunicipalBudget b = Budget();
            Assert.IsNotNull(b.SetBudgetShares(new[] { 5000, 5000 }));
            Assert.IsNotNull(b.SetBudgetShares(new[] { 5000, 5000, 1, 0 }));
            Assert.IsNotNull(b.SetBudgetShares(new[] { -1, 0, 0, 0 }));
            Assert.IsFalse(b.HasShares);
            Assert.IsNull(b.SetBudgetShares(new[] { 2500, 2500, 2500, 2000 }), "a part can stay unshared");
            Assert.AreEqual(2000, b.ShareBp(Departments.Services));
        }

        [Test]
        public void SuggestedSharesCoverWhatEachNeeds()
        {
            MunicipalBudget b = Budget();
            CollectionAssert.AreEqual(new[] { 2500, 2500, 2500, 2500 }, b.SuggestedShares(), "no revenue yet: equal shares");
            long now = Start;
            Close(b, ref now, 100_000_00);
            int[] shares = b.SuggestedShares();
            CollectionAssert.AreEqual(new[] { 1000, 1000, 2000, 300 }, shares);
            Assert.IsNull(Departments.Check(shares));

            for (int i = 0; i < 3; i++) Close(b, ref now, 0); // costs now above revenue: scaled down to the whole
            CollectionAssert.AreEqual(new[] { 2300, 2300, 4600, 600 }, b.SuggestedShares());
            Assert.LessOrEqual(b.SuggestedShares().Sum(), 10_000);
        }

        [Test]
        public void SharesTravelInAProposalEffect()
        {
            int[] shares = { 1500, 2500, 4000, 2000 };
            string text = Departments.Format(shares);
            Assert.AreEqual("roads=1500,transport=2500,utilities=4000,services=2000", text);
            CollectionAssert.AreEqual(shares, Departments.Parse(text));
            Assert.IsNull(Departments.Parse("roads=x"));
            Assert.IsNull(Departments.Parse("parks=100"));

            ProposalRequest r = PlayerRequests.BudgetShares(1, new[] { 2500, 2500, 2500, 2500 }, shares, "payload");
            Assert.AreEqual(Decisions.Budget, r.Kind);
            Assert.AreEqual(Decisions.Budget, r.Effect.Kind);
            CollectionAssert.AreEqual(shares, Departments.Parse(r.Effect.Target));
            Assert.AreEqual(10_000, r.Effect.Value);
            Assert.AreEqual(4, r.TitleArgs.Length);
            Assert.AreEqual("payload", r.Payload);
        }

        [Test]
        public void SharesAndBacklogAreSaved()
        {
            var catalog = new GoodsCatalog();
            catalog.Add(new GoodDef { Id = "advice", Sector = GoodSector.Service, Cargo = CargoClass.None, Unit = "h", WorldPriceCents = 60_00 });
            var office = new IndustryDef { Id = "office", Kind = IndustryKind.Office, LandUse = "commercial", SkillMixMilli = new[] { 0, 0, 1000, 0 }, StartWorkers = 2 };
            office.Outputs.Add(new GoodRate(0, 3500));
            catalog.Add(office);
            var world = new EconomyWorld(catalog, new FixedFiscalRules(), new EconomyServices(), 7, Start);
            world.Budget.SetRecurring("roads", "Roads and streets", 1_000_000_00);
            long now = Start;
            world.Budget.CloseMonth(now += Month, 0, _ => true);
            Assert.IsNull(world.Budget.SetBudgetShares(new[] { 100, 2000, 3000, 1000 }));
            world.Budget.CloseMonth(now += Month, 0, _ => true);
            Assert.Greater(world.Budget.Spending[0].BacklogCents, 0);

            byte[] Save(EconomyWorld w)
            {
                using var stream = new MemoryStream();
                using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) w.Write(writer);
                return stream.ToArray();
            }

            byte[] saved = Save(world);
            var loaded = new EconomyWorld(catalog, new FixedFiscalRules(), new EconomyServices(), 7, 0);
            using (var r = new BinaryReader(new MemoryStream(saved))) loaded.Read(r);
            CollectionAssert.AreEqual(world.Budget.Shares, loaded.Budget.Shares);
            Assert.AreEqual(world.Budget.Spending[0].BacklogCents, loaded.Budget.Spending[0].BacklogCents);
            Assert.AreEqual(world.Budget.Spending[0].Over, loaded.Budget.Spending[0].Over);
            Assert.AreEqual(saved, Save(loaded), "the same bytes again");

            // A game from before the shares has none, and nothing behind.
            loaded.Budget.ResetDepartments();
            Assert.IsFalse(loaded.Budget.HasShares);
            Assert.AreEqual(0, loaded.Budget.Spending[0].BacklogCents);
        }
    }
}
