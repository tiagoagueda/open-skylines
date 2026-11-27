using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Underground;

namespace OpenSkylines.Tests
{
    public class GeologyModelTests
    {
        static GeologyModel Uniform(GeologyUnit unit, float height, uint seed = 1, float? current = null) =>
            new GeologyModel(seed, 0f, (x, z) => unit, (x, z) => height, current.HasValue ? (x, z) => current.Value : (GeologyModel.HeightFunc)null);

        [Test]
        public void EveryUnitHasLayersEndingInBedrockAndValidDeposits()
        {
            foreach (GeologyUnit unit in GeologyUnits.All)
            {
                GeologyUnitDef def = GeologyUnits.Get(unit);
                Assert.That(def.Id, Is.EqualTo(unit), unit.ToString());
                Assert.That(def.Strata.Length, Is.GreaterThan(0), unit.ToString());
                Assert.That(def.Strata.Last().Thickness, Is.EqualTo(0f), $"{unit}: the last layer goes down for ever");
                Assert.That(def.Strata.Take(def.Strata.Length - 1).All(s => s.Thickness > 0f), unit.ToString());
                foreach (DepositTemplate d in def.Deposits)
                {
                    if (d.InStrata)
                    {
                        Assert.That(d.FirstStratum, Is.LessThanOrEqualTo(d.LastStratum), unit.ToString());
                        Assert.That(d.LastStratum, Is.LessThan(def.Strata.Length), unit.ToString());
                    }
                }
            }

            Assert.That(GeologyUnits.Get(GeologyUnit.Unknown).Id, Is.EqualTo(GeologyUnit.MarlBasin));
        }

        [Test]
        public void LayersTouchFromTheSurfaceDown()
        {
            foreach (GeologyUnit unit in GeologyUnits.All)
            {
                GroundColumn c = Uniform(unit, 50f).ColumnAt(1234f, -987f);
                Assert.That(c.Strata[0].TopY, Is.EqualTo(50f), unit.ToString());
                for (int i = 1; i < c.Strata.Count; i++)
                {
                    Assert.That(c.Strata[i].TopY, Is.EqualTo(c.Strata[i - 1].BottomY), unit.ToString());
                    Assert.That(c.Strata[i].Thickness, Is.GreaterThan(0f), unit.ToString());
                }

                Assert.That(c.Strata.Last().BottomY, Is.EqualTo(GroundColumn.DeepY), unit.ToString());
                Assert.That(c.MaterialAt(60f), Is.EqualTo(GroundMaterial.None));
                Assert.That(c.MaterialAt(-4_000f), Is.EqualTo(GeologyUnits.Get(unit).Strata.Last().Material), unit.ToString());
            }
        }

        [Test]
        public void ThicknessVariesSmoothlyAndDeterministically()
        {
            GeologyModel a = Uniform(GeologyUnit.ClayVale, 30f, seed: 5);
            GeologyModel b = Uniform(GeologyUnit.ClayVale, 30f, seed: 5);
            GeologyModel other = Uniform(GeologyUnit.ClayVale, 30f, seed: 6);
            Assert.That(a.ColumnAt(500f, 700f).ToString(), Is.EqualTo(b.ColumnAt(500f, 700f).ToString()));

            float Clay(GeologyModel m, float x) => m.ColumnAt(x, 0f).Strata.First(s => s.Material == GroundMaterial.Clay).Thickness;
            var thicknesses = Enumerable.Range(0, 40).Select(i => Clay(a, i * 1_000f)).ToList();
            Assert.That(thicknesses.Min(), Is.GreaterThanOrEqualTo(35f * 0.6f - 0.01f));
            Assert.That(thicknesses.Max(), Is.LessThanOrEqualTo(35f * 1.4f + 0.01f));
            Assert.That(thicknesses.Max() - thicknesses.Min(), Is.GreaterThan(5f), "thickness varies across the map");
            Assert.That(Math.Abs(Clay(a, 10_000f) - Clay(a, 10_010f)), Is.LessThan(0.5f), "and smoothly");
            Assert.That(Enumerable.Range(0, 40).Any(i => Clay(a, i * 1_000f) != Clay(other, i * 1_000f)), "the seed matters");
        }

