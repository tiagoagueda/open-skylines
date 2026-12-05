using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OpenSquare.Core.Networks;
using OpenSquare.Core.Transport;
using OpenSquare.Core.Utilities;

namespace OpenSquare.Tests
{
    /// <summary>
    /// What each type needs to work (issues #609 and #620): the lists, the
    /// tool each missing part picks, and docs/NEEDS.md, which is written from
    /// the same data. Run with OS_WRITE_DOCS=1 to write the page again.
    /// </summary>
    public class NeedsTests
    {
        static readonly IReadOnlyList<LineType> Lines = UtilityCatalog.BuiltInLines;
        static readonly IReadOnlyList<FacilityType> Facilities = UtilityCatalog.BuiltInFacilities;

        static FacilityType Facility(string id) => Facilities.Single(f => f.Id == id);

        static string ToolFor(string id, FacilityNeed kind)
        {
            FacilityType type = Facility(id);
            return UtilityNeeds.Tool(type, type.Needs.Single(n => n.Kind == kind), Lines, Facilities);
        }

        [Test]
        public void EveryBaseFacilityButTheStandInsSaysWhatItNeeds()
        {
            Assert.That(Facilities.Where(f => f.Role != FacilityRole.Consumer && f.Needs.Length == 0).Select(f => f.Id), Is.Empty);
            Assert.That(UtilityNeeds.BuiltIn.Keys.Where(id => Facilities.All(f => f.Id != id)), Is.Empty, "no needs of types that are not there");
        }

        [Test]
        public void EveryMissingPartButAnLngJettyHasAToolThatExists()
        {
            foreach (FacilityType type in Facilities)
            {
                foreach (UtilityNeed need in type.Needs)
                {
                    string tool = UtilityNeeds.Tool(type, need, Lines, Facilities);
                    if (need.Kind == FacilityNeed.LngJetty) Assert.That(tool, Is.EqualTo(Regasification.JettyAssetId));
                    else Assert.That(tool == UtilityNeeds.DamToolId || Lines.Any(l => l.Id == tool) || Facilities.Any(f => f.Id == tool), Is.True, $"{type.Id}: {need} gives '{tool}'");
                    Assert.That(UtilityNeeds.Text(type, need), Is.Not.Empty);
                }
            }
        }

        [Test]
        public void TheToolFitsTheType()
        {
            Assert.That(ToolFor("power.wind_turbine", FacilityNeed.Line), Is.EqualTo(WindFarms.ArrayCableId));
            Assert.That(ToolFor("power.wind_turbine", FacilityNeed.WindSubstation), Is.EqualTo("power.wind_substation"));
            Assert.That(ToolFor("power.wind_substation_mv", FacilityNeed.Supply), Is.EqualTo("power.grid_mv"), "as the content names it");
            Assert.That(Lines.Single(l => l.Id == ToolFor("power.transformer", FacilityNeed.SecondLine)).Rating, Is.EqualTo(4));
            Assert.That(ToolFor("power.substation_220", FacilityNeed.Supply), Is.EqualTo("power.grid_220"));
            Assert.That(ToolFor("power.gas_ccgt", FacilityNeed.GasPipeline), Is.EqualTo("gas.steel_300"));
            Assert.That(ToolFor("gas.regulator", FacilityNeed.Line), Is.EqualTo("gas.steel_300"));
            Assert.That(ToolFor("gas.regulator", FacilityNeed.SecondLine), Is.EqualTo("gas.pipe_63"));
            Assert.That(ToolFor("sewage.lift", FacilityNeed.SecondLine), Is.EqualTo("sewage.rising_150"));
            Assert.That(ToolFor("water.river_intake", FacilityNeed.Line), Is.EqualTo("water.pipe_600"), "a main big enough for 300 L/s");
            Assert.That(ToolFor("water.river_intake", FacilityNeed.Treatment), Is.EqualTo("water.treatment_works"));
            Assert.That(ToolFor("water.pump", FacilityNeed.Electricity), Is.EqualTo("power.mv_cable"));
        }

