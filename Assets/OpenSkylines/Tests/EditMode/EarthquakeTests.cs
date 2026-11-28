using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Geology;

namespace OpenSkylines.Tests.EditMode
{
    /// <summary>The earthquake (issue #346): ground motion, the ground, fragility, the hazard, aftershocks and the disaster's life.</summary>
    public class EarthquakeTests
    {
        static GroundColumn Column(GeologyUnit unit, float waterTableDepth, params (GroundMaterial m, float thickness)[] layers)
        {
            const float surface = 10f;
            var strata = new List<Stratum>();
            float top = surface;
            foreach ((GroundMaterial m, float t) in layers)
            {
                strata.Add(new Stratum(m, top, top - t));
                top -= t;
            }

            strata[strata.Count - 1] = new Stratum(strata[strata.Count - 1].Material, strata[strata.Count - 1].TopY, GroundColumn.DeepY);
            return new GroundColumn(0f, 0f, unit, surface, surface, surface - waterTableDepth, strata.ToArray(), null);
        }

        static GroundColumn Granite() => Column(GeologyUnit.Granite, 30f, (GroundMaterial.Topsoil, 0.5f), (GroundMaterial.Granite, 100f));

        static GroundColumn Alluvium() => Column(GeologyUnit.Alluvium, 1.5f, (GroundMaterial.Topsoil, 1f), (GroundMaterial.Sand, 8f),
            (GroundMaterial.Clay, 10f), (GroundMaterial.Gravel, 6f), (GroundMaterial.Marl, 100f));

        [Test]
        public void ShakingGrowsWithMagnitudeAndFallsWithDistance()
        {
            double near = GroundMotion.RockPgaG(6.5, 0, 10);
            Assert.That(near, Is.InRange(0.12, 0.4), "about 0.2 g above a magnitude 6.5");
            Assert.That(GroundMotion.RockPgaG(6.5, 30, 10), Is.LessThan(near));
            Assert.That(GroundMotion.RockPgaG(5.0, 0, 10), Is.LessThan(near));
            Assert.That(GroundMotion.RockPgaG(7.5, 0, 10), Is.GreaterThan(near));

            // A great quake's long rupture brings strong shaking far from its epicentre (Lisbon, 1755).
            Assert.That(GroundMotion.RockPgaG(8.5, 200, 20), Is.GreaterThan(0.1));
            Assert.That(GroundMotion.RockPgaG(6.0, 200, 20), Is.LessThan(0.01));
        }

        [Test]
        public void TheRuptureRunsAlongTheFault()
        {
            // A magnitude 7 breaks some 50 km of fault: along it the shaking stays strong, across it it falls off.
            var q = new Earthquake { X = 0, Z = 0, DepthKm = 10, Magnitude = 7.0, StrikeDeg = 0 };
            Assert.That(q.TraceKm(0, 20_000), Is.EqualTo(0).Within(1e-9), "on the trace, north of the epicentre");
            Assert.That(q.TraceKm(20_000, 0), Is.EqualTo(20).Within(1e-9));
            Assert.That(q.At(0, 20_000).PgaG, Is.GreaterThan(q.At(20_000, 0).PgaG * 2));
            Assert.That(q.At(0, 20_000).PgaG, Is.EqualTo(q.At(0, 0).PgaG).Within(1e-12));

            var east = new Earthquake { X = 0, Z = 0, DepthKm = 10, Magnitude = 7.0, StrikeDeg = 90 };
            Assert.That(east.TraceKm(20_000, 0), Is.EqualTo(0).Within(1e-9));

            // Saved and read back whole.
            var ms = new MemoryStream();
            q.Write(new BinaryWriter(ms));
            ms.Position = 0;
            Earthquake back = Earthquake.Read(new BinaryReader(ms));
            Assert.That(back.Magnitude, Is.EqualTo(7.0));
            Assert.That(back.StrikeDeg, Is.EqualTo(0));
            Assert.That(back.DepthKm, Is.EqualTo(10));
        }

