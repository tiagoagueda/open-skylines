using System.Collections.Generic;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Simulation.Utilities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Buildings
{
    /// <summary>
    /// Fire and flood drawn over the buildings (issue #391, <see cref="DamageMarks"/>):
    /// flames licking from the roof of a building on fire and its dark smoke
    /// (through <see cref="PlumeView"/>), and the flood's mark on the walls:
    /// dark and wet while water stands, then mud and a tide line until the
    /// repair ends. The scorch and the burnt-out shell are the buildings'
    /// own materials (<see cref="WeatheredMaterials"/>). The
    /// <see cref="BuildingPresenter"/> hands it the damaged buildings each
    /// time it lays its meshes out; the flames follow the fire's intensity
    /// and the movement clock every frame. Reads simulation data, never
    /// writes it.
    /// </summary>
    public sealed class DamageView
    {
        const int Batch = 1023;

        /// <summary>How far the flood band stands out from the walls, metres, so it shows over them; the tide line a little further.</summary>
        const float BandOutset = 0.04f, LineOutset = 0.06f;

        struct Blaze
        {
            public Entity Building;
            public Rect2 Footprint;
            public float RoofY;
            public float Seed;
        }

        readonly List<Blaze> m_Blazes = new List<Blaze>();
        readonly List<Matrix4x4> m_Wet = new List<Matrix4x4>();
        readonly List<Matrix4x4> m_Stained = new List<Matrix4x4>();
        readonly List<Matrix4x4> m_TideLines = new List<Matrix4x4>();
        readonly List<Matrix4x4> m_Flames = new List<Matrix4x4>();
        readonly Matrix4x4[] m_Buffer = new Matrix4x4[Batch];
        Material m_WetMaterial, m_StainMaterial, m_LineMaterial, m_FlameMaterial;
        Mesh m_FlameQuad;
        bool m_FlameShaderMissing;

        /// <summary>Buildings on fire now (for tests and the debug overlay).</summary>
        public int Burning => m_Blazes.Count;

        /// <summary>Buildings showing a flood mark.</summary>
        public int Flooded => m_Wet.Count + m_Stained.Count;

        /// <summary>Forgets every building, before the presenter lays them out again.</summary>
        public void Clear()
        {
            m_Blazes.Clear();
            m_Wet.Clear();
            m_Stained.Clear();
            m_TideLines.Clear();
        }

        /// <summary>
        /// How a finished building looks after fire and flood, from its fire
        /// record and its flood record at <paramref name="nowMs"/>, and what its asset shows.
        /// </summary>
        public static DamageLook LookOf(EntityManager em, Entity e, long nowMs, AssetAnimation animation, CityDamage disasters = null)
        {
            BuildingFire fire = em.HasComponent<BuildingFire>(e) ? em.GetComponentData<BuildingFire>(e) : default;
            FloodDamageSession.TryGetBuilding(e, out FloodDamageRecord flood);
            DamageLook look = DamageMarks.For(fire.State, fire.DamagePercent, fire.IntensityPercent, flood, nowMs, animation);
            if (disasters == null || disasters.Count == 0) return look;
            // A disaster's damage (#360), kept until repaired: a building is recorded as a building or as a service.
            ulong id = PersistentIds.Of(em, e);
            if (id == 0) return look;
            DamageRecord record = disasters.Record(DamageTarget.Building, id) ?? disasters.Record(DamageTarget.Service, id);
            return record == null ? look : DamageMarks.WithDisaster(look, record.Cause, record.SeverityPermille, animation);
        }

        /// <summary>
        /// Where the city's disaster damage records (#360, <see cref="CityDamage"/>)
        /// are kept in a world: the game's <see cref="Simulation.Disasters.DisasterDamage.City"/>,
        /// so buildings hit by a disaster show scorch and flood stains until
        /// repaired. Tests or tools may point it elsewhere, or null for none.
        /// </summary>
        public static System.Func<World, CityDamage> Disasters = _ => Simulation.Disasters.DisasterDamage.City;

        /// <summary>The disaster damage records of a world, or null.</summary>
        public static CityDamage DisastersOf(World world) => Disasters == null || world == null ? null : Disasters(world);

        /// <summary>
        /// A number that changes whenever a mark shows, goes or changes, so
        /// the presenter knows to lay its buildings out again: every fire's
        /// state and mark, every flood record's mark and depth (to 5 cm).
        /// Cheap: only damaged buildings are visited.
        /// </summary>
        public static int Signature(EntityQuery fires, long nowMs, CityDamage disasters = null)
        {
            int h = 17;
            unchecked
            {
                if (disasters != null) h += (int)disasters.Revision * 1000003;

                using (NativeArray<Entity> entities = fires.ToEntityArray(Allocator.Temp))
                using (NativeArray<BuildingFire> records = fires.ToComponentDataArray<BuildingFire>(Allocator.Temp))
                {
                    for (int i = 0; i < entities.Length; i++)
                    {
                        BuildingFire f = records[i];
                        int mark = (int)DamageMarks.MarkOf(f.State, f.DamagePercent);
                        h += (entities[i].Index * 73856093) ^ (entities[i].Version * 7919) ^ ((int)f.State * 19349663) ^ (mark * 83492791);
                    }
                }

                foreach (KeyValuePair<Entity, FloodDamageRecord> kv in FloodDamageSession.Buildings)
                {
                    int mark = (int)DamageMarks.MarkOf(kv.Value, nowMs);
                    h += (kv.Key.Index * 50331653) ^ (kv.Key.Version * 6151) ^ (mark * 25165843) ^ (kv.Value.ChargedDepthMm / 50 * 402653189);
                }
            }

            return h;
        }

        /// <summary>
        /// Takes one finished building's damage: a blaze to draw while it
        /// burns, and its flood band from the lowest ground under it
        /// (<paramref name="lowestGround"/>) up to the water line.
        /// </summary>
        public void Add(Entity e, in Building b, in DamageLook look, float lowestGround)
        {
            if (look.Burning)
            {
                m_Blazes.Add(new Blaze
                {
                    Building = e,
                    Footprint = b.Footprint,
                    RoofY = b.GroundLevel + b.WallHeight + b.RoofHeight * 0.4f,
                    Seed = (b.StyleSeed % 1000u) * 0.001f,
                });
            }

            if (look.Flood == FloodMark.None) return;
            Rect2 f = b.Footprint;
            float top = b.GroundLevel + math.min(look.WaterLineM, math.max(DamageMarks.LowestWaterLineM, b.WallHeight));
            float bottom = math.min(lowestGround, b.GroundLevel) - 0.2f;
            Quaternion turn = Quaternion.Euler(0f, AssetModels.YawOf(f.Forward), 0f);
            var at = new Vector3(f.Centre.x, bottom, f.Centre.y);
            Matrix4x4 band = Matrix4x4.TRS(at, turn, new Vector3(f.HalfSize.x * 2f + BandOutset * 2f, top - bottom, f.HalfSize.y * 2f + BandOutset * 2f));
            (look.Flood == FloodMark.Wet ? m_Wet : m_Stained).Add(band);
            if (look.Flood == FloodMark.Stained)
            {
                m_TideLines.Add(Matrix4x4.TRS(new Vector3(f.Centre.x, top - DamageMarks.TideLineM, f.Centre.y), turn,
                    new Vector3(f.HalfSize.x * 2f + LineOutset * 2f, DamageMarks.TideLineM, f.HalfSize.y * 2f + LineOutset * 2f)));
            }
        }

        /// <summary>
        /// Draws this frame's flood bands (with <paramref name="box"/>, a unit
        /// box standing on its base, submesh <paramref name="subMesh"/>), and
        /// the flames and smoke of every building still burning, at
        /// <paramref name="seconds"/> of the movement clock.
        /// </summary>
        public void Draw(EntityManager em, Mesh box, int subMesh, double seconds)
        {
            if (box != null)
            {
                EnsureFloodMaterials();
                DrawBoxes(m_Wet, m_WetMaterial, box, subMesh);
                DrawBoxes(m_Stained, m_StainMaterial, box, subMesh);
                DrawBoxes(m_TideLines, m_LineMaterial, box, subMesh);
            }

            if (m_Blazes.Count == 0) return;
            foreach (Blaze blaze in m_Blazes)
            {
                if (!em.Exists(blaze.Building) || !em.HasComponent<BuildingFire>(blaze.Building)) continue;
                BuildingFire fire = em.GetComponentData<BuildingFire>(blaze.Building);
                if (!fire.Burning) continue;
                int intensity = math.max(1, (int)fire.IntensityPercent);
                Rect2 f = blaze.Footprint;
                int points = DamageMarks.FirePoints(f.HalfSize.x, f.HalfSize.y);
                for (int p = 0; p < points; p++)
                {
                    (float px, float py) = DamageMarks.FirePoint(p, points, blaze.Seed);
                    float2 xz = f.Point(new float2(px * f.HalfSize.x * 0.8f, py * f.HalfSize.y * 0.8f));
                    float pointSeed = Plumes.Seed(xz.x, blaze.RoofY, xz.y);
                    for (int t = 0; t < DamageMarks.TonguesPerPoint; t++)
                    {
                        Flame flame = DamageMarks.FlameAt(t, seconds, pointSeed, intensity);
                        if (flame.Brightness < 0.02f) continue;
                        // The shader reads the tongue from its matrix: half width along X, half height along Y, brightness along Z.
                        var m = Matrix4x4.identity;
                        m.m00 = flame.Width * 0.5f;
                        m.m11 = flame.Height * 0.5f;
                        m.m22 = flame.Brightness;
                        m.m03 = xz.x + flame.X;
                        m.m13 = blaze.RoofY + flame.Y;
                        m.m23 = xz.y + flame.Z;
                        m_Flames.Add(m);
                    }
                }

                // Thick dark smoke over the middle of the blaze, carried by the wind.
                PlumeView.QueuePlume(new Vector3(f.Centre.x, blaze.RoofY + 2f, f.Centre.y), DamageMarks.FireSmoke, DamageMarks.Strength(intensity), seconds);
            }

            DrawFlames();
        }

        void DrawBoxes(List<Matrix4x4> boxes, Material material, Mesh box, int subMesh)
        {
            if (boxes.Count == 0 || material == null) return;
            var parameters = new RenderParams(material) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off, receiveShadows = true };
            for (int start = 0; start < boxes.Count; start += Batch)
            {
                int count = Mathf.Min(Batch, boxes.Count - start);
                boxes.CopyTo(start, m_Buffer, 0, count);
                parameters.worldBounds = Rendering.InstanceBounds.Of(box, m_Buffer, 0, count);
                GraphicsGuard.RenderMeshInstanced(parameters, box, subMesh, m_Buffer, count);
            }
        }

        void DrawFlames()
        {
            if (m_Flames.Count == 0) return;
            if (!EnsureFlameResources())
            {
                m_Flames.Clear();
                return;
            }

            var parameters = new RenderParams(m_FlameMaterial) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off, receiveShadows = false };
            for (int start = 0; start < m_Flames.Count; start += Batch)
            {
                int count = Mathf.Min(Batch, m_Flames.Count - start);
                m_Flames.CopyTo(start, m_Buffer, 0, count);
                parameters.worldBounds = Rendering.InstanceBounds.Of(m_FlameQuad, m_Buffer, 0, count);
                GraphicsGuard.RenderMeshInstanced(parameters, m_FlameQuad, 0, m_Buffer, count);
            }

            m_Flames.Clear();
        }

        void EnsureFloodMaterials()
        {
            if (m_WetMaterial != null) return;
            m_WetMaterial = Lit("Flood: wet walls", DamageMarks.WetColour, 0.55f);
            m_StainMaterial = Lit("Flood: mud and stains", DamageMarks.StainColour, 0.05f);
            m_LineMaterial = Lit("Flood: tide line", DamageMarks.TideLineColour, 0.05f);
        }

        static Material Lit(string name, (float r, float g, float b) colour, float smoothness)
        {
            Shader lit = Shader.Find("Universal Render Pipeline/Lit");
            if (lit == null) return null;
            var m = new Material(lit) { name = name, enableInstancing = true };
            m.SetColor("_BaseColor", new Color(colour.r, colour.g, colour.b));
            m.SetFloat("_Smoothness", smoothness);
            return m;
        }

        bool EnsureFlameResources()
        {
            if (m_FlameMaterial != null && m_FlameQuad != null) return true;
            if (m_FlameShaderMissing) return false;
            Shader shader = Resources.Load<Shader>("Shaders/Flame");
            if (shader == null)
            {
                m_FlameShaderMissing = true;
                return false;
            }

            m_FlameMaterial = new Material(shader) { name = "Flame", enableInstancing = true };
            m_FlameQuad = new Mesh { name = "Flame" };
            m_FlameQuad.SetVertices(new[] { new Vector3(-1, -1, 0), new Vector3(1, -1, 0), new Vector3(1, 1, 0), new Vector3(-1, 1, 0) });
            m_FlameQuad.SetUVs(0, new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) });
            m_FlameQuad.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0);
            m_FlameQuad.bounds = new Bounds(Vector3.zero, Vector3.one * 2f);
            return true;
        }

        /// <summary>Lets go of its materials and mesh (the presenter is destroyed).</summary>
        public void Dispose()
        {
            if (m_WetMaterial != null) Object.Destroy(m_WetMaterial);
            if (m_StainMaterial != null) Object.Destroy(m_StainMaterial);
            if (m_LineMaterial != null) Object.Destroy(m_LineMaterial);
            if (m_FlameMaterial != null) Object.Destroy(m_FlameMaterial);
            if (m_FlameQuad != null) Object.Destroy(m_FlameQuad);
            m_WetMaterial = m_StainMaterial = m_LineMaterial = m_FlameMaterial = null;
            m_FlameQuad = null;
        }
    }
}