        [Test]
        public void PackagesDeclareNeedsAndARetunedTypeKeepsThem()
        {
            var set = new UtilityTypeSet();
            Dictionary<string, object> Facility(string id) => new Dictionary<string, object>
            {
                ["id"] = id, ["name"] = "Mod pump", ["kind"] = "water", ["layer"] = "water_distribution", ["role"] = "pump", ["size"] = 10.0,
            };
            void Read(Dictionary<string, object> root) => UtilityContentReader.Read(set, root, "mod: needs.lua");

            Read(new Dictionary<string, object>
            {
                ["facilities"] = new List<object> { Facility("mod.pump") },
                ["needs"] = new Dictionary<string, object> { ["mod.pump"] = new List<object> { "line", "supply:mod.pump" } },
            });
            Assert.That(set.Facilities.Single().Needs, Is.EqualTo(new[] { new UtilityNeed(FacilityNeed.Line), new UtilityNeed(FacilityNeed.Supply, "mod.pump") }));

            Read(new Dictionary<string, object> { ["facilities"] = new List<object> { Facility("mod.pump") } });
            Assert.That(set.Facilities.Single().Needs.Length, Is.EqualTo(2), "retuned, it keeps its needs");

            Read(new Dictionary<string, object> { ["needs"] = new Dictionary<string, object> { ["mod.pump"] = new Dictionary<string, object>() } });
            Assert.That(set.Facilities.Single().Needs, Is.Empty, "an empty list takes them away");

            Assert.Throws<UtilityContentReader.ContentException>(() =>
                Read(new Dictionary<string, object> { ["needs"] = new Dictionary<string, object> { ["mod.pump"] = new List<object> { "luck" } } }));
            Assert.Throws<UtilityContentReader.ContentException>(() =>
                Read(new Dictionary<string, object> { ["needs"] = new Dictionary<string, object> { ["mod.nothing"] = new List<object> { "line" } } }));
        }

        [Test]
        public void TransportNeedsAreTheTypesAndAreChecked()
        {
            TransportContent content = TransportContent.LoadBase(new List<string>());
            Assert.That(content.Facilities.Find("bus.depot").Needs, Is.EqualTo(new[] { "stops", "line" }));
            Assert.That(content.Facilities.All.Where(t => (t.IsDepot || t.IsStop) && (t.Needs == null || t.Needs.Length == 0)).Select(t => t.Id), Is.Empty);
            Assert.That(content.Facilities.All.Where(t => (t.PowerKw > 0 || t.ChargerKw > 0) && !t.Needs.Contains(TransportNeeds.Power)).Select(t => t.Id), Is.Empty);

            var errors = new List<string>();
            content.AddFile("test.toml", "catalog = \"facilities\"\n[\"mod.stop\"]\nname = \"S\"\nkind = \"bus-stop\"\nasset_id = \"a/b\"\n" +
                                         "cost_key = \"bus_stop\"\nwidth = 1.0\ndepth = 1.0\nneeds = [\"luck\"]\n", errors);
            Assert.That(errors.Single(), Does.Contain("'luck' is not a need"));
        }

        [Test]
        public void ACombinedDepotsTramYardCountsForTramStops()
        {
            TransportContent content = TransportContent.LoadBase(new List<string>());
            TransportFacilityType combined = content.Facilities.Find("metro.tram.depot");
            TransportFacilityType metro = content.Facilities.Find("metro.depot");
            TransportFacilityType stop = content.Facilities.Find("bus.stop");
            TransportFacilityType station = content.Facilities.Find("rail.station");
            Assert.That(TransportNeeds.HasTramYard(combined), Is.True);
            Assert.That(TransportNeeds.HasTramYard(metro), Is.False);

            // Its trams run between tram stops; the metro's yard still needs two stations.
            Assert.That(TransportNeeds.StopsMet(combined, 0, 2), Is.True);
            Assert.That(TransportNeeds.StopsMet(combined, 2, 0), Is.True);
            Assert.That(TransportNeeds.StopsMet(combined, 1, 1), Is.False);
            Assert.That(TransportNeeds.StopsMet(metro, 0, 2), Is.False);
            Assert.That(TransportNeeds.StopsMet(stop, 0, 2), Is.True);

            // A tram stop's depot may be the combined one; a plain metro depot runs no trams.
            Assert.That(TransportNeeds.IsDepotFor(stop, combined), Is.True);
            Assert.That(TransportNeeds.IsDepotFor(stop, metro), Is.False);
            Assert.That(TransportNeeds.IsDepotFor(station, combined), Is.True);
            Assert.That(TransportNeeds.IsDepotFor(station, content.Facilities.Find("bus.depot")), Is.False);
        }

        [Test]
        public void TheNeedsPageIsTheOneTheDataWrites()
        {
            string dir = Directory.GetCurrentDirectory();
            while (dir != null && !Directory.Exists(Path.Combine(dir, "docs"))) dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null, "docs/ not found");
            string path = Path.Combine(dir, "docs", "NEEDS.md");
            string page = Page();
            if (Environment.GetEnvironmentVariable("OS_WRITE_DOCS") == "1") File.WriteAllText(path, page);
            Assert.That(File.ReadAllText(path).Replace("\r\n", "\n"), Is.EqualTo(page),
                "docs/NEEDS.md differs from the data: run this test with OS_WRITE_DOCS=1");
        }

