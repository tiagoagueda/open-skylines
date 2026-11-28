using Unity.Entities;

namespace OpenSkylines.Core.Zoning
{
    /// <summary>
    /// A listed building or monument (issue #277, <see cref="HeritageListing"/>):
    /// protected on its own, wherever it stands. On a <see cref="Building"/>
    /// entity; saved by the <c>zoning.heritage</c> section. Read it through
    /// <c>OpenSkylines.Simulation.Zoning.HeritageProtection</c>, which also
    /// counts protected heritage areas.
    /// </summary>
    public struct HeritageListed : IComponentData
    {
        /// <summary>The calendar year it was listed, or 0 when unknown (a real place's listed buildings, or listed in the scenario editor).</summary>
        public short ListedYear;
    }
}