        [Test]
        public void TerraformingAddsMadeGroundOrRemovesTopLayersButNotTheWaterTable()
        {
            GroundColumn natural = Uniform(GeologyUnit.Alluvium, 20f).ColumnAt(0f, 0f);
            GroundColumn filled = Uniform(GeologyUnit.Alluvium, 20f, current: 25f).ColumnAt(0f, 0f);
            GroundColumn dug = Uniform(GeologyUnit.Alluvium, 20f, current: 15f).ColumnAt(0f, 0f);

            Assert.That(filled.Strata[0].Material, Is.EqualTo(GroundMaterial.MadeGround));
            Assert.That(filled.Strata[0].Thickness, Is.EqualTo(5f).Within(1e-4f));
            Assert.That(filled.Strata[1].Material, Is.EqualTo(GroundMaterial.Topsoil));

            Assert.That(dug.Strata[0].TopY, Is.EqualTo(15f));
            Assert.That(dug.Strata.Any(s => s.Material == GroundMaterial.Topsoil), Is.False);
            Assert.That(dug.MaterialAt(14f), Is.EqualTo(natural.MaterialAt(14f)));

            Assert.That(filled.WaterTableY, Is.EqualTo(natural.WaterTableY));
            Assert.That(dug.WaterTableY, Is.EqualTo(natural.WaterTableY));
            Assert.That(filled.WaterTableDepth, Is.EqualTo(natural.WaterTableDepth + 5f).Within(1e-4f));
        }

        [Test]
        public void WaterTableIsShallowInValleysDeepUnderChalkHillsAndNeverBelowTheSeaOnTheCoast()
        {
            float valley = Uniform(GeologyUnit.Alluvium, 10f).ColumnAt(0f, 0f).WaterTableDepth;
            float downs = Uniform(GeologyUnit.Chalk, 150f).ColumnAt(0f, 0f).WaterTableDepth;
            Assert.That(valley, Is.InRange(0.3f, 4f));
            Assert.That(downs, Is.GreaterThan(30f));

            GroundColumn coast = Uniform(GeologyUnit.Limestone, 3f).ColumnAt(0f, 0f);
            Assert.That(coast.WaterTableY, Is.GreaterThanOrEqualTo(0f), "fresh water sits on the sea, not below it");

            GroundColumn polder = Uniform(GeologyUnit.CoastalMarsh, -4f).ColumnAt(0f, 0f);
            Assert.That(polder.WaterTableDepth, Is.InRange(0.29f, 1f), "a polder is drained just below its surface");
        }

        [Test]
        public void WellsYieldMuchInGravelAndKarstAndLittleInClayOrGranite()
        {
            int gravel = Uniform(GeologyUnit.Alluvium, 10f).ColumnAt(0f, 0f).WellYieldM3PerDay(25f);
            int karst = Uniform(GeologyUnit.Limestone, 20f).ColumnAt(0f, 0f).WellYieldM3PerDay(80f);
            int granite = Uniform(GeologyUnit.Granite, 40f).ColumnAt(0f, 0f).WellYieldM3PerDay(60f);
            int dry = Uniform(GeologyUnit.Chalk, 150f).ColumnAt(0f, 0f).WellYieldM3PerDay(10f);

            Assert.That(gravel, Is.GreaterThan(1_000));
            Assert.That(karst, Is.GreaterThan(1_000));
            Assert.That(granite, Is.LessThan(200));
            Assert.That(dry, Is.EqualTo(0), "a well that does not reach the water table is dry");
            Assert.That(gravel, Is.LessThanOrEqualTo(GroundColumn.MaxWellYieldM3PerDay));

            GroundColumn c = Uniform(GeologyUnit.Alluvium, 10f).ColumnAt(0f, 0f);
            Assert.That(c.Aquifers().All(a => a.TopY <= c.WaterTableY), "aquifers are below the water table");
            Assert.That(c.Aquifers().Select(a => a.Material), Does.Contain(GroundMaterial.Gravel));
        }

