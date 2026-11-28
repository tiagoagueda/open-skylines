using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using NUnit.Framework;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Import;
using OpenSkylines.Core.Underground;

namespace OpenSkylines.Tests
{
    /// <summary>Real maps' dams (issue #400): OpenStreetMap dams read and joined to their reservoirs, kept with the map, and planned as working dams.</summary>
    public class MapDamTests
    {
        const double Lat0 = 40.0, Lon0 = -8.0;

        static string Nd(float x, float z)
        {
            double lat = Lat0 + z / OsmBuildings.MetresPerDegree;
            double lon = Lon0 + x / (OsmBuildings.MetresPerDegree * Math.Cos(lat * Math.PI / 180.0));
            return string.Format(CultureInfo.InvariantCulture, "<nd lat=\"{0:R}\" lon=\"{1:R}\"/>", lat, lon);
        }

        static string Way(long id, string tags, params float[] xz)
        {
            var sb = new StringBuilder();
            sb.Append("<way id=\"").Append(id).Append("\">");
            for (int k = 0; k < xz.Length; k += 2) sb.Append(Nd(xz[k], xz[k + 1]));
            sb.Append(tags).Append("</way>");
            return sb.ToString();
        }

        static string Tag(string k, string v) => $"<tag k=\"{k}\" v=\"{v}\"/>";

        static string Node(long id, float x, float z, string tags)
        {
            double lat = Lat0 + z / OsmBuildings.MetresPerDegree;
            double lon = Lon0 + x / (OsmBuildings.MetresPerDegree * Math.Cos(lat * Math.PI / 180.0));
            return string.Format(CultureInfo.InvariantCulture, "<node id=\"{0}\" lat=\"{1:R}\" lon=\"{2:R}\">{3}</node>", id, lat, lon, tags);
        }

        /// <summary>A reservoir north of a dam, a lake with a dam mapped as an area, a weir and a dyke with no water, a hydro generator by the first dam.</summary>
        static OsmDams Fixture()
        {
            string xml = "<osm>" +
                         Node(9, 500f, 250f, Tag("power", "generator") + Tag("generator:source", "hydro")) +
                         Way(1, Tag("natural", "water") + Tag("water", "reservoir") + Tag("name", "Albufeira") + Tag("reservoir_type", "water_storage;irrigation"),
                             300f, 310f, 700f, 310f, 700f, 800f, 300f, 800f, 300f, 310f) +
                         Way(2, Tag("waterway", "dam") + Tag("height", "40 m") + Tag("dam:type", "arch"), 300f, 300f, 500f, 302f, 700f, 300f) +
                         Way(3, Tag("natural", "water"), 4000f, 1010f, 4400f, 1010f, 4400f, 1400f, 4000f, 1400f, 4000f, 1010f) +
                         Way(4, Tag("waterway", "dam"), 4000f, 995f, 4400f, 995f, 4400f, 1005f, 4000f, 1005f, 4000f, 995f) +
                         Way(5, Tag("waterway", "weir"), 2000f, 2000f, 2100f, 2000f) +
                         Way(6, Tag("man_made", "dyke"), 3000f, 3000f, 3500f, 3000f) +
                         Way(7, Tag("natural", "water") + Tag("water", "river"), 2000f, 2010f, 2100f, 2010f, 2100f, 2100f, 2000f, 2100f, 2000f, 2010f) +
                         "</osm>";
            return OsmDams.Read(new MemoryStream(Encoding.UTF8.GetBytes(xml)), Lat0, Lon0);
        }

        [Test]
        public void DamsAreReadWithTheirTags()
        {
            OsmDams osm = Fixture();
            Assert.That(osm.Dams.Count, Is.EqualTo(4));
            Assert.That(osm.Reservoirs.Count, Is.EqualTo(2), "a river's area holds nothing back");
            Assert.That(osm.HydroPlants.Count, Is.EqualTo(1));

            OsmDam arch = osm.Dams.Find(d => d.Id == 2);
            Assert.That(arch.Kind, Is.EqualTo("dam"));
            Assert.That(arch.HeightM, Is.EqualTo(40f).Within(0.01f));
            Assert.That(arch.Type, Is.EqualTo(DamType.Arch));
            Assert.That(arch.Xs.Length, Is.EqualTo(3));
            Assert.That(arch.Xs[0], Is.EqualTo(300f).Within(0.5f));
            Assert.That(arch.Zs[0], Is.EqualTo(300f).Within(0.5f));

            OsmDam area = osm.Dams.Find(d => d.Id == 4);
            Assert.That(area.Area, Is.True);
            Assert.That(area.Xs.Length, Is.EqualTo(2), "a dam mapped as an area becomes its long axis");
            Assert.That(Math.Abs(area.Xs[1] - area.Xs[0]), Is.EqualTo(400f).Within(1f));

            Assert.That(osm.Dams.Find(d => d.Id == 5).Type, Is.EqualTo(DamType.Weir));
            Assert.That(OsmDams.ParseHeight("131 ft"), Is.EqualTo(39.93f).Within(0.01f));
            Assert.That(float.IsNaN(OsmDams.ParseHeight("tall")), Is.True);
        }

