using System;
using System.Collections.Generic;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Underground;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Transport;
using OpenSkylines.Simulation.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Vector2 = System.Numerics.Vector2;

namespace OpenSkylines.Simulation.Underground
{
    /// <summary>A placed underground shopping mall (<see cref="UndergroundMalls"/>). Part of the save format.</summary>
    public struct UndergroundMall : IComponentData
    {
        /// <summary>Type id from <see cref="UndergroundMalls.Types"/>.</summary>
        public FixedString64Bytes Type;

        /// <summary>Centre of the footprint, on the ground above it.</summary>
        public float3 Position;

        /// <summary>Rotation about the vertical, radians; the main entrance faces the rotated +Z.</summary>
        public float Yaw;

        /// <summary>Shopping levels as built.</summary>
        public byte Levels;

        /// <summary>What it cost to build, cents (0 when the editor placed it).</summary>
        public long CostCents;

        /// <summary>How it was kept dry below the water table, as its builder chose (issue #572).</summary>
        public GroundMitigation Mitigation;

        public readonly float2 Forward => new float2(math.sin(Yaw), math.cos(Yaw));

        /// <summary>The footprint on the map.</summary>
        public readonly Rect2 Footprint(MallType type) => new Rect2(Position.xz, Forward, new float2(type.Width, type.Depth) * 0.5f);
    }

    /// <summary>One shop unit of a mall: premises a firm can rent (<see cref="IFirmSites"/>). Part of the save format.</summary>
    [InternalBufferCapacity(0)]
    public struct MallUnit : IBufferElementData
    {
        /// <summary>Firm site id, from the same counter as buildings' premises (never reused).</summary>
        public int SiteId;

        /// <summary>The firm renting it, or -1.</summary>
        public int FirmId;
    }

    /// <summary>
    /// Every change to underground malls, and their shop units as firm
    /// premises. Called by the commands, so edits replay the same. A mall goes
    /// under a street or square: its stairs must reach a street, nothing it
    /// cannot move may be in its way below ground (basements, car parks,
    /// tunnels, other malls), and the utility lines it cuts are moved at its
    /// expense. A rail station near it is linked by a passage, which brings
    /// footfall: dearer units that draw shops from further away.
    /// </summary>
    public static class UndergroundMallEditor
    {
        /// <summary>Every mall, in entity index order.</summary>
        public static List<(Entity entity, UndergroundMall mall)> Malls(EntityManager em)
        {
            var result = new List<(Entity, UndergroundMall)>();
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<UndergroundMall>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<UndergroundMall> malls = query.ToComponentDataArray<UndergroundMall>(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                result.Add((entities[i], malls[i]));
            }

            result.Sort((a, b) => a.Item1.Index.CompareTo(b.Item1.Index));
            return result;
        }

        static Vector2 V(float2 v) => new Vector2(v.x, v.y);

        /// <summary>The envelope of a mall (index -1 for one being placed).</summary>
        public static UndergroundVolume Volume(int index, MallType type, in UndergroundMall m) =>
            UndergroundMalls.Volume(index, type, m.Position.x, m.Position.z, V(m.Forward), m.Position.y, m.Levels);

        /// <summary>Adds every mall's envelope, by entity index (an <see cref="UndergroundIndex"/> source).</summary>
        public static void AddVolumes(EntityManager em, List<UndergroundVolume> into)
        {
            foreach ((Entity e, UndergroundMall m) in Malls(em))
            {
                MallType type = UndergroundMalls.Type(m.Type.ToString());
                if (type != null)
                {
                    into.Add(Volume(e.Index, type, m));
                }
            }
        }

        // ------------------------------------------------------------ checks

        static float GroundAt(float3 p) => MapSession.HasMap ? MapSession.GroundHeight(p.x, p.z) : p.y;

        /// <summary>The ground's price factor, basis points, for the soil and rock from the roof to the raft (<see cref="Excavation.GroundFactorBp"/>).</summary>
        public static int GroundFactorBp(MallType type, float3 position, int levels)
        {
            if (type == null || MapGeology.Current == null)
            {
                return 10_000;
            }

            GroundColumn column = MapGeology.Current.ColumnAt(position.x, position.z);
            return Excavation.GroundFactorBp(column, UndergroundMalls.RoofCover, UndergroundMalls.DepthBelowGround(type, levels));
        }

        /// <summary>What the mall itself costs to build here, cents (moving lines in its way comes on top, see <see cref="Check"/>).</summary>
        public static long CostCents(MallType type, float3 position, int levels) => CostCents(type, position, levels, GroundMitigation.Auto);

