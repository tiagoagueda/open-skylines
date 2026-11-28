using System;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Disasters;

namespace OpenSkylines.Tests
{
    /// <summary>Meteor strikes, the pure part (issue #355, docs/design/DISASTERS.md "Meteor").</summary>
    public class MeteorTests
    {
        static Meteoroid Chelyabinsk => new Meteoroid { DiameterM = 19f, Kind = MeteoroidKind.Stony, SpeedMs = 19_000f, AngleDeg = 18f };
        static Meteoroid Tunguska => new Meteoroid { DiameterM = 60f, Kind = MeteoroidKind.Stony, SpeedMs = 15_000f, AngleDeg = 35f };
        static Meteoroid Barringer => new Meteoroid { DiameterM = 50f, Kind = MeteoroidKind.Iron, SpeedMs = 12_800f, AngleDeg = 45f };

        [Test]
        public void AStonyBodyTheSizeOfChelyabinsksBurstsHighAndOnlyBreaksWindows()
        {
            MeteorEntry e = MeteorPhysics.Entry(Chelyabinsk);
            Assert.IsTrue(e.Airburst);
            Assert.That(e.EnergyKt, Is.InRange(300.0, 700.0), "about half a megatonne");
            Assert.That(e.BurstAltitudeM, Is.InRange(20_000.0, 45_000.0));
            MeteorCrater c = MeteorPhysics.Crater(Chelyabinsk, e);
            Assert.IsTrue(c.None, "no crater from an airburst");
            Assert.AreEqual(MeteorDamage.Windows, MeteorPhysics.Damage(e, c, 0));
            Assert.That(MeteorPhysics.RadiusOf(e, c, MeteorDamage.Windows), Is.GreaterThan(10_000.0), "windows broken over a wide area");
            Assert.AreEqual(0.0, MeteorPhysics.RadiusOf(e, c, MeteorDamage.Moderate));
            Assert.AreEqual(0.0, MeteorPhysics.FireRadius(e), "no fires");
        }

        [Test]
        public void ATunguskaSizedBodyBurstsLowAndFlattensKilometresButLeavesNoCrater()
        {
            MeteorEntry e = MeteorPhysics.Entry(Tunguska);
            Assert.IsTrue(e.Airburst);
            Assert.That(e.BurstAltitudeM, Is.InRange(4_000.0, 12_000.0));
            MeteorCrater c = MeteorPhysics.Crater(Tunguska, e);
            Assert.IsTrue(c.None);
            Assert.That(MeteorPhysics.RadiusOf(e, c, MeteorDamage.Heavy), Is.InRange(3_000.0, 20_000.0));
        }

        [Test]
        public void AnIronBodyTheSizeOfBarringersReachesTheGroundAndDigsAKilometreCrater()
        {
            MeteorEntry e = MeteorPhysics.Entry(Barringer);
            Assert.IsFalse(e.Airburst);
            Assert.That(e.ImpactSpeedMs, Is.GreaterThan(3_000.0).And.LessThan(12_800.0));
            MeteorCrater c = MeteorPhysics.Crater(Barringer, e);
            Assert.That(c.DiameterM, Is.InRange(800.0, 1_800.0), "Barringer is 1.2 km across");
            Assert.IsFalse(c.Complex);
            Assert.That(c.FloorDepthM, Is.InRange(80.0, 200.0));
            Assert.That(c.RimHeightM, Is.InRange(15.0, 80.0));

            // The shape: the floor at the centre, the rim at the radius, nothing far out.
            Assert.AreEqual(-c.FloorDepthM, c.ShapeAt(0), 1e-6);
            Assert.AreEqual(c.RimHeightM, c.ShapeAt(c.RadiusM), 1e-6);
            Assert.That(c.ShapeAt(c.RadiusM * 2), Is.GreaterThan(0.0).And.LessThan(c.RimHeightM));
            Assert.AreEqual(0.0, c.ShapeAt(c.RadiusM * 3));

            Assert.AreEqual(MeteorDamage.Destroyed, MeteorPhysics.Damage(e, c, c.RadiusM * 0.9), "dug out");
            Assert.That(MeteorPhysics.EjectaM(c, c.RadiusM * 1.2), Is.GreaterThan(MeteorPhysics.BuriedM), "buried under the ejecta next to the rim");
            Assert.That(MeteorPhysics.RadiusOf(e, c, MeteorDamage.Destroyed), Is.GreaterThan(c.RadiusM));
            Assert.That(MeteorPhysics.FireRadius(e), Is.GreaterThan(0.0), "a ground impact this big sets the city on fire");
        }

