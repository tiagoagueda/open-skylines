using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.People;

namespace OpenSkylines.Tests.EditMode
{
    public class CensusTests
    {
        const string Table = @"# A commune, by hand
area, Somewhere
country, fr
source, INSEE, recensement 2021
licence, Licence Ouverte 2.0
year, 2021
population, 12000
households, 5500
household_size, 1, 38
household_size, 2, 32
household_size, 3, 14
household_size, 4, 11
household_size, 5, 5
age, 0, 14, 16
age, 15, 29, 17
age, 30, 59, 38
age, 60, , 29
occupied_share, 0.82
colour, blue   # unknown keys are skipped
household_size, 9, 1
";

        [Test]
        public void ParsesATable()
        {
            var errors = new List<string>();
            CensusProfile p = CensusProfile.Parse(new StringReader(Table), errors);
            Assert.That(p.Area, Is.EqualTo("Somewhere"));
            Assert.That(p.Country, Is.EqualTo("FR"));
            Assert.That(p.Source, Is.EqualTo("INSEE, recensement 2021"));
            Assert.That(p.Population, Is.EqualTo(12000));
            Assert.That(p.HouseholdCount, Is.EqualTo(5500));
            Assert.That(p.HouseholdSizes[0], Is.EqualTo(38));
            Assert.That(p.Ages.Count, Is.EqualTo(4));
            Assert.That(p.Ages[3].To, Is.EqualTo(-1));
            Assert.That(p.OccupiedShare, Is.EqualTo(0.82).Within(1e-9));
            Assert.That(p.IsComplete);
            Assert.That(errors.Count, Is.EqualTo(1), "the size 9 line");
        }

        [Test]
        public void APartialTableIsCompletedFromTheCountry()
        {
            var errors = new List<string>();
            CensusProfile p = CensusProfile.Parse(new StringReader("area,Vila\npopulation,30000\naverage_household_size,2.8\n"), errors, CensusCatalog.Portugal);
            Assert.That(errors, Is.Empty);
            Assert.That(p.IsComplete);
            Assert.That(p.Country, Is.EqualTo("PT"));
            Assert.That(p.AverageHouseholdSize, Is.EqualTo(2.8).Within(0.01));
            Assert.That(p.HouseholdCount, Is.EqualTo(10714));
        }

        [Test]
        public void FindsPortugueseMunicipalitiesAndTheCountry()
        {
            CensusProfile lisboa = CensusCatalog.ForPlace("PT", "Lisboa", 38.72, -9.14);
            Assert.That(lisboa.Area, Is.EqualTo("Lisboa"));
            Assert.That(lisboa.AverageHouseholdSize, Is.EqualTo(2.25).Within(0.01));
            Assert.That(lisboa.HouseholdCount, Is.EqualTo(242578), "INE: 242 571 private households");
            Assert.That(lisboa.IsComplete);

            Assert.That(CensusCatalog.ForPlace("PT", "guimaraes", 0, 0).Area, Is.EqualTo("Guimarães"));
            Assert.That(CensusCatalog.ForPlace("PT", "Mértola", 37.6, -7.7).Area, Is.EqualTo("Portugal"));
            Assert.That(CensusCatalog.ForPlace("", "", 41.15, -8.61).Area, Is.EqualTo("Portugal"), "by place when the country is unknown");
            Assert.That(CensusCatalog.ForPlace("ES", "Madrid", 40.4, -3.7), Is.Null);
            Assert.That(CensusCatalog.ForPlace("", "", double.NaN, double.NaN), Is.Null, "an invented map");
        }