        [Test]
        public void IntensityFollowsAcceleration()
        {
            Assert.That(GroundMotion.Mmi(0.2), Is.InRange(6.5, 7.5));
            Assert.That(GroundMotion.Mmi(0.6), Is.InRange(8.0, 9.5));
            Assert.That(GroundMotion.Mmi(0.01), Is.InRange(3, 4.5));
            Assert.That(GroundMotion.Numeral(8.2), Is.EqualTo("VIII"));
            Assert.That(GroundMotion.Numeral(0.3), Is.EqualTo("I"));
        }

        [Test]
        public void SoftGroundAmplifiesLessInStrongShaking()
        {
            Assert.That(GroundMotion.Amplification(150, 0.05), Is.GreaterThan(2));
            Assert.That(GroundMotion.Amplification(150, 0.5), Is.LessThan(GroundMotion.Amplification(150, 0.05)));
            Assert.That(GroundMotion.Amplification(760, 0.1), Is.EqualTo(1).Within(1e-9));
            Assert.That(GroundMotion.Amplification(2000, 0.1), Is.LessThan(1));
        }

        [Test]
        public void TheGroundComesFromTheStrata()
        {
            SiteResponse rock = SeismicSite.Of(Granite());
            Assert.That(rock.Type, Is.EqualTo(GroundType.A));
            Assert.That(rock.CanLiquefy, Is.False);

            SiteResponse soft = SeismicSite.Of(Alluvium());
            Assert.That(soft.Vs30, Is.LessThan(360));
            Assert.That(soft.Type == GroundType.C || soft.Type == GroundType.D, Is.True);
            Assert.That(soft.CanLiquefy, Is.True, "loose sand below a shallow water table");

            // The same sand dry (a deep water table) does not liquefy.
            SiteResponse dry = SeismicSite.Of(Column(GeologyUnit.Alluvium, 25f, (GroundMaterial.Topsoil, 1f), (GroundMaterial.Sand, 8f), (GroundMaterial.Marl, 100f)));
            Assert.That(dry.CanLiquefy, Is.False);

            // A thin soft layer on rock is ground type E.
            SiteResponse e = SeismicSite.Of(Column(GeologyUnit.Limestone, 30f, (GroundMaterial.Clay, 10f), (GroundMaterial.Limestone, 100f)));
            Assert.That(e.Type, Is.EqualTo(GroundType.E));

            Assert.That(SeismicSite.Of(null).Vs30, Is.EqualTo(760));
        }

        [Test]
        public void SoftGroundShakesHarderAndLiquefies()
        {
            EarthquakeShaking onRock = GroundMotion.At(6.5, 8, 10, SeismicSite.Of(Granite()));
            EarthquakeShaking onSand = GroundMotion.At(6.5, 8, 10, SeismicSite.Of(Alluvium()));
            Assert.That(onSand.PgaG, Is.GreaterThan(onRock.PgaG));
            Assert.That(onSand.Mmi, Is.GreaterThan(onRock.Mmi));
            Assert.That(onSand.Liquefies, Is.True);
            Assert.That(onRock.Liquefies, Is.False);
            Assert.That(GroundMotion.At(4.5, 8, 10, SeismicSite.Of(Alluvium())).Liquefies, Is.False, "too small and short to liquefy");
        }

