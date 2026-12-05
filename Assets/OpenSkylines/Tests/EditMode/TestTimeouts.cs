namespace OpenSkylines.Tests
{
    /// <summary>
    /// Time limits for tests that run long on a slow machine (issue #873).
    /// Unity's test framework stops any test after 180 s unless the test
    /// method itself carries <c>[Timeout]</c>: on a class or the assembly the
    /// attribute is ignored. The CI's slower Unity runner (frigg, a 2-core
    /// laptop) takes about three times as long as pegasus, so a test that takes
    /// more than a minute on pegasus needs <c>[Timeout(TestTimeouts.Slow)]</c>.
    /// </summary>
    public static class TestTimeouts
    {
        /// <summary>15 minutes: room for the slowest runner, still a stop for a test that hangs.</summary>
        public const int Slow = 15 * 60 * 1000;
    }
}
