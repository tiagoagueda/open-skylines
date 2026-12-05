using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSquare.Core.Networks;
using OpenSquare.Core.Utilities;

namespace OpenSquare.Tests
{
    /// <summary>What a district hangs on alone (issue #738, <see cref="Redundancy"/>). Plain graphs: runs in .NET.</summary>
    public class RedundancyTests
    {
        UtilityGraph m_Graph;
        Dictionary<int, SinglePointKind> m_Kinds;
        List<int> m_Units;
        List<byte> m_District;

        [SetUp]
        public void SetUp()
        {
            m_Graph = new UtilityGraph(UtilityKind.Power);
            m_Kinds = new Dictionary<int, SinglePointKind>();
            m_Units = new List<int>();
            m_District = new List<byte>();
        }

        int Node() => m_Graph.AddNode(0);

        int Main(int a, int b)
        {
            int link = m_Graph.AddLine(a, b, 1_000_000, 100);
            m_Kinds[link] = SinglePointKind.Main;
            return link;
        }

        int Substation(int a, int b)
        {
            int link = m_Graph.AddTransformer(a, b, 1_000_000);
            m_Kinds[link] = SinglePointKind.Substation;
            return link;
        }

        void Homes(int node, int units, byte district = 0)
        {
            // A service connection of its own, as the simulation makes: never warned about.
            int home = Node();
            m_Graph.AddLine(node, home, long.MaxValue / 4, 10);
            m_Graph.AddConsumer(home, 1, tag: m_Units.Count);
            m_Units.Add(units);
            m_District.Add(district);
        }

        List<SinglePoint> Find(System.Func<int, bool> firm = null) => Redundancy.Find(m_Graph, firm ?? (_ => true), m_Units.ToArray(), m_District.ToArray(),
            link => m_Kinds.TryGetValue(link, out SinglePointKind k) ? k : SinglePointKind.None);

        [Test]
        public void ANeighbourhoodOnOneSubstationNamesTheSubstationNotTheLinesAboutIt()
        {
            int grid = Node(), a = Node(), b = Node(), c = Node();
            m_Graph.AddSource(grid, 100, tag: 7);
            Main(grid, a);
            int substation = Substation(a, b);
            Main(b, c);
            Homes(c, 300);
            Homes(c, 300);

            SinglePoint p = Find().Single();
            Assert.That(p.Kind, Is.EqualTo(SinglePointKind.Substation));
            Assert.That(p.Link, Is.EqualTo(substation));
            Assert.That(p.Units, Is.EqualTo(600));
            Assert.That(p.Consumer, Is.EqualTo(0).Or.EqualTo(1));
        }

        [Test]
        public void ASecondWayInMeansNoWarning()
        {
            int grid = Node(), b = Node(), c = Node();
            m_Graph.AddSource(grid, 100, tag: 7);
            Substation(grid, b);
            Substation(grid, c);
            Main(b, c);
            Homes(b, 400);
            Homes(c, 400);

            Assert.That(Find(), Is.Empty);
        }

        [Test]
        public void ASecondFirmSourceCountsAndAPassingOneDoesNot()
        {
            int grid = Node(), town = Node(), plant = Node();
            m_Graph.AddSource(grid, 100, tag: 7);
            Main(grid, town);
            Main(town, plant);
            int second = m_Graph.AddSource(plant, 100, tag: 8);
            Homes(town, 800);

            Assert.That(Find(), Is.Empty, "fed from both ends");
            Assert.That(Find(s => s != second).Single().Units, Is.EqualTo(800), "the sun or the wind is no second way");
        }

        [Test]
        public void ASecondWayTooSmallToCarryTheLoadIsNoSecondWay()
        {
            int grid = Node(), b = Node(), c = Node();
            m_Graph.AddSource(grid, 1_000_000, tag: 7);
            int big = m_Graph.AddLine(grid, b, 1_000, 100);
            m_Kinds[big] = SinglePointKind.Main;
            int thin = m_Graph.AddLine(grid, c, 10, 100);
            m_Kinds[thin] = SinglePointKind.Main;
            m_Graph.AddLine(b, c, 1_000, 100);
            m_Graph.AddConsumer(b, 500, tag: 0);
            m_Units.Add(400);
            m_District.Add(0);
            m_Graph.AddConsumer(c, 500, tag: 1);
            m_Units.Add(400);
            m_District.Add(0);

            SinglePoint p = Find().Single();
            Assert.That(p.Link, Is.EqualTo(big), "the thin line cannot carry what the big one does");
            Assert.That(p.Units, Is.EqualTo(800));
        }

        [Test]
        public void ASecondWayThatCanCarryTheLoadStillCounts()
        {
            int grid = Node(), b = Node(), c = Node();
            m_Graph.AddSource(grid, 1_000_000, tag: 7);
            Main(grid, b);
            Main(grid, c);
            Main(b, c);
            m_Graph.AddConsumer(b, 500, tag: 0);
            m_Units.Add(400);
            m_District.Add(0);
            m_Graph.AddConsumer(c, 500, tag: 1);
            m_Units.Add(400);
            m_District.Add(0);

            Assert.That(Find(), Is.Empty);
        }

