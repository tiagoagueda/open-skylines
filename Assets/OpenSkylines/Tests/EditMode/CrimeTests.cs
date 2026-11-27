using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>Crime (issue #287): causes, build-up and fading, police, places, determinism, saving and effects.</summary>
    public class CrimeTests
    {
        // A 2000 m square map with 8 m terrain cells (32 m crime cells), centred on the origin.
        static NumberLayerSet Set() => new NumberLayerSet(-1000f, -1000f, 2000f, 2000f, 8f);

        // A crime cell centre: -1000 + 32 x 31.
        const float X = -8f, Z = -8f;

        /// <summary>Twenty poor households of three, each with a job seeker, all at one spot.</summary>
        static List<CrimeHousehold> TroubledBlock(float x = X, float z = Z, uint firstId = 1)
        {
            var list = new List<CrimeHousehold>();
            for (uint k = 0; k < 20; k++)
            {
                list.Add(new CrimeHousehold(firstId + k, x, z, 3, Crime.HouseholdRisk(3, 1, 50_000, Homelessness.State.Housed)));
            }

            return list;
        }

        static float Months(NumberLayer layer, int months, List<CrimeHousehold> homes, List<CrimeSource> places = null, int safety = 0)
        {
            for (int m = 0; m < months; m++)
            {
                Crime.StepMonth(layer, homes, places, safety > 0 ? (x, z) => safety : null);
            }

            return layer.Get(31, 31);
        }

        [Test]
        public void TheLayerIsSavedWithThirtyTwoMetreCells()
        {
            NumberLayerSet set = Set();
            NumberLayer layer = Crime.Layer(set);
            Assert.That(layer.Kind, Is.EqualTo(NumberLayerKind.Saved));
            Assert.That(layer.CellSize, Is.EqualTo(32f));
            Assert.That(layer.Name, Is.EqualTo(LandValue.CrimeLayer), "land value reads it by this name");
            Assert.That(Crime.Layer(set), Is.SameAs(layer));
            Assert.That(Crime.Existing(Set()), Is.Null, "nothing until a system makes it");
            Assert.That(Crime.At(Set(), 0f, 0f), Is.EqualTo(0f));
        }

        [Test]
        public void RiskCountsJobSeekersPovertyAndHomelessness()
        {
            Assert.That(Crime.HouseholdRisk(3, 0, 300_000, Homelessness.State.Housed), Is.EqualTo(0f), "working and comfortable");
            Assert.That(Crime.HouseholdRisk(3, 2, 300_000, Homelessness.State.Housed), Is.EqualTo(2f), "two job seekers");
            Assert.That(Crime.HouseholdRisk(3, 0, 100_000, Homelessness.State.Housed), Is.EqualTo(1.5f), "poor: half each");
            Assert.That(Crime.HouseholdRisk(2, 2, 0, Homelessness.State.RoughSleeping), Is.EqualTo(4f), "rough sleepers count as such");
            Assert.That(Crime.HouseholdRisk(2, 2, 0, Homelessness.State.Sheltered), Is.EqualTo(1.5f), "a shelter helps");
            Assert.That(Crime.HouseholdRisk(0, 0, 0, Homelessness.State.Housed), Is.EqualTo(0f));
        }

        [Test]
        public void CrimeBuildsUpOverMonthsTowardsWhatCausesIt()
        {
            NumberLayer layer = Crime.Layer(Set());
            // Share at risk 2.5 / 3: 60 x 0.833 = 50.
            float target = Crime.Target(60f, 50f, 0f, 0f, 0);
            Assert.That(target, Is.EqualTo(50f).Within(1e-3));
            float first = Months(layer, 1, TroubledBlock());
            Assert.That(first, Is.EqualTo(15f).Within(1e-3), "a third of the way in a month");
            float year = Months(layer, 11, TroubledBlock());
            Assert.That(year, Is.EqualTo(50f * (1f - Mathf07(12))).Within(0.01f));
            Assert.That(layer.Get(31 + 10, 31), Is.EqualTo(0f), "320 m away nobody is affected");
        }

        static float Mathf07(int n)
        {
            float v = 1f;
            for (int i = 0; i < n; i++) v *= 0.7f;
            return v;
        }

        [Test]
        public void AWellOffNeighbourhoodHasLittleCrime()
        {
            NumberLayer layer = Crime.Layer(Set());
            var homes = new List<CrimeHousehold>();
            for (uint k = 0; k < 20; k++) homes.Add(new CrimeHousehold(k + 1, X, Z, 3, Crime.HouseholdRisk(3, k == 0 ? 1 : 0, 400_000, Homelessness.State.Housed)));
            Assert.That(Months(layer, 24, homes), Is.LessThan(2f));
        }

        [Test]
        public void PoliceHoldItDown()
        {
            NumberLayer layer = Crime.Layer(Set());
            float policed = Months(layer, 36, TroubledBlock(), safety: 100);
            Assert.That(policed, Is.EqualTo(50f * (1f - Crime.PoliceShare)).Within(0.05f), "full coverage takes 70 % off");

            // Police arriving where crime has built up bring it down over months.
            NumberLayer other = Crime.Layer(Set());
            Months(other, 36, TroubledBlock());
            float before = other.Get(31, 31);
            float after = Months(other, 6, TroubledBlock(), safety: 50);
            Assert.That(after, Is.LessThan(before * 0.8f));
        }

        [Test]
        public void WeakJusticeRaisesCrimeAndWorkingJusticeChangesNothing()
        {
            Assert.That(Crime.ImpunityFactor(100), Is.EqualTo(1f));
            Assert.That(Crime.ImpunityFactor(0), Is.EqualTo(1f + Crime.ImpunityShare));
            Assert.That(Crime.ImpunityFactor(-5), Is.EqualTo(Crime.ImpunityFactor(0)), "clamped");
            Assert.That(Crime.Target(60f, 50f, 0f, 0f, 0, 60), Is.EqualTo(50f * 1.2f).Within(1e-3));

            NumberLayer working = Crime.Layer(Set());
            NumberLayer failing = Crime.Layer(Set());
            for (int m = 0; m < 36; m++)
            {
                Crime.StepMonth(working, TroubledBlock(), null, null, null, 100);
                Crime.StepMonth(failing, TroubledBlock(), null, null, null, 50);
            }

            Assert.That(working.Get(31, 31), Is.EqualTo(Months(Crime.Layer(Set()), 36, TroubledBlock())), "100 is the same as not asking");
            Assert.That(failing.Get(31, 31), Is.EqualTo(50f * 1.25f).Within(0.05f));
        }

        [Test]
        public void PatrolsAddAQuarterOfTheirPresenceToTheCoverage()
        {
            Assert.That(Crime.Safety(0, 0f), Is.EqualTo(0));
            Assert.That(Crime.Safety(40, 100f), Is.EqualTo(65));
            Assert.That(Crime.Safety(0, 60f), Is.EqualTo(15), "patrols deter even outside a catchment");
            Assert.That(Crime.Safety(90, 100f), Is.EqualTo(100), "at most 100");
        }

        [Test]
        public void PoliceAreAskedOnlyWhereThereIsCrimeToHoldDown()
        {
            NumberLayer layer = Crime.Layer(Set());
            int asked = 0;
            Crime.StepMonth(layer, TroubledBlock(), null, (x, z) =>
            {
                asked++;
                return 0;
            });
            // A 150 m disc on 32 m cells: some dozens, never the whole map (63 x 63 cells).
            Assert.That(asked, Is.GreaterThan(0).And.LessThan(200));
        }

        [Test]
        public void CrimeFadesWhenTheCausesGoAndTheTilesAreFreed()
        {
            NumberLayer layer = Crime.Layer(Set());
            Months(layer, 24, TroubledBlock());
            Assert.That(layer.IsEmpty, Is.False);
            float left = Months(layer, 6, new List<CrimeHousehold>());
            Assert.That(left, Is.LessThan(50f * 0.2f));
            Months(layer, 60, new List<CrimeHousehold>());
            Assert.That(layer.IsEmpty, Is.True, "back to nothing");
        }

        [Test]
        public void AbandonedAndRunDownBuildingsAndNightVenuesDrawCrime()
        {
            Assert.That(Crime.BuildingSource(1, X, Z, 800, false, out _), Is.False, "a sound building does not");
            Assert.That(Crime.BuildingSource(1, X, Z, 150, false, out CrimeSource rundown), Is.True);
            Assert.That(rundown.Points, Is.EqualTo(Crime.DerelictPoints * 0.5f).Within(1e-4));
            Assert.That(Crime.BuildingSource(1, X, Z, 0, true, out CrimeSource abandoned), Is.True);
            Assert.That(abandoned.Cause, Is.EqualTo(CrimeCause.Abandoned));

            NumberLayer layer = Crime.Layer(Set());
            var places = new List<CrimeSource> { abandoned, new CrimeSource(CrimeCause.Nightlife, 7, X, Z, Crime.NightlifeRadius, Crime.NightlifePoints) };
            float here = Months(layer, 36, null, places);
            Assert.That(here, Is.EqualTo(Crime.AbandonedPoints + Crime.NightlifePoints).Within(0.05f));
            Assert.That(layer.Get(31 + 4, 31), Is.EqualTo(0f), "128 m away, past both discs");
        }

        [Test]
        public void DarknessMakesItWorse()
        {
            Assert.That(Crime.Target(60f, 50f, 0f, 1f, 0), Is.EqualTo(50f * (1f + Crime.DarknessShare)).Within(1e-3));
            Assert.That(Crime.Target(60f, 0f, 0f, 1f, 0), Is.EqualTo(0f), "darkness alone makes no crime");
        }

        [Test]
        public void TheOrderOfTheSourcesDoesNotMatter()
        {
            var homes = new List<CrimeHousehold>();
            homes.AddRange(TroubledBlock(X, Z, 1));
            homes.AddRange(TroubledBlock(100f, 40f, 100));
            var places = new List<CrimeSource>
            {
                new CrimeSource(CrimeCause.Abandoned, 3, 60f, 0f, 80f, 25f),
                new CrimeSource(CrimeCause.Nightlife, 9, 20f, 30f, 100f, 8f),
            };

            NumberLayer a = Crime.Layer(Set());
            NumberLayer b = Crime.Layer(Set());
            for (int m = 0; m < 5; m++)
            {
                Crime.StepMonth(a, homes, places);
                var reversedHomes = new List<CrimeHousehold>(homes);
                reversedHomes.Reverse();
                var reversedPlaces = new List<CrimeSource>(places);
                reversedPlaces.Reverse();
                Crime.StepMonth(b, reversedHomes, reversedPlaces);
            }

            Assert.That(Bytes(b), Is.EqualTo(Bytes(a)));
        }

        [Test]
        public void ASavedGameGoesOnExactlyAsTheRunningOne()
        {
            NumberLayerSet running = Set();
            NumberLayer layer = Crime.Layer(running);
            Months(layer, 7, TroubledBlock());

            var stream = new MemoryStream();
            running.Write(new BinaryWriter(stream));
            stream.Position = 0;
            NumberLayerSet loaded = Set();
            loaded.Read(new BinaryReader(stream));
            NumberLayer back = Crime.Layer(loaded);
            Assert.That(Bytes(back), Is.EqualTo(Bytes(layer)));

            Months(layer, 3, TroubledBlock());
            Months(back, 3, TroubledBlock());
            Assert.That(Bytes(back), Is.EqualTo(Bytes(layer)));
        }

        [Test]
        public void EffectsOnHouseholdsFirmsAndVoters()
        {
            Assert.That(Crime.QualityPenalty(5f), Is.EqualTo(0));
            Assert.That(Crime.QualityPenalty(40f), Is.EqualTo(10));
            Assert.That(Crime.QualityPenalty(100f), Is.EqualTo(25));

            Assert.That(Crime.BusinessPermille(10f, true, false), Is.EqualTo(1000));
            Assert.That(Crime.BusinessPermille(60f, true, false), Is.EqualTo(600), "shops mind most");
            Assert.That(Crime.BusinessPermille(60f, false, true), Is.EqualTo(750));
            Assert.That(Crime.BusinessPermille(60f, false, false), Is.EqualTo(900));

            Assert.That(Crime.VoterBp(25f), Is.EqualTo(2500));
            Assert.That(Crime.MonthlyIncidents(100f, 1200), Is.EqualTo(20.0).Within(1e-9), "200 a year per 1000 at the top");
            Assert.That(Crime.LevelOf(5f), Is.EqualTo(CrimeLevel.Low));
            Assert.That(Crime.LevelOf(55f), Is.EqualTo(CrimeLevel.VeryHigh));
        }

        [Test]
        public void CrimeLowersLandValue()
        {
            LandValueInputs calm = LandValueInputs.Neutral;
            LandValueInputs rough = LandValueInputs.Neutral;
            rough.CrimeIndex = 60f;
            Assert.That(LandValue.Index(rough) / LandValue.Index(calm), Is.EqualTo(1f - LandValue.CrimeLoss).Within(1e-4));
            rough.CrimeIndex = 8f;
            Assert.That(LandValue.Index(rough), Is.EqualTo(LandValue.Index(calm)), "a little crime costs nothing");
        }

        static byte[] Bytes(NumberLayer layer)
        {
            var stream = new MemoryStream();
            layer.Write(new BinaryWriter(stream));
            return stream.ToArray();
        }
    }
}
