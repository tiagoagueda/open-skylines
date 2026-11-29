using System.Collections.Generic;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Where the commands that build on the land act, for the municipal check
    /// once neighbours have governments of their own (issue #442): roads
    /// (their curve, a point and the brush around it), zoning, buildings and
    /// district painting. Only <see cref="CommandPermissions.MunicipalPlacesOf"/>
    /// reads it, so a territorial office's district check (<see cref="IPlacedCommand"/>)
    /// and single player are unchanged: these commands stay city-wide there.
    /// A command not listed here has no land of its own (null).
    /// </summary>
    public static class LandPlaces
    {
        /// <summary>The map positions (x, z) <paramref name="command"/> builds on, or null when it is not a land command.</summary>
        public static IEnumerable<float2> Of(ISimCommand command)
        {
            switch (command)
            {
                case BuildRoadCommand road:
                    return Curve(road.Curve.A, road.Curve.B, road.Curve.C, road.Curve.D);
                case BulldozeRoadCommand bulldoze:
                    return CommandPermissions.Circle(bulldoze.Point.xz, bulldoze.Radius);
                case SetCrossSectionCommand section:
                    return new[] { section.Point.xz };
                case BuildRoundaboutCommand roundabout:
                    return CommandPermissions.Circle(roundabout.Point.xz, 40f);
                case BuildRoadGridCommand grid:
                    return Corners(grid.Grid);
                case PaintZoneCommand zone:
                    return CommandPermissions.Circle(zone.Centre, zone.Radius);
                case ZoneAreaCommand area:
                    // A rectangle's corners and middle; a strip or a block by its point (each cell still keeps to the city's boundary).
                    return new[] { area.A, area.B, new float2(area.A.x, area.B.y), new float2(area.B.x, area.A.y), (area.A + area.B) * 0.5f };
                case SetSpeedZoneCommand speedZone:
                    return CommandPermissions.Circle(speedZone.Centre, speedZone.Radius);
                case PlaceBuildingCommand building:
                    return new[] { building.Point };
                case DemolishBuildingCommand demolish:
                    return new[] { demolish.Point };
                case PaintDistrictCommand district:
                    return CommandPermissions.Circle(district.Centre, district.Radius);
                default:
                    return null;
            }
        }

        // Every corner and crossing of the grid's blocks.
        static IEnumerable<float2> Corners(OpenSkylines.Core.Roads.StreetGrid grid)
        {
            var along = new float2(math.cos(grid.Angle), math.sin(grid.Angle));
            var across = new float2(-along.y, along.x);
            var from = new float2(grid.CentreX, grid.CentreZ) - along * (grid.Width * 0.5f) - across * (grid.Depth * 0.5f);
            for (int i = 0; i <= grid.Columns; i++)
            {
                for (int j = 0; j <= grid.Rows; j++)
                {
                    yield return from + along * (i * grid.BlockSize) + across * (j * grid.BlockSize);
                }
            }
        }

        // The ends and seven points between them, on the curve.
        static IEnumerable<float2> Curve(float3 a, float3 b, float3 c, float3 d)
        {
            for (int k = 0; k <= 8; k++)
            {
                float t = k / 8f, u = 1f - t;
                float3 p = u * u * u * a + 3f * u * u * t * b + 3f * u * t * t * c + t * t * t * d;
                yield return p.xz;
            }
        }
    }
}
