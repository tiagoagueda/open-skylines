using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>Surveying natural resources (issue #133, <see cref="ResourceSurveys"/>).</summary>
    public class ResourceSurveysTests
    {
        const float Size = 8_000f;

        static ResourceDeposits Deposits(GeologyUnit unit = GeologyUnit.CoalMeasures, uint seed = 3) =>
            new ResourceDeposits(new GeologyModel(seed, 0f, (x, z) => unit, (x, z) => 120f), new NumberLayerSet(0f, 0f, Size, Size, 8f));

        [Test]
        public void BoreholesCostMoreAndTakeLongerThanGeophysicsButAreSurer()
        {
            ResourceSurveys.Quote(SurveyMethod.Geophysics, 1000, out long geoCents, out int geoDays);
            ResourceSurveys.Quote(SurveyMethod.Boreholes, 1000, out long boreCents, out int boreDays);
            Assert.That(boreCents, Is.GreaterThan(geoCents * 5));
            Assert.That(boreDays, Is.GreaterThan(geoDays));
            Assert.That(ResourceSurveys.UncertaintyPermille(SurveyMethod.Boreholes), Is.LessThan(ResourceSurveys.UncertaintyPermille(SurveyMethod.Geophysics)));
            Assert.That(ResourceSurveys.MaxRadius(SurveyMethod.Geophysics), Is.GreaterThan(ResourceSurveys.MaxRadius(SurveyMethod.Boreholes)));
            ResourceSurveys.Quote(SurveyMethod.Boreholes, 1_000_000, out _, out int longest);
            Assert.That(longest, Is.EqualTo(ResourceSurveys.MaxDays));
            Assert.That(ResourceSurveys.ClampRadius(SurveyMethod.Boreholes, 5_000f), Is.EqualTo(ResourceSurveys.MaxRadius(SurveyMethod.Boreholes)));
            Assert.That(ResourceSurveys.TryParse("boreholes", out SurveyMethod m) && m == SurveyMethod.Boreholes, Is.True);
            Assert.That(ResourceSurveys.TryParse("magic", out _), Is.False);
        }

        [Test]
        public void ASurveyRevealsItsCellsOverItsDays()
        {
            ResourceDeposits deposits = Deposits();
            var surveys = new ResourceSurveys();
            SurveyJob job = surveys.Commission(deposits, SurveyMethod.Geophysics, 4_000f, 4_000f, 300f, today: 100);
            Assert.That(job.Cells, Is.GreaterThan(200));
            Assert.That(job.Days, Is.GreaterThan(1));
            Assert.That(job.CostCents, Is.GreaterThan(0));

            List<(int i, int j)> cells = deposits.CellsAround(4_000f, 4_000f, job.Radius);
            (int i0, int j0) = cells[0];
            (int iLast, int jLast) = cells[cells.Count - 1];
            Assert.That(deposits.IsSurveyed(ResourceKind.Coal, i0, j0), Is.False, "nothing is known before the survey starts");

            surveys.Step(deposits, 100);
            Assert.That(job.CellsDone, Is.EqualTo(0));
            surveys.Step(deposits, 100 + job.Days / 2);
            Assert.That(job.CellsDone, Is.GreaterThan(0).And.LessThan(job.Cells), "half way, part is done");
            Assert.That(deposits.IsSurveyed(ResourceKind.Coal, i0, j0), Is.True);
            Assert.That(deposits.IsSurveyed(ResourceKind.Coal, iLast, jLast), Is.False);

            surveys.Step(deposits, job.EndDay);
            Assert.That(surveys.Jobs, Is.Empty, "a finished survey leaves the list");
            Assert.That(surveys.Finished, Is.EqualTo(1));
            Assert.That(deposits.IsSurveyed(ResourceKind.Coal, iLast, jLast), Is.True);
            Assert.That(deposits.IsSurveyed(ResourceKind.Oil, iLast, jLast), Is.True, "every kind is surveyed");

            int u = ResourceSurveys.UncertaintyPermille(SurveyMethod.Geophysics);
            foreach ((int i, int j) in cells)
            {
                Assert.That(deposits.UncertaintyAt(ResourceKind.Coal, i, j), Is.EqualTo(u));
                float truth = deposits.Original(ResourceKind.Coal, i, j);
                Assert.That(deposits.KnownOriginal(ResourceKind.Coal, i, j), Is.EqualTo(truth).Within(truth * u / 1000f + 1e-3f));
            }

            (int fi, int fj) = (0, 0);
            Assert.That(deposits.IsSurveyed(ResourceKind.Coal, fi, fj), Is.False, "outside the disc stays unknown");
        }

        [Test]
        public void BoreholesSharpenGeophysicsAndNeverTheOtherWayRound()
        {
            ResourceDeposits deposits = Deposits();
            var surveys = new ResourceSurveys();
            surveys.Commission(deposits, SurveyMethod.Boreholes, 2_000f, 2_000f, 100f, today: 0, instant: true);
            List<(int i, int j)> cells = deposits.CellsAround(2_000f, 2_000f, 100f);
            float[] before = new float[cells.Count];
            for (int n = 0; n < cells.Count; n++) before[n] = deposits.KnownOriginal(ResourceKind.Coal, cells[n].i, cells[n].j);

            surveys.Commission(deposits, SurveyMethod.Geophysics, 2_000f, 2_000f, 400f, today: 0, instant: true);
            for (int n = 0; n < cells.Count; n++)
            {
                Assert.That(deposits.UncertaintyAt(ResourceKind.Coal, cells[n].i, cells[n].j), Is.EqualTo(ResourceSurveys.UncertaintyPermille(SurveyMethod.Boreholes)));
                Assert.That(deposits.KnownOriginal(ResourceKind.Coal, cells[n].i, cells[n].j), Is.EqualTo(before[n]));
            }

            Assert.That(surveys.Jobs, Is.Empty, "instant surveys finish when commissioned");
        }

        [Test]
        public void TheSameSurveyFindsTheSameOnEveryMachine()
        {
            ResourceDeposits a = Deposits(), b = Deposits();
            var sa = new ResourceSurveys();
            var sb = new ResourceSurveys();
            sa.Commission(a, SurveyMethod.Geophysics, 3_000f, 5_000f, 250f, today: 10);
            sb.Commission(b, SurveyMethod.Geophysics, 3_000f, 5_000f, 250f, today: 10);
            // One steps day by day, the other jumps to the end: they agree.
            for (long day = 10; day <= 60; day++) sa.Step(a, day);
            sb.Step(b, 60);
            foreach ((int i, int j) in a.CellsAround(3_000f, 5_000f, 250f))
            {
                Assert.That(b.KnownOriginal(ResourceKind.Coal, i, j), Is.EqualTo(a.KnownOriginal(ResourceKind.Coal, i, j)));
            }
        }

        [Test]
        public void SurveysInProgressSaveAndCarryOn()
        {
            ResourceDeposits deposits = Deposits();
            var surveys = new ResourceSurveys();
            SurveyJob job = surveys.Commission(deposits, SurveyMethod.Boreholes, 4_000f, 4_000f, 200f, today: 5);
            surveys.Step(deposits, 5 + job.Days / 3);
            int done = job.CellsDone;
            Assert.That(done, Is.GreaterThan(0));

            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true)) surveys.Write(w);
            stream.Position = 0;
            ResourceSurveys read;
            using (var r = new BinaryReader(stream)) read = ResourceSurveys.Read(r);

            Assert.That(read.NextId, Is.EqualTo(surveys.NextId));
            Assert.That(read.Jobs.Count, Is.EqualTo(1));
            SurveyJob back = read.Jobs[0];
            Assert.That(back.Method, Is.EqualTo(SurveyMethod.Boreholes));
            Assert.That((back.X, back.Z, back.Radius, back.StartDay, back.Days, back.CostCents, back.Cells, back.CellsDone),
                Is.EqualTo((job.X, job.Z, job.Radius, job.StartDay, job.Days, job.CostCents, job.Cells, done)));

            read.Step(deposits, back.EndDay);
            Assert.That(read.Jobs, Is.Empty);
            Assert.That(read.Finished, Is.EqualTo(1));
        }
    }
}