        [Test]
        public void DamsJoinTheWaterTheyHoldBack()
        {
            OsmDams osm = Fixture();
            osm.ComputeLevels((x, z) => 100f + z * 0.01f, 10f, 0f);
            var log = new List<string>();
            List<MapDamSite> sites = osm.Join(log);

            Assert.That(sites.Count, Is.EqualTo(2));
            Assert.That(log.Count, Is.EqualTo(2), "the weir and the dyke have no water behind them");

            MapDamSite main = sites.Find(s => s.OsmId == 2);
            Assert.That(main.ReservoirId, Is.EqualTo(1));
            Assert.That(main.Name, Is.EqualTo("Albufeira"), "named after its reservoir");
            Assert.That(main.FullLevel, Is.EqualTo(100f + 0.01f * (310f + 0.2f * 490f)).Within(0.2f), "the lake's level as the water importer works it out");
            Assert.That(main.FlowZ, Is.LessThan(-0.9f), "the water lies north: the river runs south across the wall");
            Assert.That(main.Purposes, Is.EqualTo(MapDamPurposes.Power | MapDamPurposes.Drinking | MapDamPurposes.Irrigation));

            MapDamSite lake = sites.Find(s => s.OsmId == 4);
            Assert.That(lake.ReservoirId, Is.EqualTo(3));
            Assert.That(lake.FlowZ, Is.LessThan(-0.9f));
            Assert.That(lake.Purposes, Is.EqualTo(MapDamPurposes.None), "no tags: a dam with no parts, which only holds water");
        }

        [Test]
        public void TheJoinedDamsAreKeptWithTheMap()
        {
            OsmDams osm = Fixture();
            osm.ComputeLevels((x, z) => 50f, 10f, 0f);
            List<MapDamSite> sites = osm.Join();
            var stream = new MemoryStream();
            OsmDams.Write(stream, sites);
            stream.Position = 0;
            List<MapDamSite> back = OsmDams.Read(stream);

            Assert.That(back.Count, Is.EqualTo(sites.Count));
            for (int k = 0; k < sites.Count; k++)
            {
                Assert.That(back[k].OsmId, Is.EqualTo(sites[k].OsmId));
                Assert.That(back[k].Name, Is.EqualTo(sites[k].Name));
                Assert.That(back[k].Xs, Is.EqualTo(sites[k].Xs));
                Assert.That(back[k].Zs, Is.EqualTo(sites[k].Zs));
                Assert.That(back[k].FullLevel, Is.EqualTo(sites[k].FullLevel));
                Assert.That(back[k].HeightM, Is.EqualTo(sites[k].HeightM));
                Assert.That(back[k].Type, Is.EqualTo(sites[k].Type));
                Assert.That(back[k].Purposes, Is.EqualTo(sites[k].Purposes));
                Assert.That(back[k].FlowZ, Is.EqualTo(sites[k].FlowZ));
            }
        }

        [Test]
        public void TheMappedPowerhouseIsSizedFromItsOutput()
        {
            // #582: plant:output:electricity, in any of its units; the nearest hydro type, 40 MW untagged.
            Assert.That(OsmDams.ParsePowerMW("40 MW"), Is.EqualTo(40f));
            Assert.That(OsmDams.ParsePowerMW("1.2 GW"), Is.EqualTo(1200f).Within(0.01f));
            Assert.That(OsmDams.ParsePowerMW("500 kW"), Is.EqualTo(0.5f).Within(1e-6f));
            Assert.That(OsmDams.ParsePowerMW("2,5 MW;3 MW"), Is.EqualTo(2.5f).Within(1e-6f));
            Assert.That(float.IsNaN(OsmDams.ParsePowerMW("yes")), Is.True);
            Assert.That(float.IsNaN(OsmDams.ParsePowerMW("40")), Is.True, "no unit, no guess");
            Assert.That(MapDamReadout.PowerhouseFor(float.NaN), Is.EqualTo(MapDamReadout.PowerhouseType));
            Assert.That(MapDamReadout.PowerhouseFor(60f), Is.EqualTo(MapDamReadout.PowerhouseType), "nearest the 40 MW station");
            Assert.That(MapDamReadout.PowerhouseFor(1.5f), Is.EqualTo("power.small_hydro"), "nearest the 2 MW plant");

            // Tagged on the hydro generator by the dam: carried to the site, and kept with the map (file version 2).
            string xml = "<osm>" +
                         Node(9, 500f, 250f, Tag("power", "generator") + Tag("generator:source", "hydro") + Tag("generator:output:electricity", "3 MW")) +
                         Way(1, Tag("natural", "water") + Tag("water", "reservoir"), 300f, 310f, 700f, 310f, 700f, 800f, 300f, 800f, 300f, 310f) +
                         Way(2, Tag("waterway", "dam"), 300f, 300f, 500f, 302f, 700f, 300f) +
                         "</osm>";
            OsmDams osm = OsmDams.Read(new MemoryStream(Encoding.UTF8.GetBytes(xml)), Lat0, Lon0);
            osm.ComputeLevels((x, z) => 50f, 10f, 0f);
            List<MapDamSite> sites = osm.Join();
            Assert.That(sites.Count, Is.EqualTo(1));
            Assert.That(sites[0].PowerMW, Is.EqualTo(3f));
            var stream = new MemoryStream();
            OsmDams.Write(stream, sites);
            stream.Position = 0;
            Assert.That(OsmDams.Read(stream)[0].PowerMW, Is.EqualTo(3f));

            // A version 1 file (no output after the flow): untagged.
            byte[] v2 = stream.ToArray();
            byte[] v1 = new byte[v2.Length - 4];
            Array.Copy(v2, v1, v1.Length);
            v1[4] = 1;   // the file version, after the magic
            Assert.That(float.IsNaN(OsmDams.Read(new MemoryStream(v1))[0].PowerMW), Is.True);
            Assert.That(Fixture().Dams.Find(d => d.Id == 2).PowerMW, Is.NaN);
        }

