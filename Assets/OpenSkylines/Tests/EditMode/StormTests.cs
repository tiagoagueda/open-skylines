using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Forestry;
using OpenSkylines.Core.Sky;

namespace OpenSkylines.Tests.EditMode
{
    /// <summary>Storms and thunderstorms (issue #348): warnings, damage curves, downed lines and their repair.</summary>
    public class StormTests
    {
        [Test]
        public void WarningsFollowTheGusts()
        {
            Assert.AreEqual(StormWarningLevel.None, StormRules.WarningFor(15f));
            Assert.AreEqual(StormWarningLevel.Yellow, StormRules.WarningFor(20f));
            Assert.AreEqual(StormWarningLevel.Orange, StormRules.WarningFor(30f));
            Assert.AreEqual(StormWarningLevel.Red, StormRules.WarningFor(40f));
        }

        [Test]
        public void SeverityMakesStrongerAndLongerStorms()
        {
            Assert.Less(StormRules.PeakGustMs(StormType.Windstorm, 0.1), StormRules.PeakGustMs(StormType.Windstorm, 0.9));
            Assert.Less(StormRules.Hours(StormType.Thunderstorm, 1), StormRules.Hours(StormType.Windstorm, 0));
            Assert.Greater(StormRules.StrikesPerHour(StormType.Thunderstorm, 0.5), StormRules.StrikesPerHour(StormType.Windstorm, 0.5));
        }

        [Test]
        public void GustRisesToItsPeakAndEasesOff()
        {
            const float peak = 40f;
            const int hours = 12;
            float max = 0f;
            for (int h = 0; h < hours; h++)
            {
                float g = StormRules.GustAtHour(peak, h, hours);
                Assert.GreaterOrEqual(g, peak * 0.6f - 0.01f);
                Assert.LessOrEqual(g, peak + 0.01f);
                max = System.Math.Max(max, g);
            }

            Assert.Greater(max, peak * 0.95f);
            Assert.Greater(StormRules.GustAtHour(peak, 4, hours), StormRules.GustAtHour(peak, 11, hours));
            Assert.AreEqual(0f, StormRules.GustAtHour(peak, hours, hours));
        }

        [Test]
        public void LinesComeDownOnlyInStrongGusts()
        {
            Assert.AreEqual(0, StormRules.LineFaultPerMillion(19f, 150, 1000f, 0f, false));
            int pole30 = StormRules.LineFaultPerMillion(30f, 150, 1000f, 0f, false);
            int pole40 = StormRules.LineFaultPerMillion(40f, 150, 1000f, 0f, false);
            Assert.Greater(pole30, 0);
            Assert.Greater(pole40, pole30 * 4);

            // Pylons stand up to much more.
            Assert.AreEqual(0, StormRules.LineFaultPerMillion(30f, 1500, 1000f, 0f, false));
            Assert.Less(StormRules.LineFaultPerMillion(40f, 1500, 1000f, 0f, false), pole40);
        }

        [Test]
        public void TreesBringLinesDownAndTrimmingHelps()
        {
            int open = StormRules.LineFaultPerMillion(32f, 150, 1000f, 0f, false);
            int wooded = StormRules.LineFaultPerMillion(32f, 150, 1000f, 0.5f, false);
            int trimmed = StormRules.LineFaultPerMillion(32f, 150, 1000f, 0.5f, true);
            Assert.Greater(wooded, open);
            Assert.Less(trimmed, wooded);
            Assert.Greater(trimmed, open);
        }

        [Test]
        public void LightAndWornBuildingsSufferFirst()
        {
            Assert.AreEqual(0, StormRules.BuildingDamagePerMillion(20f, WindConstruction.House, 1000));
            int light = StormRules.BuildingDamagePerMillion(30f, WindConstruction.Light, 1000);
            int house = StormRules.BuildingDamagePerMillion(30f, WindConstruction.House, 1000);
            int frame = StormRules.BuildingDamagePerMillion(30f, WindConstruction.Engineered, 1000);
            Assert.Greater(light, house);
            Assert.Greater(house, frame);
            Assert.Greater(StormRules.BuildingDamagePerMillion(30f, WindConstruction.House, 300), house);

            int small = StormRules.BuildingDamagePermille(27f, WindConstruction.House, 0.5);
            int big = StormRules.BuildingDamagePermille(45f, WindConstruction.House, 0.5);
            Assert.Greater(small, 0);
            Assert.Greater(big, small);
            Assert.LessOrEqual(StormRules.BuildingDamagePermille(80f, WindConstruction.House, 1), 300);
        }

