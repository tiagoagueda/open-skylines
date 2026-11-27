using System;
using System.Collections.Generic;
using System.Numerics;
using NUnit.Framework;
using OpenSkylines.Core.Underground;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// A tunnel's safety works placed along it (#226): as many as the rules
    /// equip it with, spread between the portals, shafts on dry ground, and
    /// their envelopes for the underground index. True scale, metres.
    /// </summary>
    public class TunnelWorksTests
    {
        static readonly TunnelRules Rules = new TunnelRules();

        static RoadTunnelNeeds Road(int lanes, bool oneWay = false) =>
            new RoadTunnelNeeds { Lanes = lanes, OneWay = oneWay, LaneWidth = 3.5f, Clearance = 4.5f };

        /// <summary>A straight tunnel along x, the road <paramref name="depth"/> below flat ground at 0.</summary>
        static List<Vector3> Straight(float length, float depth = 20f)
        {
            var route = new List<Vector3>();
            for (float x = 0f; x <= length + 0.01f; x += 50f) route.Add(new Vector3(x, -depth, 0f));
            return route;
        }

        static float Flat(float x, float z) => 0f;

        static (TunnelEquipment, List<TunnelWork>) Equip(List<Vector3> route, TunnelSection section, bool twoWay,
            Func<float, float, float> surface = null, Func<float, float, float> water = null)
        {
            surface ??= Flat;
            TunnelBrief brief = TunnelWorks.Brief(route, section, rail: false, twoWayBore: twoWay, hardShoulder: false, surface, water);
            TunnelEquipment e = TunnelSafety.Equip(brief, Rules);
            return (e, TunnelWorks.Place(route, e, surface, water));
        }

        static List<TunnelWork> Of(List<TunnelWork> works, TunnelWorkKind kind) => works.FindAll(w => w.Kind == kind);

        [Test]
        public void ASingleBoreGetsStairShaftsEveryFiveHundredMetres()
        {
            List<Vector3> route = Straight(2000f);
            TunnelSection bore = TunnelProfiles.Road(Road(2), TunnelShape.Circular, TunnelLayout.SingleBore, 2000f, DigClass.Soil, Rules);
            (TunnelEquipment e, List<TunnelWork> works) = Equip(route, bore, twoWay: true);

            List<TunnelWork> exits = Of(works, TunnelWorkKind.ExitShaft);
            Assert.That(e.ExitShafts, Is.EqualTo(3));
            Assert.That(exits.Count, Is.EqualTo(e.ExitShafts), "one placed for each the rules count");
            float previous = 0f;
            foreach (TunnelWork w in exits)
            {
                Assert.That(w.Along - previous, Is.LessThanOrEqualTo(Rules.EmergencyExitSpacing + 0.01f));
                previous = w.Along;
            }

            Assert.That(2000f - previous, Is.LessThanOrEqualTo(Rules.EmergencyExitSpacing + 0.01f), "the last one within reach of the portal");

            // The stair shaft reaches the surface beside the bore, and an adit joins them.
            var volumes = new List<UndergroundVolume>();
            TunnelWorks.Volumes(new UndergroundOwner(UndergroundKind.Tunnel, 7), bore, exits[0], volumes);
            Assert.That(volumes.Count, Is.EqualTo(2));
            Assert.That(volumes[0].Top, Is.EqualTo(0f).Within(0.01f));
            Assert.That(volumes[0].Bottom, Is.LessThan(-19f));
            Assert.That(Math.Abs(volumes[0].A.Z), Is.GreaterThan(bore.OuterWidth * 0.5f), "beside the bore, not through it");
            Assert.That(volumes[0].Owner.Index, Is.EqualTo(7));
            Assert.That(TunnelWorks.IsWork(volumes[0].Owner.Detail, out TunnelWorkKind kind), Is.True);
            Assert.That(kind, Is.EqualTo(TunnelWorkKind.ExitShaft));
        }

        [Test]
        public void TwinBoresGetCrossPassagesBetweenTheirWalls()
        {
            List<Vector3> route = Straight(1600f);
            TunnelSection twin = TunnelProfiles.Road(Road(4), TunnelShape.Circular, TunnelLayout.Auto, 1600f, DigClass.Soil, Rules);
            Assert.That(twin.Bores, Is.EqualTo(2));
            (TunnelEquipment e, List<TunnelWork> works) = Equip(route, twin, twoWay: false);

            List<TunnelWork> passages = Of(works, TunnelWorkKind.CrossPassage);
            Assert.That(passages.Count, Is.EqualTo(e.CrossPassages));
            Assert.That(passages.Count, Is.EqualTo(3));
            Assert.That(Of(works, TunnelWorkKind.ExitShaft), Is.Empty, "twin bores escape into each other");

            var volumes = new List<UndergroundVolume>();
            TunnelWorks.Volumes(new UndergroundOwner(UndergroundKind.Tunnel, 1), twin, passages[0], volumes);
            Assert.That(volumes.Count, Is.EqualTo(1));
            float wall = twin.BoreOffset(1) - twin.OuterWidth * 0.5f;
            Assert.That(volumes[0].Length, Is.EqualTo(2f * wall).Within(0.01f), "from one bore's wall to the other's");
            Assert.That(volumes[0].Top, Is.LessThan(0f), "below ground");
        }

        [Test]
        public void VentilationShaftsStandOnDryGround()
        {
            // 10 km, one way, the stretch from 3 to 5.5 km under a lake.
            List<Vector3> route = Straight(10_000f, 40f);
            static bool Lake(float x) => x > 3000f && x < 5500f;
            float Surface(float x, float z) => Lake(x) ? -8f : 0f;
            float Water(float x, float z) => Lake(x) ? 0f : float.NaN;
            TunnelSection bore = TunnelProfiles.Road(Road(2, oneWay: true), TunnelShape.Circular, TunnelLayout.Auto, 10_000f, DigClass.HardRock, Rules);
            (TunnelEquipment e, List<TunnelWork> works) = Equip(route, bore, twoWay: false, Surface, Water);

            List<TunnelWork> shafts = Of(works, TunnelWorkKind.VentilationShaft);
            Assert.That(e.VentilationShafts, Is.GreaterThan(0));
            Assert.That(shafts.Count, Is.EqualTo(e.VentilationShafts));
            foreach (TunnelWork w in shafts)
            {
                Assert.That(Lake(w.Point.X), Is.False, $"shaft at {w.Point.X} m is under the lake");
                Assert.That(w.Surface, Is.EqualTo(0f));
            }

            var volumes = new List<UndergroundVolume>();
            TunnelWorks.Volumes(new UndergroundOwner(UndergroundKind.Tunnel, 1), bore, shafts[0], volumes);
            Assert.That(volumes.Count, Is.EqualTo(1));
            Assert.That(volumes[0].Top, Is.EqualTo(0f).Within(0.01f), "up to the fan house");
            Assert.That(volumes[0].Bottom, Is.EqualTo(-40f + bore.CentreAbove + bore.OuterHeight * 0.5f).Within(0.01f), "down to the crown");
        }

        [Test]
        public void LayBysComeInPairsOneEachSide()
        {
            List<Vector3> route = Straight(3000f);
            TunnelSection bore = TunnelProfiles.Road(Road(2), TunnelShape.Circular, TunnelLayout.SingleBore, 3000f, DigClass.Soil, Rules);
            (TunnelEquipment e, List<TunnelWork> works) = Equip(route, bore, twoWay: true);

            List<TunnelWork> bays = Of(works, TunnelWorkKind.LayBy);
            Assert.That(e.LayBys, Is.GreaterThan(0));
            Assert.That(bays.Count, Is.EqualTo(e.LayBys));
            Assert.That(bays.FindAll(w => w.Side > 0).Count, Is.EqualTo(bays.FindAll(w => w.Side < 0).Count));
        }

        [Test]
        public void AShortTunnelHasNoWorks()
        {
            List<Vector3> route = Straight(300f);
            TunnelSection bore = TunnelProfiles.Road(Road(2), TunnelShape.Circular, TunnelLayout.Auto, 300f, DigClass.Soil, Rules);
            (_, List<TunnelWork> works) = Equip(route, bore, twoWay: true);
            Assert.That(works, Is.Empty);
        }

        [Test]
        public void PlacingIsTheSameEveryTime()
        {
            List<Vector3> route = Straight(6000f);
            TunnelSection bore = TunnelProfiles.Road(Road(2, oneWay: true), TunnelShape.Circular, TunnelLayout.Auto, 6000f, DigClass.Soil, Rules);
            (_, List<TunnelWork> a) = Equip(route, bore, twoWay: false);
            (_, List<TunnelWork> b) = Equip(route, bore, twoWay: false);
            Assert.That(a.Count, Is.EqualTo(b.Count));
            for (int i = 0; i < a.Count; i++)
            {
                Assert.That(a[i].Kind, Is.EqualTo(b[i].Kind));
                Assert.That(a[i].Point, Is.EqualTo(b[i].Point));
            }
        }
    }
}