        // ------------------------------------------------------------------ planning

        const int N = 101;
        const float Cell = 10f;

        static float Valley(int i, int j) => Math.Abs(i - 50) * 0.5f + j * 0.2f;

        // What elevation data shows: the wall itself at 16 m across the valley (j = 30, 31), the lake above it carved to 13 m, the valley below.
        static float Mapped(int i, int j)
        {
            float v = Valley(i, j);
            if (j == 30 || j == 31) return Math.Max(v, 16f);
            if (j > 31 && v < 15f) return 13f;
            return v;
        }

        static MapDamSite Site(float heightM = float.NaN, DamType? type = null, string kind = "dam") => new MapDamSite
        {
            OsmId = 2, Kind = kind, Xs = new[] { 300f, 700f }, Zs = new[] { 300f, 300f }, FullLevel = 15f, HeightM = heightM, Type = type,
            FlowX = 0f, FlowZ = -1f,
        };

        [Test]
        public void AMappedDamStandsOnTheValleyBelowIt()
        {
            DamPlan plan = OsmDams.Plan(Site(), N, N, 0f, 0f, Cell, Mapped, new StandInGround());

            Assert.That(plan.Reason, Is.Null);
            Assert.That(plan.BedLevel, Is.EqualTo(5f).Within(0.01f), "the valley floor 50 m below the wall");
            Assert.That(plan.CrestLevel, Is.EqualTo(16f).Within(0.01f), "the freeboard above the mapped level");
            Assert.That(plan.FullLevel, Is.EqualTo(15f).Within(0.01f), "the reservoir at its mapped level");
            Assert.That(plan.UpZ, Is.GreaterThan(0.9f));
            Assert.That(plan.Drowns(50, 50), Is.True);
            Assert.That(plan.Drowns(50, 20), Is.False);
            Assert.That(plan.Type, Is.Not.EqualTo(DamType.Weir), "a mapped dam is not made a weir, whose full level is its crest");
        }

        [Test]
        public void TheHeightTagSetsTheWallsHeight()
        {
            DamPlan plan = OsmDams.Plan(Site(30f), N, N, 0f, 0f, Cell, Mapped, new StandInGround());
            Assert.That(plan.Reason, Is.Null);
            Assert.That(plan.HeightM, Is.EqualTo(30f).Within(0.5f));
            Assert.That(plan.FullLevel, Is.EqualTo(15f).Within(0.01f));
            Assert.That(plan.Large, Is.True);
        }

        [Test]
        public void ATypeTheGroundDoesNotAllowGivesWayToOneThatFits()
        {
            // Deep soil everywhere: no arch.
            DamPlan plan = OsmDams.Plan(Site(type: DamType.Arch), N, N, 0f, 0f, Cell, Mapped, new SoilOnly());
            Assert.That(plan.Reason, Is.Null);
            Assert.That(plan.Type, Is.EqualTo(DamType.Embankment));

            // A weir keeps its crest at the water's level.
            DamPlan weir = OsmDams.Plan(new MapDamSite
            {
                Kind = "weir", Xs = new[] { 300f, 700f }, Zs = new[] { 300f, 300f }, FullLevel = 9f, HeightM = float.NaN, FlowX = 0f, FlowZ = -1f,
            }, N, N, 0f, 0f, Cell, Valley, new StandInGround());
            Assert.That(weir.Reason, Is.Null);
            Assert.That(weir.Type, Is.EqualTo(DamType.Weir));
            Assert.That(weir.FullLevel, Is.EqualTo(9f).Within(0.01f));
        }