        /// <summary>
        /// Like <see cref="CostCents(MallType, float3, int)"/>, kept dry by
        /// <paramref name="mitigation"/>: its premium when the raft goes below
        /// the water table (<see cref="GroundMitigations.PremiumBp"/>, issue #572).
        /// </summary>
        public static long CostCents(MallType type, float3 position, int levels, GroundMitigation mitigation)
        {
            long build = UndergroundMalls.BuildCostCents(type, levels, GroundFactorBp(type, position, levels));
            WetDig(type, position, levels, out long wetMm, out int conductivity);
            return GroundMitigations.WithPremium(build, mitigation, wetMm, conductivity);
        }

        /// <summary>How far the mall's raft goes below the water table here (millimetres, 0 when above it), and how permeable the ground is there (mm a day).</summary>
        public static void WetDig(MallType type, float3 position, int levels, out long wetDepthMm, out int conductivityMmPerDay)
        {
            wetDepthMm = 0;
            conductivityMmPerDay = 0;
            GroundwaterField field = Utilities.GroundwaterSession.Field;
            if (type == null || field == null)
            {
                return;
            }

            float ground = GroundAt(position);
            float bottom = ground - UndergroundMalls.DepthBelowGround(type, levels);
            long table = field.TableMm(field.CellOf(position.x, position.z));
            wetDepthMm = math.max(0L, table - (long)math.round(bottom * 1000f));
            if (wetDepthMm > 0)
            {
                conductivityMmPerDay = Utilities.GroundwaterWorksSession.Geology.ConductivityMmPerDay(position.x, position.z, table / 1000f, bottom);
            }
        }

        /// <summary>The rail station a mall at this footprint is linked to: the nearest within <see cref="UndergroundMalls.StationReach"/>, or Entity.Null.</summary>
        public static Entity LinkedStation(EntityManager em, in Rect2 footprint)
        {
            Entity best = Entity.Null;
            float bestDistance = UndergroundMalls.StationReach;
            foreach ((Entity e, TransportFacility f) in TransportEditor.Facilities(em))
            {
                TransportFacilityType type = TransportCatalog.Type(f.Type.ToString());
                if (type == null || type.Kind != TransportFacilityKind.RailStation)
                {
                    continue;
                }

                float d = TransportEditor.DistanceToRect(footprint, f.Position.xz);
                if (d < bestDistance || (d == bestDistance && best != Entity.Null && e.Index < best.Index))
                {
                    bestDistance = d;
                    best = e;
                }
            }

            return best;
        }

        /// <summary>
        /// Why a mall's stair pavilions (<see cref="UndergroundMalls.Entrances"/>,
        /// <see cref="UndergroundMalls.EntranceHeight"/> tall; the front pair
        /// along the mall, the side pair across it, as the tool draws them) may
        /// not stand under the height limits (issue #573), with the wording the
        /// service tool gives a building, or null. The mall itself is below ground.
        /// </summary>
        public static string PavilionHeightRefusal(MallType type, in UndergroundMall mall)
        {
            if (type == null || !MapSession.HasMap || MapSession.Current.HeightLimits.IsEmpty) return null;
            float2 forward = mall.Forward, right = new float2(forward.y, -forward.x);
            List<Vector2> entrances = UndergroundMalls.Entrances(type, mall.Position.x, mall.Position.z, V(forward));
            for (int i = 0; i < entrances.Count; i++)
            {
                var footprint = new Rect2(new float2(entrances[i].X, entrances[i].Y), i < 2 ? forward : right,
                    new float2(UndergroundMalls.EntranceWidth, UndergroundMalls.EntranceDepth) * 0.5f);
                if (OpenSkylines.Simulation.Roads.OverheadStructures.FootprintHeightLimitRefusal(footprint, UndergroundMalls.EntranceHeight) is string refusal)
                {
                    return refusal;
                }
            }

            return null;
        }