        [Test]
        public void NewerCodesAndBetterUpkeepSurviveBetter()
        {
            Assert.That(SeismicFragility.NormalCdf(0), Is.EqualTo(0.5).Within(1e-7));
            Assert.That(SeismicFragility.NormalCdf(1.96), Is.EqualTo(0.975).Within(1e-4));
            Assert.That(SeismicFragility.NormalCdf(-1.96), Is.EqualTo(0.025).Within(1e-4));

            double old = SeismicFragility.Exceeds(0.35, SeismicFragility.BuildingMedianG(SeismicCode.PreCode, 2, QuakeDamage.Complete, 1000));
            double modern = SeismicFragility.Exceeds(0.35, SeismicFragility.BuildingMedianG(SeismicCode.High, 2, QuakeDamage.Complete, 1000));
            double neglected = SeismicFragility.Exceeds(0.35, SeismicFragility.BuildingMedianG(SeismicCode.PreCode, 2, QuakeDamage.Complete, 200));
            Assert.That(old, Is.GreaterThan(modern * 10));
            Assert.That(neglected, Is.GreaterThan(old));
            Assert.That(SeismicFragility.Exceeds(0.35, SeismicFragility.BuildingMedianG(SeismicCode.PreCode, 2, QuakeDamage.Slight, 1000)), Is.GreaterThan(old));

            // A draw that the old building fails and the new one survives.
            var shaking = new EarthquakeShaking(0.35, GroundMotion.Mmi(0.35), false, GroundType.C);
            Assert.That(SeismicFragility.Building(SeismicCode.PreCode, 2, 1000, shaking, 0.05), Is.EqualTo(QuakeDamage.Complete));
            Assert.That(SeismicFragility.Building(SeismicCode.High, 2, 1000, shaking, 0.05), Is.LessThan(QuakeDamage.Extensive));
            Assert.That(SeismicFragility.Building(SeismicCode.High, 2, 1000, shaking, 0.999), Is.EqualTo(QuakeDamage.None));

            // Liquefaction moves the foundations: at least moderate, one state worse; tall buildings stand on piles.
            var liquefied = new EarthquakeShaking(0.2, GroundMotion.Mmi(0.2), true, GroundType.D);
            Assert.That(SeismicFragility.Building(SeismicCode.High, 2, 1000, liquefied, 0.999), Is.EqualTo(QuakeDamage.Moderate));
            Assert.That(SeismicFragility.Building(SeismicCode.High, 12, 1000, liquefied, 0.999), Is.EqualTo(QuakeDamage.Slight));
            Assert.That(SeismicFragility.Bridge(SeismicCode.High, 1000, liquefied, 0.999), Is.EqualTo(QuakeDamage.Moderate));

            Assert.That(SeismicFragility.ConditionLoss(QuakeDamage.Complete), Is.EqualTo(1000));

            // The damage states as the shared damage model reads them: slight and moderate stay in use, extensive closes, complete destroys.
            Assert.That(DamageRules.StateOf(SeismicFragility.SeverityPermille(QuakeDamage.Slight)), Is.EqualTo(DamageState.Damaged));
            Assert.That(DamageRules.StateOf(SeismicFragility.SeverityPermille(QuakeDamage.Moderate)), Is.EqualTo(DamageState.Damaged));
            Assert.That(DamageRules.StateOf(SeismicFragility.SeverityPermille(QuakeDamage.Extensive)), Is.EqualTo(DamageState.Unusable));
            Assert.That(DamageRules.StateOf(SeismicFragility.SeverityPermille(QuakeDamage.Complete)), Is.EqualTo(DamageState.Destroyed));

            // Buried pipes break where the ground liquefies.
            Assert.That(SeismicFragility.Line(liquefied, 0.999), Is.EqualTo(QuakeDamage.Extensive));
            Assert.That(SeismicFragility.Line(new EarthquakeShaking(0.1, 6, false, GroundType.B), 0.5), Is.EqualTo(QuakeDamage.None));
            Assert.That(SeismicFragility.BridgeClosureDays(QuakeDamage.Moderate), Is.EqualTo(0));
            Assert.That(SeismicFragility.BridgeClosureDays(QuakeDamage.Complete), Is.GreaterThan(SeismicFragility.BridgeClosureDays(QuakeDamage.Extensive)));
            Assert.That(SeismicFragility.FireChance(QuakeDamage.Complete, true), Is.EqualTo(SeismicFragility.FireChance(QuakeDamage.Complete, false) / 2));
            Assert.That(SeismicFragility.RoadWear(new EarthquakeShaking(0.2, 7, false, GroundType.B)), Is.EqualTo(0f));
            Assert.That(SeismicFragility.RoadWear(new EarthquakeShaking(0.2, 7, true, GroundType.D)), Is.GreaterThan(0.4f));
        }

