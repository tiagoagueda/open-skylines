using System;
using System.Collections.Generic;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Import;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Assets;
using OpenSkylines.Simulation.Zoning;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Stands a real place's buildings on the map at the start of a new game
    /// (issue #150): each OpenStreetMap footprint the map was built with
    /// (<see cref="OsmBuildings"/>) becomes a finished building with its
    /// storeys, uses, homes and jobs. It keeps its real outline, courtyards
    /// and all (<see cref="FootprintOutline"/>, issue #263), and its footprint
    /// is the outline's bounding rectangle (the rectangle of the same area
    /// when the outline cannot be used); its plot is the footprint, so zoned
    /// plots keep off it; its plot key names the OSM element. It takes the zone closest to its use
    /// and height, so firms and services treat it like a zoned building,
    /// though the zoning layer is not painted. Buildings over a real-world
    /// landmark already placed are left out. Those OpenStreetMap tags as
    /// heritage (<see cref="OsmBuilding.Heritage"/>) stand listed (issue #277). A saved game keeps its
    /// buildings as any others (zoning.buildings).
    /// </summary>
    public sealed class ImportOsmBuildingsCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Given("buildings", m_Buildings);

        readonly IReadOnlyList<OsmBuilding> m_Buildings;

        /// <summary>Buildings stood on the map.</summary>
        public int Placed { get; private set; }

        public ImportOsmBuildingsCommand(IReadOnlyList<OsmBuilding> buildings) => m_Buildings = buildings ?? Array.Empty<OsmBuilding>();

        /// <summary>
        /// Queues the buildings of the open map, when it is a real place built
        /// with them. For a new game only: a saved game keeps what stands.
        /// Returns how many.
        /// </summary>
        public static int EnqueueForNewGame()
        {
            if (!MapSession.HasMap || !MapSession.Current.Definition.IsGeographic || string.IsNullOrEmpty(MapSession.Folder)) return 0;
            List<OsmBuilding> buildings;
            try
            {
                buildings = OsmBuildings.Load(MapSession.Folder);
            }
            catch (Exception e) when (e is System.IO.IOException || e is System.IO.InvalidDataException || e is UnauthorizedAccessException)
            {
                UnityEngine.Debug.LogWarning($"OpenSkylines: the map's buildings could not be read: {e.Message}");
                return 0;
            }

            if (buildings.Count == 0) return 0;
            CommandQueue.Enqueue(new ImportOsmBuildingsCommand(buildings));
            return buildings.Count;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            TerrainMap map = MapSession.Current;
            var landmarks = new List<float2>();
            foreach (PlacedAsset placed in PlacedAssets.All(entityManager))
            {
                if (AssetCatalog.Current?.Find(placed.AssetKey)?.Definition.Type == BuildingType.Landmark) landmarks.Add(placed.Position);
            }

            var buildings = new List<Building>(m_Buildings.Count);
            var premises = new List<bool>(m_Buildings.Count);
            var outlines = new List<FootprintOutline>(m_Buildings.Count);
            var listed = new List<bool>(m_Buildings.Count);
            foreach (OsmBuilding osm in m_Buildings)
            {
                var footprint = new Rect2(new float2(osm.CentreX, osm.CentreZ), new float2(osm.ForwardX, osm.ForwardZ), new float2(osm.HalfWidth, osm.HalfDepth));
                FootprintOutline outline = OutlineOf(osm, ref footprint);
                if (OnLandmark(footprint, landmarks)) continue;

                OsmBuildingKind kind = osm.Kind == OsmBuildingKind.Unknown ? KindFromPlan(map, footprint.Centre) : osm.Kind;
                buildings.Add(ToBuilding(osm, kind, footprint, map));
                premises.Add(!OsmBuildings.IsEmpty(kind));
                outlines.Add(outline);
                listed.Add(osm.Heritage);
            }

            // Buildings tagged heritage or listed_status stand listed (issue #277).
            Placed = BuildingPlacement.AddStanding(entityManager, buildings, premises, outlines, listed);
        }

        /// <summary>
        /// The real outline of an OSM building (issue #263), courtyards and
        /// all, and its footprint: the outline's bounding rectangle. Null for
        /// a plain rectangle (its footprint is then that rectangle) or an
        /// outline that cannot be used (the footprint stays the rectangle of
        /// the same area).
        /// </summary>
        public static FootprintOutline OutlineOf(OsmBuilding osm, ref Rect2 footprint)
        {
            FootprintOutline outline = FootprintOutline.FromRings(osm.Rings, osm.OuterRings);
            if (outline == null || !BuildingOutlines.Bounds(outline, footprint.Forward, out Rect2 bounds)) return null;
            footprint = bounds;
            bool rectangle = !outline.HasHoles && outline.RingCount == 1 && outline.Area >= bounds.Area * 0.97f;
            return rectangle ? null : outline;
        }

        static bool OnLandmark(in Rect2 footprint, List<float2> landmarks)
        {
            foreach (float2 p in landmarks)
            {
                if (footprint.Contains(p, 2f)) return true;
            }

            return false;
        }

        /// <summary>What a <c>building=yes</c> most likely is, from the land-use plan where it stands.</summary>
        public static OsmBuildingKind KindFromPlan(TerrainMap map, float2 at)
        {
            LandUse plan = map == null ? LandUse.Unplanned : (LandUse)map.LandUsePlan.At(at);
            return plan switch
            {
                LandUse.Residential => OsmBuildingKind.Residential,
                LandUse.Commercial => OsmBuildingKind.Office,
                LandUse.IndustrialLight or LandUse.IndustrialHeavy => OsmBuildingKind.Industrial,
                LandUse.Agricultural => OsmBuildingKind.Farmhouse,
                LandUse.Transport => OsmBuildingKind.Warehouse,
                LandUse.Park or LandUse.Natural or LandUse.Protected => OsmBuildingKind.Outbuilding,
                _ => OsmBuildingKind.House,
            };
        }

        /// <summary>The game building for an OSM building of a given kind.</summary>
        public static Building ToBuilding(OsmBuilding osm, OsmBuildingKind kind, in Rect2 footprint, TerrainMap map)
        {
            OsmStoreys storeys = OsmBuildings.Storeys(osm, kind);
            float[] areas = OsmBuildings.UseAreas(kind, storeys.Floors, osm.Area);
            var b = new Building
            {
                Plot = footprint,
                PlotKey = OsmBuildings.PlotKeyOf(osm.Id),
                Footprint = footprint,
                Floors = (byte)math.clamp(storeys.Floors, 1, 255),
                BasementLevels = (byte)math.clamp(storeys.BasementLevels, 0, 255),
                GroundFloorHeight = storeys.GroundFloorHeight,
                UpperFloorHeight = storeys.UpperFloorHeight,
                BasementLevelHeight = BuildingGenerator.BasementLevelHeight,
                RoofHeight = storeys.RoofHeight,
                Roof = storeys.Gable ? RoofKind.Gable : RoofKind.Flat,
                HousingArea = areas[OsmBuildings.Housing],
                ShopsArea = areas[OsmBuildings.Shops],
                OfficesArea = areas[OsmBuildings.Offices],
                IndustryArea = areas[OsmBuildings.Industry],
                FarmingArea = areas[OsmBuildings.Farming],
                // Parking stays 0: a real building predates today's parking rules and has what it has.
                StyleSeed = (uint)(((ulong)osm.Id * 0x9E3779B97F4A7C15UL) >> 32),
                BuiltYear = (short)math.clamp(osm.StartYear, 0, short.MaxValue),
                GroundLevel = BuildingPlacement.GroundLevel(map, footprint),
            };
            b.BasementArea = osm.Area * b.BasementLevels;

            if (!OsmBuildings.IsEmpty(kind))
            {
                b.Homes = b.HousingArea <= 0f ? 0 : b.HousingArea <= BuildingGenerator.SingleHomeMaxArea ? 1 : (int)math.floor(b.HousingArea / BuildingGenerator.FlatArea);
                b.Jobs = (int)math.round(b.ShopsArea / BuildingGenerator.ShopAreaPerJob + b.OfficesArea / BuildingGenerator.OfficeAreaPerJob +
                                         b.IndustryArea / BuildingGenerator.IndustryAreaPerJob + b.FarmingArea / BuildingGenerator.FarmAreaPerJob);
                b.Zone = ZoneFor(b.MainUse, b.Height);
            }

            b.BuildDays = ZoneCatalog.Construction.Days(b.Floors, b.BasementLevels, b.FloorArea + b.BasementArea);
            return b;
        }

        /// <summary>
        /// The zoning-layer value of the zone closest to a building: of the zones
        /// whose main use is its own, the lowest that allows its height, else the
        /// tallest; 0 when no zone has that use.
        /// </summary>
        public static byte ZoneFor(BuildingUse use, float height)
        {
            IReadOnlyList<ZoneRules> zones = ZoneCatalog.Zones;
            int fit = -1, tallest = -1;
            for (int i = 0; i < zones.Count; i++)
            {
                ZoneRules z = zones[i];
                if (z == null || !z.AllowsBuildings || z.MainUse != use) continue;
                if (tallest < 0 || z.MaxHeight > zones[tallest].MaxHeight) tallest = i;
                if (z.MaxHeight >= height && (fit < 0 || z.MaxHeight < zones[fit].MaxHeight)) fit = i;
            }

            int chosen = fit >= 0 ? fit : tallest;
            return chosen < 0 ? (byte)0 : (byte)(chosen + 1);
        }
    }
}
