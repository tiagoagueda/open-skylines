using System.Collections.Generic;
using System.Numerics;
using NUnit.Framework;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Underground;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Tunnel bores sized from what runs in them, tunnels under rivers and the
    /// sea, and the safety equipment the rules ask for. True scale, metres.
    /// </summary>
    public class TunnelDesignTests
    {
        static readonly TunnelRules Rules = new TunnelRules();

        static RoadTunnelNeeds Road(int lanes, bool oneWay = false) =>
            new RoadTunnelNeeds { Lanes = lanes, OneWay = oneWay, LaneWidth = 3.5f, Clearance = 4.5f };

        static TunnelSection Bored(RoadTunnelNeeds road, TunnelLayout layout = TunnelLayout.Auto, float length = 1000f) =>
            TunnelProfiles.Road(road, TunnelShape.Circular, layout, length, DigClass.Soil, Rules);

        [Test]
        public void ATwoLaneRoadBoreIsAboutElevenMetresInside()
        {
            TunnelSection s = Bored(Road(2));
            Assert.That(s.Bores, Is.EqualTo(1), "one lane each way fits one bore");
            Assert.That(s.InnerWidth, Is.InRange(9.5f, 11.5f));
            Assert.That(s.OuterWidth - s.InnerWidth, Is.InRange(0.8f, 1.4f), "segments and the grouted gap");
            Assert.That(s.CentreAbove, Is.InRange(1f, 3.5f), "the road runs below the centre of a round bore");
        }

        [Test]
        public void AOneLaneRoadBoreIsSmaller()
        {
            TunnelSection one = Bored(Road(1, oneWay: true));
            TunnelSection two = Bored(Road(2));
            Assert.That(one.Bores, Is.EqualTo(1));
            Assert.That(one.InnerWidth, Is.LessThan(two.InnerWidth));
            Assert.That(one.InnerWidth, Is.InRange(7f, 9.5f));
        }

        [Test]
        public void FourLanesGetTwinBoresOfTwoLanes()
        {
            TunnelSection s = Bored(Road(4));
            Assert.That(s.Bores, Is.EqualTo(2));
            Assert.That(s.PerBore, Is.EqualTo(2));
            Assert.That(s.BoreSpacing, Is.EqualTo(s.OuterWidth * 2f).Within(1e-3), "one diameter of soil between them");
            Assert.That(s.BoreOffset(0), Is.EqualTo(-s.BoreOffset(1)));

            TunnelSection rock = TunnelProfiles.Road(Road(4), TunnelShape.Circular, TunnelLayout.Auto, 1000f, DigClass.HardRock, Rules);
            Assert.That(rock.BoreSpacing, Is.LessThan(s.BoreSpacing), "rock stands with a thinner pillar");
        }

        [Test]
        public void ALongTwoWayRoadGetsTwinBores()
        {
            Assert.That(Bored(Road(2), length: 12_000f).Bores, Is.EqualTo(2));
            Assert.That(Bored(Road(2), TunnelLayout.SingleBore, 12_000f).Bores, Is.EqualTo(1));
            Assert.That(Bored(Road(2), TunnelLayout.TwinBore).Bores, Is.EqualTo(2));
            Assert.That(Bored(Road(2, oneWay: true), TunnelLayout.TwinBore).Bores, Is.EqualTo(1), "a one-way road has nothing to split");
        }

        [Test]
        public void AnImmersedTubeIsOneBoxWithACellEachWay()
        {
            TunnelSection box = TunnelProfiles.Road(Road(4), TunnelShape.Box, TunnelLayout.Auto, 1000f, DigClass.Soil, Rules);
            Assert.That(box.Bores, Is.EqualTo(2));
            Assert.That(box.TotalWidth, Is.InRange(24f, 30f));
            Assert.That(box.OuterHeight, Is.InRange(7f, 9f));
        }

        static TunnelSection RailBore(RailKind kind, int tracks, Electrification e = Electrification.Overhead, TunnelLayout layout = TunnelLayout.SingleBore) =>
            TunnelProfiles.Rail(kind, tracks, e, 0, TunnelShape.Circular, layout, 2000f, DigClass.Soil, RailRules.Default(), Rules);

        [Test]
        public void RailBoresLandWhereRealOnesDo()
        {
            Assert.That(RailBore(RailKind.Metro, 1, Electrification.ThirdRail).InnerWidth, Is.InRange(5.0f, 6.3f), "metro single track");
            Assert.That(RailBore(RailKind.Metro, 2, Electrification.ThirdRail).InnerWidth, Is.InRange(8.0f, 10f), "metro double track");
            Assert.That(RailBore(RailKind.Heavy, 2).InnerWidth, Is.InRange(9f, 11.5f), "double-track main line under wire");
            Assert.That(RailBore(RailKind.HighSpeed, 1).InnerWidth, Is.InRange(8f, 9.6f), "a 300 km/h single track needs room for its air");
            Assert.That(RailBore(RailKind.HighSpeed, 1).FreeArea, Is.GreaterThanOrEqualTo(55f - 0.1f));
        }

        [Test]
        public void OverheadWireAndWiderGaugeNeedBiggerBores()
        {
            Assert.That(RailBore(RailKind.Commuter, 1, Electrification.Overhead).InnerWidth,
                Is.GreaterThan(RailBore(RailKind.Commuter, 1, Electrification.None).InnerWidth));
            TunnelSection iberian = TunnelProfiles.Rail(RailKind.Commuter, 2, Electrification.Overhead, RailRules.IberianGaugeMm,
                TunnelShape.Circular, TunnelLayout.SingleBore, 2000f, DigClass.Soil, RailRules.Default(), Rules);
            Assert.That(iberian.InnerWidth, Is.GreaterThan(RailBore(RailKind.Commuter, 2).InnerWidth));
        }

        [Test]
        public void ARailwayPresetsTunnelIsSizedByItsKindWireAndGauge()
        {
            RailRules railRules = RailRules.Default();
            RailCrossSection commuter = RailPresets.Compose(RailKind.Commuter, 2, Electrification.Overhead, railRules);
            TunnelSection bores = TunnelProfiles.Rail(commuter, TunnelShape.Circular, TunnelLayout.SingleBore, 2000f, DigClass.Soil, railRules, Rules);
            TunnelSection expected = TunnelProfiles.Rail(RailKind.Commuter, 2, Electrification.Overhead, commuter.GaugeMm,
                TunnelShape.Circular, TunnelLayout.SingleBore, 2000f, DigClass.Soil, railRules, Rules);
            Assert.That(bores.InnerWidth, Is.EqualTo(expected.InnerWidth));
            Assert.That(bores.CentreAbove, Is.EqualTo(expected.CentreAbove));
            Assert.That(bores.PerBore, Is.EqualTo(2));

            RailCrossSection wired = RailPresets.Compose(RailKind.Commuter, 1, Electrification.Overhead, railRules);
            RailCrossSection unwired = RailPresets.Compose(RailKind.Commuter, 1, Electrification.None, railRules);
            Assert.That(TunnelProfiles.Rail(wired, TunnelShape.Circular, TunnelLayout.SingleBore, 2000f, DigClass.Soil, railRules, Rules).InnerWidth,
                Is.GreaterThan(TunnelProfiles.Rail(unwired, TunnelShape.Circular, TunnelLayout.SingleBore, 2000f, DigClass.Soil, railRules, Rules).InnerWidth),
                "room for the catenary");

            RailCrossSection iberian = RailPresets.Compose(RailKind.Commuter, 2, Electrification.Overhead, railRules, RailRules.IberianGaugeMm);
            Assert.That(TunnelProfiles.Rail(iberian, TunnelShape.Circular, TunnelLayout.SingleBore, 2000f, DigClass.Soil, railRules, Rules).InnerWidth,
                Is.GreaterThan(bores.InnerWidth), "a wider gauge, a wider train");
        }

        [Test]
        public void DoubleTrackSplitsIntoTwinBoresWhenAsked()
        {
            TunnelSection twin = RailBore(RailKind.HighSpeed, 2, layout: TunnelLayout.TwinBore);
            Assert.That(twin.Bores, Is.EqualTo(2));
            Assert.That(twin.PerBore, Is.EqualTo(1));
            TunnelSection auto = TunnelProfiles.Rail(RailKind.HighSpeed, 2, Electrification.Overhead, 0, TunnelShape.Circular,
                TunnelLayout.Auto, 20_000f, DigClass.Soil, RailRules.Default(), Rules);
            Assert.That(auto.Bores, Is.EqualTo(2), "long rail tunnels get a bore per track");
        }

        // ---- under water ---------------------------------------------------

        /// <summary>A river 300 m wide (x 350 to 650) and 8 m deep, the banks at 10 m.</summary>
        static float Bed(float x, float z) => x > 350f && x < 650f ? 2f : 10f;
        static float River(float x, float z) => x > 350f && x < 650f ? 10f : float.NaN;

        static TunnelSection RoadSection(TunnelShape shape, DigClass ground) =>
            TunnelProfiles.Road(Road(4), shape, TunnelLayout.Auto, 1000f, ground, Rules);

        static List<Vector3> Level(float y, float from = 0f, float to = 1000f) =>
            new List<Vector3> { new Vector3(from, y, 0f), new Vector3(to, y, 0f) };

        [Test]
        public void AShallowCrossingUnderARiverIsAnImmersedTube()
        {
            // The road 9 m below the bed under the river: a tube with backfill over it; on land the approaches are dug from the surface.
            List<Vector3> route = Level(-7f, 300f, 700f);
            TunnelDesign d = TunnelDesigner.Design(route, RoadSection, null, false, false, false,
                new Fixed(DigClass.Soil, 3f), Bed, River, null, Rules);
            Assert.That(d.Dig.LengthUnderWater, Is.EqualTo(300f).Within(5f));
            Assert.That(d.Dig.Estimate(DigMethod.CutAndCover).Feasible, Is.False, "nothing is dug from the surface under open water");
            Assert.That(d.Dig.Estimate(DigMethod.ImmersedTube).Feasible, Is.True, d.Dig.Estimate(DigMethod.ImmersedTube).Reason);
            Assert.That(d.Method, Is.EqualTo(DigMethod.ImmersedTube));
            Assert.That(d.Section.Shape, Is.EqualTo(TunnelShape.Box));
        }

        [Test]
        public void ADeepCrossingIsBoredUnderTheBed()
        {
            // 30 m under the bed: too deep to dredge, so a machine bores it, at a premium for the water above.
            List<Vector3> route = Level(-30f, 0f, 1000f);
            TunnelDesign wet = TunnelDesigner.Design(route, RoadSection, null, false, false, false,
                new Fixed(DigClass.Soil, 100f), Bed, River, null, Rules);
            Assert.That(wet.Dig.Estimate(DigMethod.ImmersedTube).Feasible, Is.False);
            Assert.That(wet.Method, Is.EqualTo(DigMethod.TunnelBoring));
            Assert.That(wet.Section.Bores, Is.EqualTo(2));

            TunnelDesign dry = TunnelDesigner.Design(route, RoadSection, DigMethod.TunnelBoring, false, false, false,
                new Fixed(DigClass.Soil, 100f), Bed, null, null, Rules);
            Assert.That(wet.Dig.Estimate(DigMethod.TunnelBoring).CostCents, Is.GreaterThan(dry.Dig.Estimate(DigMethod.TunnelBoring).CostCents));
        }

        [Test]
        public void BlastingUnderTheSeaNeedsThickRock()
        {
            TunnelDesign shallow = TunnelDesigner.Design(Level(-15f), RoadSection, DigMethod.DrillAndBlast, false, false, false,
                new Fixed(DigClass.HardRock, 100f), Bed, River, null, Rules);
            Assert.That(shallow.Dig.Estimate(DigMethod.DrillAndBlast).Feasible, Is.False);
            TunnelDesign deep = TunnelDesigner.Design(Level(-40f), RoadSection, DigMethod.DrillAndBlast, false, false, false,
                new Fixed(DigClass.HardRock, 100f), Bed, River, null, Rules);
            Assert.That(deep.Dig.Estimate(DigMethod.DrillAndBlast).Feasible, Is.True, deep.Dig.Estimate(DigMethod.DrillAndBlast).Reason);
        }

        static float Hill(float x, float z) => 5f + 80f * (float)System.Math.Exp(-x * x / (500.0 * 500.0));

        [Test]
        public void ABoredTunnelDigsItsShallowApproachesAsBoxes()
        {
            // A road at sea level through an 85 m hill: shallow near the portals, deep in the middle.
            List<Vector3> route = Level(0f, -900f, 900f);
            TunnelDesign d = TunnelDesigner.Design(route, RoadSection, DigMethod.TunnelBoring, false, false, false,
                new Fixed(DigClass.SoftRock, 100f), Hill, null, null, Rules);
            Assert.That(d.Dig.Estimate(DigMethod.TunnelBoring).Feasible, Is.True, d.Dig.Estimate(DigMethod.TunnelBoring).Reason);
            Assert.That(d.Dig.Estimate(DigMethod.CutAndCover).Feasible, Is.False, "the middle is far too deep to dig from above");

            // Under a low mound most of the way: too shallow for a machine.
            TunnelDesign low = TunnelDesigner.Design(Level(0f, -900f, 900f), RoadSection, DigMethod.TunnelBoring, false, false, false,
                new Fixed(DigClass.SoftRock, 100f), (x, z) => 14f, null, null, Rules);
            Assert.That(low.Dig.Estimate(DigMethod.TunnelBoring).Feasible, Is.False);
        }

        // ---- safety --------------------------------------------------------

        static TunnelEquipment Equip(float length, int bores, bool twoWay, float underWater = 0f, float depth = 20f, float grade = 0.02f) =>
            TunnelSafety.Equip(new TunnelBrief
            {
                Length = length, UnderWater = underWater, MeanDepth = depth, MaxDepth = depth, Grade = grade, TwoWayBore = twoWay,
                Section = new TunnelSection { Shape = TunnelShape.Circular, Bores = bores, OuterWidth = 12f, BoreSpacing = bores > 1 ? 24f : 0f },
            }, Rules);

        [Test]
        public void AShortTunnelNeedsLittle()
        {
            TunnelEquipment e = Equip(80f, 1, true);
            Assert.That(e.LitInside, Is.False);
            Assert.That(e.JetFanPairs + e.VentilationShafts + e.CrossPassages + e.ExitShafts, Is.Zero);
            Assert.That(e.Portals, Is.EqualTo(2));
            Assert.That(e.Problem, Is.Null);
        }

        [Test]
        public void TwinBoresGetCrossPassagesEveryFiveHundredMetres()
        {
            TunnelEquipment e = Equip(2_000f, 2, false);
            Assert.That(e.CrossPassages, Is.EqualTo(3));
            Assert.That(e.ExitShafts, Is.Zero);
            Assert.That(e.JetFanPairs, Is.EqualTo(2 * 16));
            Assert.That(e.SpeedLimitKmh, Is.EqualTo(Rules.OneWaySpeedLimitKmh));
        }

        [Test]
        public void ASingleBoreGetsStairsOrAGallery()
        {
            TunnelEquipment shallow = Equip(2_000f, 1, true, depth: 15f);
            Assert.That(shallow.ExitShafts, Is.EqualTo(3));
            Assert.That(shallow.LayBys, Is.EqualTo(4), "two-way, no hard shoulder, 2 km: a lay-by each side every kilometre");
            Assert.That(shallow.SpeedLimitKmh, Is.EqualTo(Rules.TwoWaySpeedLimitKmh));

            TunnelEquipment river = Equip(2_000f, 1, true, underWater: 500f);
            Assert.That(river.ExitShafts, Is.Zero, "no stairs from under a river");
            Assert.That(river.EscapeGallery, Is.EqualTo(2_000f));
        }

        [Test]
        public void LongTunnelsGetShaftsOnLandOnly()
        {
            Assert.That(Equip(9_000f, 2, false).VentilationShafts, Is.EqualTo(2));
            TunnelEquipment sea = Equip(9_000f, 2, false, underWater: 8_000f);
            Assert.That(sea.VentilationShafts, Is.Zero);
            Assert.That(sea.EscapeGallery, Is.GreaterThan(0f), "a service bore alongside the sea crossing");
        }

        [Test]
        public void LimitsComeFromTheRules()
        {
            Assert.That(Equip(11_000f, 1, true).Problem, Is.Not.Null, "too long two-way in one bore");
            Assert.That(Equip(11_000f, 2, false).Problem, Is.Null);
            Assert.That(Equip(1_000f, 2, false, grade: 0.06f).Problem, Is.Not.Null, "too steep");
            var lax = Rules.Clone();
            lax.RoadMaxGrade = 0.07f;
            Assert.That(TunnelSafety.Equip(new TunnelBrief { Length = 1000f, Grade = 0.06f, Section = new TunnelSection { Bores = 2 } }, lax).Problem, Is.Null);
        }

        [Test]
        public void EquipmentCostsAndDrawsPower()
        {
            TunnelEquipment e = Equip(2_000f, 2, false);
            Assert.That(e.CostCents, Is.GreaterThan(0));
            Assert.That(e.LoadKw, Is.GreaterThan(2_000f * 2 * Rules.LightingKwPerMetre));
            Assert.That(e.UpkeepPerYearCents, Is.EqualTo(4_000L * Rules.UpkeepPerMetreYearCents));
        }

        // ------------------------------------------------------------ diving under water (#224)

        /// <summary>A road 2 km long at 10 m, over land at 10 m with a river (bed at 0, surface at 9) from 800 to 1200 m.</summary>
        static List<TunnelDive.Sample> AcrossARiver(float road = 10f, float riverFrom = 800f, float riverTo = 1200f)
        {
            var samples = new List<TunnelDive.Sample>();
            for (float s = 0f; s <= 2000f + 0.01f; s += 4f)
            {
                bool wet = s >= riverFrom && s <= riverTo;
                samples.Add(new TunnelDive.Sample { S = s, Road = road, Ground = wet ? 0f : 10f, Wet = wet, Surface = 9f });
            }

            return samples;
        }

        const float From = 7.5f, OverWater = 6f, Grade = 0.045f, Margin = 1f, MinPiece = 8f;

        [Test]
        public void ARoadAcrossARiverDivesUnderItAtItsGrade()
        {
            List<TunnelDive.Sample> river = AcrossARiver();
            var bends = new List<(float s, float height)>();
            Assert.That(TunnelDive.Bends(river, 10f, 10f, From, OverWater, Grade, Margin, MinPiece, bends), Is.True);
            Assert.That(bends.Count, Is.EqualTo(2), "down, level under the river, up");
            float level = 0f - From - Margin;
            Assert.That(bends[0].height, Is.EqualTo(level).Within(1e-3f));
            Assert.That(bends[1].height, Is.EqualTo(level).Within(1e-3f));
            Assert.That(bends[0].s, Is.EqualTo((10f - level) / Grade).Within(0.01f), "the ramp runs at the grade");
            Assert.That(bends[1].s, Is.EqualTo(2000f - (10f - level) / Grade).Within(0.01f));
            foreach (TunnelDive.Sample p in river)
            {
                float h = TunnelDive.HeightAt(bends, p.S, 10f, 10f, 2000f);
                Assert.That(TunnelDive.InWater(p, h, From, OverWater), Is.False, "nowhere through the water at " + p.S);
                if (p.Wet) Assert.That(p.Ground - h, Is.GreaterThanOrEqualTo(From), "tunnel deep under the bed");
            }
        }

        [Test]
        public void ARoadAlreadyDeepOrHighEnoughDoesNotDive()
        {
            var bends = new List<(float s, float height)>();
            Assert.That(TunnelDive.Bends(AcrossARiver(road: -10f), -10f, -10f, From, OverWater, Grade, Margin, MinPiece, bends), Is.False, "under the bed already");
            Assert.That(TunnelDive.Bends(AcrossARiver(road: 20f), 20f, 20f, From, OverWater, Grade, Margin, MinPiece, bends), Is.False, "a bridge over it");
            Assert.That(bends, Is.Empty);
        }

        [Test]
        public void WaterTooCloseToTheEndsLeavesNoRoomToDive()
        {
            var bends = new List<(float s, float height)>();
            Assert.That(TunnelDive.Bends(AcrossARiver(riverFrom: 40f, riverTo: 1960f), 10f, 10f, From, OverWater, Grade, Margin, MinPiece, bends), Is.False);
            Assert.That(bends, Is.Empty);
        }

        [Test]
        public void ShortRampsMeetInAVee()
        {
            // A narrow, shallow stream in the middle: the two ramps meet before reaching the level.
            var samples = new List<TunnelDive.Sample>();
            for (float s = 0f; s <= 600f + 0.01f; s += 4f)
            {
                bool wet = s >= 296f && s <= 304f;
                samples.Add(new TunnelDive.Sample { S = s, Road = 10f, Ground = wet ? 9f : 10f, Wet = wet, Surface = 9.5f });
            }

            var bends = new List<(float s, float height)>();
            // The level would be 0.5 m: 9.5 m down at 3 % takes 317 m, more than half the road.
            Assert.That(TunnelDive.Bends(samples, 10f, 10f, From, OverWater, 0.03f, Margin, MinPiece, bends), Is.True);
            Assert.That(bends.Count, Is.EqualTo(1), "one bend at the bottom of the vee");
            Assert.That(bends[0].s, Is.EqualTo(300f).Within(0.01f));
            Assert.That(bends[0].height, Is.EqualTo(1f).Within(1e-3f));

            // At 2 % the vee bottoms out too high for a tunnel under the stream.
            bends.Clear();
            Assert.That(TunnelDive.Bends(samples, 10f, 10f, From, OverWater, 0.02f, Margin, MinPiece, bends), Is.False);
        }

        // ---- construction over time (#225) ---------------------------------

        [Test]
        public void WorksSplitIntoDiggingAndFitOut()
        {
            for (int dig = 0; dig <= 2000; dig += 7)
            {
                Assert.That(TunnelConstruction.DigDaysOf(TunnelConstruction.TotalDays(dig)), Is.EqualTo(dig), $"{dig} days of digging");
            }

            Assert.That(TunnelConstruction.TotalDays(100), Is.EqualTo(160), "at least 60 days of fit-out");
            Assert.That(TunnelConstruction.TotalDays(800), Is.EqualTo(1000), "a quarter again");
        }

        [Test]
        public void AMachineIsSetUpThenBoresFromTheStartPortal()
        {
            var rates = new DigRates();
            int total = TunnelConstruction.TotalDays(rates.TunnelBoringSetupDays + 150);
            TunnelConstructionState s = TunnelConstruction.At(DigMethod.TunnelBoring, 1800f, total, 30.0, rates);
            Assert.That(s.Phase, Is.EqualTo(TunnelConstructionPhase.SettingUp));
            Assert.That(s.Dug, Is.EqualTo(0f));

            s = TunnelConstruction.At(DigMethod.TunnelBoring, 1800f, total, rates.TunnelBoringSetupDays + 75.0, rates);
            Assert.That(s.Phase, Is.EqualTo(TunnelConstructionPhase.Digging));
            Assert.That(s.FromStart, Is.EqualTo(0.5f).Within(1e-4f), "half way after half the drive");
            Assert.That(s.FromEnd, Is.EqualTo(0f), "one machine, from one portal");
            Assert.That(s.MetresPerDay, Is.EqualTo(12f).Within(1e-3f));
            Assert.That(s.DaysLeft, Is.EqualTo(total - rates.TunnelBoringSetupDays - 75));

            s = TunnelConstruction.At(DigMethod.TunnelBoring, 1800f, total, rates.TunnelBoringSetupDays + 151.0, rates);
            Assert.That(s.Phase, Is.EqualTo(TunnelConstructionPhase.FittingOut));
            Assert.That(s.Dug, Is.EqualTo(1f));

            s = TunnelConstruction.At(DigMethod.TunnelBoring, 1800f, total, total, rates);
            Assert.That(s.Phase, Is.EqualTo(TunnelConstructionPhase.Open));
            Assert.That(TunnelConstruction.At(DigMethod.TunnelBoring, 1800f, 0, 0.0, rates).Phase, Is.EqualTo(TunnelConstructionPhase.Open),
                "no works: open at once");
        }

        [Test]
        public void BlastingAdvancesFromBothPortals()
        {
            var rates = new DigRates();
            int total = TunnelConstruction.TotalDays(rates.DrillAndBlastSetupDays + 100);
            TunnelConstructionState s = TunnelConstruction.At(DigMethod.DrillAndBlast, 1000f, total, rates.DrillAndBlastSetupDays + 50.0, rates);
            Assert.That(s.FromStart, Is.EqualTo(0.25f).Within(1e-4f));
            Assert.That(s.FromEnd, Is.EqualTo(0.25f).Within(1e-4f));
            Assert.That(s.MetresPerDay, Is.EqualTo(5f).Within(1e-3f), "each face 5 m a day");
            Assert.That(TunnelConstruction.Faces(DigMethod.DrillAndBlast), Is.EqualTo(2));
        }

        [Test]
        public void BoringIsSlowerInHardRock()
        {
            // 1.8 km bored 60 m down under flat ground, the water table far below.
            float Rate(DigClass ground)
            {
                TunnelDesign d = TunnelDesigner.Design(Level(-60f, 0f, 1800f), RoadSection, DigMethod.TunnelBoring, false, false, false,
                    new Fixed(ground, 500f), (x, z) => 0f, null, null, Rules);
                Assert.That(d.Problem, Is.Null);
                return TunnelConstruction.At(DigMethod.TunnelBoring, 1800f, d.Days, DigRates.Current.TunnelBoringSetupDays + 10.0).MetresPerDay;
            }

            float soil = Rate(DigClass.Soil), hard = Rate(DigClass.HardRock);
            Assert.That(soil, Is.EqualTo(DigRates.Current.TunnelBoringMetresPerDay[0]).Within(0.2f));
            Assert.That(hard, Is.EqualTo(DigRates.Current.TunnelBoringMetresPerDay[2]).Within(0.2f));
        }

        [Test]
        public void CutAndCoverClosesTheRoadsOverIt()
        {
            Assert.That(TunnelConstruction.ClosesSurface(DigMethod.CutAndCover), Is.True);
            Assert.That(TunnelConstruction.ClosesSurface(DigMethod.TunnelBoring), Is.False);

            // A box 10 m down along x; the trench and site 12 m either side.
            var line = new List<Vector3> { new Vector3(0f, -10f, 0f), new Vector3(400f, -10f, 0f) };
            Assert.That(TunnelConstruction.Over(line, 12f, new Vector3(200f, 0f, 5f)), Is.True, "a street crossing over it");
            Assert.That(TunnelConstruction.Over(line, 12f, new Vector3(200f, 0f, 20f)), Is.False, "a street beside it");
            Assert.That(TunnelConstruction.Over(line, 12f, new Vector3(-5f, -10f, 0f)), Is.False, "its own approach, at its level");
            Assert.That(TunnelConstruction.Over(line, 12f, new Vector3(420f, 0f, 0f)), Is.False, "beyond the portal");
        }

        sealed class Fixed : IGroundModel
        {
            readonly DigClass m_Class;
            readonly float m_Water;
            public Fixed(DigClass c, float water) { m_Class = c; m_Water = water; }
            public DigClass DigClassAt(float x, float z, float depth) => m_Class;
            public float WaterTableDepth(float x, float z) => m_Water;
        }
    }
}
