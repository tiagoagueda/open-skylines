using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Ports and piers as facilities (issue #213, Core/Transport/Ports.cs): the
    /// [port] tables of core.europe-ports, placing on the shore by the water's
    /// depth at low tide, quays joined into lines, cranes adding what a quay
    /// handles, berths found and booked for ships, hourly capacity, and the
    /// saved state.
    /// </summary>
    public class PortFacilitiesTests
    {
        static Dictionary<string, AssetDefinition> s_Assets;

        static Dictionary<string, AssetDefinition> Assets()
        {
            if (s_Assets != null) return s_Assets;
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string d = Path.GetFullPath(start); d != null; d = Path.GetDirectoryName(d))
                {
                    string candidate = Path.Combine(d, "Assets", "StreamingAssets", "Packages", "core.europe-ports");
                    if (!Directory.Exists(candidate)) continue;
                    using ModPackage package = ModPackage.Open(candidate);
                    var errors = new List<string>();
                    s_Assets = AssetDefinition.ReadAll(package, errors).ToDictionary(a => a.Id);
                    Assert.That(errors, Is.Empty, string.Join("\n", errors));
                    return s_Assets;
                }
            }

            Assert.Fail("core.europe-ports not found");
            return null;
        }

        // The sea is north of z = 0, 10 m deep at low tide; the land south of it.
        static float Sea(float x, float z) => z > 0f ? 10f : 0f;
        static float ShallowSea(float x, float z) => z > 0f ? 3f : 0f;
        static bool Dry(float x, float z) => z <= 0f;

        static PortFacility At(string assetId, int id, float x, float z, float yaw, Func<float, float, float> water = null)
        {
            AssetDefinition d = Assets()[assetId];
            return PortSiting.Measure(id, "core.europe-ports/" + assetId, d.Port, d.WidthMetres, d.DepthMetres, x, z, yaw, water ?? Sea);
        }

        /// <summary>A quay section whose front edge is on z = 0, facing north, its middle at x.</summary>
        static PortFacility Quay(int id, float x, Func<float, float, float> water = null) =>
            At("quay-section", id, x, -(float)Assets()["quay-section"].DepthMetres * 0.5f, 0f, water);

        [Test]
        public void ThePortAssetsSayWhatTheyAre()
        {
            Dictionary<string, AssetDefinition> a = Assets();
            Assert.That(a["quay-section"].Port.Kind, Is.EqualTo(PortKind.Quay));
            Assert.That(a["quay-section"].Port.Handles, Is.EqualTo(PortCargo.General | PortCargo.Bulk | PortCargo.Fish));
            Assert.That(a["quay-section"].Port.MaxDraughtMetres, Is.EqualTo(11.0));
            Assert.That(a["container-crane"].Port.Kind, Is.EqualTo(PortKind.Crane));
            Assert.That(a["container-crane"].Port.Berths, Is.EqualTo(0));
            Assert.That(a["container-crane"].Port.TeuPerHour, Is.GreaterThan(0));
            Assert.That(a["harbour-crane"].Port.Handles & PortCargo.Bulk, Is.EqualTo(PortCargo.Bulk));
            Assert.That(a["ferry-terminal"].Port.Handles & PortCargo.Passengers, Is.EqualTo(PortCargo.Passengers));
            Assert.That(a["linkspan"].Port.Side, Is.EqualTo(PortMooringSide.SternTo));
            Assert.That(a["marina-pontoon"].Port.Berths, Is.EqualTo(6));
            Assert.That(a["marina-pontoon"].Port.Side, Is.EqualTo(PortMooringSide.SternTo));
            foreach (string id in new[] { "lighthouse", "mooring-bollard", "container-block", "container-row" })
            {
                Assert.That(a[id].Port, Is.Null, id);
            }
        }

        [Test]
        public void ThePortTableReadsBackAndRefusesNonsense()
        {
            AssetDefinition quay = Assets()["quay-section"];
            AssetDefinition again = AssetDefinition.Parse(quay.ToToml());
            Assert.That(again.Port, Is.Not.Null);
            Assert.That(again.Port.Kind, Is.EqualTo(PortKind.Quay));
            Assert.That(again.Port.Handles, Is.EqualTo(quay.Port.Handles));
            Assert.That(again.Port.BerthLengthMetres, Is.EqualTo(quay.Port.BerthLengthMetres));
            Assert.That(again.Port.TonnesPerHour, Is.EqualTo(quay.Port.TonnesPerHour));

            const string head = "id = \"pier\"\ntype = \"prop\"\nmodel = \"model.glb\"\nwidth_m = 20.0\ndepth_m = 10.0\n";
            Assert.Throws<ModException>(() => AssetDefinition.Parse(head + "[port]\nkind = \"spaceport\"\n"));
            Assert.Throws<ModException>(() => AssetDefinition.Parse(head + "[port]\nkind = \"quay\"\nhandles = [\"unicorns\"]\n"));
            Assert.Throws<ModException>(() => AssetDefinition.Parse(head + "[port]\nkind = \"crane\"\nberths = 2\n"));
            AssetDefinition pier = AssetDefinition.Parse(head + "[port]\nkind = \"quay\"\nberths = 2\n");
            Assert.That(pier.Port.BerthLengthMetres, Is.EqualTo(10.0), "the front edge shared between the berths");
            Assert.That(AssetDefinition.Parse(head).Port, Is.Null);
        }

        [Test]
        public void AQuayStandsOnTheShoreFacingDeepEnoughWater()
        {
            PortFacility quay = Quay(1, 0f);
            Assert.That(PortSiting.Refusal(quay, Dry, null), Is.Null);
            Assert.That(quay.Berths.Count, Is.EqualTo(1));
            PortBerth b = quay.Berths[0];
            Assert.That(b.DepthMetres, Is.EqualTo(10f));
            Assert.That(b.MaxDraughtMetres, Is.EqualTo(9f), "10 m of water less a metre under the keel");
            Assert.That(b.Z, Is.EqualTo(0f).Within(0.01f), "the berth is on the front edge");
            Assert.That(b.LengthMetres, Is.EqualTo(50f));

            PortFacility shallow = Quay(2, 0f, ShallowSea);
            Assert.That(shallow.Berths[0].Usable, Is.False);
            Assert.That(PortSiting.Refusal(shallow, Dry, null), Is.EqualTo("The water at the berth is too shallow."));

            // Turned round: its front is to the land.
            PortFacility inland = At("quay-section", 3, 0f, -(float)Assets()["quay-section"].DepthMetres * 0.5f, 180f);
            Assert.That(PortSiting.Refusal(inland, Dry, null), Is.EqualTo("Its front must face the water."));

            // Out in the water: its back is not on land.
            PortFacility afloat = At("quay-section", 4, 0f, 100f, 0f);
            Assert.That(PortSiting.Refusal(afloat, Dry, null), Is.EqualTo("Its back must stand on dry land, its front to the water."));
        }

        [Test]
        public void QuaysEndToEndMakeOneLineAndCranesAddWhatTheyHandle()
        {
            var ports = new PortFacilities();
            PortFacility crane = At("container-crane", 9, 0f, -6f, 0f);
            Assert.That(PortSiting.Refusal(crane, Dry, new[] { Quay(1, -50f), Quay(2, 0f) }), Is.Null);
            Assert.That(PortSiting.Refusal(At("container-crane", 9, 0f, -6f, 90f), Dry, new[] { Quay(2, 0f) }), Is.EqualTo("A crane stands on a quay, facing the water."));
            Assert.That(PortSiting.Refusal(At("container-crane", 9, 0f, -300f, 0f), Dry, new[] { Quay(2, 0f) }), Is.Not.Null);

            ports.SetFacilities(new[] { Quay(3, 50f), Quay(1, -50f), Quay(2, 0f), Quay(7, 400f), crane });
            Assert.That(ports.All.Select(f => f.Id), Is.EqualTo(new[] { 1, 2, 3, 7, 9 }));
            Assert.That(ports.Lines.Count, Is.EqualTo(2));
            PortLine line = ports.Line(1);
            Assert.That(line.Facilities, Is.EqualTo(new[] { 1, 2, 3 }), "in order along the quay");
            Assert.That(line.Berths.Count, Is.EqualTo(3));
            Assert.That(line.Cranes, Is.EqualTo(new[] { 9 }));
            Assert.That(ports.Get(9).QuayId, Is.EqualTo(2));
            Assert.That(ports.LineOf(9), Is.SameAs(line));
            Assert.That(line.HandlesAll(PortCargo.Containers), Is.True, "the crane brings containers");
            Assert.That(ports.Line(7).HandlesAll(PortCargo.Containers), Is.False);
            Assert.That(line.PerHour[(int)PortUnit.Tonnes], Is.EqualTo(300.0), "three quays of 100 t an hour");
            Assert.That(line.Capacity(PortCargo.Containers), Is.EqualTo(35.0));
            Assert.That(ports.Handling(PortCargo.Containers).Select(l => l.Id), Is.EqualTo(new[] { 1 }));
            Assert.That(ports.Nearest(390f, -5f, PortCargo.Bulk).Id, Is.EqualTo(7));
        }

        [Test]
        public void ALongShipFindsAndBooksBerthsInARow()
        {
            var ports = new PortFacilities();
            ports.SetFacilities(new[] { Quay(1, -50f), Quay(2, 0f), Quay(3, 50f), At("container-crane", 9, 0f, -6f, 0f) });
            const long now = 1_000_000;

            // A 140 m feeder, 8 m draught, 23 m beam: three 50 m sections.
            PortMooring m = ports.FindBerth(PortCargo.Containers, 140f, 8f, 23f, now);
            Assert.That(m, Is.Not.Null);
            Assert.That(m.Berths, Is.EqualTo(new[] { PortBerth.Of(1, 0), PortBerth.Of(2, 0), PortBerth.Of(3, 0) }));
            Assert.That(m.X, Is.EqualTo(0f).Within(0.01f));
            Assert.That(m.Z, Is.EqualTo(12f).Within(0.01f), "its side at the quay face");
            Assert.That(m.Heading, Is.EqualTo(90f), "lying along the quay");
            Assert.That(ports.FindBerth(PortCargo.Containers, 140f, 9.5f, 23f, now), Is.Null, "too deep for 10 m of water");
            Assert.That(ports.FindBerth(PortCargo.Containers, 200f, 8f, 23f, now), Is.Null, "longer than the quay");

            Assert.That(ports.Book(m, 42, now, now + 3_600_000), Is.True);
            Assert.That(ports.Occupant(PortBerth.Of(2, 0), now)?.Vessel, Is.EqualTo(42));
            Assert.That(ports.FindBerth(PortCargo.General, 30f, 4f, 8f, now), Is.Null, "every section is taken");
            Assert.That(ports.Book(new[] { PortBerth.Of(3, 0) }, 43, now, now + 10), Is.False);
            Assert.That(ports.FindBerth(PortCargo.General, 30f, 4f, 8f, now + 3_600_000), Is.Not.Null, "free once the booking runs out");

            Assert.That(ports.Release(42), Is.EqualTo(3));
            PortMooring small = ports.FindBerth(PortCargo.Fish, 22f, 3f, 7f, now, 60f, 0f);
            Assert.That(small.Berths, Is.EqualTo(new[] { PortBerth.Of(3, 0) }), "one section, the nearest");
            Assert.That(ports.NearestBerth(PortCargo.Fish, -60f, 5f)?.FacilityId, Is.EqualTo(1));
        }

        [Test]
        public void FerriesLieAtTheTerminalOrSternOnAtTheLinkspanAndBoatsAtTheMarina()
        {
            var ports = new PortFacilities();
            AssetDefinition span = Assets()["linkspan"];
            AssetDefinition marina = Assets()["marina-pontoon"];
            ports.SetFacilities(new[]
            {
                At("ferry-terminal", 1, 0f, -(float)Assets()["ferry-terminal"].DepthMetres * 0.5f, 0f),
                At("linkspan", 2, 100f, -(float)span.DepthMetres * 0.5f, 0f),
                // The marina's walkway 10 m inside its front edge is on z = 5, over the water.
                At("marina-pontoon", 3, 300f, 5f + 10f - (float)marina.DepthMetres * 0.5f, 0f),
            });

            Assert.That(ports.Lines.Count, Is.EqualTo(3), "only quays join");
            PortMooring ferry = ports.FindBerth(PortCargo.Vehicles, 110f, 5f, 20f, 0);
            Assert.That(ferry.LineId, Is.EqualTo(2));
            Assert.That(ferry.Heading, Is.EqualTo(0f), "bow out, stern to the ramp");
            Assert.That(ferry.Z, Is.EqualTo(55f).Within(0.01f));
            Assert.That(ports.FindBerth(PortCargo.Passengers, 110f, 5f, 20f, 0).LineId, Is.EqualTo(1));
            Assert.That(ports.FindBerth(PortCargo.Passengers, 140f, 5f, 20f, 0), Is.Null, "longer than the terminal takes");

            PortLine boats = ports.Line(3);
            Assert.That(boats.Berths.Count, Is.EqualTo(6));
            Assert.That(boats.Berths.All(b => b.LengthMetres == 10f && b.Usable), Is.True);
            Assert.That(boats.Berths[0].Z, Is.EqualTo(5f).Within(0.01f));
            Assert.That(ports.Take(3, PortCargo.Leisure, 99, 0), Is.EqualTo(99), "boats are not limited by the hour");
            Assert.That(ports.FindBerth(PortCargo.Leisure, 12f, 1f, 4f, 0), Is.Null, "a 12 m boat is longer than a finger");
            Assert.That(ports.FindBerth(PortCargo.Leisure, 9f, 1f, 3f, 0).Berths.Count, Is.EqualTo(1));
        }

        [Test]
        public void HandlingStaysWithinTheHourAndTheStateIsSaved()
        {
            var ports = new PortFacilities();
            ports.SetFacilities(new[] { Quay(1, 0f), Quay(2, 50f), At("container-crane", 9, 0f, -6f, 0f) });
            const long hour = PortFacilities.MsPerHour;
            Assert.That(ports.Take(1, PortCargo.Containers, 50, 5 * hour), Is.EqualTo(35.0));
            Assert.That(ports.Take(1, PortCargo.Containers, 10, 5 * hour + 1000), Is.EqualTo(0.0));
            Assert.That(ports.Take(1, PortCargo.Bulk, 150, 5 * hour), Is.EqualTo(150.0), "tonnes are their own count");
            Assert.That(ports.Take(1, PortCargo.Passengers, 10, 5 * hour), Is.EqualTo(0.0), "a quay takes no passengers");
            Assert.That(ports.Handled(1, PortUnit.Teu, 5 * hour), Is.EqualTo(35.0));
            Assert.That(ports.Take(1, PortCargo.Containers, 10, 6 * hour), Is.EqualTo(10.0), "a new hour");
            Assert.That(ports.Book(new[] { PortBerth.Of(2, 0) }, 7, 6 * hour, 8 * hour), Is.True);

            var stream = new MemoryStream();
            ports.Write(new BinaryWriter(stream));
            var loaded = new PortFacilities();
            stream.Position = 0;
            loaded.Read(new BinaryReader(stream));
            loaded.SetFacilities(new[] { Quay(1, 0f), Quay(2, 50f), At("container-crane", 9, 0f, -6f, 0f) });
            Assert.That(loaded.Occupant(PortBerth.Of(2, 0), 7 * hour)?.Vessel, Is.EqualTo(7));
            Assert.That(loaded.Handled(1, PortUnit.Teu, 6 * hour), Is.EqualTo(10.0));
            Assert.That(loaded.Take(1, PortCargo.Containers, 50, 6 * hour), Is.EqualTo(25.0));

            var again = new MemoryStream();
            loaded.Write(new BinaryWriter(again));
            stream.Position = 0;
            var first = new MemoryStream();
            ports.Take(1, PortCargo.Containers, 50, 6 * hour);
            ports.Write(new BinaryWriter(first));
            Assert.That(again.ToArray(), Is.EqualTo(first.ToArray()), "the same state writes the same bytes");

            // The quay with the booking is demolished: its booking goes with it.
            loaded.SetFacilities(new[] { Quay(1, 0f) });
            Assert.That(loaded.Bookings(7 * hour).Count(), Is.EqualTo(0));
            Assert.That(loaded.Line(1).Capacity(PortCargo.Containers), Is.EqualTo(0.0), "the crane is gone too");
        }

        [Test]
        public void CargoKindsOfShipsMapToWhatPortsHandle()
        {
            Assert.That(PortSpec.FromVehicleCargo("container"), Is.EqualTo(PortCargo.Containers));
            Assert.That(PortSpec.FromVehicleCargo("vehicles"), Is.EqualTo(PortCargo.Vehicles));
            Assert.That(PortSpec.FromVehicleCargo("chilled"), Is.EqualTo(PortCargo.Fish));
            Assert.That(PortSpec.FromVehicleCargo("liquid"), Is.EqualTo(PortCargo.Liquid), "tankers go to jetties, not bulk quays (#428)");
            Assert.That(PortSpec.FromVehicleCargo("gas"), Is.EqualTo(PortCargo.Gas));
            Assert.That(PortSpec.FromVehicleCargo("bulk"), Is.EqualTo(PortCargo.Bulk));
            Assert.That(PortSpec.FromVehicleCargo(""), Is.EqualTo(PortCargo.None));
            Assert.That(PortSpec.UnitOf(PortCargo.Cruise), Is.EqualTo(PortUnit.Passengers));
            Assert.That(PortSpec.UnitOf(PortCargo.Fish), Is.EqualTo(PortUnit.Tonnes));
        }

        /// <summary>
        /// Issue #570: every facility has an upkeep (its kind's, or its own
        /// <c>upkeep_cents_per_year</c>), its asset's jobs are posts on the
        /// labour market, and the ports cost their upkeep and their staff's wages.
        /// </summary>
        [Test]
        public void PortsCostTheirUpkeepAndTheirStaff()
        {
            Dictionary<string, AssetDefinition> a = Assets();
            foreach (AssetDefinition d in a.Values.Where(d => d.Port != null))
            {
                Assert.That(d.Port.UpkeepCentsPerYear, Is.GreaterThan(0), $"{d.Id} has an upkeep");
            }

            Assert.That(a["ferry-terminal"].Jobs, Is.GreaterThan(0), "the ferry terminal employs people");
            var own = new Dictionary<string, object> { ["port"] = new Dictionary<string, object> { ["kind"] = "quay", ["upkeep_cents_per_year"] = 1_234_00L } };
            Assert.That(PortSpec.Read("x", own, 50).UpkeepCentsPerYear, Is.EqualTo(1_234_00L));
            var wrong = new Dictionary<string, object> { ["port"] = new Dictionary<string, object> { ["kind"] = "quay", ["upkeep_cents_per_year"] = -1L } };
            Assert.Throws<ModException>(() => PortSpec.Read("x", wrong, 50));

            PortFacility quay = Quay(1, 0f);
            PortFacility terminal = At("ferry-terminal", 2, 400f, -(float)a["ferry-terminal"].DepthMetres * 0.5f, 0f);
            terminal.Jobs = a["ferry-terminal"].Jobs;
            var ports = new PortFacilities();
            ports.SetFacilities(new[] { quay, terminal });

            var posts = new List<Core.Economy.PublicPost>();
            PortBudget.AddPosts(ports, posts);
            Assert.That(posts.Select(p => p.Id), Is.EqualTo(new[] { PortBudget.PostId(2) }), "only the terminal has jobs");
            Assert.That(posts[0].Posts.Sum(), Is.EqualTo(terminal.Jobs));
            Assert.That(posts[0].Posts[0], Is.GreaterThan(0), "dockers and deckhands");

            long upkeep = (quay.Spec.UpkeepCentsPerYear + terminal.Spec.UpkeepCentsPerYear) / 12;
            Assert.That(PortBudget.MonthlyCents(ports, null), Is.EqualTo(upkeep));
            Assert.That(PortBudget.MonthlyCents(ports, id => id == PortBudget.PostId(2) ? 80_000_00 : 0), Is.EqualTo(upkeep + 80_000_00));
            Assert.That(PortBudget.MonthlyCents(null, null), Is.Zero);
        }
    }
}