        [Test]
        public void ASourceTooSmallIsNoSecondFeed()
        {
            int grid = Node(), town = Node(), plant = Node();
            m_Graph.AddSource(grid, 1_000_000, tag: 7);
            Main(grid, town);
            Main(town, plant);
            m_Graph.AddSource(plant, 1, tag: 8);
            m_Graph.AddConsumer(town, 5_000, tag: 0);
            m_Units.Add(800);
            m_District.Add(0);

            Assert.That(Find().Single().Units, Is.EqualTo(800));
        }

        [Test]
        public void ANamedDistrictIsWarnedWhenHalfOfItHangsOnOneElement()
        {
            int grid = Node(), ring1 = Node(), ring2 = Node(), spur = Node();
            m_Graph.AddSource(grid, 100, tag: 7);
            Main(grid, ring1);
            Main(grid, ring2);
            Main(ring1, ring2);
            int onSpur = Main(ring1, spur);
            Homes(ring1, 100, district: 3);
            Homes(spur, 120, district: 3);
            Homes(spur, 90, district: 4);
            Homes(ring2, 500, district: 4);

            SinglePoint p = Find().Single();
            Assert.That(p.District, Is.EqualTo(3), "district 4 has only 90 of 590 on the spur");
            Assert.That(p.Link, Is.EqualTo(onSpur));
            Assert.That(p.Units, Is.EqualTo(120));
        }

        [Test]
        public void SmallStubsOutsideDistrictsAreNotWorthAWarning()
        {
            int grid = Node(), end = Node();
            m_Graph.AddSource(grid, 100, tag: 7);
            Main(grid, end);
            Homes(end, Redundancy.NeighbourhoodUnits - 1);

            Assert.That(Find(), Is.Empty);
        }

        [Test]
        public void ADistrictOnOnePumpIsFoundWhicheverWayItRuns()
        {
            m_Graph = new UtilityGraph(UtilityKind.Water);
            int well = Node(), inlet = Node(), outlet = Node();
            m_Graph.AddSource(well, 100, tag: 7);
            Main(well, inlet);
            int pump = m_Graph.AddPump(inlet, outlet, 100, 1_000);
            m_Kinds[pump] = SinglePointKind.Pump;
            Homes(outlet, 150, district: 1);

            Assert.That(Find().Single().Kind, Is.EqualTo(SinglePointKind.Pump));
        }

        [Test]
        public void ALongChainDoesNotOverflowTheStack()
        {
            int at = Node();
            m_Graph.AddSource(at, 100, tag: 7);
            for (int i = 0; i < 100_000; i++)
            {
                int next = Node();
                Main(at, next);
                at = next;
            }

            Homes(at, 600);
            Assert.That(Find().Single().Units, Is.EqualTo(600));
        }

        [Test]
        public void SupplyIsWhatComesFromElsewhereAgainstThePumps()
        {
            var g = new UtilityGraph(UtilityKind.Water);
            int source = g.AddNode(0), inlet = g.AddNode(0), outlet = g.AddNode(0), town = g.AddNode(0);
            int pump = g.AddPump(inlet, outlet, 100, 1_000, tag: 20);
            g.AddLine(outlet, town, 100, 10);
            Assert.That(UtilityReach.Supplied(g, inlet, 20), Is.False, "nothing on the inlet");

            g.AddSource(town, 100, tag: 30);
            Assert.That(UtilityReach.Supplied(g, inlet, 20), Is.False, "a source past the outlet does not feed the inlet");

            g.AddLine(source, inlet, 100, 10);
            g.AddSource(source, 100, tag: -1);
            Assert.That(UtilityReach.Supplied(g, inlet, 20), Is.False, "a source with no facility (rooftop panels) is no supply");

            g.AddSource(source, 100, tag: 31);
            Assert.That(UtilityReach.Supplied(g, inlet, 20), Is.True);
            Assert.That(g.Links[pump].A, Is.EqualTo(inlet));
        }

        [Test]
        public void RawWaterIsTreatedWhenItsMainsReachAWorksInlet()
        {
            var g = new UtilityGraph(UtilityKind.Water);
            int intake = g.AddNode(0), inlet = g.AddNode(0), outlet = g.AddNode(0);
            g.AddTreatment(inlet, outlet, 100, 1_000);
            Assert.That(UtilityReach.ReachesTreatment(g, intake), Is.False);
            Assert.That(UtilityReach.ReachesTreatment(g, outlet), Is.False, "the works' outlet is not its inlet");
            g.AddLine(intake, inlet, 100, 10);
            Assert.That(UtilityReach.ReachesTreatment(g, intake), Is.True);
        }
    }
}
