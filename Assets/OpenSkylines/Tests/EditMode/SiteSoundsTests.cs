using System;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Presentation.Audio;

namespace OpenSkylines.Tests
{
    /// <summary>The cranes and drills of building sites (issue #794).</summary>
    public sealed class SiteSoundsTests
    {
        static SiteShape Block => new SiteShape
        {
            Width = 20f, Depth = 15f, WallHeight = 18f, Height = 20f, Floors = 6, BasementLevels = 1, BasementDepth = 3f,
        };

        static SiteLook At(SitePhase phase)
        {
            for (float p = 0f; p < 1f; p += 0.001f)
            {
                SiteLook look = SiteStages.Construction(Block, p);
                if (look.Phase == phase) return look;
            }

            throw new InvalidOperationException("no " + phase);
        }

        [Test]
        public void ACraneIsHeardWhereOneStandsAndDrillsWhileThereIsWork()
        {
            Assert.That(SiteSoundRules.HasCrane(At(SitePhase.Structure)), Is.True);
            Assert.That(SiteSoundRules.HasCrane(At(SitePhase.Excavation)), Is.False);
            Assert.That(SiteSoundRules.HasCrane(At(SitePhase.Finishing)), Is.False);
            Assert.That(SiteSoundRules.Drilling(At(SitePhase.SetUp)), Is.EqualTo(0f));
            Assert.That(SiteSoundRules.Drilling(At(SitePhase.Foundations)), Is.GreaterThan(SiteSoundRules.Drilling(At(SitePhase.Finishing))));
            Assert.That(SiteSoundRules.Drilling(At(SitePhase.Finishing)), Is.GreaterThan(0f));

            SiteLook finished = SiteStages.Construction(Block, 1f);
            Assert.That(SiteSoundRules.HasCrane(finished), Is.False);
            Assert.That(SiteSoundRules.Drilling(finished), Is.EqualTo(0f));

            SiteLook coming = SiteStages.Demolition(Block, 0.5f, Block.WallHeight);
            Assert.That(SiteSoundRules.HasCrane(coming), Is.False);
            Assert.That(SiteSoundRules.Drilling(coming), Is.EqualTo(1f));
            Assert.That(SiteSoundRules.Drilling(SiteStages.Demolition(Block, 1f, Block.WallHeight)), Is.EqualTo(0f));
        }

        [Test]
        public void SitesAreQuietAtNight()
        {
            Assert.That(SiteSoundRules.Working(3f), Is.False);
            Assert.That(SiteSoundRules.Working(SiteSoundRules.WorkFromHour), Is.True);
            Assert.That(SiteSoundRules.Working(12f), Is.True);
            Assert.That(SiteSoundRules.Working(SiteSoundRules.WorkToHour), Is.False);
        }

        [Test]
        public void EachSiteWorksInBurstsOfItsOwn()
        {
            foreach (SiteSoundKind kind in new[] { SiteSoundKind.Crane, SiteSoundKind.Drill })
            {
                int on = Enumerable.Range(0, 2000).Count(t => SiteSoundRules.InBurst(kind, 7, t * 0.5));
                Assert.That(on, Is.InRange(500, 1400), kind + " works and rests");
                Assert.That(Enumerable.Range(0, 200).Any(t => SiteSoundRules.InBurst(kind, 7, t) != SiteSoundRules.InBurst(kind, 8, t)), Is.True,
                    kind + ": two sites are not in step");
            }
        }

        [Test]
        public void TheSynthesisedLoopsAreDeterministicAndNeverClip()
        {
            foreach (SiteSoundKind kind in new[] { SiteSoundKind.Crane, SiteSoundKind.Drill })
            {
                float[] samples = SiteSynth.Render(kind);
                Assert.That(samples.Length, Is.EqualTo((int)(SiteSynth.SampleRate * SiteSynth.Seconds)));
                Assert.That(samples.Max(s => Math.Abs(s)), Is.EqualTo(0.8f).Within(0.001f));
                Assert.That(SiteSynth.Render(kind), Is.EqualTo(samples));
                Assert.That(SiteSoundRules.IsSiteSound(SiteSoundRules.SoundId(kind)), Is.True);
            }
        }
    }
}
