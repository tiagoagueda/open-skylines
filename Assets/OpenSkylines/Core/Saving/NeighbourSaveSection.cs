using OpenSkylines.Core.People;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Territory;

namespace OpenSkylines.Core.Saving
{
    /// <summary>
    /// The neighbouring municipalities' summed figures (<see cref="NeighbourSet"/>,
    /// issue #334): residents, jobs, unemployment, quality of life,
    /// attractiveness and their recent history. Which neighbours there are
    /// comes with the map's territory; this keeps how they have grown. A game
    /// whose neighbours were never asked for writes none and seeds them on
    /// first use, as does a save made before neighbours existed (seeding
    /// depends only on the map and the world seed, so it comes out the same).
    /// </summary>
    [SaveSection]
    public sealed class NeighbourSaveSection : SaveSection
    {
        public override string Id => "territory.neighbours";
        public override int Version => NeighbourSet.SaveVersion;
        public override int Order => 6;

        public override void Write(SaveWriter w)
        {
            NeighbourSet neighbours = NeighbourSession.Of(MapSession.Current);
            w.Out.Write(neighbours != null);
            neighbours?.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            if (r.In.ReadBoolean())
            {
                NeighbourSet neighbours = NeighbourSet.Read(r.In, r.Version);
                NeighbourSession.Set(MapSession.Current, neighbours);
                CityMarkets.Neighbours = neighbours; // what migration compares with (issue #271)
            }
            else
            {
                Forget();
            }
        }

        public override void ReadMissing(SaveReader reader) => Forget();

        // Seeded again on the first month (NeighbourMonthSystem), the same as they started.
        static void Forget()
        {
            NeighbourSession.Clear();
            CityMarkets.Neighbours = new NoNeighbours();
        }
    }
}
