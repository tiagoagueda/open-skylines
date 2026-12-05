using System;
using System.Linq;
using NUnit.Framework;
using OpenSquare.Core.Assets;
using OpenSquare.Scripting;

namespace OpenSquare.Tests
{
    /// <summary>Asset zones name the rulesets' land-use groups (Core cannot see Scripting, so a test keeps them in step).</summary>
    public class AssetZoneTests
    {
        [Test]
        public void ZoneGroupsMatchTheRulesetLandUseGroups()
        {
            string[] groups = Enum.GetNames(typeof(LandUseGroup)).Select(n => n.ToLowerInvariant()).ToArray();
            Assert.That(AssetDefinition.ZoneGroups, Is.EquivalentTo(groups));
        }
    }
}