        [Test]
        public void APlannedMappedDamWorksFullFromTheStart()
        {
            DamPlan plan = OsmDams.Plan(Site(), N, N, 0f, 0f, Cell, Mapped, new StandInGround());
            var water = new PlayWater(N, N, 0f, 0f, Cell, Mapped);
            var works = new DamWorks();
            long now = OpenSkylines.Core.Calendar.GameCalendar.MsPerDay * 400;
            Dam dam = works.Add(plan, now - plan.BuildDays * OpenSkylines.Core.Calendar.GameCalendar.MsPerDay, startFull: true);
            works.Step(now, 3600, water, d => (1.0, 1.0), null);

            Assert.That(dam.Stage, Is.EqualTo(DamStage.Operating));
            Assert.That(dam.BodyId, Is.Not.EqualTo(0));
            Assert.That(water.Get(dam.BodyId).Level, Is.EqualTo(15f).Within(0.3f), "the reservoir at its mapped level");

            // Its working parts (#582): a powerhouse below the wall, an intake tower in the lake above it.
            var parts = MapDamReadout.PartSites(dam, MapDamPurposes.Power | MapDamPurposes.Drinking | MapDamPurposes.Irrigation);
            Assert.That(parts.Count, Is.EqualTo(2), "irrigation has no plant of its own here");
            Assert.That(parts[0].type, Is.EqualTo(MapDamReadout.PowerhouseType));
            Assert.That(parts[1].type, Is.EqualTo(MapDamReadout.IntakeTowerType));
            float Along((string type, float x, float z, float yaw) p) => (p.x - dam.BedX) * dam.UpX + (p.z - dam.BedZ) * dam.UpZ;
            Assert.That(Along(parts[0]), Is.EqualTo(-MapDamReadout.PowerhouseOffsetM).Within(0.01f), "downstream of the wall");
            Assert.That(Along(parts[1]), Is.EqualTo(MapDamReadout.IntakeOffsetM).Within(0.01f), "in the reservoir");
            Assert.That(MapDamReadout.PowerhouseOffsetM, Is.LessThan(OpenSkylines.Core.Utilities.HydroPower.PowerhouseReachM), "the hydro model links it to the dam");
            Assert.That(MapDamReadout.PartSites(dam, MapDamPurposes.None), Is.Empty);
        }

        [Test]
        public void AMappedDamIsRunForWhatItIsFor()
        {
            // Issue #582: the tags' purposes set the operating rules.
            DamRules Rules(MapDamPurposes p)
            {
                var r = new DamRules();
                OsmDams.ApplyPurposes(r, p);
                return r;
            }

            Assert.That(Rules(MapDamPurposes.None).Mode, Is.EqualTo(DamMode.Automatic));
            Assert.That(Rules(MapDamPurposes.None).Order, Is.EqualTo(DamRules.DefaultOrder));
            Assert.That(Rules(MapDamPurposes.FloodControl).Mode, Is.EqualTo(DamMode.FloodSpace), "a retention dam keeps its space all year");
            Assert.That(Rules(MapDamPurposes.Drinking).Mode, Is.EqualTo(DamMode.Conserve), "a water store saves its water");
            Assert.That(Rules(MapDamPurposes.Drinking | MapDamPurposes.FloodControl).Mode, Is.EqualTo(DamMode.Automatic));
            DamRules hydro = Rules(MapDamPurposes.Power | MapDamPurposes.Irrigation);
            Assert.That(hydro.Mode, Is.EqualTo(DamMode.Automatic));
            Assert.That(hydro.Order[1], Is.EqualTo(DamPurpose.Power), "power before irrigation when short");
            Assert.That(Rules(MapDamPurposes.Power | MapDamPurposes.Drinking).Order, Is.EqualTo(DamRules.DefaultOrder), "drinking water still first");

            // The parts its tags give it, for its info panel.
            Assert.That(MapDamReadout.Parts(MapDamPurposes.None), Is.Empty);
            Assert.That(MapDamReadout.Parts(MapDamPurposes.Power | MapDamPurposes.Drinking).Count, Is.EqualTo(2));
            Assert.That(MapDamReadout.Describe("Alqueva", MapDamPurposes.Power | MapDamPurposes.Irrigation), Does.Contain("Alqueva"));
            Assert.That(DamReadout.Order(new DamRules()), Does.Contain(","), "the purposes in order");
        }

        sealed class SoilOnly : IGroundModel
        {
            public DigClass DigClassAt(float x, float z, float depthBelowSurface) => DigClass.Soil;
            public float WaterTableDepth(float x, float z) => 0f;
        }
    }
}