        [Test]
        public void TheCodeComesFromTheYear()
        {
            var rules = new EarthquakeRules();
            Assert.That(rules.CodeFor(1900), Is.EqualTo(SeismicCode.PreCode));
            Assert.That(rules.CodeFor(1970), Is.EqualTo(SeismicCode.Low));
            Assert.That(rules.CodeFor(1990), Is.EqualTo(SeismicCode.Moderate));
            Assert.That(rules.CodeFor(2020), Is.EqualTo(SeismicCode.High));
            Assert.That(rules.CodeFor(0), Is.EqualTo(SeismicCode.Low), "unknown: a first code");
            Assert.That(EarthquakeRules.ParseCode("moderate"), Is.EqualTo(SeismicCode.Moderate));
            Assert.That(EarthquakeRules.ParseCode("strong"), Is.Null);

            EarthquakeRules copy = rules.Clone();
            copy.Codes.Clear();
            Assert.That(rules.Codes.Count, Is.EqualTo(3));
            Assert.That(copy.CodeFor(2020), Is.EqualTo(SeismicCode.PreCode));
        }

        [Test]
        public void TheHazardFollowsTheRegion()
        {
            var quiet = new EarthquakeRules { ReferencePgaG = 0.05 };
            var active = new EarthquakeRules { ReferencePgaG = 0.3, MaxMagnitude = 8.5 };
            Assert.That(SeismicHazard.YearlyRate(active), Is.GreaterThan(SeismicHazard.YearlyRate(quiet) * 5));
            Assert.That(SeismicHazard.YearlyRate(new EarthquakeRules { MaxMagnitude = 4.5 }), Is.EqualTo(0));

            // Gutenberg-Richter: magnitudes from 5 to the largest; with b = 1 half are below about 5.3.
            Assert.That(SeismicHazard.DrawMagnitude(active, 0), Is.EqualTo(5.0));
            Assert.That(SeismicHazard.DrawMagnitude(active, 0.999999), Is.LessThanOrEqualTo(8.5));
            Assert.That(SeismicHazard.DrawMagnitude(active, 0.5), Is.InRange(5.2, 5.4));

            Assert.That(SeismicHazard.MagnitudeOf(active, 0), Is.EqualTo(4.0));
            Assert.That(SeismicHazard.MagnitudeOf(active, 1), Is.EqualTo(8.5));
            Assert.That(SeismicHazard.MagnitudeOf(quiet, 1), Is.EqualTo(7.0), "god mode reaches 7 anywhere");
            Assert.That(SeismicHazard.SeverityOf(active, SeismicHazard.MagnitudeOf(active, 0.5)), Is.EqualTo(0.5).Within(0.03));

            Assert.That(SeismicHazard.WarningSeconds(10), Is.EqualTo(0), "the blind zone");
            Assert.That(SeismicHazard.WarningSeconds(105), Is.EqualTo(22).Within(1e-9));
        }

        [Test]
        public void AftershocksFollowOmoriAndBath()
        {
            Assert.That(SeismicHazard.ExpectedAftershocks(7, 5, 0, 30), Is.GreaterThan(SeismicHazard.ExpectedAftershocks(6, 5, 0, 30)));
            Assert.That(SeismicHazard.ExpectedAftershocks(6.5, 5, 0, 1), Is.GreaterThan(SeismicHazard.ExpectedAftershocks(6.5, 5, 10, 11)), "fewer as time goes by");
            Assert.That(SeismicHazard.AftershockChance(6.5, 5.5, 0, 7), Is.InRange(0.05, 0.95));

            var a = DisasterRandom.For(1, 2, 3, 4);
            var b = DisasterRandom.For(1, 2, 3, 4);
            List<(double days, double magnitude)> first = SeismicHazard.Aftershocks(7.0, ref a);
            List<(double days, double magnitude)> again = SeismicHazard.Aftershocks(7.0, ref b);
            Assert.That(again, Is.EqualTo(first), "the same draws give the same aftershocks");
            Assert.That(first.Count, Is.GreaterThan(0).And.LessThanOrEqualTo(SeismicHazard.MaxAftershocks));
            for (int i = 0; i < first.Count; i++)
            {
                Assert.That(first[i].magnitude, Is.LessThan(7.0).And.GreaterThanOrEqualTo(5.0));
                Assert.That(first[i].days, Is.InRange(0, SeismicHazard.AftershockDays));
                if (i > 0) Assert.That(first[i].days, Is.GreaterThanOrEqualTo(first[i - 1].days));
            }
        }

