using System;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;

namespace OpenSkylines.Tests
{
    /// <summary>What a reservoir drowns (issue #399): what it costs, when it needs a vote, the proposal, the clearing kept in saves, and a reservoir held empty until its land is clear.</summary>
    public class DamLossesTests
    {
        const int N = 101;
        const float Cell = 10f;

        static float Valley(int i, int j) => Math.Abs(i - 50) * 0.5f + j * 0.2f;

        static DamLosses Village() => new DamLosses
        {
            Buildings = 12, HomeBuildings = 10, Homes = 30, Businesses = 2, Jobs = 8, Households = 25, People = 70, FloorM2 = 3_000,
            Roads = 4, RoadM = 1_000, Railways = 1, RailM = 200, Facilities = 1,
            LandM2 = 1_000_000, FarmlandM2 = 300_000, NaturalM2 = 500_000,
        };

        [Test]
        public void DrowningIsPaidForLandBuildingsRoadsAndResettlement()
        {
            DamLosses l = Village();
            // Land: 30 ha farmland at 3 EUR, 50 ha forest at 1 EUR, 20 ha other at 0.5 EUR; 3 000 m² of floor at 800 EUR.
            long land = 300_000L * 300 + 500_000L * 100 + 200_000L * 50 + 3_000L * 80_000;
            Assert.That(DamLossRules.ExpropriationCents(l), Is.EqualTo(land));
            Assert.That(DamLossRules.RelocationCents(l), Is.EqualTo(1_000L * 150_000 + 200L * 400_000 + 50_000_000));
            Assert.That(DamLossRules.CompensationCents(l), Is.EqualTo(25 * DamLossRules.HouseholdGrantCents));
            Assert.That(DamLossRules.UpfrontCents(l), Is.EqualTo(DamLossRules.ExpropriationCents(l) + DamLossRules.RelocationCents(l)));
            Assert.That(DamLossRules.TotalCents(new DamLosses()), Is.Zero);
            Assert.That(DamLossRules.TotalCents(null), Is.Zero);
        }

        [Test]
        public void LargeDamsAndDamsThatDrownHomesGoToAVote()
        {
            Assert.That(DamApproval.NeedsVote(true, new DamLosses()), Is.True, "a large dam");
            Assert.That(DamApproval.NeedsVote(false, Village()), Is.True, "homes drowned");
            Assert.That(DamApproval.NeedsVote(false, new DamLosses { FarmlandM2 = 50_000, NaturalM2 = 200_000 }), Is.False, "a small pond on a little farmland");
            Assert.That(DamApproval.NeedsVote(false, new DamLosses { FarmlandM2 = DamApproval.VoteFarmlandM2 }), Is.True, "much farmland");
            Assert.That(DamApproval.NeedsVote(false, new DamLosses { ProtectedNatureM2 = 100 }), Is.True);
        }

        [Test]
        public void FloodingProtectedLandNeedsTheStatesConsent()
        {
            var nature = new DamLosses { ProtectedNatureM2 = 2_000 };
            var heritage = new DamLosses { HeritageM2 = 100 };
            Assert.That(DamApproval.ProtectionRefusal(nature, asState: false), Is.Not.Null);
            Assert.That(DamApproval.ProtectionRefusal(heritage, asState: false), Is.Not.Null);
            Assert.That(DamApproval.ProtectionRefusal(nature, asState: true), Is.Null, "the state (or god mode) decides for itself");
            Assert.That(DamApproval.ProtectionRefusal(new DamLosses { FloodPlainM2 = 10_000 }, asState: false), Is.Null, "a flood plain may be flooded");
        }