        [Test]
        public void RainSoaksIntoSandMoreThanIntoClay()
        {
            int dunes = Uniform(GeologyUnit.DuneSand, 10f).ColumnAt(0f, 0f).RechargePermille;
            int marsh = Uniform(GeologyUnit.CoastalMarsh, 2f).ColumnAt(0f, 0f).RechargePermille;
            Assert.That(dunes, Is.GreaterThan(marsh));
            Assert.That(dunes, Is.InRange(1, 1000));
            Assert.That(marsh, Is.InRange(1, 1000));
        }

        [Test]
        public void DiggingCostsFollowTheGroundAndTheWaterTable()
        {
            // Dune sand far above any water: the ordinary price.
            GroundColumn drySand = Uniform(GeologyUnit.DuneSand, 200f).ColumnAt(0f, 0f);
            Assert.That(drySand.WaterTableDepth, Is.GreaterThan(10f));
            Assert.That(Excavation.GroundFactorBp(drySand, 0f, 5f), Is.EqualTo(10_000));
            Assert.That(Excavation.WetShareBp(drySand, 0f, 5f), Is.EqualTo(0));

            // Same sand at the coast, under water: about 30 % more, like the old stand-in.
            GroundColumn wetSand = Uniform(GeologyUnit.DuneSand, 1f).ColumnAt(0f, 0f);
            Assert.That(Excavation.WetShareBp(wetSand, 0f, 5f), Is.EqualTo(8_000), "the water table sits at sea level, 1 m down");
            Assert.That(Excavation.GroundFactorBp(wetSand, 0f, 5f), Is.InRange(12_000, 13_100));

            // Granite: much dearer.
            GroundColumn granite = Uniform(GeologyUnit.Granite, 300f).ColumnAt(0f, 0f);
            Assert.That(Excavation.GroundFactorBp(granite, 5f, 15f), Is.GreaterThan(20_000));

            (int soil, int soft, int hard) = Excavation.HardnessShareBp(granite, 0f, 20f);
            Assert.That(soil + soft + hard, Is.EqualTo(10_000));
            Assert.That(hard, Is.GreaterThan(7_000));
            Assert.That(soil, Is.GreaterThan(0));
        }

        [Test]
        public void FoundationsGoDeeperOnSoftGround()
        {
            FoundationDesign house = Excavation.Foundation(Uniform(GeologyUnit.ClayVale, 30f).ColumnAt(0f, 0f), 8f, 1);
            Assert.That(house.Kind, Is.EqualTo(FoundationKind.Shallow));

            FoundationDesign towerOnMarsh = Excavation.Foundation(Uniform(GeologyUnit.CoastalMarsh, 2f).ColumnAt(0f, 0f), 100f, 2);
            Assert.That(towerOnMarsh.Kind, Is.EqualTo(FoundationKind.Piles));
            Assert.That(towerOnMarsh.Depth, Is.GreaterThan(10f));
            Assert.That(towerOnMarsh.CostFactorBp, Is.GreaterThan(house.CostFactorBp));

            FoundationDesign towerOnGranite = Excavation.Foundation(Uniform(GeologyUnit.Granite, 50f).ColumnAt(0f, 0f), 100f, 2);
            Assert.That(towerOnGranite.Kind, Is.Not.EqualTo(FoundationKind.Piles));
        }