        /// <summary>
        /// Why a mall cannot go here, or null if it can; <paramref name="relocateCents"/>
        /// is the price of moving the utility lines in its way. <paramref name="position"/>.y
        /// should be the ground at its centre.
        /// </summary>
        public static string Check(EntityManager em, MallType type, float3 position, float yaw, int levels, out long relocateCents)
        {
            relocateCents = 0;
            if (type == null)
            {
                return Translations.Mark("Unknown mall type.");
            }

            var mall = new UndergroundMall { Position = position, Yaw = yaw, Levels = (byte)type.ClampLevels(levels) };
            Rect2 footprint = mall.Footprint(type);
            if (MapSession.HasMap)
            {
                Span<float2> corners = stackalloc float2[4];
                footprint.Corners(corners);
                foreach (float2 c in corners)
                {
                    if (!MapSession.Current.Definition.Contains(c))
                    {
                        return Translations.Mark("Outside the map.");
                    }

                    if (MapSession.Current.IsWater(c))
                    {
                        return Translations.Mark("Cannot go under the water.");
                    }
                }
            }

            if (!StreetWithinReach(em, footprint))
            {
                return Translations.Mark("Its stairs must reach a street.");
            }

            if (PavilionHeightRefusal(type, mall) is string tooTall)
            {
                return tooTall;
            }

            var candidate = new List<UndergroundVolume> { Volume(-1, type, mall) };
            ClashVerdict verdict = UndergroundIndex.Judge(em, candidate, UndergroundKind.Station);
            if (verdict.Blocked)
            {
                return UndergroundIndex.BlockedText(verdict.BlockedBy.Kind);
            }

            relocateCents = verdict.RelocateCents;
            return null;
        }