        /// <summary>
        /// The shipped figures against INE's Censos 2021 definitive results, read
        /// on 28 November 2026 (issue #588): indicators 0011609 (residents by
        /// age), 0011529 (private households by size), 0011509 and 0011510
        /// (seasonal and vacant dwellings).
        /// </summary>
        [Test]
        public void TheShippedFiguresAreInes()
        {
            CensusProfile pt = CensusCatalog.Portugal;
            Assert.That(pt.Population, Is.EqualTo(10_343_066).Within(1000));
            Assert.That(pt.Households, Is.EqualTo(4_149_096).Within(1000));
            double[] sizes = { 24.8, 33.3, 21.6, 14.7, 5.6 }; // 1 027 871, 1 382 996, 894 451, 611 861, 231 917
            for (int i = 0; i < sizes.Length; i++) Assert.That(pt.HouseholdSizes[i], Is.EqualTo(sizes[i]).Within(0.051), "households of " + (i + 1));
            double[] ages = { 12.9, 10.5, 53.2, 23.4 }; // 1 331 188, 1 088 087, 5 500 152, 2 423 639
            for (int i = 0; i < ages.Length; i++) Assert.That(pt.Ages[i].Share, Is.EqualTo(ages[i]).Within(0.051), "age band " + i);
            Assert.That(pt.OccupiedShare, Is.EqualTo(1 - 0.185 - 0.121).Within(0.005));

            var residents = new Dictionary<string, long>
            {
                ["Lisboa"] = 545_796, ["Sintra"] = 385_606, ["Vila Nova de Gaia"] = 303_824, ["Porto"] = 231_800,
                ["Cascais"] = 214_124, ["Loures"] = 201_590, ["Braga"] = 193_324, ["Almada"] = 177_238,
                ["Matosinhos"] = 172_557, ["Oeiras"] = 171_658, ["Amadora"] = 171_454, ["Seixal"] = 166_507,
                ["Gondomar"] = 164_257, ["Guimarães"] = 156_830, ["Odivelas"] = 148_034, ["Coimbra"] = 140_816,
                ["Setúbal"] = 123_496, ["Funchal"] = 105_782, ["Aveiro"] = 80_954, ["Faro"] = 67_622, ["Évora"] = 53_577,
            };
            foreach (string name in CensusCatalog.MunicipalityNames)
            {
                Assert.That(residents.ContainsKey(name), name + " has an INE figure here");
                Assert.That(CensusCatalog.ForPlace("PT", name, 0, 0).Population, Is.EqualTo(residents[name]).Within(50), name);
            }
        }

        [Test]
        public void PlanFillsHomesAtTheOccupiedShare()
        {
            int[] homes = { 1, 1, 1, 12, 40, 1, 1, 6 };
            int[] plan = CensusHouseholds.Plan(homes, 0.69, 0);
            int total = 0;
            for (int i = 0; i < homes.Length; i++)
            {
                Assert.That(plan[i], Is.InRange(0, homes[i]));
                total += plan[i];
            }

            Assert.That(total, Is.EqualTo(43), "63 homes times 0.69");
            Assert.That(CensusHouseholds.Plan(homes, 0.69, 10), Has.Some.GreaterThan(0));
            int capped = 0;
            foreach (int n in CensusHouseholds.Plan(homes, 0.69, 10)) capped += n;
            Assert.That(capped, Is.EqualTo(10), "never more than the census's households");
            Assert.That(CensusHouseholds.Plan(new int[0], 0.69, 0), Is.Empty);
        }

        [Test]
        public void DrawsAreDeterministic()
        {
            CensusProfile pt = CensusCatalog.Portugal;
            var a = new List<CensusMember>();
            var b = new List<CensusMember>();
            for (ulong k = 0; k < 200; k++)
            {
                CensusRandom r1 = CensusRandom.ForKey(7, k), r2 = CensusRandom.ForKey(7, k);
                CensusHouseholds.Draw(pt, ref r1, a);
                CensusHouseholds.Draw(pt, ref r2, b);
                Assert.That(a, Is.EqualTo(b));
            }
        }

        [Test]
        public void HouseholdsFollowTheCensus()
        {
            CensusProfile pt = CensusCatalog.Portugal;
            var members = new List<CensusMember>();
            var sizes = new int[CensusProfile.SizeClasses];
            int people = 0, children = 0, old = 0, households = 20000;
            for (ulong k = 0; k < (ulong)households; k++)
            {
                CensusRandom r = CensusRandom.ForKey(42, k);
                CensusHouseholds.Draw(pt, ref r, members);
                sizes[System.Math.Min(members.Count, 5) - 1]++;
                Assert.That(members[0].Role, Is.EqualTo(CensusRole.Head));
                Assert.That(members[0].Age, Is.GreaterThanOrEqualTo(CensusHouseholds.AdultAge));
                foreach (CensusMember m in members)
                {
                    Assert.That(m.Age, Is.InRange(0, CensusHouseholds.OldestAge));
                    if (m.Role != CensusRole.Child) Assert.That(m.Age, Is.GreaterThanOrEqualTo(CensusHouseholds.AdultAge));
                    people++;
                    if (m.Age <= 14) children++;
                    if (m.Age >= 65) old++;
                }
            }

            double[] expected = { 24.8, 33.3, 21.6, 14.7, 5.6 };
            for (int i = 0; i < sizes.Length; i++)
            {
                Assert.That(sizes[i] * 100.0 / households, Is.EqualTo(expected[i]).Within(1.5), "households of " + (i + 1));
            }

            Assert.That(people / (double)households, Is.EqualTo(2.5).Within(0.1), "people per household");
            Assert.That(children * 100.0 / people, Is.EqualTo(12.9).Within(3), "aged 0-14");
            Assert.That(old * 100.0 / people, Is.EqualTo(23.4).Within(3), "aged 65 and over");
        }
    }
}