        [Test]
        public void TheGroundPricesAndTimesFoundationsAndBasements()
        {
            // Issue #232. A house on dry sand: ordinary ground, nothing added, the developer goes ahead.
            GroundColumn drySand = Uniform(GeologyUnit.DuneSand, 200f).ColumnAt(0f, 0f);
            BuildingGroundworks house = Groundworks.For(drySand, 8f, 1, 3f, 150f, 0.0, 25f);
            Assert.That(house.Foundation.Kind, Is.EqualTo(FoundationKind.Shallow));
            Assert.That(house.BasementFactorBp, Is.EqualTo(10_000));
            Assert.That(house.ExtraDays, Is.EqualTo(0));
            Assert.That(house.CostFactorBp, Is.EqualTo(10_000));
            Assert.That(Groundworks.GoAheadBp(house.CostFactorBp), Is.EqualTo(10_000));

            // A tower on marsh: piles, a wet basement, months more and a dearer building.
            GroundColumn marsh = Uniform(GeologyUnit.CoastalMarsh, 2f).ColumnAt(0f, 0f);
            BuildingGroundworks marshTower = Groundworks.For(marsh, 100f, 2, 6f, 20_000f, 0.0, 25f);
            Assert.That(marshTower.Foundation.Kind, Is.EqualTo(FoundationKind.Piles));
            Assert.That(marshTower.ExtraDays, Is.GreaterThan(10));
            Assert.That(marshTower.CostFactorBp, Is.GreaterThan(10_000));
            Assert.That(Groundworks.GoAheadBp(marshTower.CostFactorBp), Is.LessThan(10_000));

            // A basement blasted out of granite: no piles, but slow and dear digging.
            GroundColumn granite = Uniform(GeologyUnit.Granite, 300f).ColumnAt(0f, 0f);
            BuildingGroundworks graniteBlock = Groundworks.For(granite, 20f, 2, 6f, 2_000f, 0.0, 25f);
            BuildingGroundworks sandBlock = Groundworks.For(drySand, 20f, 2, 6f, 2_000f, 0.0, 25f);
            Assert.That(graniteBlock.BasementFactorBp, Is.GreaterThan(sandBlock.BasementFactorBp));
            Assert.That(graniteBlock.ExtraDays, Is.GreaterThan(sandBlock.ExtraDays));
            Assert.That(graniteBlock.CostFactorBp, Is.GreaterThan(sandBlock.CostFactorBp));

            // A pad cut into waterlogged marsh costs more than the same pad in dry sand; with no pad it adds nothing.
            BuildingGroundworks marshBlock = Groundworks.For(marsh, 20f, 1, 3f, 1_000f, 0.0, 25f);
            BuildingGroundworks marshWithPad = Groundworks.For(marsh, 20f, 1, 3f, 1_000f, 2_000.0, 25f);
            Assert.That(marshBlock.PadDigCostBp, Is.GreaterThan(sandBlock.PadDigCostBp));
            Assert.That(marshWithPad.CostFactorBp, Is.GreaterThan(marshBlock.CostFactorBp));
            Assert.That(marshWithPad.ExtraDays, Is.EqualTo(marshBlock.ExtraDays), "pad days are counted by SlopedSite.EarthworksDays");
            Assert.That(Groundworks.For(drySand, 20f, 2, 6f, 2_000f, 2_000.0, 25f).CostFactorBp, Is.EqualTo(sandBlock.CostFactorBp), "ordinary ground adds nothing to a pad");

            // Same ground, same answer.
            Assert.That(Groundworks.For(marsh, 100f, 2, 6f, 20_000f, 0.0, 25f).CostFactorBp, Is.EqualTo(marshTower.CostFactorBp));
        }

        [Test]
        public void DearerGroundPutsDevelopersOffButNeverEntirely()
        {
            Assert.That(Groundworks.GoAheadBp(5_000), Is.EqualTo(10_000));
            Assert.That(Groundworks.GoAheadBp(11_000), Is.EqualTo(10_000 - 1_000 * Groundworks.Sensitivity));
            Assert.That(Groundworks.GoAheadBp(12_000), Is.LessThan(Groundworks.GoAheadBp(11_000)));
            Assert.That(Groundworks.GoAheadBp(100_000), Is.EqualTo(Groundworks.MinGoAheadBp));
        }

        [Test]
        public void TheModelAnswersTheUndergroundTools()
        {
            IGroundModel ground = Uniform(GeologyUnit.Granite, 50f);
            Assert.That(ground.DigClassAt(0f, 0f, 0.1f), Is.EqualTo(DigClass.Soil));
            Assert.That(ground.DigClassAt(0f, 0f, 20f), Is.EqualTo(DigClass.HardRock));
            Assert.That(Uniform(GeologyUnit.Chalk, 50f).DigClassAt(0f, 0f, 10f), Is.EqualTo(DigClass.SoftRock));
            Assert.That(ground.WaterTableDepth(0f, 0f), Is.GreaterThan(0f));
        }

