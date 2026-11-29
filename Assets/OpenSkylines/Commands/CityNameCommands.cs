using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Naming;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Territory;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Renames the issuer's municipality (issue #626): the city
    /// (<see cref="GameSetup.CityName"/>, saved in <c>core.game</c>), or, for a
    /// player seated in a neighbour, that neighbour (saved with the
    /// neighbours). The head's decision (<see cref="Permissions.PoliticsDecide"/>).
    /// The name is cleaned as a street name is (<see cref="CityNameCatalog.Clean"/>).
    /// </summary>
    public sealed class SetCityNameCommand : ISimCommand, IIssuedCommand, IValidatedCommand
    {
        /// <summary>Longest text a command may carry, characters (a peer's copy is checked again).</summary>
        public const int MaxSentChars = 256;

        public readonly string Name;

        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        public bool Applied { get; private set; }

        /// <summary>Why it did nothing (translatable, <see cref="Translations.Mark"/>), or null.</summary>
        public string Reason { get; private set; }

        public SetCityNameCommand(string name)
        {
            Name = CityNameCatalog.Clean(name);
        }

        public string Validate() => CommandLimits.First(
            Name != null && Name.Length <= MaxSentChars ? null : "Name is too long",
            Name == CityNameCatalog.Clean(Name) ? null : "Name has characters a city name may not");

        public void Apply(EntityManager em, ulong tick)
        {
            Applied = false;
            Reason = null;
            if (string.IsNullOrEmpty(Name))
            {
                Reason = Translations.Mark("A city needs a name.");
                return;
            }

            byte municipality = GovernanceSession.MunicipalityOf(Issuer);
            if (municipality == GovernanceSession.HomeMunicipality)
            {
                GameSetup.Current.CityName = Name;
                Applied = true;
                return;
            }

            TerrainMap map = MapSession.Current;
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            if (map == null || !query.TryGetSingleton(out SimClock clock)) return;
            NeighbourMunicipality neighbour = NeighbourSession.For(map, map.Territory, clock.WorldSeed).Find(municipality);
            if (neighbour == null) return;
            neighbour.Name = Name;
            Applied = true;
        }
    }
}