        static DisasterScheduler Scheduler()
        {
            var registry = new DisasterRegistry();
            registry.Register(new EarthquakeKind());
            return new DisasterScheduler(registry, 346) { Site = new DisasterSite(0, 0, 10_000, 10_000), Settings = new DisasterSettings { GodMode = true, Frequency = 1 } };
        }

        [Test]
        public void AQuakeStrikesItsAftershocksFollowAndItIsSaved()
        {
            var happened = new List<Earthquake>();
            var strikes = new List<EarthquakeStrike>();
            void OnHappened(Earthquake q) => happened.Add(q);
            Earthquakes.Happened += OnHappened;
            EarthquakeKind.Shake = s =>
            {
                strikes.Add(s);
                var l = new EarthquakeLosses();
                l.Buildings[(int)QuakeDamage.Moderate] = 3;
                l.Buildings[(int)QuakeDamage.Complete] = 1;
                return l;
            };
            try
            {
                DisasterScheduler scheduler = Scheduler();
                Disaster d = scheduler.Start(DisasterIds.Earthquake, 0.75, new DisasterPlace(5_000, 5_000), DisasterOrigin.ByHand, 0, out string reason);
                Assert.That(reason, Is.Null);
                Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Impact), "it strikes at once, for a minute");
                Assert.That(d.IntensityAt(5_000, 5_000, 0), Is.GreaterThan(d.IntensityAt(45_000, 45_000, 0)));
                Assert.That(happened.Count, Is.EqualTo(1));
                var data = (EarthquakeData)d.Data;
                Assert.That(data.Quake.Magnitude, Is.EqualTo(SeismicHazard.MagnitudeOf(EarthquakeRules.InForce, 0.75)));
                Assert.That(happened[0].X, Is.EqualTo(5_000));
                Assert.That(happened[0].At(5_000, 5_000).PgaG, Is.GreaterThan(happened[0].At(45_000, 45_000).PgaG));
                Assert.That(strikes[0].Quake.IsAftershock, Is.False);
                Assert.That(d.Toll.Damaged, Is.EqualTo(3));
                Assert.That(d.Toll.Destroyed, Is.EqualTo(1));
                Assert.That(data.Aftershocks.Count, Is.GreaterThan(0), "a magnitude 6.25 has aftershocks of 4.25 and more");