        [Test]
        public void DepositsCoverRoughlyTheirShareAndFollowTheirLayers()
        {
            GeologyModel model = Uniform(GeologyUnit.Alluvium, 10f, seed: 11);
            int present = 0, total = 0;
            for (int j = 0; j < 60; j++)
            {
                for (int i = 0; i < 60; i++)
                {
                    GroundColumn c = model.ColumnAt(i * 997f, j * 1_013f);
                    total++;
                    foreach (Deposit d in c.Deposits.Where(d => d.Kind == ResourceKind.SandGravel))
                    {
                        present++;
                        Assert.That(d.Thickness, Is.GreaterThan(0f));
                        Assert.That(c.MaterialAt(d.TopY - 0.01f), Is.EqualTo(GroundMaterial.Sand));
                        Assert.That(d.GradePermille, Is.InRange(300, 1000));
                    }
                }
            }

            // Template says 600 per mille.
            Assert.That(present / (double)total, Is.InRange(0.4, 0.8));
        }

        [Test]
        public void UniformishNoiseIsRoughlyUniform()
        {
            int below30 = 0, below70 = 0, n = 0;
            for (int j = 0; j < 200; j++)
            {
                for (int i = 0; i < 200; i++)
                {
                    double u = GeoNoise.Uniformish(77u, i * 0.173, j * 0.191);
                    Assert.That(u, Is.InRange(0.0, 1.0));
                    if (u < 0.3) below30++;
                    if (u < 0.7) below70++;
                    n++;
                }
            }

            Assert.That(below30 / (double)n, Is.InRange(0.22, 0.38));
            Assert.That(below70 / (double)n, Is.InRange(0.62, 0.78));
        }

        // ------------------------------------------------------------ generator

        static float Hills(float x, float z) =>
            120f + 80f * (float)Math.Sin(x / 7_000.0) * (float)Math.Cos(z / 9_000.0);

        [Test]
        public void GeneratedMapsHaveManyProvincesAndAreDeterministic()
        {
            var gen = new GeologyGenerator(42u, 0f, Hills);
            var again = new GeologyGenerator(42u, 0f, Hills);
            var units = new HashSet<GeologyUnit>();
            for (int j = 0; j < 40; j++)
            {
                for (int i = 0; i < 40; i++)
                {
                    float x = -100_000f + i * 5_000f, z = -100_000f + j * 5_000f;
                    GeologyUnit u = gen.UnitAt(x, z);
                    Assert.That(again.UnitAt(x, z), Is.EqualTo(u));
                    Assert.That(GeologyUnits.IsKnown((byte)u), u.ToString());
                    units.Add(u);
                }
            }

            Assert.That(units.Count, Is.GreaterThanOrEqualTo(6), string.Join(", ", units));
            var other = new GeologyGenerator(43u, 0f, Hills);
            Assert.That(Enumerable.Range(0, 100).Any(i => other.ProvinceAt(i * 7_000.0, 0) != gen.ProvinceAt(i * 7_000.0, 0)));
        }

        [Test]
        public void ProvincesAreLargePatchesNotNoise()
        {
            var gen = new GeologyGenerator(9u, 0f, Hills);
            int changes = 0;
            GeologyUnit last = gen.ProvinceAt(0, 0);
            for (int i = 1; i <= 1000; i++)
            {
                GeologyUnit u = gen.ProvinceAt(i * 100.0, 0);
                if (u != last) changes++;
                last = u;
            }

            // 100 km of transect crosses a handful of 18 km provinces, not hundreds.
            Assert.That(changes, Is.InRange(1, 25));
        }

