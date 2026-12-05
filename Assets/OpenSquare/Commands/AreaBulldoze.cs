using System.Collections.Generic;
using OpenSquare.Core;
using OpenSquare.Core.Assets;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Terrain.Layers;
using OpenSquare.Core.Utilities;
using OpenSquare.Simulation.Assets;
using OpenSquare.Simulation.Economy;
using OpenSquare.Simulation.Roads;
using OpenSquare.Simulation.Services;
using OpenSquare.Simulation.Underground;
using OpenSquare.Simulation.Utilities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Commands
{
    /// <summary>
    /// What an area bulldoze (issue #689; docs/ROADS.md, "Clearing an area")
    /// would take from a rectangle: for each thing wholly inside it, the
    /// ordinary command that removes that one thing. Nothing here changes the
    /// world: the tool queues the commands once the player confirms, so each
    /// is priced, refunded, refused or put to a vote, and checked against the
    /// player's offices, as when done by hand.
    ///
    /// A road, a line, a gallery or a mall counts when all of it is inside; a
    /// building, a service building, a prop or a tree when its centre is.
    /// Overhead lines, utility facilities and oil pipelines are taken too
    /// (issue #828, the utilities filter); transport stops and stations,
    /// walls, canals and natural woodland are not yet. A landmark's own deck
    /// and lines are left alone.
    /// </summary>
    public static class AreaBulldoze
    {
        /// <summary>The point commands reach no further than this from the thing they name, metres.</summary>
        const float PickRadius = 0.1f;

        /// <summary>Where along a line to point at it: the middle first, then further along if something else is there.</summary>
        static readonly float[] s_PickAt = { 0.5f, 0.35f, 0.65f, 0.2f, 0.8f };

        public readonly struct Item
        {
            public readonly DemolitionFilter Kind;
            public readonly ISimCommand Command;

            /// <summary>What to light up: the road's or line's centre line, or a point (all four control points the same).</summary>
            public readonly Bezier3 Shape;

            /// <summary>Half the width to light up, metres.</summary>
            public readonly float HalfWidth;

            public Item(DemolitionFilter kind, ISimCommand command, Bezier3 shape, float halfWidth)
            {
                Kind = kind;
                Command = command;
                Shape = shape;
                HalfWidth = halfWidth;
            }

            public bool IsPoint => math.all(Shape.A == Shape.D) && math.all(Shape.B == Shape.C);
        }

        public sealed class Found
        {
            /// <summary>Everything removable in the rectangle, in the order to remove it (lines before the galleries they run in).</summary>
            public readonly List<Item> Items = new List<Item>();

            /// <summary>Things in the rectangle that no command can name apart from something else lying on them.</summary>
            public int Hidden;

            public int Count(DemolitionFilter kind)
            {
                int n = 0;
                foreach (Item item in Items)
                {
                    if (item.Kind == kind) n++;
                }

                return n;
            }

            /// <summary>
            /// What one confirmation removes: the items of the filter, at most
            /// <see cref="AreaSelection.MaxItems"/>; <paramref name="leftOut"/> are over that.
            /// </summary>
            public List<Item> Select(DemolitionFilter filter, out int leftOut)
            {
                var chosen = new List<Item>();
                foreach (Item item in Items)
                {
                    if ((filter & item.Kind) != 0) chosen.Add(item);
                }

                leftOut = AreaSelection.Bound(chosen);
                return chosen;
            }
        }

        public static Found Find(EntityManager em, in AreaSelection area)
        {
            var found = new Found();
            AddUtilityLines(em, area, found);
            AddUtilityFacilities(em, area, found);
            AddOilPipelines(area, found);
            AddRoads(em, area, found);
            AddBuildings(em, area, found);
            AddPlacedAssets(em, area, found);
            AddGalleries(em, area, found); // after the lines: a gallery goes once empty
            AddMalls(em, area, found);
            return found;
        }

        /// <summary>The player acts as the state (<c>state.grid</c>); each command checks it again for its issuer (issue #818).</summary>
        static bool ActsAsState => Core.Politics.GovernanceSession.LocalMay(Core.Politics.Permissions.StateGrid);

        /// <summary>
        /// Why an item's command would be refused for another level's line it
        /// would destroy (issue #818), or null: the tool leaves such items out
        /// before anything is confirmed.
        /// </summary>
        public static string StateRefusal(EntityManager em, ISimCommand command)
        {
            switch (command)
            {
                case RemoveUtilityCommand utility:
                    return UtilityEditor.CheckRemove(em, utility.Point, utility.Radius, utility.Editor, utility.AsState);
                case BulldozeRoadCommand road:
                    Entity segment = RoadNetworkEditor.FindSegment(em, road.Point, road.Radius, out _);
                    return road.Editor || road.AsState || segment == Entity.Null
                        ? null
                        : UtilityEditor.RoadRemovalRefusal(SegmentCrossSection.Read(em, segment));
                case RemovePlacedAssetsCommand props:
                    return props.Editor || props.AsState
                        ? null
                        : UtilityEditor.DeckRemovalRefusal(em, RemovePlacedAssetsCommand.IdsNear(em, props.Centre, props.Radius));
                default:
                    return null;
            }
        }

        static bool Inside(in AreaSelection area, float3 p) => area.Contains(p.x, p.z);

        static Bezier3 Point(float3 p) => new Bezier3(p, p, p, p);

        static void AddRoads(EntityManager em, in AreaSelection area, Found found)
        {
            TerrainMap map = MapSession.HasMap ? MapSession.Current : null;
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadSegment> segments = query.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                Bezier3 curve = segments[i].Curve;
                bool inside = true;
                for (int k = 0; k <= 4 && inside; k++) inside = Inside(area, curve.Position(k / 4f));
                if (!inside || RoadNetworkEditor.IsLandmarkDeck(em, entities[i])) continue;

                float3 middle = curve.Position(0.5f);
                float ground = map != null ? map.HeightAt(middle.xz) : 0f;
                bool tunnel = segments[i].InTunnelAt(0.5f, ground, SegmentCrossSection.Read(em, entities[i]).Class);
                DemolitionFilter kind = tunnel ? DemolitionFilter.Underground : DemolitionFilter.Roads;

                bool named = false;
                foreach (float t in s_PickAt)
                {
                    float3 p = curve.Position(t);
                    if (RoadNetworkEditor.FindSegment(em, p, PickRadius, out _) != entities[i]) continue;
                    found.Items.Add(new Item(kind, new BulldozeRoadCommand(p, PickRadius) { AsState = ActsAsState }, curve,
                        SegmentCrossSection.HalfWidth(em, entities[i])));
                    named = true;
                    break;
                }

                // A tunnel right under a road (or the other way round): the one a point finds goes first, the other next time.
                if (!named) found.Hidden++;
            }
        }

        static void AddBuildings(EntityManager em, in AreaSelection area, Found found)
        {
            using (EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Core.Zoning.Building>()))
            {
                using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
                using NativeArray<Core.Zoning.Building> buildings = query.ToComponentDataArray<Core.Zoning.Building>(Allocator.Temp);
                for (int i = 0; i < entities.Length; i++)
                {
                    float2 centre = buildings[i].Footprint.Centre;
                    if (!area.Contains(centre.x, centre.y) || em.HasComponent<Core.Zoning.UnderDemolition>(entities[i])) continue;
                    found.Items.Add(new Item(DemolitionFilter.Buildings, new DemolishBuildingCommand(centre),
                        Point(new float3(centre.x, 0f, centre.y)), 6f));
                }
            }

            var services = new List<ServiceBuilding>();
            using (EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<ServiceBuilding>()))
            {
                using NativeArray<ServiceBuilding> all = query.ToComponentDataArray<ServiceBuilding>(Allocator.Temp);
                for (int i = 0; i < all.Length; i++)
                {
                    if (area.Contains(all[i].Position.x, all[i].Position.y)) services.Add(all[i]);
                }
            }

            services.Sort((a, b) => a.Id.CompareTo(b.Id));
            foreach (ServiceBuilding b in services)
            {
                found.Items.Add(new Item(DemolitionFilter.Buildings, new RemoveServiceBuildingCommand(b.Id),
                    Point(new float3(b.Position.x, 0f, b.Position.y)), 8f));
            }
        }

        static void AddPlacedAssets(EntityManager em, in AreaSelection area, Found found)
        {
            var inside = new List<(PlacedAsset asset, DemolitionFilter kind)>();
            foreach (PlacedAsset a in PlacedAssets.All(em))
            {
                if (!area.Contains(a.Position.x, a.Position.y)) continue;
                CatalogAsset known = AssetCatalog.Current.Find(a.AssetKey);
                inside.Add((a, GreenCover.IsTree(known?.Definition) ? DemolitionFilter.Trees : DemolitionFilter.Props));
            }

            // The command removes all that stands at a point, so where a tree and a prop share one, neither can go alone.
            var byX = new List<(PlacedAsset asset, DemolitionFilter kind)>(inside);
            byX.Sort((a, b) => a.asset.Position.x.CompareTo(b.asset.Position.x));
            var mixed = new HashSet<int>();
            for (int i = 0; i < byX.Count; i++)
            {
                for (int j = i + 1; j < byX.Count && byX[j].asset.Position.x - byX[i].asset.Position.x <= PickRadius; j++)
                {
                    if (byX[i].kind != byX[j].kind && math.distancesq(byX[i].asset.Position, byX[j].asset.Position) <= PickRadius * PickRadius)
                    {
                        mixed.Add(byX[i].asset.Id);
                        mixed.Add(byX[j].asset.Id);
                    }
                }
            }

            foreach ((PlacedAsset a, DemolitionFilter kind) in inside)
            {
                if (mixed.Contains(a.Id))
                {
                    found.Hidden++;
                    continue;
                }

                found.Items.Add(new Item(kind, new RemovePlacedAssetsCommand(a.Position, PickRadius) { AsState = ActsAsState },
                    Point(new float3(a.Position.x, 0f, a.Position.y)), 1.5f));
            }
        }

        static void AddUtilityLines(EntityManager em, in AreaSelection area, Found found)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityLine>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<UtilityLine> lines = query.ToComponentDataArray<UtilityLine>(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                LineType type = UtilityCatalog.Line(lines[i].Type.ToString());
                if (type == null || em.HasComponent<LandmarkUtilityRun>(entities[i])) continue;
                DemolitionFilter kind = type.Overhead ? DemolitionFilter.Utilities : DemolitionFilter.Underground;
                float3 a = em.GetComponentData<UtilityPoint>(lines[i].A).Position;
                float3 b = em.GetComponentData<UtilityPoint>(lines[i].B).Position;
                if (!Inside(area, a) || !Inside(area, b)) continue;

                bool named = false;
                foreach (float t in s_PickAt)
                {
                    float3 p = math.lerp(a, b, t);
                    // The command takes a facility at the point before any line.
                    if (UtilityEditor.FindFacility(em, p, PickRadius) != Entity.Null || UtilityEditor.FindLine(em, p, PickRadius) != entities[i]) continue;
                    found.Items.Add(new Item(kind, new RemoveUtilityCommand(p, PickRadius) { AsState = ActsAsState },
                        Bezier3.Line(a, b), 1f));
                    named = true;
                    break;
                }

                if (!named) found.Hidden++;
            }
        }

        // Utility facilities (issue #828): taken by their point, so one that another stands on, or lies within reach of, waits.
        static void AddUtilityFacilities(EntityManager em, in AreaSelection area, Found found)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityFacility>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<UtilityFacility> facilities = query.ToComponentDataArray<UtilityFacility>(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                float3 p = facilities[i].Position;
                if (!Inside(area, p)) continue;
                if (UtilityEditor.FindFacility(em, p, PickRadius) != entities[i])
                {
                    found.Hidden++;
                    continue;
                }

                found.Items.Add(new Item(DemolitionFilter.Utilities, new RemoveUtilityCommand(p, PickRadius) { AsState = ActsAsState }, Point(p), 4f));
            }
        }

        // Oil pipeline segments wholly inside (issue #828); the command takes one by its id.
        static void AddOilPipelines(in AreaSelection area, Found found)
        {
            OilPipelines pipelines = OilPipelineSession.Current;
            if (pipelines == null) return;
            foreach (PipelineSegment s in pipelines.Segments)
            {
                if (!area.Contains(s.A.X, s.A.Z) || !area.Contains(s.B.X, s.B.Z)) continue;
                var a = new float3(s.A.X, 0f, s.A.Z);
                var b = new float3(s.B.X, 0f, s.B.Z);
                found.Items.Add(new Item(DemolitionFilter.Utilities, new RemoveOilPipelineCommand(s.Id), Bezier3.Line(a, b), 1.5f));
            }
        }

        static void AddGalleries(EntityManager em, in AreaSelection area, Found found)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityGallery>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<UtilityGallery> galleries = query.ToComponentDataArray<UtilityGallery>(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                float3 a = galleries[i].A, b = galleries[i].B;
                if (!Inside(area, a) || !Inside(area, b)) continue;

                bool named = false;
                foreach (float t in s_PickAt)
                {
                    float3 p = math.lerp(a, b, t);
                    if (UtilityGalleryEditor.Find(em, p, PickRadius) != entities[i]) continue;
                    found.Items.Add(new Item(DemolitionFilter.Underground, new RemoveUtilityGalleryCommand(p, PickRadius), Bezier3.Line(a, b), 2f));
                    named = true;
                    break;
                }

                if (!named) found.Hidden++;
            }
        }

        static void AddMalls(EntityManager em, in AreaSelection area, Found found)
        {
            var corners = new float2[4];
            foreach ((Entity _, UndergroundMall mall) in UndergroundMallEditor.Malls(em))
            {
                Core.Underground.MallType type = Core.Underground.UndergroundMalls.Type(mall.Type.ToString());
                if (type == null) continue;
                mall.Footprint(type).Corners(corners);
                bool inside = true;
                foreach (float2 c in corners) inside &= area.Contains(c.x, c.y);
                if (!inside) continue;
                found.Items.Add(new Item(DemolitionFilter.Underground, new RemoveUndergroundMallCommand(mall.Position, PickRadius),
                    Point(mall.Position), math.min(type.Width, type.Depth) * 0.5f));
            }
        }
    }
}
