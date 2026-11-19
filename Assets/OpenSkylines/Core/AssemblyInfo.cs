using System.Runtime.CompilerServices;

// Edit-mode tests set up agents and close budget months directly, through
// members kept internal so game code goes through the economy's own systems.
[assembly: InternalsVisibleTo("OpenSkylines.Tests.EditMode")]
