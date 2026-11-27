using OpenSkylines.Core.Services;
using Unity.Entities;

namespace OpenSkylines.Core.Zoning
{
    /// <summary>
    /// What fire is doing or has done to a building (issue #288,
    /// docs/design/SERVICES.md "Fire"): on a building while it burns, and
    /// after, scorched or burnt out, until it is renovated, rebuilt or pulled
    /// down. Set only by <c>Simulation.Services.FireSystem</c>; saved with the
    /// fires (<c>services.fires</c>). This is what the presentation's
    /// <c>fire</c> degradation (docs/ASSETS.md, issue #389) reads:
    /// <see cref="State"/>, and while burning <see cref="IntensityPercent"/>.
    /// A building without it has never burnt (or was repaired since).
    /// </summary>
    public struct BuildingFire : IComponentData
    {
        public FireState State;

        /// <summary>How fierce the fire is now, 0 to 100 (0 once out).</summary>
        public byte IntensityPercent;

        /// <summary>Damage the fire did, 0 to 100 (100: lost).</summary>
        public byte DamagePercent;

        /// <summary>
        /// The building's condition when the fire went out, thousandths: once its
        /// condition is above it (renovated, rebuilt), the marks are gone.
        /// </summary>
        public short ScarConditionPermille;

        /// <summary>Whether it burns now.</summary>
        public readonly bool Burning => State == FireState.Burning;

        /// <summary>A building's fire state (<see cref="FireState.None"/> without one).</summary>
        public static FireState StateOf(EntityManager em, Entity e) =>
            em.HasComponent<BuildingFire>(e) ? em.GetComponentData<BuildingFire>(e).State : FireState.None;
    }
}