        [Test]
        public void ALargeBodyMakesAComplexCrater()
        {
            var m = new Meteoroid { DiameterM = 1000f, Kind = MeteoroidKind.Stony, SpeedMs = 17_000f, AngleDeg = 45f };
            MeteorEntry e = MeteorPhysics.Entry(m);
            MeteorCrater c = MeteorPhysics.Crater(m, e);
            Assert.IsFalse(e.Airburst);
            Assert.IsTrue(c.Complex);
            Assert.That(c.DiameterM, Is.GreaterThan(MeteorPhysics.ComplexCraterM));
            Assert.AreEqual(-c.FloorDepthM, c.ShapeAt(c.RadiusM * 0.2), 1e-6, "a flat floor");
        }

        [Test]
        public void DamageFallsWithDistance()
        {
            MeteorEntry e = MeteorPhysics.Entry(Barringer);
            MeteorCrater c = MeteorPhysics.Crater(Barringer, e);
            MeteorDamage last = MeteorDamage.Destroyed;
            for (double r = 0; r < 200_000; r += 500)
            {
                MeteorDamage d = MeteorPhysics.Damage(e, c, r);
                Assert.That(d, Is.LessThanOrEqualTo(last), $"at {r} m");
                last = d;
            }

            Assert.AreEqual(MeteorDamage.None, last);
            Assert.That(MeteorPhysics.RadiusOf(e, c, MeteorDamage.Windows), Is.GreaterThan(MeteorPhysics.RadiusOf(e, c, MeteorDamage.Moderate)));
            Assert.That(MeteorPhysics.RadiusOf(e, c, MeteorDamage.Moderate), Is.GreaterThan(MeteorPhysics.RadiusOf(e, c, MeteorDamage.Heavy)));
        }

        [Test]
        public void SmallBodiesBurstHarmlesslyHighUp()
        {
            var m = MeteorOdds.WithEnergy(MeteorOdds.MinKilotons, MeteoroidKind.Stony, 17_000, 45);
            Assert.That(m.DiameterM, Is.InRange(2f, 5f));
            MeteorEntry e = MeteorPhysics.Entry(m);
            Assert.IsTrue(e.Airburst);
            Assert.AreEqual(MeteorDamage.None, MeteorPhysics.Damage(e, MeteorPhysics.Crater(m, e), 0));
        }

        [Test]
        public void MeteorsAreVeryRareAndBigOnesRarer()
        {
            double map = 20_000.0 * 20_000.0;
            double any = MeteorOdds.YearlyRate(map);
            Assert.That(any, Is.LessThan(1e-4), "under once in ten thousand years over a city's map");
            Assert.That(any, Is.GreaterThan(0.0));
            Assert.That(MeteorOdds.YearlyRate(map, 1000), Is.LessThan(any / 100));
            Assert.AreEqual(2 * any, MeteorOdds.YearlyRate(2 * map), any * 1e-9);
        }

        [Test]
        public void DrawsFollowThePowerLawAndThePhysicalRanges()
        {
            Meteoroid small = MeteorOdds.Draw(0.0, 0.5, 0.5, 0.5);
            Meteoroid big = MeteorOdds.Draw(0.999999, 0.5, 0.5, 0.5);
            Assert.AreEqual(MeteorOdds.MinKilotons, small.EnergyKt, 0.1);
            Assert.That(big.EnergyKt, Is.GreaterThan(small.EnergyKt * 1000));
            Assert.AreEqual(MeteoroidKind.Stony, MeteorOdds.Draw(0.5, 0.1, 0.5, 0.5).Kind);
            Assert.AreEqual(MeteoroidKind.Iron, MeteorOdds.Draw(0.5, 0.92, 0.5, 0.5).Kind);
            Assert.AreEqual(MeteoroidKind.Icy, MeteorOdds.Draw(0.5, 0.97, 0.5, 0.5).Kind);
            for (int i = 0; i <= 10; i++)
            {
                Meteoroid m = MeteorOdds.Draw(0.5, 0.5, i / 10.0, i / 10.0);
                Assert.That(m.SpeedMs, Is.InRange((float)MeteorPhysics.MinSpeedMs, (float)MeteorPhysics.MaxSpeedMs));
                Assert.That(m.AngleDeg, Is.InRange(5f, 90f));
            }

            Assert.AreEqual(45f, MeteorOdds.Draw(0.5, 0.5, 0.5, 0.5).AngleDeg, 0.1f, "the median angle is 45°");
        }

