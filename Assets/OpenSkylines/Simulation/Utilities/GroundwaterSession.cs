using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// The groundwater of the game in progress: the field over the open map, a
    /// sparse layer on the geology layer's 64 m cells, and the geology it reads. The utility system steps it; the groundwater save
    /// section stores what play changed. The ground comes from the map's
    /// geology (<see cref="MapGeology"/>), or with no geology (tests) from a
    /// <see cref="StandInGroundwater"/> on the map's ground.
    /// </summary>
    public static class GroundwaterSession
    {
        /// <summary>Size of the field when no map is open (tests): 20 km square around the origin.</summary>
        public const float NoMapSide = 20_000f;

        static GroundwaterField s_Field;
        static TerrainMap s_FieldMap;
        static bool s_FieldWithoutMap;
        static IGroundwaterGeology s_Geology;
        static IGroundwaterGeology s_Override;
        static IGroundwaterGeology s_FieldGeology;

        /// <summary>
        /// What the ground says about groundwater: an override (tests, mods)
        /// if set, else the map's geology, else the stand-in.
        /// </summary>
        public static IGroundwaterGeology Geology
        {
            get
            {
                if (s_Override != null)
                {
                    return s_Override;
                }

                GeologyModel model = MapGeology.Current;
                if (model != null)
                {
                    if (!(s_Geology is GeologyGroundwater g) || g.Model != model)
                    {
                        s_Geology = new GeologyGroundwater(model);
                    }
                }
                else if (!(s_Geology is StandInGroundwater))
                {
                    s_Geology = new StandInGroundwater(MapSession.GroundHeight);
                }

                return s_Geology;
            }
        }

        /// <summary>Uses this ground instead of the map's (tests, mods); null goes back to the map's.</summary>
        public static void Override(IGroundwaterGeology geology)
        {
            s_Override = geology;
            s_Field = null;
        }

        /// <summary>The geology was repainted (scenario editor): read the natural table again, keeping what play changed.</summary>
        public static void GeologyChanged()
        {
            if (s_Field != null)
            {
                s_Geology = null;
                s_FieldGeology = Geology;
                s_Field.Resample(s_FieldGeology);
            }
        }

        /// <summary>The field over the open map, made at the natural table the first time it is asked for.</summary>
        public static GroundwaterField Field
        {
            get
            {
                bool stale = s_Field == null
                    || (MapSession.HasMap ? s_FieldMap != MapSession.Current : !s_FieldWithoutMap)
                    || s_FieldGeology != Geology;
                if (stale)
                {
                    Create();
                }

                return s_Field;
            }
        }

        /// <summary>The groundwater layer's cell size on a map: the geology layer's (64 m on the default 8 m grid).</summary>
        public static int CellSizeFor(MapDefinition map) =>
            System.Math.Max(1, (int)System.Math.Round(map.CellSize * OpenSkylines.Core.Terrain.Layers.GeologyLayer.CellFactor));

        static void Create()
        {
            s_FieldGeology = Geology;
            if (MapSession.HasMap)
            {
                MapDefinition d = MapSession.Current.Definition;
                s_Field = GroundwaterField.Create(d.Min.x, d.Min.y, d.Width, d.Length, Geology, CellSizeFor(d));
                s_FieldMap = MapSession.Current;
                s_FieldWithoutMap = false;
            }
            else
            {
                s_Field = GroundwaterField.Create(-NoMapSide / 2, -NoMapSide / 2, NoMapSide, NoMapSide, Geology);
                s_FieldMap = null;
                s_FieldWithoutMap = true;
            }
        }

        /// <summary>Back to the natural table and clean ground (a new game, or tests).</summary>
        public static void Reset()
        {
            s_Field = null;
            s_FieldMap = null;
            s_FieldWithoutMap = false;
            s_FieldGeology = null;
            s_Geology = null;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Override = null;
            Reset();
        }
    }
}
