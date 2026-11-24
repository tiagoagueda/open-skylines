using System.Collections.Generic;
using OpenSkylines.Core.Assets;
using Unity.Mathematics;

namespace OpenSkylines.Core.Zoning
{
    /// <summary>
    /// Grows buildings from package models (<see cref="AssetCatalog.Growables"/>)
    /// instead of generated ones. A model fits a plot when the zone's group is
    /// one of the model's zones, its type is a use the zone allows, it stands
    /// inside the setbacks, under the height limit, the site coverage and the
    /// floor area ratio, its mix of uses is within the zone's shares, and its
    /// parking can be provided; and it uses at least a quarter of the floor
    /// area the zone allows on the plot, so a lone house does not take a plot
    /// zoned for a block. Models are drawn at their real size, never scaled.
    /// Among the models that fit one is picked from the random stream, so the
    /// same plot, seed and packages give the same building on every machine.
    /// </summary>
    public static class PackBuildings
    {
        /// <summary>Smallest share of the floor area the zone allows on a plot that a model must use.</summary>
        public const float MinUseOfAllowedArea = 0.25f;

        /// <summary>The use a growable type puts its floor area into.</summary>
        public static BuildingUse UseOf(BuildingType type) => type switch
        {
            BuildingType.Commercial => BuildingUse.Shops,
            BuildingType.Office => BuildingUse.Offices,
            BuildingType.Industrial => BuildingUse.Industry,
            BuildingType.Agricultural => BuildingUse.Farming,
            _ => BuildingUse.Housing,
        };

        /// <summary>The models of <paramref name="growables"/> that fit the plot, as buildings ready to place (without ground level and style).</summary>
        public static void Candidates(in Plot plot, ZoneRules zone, ConstructionRules construction,
            IReadOnlyList<CatalogAsset> growables, List<(CatalogAsset asset, Building building)> result)
        {
            result.Clear();
            if (zone == null || !zone.AllowsBuildings || growables == null) return;
            foreach (CatalogAsset asset in growables)
            {
                if (TryFit(plot, zone, construction, asset, 0f, out Building b))
                {
                    result.Add((asset, b));
                }
            }
        }

        /// <summary>
        /// Picks a model that fits the plot. False when none does: the caller
        /// then generates a building instead. In a zone of attached buildings
        /// the plot's ends decide: a corner plot takes a corner model, the end
        /// of a row an end model with its gable on the open side, and a plot
        /// between neighbours a model for the middle of a row; models for
        /// anywhere come next, and a middle-of-row model at an open end (its
        /// party wall showing) only when nothing else fits. Detached zones take
        /// only models for anywhere. Among equals, models that fill the plot's
        /// width are preferred, so buildings stand close.
        /// </summary>
        public static bool TryPick(in Plot plot, ZoneRules zone, ConstructionRules construction,
            IReadOnlyList<CatalogAsset> growables, ref Random random, out Building building)
        {
            building = default;
            var fits = new List<(CatalogAsset, Building)>();
            Candidates(plot, zone, construction, growables, fits);
            if (fits.Count == 0) return false;

            bool attached = zone.SideSetback < 0.5f;
            float buildable = plot.Frontage - 2f * zone.SideSetback;
            int best = int.MaxValue;
            bool bestFills = false;
            var chosenFrom = new List<(CatalogAsset, Building)>();
            foreach ((CatalogAsset asset, Building b) in fits)
            {
                int rank = Rank(asset.Definition.Placement, plot.Ends, attached);
                if (rank < 0) continue;
                float width = (float)asset.Definition.WidthMetres;
                bool fills = attached ? width >= buildable - 0.3f : width >= buildable * 0.75f;
                if (rank < best || (rank == best && fills && !bestFills))
                {
                    best = rank;
                    bestFills = fills;
                    chosenFrom.Clear();
                }

                if (rank == best && fills == bestFills) chosenFrom.Add((asset, b));
            }

            if (chosenFrom.Count == 0) return false;
            (CatalogAsset picked, Building chosen) = chosenFrom[random.NextInt(chosenFrom.Count)];
            float slack = math.max(0f, (buildable - (float)picked.Definition.WidthMetres) * 0.5f);
            if (!attached)
            {
                // A detached building sits anywhere across what the setbacks leave free.
                chosen.Footprint.Centre += plot.Area.Right * random.NextFloat(-slack, slack);
            }
            else if (slack > 0f)
            {
                // Narrower than its plot: against the neighbour, so the row stays closed.
                bool openLeft = (plot.Ends & PlotEnds.OpenLeft) != 0, openRight = (plot.Ends & PlotEnds.OpenRight) != 0;
                if (openLeft != openRight) chosen.Footprint.Centre += plot.Area.Right * (openLeft ? -slack : slack);
            }

            chosen.StyleSeed = random.NextUInt();
            building = chosen;
            return true;
        }