        [Test]
        public void LargerBodiesAreSeenSoonerAndMoreOften()
        {
            Assert.AreEqual(0, MeteorOdds.DetectionPer10000(3));
            Assert.That(MeteorOdds.DetectionPer10000(20), Is.GreaterThan(MeteorOdds.DetectionPer10000(10)));
            Assert.That(MeteorOdds.DetectionPer10000(200), Is.GreaterThan(9_000));
            Assert.That(MeteorOdds.WarningHours(200, 0.5), Is.GreaterThan(MeteorOdds.WarningHours(20, 0.5)));
            Assert.That(MeteorOdds.WarningHours(20, 0.5), Is.GreaterThan(0));
            Assert.That(MeteorOdds.ErrorM(100), Is.GreaterThan(MeteorOdds.ErrorM(1)));
        }

        // ------------------------------------------------------------------ the disaster kind

        static DisasterScheduler Scheduler(uint seed = 7)
        {
            var registry = new DisasterRegistry();
            registry.Register(new MeteorKind());
            return new DisasterScheduler(registry, seed)
            {
                Settings = new DisasterSettings { Natural = false, Frequency = 1, GodMode = true },
                Site = new DisasterSite(0, 0, 20_000, 20_000),
            };
        }

        [Test]
        public void SeverityIsTheEnergyOnALogarithmicScale()
        {
            Assert.AreEqual(0.0, MeteorKind.SeverityOf(MeteorOdds.MinKilotons), 1e-12);
            Assert.AreEqual(1.0, MeteorKind.SeverityOf(MeteorOdds.MaxKilotons), 1e-12);
            Assert.AreEqual(500.0, MeteorKind.KilotonsOf(MeteorKind.SeverityOf(500)), 1e-6);
            Assert.That(MeteorKind.KilotonsOf(0.3), Is.InRange(100.0, 1_000.0), "0.3 is about Chelyabinsk");

            // Drawn severities follow the power law: most are tiny.
            var kind = new MeteorKind();
            var r = new DisasterRandom(12345);
            int small = 0;
            for (int i = 0; i < 1000; i++)
            {
                if (kind.DrawSeverity(ref r) < MeteorKind.SeverityOf(10)) small++;
            }

            Assert.That(small, Is.GreaterThan(800), "nine in ten under ten kilotonnes");
        }

        [Test]
        public void TheKindIsFoundRegisteredAndRateScalesWithTheMap()
        {
            Assert.That(DisasterRegistry.Discover().Exists(k => k is MeteorKind), "found by the registry by itself");
            var kind = new MeteorKind();
            Assert.AreEqual(DisasterIds.Meteor, kind.Id);
            Assert.IsTrue(kind.Hazards.HasFlag(DisasterHazard.Impact));
            Assert.IsFalse(kind.GodModeOnly, "realistic, extremely rare");
            double small = kind.RateAt(new DisasterSite(0, 0, 10_000, 10_000));
            double big = kind.RateAt(new DisasterSite(0, 0, 20_000, 20_000));
            Assert.AreEqual(4 * small, big, small * 1e-9);
            Assert.That(big, Is.LessThan(1e-4));
        }

        [Test]
        public void SmallBodiesAreNeverSeenAndBigOnesMostlyAre()
        {
            Assert.AreEqual(0, new MeteorKind().LeadTimeMs(0.0), "a one-kilotonne body is never seen");
            Assert.That(new MeteorKind().LeadTimeMs(0.7), Is.GreaterThan(DisasterTime.Day));
            int seen = 0;
            for (uint i = 0; i < 200; i++)
            {
                var r = DisasterRandom.For(i, 1, 0, 0);
                MeteorStrike s = MeteorKind.Draw(0.7, DisasterTime.Day, ref r);
                if (s.Seen) seen++;
                var r0 = DisasterRandom.For(i, 1, 0, 0);
                Assert.IsFalse(MeteorKind.Draw(0.7, 0, ref r0).Seen, "no warning phase, no warning");
                Assert.AreEqual(MeteorKind.KilotonsOf(0.7), s.Body.EnergyKt, MeteorKind.KilotonsOf(0.7) * 0.01);
            }

            Assert.That(seen, Is.GreaterThan(180));
        }

