using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>Volcanic eruptions, the pure part (issue #354, docs/design/DISASTERS.md "Volcanic eruption").</summary>
    public class VolcanoTests
    {
        const long Day = DisasterTime.Day, Hour = DisasterTime.Hour;

        // ------------------------------------------------------------------ the scale

        [Test]
        public void SeveritiesMapToSizesAtTheirRealSharesAndBack()
        {
            Assert.AreEqual(0, VolcanoScale.VeiOf(0));
            Assert.AreEqual(VolcanoScale.MaxVei, VolcanoScale.VeiOf(0.999));
            for (int v = 0; v <= VolcanoScale.MaxVei; v++)
            {
                Assert.AreEqual(v, VolcanoScale.VeiOf(VolcanoScale.SeverityOf(v)), "VEI " + v);
            }

            // VEI 2 is the commonest, VEI 4 rare.
            Assert.Greater(VolcanoScale.Share(2), VolcanoScale.Share(4) * 5);
        }

        [Test]
        public void BiggerEruptionsWarnLongerThrowAshFartherAndNeedAWiderZone()
        {
            for (int v = 1; v <= VolcanoScale.MaxVei; v++)
            {
                Assert.GreaterOrEqual(VolcanoScale.UnrestDays(v), VolcanoScale.UnrestDays(v - 1));
                Assert.Greater(VolcanoScale.ColumnKm(v), VolcanoScale.ColumnKm(v - 1));
                Assert.Greater(VolcanoScale.AshReachKm(v), VolcanoScale.AshReachKm(v - 1));
                Assert.Greater(VolcanoScale.EvacuationKm(v), VolcanoScale.EvacuationKm(v - 1));
            }

            Assert.IsFalse(VolcanoScale.ClosesAirspace(2));
            Assert.IsTrue(VolcanoScale.ClosesAirspace(4), "Eyjafjallajökull 2010");
        }

        // ------------------------------------------------------------------ lava

        /// <summary>Ground falling 10 % to the east (x), level north to south.</summary>
        static float EastSlope(float x, float z) => 500f - 0.1f * x;

        [Test]
        public void LavaRunsDownhill()
        {
            var lava = new LavaField(0f, 0f, EastSlope);
            lava.Step(2 * 86_400, 8);
            float east = lava.ThicknessAt(400f, 0f), west = lava.ThicknessAt(-400f, 0f);
            Assert.Greater(east, 0.5f, "lava has run 400 m downhill");
            Assert.AreEqual(0f, west, 1e-4f, "and none uphill");
            Assert.Greater(lava.MaxI - lava.VentI, lava.VentI - lava.MinI);
        }

        [Test]
        public void LavaIsKeptWhilePouredFlowedAndSet()
        {
            var lava = new LavaField(0f, 0f, EastSlope);
            lava.Step(86_400, 6);
            double onField = 0;
            for (int j = 0; j < LavaField.Size; j++)
            {
                for (int i = 0; i < LavaField.Size; i++) onField += lava.ThicknessOf(i, j);
            }

            onField *= LavaField.CellM * LavaField.CellM;
            Assert.AreEqual(6 * 86_400.0, lava.PouredM3, 1.0);
            Assert.AreEqual(lava.PouredM3, onField, lava.PouredM3 * 1e-3, "no lava made or lost");
        }

        [Test]
        public void LavaOnFlatGroundSpreadsEvenlyAndSetsOnceTheVentStops()
        {
            var lava = new LavaField(1000f, 2000f, (x, z) => 100f);
            lava.Step(86_400, 5);
            float r = 150f;
            float n = lava.ThicknessAt(1000f, 2000f + r), s = lava.ThicknessAt(1000f, 2000f - r);
            float e = lava.ThicknessAt(1000f + r, 2000f), w = lava.ThicknessAt(1000f - r, 2000f);
            Assert.Greater(n, 0f);
            Assert.AreEqual(n, s, n * 0.2f);
            Assert.AreEqual(e, w, e * 0.2f);
            Assert.GreaterOrEqual(lava.ThicknessAt(1000f, 2000f), LavaField.YieldM, "the vent stands on its own flow");

            double moltenBefore = lava.MoltenM3;
            lava.Step(20 * 86_400, 0);
            Assert.Less(lava.MoltenM3, moltenBefore * 0.05, "three weeks after, the flow has set");
        }

        [Test]
        public void LavaBuriesWhatItCoversOnce()
        {
            var lava = new LavaField(0f, 0f, EastSlope);
            lava.Step(86_400, 8);
            List<int> buried = lava.TakeNewlyBuried();
            Assert.Greater(buried.Count, 0);
            Assert.That(buried, Has.Member(lava.VentJ * LavaField.Size + lava.VentI));
            Assert.IsTrue(lava.BuriedAt(lava.VentX, lava.VentZ));
            Assert.AreEqual(0, lava.TakeNewlyBuried().Count, "taken once");
            lava.Step(3600, 8);
            foreach (int k in lava.TakeNewlyBuried()) Assert.That(buried, Has.No.Member(k));
        }

        [Test]
        public void LavaIsTheSameOnEveryRunAndAfterASave()
        {
            var a = new LavaField(0f, 0f, EastSlope);
            var b = new LavaField(0f, 0f, EastSlope);
            a.Step(12 * 3600, 7);
            b.Step(12 * 3600, 7);

            LavaField c;
            using (var ms = new MemoryStream())
            {
                using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) b.Write(w);
                ms.Position = 0;
                using var r = new BinaryReader(ms);
                c = LavaField.Read(r);
            }

            a.Step(12 * 3600, 7);
            c.Step(12 * 3600, 7);
            for (int j = 0; j < LavaField.Size; j++)
            {
                for (int i = 0; i < LavaField.Size; i++)
                {
                    Assert.AreEqual(a.ThicknessOf(i, j), c.ThicknessOf(i, j), 0f);
                    Assert.AreEqual(a.MoltenOf(i, j), c.MoltenOf(i, j), 0f);
                }
            }

            Assert.AreEqual(a.PouredM3, c.PouredM3);
        }

        // ------------------------------------------------------------------ ash

        [Test]
        public void AshFallsDownwindAndThinsWithDistance()
        {
            // Wind from the west: the ash goes east.
            Core.Air.AirPollution.Downwind(270f, out float wx, out float wz);
            Assert.AreEqual(1f, wx, 1e-4f);
            float near = VolcanicAsh.FallMmH(3, 1f, 2_000f, 0f, wx, wz, 8f);
            float far = VolcanicAsh.FallMmH(3, 1f, 10_000f, 0f, wx, wz, 8f);
            float upwind = VolcanicAsh.FallMmH(3, 1f, -10_000f, 0f, wx, wz, 8f);
            float side = VolcanicAsh.FallMmH(3, 1f, 10_000f, 8_000f, wx, wz, 8f);
            Assert.Greater(near, far);
            Assert.Greater(far, 0f);
            Assert.Greater(far, upwind * 10f);
            Assert.Greater(far, side);
            Assert.AreEqual(0f, VolcanicAsh.FallMmH(3, 1f, 200_000f, 0f, wx, wz, 8f), "nothing past its reach");
            Assert.AreEqual(0f, VolcanicAsh.FallMmH(3, 0f, 2_000f, 0f, wx, wz, 8f), "nothing once it has stopped");
            Assert.Greater(VolcanicAsh.FallMmH(4, 1f, 2_000f, 0f, wx, wz, 8f), VolcanicAsh.FallMmH(1, 1f, 2_000f, 0f, wx, wz, 8f));
        }

        static NumberLayer Layer(string name, float cell) =>
            new NumberLayerSet(-20_000f, -20_000f, 40_000f, 40_000f, 16f).GetOrCreateMetres(name, NumberLayerKind.Saved, cell, 0f, 0f, 5_000f, 0.001f);

        [Test]
        public void AnHourOfAshLiesOnTheGroundAndFillsTheAir()
        {
            NumberLayer deposit = Layer(VolcanicAsh.LayerName, VolcanicAsh.CellMetres);
            NumberLayer air = Layer("air", 32f);
            double m3 = VolcanicAsh.Fall(deposit, air, 0f, 0f, 3, 1f, 270f, 8f);
            Assert.Greater(m3, 0);
            float east = deposit.Sample(3_000f, 0f), west = deposit.Sample(-3_000f, 0f);
            Assert.Greater(east, west);
            Assert.AreEqual(VolcanicAsh.FallMmH(3, 1f, 3_000f, 0f, 1f, 0f, 8f), east, east * 0.2f);
            Assert.Greater(air.Sample(3_000f, 0f), 100f, "ash fall is heavy pollution");

            // The air is raised to the ash's level, not added to again.
            float before = air.Sample(3_000f, 0f);
            VolcanicAsh.Fall(null, air, 0f, 0f, 3, 1f, 270f, 8f);
            Assert.AreEqual(before, air.Sample(3_000f, 0f), 1e-3f);
        }

        [Test]
        public void AshShutsAirportsAndBringsRoofsDown()
        {
            Assert.IsFalse(VolcanicAsh.AirportShut(0f, 0f, false));
            Assert.IsTrue(VolcanicAsh.AirportShut(0.01f, 0f, false), "ash in the air");
            Assert.IsTrue(VolcanicAsh.AirportShut(0f, 2f, false), "ash on the runway");
            Assert.IsTrue(VolcanicAsh.AirportShut(0f, 0f, true), "the airspace shut");

            Assert.AreEqual(0, VolcanicAsh.RoofDamage(50f));
            Assert.AreEqual(VolcanicAsh.RoofDamagePermille, VolcanicAsh.RoofDamage(150f));
            Assert.AreEqual(1000, VolcanicAsh.RoofDamage(400f));
        }

        // ------------------------------------------------------------------ the eruption

        [Test]
        public void AnEruptionRaisesTheAlertThenErupts_WanesAndEnds()
        {
            VolcanoEruption e = VolcanoEruption.Plan(2, 0f, 0f, 0, 7 * Day, 16 * Day);
            var seen = new List<VolcanoEvent>();
            for (long t = 0; t <= 17 * Day; t += Hour)
            {
                e.Step(t, t == 0 ? 0 : Hour, EastSlope);
                seen.AddRange(e.TakeEvents());
            }

            var alerts = new List<VolcanoAlert>();
            var kinds = new List<VolcanoEventKind>();
            foreach (VolcanoEvent ev in seen)
            {
                kinds.Add(ev.Kind);
                if (ev.Kind == VolcanoEventKind.AlertRaised) alerts.Add(ev.Alert);
            }

            CollectionAssert.AreEqual(new[] { VolcanoAlert.Advisory, VolcanoAlert.Watch, VolcanoAlert.Warning }, alerts);
            Assert.Less(kinds.IndexOf(VolcanoEventKind.AlertRaised), kinds.IndexOf(VolcanoEventKind.EruptionBegan));
            Assert.Less(kinds.IndexOf(VolcanoEventKind.EruptionBegan), kinds.IndexOf(VolcanoEventKind.Waning));
            Assert.Less(kinds.IndexOf(VolcanoEventKind.Waning), kinds.IndexOf(VolcanoEventKind.EruptionEnded));
            Assert.AreEqual(VolcanoStage.Ended, e.Stage);
            Assert.IsNotNull(e.Lava);
            Assert.Greater(e.Lava.PouredM3, 0);

            Assert.AreEqual(0f, e.StrengthAt(6 * Day));
            Assert.AreEqual(1f, e.StrengthAt(8 * Day));
            Assert.That(e.StrengthAt(15 * Day), Is.InRange(0.01f, 0.99f), "waning");
            Assert.AreEqual(0f, e.StrengthAt(16 * Day));
        }

        [Test]
        public void TheZoneIsDangerousWhileItEruptsAndLavaIsDeadly()
        {
            VolcanoEruption e = VolcanoEruption.Plan(3, 0f, 0f, 0, Day, 10 * Day);
            Assert.AreEqual(0f, e.IntensityAt(100f, 0f, 0), "unrest: the zone is the radius, nothing strikes yet");
            e.Step(2 * Day, 2 * Day, EastSlope);
            Assert.Greater(e.IntensityAt(1_000f, 0f, 2 * Day), 0f);
            Assert.AreEqual(1f, e.IntensityAt(e.VentX, e.VentZ, 2 * Day), "on the lava");
            Assert.AreEqual(0f, e.IntensityAt(0f, 40_000f, 2 * Day), "far off, across the wind");
        }

        [Test]
        public void AnEruptionIsSavedWithItsLavaAndCarriesOnTheSame()
        {
            VolcanoEruption a = VolcanoEruption.Plan(1, 50f, -50f, 0, Day, 5 * Day);
            a.Step(2 * Day, 2 * Day, EastSlope);
            a.AshHits[42UL] = VolcanicAsh.RoofDamagePermille;
            a.BuildingsBuried = 3;
            a.WindFrom = 90f;

            VolcanoEruption b;
            using (var ms = new MemoryStream())
            {
                using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) a.Write(w);
                ms.Position = 0;
                using var r = new BinaryReader(ms);
                b = VolcanoEruption.Read(r);
            }

            Assert.AreEqual(a.Vei, b.Vei);
            Assert.AreEqual(a.Stage, b.Stage);
            Assert.AreEqual(a.Alert, b.Alert);
            Assert.AreEqual(3, b.BuildingsBuried);
            Assert.AreEqual(90f, b.WindFrom);
            Assert.AreEqual(VolcanicAsh.RoofDamagePermille, b.AshHits[42UL]);
            a.Step(3 * Day, Day, EastSlope);
            b.Step(3 * Day, Day, EastSlope);
            Assert.AreEqual(a.Lava.PouredM3, b.Lava.PouredM3);
            Assert.AreEqual(a.Lava.ThicknessAt(300f, -50f), b.Lava.ThicknessAt(300f, -50f), 0f);
        }

        [Test]
        public void EndedEarlyItStopsErupting()
        {
            VolcanoEruption e = VolcanoEruption.Plan(2, 0f, 0f, 0, 3 * Day, 12 * Day);
            e.Step(4 * Day, 4 * Day, EastSlope);
            e.Retime(3 * Day, 5 * Day);
            e.Step(5 * Day, Day, EastSlope);
            Assert.AreEqual(VolcanoStage.Ended, e.Stage);
        }

        // ------------------------------------------------------------------ where

        [Test]
        public void VentsAreTheSummitsOfVolcanicGround()
        {
            // A cone 600 m high at (2000, 3000) on volcanic ground within 3 km of it; a higher hill of granite elsewhere.
            Func<float, float, float> height = (x, z) =>
            {
                float dc = (float)Math.Sqrt((x - 2000f) * (x - 2000f) + (z - 3000f) * (z - 3000f));
                float dh = (float)Math.Sqrt((x - 8000f) * (x - 8000f) + (z - 8000f) * (z - 8000f));
                return Math.Max(0f, 600f - dc * 0.25f) + Math.Max(0f, 900f - dh * 0.3f);
            };
            Func<float, float, bool> volcanic = (x, z) => (x - 2000f) * (x - 2000f) + (z - 3000f) * (z - 3000f) < 3000f * 3000f;
            List<DisasterSpot> vents = VolcanoVents.Find(0f, 0f, 10_000f, 10_000f, volcanic, height);
            Assert.AreEqual(1, vents.Count);
            Assert.AreEqual(2000f, vents[0].X, VolcanoVents.StepM);
            Assert.AreEqual(3000f, vents[0].Z, VolcanoVents.StepM);
            Assert.Greater(vents[0].Weight, 100f);

            Assert.AreEqual(0, VolcanoVents.Find(0f, 0f, 10_000f, 10_000f, (x, z) => false, height).Count);
        }

        // ------------------------------------------------------------------ the kind

        [Test]
        public void TheKindIsFoundAndOnlyErupts_WhereThereIsAVolcano()
        {
            Assert.IsInstanceOf<VolcanoKind>(DisasterRegistry.Default.Get(DisasterIds.Volcano));
            var kind = new VolcanoKind();
            Assert.IsFalse(kind.AllowedAt(new DisasterSite(0f, 0f, 1000f, 1000f)));
            var site = new DisasterSite(0f, 0f, 10_000f, 10_000f);
            site.Add(DisasterFeatures.Volcano, 2000f, 3000f, 500f);
            Assert.IsTrue(kind.AllowedAt(site));
            Assert.Greater(kind.RateAt(site), 0);
            Assert.IsTrue((kind.Hazards & DisasterHazard.Ash) != 0);
        }

        [Test]
        public void TheSchedulerStartsAnEruptionAtTheVentWithTheUnrestAsItsWarning()
        {
            var registry = new DisasterRegistry();
            registry.Register(new VolcanoKind());
            var scheduler = new DisasterScheduler(registry, 7);
            scheduler.Site = new DisasterSite(0f, 0f, 10_000f, 10_000f);
            scheduler.Site.Add(DisasterFeatures.Volcano, 2000f, 3000f, 500f);
            double severity = VolcanoScale.SeverityOf(3);
            Disaster d = scheduler.Start(DisasterIds.Volcano, severity, null, DisasterOrigin.ByHand, 10 * Day, out string reason);
            Assert.IsNotNull(d, reason);
            VolcanoEruption e = VolcanoKind.EruptionOf(d);
            Assert.IsNotNull(e);
            Assert.AreEqual(3, e.Vei);
            Assert.AreEqual(2000f, e.VentX);
            Assert.AreEqual(3000f, e.VentZ);
            Assert.AreEqual(DisasterPhase.Warning, d.Phase);
            Assert.AreEqual((long)(VolcanoScale.UnrestDays(3) * Day), d.ImpactMs - d.ScheduledMs);
            Assert.AreEqual(d.ImpactMs, e.EruptsMs);
            Assert.AreEqual(d.AftermathMs, e.EndsMs);
            Assert.AreEqual(VolcanoScale.EvacuationKm(3) * 1000, d.RadiusM, 1.0);

            // Saved and loaded with the scheduler, the eruption comes back.
            e.Step(d.ImpactMs + Hour, d.ImpactMs + Hour - e.UnrestMs, EastSlope);
            var loaded = new DisasterScheduler(registry, 7);
            using (var ms = new MemoryStream())
            {
                using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) scheduler.Write(w);
                ms.Position = 0;
                using var r = new BinaryReader(ms);
                loaded.Read(r);
            }

            VolcanoEruption back = VolcanoKind.EruptionOf(loaded.Get(d.Id));
            Assert.IsNotNull(back);
            Assert.AreEqual(VolcanoStage.Erupting, back.Stage);
            Assert.IsNotNull(back.Lava);
            Assert.AreEqual(e.Lava.PouredM3, back.Lava.PouredM3);
        }
    }
}
