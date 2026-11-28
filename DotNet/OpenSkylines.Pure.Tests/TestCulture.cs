using System;
using System.Globalization;
using NUnit.Framework;

/// <summary>
/// Runs the tests under the culture named by OPENSKYLINES_TEST_CULTURE
/// ("pt-PT", "de-DE"), when it is set; CI runs the suite once without it and
/// once with pt-PT (issue #525, docs/CI.md). Players run the game in their own
/// culture, which writes 1,5 for 1.5 and compares text by its own rules, so
/// parsing and formatting must name CultureInfo.InvariantCulture where they mean it.
/// Outside any namespace, so it applies to every test in the assembly.
/// </summary>
[SetUpFixture]
public sealed class TestCulture
{
    public const string Variable = "OPENSKYLINES_TEST_CULTURE";

    /// <summary>The culture asked for, or null for the machine's own.</summary>
    public static CultureInfo Requested { get; private set; }

    [OneTimeSetUp]
    public void SetCulture()
    {
        string name = Environment.GetEnvironmentVariable(Variable);
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        // Throws CultureNotFoundException when the runtime has no such culture
        // (.NET 8 in globalisation-invariant mode, without ICU), so a run that
        // cannot test the culture fails instead of passing in the invariant one.
        var culture = new CultureInfo(name.Trim(), false);
        Requested = culture;
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        TestContext.Progress.WriteLine($"Tests run under the {culture.Name} culture (1.5 is written {1.5.ToString(culture)}).");
    }
}

namespace OpenSkylines.Tests
{
    public class TestCultureTests
    {
        [Test]
        public void TestsRunUnderTheRequestedCulture()
        {
            if (TestCulture.Requested == null)
            {
                Assert.Pass($"{TestCulture.Variable} is not set: the machine's own culture.");
            }

            Assert.That(CultureInfo.CurrentCulture.Name, Is.EqualTo(TestCulture.Requested.Name));
            Assert.That(CultureInfo.DefaultThreadCurrentCulture?.Name, Is.EqualTo(TestCulture.Requested.Name));
        }
    }
}