        [Test]
        public void TallerBuildingsFeelMoreWind()
        {
            Assert.AreEqual(30f, StormRules.GustAtRoof(30f, 2), 0.01f);
            Assert.Greater(StormRules.GustAtRoof(30f, 20), 40f);
        }

        [Test]
        public void LightningFindsTallUnprotectedBuildings()
        {
            const double map = 100e6; // 10 km by 10 km
            Assert.AreEqual(0, StormRules.LightningFirePerMillion(0, map, 10, 2));
            int house = StormRules.LightningFirePerMillion(30, map, 6, 2);
            int block = StormRules.LightningFirePerMillion(30, map, 12, 8);
            Assert.Greater(house, 0);
            Assert.Greater(block, house);
            Assert.AreEqual(0, StormRules.LightningFirePerMillion(30, map, 15, StormRules.ProtectedFromFloors));
        }

        [Test]
        public void ConifersAreThrownBeforeBroadleaves()
        {
            Assert.AreEqual(0, StormRules.WindthrowShare(23f, true));
            Assert.Greater(StormRules.WindthrowShare(30f, true), StormRules.WindthrowShare(30f, false));
            Assert.LessOrEqual(StormRules.WindthrowShare(80f, true), 0.25);
        }

        [Test]
        public void WindthrowThinsTheStands()
        {
            var stands = new ForestStands(0f, 0f, 256f, 256f);
            Assert.True(stands.Sync((x, z) => ForestStands.LandNatural, (x, z) => 0.8f, null));
            stands.Totals(out _, out double before, out _);
            Assert.Greater(before, 0);
            double thrown = stands.Windthrow(k => k == TreeKind.Conifer ? 0.1 : 0.05);
            stands.Totals(out _, out double after, out _);
            Assert.Greater(thrown, 0);
            Assert.AreEqual(before - thrown, after, before * 1e-4);
            Assert.AreEqual(0, stands.FelledTonnes);
        }

        [Test]
        public void RatesFollowTheClimate()
        {
            Assert.AreEqual(1.0, StormRules.ThunderstormsPerYear(20), 1e-9);
            Assert.Greater(StormRules.WindstormsPerYear(5), StormRules.WindstormsPerYear(3));
            Assert.AreEqual(0, StormRules.WindstormsPerYear(double.NaN));
        }

        [Test]
        public void CrewsMendHighVoltageFirstAndWaitForTheWindToDrop()
        {
            var lines = new StormLines();
            Assert.True(lines.BringDown(7, 150, 10));
            Assert.True(lines.BringDown(3, 4000, 11));
            Assert.False(lines.BringDown(7, 150, 12));
            Assert.AreEqual(3UL, lines.Down[0].Line);
            Assert.True(lines.IsDown(7));

            // Still blowing: nobody works.
            Assert.IsEmpty(lines.RepairHour(30f, true));
            Assert.AreEqual(StormRules.RepairCrewHours(150), lines.Down[1].CrewHoursLeft);

            // Two crews: both on the pylon line (it takes up to four), none left for the pole line.
            lines.RepairHour(5f, false);
            Assert.AreEqual(StormRules.RepairCrewHours(4000) - 2, lines.Down[0].CrewHoursLeft);
            Assert.AreEqual(StormRules.RepairCrewHours(150), lines.Down[1].CrewHoursLeft);

            int hours = 0;
            while (lines.Count > 0 && hours < 1000)
            {
                lines.RepairHour(5f, false);
                hours++;
            }

            Assert.AreEqual(0, lines.Count);
            Assert.AreEqual(2, lines.Mended);
            Assert.False(lines.IsDown(7));
        }

        [Test]
        public void StandbyCrewsMendFaster()
        {
            long HoursToMend(bool standby)
            {
                var lines = new StormLines();
                lines.Readiness.StandbyCrews = standby;
                for (ulong i = 1; i <= 20; i++) lines.BringDown(i, 150, 0);
                long h = 0;
                while (lines.Count > 0 && h < 10_000)
                {
                    lines.RepairHour(0f, true);
                    h++;
                }

                return h;
            }

            Assert.Less(HoursToMend(true), HoursToMend(false));
        }

