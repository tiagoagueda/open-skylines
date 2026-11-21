using System;
using NUnit.Framework;
using OpenSkylines.Core.Zoning;

namespace OpenSkylines.Tests
{
    /// <summary>The stages building and demolition sites go through (SiteStages), Unity-free.</summary>
    public class SiteStagesTests
    {
        static SiteShape House => new SiteShape { Width = 10, Depth = 9, WallHeight = 5.8f, Height = 10.4f, Floors = 2, BasementLevels = 1, BasementDepth = 3f };
        static SiteShape Block => new SiteShape { Width = 22, Depth = 15, WallHeight = 18f, Height = 21.6f, Floors = 6, BasementLevels = 2, BasementDepth = 6f };

        [Test]
        public void ConstructionGoesThroughEveryPhaseInOrder()
        {
            SitePhase last = SitePhase.SetUp;
            bool[] seen = new bool[7];
            for (int i = 0; i <= 1000; i++)
            {
                SiteLook look = SiteStages.Construction(Block, i / 1000f);
                Assert.That(look.Phase, Is.GreaterThanOrEqualTo(last), $"progress {i / 1000f}");
                last = look.Phase;
                seen[(int)look.Phase] = true;
            }

            Assert.That(seen, Is.All.True);
            Assert.That(SiteStages.Construction(Block, 1f).Phase, Is.EqualTo(SitePhase.Done));
            Assert.That(SiteStages.Construction(Block, 0f).Phase, Is.EqualTo(SitePhase.SetUp));
        }

        [Test]
        public void TheFrameRisesAStoreyAtATimeAndNeverShrinks()
        {
            float lastFrame = 0f;
            int lastFloors = 0;
            for (int i = 0; i < 1000; i++)
            {
                SiteLook look = SiteStages.Construction(Block, i / 1000f);
                Assert.That(look.FrameHeight, Is.GreaterThanOrEqualTo(lastFrame));
                Assert.That(look.FloorsUp, Is.GreaterThanOrEqualTo(lastFloors));
                Assert.That(look.FrameHeight, Is.LessThanOrEqualTo(Block.WallHeight + 0.001f));
                if (look.Phase == SitePhase.Structure)
                {
                    Assert.That(look.FrameHeight, Is.EqualTo(look.FloorsUp * Block.FloorHeight).Within(0.001f), "whole storeys");
                    Assert.That(look.ScaffoldHeight, Is.GreaterThan(look.FrameHeight), "scaffolding a little above the top deck");
                }

                lastFrame = look.FrameHeight;
                lastFloors = look.FloorsUp;
            }
        }

        [Test]
        public void TheSiteShowsWhatEachPhaseNeeds()
        {
            SiteLook dig = Find(Block, SitePhase.Excavation, 0.5f);
            Assert.That(dig.Excavator, Is.True);
            Assert.That(dig.PitDepth, Is.GreaterThan(0f).And.LessThanOrEqualTo(Block.BasementDepth));
            Assert.That(dig.ShowBuilding, Is.False);

            SiteLook frame = Find(Block, SitePhase.Structure, 0.5f);
            Assert.That(frame.TowerCrane, Is.True, "six storeys need a tower crane");
            Assert.That(frame.CraneHeight, Is.GreaterThan(Block.Height), "the hook clears the roof");
            Assert.That(frame.ShowBuilding, Is.False);
            Assert.That(frame.Hoarding, Is.True);

            SiteLook envelope = Find(Block, SitePhase.Envelope, 0.5f);
            Assert.That(envelope.ShowBuilding, Is.True, "walls and windows go on");
            Assert.That(envelope.ScaffoldHeight, Is.GreaterThan(Block.WallHeight));

            SiteLook finishing = Find(Block, SitePhase.Finishing, 0.9f);
            Assert.That(finishing.TowerCrane || finishing.ScaffoldHeight > 0f, Is.False, "crane and scaffolding are gone for the fit-out");
            Assert.That(finishing.Hoarding, Is.True);

            SiteLook house = Find(House, SitePhase.Structure, 0.5f);
            Assert.That(house.TowerCrane, Is.False);
            Assert.That(house.MobileCrane, Is.True, "a house makes do with a mobile crane");
        }

        [Test]
        public void MoreBasementsMeanLongerDigging()
        {
            Span<float> shallow = stackalloc float[6];
            Span<float> deep = stackalloc float[6];
            SiteShape one = Block;
            one.BasementLevels = 1;
            SiteShape three = Block;
            three.BasementLevels = 3;
            SiteStages.ConstructionWeights(one, shallow);
            SiteStages.ConstructionWeights(three, deep);
            Assert.That(deep[(int)SitePhase.Excavation], Is.GreaterThan(shallow[(int)SitePhase.Excavation]));
            float sum = 0f;
            foreach (float w in deep) sum += w;
            Assert.That(sum, Is.EqualTo(1f).Within(1e-5f));
        }