        /// <summary>docs/NEEDS.md, from the types' needs and the checklist's own words.</summary>
        static string Page()
        {
            var b = new StringBuilder();
            void L(string line = "") => b.Append(line).Append('\n');
            L("# What each system needs");
            L();
            L("Generated from the same data as the in-game checklist: do not edit by hand.");
            L("`NeedsTests` fails when this page and the data differ; run it with");
            L("`OS_WRITE_DOCS=1` to write the page again.");
            L();
            L("A type's needs are package data: the `needs` table of a utilities file");
            L("(`core.utilities/utilities/needs.lua`, [MODDING.md](MODDING.md)) and the");
            L("`needs` list of a transport type (`core.transport/transport/facilities.toml`).");
            L("The tool lists them before placing; the selected card ticks each one from the");
            L("networks and, for a missing one, offers the tool that builds it (an LNG jetty");
            L("is picked in the props tool). What is only checked when placing (water by an intake, a");
            L("road by a stop) is not listed.");
            foreach ((UtilityKind kind, string heading) in new[]
                     {
                         (UtilityKind.Power, "Electricity"), (UtilityKind.Water, "Water"), (UtilityKind.Sewage, "Sewage"), (UtilityKind.Storm, "Storm drains"),
                         (UtilityKind.Gas, "Gas"), (UtilityKind.Heating, "District heating"), (UtilityKind.Fibre, "Fibre"), (UtilityKind.Copper, "Telephone"),
                         (UtilityKind.Coax, "Cable television"), (UtilityKind.Radio, "Radio and mobile phones"),
                     })
            {
                L();
                L("## " + heading);
                L();
                L("| Type | To work, it needs |");
                L("| --- | --- |");
                foreach (FacilityType f in Facilities.Where(f => f.Kind == kind && f.Needs.Length > 0))
                {
                    L($"| {f.EnglishName} (`{f.Id}`) | {string.Join("; ", f.Needs.Select(n => UtilityNeeds.Text(f, n)))} |");
                }
            }

            L();
            L("## Public transport");
            L();
            L("Car parks and freight yards list nothing. Ferries, monorails, cable cars,");
            L("funiculars, lifts and air services are built whole by their own tools, with no");
            L("checklist ([TRANSIT.md](TRANSIT.md)).");
            L();
            L("| Type | To work, it needs |");
            L("| --- | --- |");
            foreach (TransportFacilityType t in TransportContent.LoadBase(new List<string>()).Facilities.All.Where(t => t.Needs != null && t.Needs.Length > 0))
            {
                L($"| {t.Name} (`{t.Id}`) | {string.Join("; ", t.Needs.Select(n => TransportNeeds.Text(t, n)))} |");
            }

            L();
            L("## Lines");
            L();
            L("A line needs a depot that runs its kind and two stops to call at");
            L("(`LineNeeds`); the line tool lists them for the kind chosen. A line whose depot");
            L("or stops its kind cannot use does not run.");
            L();
            L("| Kind | To work, it needs |");
            L("| --- | --- |");
            foreach (OpenSquare.Core.Transit.TransitMode mode in OpenSquare.Core.Transit.LineKinds.All)
            {
                L($"| {OpenSquare.Core.Transit.LineKinds.Name(mode)} | {string.Join("; ", OpenSquare.Core.Transit.LineNeeds.Of(mode).Select(n => OpenSquare.Core.Transit.LineNeeds.Text(mode, n)))} |");
            }

            return b.ToString();
        }

        [Test]
        public void ACombinedDepotWithATramYardIsContentWithTwoBusStops()
        {
            TransportFacilityType combined = TransportContent.LoadBase(new List<string>()).Facilities.Find("metro.tram.depot");
            TransportFacilityType metro = TransportContent.LoadBase(new List<string>()).Facilities.Find("metro.depot");
            Assert.That(TransportNeeds.HasTramYard(combined), Is.True);
            Assert.That(TransportNeeds.StopsMet(combined, 0, 2), Is.True, "its tram lines call at bus stops");
            Assert.That(TransportNeeds.StopsMet(combined, 2, 0), Is.True, "its metro lines at stations");
            Assert.That(TransportNeeds.StopsMet(combined, 1, 1), Is.False);
            Assert.That(TransportNeeds.StopsMet(metro, 0, 2), Is.False, "a metro depot has no trams");
            Assert.That(TransportNeeds.StopsMet(metro, 2, 0), Is.True);
            TransportFacilityType bus = TransportContent.LoadBase(new List<string>()).Facilities.Find("bus.depot");
            Assert.That(TransportNeeds.StopsMet(bus, 5, 1), Is.False);
            Assert.That(TransportNeeds.StopsMet(bus, 0, 2), Is.True);
            Assert.That(TransportNeeds.Text(combined, TransportNeeds.Stops), Does.Contain("tram stops"));
        }
    }
}