        [Test]
        public void TheProposalSetsJobsAndPowerAgainstLostHomesAndNature()
        {
            var payload = new object();
            ProposalRequest r = DamApproval.Request(3, 42f, 2_500_000, Village(), 50_000_000_00L, 100f, 200f, 3_000, payload);
            Assert.That(r.Kind, Is.EqualTo(Decisions.ContestedProject));
            Assert.That(r.Contested, Is.True);
            Assert.That(r.SponsorParty, Is.EqualTo(3));
            Assert.That(r.Payload, Is.SameAs(payload));
            Assert.That(r.HasLocation, Is.True);
            Assert.That(r.Location.X, Is.EqualTo(100));
            Assert.That(r.RadiusM, Is.EqualTo(3_000));
            Assert.That(r.CityImpactBp[(int)Topic.Jobs], Is.GreaterThan(0));
            Assert.That(r.CityImpactBp[(int)Topic.Services], Is.GreaterThan(0), "power and water");
            Assert.That(r.CityImpactBp[(int)Topic.Housing], Is.LessThan(0));
            Assert.That(r.LocalImpactBp[(int)Topic.Housing], Is.LessThan(-3_000), "the valley loses its homes");
            Assert.That(r.CityImpactBp[(int)Topic.Pollution], Is.LessThan(0), "nature lost");
            Assert.That(r.Stance.Environment, Is.LessThan(0));
            Assert.That(r.Stance.Growth, Is.GreaterThan(0));
            Assert.That(r.TitleArgs[0].ToString(), Is.EqualTo(OpenSkylines.Core.Setup.DisplayUnits.Length(42)));
            Assert.That(r.TitleArgs[1].ToString(), Is.EqualTo(OpenSkylines.Core.Setup.DisplayUnits.Area(2_500_000)));

            ProposalRequest empty = DamApproval.Request(-1, 20f, 100_000, new DamLosses(), 0, 0f, 0f, 10, null);
            Assert.That(empty.LocalImpactBp[(int)Topic.Housing], Is.Zero, "no homes, no one local loses one");
            Assert.That(empty.RadiusM, Is.EqualTo(500));
        }

        [Test]
        public void ClearingWaitsForTheWallThenForEveryoneToLeave()
        {
            var book = new DamClearingBook();
            Assert.That(book.MayFill(7), Is.True, "a dam not kept here fills freely");
            book.Track(7);
            Assert.That(book.MayFill(7), Is.False);
            Assert.That(book.Settle(7, 0, 0, 0, 0), Is.False, "nothing settles before the wall stands");
            Assert.That(book.Begin(7), Is.True);
            Assert.That(book.Begin(7), Is.False);
            Assert.That(book.Settle(7, 1, 0, 0, 0), Is.False, "a building still standing");
            Assert.That(book.Settle(7, 0, 2, 0, 0), Is.False, "households still living below");
            Assert.That(book.Settle(7, 0, 0, 0, 0), Is.True);
            Assert.That(book.Get(7).TimedOut, Is.False);
            Assert.That(book.MayFill(7), Is.True);
            Assert.That(book.Get(7).Stage, Is.EqualTo(DamClearingStage.Cleared));
        }

        [Test]
        public void FillingWaitsAtMostAYearForTheHomeless()
        {
            var book = new DamClearingBook();
            book.Track(3);
            book.Begin(3);
            long start = GameCalendar.ToMilliseconds(2030, 3, 10, 0, 0, 0);
            Assert.That(book.Settle(3, 0, 0, 4, start), Is.False, "four paid households still homeless");
            Assert.That(book.Get(3).WaitingSinceMonth, Is.EqualTo(GameCalendar.MonthNumber(start)));

            long almost = GameCalendar.ToMilliseconds(2031, 2, 28, 0, 0, 0);
            Assert.That(book.Settle(3, 0, 0, 4, almost), Is.False, "eleven months on");

            long year = GameCalendar.ToMilliseconds(2031, 3, 1, 0, 0, 0);
            Assert.That(book.Settle(3, 0, 0, 4, year), Is.True, "twelve calendar months on: it fills anyway");
            Assert.That(book.Get(3).TimedOut, Is.True);
            Assert.That(book.MayFill(3), Is.True);

            // A building put up below the water again restarts the wait.
            var other = new DamClearingBook();
            other.Track(4);
            other.Begin(4);
            other.Settle(4, 0, 0, 1, start);
            other.Settle(4, 1, 0, 1, almost);
            Assert.That(other.Get(4).WaitingSinceMonth, Is.EqualTo(long.MinValue));
            Assert.That(other.Settle(4, 0, 0, 1, year), Is.False, "the wait starts again");
        }

        [Test]
        public void AVersionOneClearingReadsAsNotWaiting()
        {
            byte[] bytes;
            using (var ms = new MemoryStream())
            {
                using (var w = new BinaryWriter(ms))
                {
                    w.Write((byte)1);
                    w.Write(1);
                    w.Write(9);                         // dam id
                    w.Write((byte)DamClearingStage.Clearing);
                    w.Write(1_500_000L);
                    w.Write(2);
                    w.Write(0);
                    w.Write(0);
                    w.Write(1);
                    w.Write(42u);
                }

                bytes = ms.ToArray();
            }

            var book = new DamClearingBook();
            using (var r = new BinaryReader(new MemoryStream(bytes))) book.Read(r);
            DamClearingEntry e = book.Get(9);
            Assert.That(e.Stage, Is.EqualTo(DamClearingStage.Clearing));
            Assert.That(e.Paid(42), Is.True);
            Assert.That(e.WaitingSinceMonth, Is.EqualTo(long.MinValue));
            Assert.That(e.TimedOut, Is.False);
        }

