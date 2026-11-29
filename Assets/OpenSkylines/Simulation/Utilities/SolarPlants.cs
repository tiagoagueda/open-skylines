using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// A solar power plant drawn as a site (issue #42), on its service
    /// building's <see cref="UtilityFacility"/>: the panel layout the game
    /// worked out (<see cref="SolarFarm.Layout"/>) and what it cost. The
    /// outline is in <see cref="SolarSiteCorner"/>, the rows of panels in
    /// <see cref="SolarPanelRow"/>. Saved by <see cref="SolarPlantSaveSection"/>.
    /// </summary>
    public struct SolarSite : IComponentData
    {
        public int Panels;
        public long PeakWatts;
        public float TiltDegrees;
        public float AzimuthDegrees;
        public float PitchMetres;
        public float CollectorMetres;

        /// <summary>What the plant as it stands cost, cents: its upkeep is a share of it.</summary>
        public long BuiltCents;
    }

    /// <summary>A corner of a solar plant's drawn site, metres east and north.</summary>
    [InternalBufferCapacity(0)]
    public struct SolarSiteCorner : IBufferElementData
    {
        public float2 Xz;
    }

    /// <summary>A run of panel tables along a row (see <see cref="SolarRow"/>).</summary>
    [InternalBufferCapacity(0)]
    public struct SolarPanelRow : IBufferElementData
    {
        public float X0, X1, Z;
        public int Panels;
    }

    /// <summary>A drawn site worked out and checked, ready to build (<see cref="SolarPlants.Plan"/>).</summary>
    public sealed class SolarPlan
    {
        /// <summary>Why it cannot be built, or null.</summary>
        public string Reason;
        public SolarLayout Layout;
        public float2[] Outline;
        public float3 Service;
        public float ServiceYaw;

        /// <summary>What building it costs now: the whole plant, or the panels a redrawn site adds.</summary>
        public long CostCents;
    }

    /// <summary>
    /// Building and redrawing solar plants from a drawn outline (issue #42),
    /// and what they give in the sun and cloud of the moment. Called by the
    /// commands; the utility tool's preview asks the same checks.
    /// </summary>
    public static class SolarPlants
    {
        const float GridCell = 2f;

        public static FacilityType Type => UtilityCatalog.Facility(SolarFarm.FacilityTypeId);

        /// <summary>
        /// Works out the panels for a drawn outline and checks it: a new plant
        /// when <paramref name="plant"/> is Entity.Null, else the redrawn site
        /// of that plant (its service building stays where it is).
        /// </summary>
        public static SolarPlan Plan(EntityManager em, float2[] outline, Entity plant, bool editor)
        {
            var plan = new SolarPlan { Outline = outline };
            FacilityType type = Type;
            int n = outline?.Length ?? 0;
            var xs = new double[n];
            var zs = new double[n];
            for (int i = 0; i < n; i++)
            {
                xs[i] = outline[i].x;
                zs[i] = outline[i].y;
            }

            if ((plan.Reason = SolarFarm.CheckOutline(xs, zs)) != null)
            {
                return plan;
            }

            if (OverlapsOtherSite(em, xs, zs, plant))
            {
                plan.Reason = Translations.Mark("Overlaps another solar plant.");
                return plan;
            }

            if (plant != Entity.Null)
            {
                UtilityFacility f = em.GetComponentData<UtilityFacility>(plant);
                plan.Service = f.Position;
                plan.ServiceYaw = f.Yaw;
                if (!SolarFarm.Contains(xs, zs, f.Position.x, f.Position.z) &&
                    SolarFarm.DistanceToOutline(xs, zs, f.Position.x, f.Position.z, out _, out _) > type.Size)
                {
                    plan.Reason = Translations.Mark("The site must keep its service building.");
                    return plan;
                }
            }
            else
            {
                if (!ServiceSpot(em, xs, zs, type, out plan.Service, out plan.ServiceYaw))
                {
                    plan.Reason = Translations.T("Draw the site next to a road: its service building needs one within {0}.", Core.Setup.DisplayUnits.Length(40));
                    return plan;
                }

                if ((plan.Reason = UtilityEditor.CheckFacility(em, type, plan.Service, editor)) != null ||
                    (MapSession.HasMap && (plan.Reason = ProtectedAreas.BuildingRefusal(MapSession.Current, plan.Service.xz, ProtectedBuilding.Utility, editor)) != null))
                {
                    return plan;
                }
            }

            Ground ground = Ground.Build(em, xs, zs, editor);
            plan.Layout = SolarFarm.Layout(xs, zs, SkySession.Latitude, Height, ground.At, plan.Service.x, plan.Service.z);
            if (plan.Layout.Protected > 0)
            {
                plan.Reason = ground.ProtectedReason ?? Translations.Mark("Cannot be built in a protected area.");
                return plan;
            }

            if (plan.Layout.Panels == 0)
            {
                plan.Reason = Translations.Mark("No room for panels here: the ground is built on, too steep or faces away from the sun.");
                return plan;
            }

            plan.CostCents = plant == Entity.Null
                ? SolarFarm.CostCents(plan.Layout.Panels)
                : math.max(0, plan.Layout.Panels - em.GetComponentData<SolarSite>(plant).Panels) * SolarFarm.PanelCostCents;
            return plan;
        }

        /// <summary>Builds a new plant, or redraws <paramref name="plant"/>, from a checked plan. Returns the plant, or Entity.Null with the reason.</summary>
        public static Entity Apply(EntityManager em, Entity plant, SolarPlan plan, bool editor, out string reason, out long costCents)
        {
            costCents = 0;
            reason = plan.Reason;
            if (reason != null)
            {
                return Entity.Null;
            }

            if (plant == Entity.Null)
            {
                plant = UtilityEditor.PlaceFacility(em, Type, plan.Service, plan.ServiceYaw, editor, 0, out reason, out long serviceCost);
                if (plant == Entity.Null)
                {
                    return Entity.Null;
                }

                em.AddComponentData(plant, default(SolarSite));
                em.AddBuffer<SolarSiteCorner>(plant);
                em.AddBuffer<SolarPanelRow>(plant);
                costCents = serviceCost + (long)plan.Layout.Panels * SolarFarm.PanelCostCents;
            }
            else
            {
                costCents = plan.CostCents;
            }

            SolarLayout layout = plan.Layout;
            em.SetComponentData(plant, new SolarSite
            {
                Panels = layout.Panels,
                PeakWatts = layout.PeakWatts,
                TiltDegrees = (float)layout.TiltDegrees,
                AzimuthDegrees = (float)layout.AzimuthDegrees,
                PitchMetres = (float)layout.PitchMetres,
                CollectorMetres = (float)layout.CollectorMetres,
                BuiltCents = SolarFarm.CostCents(layout.Panels),
            });

            DynamicBuffer<SolarSiteCorner> corners = em.GetBuffer<SolarSiteCorner>(plant);
            corners.Clear();
            foreach (float2 c in plan.Outline)
            {
                corners.Add(new SolarSiteCorner { Xz = c });
            }

            DynamicBuffer<SolarPanelRow> rows = em.GetBuffer<SolarPanelRow>(plant);
            rows.Clear();
            foreach (SolarRow r in layout.Rows)
            {
                rows.Add(new SolarPanelRow { X0 = (float)r.X0, X1 = (float)r.X1, Z = (float)r.Z, Panels = r.Panels });
            }

            Bump(em);
            return plant;
        }

        /// <summary>The solar plant whose site holds a point, or Entity.Null.</summary>
        public static Entity FindAt(EntityManager em, float2 xz)
        {
            using var query = em.CreateEntityQuery(ComponentType.ReadOnly<SolarSite>(), ComponentType.ReadOnly<SolarSiteCorner>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            foreach (Entity e in entities)
            {
                Outline(em, e, out double[] xs, out double[] zs);
                if (SolarFarm.Contains(xs, zs, xz.x, xz.y))
                {
                    return e;
                }
            }

            return Entity.Null;
        }

        /// <summary>A plant's outline as two arrays, for <see cref="SolarFarm"/>.</summary>
        public static void Outline(EntityManager em, Entity plant, out double[] xs, out double[] zs)
        {
            DynamicBuffer<SolarSiteCorner> corners = em.GetBuffer<SolarSiteCorner>(plant, true);
            xs = new double[corners.Length];
            zs = new double[corners.Length];
            for (int i = 0; i < corners.Length; i++)
            {
                xs[i] = corners[i].Xz.x;
                zs[i] = corners[i].Xz.y;
            }
        }

        static bool OverlapsOtherSite(EntityManager em, double[] xs, double[] zs, Entity self)
        {
            using var query = em.CreateEntityQuery(ComponentType.ReadOnly<SolarSite>(), ComponentType.ReadOnly<SolarSiteCorner>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            foreach (Entity e in entities)
            {
                if (e == self)
                {
                    continue;
                }

                Outline(em, e, out double[] ox, out double[] oz);
                if (SolarFarm.Overlap(xs, zs, ox, oz))
                {
                    return true;
                }
            }

            return false;
        }

        static void Bump(EntityManager em)
        {
            Entity e = UtilityEditor.GetOrCreateNetworks(em);
            UtilityNetworks n = em.GetComponentData<UtilityNetworks>(e);
            n.Version++;
            em.SetComponentData(e, n);
        }

        static double Height(double x, double z) => MapSession.HasMap ? MapSession.GroundHeight((float)x, (float)z) : 0.0;

        /// <summary>
        /// Where the service building goes: inside the site, at the point of
        /// its outline nearest a road (within <see cref="SolarFarm.RoadReachMetres"/>),
        /// facing that road. False when no road comes near.
        /// </summary>
        static bool ServiceSpot(EntityManager em, double[] xs, double[] zs, FacilityType type, out float3 spot, out float yaw)
        {
            spot = default;
            yaw = 0f;
            Bounds(xs, zs, out double minX, out double minZ, out double maxX, out double maxZ);
            double reach = SolarFarm.RoadReachMetres;
            double best = double.MaxValue, bx = 0, bz = 0, rx = 0, rz = 0, roadHalf = 0;

            using var query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            foreach (Entity e in entities)
            {
                RoadSegment s = em.GetComponentData<RoadSegment>(e);
                float4 b = s.Curve.BoundsXZ();
                if (b.z < minX - reach || b.x > maxX + reach || b.w < minZ - reach || b.y > maxZ + reach)
                {
                    continue;
                }

                float half = SegmentCrossSection.HalfWidth(em, e);
                int samples = math.max(2, (int)math.ceil(s.Length / 4f));
                for (int i = 0; i <= samples; i++)
                {
                    float3 p = s.Curve.Position(i / (float)samples);
                    if (SolarFarm.Contains(xs, zs, p.x, p.z))
                    {
                        continue;
                    }

                    double d = SolarFarm.DistanceToOutline(xs, zs, p.x, p.z, out double nx, out double nz);
                    if (d < best)
                    {
                        best = d;
                        bx = nx;
                        bz = nz;
                        rx = p.x;
                        rz = p.z;
                        roadHalf = half;
                    }
                }
            }

            if (best > reach)
            {
                return false;
            }

            // Inwards from the outline, away from the road, clear of its carriageway.
            double dx = bx - rx, dz = bz - rz, len = math.sqrt(dx * dx + dz * dz);
            if (len < 0.01)
            {
                Centroid(xs, zs, out double cx, out double cz);
                dx = cx - bx;
                dz = cz - bz;
                len = math.max(0.01, math.sqrt(dx * dx + dz * dz));
            }

            double offset = type.Size * 0.5 + 2.0 + math.max(0.0, roadHalf - best);
            double sx = bx + dx / len * offset, sz = bz + dz / len * offset;
            if (!SolarFarm.Contains(xs, zs, sx, sz))
            {
                sx = bx;
                sz = bz;
            }

            spot = new float3((float)sx, (float)Height(sx, sz), (float)sz);
            yaw = (float)math.atan2(rx - sx, rz - sz);
            return true;
        }

        static void Bounds(double[] xs, double[] zs, out double minX, out double minZ, out double maxX, out double maxZ)
        {
            minX = minZ = double.MaxValue;
            maxX = maxZ = double.MinValue;
            for (int i = 0; i < xs.Length; i++)
            {
                minX = math.min(minX, xs[i]);
                maxX = math.max(maxX, xs[i]);
                minZ = math.min(minZ, zs[i]);
                maxZ = math.max(maxZ, zs[i]);
            }
        }

        static void Centroid(double[] xs, double[] zs, out double x, out double z)
        {
            x = z = 0;
            for (int i = 0; i < xs.Length; i++)
            {
                x += xs[i];
                z += zs[i];
            }

            x /= math.max(1, xs.Length);
            z /= math.max(1, xs.Length);
        }

        // ------------------------------------------------------------ output

        /// <summary>
        /// What each solar plant can give now, watts: its peak times
        /// <see cref="SolarFarm.OutputPermille"/> for the sun over the map at
        /// <paramref name="calendarMs"/> and the cloud (thousandths). The
        /// power solver takes it as the plant's capacity, so it gives nothing
        /// at night or when no line joins its transformer to the grid.
        /// </summary>
        public static Dictionary<Entity, long> Available(EntityManager em, long calendarMs, int cloudPermille)
        {
            var available = new Dictionary<Entity, long>();
            using var query = em.CreateEntityQuery(ComponentType.ReadOnly<SolarSite>());
            if (query.IsEmpty)
            {
                return available;
            }

            SkyPosition sun = SkySession.SkyAt(calendarMs).Sun;
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<SolarSite> sites = query.ToComponentDataArray<SolarSite>(Allocator.Temp);
            for (int i = 0; i < sites.Length; i++)
            {
                int permille = Permille(sites[i], sun, cloudPermille);
                available[entities[i]] = sites[i].PeakWatts * permille / 1000;
            }

            return available;
        }

        /// <summary>A plant's output now, thousandths of its peak.</summary>
        public static int Permille(in SolarSite site, in SkyPosition sun, int cloudPermille) =>
            SolarFarm.OutputPermille(sun.AzimuthDegrees, sun.ElevationDegrees, cloudPermille / 1000.0,
                site.TiltDegrees, site.AzimuthDegrees, site.PitchMetres, site.CollectorMetres);

        // ------------------------------------------------------------ ground

        /// <summary>
        /// What stands on the ground of a site: roads, buildings and other
        /// facilities rasterised once on a 2 m grid over its bounds; water,
        /// protected areas and the map's edge read from the map.
        /// </summary>
        sealed class Ground
        {
            double m_MinX, m_MinZ;
            int m_W, m_H;
            bool[] m_Built;
            bool m_Editor;

            /// <summary>Why the first protected spot met refuses the plant.</summary>
            public string ProtectedReason;

            public static Ground Build(EntityManager em, double[] xs, double[] zs, bool editor)
            {
                Bounds(xs, zs, out double minX, out double minZ, out double maxX, out double maxZ);
                var g = new Ground { m_MinX = minX - GridCell, m_MinZ = minZ - GridCell, m_Editor = editor };
                g.m_W = (int)math.ceil((maxX - minX) / GridCell) + 3;
                g.m_H = (int)math.ceil((maxZ - minZ) / GridCell) + 3;
                g.m_Built = new bool[g.m_W * g.m_H];

                using (var query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>()))
                using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
                {
                    foreach (Entity e in entities)
                    {
                        RoadSegment s = em.GetComponentData<RoadSegment>(e);
                        float half = SegmentCrossSection.HalfWidth(em, e) + 1f;
                        float4 b = s.Curve.BoundsXZ();
                        if (b.z + half < minX || b.x - half > maxX || b.w + half < minZ || b.y - half > maxZ)
                        {
                            continue;
                        }

                        int samples = math.max(2, (int)math.ceil(s.Length));
                        for (int i = 0; i <= samples; i++)
                        {
                            float3 p = s.Curve.Position(i / (float)samples);
                            g.MarkDisc(p.x, p.z, half);
                        }
                    }
                }

                using (var query = em.CreateEntityQuery(ComponentType.ReadOnly<Building>()))
                using (NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp))
                {
                    foreach (Building b in buildings)
                    {
                        g.MarkRect(b.Plot);
                    }
                }

                using (var query = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityFacility>()))
                using (NativeArray<UtilityFacility> facilities = query.ToComponentDataArray<UtilityFacility>(Allocator.Temp))
                {
                    foreach (UtilityFacility f in facilities)
                    {
                        FacilityType type = UtilityCatalog.Facility(f.Type.ToString());
                        if (type != null && type.Size > 0f && !type.SolarSite)
                        {
                            g.MarkRect(new Rect2(f.Position.xz, new float2(math.sin(f.Yaw), math.cos(f.Yaw)), new float2(type.Size, type.Size) * 0.5f));
                        }
                    }
                }

                return g;
            }

            void MarkDisc(float x, float z, float radius)
            {
                int x0 = Cell(x - radius, m_MinX), x1 = Cell(x + radius, m_MinX), z0 = Cell(z - radius, m_MinZ), z1 = Cell(z + radius, m_MinZ);
                for (int iz = math.max(0, z0); iz <= math.min(m_H - 1, z1); iz++)
                {
                    for (int ix = math.max(0, x0); ix <= math.min(m_W - 1, x1); ix++)
                    {
                        double cx = m_MinX + (ix + 0.5) * GridCell - x, cz = m_MinZ + (iz + 0.5) * GridCell - z;
                        if (cx * cx + cz * cz <= (radius + GridCell * 0.5) * (radius + GridCell * 0.5))
                        {
                            m_Built[iz * m_W + ix] = true;
                        }
                    }
                }
            }

            void MarkRect(in Rect2 r)
            {
                float4 b = r.Bounds();
                int x0 = Cell(b.x, m_MinX), x1 = Cell(b.z, m_MinX), z0 = Cell(b.y, m_MinZ), z1 = Cell(b.w, m_MinZ);
                if (x1 < 0 || z1 < 0 || x0 >= m_W || z0 >= m_H)
                {
                    return;
                }

                for (int iz = math.max(0, z0); iz <= math.min(m_H - 1, z1); iz++)
                {
                    for (int ix = math.max(0, x0); ix <= math.min(m_W - 1, x1); ix++)
                    {
                        var c = new float2((float)(m_MinX + (ix + 0.5) * GridCell), (float)(m_MinZ + (iz + 0.5) * GridCell));
                        if (r.Contains(c, GridCell * 0.5f))
                        {
                            m_Built[iz * m_W + ix] = true;
                        }
                    }
                }
            }

            static int Cell(double v, double min) => (int)math.floor((v - min) / GridCell);

            public SolarGround At(double x, double z)
            {
                var xz = new float2((float)x, (float)z);
                TerrainMap map = MapSession.Current;
                if (map != null && !map.Definition.Contains(xz))
                {
                    return SolarGround.OffMap;
                }

                int ix = Cell(x, m_MinX), iz = Cell(z, m_MinZ);
                if (ix >= 0 && iz >= 0 && ix < m_W && iz < m_H && m_Built[iz * m_W + ix])
                {
                    return SolarGround.Built;
                }

                if (map == null)
                {
                    return SolarGround.Open;
                }

                if (map.IsWater(xz))
                {
                    return SolarGround.Water;
                }

                string refusal = ProtectedAreas.BuildingRefusal(map, xz, ProtectedBuilding.Utility, m_Editor);
                if (refusal != null)
                {
                    ProtectedReason ??= refusal;
                    return SolarGround.Protected;
                }

                return SolarGround.Open;
            }
        }
    }

    /// <summary>
    /// The drawn solar plants (issue #42): each plant's outline, layout and
    /// panel rows, on the service building's facility (saved by
    /// <see cref="UtilitySaveSection"/>, read before this). A save made
    /// before drawn plants has none.
    /// </summary>
    [SaveSection]
    public sealed class SolarPlantSaveSection : SaveSection
    {
        public override string Id => "utilities.solar-plants";
        public override int Version => 1;

        /// <summary>After the utility networks (150), whose facilities these are.</summary>
        public override int Order => 151;

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            List<Entity> plants = w.Owned(ComponentType.ReadOnly<SolarSite>(), ComponentType.ReadOnly<UtilityFacility>());
            w.Out.Write(plants.Count);
            foreach (Entity e in plants)
            {
                SolarSite s = em.GetComponentData<SolarSite>(e);
                w.WriteEntity(e);
                w.Out.Write(s.Panels);
                w.Out.Write(s.PeakWatts);
                w.Out.Write(s.TiltDegrees);
                w.Out.Write(s.AzimuthDegrees);
                w.Out.Write(s.PitchMetres);
                w.Out.Write(s.CollectorMetres);
                w.Out.Write(s.BuiltCents);

                DynamicBuffer<SolarSiteCorner> corners = em.GetBuffer<SolarSiteCorner>(e, true);
                w.Out.Write(corners.Length);
                foreach (SolarSiteCorner c in corners)
                {
                    w.Write(c.Xz);
                }

                DynamicBuffer<SolarPanelRow> rows = em.GetBuffer<SolarPanelRow>(e, true);
                w.Out.Write(rows.Length);
                foreach (SolarPanelRow r in rows)
                {
                    w.Out.Write(r.X0);
                    w.Out.Write(r.X1);
                    w.Out.Write(r.Z);
                    w.Out.Write(r.Panels);
                }
            }
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Entity e = r.ReadEntity();
                var site = new SolarSite
                {
                    Panels = r.In.ReadInt32(),
                    PeakWatts = r.In.ReadInt64(),
                    TiltDegrees = r.In.ReadSingle(),
                    AzimuthDegrees = r.In.ReadSingle(),
                    PitchMetres = r.In.ReadSingle(),
                    CollectorMetres = r.In.ReadSingle(),
                    BuiltCents = r.In.ReadInt64(),
                };

                var corners = new float2[r.ReadCount(8, 65536, "a solar site's corners")];
                for (int c = 0; c < corners.Length; c++)
                {
                    corners[c] = r.ReadFloat2();
                }

                var rows = new SolarPanelRow[r.ReadCount(16, what: "a solar site's rows")];
                for (int k = 0; k < rows.Length; k++)
                {
                    rows[k] = new SolarPanelRow { X0 = r.In.ReadSingle(), X1 = r.In.ReadSingle(), Z = r.In.ReadSingle(), Panels = r.In.ReadInt32() };
                }

                if (e == Entity.Null || !em.Exists(e))
                {
                    continue;
                }

                em.AddComponentData(e, site);
                DynamicBuffer<SolarSiteCorner> cornerBuffer = em.AddBuffer<SolarSiteCorner>(e);
                foreach (float2 c in corners)
                {
                    cornerBuffer.Add(new SolarSiteCorner { Xz = c });
                }

                DynamicBuffer<SolarPanelRow> rowBuffer = em.AddBuffer<SolarPanelRow>(e);
                foreach (SolarPanelRow row in rows)
                {
                    rowBuffer.Add(row);
                }
            }
        }
    }
}
