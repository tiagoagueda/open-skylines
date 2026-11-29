using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Territory;

namespace OpenSkylines.Tests
{
    /// <summary>Annexation and merger (issue #337): the boundary's cells, the neighbour's figures and the proposals (Unity-free, also run in .NET).</summary>
    public class BoundaryChangeTests
    {
        // 6 columns by 4 rows: the governed municipality in columns 0 to 2, neighbour 2 in columns 3 to 5.
        const int Columns = 6, Rows = 4;

        static byte Grid(int i, int j) => i < 3 ? TerritorySet.Governed : (byte)2;

        [Test]
        public void FindsTheNeighboursCellsInTheAreaAndWhetherTheyBorderTheMunicipality()
        {
            var near = BoundaryChanges.CellsOf(Grid, 2, Columns, Rows, -5, -5, 50, 50, (i, j) => i <= 4);
            Assert.That(near.Count, Is.EqualTo(8), "columns 3 and 4, every row; the block is clamped to the grid");
            Assert.That(near, Has.Member(new TerritoryCell(3, 0)));
            Assert.That(near, Has.No.Member(new TerritoryCell(2, 0)), "the municipality's own cells are not the neighbour's");
            Assert.That(BoundaryChanges.Borders(Grid, near, Columns, Rows), Is.True);

            var far = BoundaryChanges.CellsOf(Grid, 2, Columns, Rows, 5, 0, 5, 3);
            Assert.That(far.Count, Is.EqualTo(4));
            Assert.That(BoundaryChanges.Borders(Grid, far, Columns, Rows), Is.False, "an island of land away from the boundary cannot be annexed");

            Assert.That(BoundaryChanges.Count(Grid, 2, Columns, Rows), Is.EqualTo(12));
            Assert.That(BoundaryChanges.Count(Grid, 9, Columns, Rows), Is.EqualTo(0));
            Assert.That(BoundaryChanges.Hectares(8, 16), Is.EqualTo(0.2), "8 cells of 16 m are 2 048 m²");
        }

        [Test]
        public void ANeighbourShrinksWithTheLandItCedes()
        {
            NeighbourSet set = NeighbourSet.Seed(TerritorySet.Default(8000, 8000), 7);
            set.AdvanceMonth(7, 0);
            NeighbourMunicipality n = set.Find(2);
            int population = n.Population, jobs = n.Jobs, revision = set.GovernanceRevision;
            long total = set.TotalPopulation;

            int lost = set.Cede(2, 1, 4);
            Assert.That(lost, Is.EqualTo(population / 4));
            Assert.That(n.Population, Is.EqualTo(population - population / 4));
            Assert.That(n.Jobs, Is.EqualTo(jobs - jobs / 4));
            Assert.That(set.TotalPopulation, Is.EqualTo(total - lost));
            Assert.That(set.GovernanceRevision, Is.GreaterThan(revision), "the systems that read the neighbours resync");
            Assert.That(n.GrowthOverLastYearPermille, Is.GreaterThan(-100), "its past months shrink too, so it is not read as an exodus");

            Assert.That(set.Cede(99, 1, 4), Is.EqualTo(-1));
            Assert.That(set.Cede(2, 0, 4), Is.EqualTo(-1));
            Assert.That(NeighbourSet.ShareOf(1_000, 5, 4), Is.EqualTo(1_000), "ceding all of it or more takes everyone");
            Assert.That(NeighbourSet.ShareOf(1_000, 1, 3), Is.EqualTo(333));
        }

        [Test]
        public void AMergedNeighbourLeavesTheSetAndTheSave()
        {
            NeighbourSet set = NeighbourSet.Seed(TerritorySet.Default(8000, 8000), 7);
            long total = set.TotalPopulation;
            NeighbourMunicipality merged = set.Merge(3);
            Assert.That(merged, Is.Not.Null);
            Assert.That(merged.Number, Is.EqualTo(3));
            Assert.That(set.Find(3), Is.Null);
            Assert.That(set.Count, Is.EqualTo(3));
            Assert.That(set.Summed.Select(s => (int)s.Number), Has.No.Member(3));
            Assert.That(set.TotalPopulation, Is.EqualTo(total - merged.Population));
            Assert.That(set.IsGoverned(3), Is.False, "its land is redrawn as the municipality's own");
            Assert.That(set.Merge(3), Is.Null);

            using var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) set.Write(w);
            stream.Position = 0;
            NeighbourSet loaded = NeighbourSet.Read(new BinaryReader(stream));
            Assert.That(loaded.Count, Is.EqualTo(3));
            Assert.That(loaded.Find(3), Is.Null);
        }

        static PoliticsWorld World(SimpleRules rules)
        {
            var services = new PoliticsServices { Voters = new StubVoters { Count = () => 300, Seed = 3 } };
            long start = GameCalendar.ToMilliseconds(2026, 1, 1);
            var w = new PoliticsWorld(rules, services, 3, start, new PoliticsSetup());
            w.StepDay(start);
            return w;
        }

        [Test]
        public void AnnexationGoesThroughTheRulesetsApprovals()
        {
            var rules = new SimpleRules();
            rules.Approvals[Decisions.Annexation] = new ApprovalRule { By = Approver.State };
            PoliticsWorld w = World(rules);
            var payload = new object();
            ProposalRequest request = PlayerRequests.Annexation(w.PlayerPartyId, "Lisboa", 2, 12.34, 800, new MapPoint(1_500, -200), 300, payload);
            Proposal p = w.Submit(request);
            Assert.That(p.Kind, Is.EqualTo(Decisions.Annexation));
            Assert.That(p.Stage, Is.Not.EqualTo(ProposalStage.Enacted), "the state decides");
            Assert.That(p.HasLocation, Is.True);
            Assert.That(p.Location, Is.EqualTo(new MapPoint(1_500, -200)));
            Assert.That(p.RadiusM, Is.EqualTo(300));
            Assert.That(p.Effect.Kind, Is.EqualTo(Decisions.Annexation));
            Assert.That(p.Effect.Value, Is.EqualTo(2));
            Assert.That(p.Payload, Is.SameAs(payload));
            Assert.That(p.Title.Args[0], Is.EqualTo("Lisboa"));
            Assert.That(p.Title.Args[1].ToString(), Is.EqualTo(OpenSkylines.Core.Setup.DisplayUnits.Area(123_000)), "the area, written in the reader's units");
            Assert.That(Decisions.Challengeable(p.Kind), Is.True);

            rules.Approvals[Decisions.Annexation] = ApprovalRule.MayorAlone;
            Assert.That(World(rules).Submit(request).Stage, Is.EqualTo(ProposalStage.Enacted), "where the ruleset leaves it to the mayor, it is done at once");
        }

        [Test]
        public void AMergerIsDecidedAsTheRulesetSays()
        {
            var rules = new SimpleRules(); // a merger goes to a referendum
            PoliticsWorld w = World(rules);
            Proposal p = w.Submit(PlayerRequests.Merger(w.PlayerPartyId, new LocalText("the neighbouring municipality {0}", 4), 4, 25_000, null));
            Assert.That(p.Kind, Is.EqualTo(Decisions.Merger));
            Assert.That(p.GoesToReferendum, Is.True);
            Assert.That(p.Stage, Is.Not.EqualTo(ProposalStage.Enacted));
            Assert.That(p.Effect.Kind, Is.EqualTo(Decisions.Merger));
            Assert.That(p.Effect.Value, Is.EqualTo(4), "its effect names the neighbour, so it is carried out even without its command");
            Assert.That(p.Title.Args[1], Is.EqualTo(25_000L));
        }
    }
}