        [Test]
        public void EachHouseholdIsPaidOnce()
        {
            var book = new DamClearingBook();
            DamClearingEntry e = book.Track(1);
            Assert.That(e.Pay(5, 100), Is.True);
            Assert.That(e.Pay(5, 100), Is.False);
            Assert.That(e.Pay(9, 100), Is.True);
            Assert.That(e.Resettled, Is.EqualTo(2));
            Assert.That(e.GrantsCents, Is.EqualTo(200));
            Assert.That(e.Paid(5), Is.True);
            Assert.That(e.Paid(6), Is.False);
        }

        [Test]
        public void TheClearingIsSavedAndGoneDamsAreForgotten()
        {
            var book = new DamClearingBook();
            book.Track(2);
            DamClearingEntry e = book.Track(4);
            book.Begin(4);
            book.Settle(4, 0, 0, 2, GameCalendar.ToMilliseconds(2030, 5, 1, 0, 0, 0));
            e.Pay(11, 1_500_000);
            e.Pay(3, 1_500_000);

            byte[] bytes;
            using (var ms = new MemoryStream())
            {
                using (var w = new BinaryWriter(ms)) book.Write(w);
                bytes = ms.ToArray();
            }

            var back = new DamClearingBook();
            using (var r = new BinaryReader(new MemoryStream(bytes))) back.Read(r);
            Assert.That(back.Count, Is.EqualTo(2));
            DamClearingEntry b = back.Get(4);
            Assert.That(b.Stage, Is.EqualTo(DamClearingStage.Clearing));
            Assert.That(b.Resettled, Is.EqualTo(2));
            Assert.That(b.Paid(11) && b.Paid(3), Is.True);
            Assert.That(b.GrantsCents, Is.EqualTo(3_000_000));
            Assert.That(b.BuildingsLost, Is.Zero);
            Assert.That(b.RoadsLost, Is.Zero);
            Assert.That(back.Get(2).Stage, Is.EqualTo(DamClearingStage.Waiting));
            Assert.That(b.WaitingSinceMonth, Is.EqualTo(GameCalendar.MonthNumber(GameCalendar.ToMilliseconds(2030, 5, 1, 0, 0, 0))));

            back.Keep(id => id == 4);
            Assert.That(back.Get(2), Is.Null);
            Assert.That(back.Count, Is.EqualTo(1));
        }

        [Test]
        public void WhatTheWaterDrownedIsKeptForTheBanksAndSaved()
        {
            var book = new DamClearingBook();
            book.Track(4);
            uint revision = book.Revision;
            var house = new DrownedRemain { Kind = DrownedKind.Building, X = 10, Z = 20, Y = 5, ForwardX = 0, ForwardZ = 1, HalfWidth = 6, HalfDepth = 8 };
            var road = new DrownedRemain { Kind = DrownedKind.Road, X = 0, Z = 0, Y = 4, X2 = 20, Z2 = 0, Y2 = 4.5f, HalfWidth = 4 };
            Assert.That(book.AddRemain(4, house), Is.True);
            Assert.That(book.AddRemain(4, road), Is.True);
            Assert.That(book.AddRemain(9, road), Is.False, "a dam that does not clear its land keeps none");
            Assert.That(book.Revision, Is.Not.EqualTo(revision), "the view hears of it");
            DamClearingEntry e = book.Get(4);
            Assert.That(e.DrownField(77UL), Is.True);
            Assert.That(e.DrownField(77UL), Is.False, "once");
            e.DrownField(12UL);

            for (int k = e.Remains.Count; k < DamClearingEntry.MaxRemains; k++) book.AddRemain(4, road);
            Assert.That(book.AddRemain(4, road), Is.False, "at most so many");

            byte[] bytes;
            using (var ms = new MemoryStream())
            {
                using (var w = new BinaryWriter(ms)) book.Write(w);
                bytes = ms.ToArray();
            }

            var back = new DamClearingBook();
            using (var r = new BinaryReader(new MemoryStream(bytes))) back.Read(r);
            DamClearingEntry b = back.Get(4);
            Assert.That(b.Remains.Count, Is.EqualTo(DamClearingEntry.MaxRemains));
            Assert.That(b.Remains[0].Kind, Is.EqualTo(DrownedKind.Building));
            Assert.That(b.Remains[0].HalfDepth, Is.EqualTo(8f));
            Assert.That(b.Remains[1].X2, Is.EqualTo(20f));
            Assert.That(b.Remains[1].Y2, Is.EqualTo(4.5f));
            Assert.That(b.FieldsLost, Is.EqualTo(2));
            Assert.That(b.FieldDrowned(12UL) && b.FieldDrowned(77UL), Is.True);
            Assert.That(b.Village, Is.Null);
        }

