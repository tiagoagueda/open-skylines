using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>Railway presets composed from the rail rules: kinds, tracks, electrification, gauges and limits.</summary>
    public class RailPresetTests
    {
        [TearDown]
        public void TearDown()
        {
            RailRules.Current = null;
            RailPresets.ResetToBuiltIn();
        }

        [Test]
        public void EveryKindHasOneToFourTracksWithEachElectrificationAndGaugeExceptHighSpeedThirdRail()
        {
            IReadOnlyList<string> ids = RailPresets.Ids;
            // Power systems per kind (none + overhead + third rail): light rail 1+2+1,
            // metro 1+2+2, commuter and main line 1+4+1, high speed 1+2; for 1 to 4
            // tracks; in standard, Iberian and dual gauge, and metre and cape gauge (1067 mm, #568) for light
            // rail, commuter and main lines (not metro or high speed), and 900 mm (Lisbon's trams, #568) for light rail.
            // Rack (#427): none + two overhead systems, metre and standard gauge, 1 or 2 tracks, four rack systems;
            // maglev and vacuum tube (#420): unelectrified, one gauge, 1 or 2 tracks.
            Assert.That(ids.Count, Is.EqualTo((4 * 6 + 5 * 3 + 6 * 5 + 6 * 5 + 3 * 3) * 4 + 3 * 2 * 2 * 4 + 1 * 2 + 1 * 2));
            Assert.That(ids, Does.Contain("core.rail.commuter-double-overhead-1.5kv-dc-cape"));
            Assert.That(ids, Does.Contain("core.rail.light-rail-double-overhead-750v-dc-900mm"));
            Assert.That(ids.Any(id => id.StartsWith("core.rail.commuter-") && id.EndsWith("-900mm")), Is.False);
            Assert.That(ids, Does.Contain("core.rail.heavy-single-none-metre"));
            Assert.That(ids.Any(id => id.StartsWith("core.rail.high-speed-") && id.EndsWith("-metre")), Is.False);
            Assert.That(ids.Any(id => id.StartsWith("core.rail.metro-") && id.EndsWith("-metre")), Is.False);
            Assert.That(ids, Does.Contain("core.rail.heavy-double-overhead-25kv-50hz-standard"));
            Assert.That(ids, Does.Contain("core.rail.heavy-double-overhead-15kv-16.7hz-standard"));
            Assert.That(ids, Does.Contain("core.rail.heavy-double-overhead-3kv-dc-iberian"));
            Assert.That(ids, Does.Contain("core.rail.heavy-double-none-dual-iberian-standard"));
            Assert.That(ids, Does.Contain("core.rail.light-rail-single-none-standard"));
            Assert.That(ids, Does.Contain("core.rail.commuter-quad-third-rail-750v-dc-standard"));
            Assert.That(ids, Does.Contain("core.rail.high-speed-quad-overhead-25kv-50hz-standard"));
            Assert.That(ids.Any(id => id.StartsWith("core.rail.high-speed-") && id.Contains("third-rail")), Is.False);
            Assert.That(RailPresets.Default, Is.EqualTo("core.rail.commuter-double-overhead-25kv-50hz-standard"));
            Assert.That(ids.Distinct().Count(), Is.EqualTo(ids.Count));
            Assert.That(RailPresets.Get(RailPresets.Default), Is.Not.Null);
            foreach (string id in ids)
            {
                Assert.That(RailPresets.Get(id).Validate(RailRules.Current), Is.Empty, id);
            }
        }

        [Test]
        public void TracksAreATrackSpacingApartAndRunTheRightWays()
        {
            RailRules rules = RailRules.Default();
            RailCrossSection two = RailPresets.Compose(RailKind.Heavy, 2, Electrification.None, rules);
            List<float> x = two.TrackOffsets();
            Assert.That(x.Count, Is.EqualTo(2));
            Assert.That(x[1] - x[0], Is.EqualTo(4.0f).Within(1e-4f));
            Assert.That(x[0] + x[1], Is.EqualTo(0f).Within(1e-4f), "symmetric about the centre line");
            Assert.That(two.Strips.Where(s => s.IsTrack).Select(s => s.Direction), Is.EqualTo(new[] { TrackDirection.Backward, TrackDirection.Forward }));
            // Formation edge 3.75 m from the outer track centre: 2 m + 1.75 m cess.
            Assert.That(two.TotalWidth, Is.EqualTo(4f + 2 * 4f / 2f + 2 * 1.75f).Within(1e-4f));

            RailCrossSection one = RailPresets.Compose(RailKind.Heavy, 1, Electrification.None, rules);
            Assert.That(one.Strips.Single(s => s.IsTrack).Direction, Is.EqualTo(TrackDirection.Both));

            RailCrossSection three = RailPresets.Compose(RailKind.Commuter, 3, Electrification.Overhead, rules);
            Assert.That(three.Strips.Where(s => s.IsTrack).Select(s => s.Role), Is.EqualTo(new[] { TrackRole.Main, TrackRole.Reversible, TrackRole.Main }));
        }

        [Test]
        public void QuadTrackIsPairedByDirectionWithMastsBetweenThePairsWhenWired()
        {
            RailRules rules = RailRules.Default();
            RailCrossSection wired = RailPresets.Compose(RailKind.Heavy, 4, Electrification.Overhead, rules);
            RailStrip[] tracks = wired.Strips.Where(s => s.IsTrack).ToArray();
            Assert.That(tracks.Select(t => t.Role), Is.EqualTo(new[] { TrackRole.Slow, TrackRole.Fast, TrackRole.Fast, TrackRole.Slow }));
            Assert.That(tracks.Select(t => t.Direction), Is.EqualTo(new[] { TrackDirection.Backward, TrackDirection.Backward, TrackDirection.Forward, TrackDirection.Forward }));
            Assert.That(wired.Strips.Count(s => s.Type == RailStripType.Interspace), Is.EqualTo(1));
            List<float> x = wired.TrackOffsets();
            Assert.That(x[2] - x[1], Is.EqualTo(4.0f + 1.5f).Within(1e-4f));

            RailCrossSection bare = RailPresets.Compose(RailKind.Heavy, 4, Electrification.None, rules);
            Assert.That(bare.Strips.Any(s => s.Type == RailStripType.Interspace), Is.False);
            Assert.That(wired.TotalWidth - bare.TotalWidth, Is.EqualTo(1.5f + 2 * 0.6f).Within(1e-4f), "interspace and outer masts");
        }

        [Test]
        public void ElectrificationSetsPowerClearanceAndThirdRailLimits()
        {
            RailRules rules = RailRules.Default();
            RailCrossSection wire = RailPresets.Compose(RailKind.Heavy, 2, Electrification.Overhead, rules);
            RailCrossSection third = RailPresets.Compose(RailKind.Heavy, 2, Electrification.ThirdRail, rules);
            RailCrossSection none = RailPresets.Compose(RailKind.Heavy, 2, Electrification.None, rules);
            Assert.That(wire.Power, Is.EqualTo(PowerSystem.Ac25kV50Hz));
            Assert.That(third.Power, Is.EqualTo(PowerSystem.Dc750V));
            Assert.That(none.Power.IsNone, Is.True);
            Assert.That(wire.Clearance, Is.GreaterThan(none.Clearance));
            Assert.That(third.Clearance, Is.EqualTo(none.Clearance));
            Assert.That(third.Fenced && !third.AllowsLevelCrossings, Is.True);
            Assert.That(none.AllowsLevelCrossings, Is.True);
            Assert.That(third.SpeedLimit * 3.6f, Is.EqualTo(160f).Within(0.01f), "third rail caps the main line's 160 km/h");

            Assert.That(RailPresets.Allowed(RailKind.HighSpeed, Electrification.ThirdRail, rules), Is.False, "no third rail at 300 km/h");
            RailCrossSection fast = RailPresets.Compose(RailKind.HighSpeed, 2, Electrification.Overhead, rules);
            fast.Electrification = Electrification.ThirdRail;
            fast.Power = PowerSystem.Dc750V;
            Assert.That(fast.Validate(rules), Is.Not.Empty);
        }

        [Test]
        public void MainLinesMirrorForLeftHandRunningAndLightRailDoesNot()
        {
            Assert.That(RailRules.SideOf(RailKind.Heavy, TrafficSides.Default), Is.EqualTo(TrafficSide.Left));
            Assert.That(RailRules.SideOf(RailKind.LightRail, TrafficSides.Default), Is.EqualTo(TrafficSide.Right));

            TrafficSides sides = TrafficSides.Default;
            RailCrossSection heavy = RailPresets.Get("core.rail.heavy-double-none-standard", sides);
            Assert.That(heavy.Strips.Where(s => s.IsTrack).Select(s => s.Direction), Is.EqualTo(new[] { TrackDirection.Forward, TrackDirection.Backward }));
            RailCrossSection light = RailPresets.Get("core.rail.light-rail-double-overhead-750v-dc-standard", sides);
            Assert.That(light.Strips.Where(s => s.IsTrack).Select(s => s.Direction), Is.EqualTo(new[] { TrackDirection.Backward, TrackDirection.Forward }));

            RailCrossSection quad = RailPresets.Get("core.rail.commuter-quad-overhead-25kv-50hz-standard", sides);
            Assert.That(quad.Strips.Where(s => s.IsTrack).Select(s => s.Role), Is.EqualTo(new[] { TrackRole.Slow, TrackRole.Fast, TrackRole.Fast, TrackRole.Slow }));
            Assert.That(quad.Strips.Where(s => s.IsTrack).Select(s => s.Direction), Is.EqualTo(new[] { TrackDirection.Forward, TrackDirection.Forward, TrackDirection.Backward, TrackDirection.Backward }));
            Assert.That(quad.Mirrored().Mirrored().Strips, Is.EqualTo(quad.Strips));
        }

        [Test]
        public void GaugesArePresetsAndTheRulesetSetsEachKindsDefault()
        {
            RailRules iberian = RailRules.Default();
            iberian.Kind(RailKind.Heavy).GaugeMm = RailRules.IberianGaugeMm;
            iberian.Kind(RailKind.Commuter).GaugeMm = RailRules.IberianGaugeMm;
            RailRules.Current = iberian;
            Assert.That(RailPresets.Default, Is.EqualTo("core.rail.commuter-double-overhead-25kv-50hz-iberian"));
            Assert.That(RailPresets.Get(RailPresets.DefaultId(RailKind.Heavy, 2, Electrification.Overhead, iberian)).GaugeMm, Is.EqualTo(1668));
            Assert.That(RailPresets.Get(RailPresets.DefaultId(RailKind.HighSpeed, 2, Electrification.Overhead, iberian)).GaugeMm, Is.EqualTo(1435));
            Assert.That(RailPresets.Get("core.rail.heavy-double-overhead-25kv-50hz-standard").GaugeMm, Is.EqualTo(1435), "standard gauge is still a preset");
            // A kind's own gauge comes first among its presets.
            Assert.That(RailPresets.Ids.First(id => id.StartsWith("core.rail.heavy-double-overhead-")), Is.EqualTo("core.rail.heavy-double-overhead-25kv-50hz-iberian"));

            RailCrossSection dual = RailPresets.Get("core.rail.heavy-double-overhead-25kv-50hz-dual-iberian-standard");
            Assert.That(dual.IsDualGauge && dual.GaugeMm == 1668 && dual.SecondGaugeMm == 1435, Is.True);
            Assert.That(dual.Strips.Where(s => s.IsTrack).All(s => s.Carries(1435) && s.Carries(1668) && !s.Carries(1000)), Is.True);
            Assert.That(dual.SpeedLimit * 3.6f, Is.EqualTo(160f).Within(0.01f));
            Assert.That(RailPresets.Get("core.rail.high-speed-double-overhead-25kv-50hz-dual-iberian-standard").SpeedLimit * 3.6f, Is.EqualTo(160f).Within(0.01f), "dual gauge is slow");

            Assert.That(iberian.TryParseGauge("iberian", out int mm) && mm == 1668, Is.True);
            Assert.That(iberian.TryParseGauge("762mm", out mm) && mm == 762, Is.True);
            Assert.That(iberian.GaugeName(762), Is.EqualTo("762mm"));
            Assert.That(iberian.GaugeName(1000), Is.EqualTo("metre"));
        }

        [Test]
        public void TrainsNeedTheirGaugeAndTheirPower()
        {
            Assert.That(RailRules.CanRun(1668, new[] { PowerSystem.Ac25kV50Hz }, 1668, 0, PowerSystem.Ac25kV50Hz), Is.True);
            Assert.That(RailRules.CanRun(1435, new[] { PowerSystem.Ac25kV50Hz }, 1668, 0, PowerSystem.Ac25kV50Hz), Is.False, "wrong gauge");
            Assert.That(RailRules.CanRun(1435, new[] { PowerSystem.Ac25kV50Hz }, 1668, 1435, PowerSystem.Ac25kV50Hz), Is.True, "dual gauge");
            Assert.That(RailRules.CanRun(1668, new[] { PowerSystem.Ac25kV50Hz }, 1668, 0, default), Is.False, "electric train, no wire");
            Assert.That(RailRules.CanRun(1668, new[] { PowerSystem.Ac25kV50Hz }, 1668, 0, PowerSystem.Dc3kV), Is.False, "other system");
            Assert.That(RailRules.CanRun(1668, new[] { PowerSystem.Ac25kV50Hz, PowerSystem.Dc3kV }, 1668, 0, PowerSystem.Dc3kV), Is.True, "dual-system train");
            Assert.That(RailRules.CanRun(1668, null, 1668, 0, default), Is.True, "diesel runs anywhere on its gauge");
        }

        [Test]
        public void CurveRadiusGrowsWithTheSquareOfSpeed()
        {
            RailRules rules = RailRules.Default();
            // 11.8 * 160² / (160 + 130) ≈ 1 042 m for a 160 km/h main line.
            Assert.That(rules.MinCurveRadius(RailKind.Heavy, 160f / 3.6f), Is.EqualTo(1041.7f).Within(1f));
            // 300 km/h: 11.8 * 300² / 280 ≈ 3 793 m.
            Assert.That(rules.MinCurveRadius(RailKind.HighSpeed, 300f / 3.6f), Is.EqualTo(3792.9f).Within(1f));
            Assert.That(rules.MinCurveRadius(RailKind.LightRail, 10f / 3.6f), Is.EqualTo(25f), "absolute minimum");
            float v = rules.CurveSpeed(RailKind.Heavy, rules.MinCurveRadius(RailKind.Heavy, 30f));
            Assert.That(v, Is.EqualTo(30f).Within(0.01f));
        }

        [Test]
        public void CostsCountEveryTrackAndItsPower()
        {
            RailRules rules = RailRules.Default();
            RailCrossSection two = RailPresets.Compose(RailKind.Heavy, 2, Electrification.None, rules);
            RailCrossSection twoWired = RailPresets.Compose(RailKind.Heavy, 2, Electrification.Overhead, rules);
            Assert.That(rules.CostPerMetreCents(two), Is.EqualTo(2 * 300_000));
            Assert.That(rules.CostPerMetreCents(twoWired), Is.EqualTo(2 * (300_000 + 70_000)));
            Assert.That(rules.UpkeepPerKmCents(twoWired), Is.EqualTo(2 * 3_500_000 * 12 / 10));
            RailCrossSection dual = RailPresets.Compose(RailKind.Heavy, 2, Electrification.Overhead, rules, 1668, 1435);
            Assert.That(rules.CostPerMetreCents(dual), Is.EqualTo(2 * (300_000 * 25 / 10 + 70_000)), "dual gauge track costs 150 % more");
            Assert.That(rules.OwnerOf(RailKind.HighSpeed), Is.EqualTo(TransportOwner.State));
            Assert.That(rules.OwnerOf(RailKind.LightRail), Is.EqualTo(TransportOwner.Municipal));
        }

        [Test]
        public void PowerSystemsReadAndWriteAsVoltages()
        {
            Assert.That(PowerSystem.TryParse("25kV AC", out PowerSystem a) && a == PowerSystem.Ac25kV50Hz, Is.True);
            Assert.That(PowerSystem.TryParse("25kV 50Hz", out a) && a == PowerSystem.Ac25kV50Hz, Is.True);
            Assert.That(PowerSystem.TryParse("1.5 kV DC", out PowerSystem b) && b == PowerSystem.Dc1500V, Is.True);
            Assert.That(PowerSystem.TryParse("750v dc", out PowerSystem c) && c == PowerSystem.Dc750V, Is.True);
            Assert.That(PowerSystem.TryParse("15kV AC", out PowerSystem d) && d == PowerSystem.Ac15kV16Hz7, Is.True, "15 kV AC is the 16.7 Hz system");
            Assert.That(PowerSystem.TryParse("15 kV 16.7 Hz AC", out d) && d == PowerSystem.Ac15kV16Hz7, Is.True);
            Assert.That(PowerSystem.TryParse("3000", out PowerSystem e) && e == PowerSystem.Dc3kV, Is.True);
            Assert.That(PowerSystem.TryParse("lots", out _), Is.False);
            Assert.That(PowerSystem.TryParse("3kV 50Hz DC", out _), Is.False);
            Assert.That(PowerSystem.Dc1500V.ToString(), Is.EqualTo("1.5kV DC"));
            Assert.That(PowerSystem.Ac15kV16Hz7.ToString(), Is.EqualTo("15kV 16.7Hz AC"));
            Assert.That(PowerSystem.Ac15kV16Hz7.IdPart, Is.EqualTo("15kv-16.7hz"));
            Assert.That(PowerSystem.Dc750V.IdPart, Is.EqualTo("750v-dc"));
        }

        [Test]
        public void PackagesCanAddPresetsButNotBrokenOnes()
        {
            RailCrossSection custom = RailPresets.Compose(RailKind.Heavy, 1, Electrification.Overhead, RailRules.Default());
            custom.Id = "mod.rail.metre-gauge";
            for (int i = 0; i < custom.Strips.Count; i++)
            {
                RailStrip s = custom.Strips[i];
                if (s.IsTrack)
                {
                    s.GaugeMm = 1000;
                    custom.Strips[i] = s;
                }
            }

            Assert.That(RailPresets.Register(custom), Is.Empty);
            Assert.That(RailPresets.Ids.Last(), Is.EqualTo("mod.rail.metre-gauge"));
            Assert.That(RailPresets.Get("mod.rail.metre-gauge").GaugeMm, Is.EqualTo(1000));

            var broken = new RailCrossSection { Id = "mod.rail.nothing", SpeedLimit = 10f };
            Assert.That(RailPresets.Register(broken), Is.Not.Empty);
            Assert.That(RailPresets.Get("mod.rail.nothing"), Is.Null);
        }

        [Test]
        public void KindsTracksAndPowerReadFromWords()
        {
            Assert.That(RailKindExtensions.TryParse("hs", out RailKind k) && k == RailKind.HighSpeed, Is.True);
            Assert.That(RailKindExtensions.TryParse("light-rail", out k) && k == RailKind.LightRail, Is.True);
            Assert.That(RailPresets.TryParseTracks("quad", out int t) && t == 4, Is.True);
            Assert.That(ElectrificationExtensions.TryParse("third", out Electrification e) && e == Electrification.ThirdRail, Is.True);
            Assert.That(ElectrificationExtensions.TryParse("catenary", out e) && e == Electrification.Overhead, Is.True);
            Assert.That(RailPresets.IdOf(RailKind.HighSpeed, 4, Electrification.Overhead, PowerSystem.Ac25kV50Hz, "standard"), Is.EqualTo("core.rail.high-speed-quad-overhead-25kv-50hz-standard"));
            Assert.That(RailPresets.IdOf(RailKind.Heavy, 1, Electrification.None, default, "iberian"), Is.EqualTo("core.rail.heavy-single-none-iberian"));
        }

        [Test]
        public void PowerSystemsArePresetsOfTheirOwn()
        {
            RailRules rules = RailRules.Default();
            RailCrossSection german = RailPresets.Get("core.rail.heavy-double-overhead-15kv-16.7hz-standard");
            Assert.That(german.Power, Is.EqualTo(PowerSystem.Ac15kV16Hz7));
            RailCrossSection italian = RailPresets.Compose(RailKind.Heavy, 2, Electrification.Overhead, rules, 0, 0, PowerSystem.Dc3kV);
            Assert.That(italian.Id, Is.EqualTo("core.rail.heavy-double-overhead-3kv-dc-standard"));
            Assert.That(RailPresets.Compose(RailKind.Heavy, 2, Electrification.None, rules, 0, 0, PowerSystem.Dc3kV).Power.IsNone, Is.True, "no wire, no power");
            Assert.That(RailPresets.Compose(RailKind.Metro, 2, Electrification.ThirdRail, rules).Power, Is.EqualTo(PowerSystem.Dc750V), "the kind's own system by default");
        }

        static Dictionary<string, string> Tags(params string[] pairs)
        {
            var tags = new Dictionary<string, string>();
            for (int i = 0; i < pairs.Length; i += 2)
            {
                tags[pairs[i]] = pairs[i + 1];
            }

            return tags;
        }

        [Test]
        public void OpenStreetMapTagsBecomePresets()
        {
            RailRules rules = RailRules.Default();
            rules.Kind(RailKind.Heavy).GaugeMm = RailRules.IberianGaugeMm;

            // Linha do Norte: Iberian gauge, 25 kV 50 Hz, double track.
            RailCrossSection norte = OsmRail.Section(Tags("railway", "rail", "usage", "main", "gauge", "1668", "electrified", "contact_line",
                "voltage", "25000", "frequency", "50", "tracks", "2", "maxspeed", "220"), rules);
            Assert.That(norte.Kind, Is.EqualTo(RailKind.Heavy));
            Assert.That(norte.TrackCount, Is.EqualTo(2));
            Assert.That(norte.GaugeMm, Is.EqualTo(1668));
            Assert.That(norte.Power, Is.EqualTo(PowerSystem.Ac25kV50Hz));
            Assert.That(norte.SpeedLimit * 3.6f, Is.EqualTo(220f).Within(0.01f));
            Assert.That(norte.Id, Is.EqualTo("core.rail.heavy-double-overhead-25kv-50hz-iberian"));

            // A German line: 15 kV 16.7 Hz.
            RailCrossSection de = OsmRail.Section(Tags("railway", "rail", "electrified", "contact_line", "voltage", "15000", "frequency", "16.7", "gauge", "1435"), rules);
            Assert.That(de.Power, Is.EqualTo(PowerSystem.Ac15kV16Hz7));
            Assert.That(de.TrackCount, Is.EqualTo(1));

            // Spanish high speed, standard gauge.
            RailCrossSection ave = OsmRail.Section(Tags("railway", "rail", "highspeed", "yes", "gauge", "1435", "electrified", "contact_line", "voltage", "25000", "frequency", "50"), rules);
            Assert.That(ave.Kind, Is.EqualTo(RailKind.HighSpeed));
            Assert.That(ave.GaugeMm, Is.EqualTo(1435));

            // Dual gauge, third rail metro, light rail, Cascais line at 1.5 kV DC.
            Assert.That(OsmRail.Section(Tags("railway", "rail", "gauge", "1668;1435"), rules).SecondGaugeMm, Is.EqualTo(1435));
            RailCrossSection metro = OsmRail.Section(Tags("railway", "subway", "electrified", "rail", "voltage", "750", "frequency", "0"), rules);
            Assert.That(metro.Kind == RailKind.Metro && metro.Electrification == Electrification.ThirdRail && metro.Power == PowerSystem.Dc750V, Is.True);
            Assert.That(OsmRail.Section(Tags("railway", "light_rail"), rules).Kind, Is.EqualTo(RailKind.LightRail));
            RailCrossSection cascais = OsmRail.Section(Tags("railway", "rail", "railway:traffic_mode", "passenger", "electrified", "contact_line", "voltage", "1500", "frequency", "0"), rules);
            Assert.That(cascais.Kind == RailKind.Commuter && cascais.Power == PowerSystem.Dc1500V, Is.True);

            // Not rail the game builds as such.
            Assert.That(OsmRail.Section(Tags("railway", "tram"), rules), Is.Null);
            Assert.That(OsmRail.Section(Tags("railway", "abandoned"), rules), Is.Null);
            Assert.That(OsmRail.Section(Tags("highway", "primary"), rules), Is.Null);
            Assert.That(OsmRail.TryMaxSpeed("75 mph", out float mph) && System.Math.Abs(mph - 33.528f) < 0.01f, Is.True);
        }

        [Test]
        public void APresetIsChosenOneAxisAtATimeInAnyOrder()
        {
            RailRules rules = RailRules.Default();
            var choice = new RailPresetChoice();
            Assert.That(choice.Section(rules).Id, Is.EqualTo(RailPresets.Default));

            Assert.That(choice.Apply(new[] { "heavy", "quad", "15kV", "iberian" }, rules), Is.Null);
            RailCrossSection s = choice.Section(rules);
            Assert.That(s.Id, Is.EqualTo("core.rail.heavy-quad-overhead-15kv-16.7hz-iberian"));

            Assert.That(choice.Apply(new[] { "3kV", "DC", "dual" }, rules), Is.Null);
            Assert.That(choice.Section(rules).Id, Is.EqualTo("core.rail.heavy-quad-overhead-3kv-dc-dual-iberian-standard"));

            Assert.That(choice.Apply(new[] { "metro", "third", "single-gauge", "standard" }, rules), Is.Null);
            Assert.That(choice.Section(rules).Power, Is.EqualTo(PowerSystem.Dc750V), "3 kV DC is not a metro third-rail system, so the metro's own is used");

            Assert.That(choice.Apply(new[] { "none" }, rules), Is.Null);
            Assert.That(choice.Section(rules).Power.IsNone, Is.True);
            Assert.That(choice.Apply(new[] { "1.5kV-DC" }, rules), Is.Null);
            Assert.That(choice.Section(rules).Electrification, Is.EqualTo(Electrification.Overhead), "naming a system puts up wire");

            Assert.That(choice.Apply(new[] { "core.rail.light-rail-single-none-standard" }, rules), Is.Null);
            Assert.That(choice.Section(rules).Kind, Is.EqualTo(RailKind.LightRail));
            Assert.That(choice.Apply(new[] { "monorail" }, rules), Is.EqualTo("monorail"));
        }

        [Test]
        public void ThePickerChangesOneAxisAndKeepsTheRest()
        {
            RailRules rules = RailRules.Current;
            RailCrossSection main = RailPresets.Get("core.rail.heavy-double-overhead-3kv-dc-iberian");
            Assert.That(RailPicker.With(main, rules, tracks: 1), Is.EqualTo("core.rail.heavy-single-overhead-3kv-dc-iberian"));
            Assert.That(RailPicker.With(main, rules, electrification: Electrification.None), Is.EqualTo("core.rail.heavy-double-none-iberian"));
            Assert.That(RailPicker.With(main, rules, electrification: Electrification.ThirdRail), Is.EqualTo("core.rail.heavy-double-third-rail-750v-dc-iberian"),
                "third rail has its own system");
            Assert.That(RailPicker.With(main, rules, power: PowerSystem.Ac15kV16Hz7), Is.EqualTo("core.rail.heavy-double-overhead-15kv-16.7hz-iberian"));
            Assert.That(RailPicker.With(main, rules, power: PowerSystem.Dc750V), Is.Null, "a main line's wire has no 750 V");
            Assert.That(RailPicker.With(main, rules, gauge: (RailRules.StandardGaugeMm, 0)), Is.EqualTo("core.rail.heavy-double-overhead-3kv-dc-standard"));
            Assert.That(RailPicker.With(main, rules, gauge: (RailRules.LisbonGaugeMm, 0)), Is.Null, "no main line is built to 900 mm");

            RailCrossSection bare = RailPresets.Get("core.rail.heavy-single-none-metre");
            Assert.That(RailPicker.With(bare, rules, power: PowerSystem.Ac25kV50Hz), Is.Null, "no wire, no system to choose");
            Assert.That(RailPicker.With(bare, rules, electrification: Electrification.Overhead), Is.EqualTo("core.rail.heavy-single-overhead-25kv-50hz-metre"),
                "the kind's own system");

            RailCrossSection fast = RailPresets.Get(RailPresets.DefaultId(RailKind.HighSpeed, 2, Electrification.Overhead, rules));
            Assert.That(RailPicker.With(fast, rules, electrification: Electrification.ThirdRail), Is.Null);
            RailCrossSection rack = RailPresets.Get(RailPresets.DefaultId(RailKind.Rack, 2, Electrification.Overhead, rules));
            Assert.That(RailPicker.With(rack, rules, tracks: 3), Is.Null, "rack track comes with one or two");
            Assert.That(RailPresets.Get(RailPicker.With(rack, rules, tracks: 1)).RackSystem, Is.EqualTo(rack.RackSystem));

            Assert.That(RailPicker.PowerSystems(rules), Has.Member(PowerSystem.Ac15kV16Hz7));
            Assert.That(RailPicker.PowerSystems(rules).Distinct().Count(), Is.EqualTo(RailPicker.PowerSystems(rules).Count));
            Assert.That(RailPicker.Gauges(rules), Has.Member((RailRules.IberianGaugeMm, RailRules.StandardGaugeMm)));
            Assert.That(RailPicker.TramGauges(rules), Has.Member(RailRules.LisbonGaugeMm));
        }

        [Test]
        public void TheConsolesChoiceStartsFromTheTrackInHand()
        {
            RailRules rules = RailRules.Current;
            var choice = new RailPresetChoice();
            choice.From(RailPresets.Get("core.rail.light-rail-double-overhead-750v-dc-900mm"));
            Assert.That(choice.Apply(new[] { "single" }, rules), Is.Null);
            Assert.That(choice.Section(rules).Id, Is.EqualTo("core.rail.light-rail-single-overhead-750v-dc-900mm"));
            Assert.That(choice.Apply(new[] { "heavy" }, rules), Is.Null);
            Assert.That(choice.Section(rules).GaugeMm, Is.EqualTo(rules.Kind(RailKind.Heavy).GaugeMm), "900 mm is no main line's");
            Assert.That(RailPresets.IsPackaged(choice.Section(rules).Id), Is.False);
            Assert.That(RailPresets.PackageIds, Is.Empty);
        }

        [Test]
        public void MetreGaugeIsANarrowSlowerPresetWithTighterCurves()
        {
            RailRules rules = RailRules.Default();
            // The Linha do Vouga: single track, metre gauge, not electrified.
            RailCrossSection vouga = RailPresets.Get("core.rail.heavy-single-none-metre");
            Assert.That(vouga.GaugeMm, Is.EqualTo(RailRules.MetreGaugeMm));
            Assert.That(vouga.Power.IsNone, Is.True);
            Assert.That(vouga.SpeedLimit * 3.6f, Is.EqualTo(100f).Within(0.01f));
            Assert.That(rules.MinCurveRadius(RailKind.Heavy, 30f / 3.6f, 1000), Is.EqualTo(60f));
            Assert.That(rules.MinCurveRadius(RailKind.Heavy, 30f / 3.6f, 1435), Is.EqualTo(190f));
            Assert.That(RailPresets.Get("core.rail.light-rail-double-overhead-750v-dc-metre"), Is.Not.Null, "metre-gauge trams and light rail");

            var choice = new RailPresetChoice();
            Assert.That(choice.Apply(new[] { "heavy", "single", "none", "metre" }, rules), Is.Null);
            Assert.That(choice.Section(rules).Id, Is.EqualTo("core.rail.heavy-single-none-metre"));

            Assert.That(OsmRail.Section(Tags("railway", "narrow_gauge", "gauge", "1000"), rules).Id, Is.EqualTo("core.rail.heavy-single-none-metre"));
        }
    }
}