        [Test]
        public void StormLinesAndRecordsRoundTrip()
        {
            var lines = new StormLines();
            lines.Readiness = new StormReadiness { TrimmedLines = true, StandbyCrews = true };
            lines.BringDown(5, 150, 100);
            lines.BringDown(9, 2200, 101);
            lines.RepairHour(0f, true);
            var record = new StormRecord
            {
                Type = StormType.Windstorm, PeakGustMs = 38f, Hours = 14, FromDegrees = 240f, Warning = StormWarningLevel.Red, WarnedInTime = true,
                LastHour = 1234, LinesDown = 2, BuildingsDamaged = 30, Fires = 1, TreesDownM3 = 456.5, SurgeStarted = true,
            };

            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, true))
            {
                lines.Write(w);
                record.Write(w);
            }

            ms.Position = 0;
            using var r = new BinaryReader(ms);
            var back = new StormLines();
            back.Read(r);
            StormRecord rec = StormRecord.Read(r);

            Assert.True(back.Readiness.TrimmedLines && back.Readiness.StandbyCrews);
            Assert.AreEqual(lines.Count, back.Count);
            for (int i = 0; i < lines.Count; i++)
            {
                Assert.AreEqual(lines.Down[i].Line, back.Down[i].Line);
                Assert.AreEqual(lines.Down[i].CrewHoursLeft, back.Down[i].CrewHoursLeft);
            }