        [Test]
        public void ABigMeteorByHandIsComingThenStrikesAndDigsItsCrater()
        {
            DisasterScheduler s = Scheduler();
            var events = new System.Collections.Generic.List<DisasterEventKind>();
            s.Raised += e => events.Add(e.What);
            Disaster d = s.Start(DisasterIds.Meteor, 0.7, new DisasterPlace(5_000, 6_000), DisasterOrigin.ByHand, 0, out string reason);
            Assert.IsNull(reason);
            MeteorStrike m = MeteorKind.Of(d);
            Assert.IsNotNull(m);
            Assert.AreEqual(DisasterPhase.Warning, d.Phase);
            Assert.AreEqual(new MeteorKind().LeadTimeMs(0.7), d.ImpactMs);
            Assert.AreEqual((float)m.DangerRadiusM, d.Place.RadiusM, 1f, "the place reaches as far as the danger");
            Assert.AreEqual(0f, d.IntensityAt(5_000, 6_000, 0), "nothing yet");
            Assert.AreEqual(m.Seen, d.Warned, "seen by the sky surveys, the city is warned at once");

            s.Step(0);
            s.Step(d.ImpactMs);
            Assert.AreEqual(DisasterPhase.Impact, d.Phase);
            Assert.Contains(DisasterEventKind.Impact, events);
            Assert.IsTrue(m.Struck);
            Assert.IsFalse(m.Airburst, "a body hundreds of metres across reaches the ground");
            Assert.That(m.CraterDiameterM, Is.GreaterThan(1_000f));
            Assert.AreEqual(1f, d.IntensityAt(5_000, 6_000, d.ImpactMs), "destroyed at ground zero");
            Assert.AreEqual(0f, d.IntensityAt(5_000 + 1_000_000, 6_000, d.ImpactMs));

            s.Step(d.OverMs);
            Assert.AreEqual(DisasterPhase.Over, d.Phase);
            Assert.Contains(DisasterEventKind.Over, events);
        }

        [Test]
        public void ASmallMeteorStrikesAtOnceUnseen()
        {
            DisasterScheduler s = Scheduler();
            Disaster d = s.Start(DisasterIds.Meteor, 0.0, null, DisasterOrigin.ByHand, 1_000, out _);
            Assert.IsNotNull(d);
            Assert.AreEqual(DisasterPhase.Impact, d.Phase, "no warning phase");
            Assert.IsFalse(MeteorKind.Of(d).Seen);
            Assert.IsFalse(d.Warned);
            Assert.IsTrue(MeteorKind.Of(d).Airburst);
            Assert.IsTrue(new DisasterSite(0, 0, 20_000, 20_000).Contains(d.Place.X, d.Place.Z), "placed on the map");
        }

        [Test]
        public void HitsGetWorseTowardsGroundZeroAndDestroyedBuildingsDoNotBurn()
        {
            var m = new MeteorStrike { Body = Barringer };
            int last = 0;
            for (double r = 100_000; r >= 0; r -= 250)
            {
                MeteorHit h = m.HitAt(r);
                Assert.That(h.SeverityPermille, Is.GreaterThanOrEqualTo(last), $"at {r} m");
                last = h.SeverityPermille;
                if (h.Damage == MeteorDamage.Destroyed) Assert.IsFalse(h.Ignites);
            }

            Assert.AreEqual(1000, last);
            Assert.AreEqual(MeteorPhysics.DeathsPer10000(MeteorDamage.Destroyed), m.HitAt(0).DeathsPer10000);
            (double px, double pz) = m.PredictedAt(0, 0, 100);
            Assert.That(Math.Sqrt(px * px + pz * pz), Is.LessThan(MeteorOdds.ErrorM(100)), "the true point is in the predicted circle");
        }

        [Test]
        public void AMeteorSavesWithTheScheduler()
        {
            DisasterScheduler s = Scheduler();
            Disaster d = s.Start(DisasterIds.Meteor, 0.7, new DisasterPlace(1_000, 2_000), DisasterOrigin.ByHand, 0, out _);
            MeteorStrike m = MeteorKind.Of(d);
            m.EvacuationZoneId = 4;
            m.Fires = 3;
            m.Announced = true;

            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) s.Write(w);
            stream.Position = 0;
            DisasterScheduler back = Scheduler();
            using (var r = new BinaryReader(stream)) back.Read(r);

            MeteorStrike b = MeteorKind.Of(back.Get(d.Id));
            Assert.IsNotNull(b);
            Assert.AreEqual(m.Body.DiameterM, b.Body.DiameterM);
            Assert.AreEqual(m.Body.Kind, b.Body.Kind);
            Assert.AreEqual(m.Body.SpeedMs, b.Body.SpeedMs);
            Assert.AreEqual(m.Body.AngleDeg, b.Body.AngleDeg);
            Assert.AreEqual(m.Seen, b.Seen);
            Assert.AreEqual(m.AimDx, b.AimDx);
            Assert.AreEqual(4, b.EvacuationZoneId);
            Assert.AreEqual(3, b.Fires);
            Assert.IsTrue(b.Announced);
            Assert.IsFalse(b.Applied);
        }
    }
}