                // Saved and loaded halfway, the rest of the aftershocks still come.
                scheduler.Step(0);
                scheduler.Step(DisasterTime.Minute);
                Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Aftermath));
                Assert.That(d.IntensityAt(5_000, 5_000, DisasterTime.Minute), Is.EqualTo(0f));
                scheduler.Step(DisasterTime.Day);
                var ms = new MemoryStream();
                scheduler.Write(new BinaryWriter(ms));
                DisasterScheduler loaded = Scheduler();
                ms.Position = 0;
                loaded.Read(new BinaryReader(ms));
                Disaster again = loaded.Get(d.Id);
                var loadedData = (EarthquakeData)again.Data;
                Assert.That(loadedData.Aftershocks, Is.EqualTo(data.Aftershocks));
                Assert.That(loadedData.AftershocksDone, Is.EqualTo(data.AftershocksDone));
                Assert.That(loadedData.Quake.Magnitude, Is.EqualTo(data.Quake.Magnitude));
                Assert.That(loadedData.Losses.Buildings[(int)QuakeDamage.Complete], Is.EqualTo(data.Losses.Buildings[(int)QuakeDamage.Complete]));

                int before = happened.Count;
                for (int day = 2; day <= 31; day++) loaded.Step(day * DisasterTime.Day);
                Assert.That(again.Phase, Is.EqualTo(DisasterPhase.Over));
                Assert.That(loadedData.AftershocksDone, Is.EqualTo(loadedData.Aftershocks.Count));
                Assert.That(happened.Count - before, Is.EqualTo(loadedData.Aftershocks.Count - data.AftershocksDone));
                Earthquake last = happened[happened.Count - 1];
                Assert.That(last.IsAftershock, Is.True);
                Assert.That(last.MainShockId, Is.EqualTo(d.Id));
                Assert.That(last.Magnitude, Is.LessThan(data.Quake.Magnitude));
            }
            finally
            {
                Earthquakes.Happened -= OnHappened;
                EarthquakeKind.Shake = null;
            }
        }

        [Test]
        public void EarlyWarningNeedsDistanceAndASensor()
        {
            var strikes = new List<EarthquakeStrike>();
            EarthquakeKind.Shake = s =>
            {
                strikes.Add(s);
                return null;
            };
            try
            {
                DisasterScheduler scheduler = Scheduler();
                scheduler.Start(DisasterIds.Earthquake, 0.9, new DisasterPlace(105_000, 5_000), DisasterOrigin.ByHand, 0, out _);
                Assert.That(strikes[0].Warned, Is.False, "no sensor, no warning");

                EarthquakeKind.HasEarlyWarning = (x, z) => true;
                strikes.Clear();
                scheduler.Start(DisasterIds.Earthquake, 0.9, new DisasterPlace(105_000, 5_000), DisasterOrigin.ByHand, 0, out _);
                Assert.That(strikes[0].Warned, Is.True);
                Assert.That(strikes[0].WarningSeconds, Is.InRange(18, 24));

                strikes.Clear();
                scheduler.Start(DisasterIds.Earthquake, 0.9, new DisasterPlace(6_000, 5_000), DisasterOrigin.ByHand, 0, out _);
                Assert.That(strikes[0].Warned, Is.False, "under the city: the blind zone");
            }
            finally
            {
                EarthquakeKind.Shake = null;
                EarthquakeKind.HasEarlyWarning = null;
            }
        }

        [Test]
        public void ItHappensByItselfAtTheRegionsRate()
        {
            var kind = new EarthquakeKind();
            EarthquakeRules saved = EarthquakeRules.Current;
            try
            {
                EarthquakeRules.Current = new EarthquakeRules { ReferencePgaG = 0.2 };
                Assert.That(kind.YearlyRate, Is.EqualTo(SeismicHazard.YearlyRate(EarthquakeRules.Current)));
                var random = DisasterRandom.For(7, 8, 9, 10);
                var site = new DisasterSite(0, 0, 10_000, 10_000);
                Assert.That(kind.TryPlace(site, 0.5, ref random, out DisasterPlace place), Is.True);
                double km = System.Math.Sqrt((place.X - 5_000.0) * (place.X - 5_000.0) + (place.Z - 5_000.0) * (place.Z - 5_000.0)) / 1000;
                Assert.That(km, Is.LessThanOrEqualTo(EarthquakeRules.Current.RegionKm));
                Assert.That(place.RadiusM, Is.GreaterThan(1_000));
                Assert.That(kind.RadiusM(1), Is.GreaterThan(kind.RadiusM(0.2)));
                for (int i = 0; i < 20; i++)
                {
                    double s = kind.DrawSeverity(ref random);
                    Assert.That(SeismicHazard.MagnitudeOf(EarthquakeRules.Current, s), Is.InRange(4.9, 7.0));
                }
            }
            finally
            {
                EarthquakeRules.Current = saved;
            }
        }
    }
}