            Assert.AreEqual(lines.ExtraCrewHours, back.ExtraCrewHours);
            Assert.AreEqual(StormType.Windstorm, rec.Type);
            Assert.AreEqual(38f, rec.PeakGustMs);
            Assert.AreEqual(14, rec.Hours);
            Assert.AreEqual(StormWarningLevel.Red, rec.Warning);
            Assert.True(rec.WarnedInTime && rec.SurgeStarted && !rec.TornadoStarted);
            Assert.AreEqual(456.5, rec.TreesDownM3);
            Assert.AreEqual(1234, rec.LastHour);
        }

        static Climate Lisbon()
        {
            var c = new Climate();
            for (int m = 0; m < 12; m++)
            {
                c.ThunderDays[m] = m >= 4 && m <= 9 ? 2f : 0.3f;
                c.WindSpeed[m] = m <= 2 || m >= 10 ? 5.5f : 3.5f;
                c.WindFrom[m] = 300f;
            }

            return c;
        }

        const long January2027 = 1_798_761_600_000L;   // 1 January 2027, 00:00
        const long July2027 = 1_814_400_000_000L;      // 1 July 2027, 00:00

        [Test]
        public void TheKindIsRegisteredAndRatedFromTheClimate()
        {
            Assert.IsNotNull(DisasterRegistry.Default.Get(DisasterIds.Storm));
            Assert.IsInstanceOf<StormKind>(DisasterRegistry.Default.Get(DisasterIds.Storm));
            Climate c = Lisbon();
            Assert.Greater(StormKind.RateFor(c), 0.5);
            Assert.AreEqual(0, StormKind.RateFor(null));
            Assert.Greater(StormKind.ThunderShare(c, 6), 0.5);
            Assert.Less(StormKind.ThunderShare(c, 0), 0.5);
        }

        static Disaster StartStorm(long at, double severity, DisasterOrigin origin)
        {
            var registry = new DisasterRegistry();
            registry.Register(new StormKind());
            var scheduler = new DisasterScheduler(registry, 42) { Site = new DisasterSite(-5000, -5000, 5000, 5000) };
            StormKind.TestClimate = Lisbon();
            try
            {
                return scheduler.Start(DisasterIds.Storm, severity, null, origin, at, out _);
            }
            finally
            {
                StormKind.TestClimate = null;
            }
        }

        [Test]
        public void AStormIsForecastAndBlowsForItsHours()
        {
            Disaster d = StartStorm(January2027, 0.8, DisasterOrigin.Natural);
            Assert.IsNotNull(d);
            var r = d.Data as StormRecord;
            Assert.IsNotNull(r);
            Assert.AreEqual(DisasterPhase.Warning, d.Phase);
            long lead = d.ImpactMs - d.ScheduledMs;
            Assert.AreEqual(r.Type == StormType.Windstorm ? StormRules.WindstormLeadMs : StormRules.ThunderstormLeadMs, lead);
            Assert.AreEqual(r.Hours * DisasterTime.Hour, d.AftermathMs - d.ImpactMs);
            Assert.AreEqual(StormRules.PeakGustMs(r.Type, 0.8), r.PeakGustMs);
            Assert.AreEqual(StormRules.WarningFor(r.PeakGustMs), r.Warning);
            Assert.AreEqual(300f, r.FromDegrees);

            Assert.AreEqual(0f, StormKind.GustNow(d, d.ImpactMs - 1));
            Assert.Greater(StormKind.GustNow(d, d.ImpactMs), 0f);
            Assert.AreEqual(0f, StormKind.GustNow(d, d.AftermathMs));
        }

        [Test]
        public void ByHandItStrikesWithinTheHour()
        {
            Disaster d = StartStorm(July2027, 0.5, DisasterOrigin.ByHand);
            Assert.AreEqual(DisasterTime.Hour, d.ImpactMs - d.ScheduledMs);
        }

        [Test]
        public void TheSameSeedDrawsTheSameStorm()
        {
            Disaster a = StartStorm(July2027, 0.3, DisasterOrigin.Natural);
            Disaster b = StartStorm(July2027, 0.3, DisasterOrigin.Natural);
            Assert.AreEqual(((StormRecord)a.Data).Type, ((StormRecord)b.Data).Type);
            Assert.AreEqual(a.ImpactMs, b.ImpactMs);
        }

        [NotDiscovered]
        sealed class FakeSurge : DisasterKind
        {
            public override string Id => DisasterIds.CoastalFlood;
            public override string Name => "Surge";
            public override IReadOnlyList<string> Needs => new[] { DisasterFeatures.Coast };
        }

        [Test]
        public void AStrongWindstormOnACoastRaisesASurge()
        {
            var registry = new DisasterRegistry();
            registry.Register(new StormKind());
            registry.Register(new FakeSurge());
            var site = new DisasterSite(-5000, -5000, 5000, 5000);
            site.Add(DisasterFeatures.Coast, 4000, 0);
            var scheduler = new DisasterScheduler(registry, 7) { Site = site };
            StormKind.TestClimate = Lisbon();
            int windstorms = 0;
            try
            {
                // Winter: mostly windstorms; severity 1 gusts to 48 m/s.
                for (int i = 0; i < 20; i++)
                {
                    Disaster d = scheduler.Start(DisasterIds.Storm, 1.0, null, DisasterOrigin.Natural, January2027 + i * DisasterTime.Day, out _);
                    var r = (StormRecord)d.Data;
                    if (r.Type != StormType.Windstorm) continue;
                    windstorms++;
                    Assert.True(r.SurgeStarted);
                }
            }
            finally
            {
                StormKind.TestClimate = null;
            }

            Assert.Greater(windstorms, 0);
            int surges = 0;
            foreach (Disaster d in scheduler.Active)
            {
                if (d.KindId != DisasterIds.CoastalFlood) continue;
                surges++;
                Assert.AreEqual(DisasterOrigin.Chained, d.Origin);
                Assert.AreEqual(StormKind.SurgeSeverityShare, d.Severity, 1e-9);
            }

            Assert.AreEqual(windstorms, surges);
        }

        [Test]
        public void TheRecordSurvivesTheKindsDataBlock()
        {
            Disaster d = StartStorm(January2027, 0.6, DisasterOrigin.Natural);
            ((StormRecord)d.Data).LinesDown = 12;
            var kind = new StormKind();
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) kind.WriteData(d, w);
            ms.Position = 0;
            var copy = StartStorm(July2027, 0.1, DisasterOrigin.Natural);
            using (var r = new BinaryReader(ms)) kind.ReadData(copy, r, (int)ms.Length);
            Assert.AreEqual(12, ((StormRecord)copy.Data).LinesDown);
            Assert.AreEqual(((StormRecord)d.Data).Type, ((StormRecord)copy.Data).Type);
        }

        [Test]
        public void RollsAreDeterministic()
        {
            Assert.AreEqual(StormLines.Roll(1, 2, 3, 4), StormLines.Roll(1, 2, 3, 4));
            Assert.AreNotEqual(StormLines.Roll(1, 2, 3, 4), StormLines.Roll(1, 2, 4, 4));
        }
    }
}