        /// <summary>Whether a street (road network, not tram or railway track) passes within <paramref name="streetReach"/> (by default <see cref="UndergroundMalls.StreetReach"/>) of the footprint's edge.</summary>
        public static bool StreetWithinReach(EntityManager em, in Rect2 footprint, float streetReach = UndergroundMalls.StreetReach)
        {
            float reach = math.length(footprint.HalfSize) + streetReach;
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadSegment> segments = query.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            for (int i = 0; i < segments.Length; i++)
            {
                float4 b = segments[i].Curve.BoundsXZ();
                if (footprint.Centre.x < b.x - reach || footprint.Centre.x > b.z + reach || footprint.Centre.y < b.y - reach || footprint.Centre.y > b.w + reach)
                {
                    continue;
                }

                if (SegmentCrossSection.Read(em, entities[i]).Network != TrackNetwork.Road)
                {
                    continue;
                }

                int samples = math.max(2, (int)math.ceil(segments[i].Length / 2f));
                for (int s = 0; s <= samples; s++)
                {
                    if (TransportEditor.DistanceToRect(footprint, segments[i].Curve.Position(s / (float)samples).xz) <= streetReach)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        // ------------------------------------------------------------ edits

        /// <summary>
        /// Places a mall, with its shop units as empty firm premises; returns it,
        /// or Entity.Null with the reason. <paramref name="costCents"/> is the
        /// mall's price plus moving the lines in its way (0 in the editor).
        /// <paramref name="levels"/> 0 means the type's default.
        /// </summary>
        public static Entity Place(EntityManager em, MallType type, float3 position, float yaw, int levels, bool editor, out string reason, out long costCents,
            GroundMitigation mitigation = GroundMitigation.Auto)
        {
            costCents = 0;
            if (type != null)
            {
                position.y = GroundAt(position);
            }

            reason = Check(em, type, position, yaw, levels, out long relocate);
            if (reason != null)
            {
                return Entity.Null;
            }

            int n = type.ClampLevels(levels);
            costCents = editor ? 0 : CostCents(type, position, n, mitigation) + relocate;
            Entity e = em.CreateEntity(typeof(UndergroundMall));
            PersistentIds.Assign(em, e);
            em.SetComponentData(e, new UndergroundMall
            {
                Type = new FixedString64Bytes(type.Id),
                Position = position,
                Yaw = yaw,
                Levels = (byte)n,
                CostCents = costCents,
                Mitigation = GroundMitigations.IsKnown(mitigation) ? mitigation : GroundMitigation.Auto,
            });
            // Site ids first: taking one may create the registry, a structural change.
            var ids = new int[type.Units(n)];
            for (int i = 0; i < ids.Length; i++)
            {
                ids[i] = BuildingPlacement.Bump(em, true);
            }

            DynamicBuffer<MallUnit> units = em.AddBuffer<MallUnit>(e);
            foreach (int id in ids)
            {
                units.Add(new MallUnit { SiteId = id, FirmId = -1 });
            }

            return e;
        }

        /// <summary>The mall whose footprint is nearest a point, within <paramref name="radius"/> of it, or Entity.Null.</summary>
        public static Entity Find(EntityManager em, float3 p, float radius)
        {
            Entity best = Entity.Null;
            float bestDistance = radius;
            foreach ((Entity e, UndergroundMall m) in Malls(em))
            {
                MallType type = UndergroundMalls.Type(m.Type.ToString());
                if (type == null)
                {
                    continue;
                }

                float d = TransportEditor.DistanceToRect(m.Footprint(type), p.xz);
                if (d <= bestDistance && (best == Entity.Null || d < bestDistance))
                {
                    bestDistance = d;
                    best = e;
                }
            }

            return best;
        }

        /// <summary>
        /// Fills in the mall at a point. Its firms lose their premises (the
        /// economy finds them gone, as when a building is demolished). Returns
        /// the type id removed, or null.
        /// </summary>
        public static string Remove(EntityManager em, float3 p, float radius)
        {
            Entity e = Find(em, p, radius);
            if (e == Entity.Null)
            {
                return null;
            }

            string type = em.GetComponentData<UndergroundMall>(e).Type.ToString();
            em.DestroyEntity(e);
            BuildingPlacement.Bump(em);
            return type;
        }

        // ------------------------------------------------------------ premises

        /// <summary>
        /// Whether a mall stands flooded (issue #572): groundwater rose in it
        /// with its pumps stopped. A flooded mall is closed: it lets no units
        /// and its tenants pay no rent until it is pumped dry.
        /// </summary>
        public static bool IsFlooded(MallType type, in UndergroundMall m)
        {
            UndergroundVolume v = Volume(-1, type, m);
            ulong key = GroundwaterWorks.KeyOf(v.Kind, (v.A.X + v.B.X) * 0.5f, (v.A.Z + v.B.Z) * 0.5f, v.Bottom);
            return Utilities.GroundwaterWorksSession.Works.StateOf(key) == WorksWaterState.Flooded;
        }

        /// <summary>
        /// The station passages as ways in for passengers (issue #572): a mall
        /// linked to a rail station lets people into the station through each
        /// of its stair pavilions, after the walk down, along the passage (from
        /// the pavilion to the station's nearest point) and up
        /// (<see cref="UndergroundMalls.PassageSeconds"/>). Added to
        /// <paramref name="access"/> by the station's stop key; a station that
        /// had no ways in of its own keeps its own place as one (0 seconds).
        /// A flooded mall's passage is shut. Malls in entity order.
        /// </summary>
        public static void AddPassageAccess(EntityManager em, IReadOnlyDictionary<Entity, long> keys,
            SortedDictionary<long, List<Core.Transit.TransitGraph.StopEntrance>> access)
        {
            foreach ((Entity _, UndergroundMall m) in Malls(em))
            {
                MallType type = UndergroundMalls.Type(m.Type.ToString());
                if (type == null || IsFlooded(type, m)) continue;
                Entity station = LinkedStation(em, m.Footprint(type));
                if (station == Entity.Null || !keys.TryGetValue(station, out long key)) continue;
                TransportFacility f = em.GetComponentData<TransportFacility>(station);
                TransportFacilityType stationType = TransportCatalog.Type(f.Type.ToString());
                if (stationType == null) continue;

                if (!access.TryGetValue(key, out List<Core.Transit.TransitGraph.StopEntrance> ways))
                {
                    ways = new List<Core.Transit.TransitGraph.StopEntrance> { new Core.Transit.TransitGraph.StopEntrance(f.Position.x, f.Position.z, 0f) };
                    access[key] = ways;
                }

                Rect2 stationFootprint = f.Footprint(stationType);
                foreach (Vector2 p in UndergroundMalls.Entrances(type, m.Position.x, m.Position.z, V(m.Forward)))
                {
                    float length = TransportEditor.DistanceToRect(stationFootprint, new float2(p.X, p.Y));
                    ways.Add(new Core.Transit.TransitGraph.StopEntrance(p.X, p.Y, UndergroundMalls.PassageSeconds(length)));
                }
            }
        }

        /// <summary>Whether a mall is linked to a rail station now.</summary>
        public static bool IsLinked(EntityManager em, MallType type, in UndergroundMall m) => LinkedStation(em, m.Footprint(type)) != Entity.Null;

        static FirmSite View(MallType type, in UndergroundMall m, in MallUnit unit, bool linked)
        {
            long rent = UndergroundMalls.UnitRentCents(type, linked);
            long value = UndergroundMalls.UnitValueCents(type, linked);
            // Sewage backing up and floods nearby bring rents and values down, as for buildings.
            int worth = Utilities.SanitationSession.LandValuePermille(m.Position);
            if (IsFlooded(type, m))
            {
                rent = 0; // closed while it stands flooded (issue #572)
            }

            return new FirmSite
            {
                Id = unit.SiteId,
                Position = new MapPoint((int)math.round(m.Position.x), (int)math.round(m.Position.z)),
                FloorAreaM2 = type.UnitAreaM2,
                LandUse = "commercial",
                MaxPollutionClass = 0,
                MonthlyRentCents = rent * worth / 1000,
                AssessedValueCents = value * worth / 1000,
            };
        }

        /// <summary>
        /// The nearest free shop unit that suits a firm (commercial land use,
        /// no pollution, floor enough), with its weighed distance
        /// (<see cref="UndergroundMalls.WeighedDistance"/>); ties go to the
        /// lower site id. False when none.
        /// </summary>
        public static bool TryFindUnit(EntityManager em, string landUse, int pollutionClass, int minFloorAreaM2, MapPoint near, out FirmSite site, out long distance)
        {
            site = default;
            distance = long.MaxValue;
            if (pollutionClass > 0 || !FirmSites.GroupFits(landUse, "commercial"))
            {
                return false;
            }

            bool found = false;
            foreach ((Entity e, UndergroundMall m) in Malls(em))
            {
                MallType type = UndergroundMalls.Type(m.Type.ToString());
                if (type == null || type.UnitAreaM2 < minFloorAreaM2 || !em.HasBuffer<MallUnit>(e) || IsFlooded(type, m))
                {
                    continue;
                }

                DynamicBuffer<MallUnit> units = em.GetBuffer<MallUnit>(e, true);
                int free = -1;
                for (int i = 0; i < units.Length; i++)
                {
                    if (units[i].FirmId < 0 && (free < 0 || units[i].SiteId < units[free].SiteId))
                    {
                        free = i;
                    }
                }

                if (free < 0)
                {
                    continue;
                }

                bool linked = IsLinked(em, type, m);
                var position = new MapPoint((int)math.round(m.Position.x), (int)math.round(m.Position.z));
                long d = UndergroundMalls.WeighedDistance(position.DistanceTo(near), linked);
                if (!found || d < distance || (d == distance && units[free].SiteId < site.Id))
                {
                    found = true;
                    distance = d;
                    site = View(type, m, units[free], linked);
                }
            }

            return found;
        }

        static bool FindUnit(EntityManager em, int siteId, out Entity mall, out int index)
        {
            foreach ((Entity e, UndergroundMall _) in Malls(em))
            {
                if (!em.HasBuffer<MallUnit>(e)) continue;
                DynamicBuffer<MallUnit> units = em.GetBuffer<MallUnit>(e, true);
                for (int i = 0; i < units.Length; i++)
                {
                    if (units[i].SiteId == siteId)
                    {
                        mall = e;
                        index = i;
                        return true;
                    }
                }
            }

            mall = Entity.Null;
            index = -1;
            return false;
        }

        /// <summary>Current figures of a shop unit, by site id; false when no mall has it.</summary>
        public static bool TryGetUnit(EntityManager em, int siteId, out FirmSite site)
        {
            site = default;
            if (!FindUnit(em, siteId, out Entity e, out int index)) return false;
            UndergroundMall m = em.GetComponentData<UndergroundMall>(e);
            MallType type = UndergroundMalls.Type(m.Type.ToString());
            if (type == null) return false;
            site = View(type, m, em.GetBuffer<MallUnit>(e, true)[index], IsLinked(em, type, m));
            return true;
        }

        /// <summary>Sets the firm renting a shop unit (-1: vacant); false when no mall has that site.</summary>
        public static bool SetUnitFirm(EntityManager em, int siteId, int firmId)
        {
            if (!FindUnit(em, siteId, out Entity e, out int index)) return false;
            DynamicBuffer<MallUnit> units = em.GetBuffer<MallUnit>(e);
            MallUnit unit = units[index];
            unit.FirmId = firmId;
            units[index] = unit;
            return true;
        }

        /// <summary>Shop units of a mall, and how many a firm rents.</summary>
        public static (int units, int let) Occupancy(EntityManager em, Entity mall)
        {
            if (!em.HasBuffer<MallUnit>(mall)) return (0, 0);
            int let = 0;
            DynamicBuffer<MallUnit> units = em.GetBuffer<MallUnit>(mall, true);
            foreach (MallUnit u in units)
            {
                if (u.FirmId >= 0) let++;
            }

            return (units.Length, let);
        }
    }
}