        [Test]
        public void DemolitionTakesTheBuildingDownFromTheTop()
        {
            float lastFrame = float.MaxValue;
            DemolitionPhase lastPhase = DemolitionPhase.StripOut;
            bool sawRubble = false;
            for (int i = 0; i <= 1000; i++)
            {
                SiteLook look = SiteStages.Demolition(Block, i / 1000f, Block.WallHeight);
                Assert.That(look.IsDemolition, Is.True);
                Assert.That(look.Demolition, Is.GreaterThanOrEqualTo(lastPhase));
                lastPhase = look.Demolition;
                if (look.Demolition == DemolitionPhase.TakeDown)
                {
                    Assert.That(look.FrameHeight, Is.LessThanOrEqualTo(lastFrame));
                    Assert.That(look.FrameHeight, Is.LessThan(Block.WallHeight), "the top storey comes off first");
                    Assert.That(look.ShowBuilding, Is.False);
                    Assert.That(look.DemolitionExcavator, Is.True);
                    lastFrame = look.FrameHeight;
                    sawRubble |= look.RubbleHeight > 0f;
                }
            }

            Assert.That(sawRubble, Is.True);
            SiteLook start = SiteStages.Demolition(Block, 0.01f, Block.WallHeight);
            Assert.That(start.ShowBuilding, Is.True, "stripped out behind the hoarding first");
            SiteLook netted = SiteStages.Demolition(Block, 0.12f, Block.WallHeight);
            Assert.That(netted.Netting, Is.True);
            SiteLook end = SiteStages.Demolition(Block, 0.99f, Block.WallHeight);
            Assert.That(end.Demolition, Is.EqualTo(DemolitionPhase.Clearance));
            Assert.That(end.FrameHeight, Is.EqualTo(0f));
            Assert.That(end.RubbleHeight, Is.EqualTo(0f), "rubble carted away");
            Assert.That(SiteStages.Demolition(Block, 0.999f, Block.WallHeight).PitDepth, Is.LessThan(0.2f), "pit filled");
            Assert.That(SiteStages.Demolition(Block, 1f, Block.WallHeight).Demolition, Is.EqualTo(DemolitionPhase.Done));
        }

        [Test]
        public void ASiteAbandonedBeforeItRoseIsOnlyCleared()
        {
            SiteLook look = SiteStages.Demolition(Block, 0.05f, 0f);
            Assert.That(look.Demolition, Is.EqualTo(DemolitionPhase.Clearance));
            Assert.That(look.DemolitionExcavator, Is.False);
        }

        [Test]
        public void DemolitionDaysAreRealistic()
        {
            // The default ruleset's rates (core.rules default.lua, construction.demolition_*).
            int Days(int floors, int basements, float area) => SiteStages.DemolitionDays(7, 4, 6, 0.3f, floors, basements, area);
            Assert.That(Days(2, 1, 180), Is.InRange(14, 28), "a house: two to four weeks");
            Assert.That(Days(6, 1, 3000), Is.InRange(35, 75), "a six-storey block: one to two and a half months");
            Assert.That(Days(23, 3, 30000), Is.InRange(150, 250), "a tower: half a year or so");
            Assert.That(SiteStages.DemolitionDays(0, 0, 0, 0, 0, 0, 0), Is.EqualTo(1), "at least a day");
        }

        [Test]
        public void TheSameProgressGivesTheSameSite()
        {
            for (int i = 0; i < 100; i++)
            {
                float p = i / 99f;
                Assert.That(SiteStages.Construction(Block, p), Is.EqualTo(SiteStages.Construction(Block, p)));
                Assert.That(SiteStages.Demolition(House, p, House.WallHeight), Is.EqualTo(SiteStages.Demolition(House, p, House.WallHeight)));
            }

            Assert.That(SiteStages.Construction(Block, float.NaN).Phase, Is.EqualTo(SitePhase.SetUp));
        }

        static SiteLook Find(SiteShape shape, SitePhase phase, float within)
        {
            float first = -1f, last = -1f;
            for (int i = 0; i <= 10000; i++)
            {
                if (SiteStages.Construction(shape, i / 10000f).Phase != phase) continue;
                if (first < 0f) first = i / 10000f;
                last = i / 10000f;
            }

            Assert.That(first, Is.GreaterThanOrEqualTo(0f), $"{phase} never happens");
            return SiteStages.Construction(shape, first + (last - first) * within);
        }
    }
}
