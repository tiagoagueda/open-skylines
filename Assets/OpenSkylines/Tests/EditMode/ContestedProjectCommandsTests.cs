using System.IO;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core.Politics;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Contested projects (issue #315): the approved copies of the placing
    /// commands, which politics keeps in saved games until it decides.
    /// </summary>
    public class ContestedProjectCommandsTests
    {
        static T RoundTrip<T>(IProposalPayload payload) where T : class
        {
            var bytes = new MemoryStream();
            using (var o = new BinaryWriter(bytes, System.Text.Encoding.UTF8, true))
            {
                payload.WritePayload(o);
            }

            bytes.Position = 0;
            return ProposalPayloads.Reader(payload.PayloadId)(new BinaryReader(bytes)) as T;
        }

        [Test]
        public void AProposedServiceBuildingComesBackApprovedFromASave()
        {
            var asked = new PlaceServiceBuildingCommand("garbage.landfill", new float2(1_234.5f, -678.25f), 90f, false);
            Assert.That(asked.Approved, Is.False);
            PlaceServiceBuildingCommand approved = asked.AsApproved();
            Assert.That(approved.Approved, Is.True, "politics carries out the approved copy, which asks no consent again");

            var back = RoundTrip<PlaceServiceBuildingCommand>(approved);
            Assert.That(back, Is.Not.Null);
            Assert.That(back.Service, Is.EqualTo("garbage.landfill"));
            Assert.That(back.Position, Is.EqualTo(asked.Position));
            Assert.That(back.Yaw, Is.EqualTo(90f));
            Assert.That(back.Editor, Is.False);
            Assert.That(back.Approved, Is.True);
        }

        [Test]
        public void AProposedUtilityFacilityComesBackApprovedFromASave()
        {
            var asked = new PlaceUtilityFacilityCommand("power.coal", new float3(500f, 12f, -250f), 1.5f, false, 40_000_000);
            var back = RoundTrip<PlaceUtilityFacilityCommand>(asked.AsApproved());
            Assert.That(back, Is.Not.Null);
            Assert.That(back.Type, Is.EqualTo("power.coal"));
            Assert.That(back.Position, Is.EqualTo(asked.Position));
            Assert.That(back.Yaw, Is.EqualTo(1.5f));
            Assert.That(back.CapacityOverride, Is.EqualTo(40_000_000));
            Assert.That(back.Approved, Is.True);
        }
    }
}