        /// <summary>
        /// How well a model's <see cref="AssetDefinition.Placement"/> suits a
        /// plot: 0 made for it (corner, end, middle of a row), 1 fine (anywhere),
        /// 2 only if nothing better (a middle-of-row model at an open end), -1 not
        /// at all. Left and right are as seen from the street.
        /// </summary>
        public static int Rank(string placement, PlotEnds ends, bool attached)
        {
            if (string.IsNullOrEmpty(placement)) return 1;
            if (!attached) return -1;
            bool openLeft = (ends & PlotEnds.OpenLeft) != 0, openRight = (ends & PlotEnds.OpenRight) != 0;
            switch (placement)
            {
                case "middle": return openLeft || openRight ? 2 : 0;
                case "end-left": return openLeft ? 0 : -1;
                case "end-right": return openRight ? 0 : -1;
                case "corner-left": return (ends & PlotEnds.CornerLeft) != 0 ? 0 : -1;
                case "corner-right": return (ends & PlotEnds.CornerRight) != 0 ? 0 : -1;
                default: return -1;
            }
        }

        /// <summary>Whether one model fits the plot under the zone's rules, and the building it makes there.</summary>
        public static bool TryFit(in Plot plot, ZoneRules zone, ConstructionRules construction, CatalogAsset asset, float lateralOffset, out Building b)
        {
            b = default;
            AssetDefinition d = asset.Definition;
            if (!AssetDefinition.IsGrowable(d.Type) || !d.Zones.Contains(zone.Group)) return false;

            float width = (float)d.WidthMetres, depth = (float)d.DepthMetres, height = (float)d.HeightMetres;
            int storeys = math.max(1, d.Storeys);
            if (width <= 0f || depth <= 0f || height <= 0f) return false;

            float plotArea = plot.Area.Area;
            float buildableWidth = plot.Frontage - 2f * zone.SideSetback;
            float buildableDepth = plot.Depth - zone.FrontSetback - zone.RearSetback;
            const float tolerance = 0.01f;
            if (width > buildableWidth + tolerance || depth > buildableDepth + tolerance) return false;
            if (height > zone.MaxHeight + tolerance) return false;
            float footprintArea = width * depth;
            if (footprintArea > zone.MaxSiteCoverage * plotArea + tolerance) return false;
            float floorArea = footprintArea * storeys;
            float allowed = zone.MaxFloorAreaRatio * plotArea;
            if (floorArea > allowed + tolerance || floorArea < allowed * MinUseOfAllowedArea) return false;

            // How the floor area divides: homes in flats of the usual size, the rest to the model's type.
            BuildingUse main = UseOf(d.Type);
            float housing, other;
            if (main == BuildingUse.Housing)
            {
                other = d.Jobs > 0 ? math.min(footprintArea, floorArea * 0.5f) : 0f;
                housing = floorArea - other;
                if (d.Households <= 0) return false;
            }
            else
            {
                housing = d.Households > 0 ? math.min(floorArea * 0.9f, d.Households * BuildingGenerator.FlatArea) : 0f;
                other = floorArea - housing;
            }

            // Business floor in a housing model is shops when the zone allows them, else offices.
            BuildingUse otherUse = main != BuildingUse.Housing ? main
                : zone.Share(BuildingUse.Shops).HasValue ? BuildingUse.Shops : BuildingUse.Offices;
            var area = new float[ZoneRules.UseCount];
            area[(int)BuildingUse.Housing] += housing;
            area[(int)otherUse] += other;
            for (int u = 0; u < ZoneRules.UseCount; u++)
            {
                float share = area[u] / floorArea;
                UseShare? rule = zone.Share((BuildingUse)u);
                float min = rule.HasValue ? rule.Value.MinMilli / 1000f : 0f;
                float max = rule.HasValue ? rule.Value.MaxMilli / 1000f : 0f;
                if (share < min - 0.001f || share > max + 0.001f) return false;
            }

            var footprint = new Rect2(
                plot.FrontMiddle - plot.Area.Forward * (zone.FrontSetback + depth * 0.5f) + plot.Area.Right * lateralOffset,
                plot.Area.Forward,
                new float2(width * 0.5f, depth * 0.5f));
            float floorHeight = height / storeys;
            b = new Building
            {
                Plot = plot.Area,
                PlotKey = plot.Key,
                Footprint = footprint,
                Zone = plot.Zone,
                Floors = (byte)math.min(storeys, 255),
                GroundFloorHeight = floorHeight,
                UpperFloorHeight = floorHeight,
                BasementLevelHeight = BuildingGenerator.BasementLevelHeight,
                Roof = RoofKind.Flat,
                RoofHeight = 0f,
                HousingArea = area[(int)BuildingUse.Housing],
                ShopsArea = area[(int)BuildingUse.Shops],
                OfficesArea = area[(int)BuildingUse.Offices],
                IndustryArea = area[(int)BuildingUse.Industry],
                FarmingArea = area[(int)BuildingUse.Farming],
                Homes = d.Households,
                Jobs = d.Jobs,
                AssetKey = asset.Key,
            };

            BuildingGenerator.Parking(ref b, plot, zone, construction, plotArea, math.max(1, d.BasementLevels));
            return b.ParkingSurface + b.ParkingUnderground >= b.ParkingRequired;
        }
    }
}
