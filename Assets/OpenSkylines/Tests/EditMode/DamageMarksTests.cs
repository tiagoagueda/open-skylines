using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Fire and flood on buildings (<see cref="DamageMarks"/>, issue #391):
    /// scorch and burnt-out shells from the fire record, wet walls and stains
    /// from the flood record, a disaster's damage (#360) kept until repaired,
    /// the asset's degradation list honoured, and flames that follow the
    /// fire's intensity and the movement clock alone.
    /// </summary>
    public sealed class DamageMarksTests
    {
        const long Day = 24L * 3600 * 1000;

        static AssetAnimation Showing(params string[] states)
        {
            var a = new AssetAnimation();
            a.SetDegradation(states.Length == 0 ? "none" : string.Join(", ", states));
            return a;
        }

        static FloodDamageRecord Flood(int depthMm, bool wet, long repairUntilMs) =>
            new FloodDamageRecord { ChargedDepthMm = depthMm, DamagePermille = 300, Wet = wet, RepairUntilMs = repairUntilMs };

        [Test]
        public void AnUndamagedBuildingShowsNothing()
        {
            DamageLook look = DamageMarks.For(FireState.None, 0, 0, default, 0);
            Assert.That(look.IsNone, Is.True);
            Assert.That(look.MaterialIndex, Is.EqualTo(0));
            Assert.That(default(DamageLook).IsNone, Is.True);
        }

        [Test]
        public void FireMarksFollowTheFireRecord()
        {
            DamageLook young = DamageMarks.For(FireState.Burning, 5, 40, default, 0);
            Assert.That(young.Burning, Is.True);
            Assert.That(young.IntensityPercent, Is.EqualTo(40));
            Assert.That(young.Fire, Is.EqualTo(FireMark.None), "a fire just lit has not blackened it yet");

            DamageLook fierce = DamageMarks.For(FireState.Burning, DamageMarks.ScorchedWhileBurningFrom, 90, default, 0);
            Assert.That(fierce.Fire, Is.EqualTo(FireMark.Scorched));

            DamageLook after = DamageMarks.For(FireState.Damaged, 30, 0, default, 0);
            Assert.That(after.Burning, Is.False);
            Assert.That(after.IntensityPercent, Is.EqualTo(0));
            Assert.That(after.Fire, Is.EqualTo(FireMark.Scorched));

            DamageLook lost = DamageMarks.For(FireState.BurntOut, 100, 0, default, 0);
            Assert.That(lost.Fire, Is.EqualTo(FireMark.Shell));
            Assert.That(lost.MaterialIndex, Is.EqualTo(2));
        }

        [Test]
        public void FloodMarksFollowTheFloodRecord()
        {
            long now = 10 * Day;
            DamageLook wet = DamageMarks.For(FireState.None, 0, 0, Flood(400, true, now + 20 * Day), now);
            Assert.That(wet.Flood, Is.EqualTo(FloodMark.Wet));
            Assert.That(wet.WaterLineM, Is.EqualTo((400 + FloodDamage.DoorstepMm) / 1000f).Within(1e-5f), "inside depth plus the doorstep");

            DamageLook dried = DamageMarks.For(FireState.None, 0, 0, Flood(400, false, now + Day), now);
            Assert.That(dried.Flood, Is.EqualTo(FloodMark.Stained));
            Assert.That(dried.WaterLineM, Is.EqualTo(wet.WaterLineM));
            Assert.That(dried.MaterialIndex, Is.EqualTo(0), "flood marks are drawn over the walls, not in the materials");

            DamageLook repaired = DamageMarks.For(FireState.None, 0, 0, Flood(400, false, now - 1), now);
            Assert.That(repaired.Flood, Is.EqualTo(FloodMark.None));
            Assert.That(repaired.WaterLineM, Is.EqualTo(0f));

            Assert.That(DamageMarks.WaterLineM(1), Is.GreaterThanOrEqualTo(DamageMarks.LowestWaterLineM));
            Assert.That(DamageMarks.WaterLineM(0), Is.EqualTo(0f));
        }

        [Test]
        public void TheDegradationListIsHonoured()
        {
            long now = Day;
            FloodDamageRecord flood = Flood(800, false, now + Day);
            DamageLook none = DamageMarks.For(FireState.BurntOut, 100, 0, flood, now, Showing());
            Assert.That(none.Fire, Is.EqualTo(FireMark.None));
            Assert.That(none.Flood, Is.EqualTo(FloodMark.None));

            DamageLook fireOnly = DamageMarks.For(FireState.Damaged, 40, 0, flood, now, Showing("fire"));
            Assert.That(fireOnly.Fire, Is.EqualTo(FireMark.Scorched));
            Assert.That(fireOnly.Flood, Is.EqualTo(FloodMark.None));

            DamageLook floodOnly = DamageMarks.For(FireState.Damaged, 40, 0, flood, now, Showing("flood", "ageing"));
            Assert.That(floodOnly.Fire, Is.EqualTo(FireMark.None));
            Assert.That(floodOnly.Flood, Is.EqualTo(FloodMark.Stained));

            // The flames of a fire burning now show even on a building kept pristine: they are the event, not a mark.
            Assert.That(DamageMarks.For(FireState.Burning, 50, 60, default, now, Showing()).Burning, Is.True);
            Assert.That(DamageMarks.For(FireState.BurntOut, 100, 0, default, now, new AssetAnimation()).Fire, Is.EqualTo(FireMark.Shell), "no list: shows all");
        }

        [Test]
        public void ADisastersDamageShowsUntilRepaired()
        {
            DamageLook clean = default;
            DamageLook burnt = DamageMarks.WithDisaster(clean, DisasterHazard.Fire | DisasterHazard.Shaking, 500);
            Assert.That(burnt.Fire, Is.EqualTo(FireMark.Scorched));
            Assert.That(burnt.Flood, Is.EqualTo(FloodMark.None));
            Assert.That(DamageMarks.WithDisaster(clean, DisasterHazard.Fire, 950).Fire, Is.EqualTo(FireMark.Shell));

            DamageLook flooded = DamageMarks.WithDisaster(clean, DisasterHazard.Water, 600);
            Assert.That(flooded.Flood, Is.EqualTo(FloodMark.Stained));
            Assert.That(flooded.WaterLineM, Is.GreaterThan(DamageMarks.DisasterWaterLineM(100)));

            // Too slight to need repairs: nothing shows; a quake alone leaves no fire or flood marks.
            Assert.That(DamageMarks.WithDisaster(clean, DisasterHazard.Fire, DamageRules.DamagedFrom - 1).IsNone, Is.True);
            Assert.That(DamageMarks.WithDisaster(clean, DisasterHazard.Shaking, 800).IsNone, Is.True);

            // Marks only grow, and the building's own flood record keeps its water line.
            DamageLook shell = new DamageLook(FireMark.Shell, FloodMark.Wet, false, 0, 0.5f);
            DamageLook both = DamageMarks.WithDisaster(shell, DisasterHazard.Fire | DisasterHazard.Water, 200);
            Assert.That(both.Fire, Is.EqualTo(FireMark.Shell));
            Assert.That(both.Flood, Is.EqualTo(FloodMark.Wet));
            Assert.That(both.WaterLineM, Is.EqualTo(0.5f));

            Assert.That(DamageMarks.WithDisaster(clean, DisasterHazard.Fire | DisasterHazard.Water, 700, Showing("ageing")).IsNone, Is.True);
        }

        [Test]
        public void ScorchBlackensAndDulls()
        {
            Assert.That(DamageMarks.Scorch(0.8f, 0.7f, 0.6f, FireMark.None), Is.EqualTo((0.8f, 0.7f, 0.6f)));
            (float r, float g, float b) = DamageMarks.Scorch(0.8f, 0.7f, 0.6f, FireMark.Scorched);
            (float sr, float sg, float sb) = DamageMarks.Scorch(0.8f, 0.7f, 0.6f, FireMark.Shell);
            Assert.That(r + g + b, Is.LessThan(0.8f + 0.7f + 0.6f));
            Assert.That(sr + sg + sb, Is.LessThan(r + g + b), "a shell is darker than scorch");
            Assert.That(DamageMarks.Smoothness(0.6f, FireMark.Shell), Is.LessThan(DamageMarks.Smoothness(0.6f, FireMark.Scorched)));
            Assert.That(DamageMarks.Smoothness(0.6f, FireMark.None), Is.EqualTo(0.6f));
        }

        [Test]
        public void FlamesFollowTheFireAndTheClockAlone()
        {
            Flame a = DamageMarks.FlameAt(1, 123.45, 0.3f, 70);
            Flame b = DamageMarks.FlameAt(1, 123.45, 0.3f, 70);
            Assert.That(a.Height, Is.EqualTo(b.Height));
            Assert.That(a.Brightness, Is.EqualTo(b.Brightness));
            Assert.That(DamageMarks.FlameAt(0, 5.0, 0.2f, 0).Brightness, Is.EqualTo(0f), "no fire, no flames");

            // Over a while, a fierce fire's flames stand taller than a small one's.
            float small = 0f, fierce = 0f;
            for (int i = 0; i < 200; i++)
            {
                double t = i * 0.05;
                for (int k = 0; k < DamageMarks.TonguesPerPoint; k++)
                {
                    small += DamageMarks.FlameAt(k, t, 0.6f, 10).Height;
                    fierce += DamageMarks.FlameAt(k, t, 0.6f, 100).Height;
                    Flame f = DamageMarks.FlameAt(k, t, 0.6f, 100);
                    Assert.That(f.Brightness, Is.InRange(0f, 1f));
                    Assert.That(f.Height, Is.GreaterThan(0f));
                }
            }

            Assert.That(fierce, Is.GreaterThan(small * 1.5f));
            Assert.That(DamageMarks.Strength(100), Is.EqualTo(1f).Within(1e-6f));
            Assert.That(DamageMarks.Strength(1), Is.GreaterThan(0.25f), "a fire just lit still shows");
        }

        [Test]
        public void FirePointsGrowWithTheRoofAndStayOnIt()
        {
            Assert.That(DamageMarks.FirePoints(4f, 5f), Is.EqualTo(1));
            Assert.That(DamageMarks.FirePoints(30f, 20f), Is.EqualTo(5));
            Assert.That(DamageMarks.FirePoint(0, 1, 0.4f), Is.EqualTo((0f, 0f)));
            for (int i = 0; i < 5; i++)
            {
                (float x, float y) = DamageMarks.FirePoint(i, 5, 0.37f);
                Assert.That(x, Is.InRange(-1f, 1f));
                Assert.That(y, Is.InRange(-1f, 1f));
            }
        }

        [Test]
        public void FireSmokeIsDarkAndRisesOnTheWind()
        {
            Assert.That(DamageMarks.FireSmoke.Shade, Is.LessThan(Plumes.Smoke.Shade), "darker than chimney smoke");
            Assert.That(DamageMarks.FireSmoke.Radius, Is.GreaterThan(Plumes.Smoke.Radius));
            bool shows = false;
            for (int i = 0; i < DamageMarks.FireSmoke.Puffs; i++)
            {
                Puff p = Plumes.At(DamageMarks.FireSmoke, i, 37.0, 0.5f, DamageMarks.Strength(80), WindField.Calm);
                if (p.Opacity > 0f)
                {
                    shows = true;
                    Assert.That(p.Y, Is.GreaterThan(0f));
                }
            }

            Assert.That(shows, Is.True);
        }
    }
}