        [Test]
        public void LandscapeShapesTheSurfaceGeology()
        {
            // A valley with a flat floor along z = 0, sea to the south of z = -20 km.
            float Valley(float x, float z)
            {
                if (z < -20_000f) return -10f;
                if (z < -19_000f) return 2f;
                float floor = 40f;
                float side = Math.Abs(z) < 300f ? 0f : (Math.Abs(z) - 300f) * 0.08f;
                return floor + Math.Min(side, 200f);
            }

            var gen = new GeologyGenerator(3u, 0f, Valley);
            Assert.That(gen.UnitAt(0f, 0f), Is.EqualTo(GeologyUnit.Alluvium), "valley floor");
            Assert.That(new[] { GeologyUnit.CoastalMarsh, GeologyUnit.DuneSand }, Does.Contain(gen.UnitAt(0f, -19_500f)), "low coast");
            Assert.That(gen.UnitAt(0f, -20_500f), Is.EqualTo(GeologyUnit.CoastalMarsh), "shallow sea floor");
            Assert.That(gen.UnitAt(0f, 5_000f), Is.EqualTo(gen.ProvinceAt(0.0, 5_000.0)), "hillside shows the bedrock province");
        }

        // ------------------------------------------------------------ OpenStreetMap hints

        static (GeologyUnit unit, float halo)? Hint(params string[] kv)
        {
            var tags = new Dictionary<string, string>();
            for (int i = 0; i + 1 < kv.Length; i += 2) tags[kv[i]] = kv[i + 1];
            return GeologyHints.Classify(tags);
        }

        [Test]
        public void OpenStreetMapTagsHintAtTheGround()
        {
            Assert.That(Hint("natural", "wetland", "wetland", "bog")?.unit, Is.EqualTo(GeologyUnit.PeatBog));
            Assert.That(Hint("natural", "wetland", "wetland", "saltmarsh")?.unit, Is.EqualTo(GeologyUnit.CoastalMarsh));
            Assert.That(Hint("natural", "wetland")?.unit, Is.EqualTo(GeologyUnit.CoastalMarsh));
            Assert.That(Hint("natural", "beach")?.unit, Is.EqualTo(GeologyUnit.DuneSand));
            Assert.That(Hint("natural", "beach", "surface", "pebbles"), Is.Null);
            Assert.That(Hint("landuse", "quarry", "resource", "granite")?.unit, Is.EqualTo(GeologyUnit.Granite));
            Assert.That(Hint("landuse", "quarry", "resource", "granite")?.halo, Is.EqualTo(GeologyHints.MinHalo));
            Assert.That(Hint("landuse", "quarry", "resource", "gravel;sand")?.unit, Is.EqualTo(GeologyUnit.Alluvium));
            Assert.That(Hint("landuse", "quarry", "resource", "gravel")?.halo, Is.EqualTo(0f), "a gravel pit marks a terrace, not a region");
            Assert.That(Hint("natural", "bare_rock", "rock", "Limestone")?.unit, Is.EqualTo(GeologyUnit.Limestone));
            Assert.That(Hint("landuse", "quarry"), Is.Null, "a quarry that does not say what it digs says nothing");
            Assert.That(Hint("landuse", "residential", "resource", "granite"), Is.Null);
            Assert.That(Hint("highway", "primary"), Is.Null);
        }

        [Test]
        public void TheResourcesMapAgreesWithTheColumns()
        {
            foreach (GeologyUnit unit in GeologyUnits.All)
            {
                GeologyModel model = Uniform(unit, 60f, seed: 21);
                for (int i = 0; i < 50; i++)
                {
                    float x = i * 1_731f, z = i * -977f;
                    uint expected = 0;
                    foreach (Deposit d in model.ColumnAt(x, z).Deposits) expected |= 1u << (int)d.Kind;
                    Assert.That(model.ResourceMask(x, z), Is.EqualTo(expected), $"{unit} at {x}, {z}");
                }
            }

            uint oilAndClay = (1u << (int)ResourceKind.BrickClay) | (1u << (int)ResourceKind.Oil);
            Assert.That(GeologyUnits.Primary(oilAndClay), Is.EqualTo(ResourceKind.Oil), "the most valuable shows");
            Assert.That(GeologyUnits.Primary(0), Is.EqualTo(ResourceKind.None));
            Assert.That(GeologyUnits.ByValue.Distinct().Count(), Is.EqualTo(10), "every kind has a place in the order");
        }
    }
}