        [Test]
        public void AResettlementVillageStandsAboveTheWaterNearTheDamAndIsSaved()
        {
            Assert.That(DamVillageRules.Refusal(30f, 20f, 1_000, false), Is.Null);
            Assert.That(DamVillageRules.Refusal(21f, 20f, 1_000, false), Is.Not.Null, "too near the full level");
            Assert.That(DamVillageRules.Refusal(30f, 20f, 1_000, true), Is.Not.Null, "in the reservoir");
            Assert.That(DamVillageRules.Refusal(30f, 20f, DamVillageRules.MaxFromDamM + 1, false), Is.Not.Null, "too far");
            Assert.That(DamVillageRules.RadiusFor(1), Is.EqualTo(DamVillageRules.MinRadiusM));
            Assert.That(DamVillageRules.RadiusFor(100_000), Is.EqualTo(DamVillageRules.MaxRadiusM));
            Assert.That(DamVillageRules.RadiusFor(300), Is.GreaterThan(DamVillageRules.RadiusFor(50)));

            var book = new DamClearingBook();
            DamClearingEntry e = book.Track(3);
            e.Village = new DamVillage { X = 100, Z = 200, RadiusM = 150, HomesWanted = 40, HomesStarted = 12, Rehoused = 5, SpentCents = 9_000_000, Laid = true };
            Assert.That(e.Village.Contains(150, 200), Is.True);
            Assert.That(e.Village.Contains(300, 200), Is.False);
            Assert.That(e.Village.Built, Is.False);

            byte[] bytes;
            using (var ms = new MemoryStream())
            {
                using (var w = new BinaryWriter(ms)) book.Write(w);
                bytes = ms.ToArray();
            }

            var back = new DamClearingBook();
            using (var r = new BinaryReader(new MemoryStream(bytes))) back.Read(r);
            DamVillage v = back.Get(3).Village;
            Assert.That(v, Is.Not.Null);
            Assert.That(v.X, Is.EqualTo(100f));
            Assert.That(v.RadiusM, Is.EqualTo(150f));
            Assert.That(v.HomesWanted, Is.EqualTo(40));
            Assert.That(v.HomesStarted, Is.EqualTo(12));
            Assert.That(v.Rehoused, Is.EqualTo(5));
            Assert.That(v.SpentCents, Is.EqualTo(9_000_000L));
            Assert.That(v.Laid, Is.True);
        }

        [Test]
        public void AReservoirHeldForClearingPassesTheRiverThroughThenFills()
        {
            DamPlan plan = DamPlanner.Plan(new DamRequest { Xs = new[] { 200f, 800f }, Zs = new[] { 300f, 300f }, CrestLevel = 16f, Type = DamType.Embankment },
                N, N, 0f, 0f, Cell, Valley, new StandInGround());
            Assert.That(plan.Reason, Is.Null);
            var water = new PlayWater(N, N, 0f, 0f, Cell, Valley);
            var works = new DamWorks();
            Dam dam = works.Add(plan, 0);
            dam.HoldFilling = true;
            double released = -1;
            (double, double) River(Dam d) => (10d, 10d);
            void Release(Dam d, double m3s) => released = m3s;

            long now = dam.DoneMs;
            for (int h = 0; h < 24; h++, now += GameCalendar.MsPerHour)
            {
                works.Step(now, 3_600, water, River, Release);
            }

            Assert.That(dam.Stage, Is.EqualTo(DamStage.Filling));
            Assert.That(dam.BodyId, Is.Not.Zero, "the reservoir's outline is there to clear");
            Assert.That(dam.VolumeM3, Is.Zero, "held empty while people are resettled");
            Assert.That(released, Is.EqualTo(10d).Within(1e-9), "the whole river passes through");

            dam.HoldFilling = false;
            works.Step(now, 3_600, water, River, Release);
            Assert.That(dam.VolumeM3, Is.GreaterThan(0d), "clear: it fills");
        }
    }
}
