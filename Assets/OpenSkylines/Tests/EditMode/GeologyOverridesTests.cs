using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>The scenario editor's per-cell strata depths and water table (issue #132): the codes and how the model applies them.</summary>
    public class GeologyOverridesTests
    {
        static GeologyModel Model(GeologyUnit unit, float height, float strataScale = 0f, float waterDepth = float.NaN) =>
            new GeologyModel(7, 0f, (x, z) => unit, (x, z) => height)
            {
                StrataScaleAt = (x, z) => x < 0f ? 0f : strataScale,
                WaterTableDepthAt = (x, z) => x < 0f ? float.NaN : waterDepth,
            };

        [Test]
        public void CodesRoundTrip()
        {
            Assert.That(GeologyOverrides.StrataScale(GeologyOverrides.Natural), Is.EqualTo(0f));
            Assert.That(float.IsNaN(GeologyOverrides.WaterTableDepth(GeologyOverrides.Natural)));
            Assert.That(GeologyOverrides.StrataCode(0f), Is.EqualTo(GeologyOverrides.Natural));
            Assert.That(GeologyOverrides.WaterTableCode(float.NaN), Is.EqualTo(GeologyOverrides.Natural));

            foreach (float s in GeologyOverrides.StrataScales)
            {
                Assert.That(GeologyOverrides.StrataScale(GeologyOverrides.StrataCode(s)), Is.EqualTo(s).Within(1e-4f), s.ToString());
            }

            foreach (float d in GeologyOverrides.WaterTableDepths)
            {
                byte code = GeologyOverrides.WaterTableCode(d);
                Assert.That(code, Is.GreaterThan(0).And.LessThanOrEqualTo(GeologyOverrides.MaxCode));
                Assert.That(GeologyOverrides.WaterTableDepth(code), Is.EqualTo(d).Within(1e-4f), d.ToString());
            }

            Assert.That(GeologyOverrides.WaterTableDepth(GeologyOverrides.WaterTableCode(3.14f)), Is.EqualTo(3.1f).Within(1e-4f), "10 cm steps near the surface");
            Assert.That(GeologyOverrides.WaterTableDepth(GeologyOverrides.WaterTableCode(500f)), Is.EqualTo(GeologyOverrides.MaxWaterTableDepth));
            Assert.That(GeologyOverrides.StrataCode(1000f), Is.EqualTo(GeologyOverrides.MaxCode), "never the layers' 255 marker");
            for (int c = 1; c <= GeologyOverrides.MaxCode; c++)
            {
                Assert.That(GeologyOverrides.WaterTableDepth((byte)c), Is.GreaterThanOrEqualTo(GeologyOverrides.WaterTableDepth((byte)(c - 1 == 0 ? 1 : c - 1))));
            }
        }

        [Test]
        public void SteppingGoesThroughNaturalAndTheSteps()
        {
            byte code = GeologyOverrides.Natural;
            code = GeologyOverrides.Step(GeologyEdit.WaterTable, code, up: true);
            Assert.That(GeologyOverrides.WaterTableDepth(code), Is.EqualTo(0f));
            code = GeologyOverrides.Step(GeologyEdit.WaterTable, code, up: true);
            Assert.That(GeologyOverrides.WaterTableDepth(code), Is.EqualTo(0.5f).Within(1e-4f));
            code = GeologyOverrides.Step(GeologyEdit.WaterTable, code, up: false);
            code = GeologyOverrides.Step(GeologyEdit.WaterTable, code, up: false);
            Assert.That(code, Is.EqualTo(GeologyOverrides.Natural));

            byte top = GeologyOverrides.StrataCode(GeologyOverrides.StrataScales.Last());
            Assert.That(GeologyOverrides.Step(GeologyEdit.Strata, top, up: true), Is.EqualTo(top), "stays at the last step");
            Assert.That(GeologyOverrides.StrataScale(GeologyOverrides.Step(GeologyEdit.Strata, GeologyOverrides.StrataCode(1.1f), up: true)), Is.EqualTo(1.25f).Within(1e-4f), "between steps: the next one");
        }

        [Test]
        public void StrataScaleSetsEveryLayerButTheLast()
        {
            GeologyUnitDef def = GeologyUnits.Get(GeologyUnit.ClayVale);
            GroundColumn natural = Model(GeologyUnit.ClayVale, 50f).ColumnAt(-100f, 0f);
            GroundColumn doubled = Model(GeologyUnit.ClayVale, 50f, strataScale: 2f).ColumnAt(100f, 0f);

            Assert.That(doubled.Strata.Count, Is.EqualTo(def.Strata.Length));
            for (int i = 0; i < def.Strata.Length - 1; i++)
            {
                Assert.That(doubled.Strata[i].Thickness, Is.EqualTo(def.Strata[i].Thickness * 2f).Within(1e-3f), i.ToString());
            }

            float typical = def.Strata.Sum(s => s.Thickness);
            Assert.That(doubled.DepthToRock(), Is.GreaterThan(natural.DepthToRock()));
            Assert.That(50f - doubled.Strata.Last().TopY, Is.EqualTo(typical * 2f).Within(1e-2f), "the bedrock starts twice as deep");
            Assert.That(doubled.Strata.Last().BottomY, Is.EqualTo(GroundColumn.DeepY));
        }

        [Test]
        public void WaterTableIsTakenAsSetAndTheGroundwaterFollows()
        {
            GeologyModel model = Model(GeologyUnit.Chalk, 80f, waterDepth: 1.5f);
            Assert.That(model.ColumnAt(100f, 0f).WaterTableY, Is.EqualTo(78.5f).Within(1e-4f));
            Assert.That(model.ColumnAt(-100f, 0f).WaterTableY, Is.LessThan(70f), "chalk's own table is deep");

            // Below the sea the editor's table is not lifted to sea level either.
            Assert.That(Model(GeologyUnit.CoastalMarsh, -3f, waterDepth: 2f).ColumnAt(10f, 0f).WaterTableY, Is.EqualTo(-5f).Within(1e-4f));

            var groundwater = new GeologyGroundwater(model);
            Assert.That(groundwater.NaturalTableMm(100f, 0f), Is.EqualTo(78_500));
            Assert.That(groundwater.BoreholeYieldMlPerS(100f, 0f, 50), Is.GreaterThan(groundwater.BoreholeYieldMlPerS(-100f, 0f, 50)), "more saturated chalk to draw on");
        }
    }
}
