using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Simulation.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Buildings
{
    /// <summary>
    /// Draws the buildings, building sites and demolition sites. Meshes are
    /// grouped in square chunks of the map and rebuilt when a building is
    /// placed, finished or removed, and once a calendar day while there are
    /// sites (so frames rise and come down storey by storey, see
    /// <see cref="SiteStages"/>). Each frame it also turns the tower cranes'
    /// tops on their generated masts and draws the site kit (cabins, plant,
    /// materials, the tower crane's top) from core.europe-construction. Reads simulation data, never writes it.
    /// </summary>
    public sealed class BuildingPresenter : MonoBehaviour
    {
        const float ChunkSize = 512f;

        sealed class Chunk
        {
            public Mesh Mesh;
            public bool Used;

            /// <summary>How worn its buildings look (issue #389): buildings are grouped by look as well as by place, the low 4 bits of the key.</summary>
            public WearLook Wear;

            /// <summary>What fire left on its buildings (issue #391): scorched or burnt out, bits 4-5 of the key.</summary>
            public FireMark Fire;
        }

        readonly Dictionary<long, Chunk> m_Chunks = new Dictionary<long, Chunk>();
        readonly Dictionary<long, List<(Building building, SiteLook look, FootprintOutline outline, int site, Entity entity, DamageLook damage)>> m_Groups =
            new Dictionary<long, List<(Building, SiteLook, FootprintOutline, int, Entity, DamageLook)>>();

        /// <summary>A tower crane's turning top: where its mast ends, how tall the mast is, which way it faces at rest, and how far the jib reaches.</summary>
        struct CraneTop
        {
            public Vector3 Top;
            public float Height;
            public float RestYaw;
            public float Jib;
            public float Phase;
        }

        readonly List<CraneTop> m_Cranes = new List<CraneTop>();
        readonly List<(string fullId, Vector3 position, float yaw)> m_Kit = new List<(string, Vector3, float)>();

        /// <summary>The site kit of <see cref="m_Kit"/> as models, cached while the sites stay as they are (#555).</summary>
        readonly ModelSet m_KitModels = new ModelSet();
        Mesh m_Cube;
        readonly BuildingMeshBuilder m_Builder = new BuildingMeshBuilder();
        Material[] m_Materials;
        /// <summary>
        /// Buildings grown from package models (#555): their still parts cached
        /// chunk by chunk, each worn (<see cref="Weathering"/>, issue #389) and
        /// marked by fire (<see cref="DamageMarks"/>, issue #391) as it looks;
        /// tagged with the premises whose firm's hours drive its <c>hours</c>
        /// parts, or -1 (<see cref="Shutters"/>, issue #384).
        /// </summary>
        readonly ModelSet m_Models = new ModelSet();

        ModelPose m_Pose;
        long m_CalendarMs;
        System.Func<int, ModelPose> m_PoseOfSite;

        /// <summary>Flames, smoke and flood marks over the buildings (issue #391).</summary>
        readonly DamageView m_Damage = new DamageView();
        int m_BuiltDamage;
        uint m_BuiltAgeing = uint.MaxValue;
        int m_BuiltModels = -1;
        uint m_BuiltVersion = uint.MaxValue;
        long m_BuiltDay = long.MinValue;
        TerrainMap m_BuiltMap;
        BuildingStyle m_BuiltStyle;
        TerrainMap m_StyleMap;
        string m_StyleCountry;
        BuildingStyle m_Style;
        World m_World;
        EntityQuery m_Buildings;
        EntityQuery m_Clock;
        EntityQuery m_Registry;
        EntityQuery m_Fires;

        public int BuildingCount { get; private set; }
        public int SiteCount { get; private set; }

        void Awake()
        {
            m_Materials = new Material[BuildingMeshBuilder.SlotCount];
            for (int i = 0; i < m_Materials.Length; i++)
            {
                m_Materials[i] = CityMaterials.Lit(BuildingMeshBuilder.SlotColours[i], i == BuildingMeshBuilder.ShopFront || i == BuildingMeshBuilder.Windows ? 0.6f : 0.1f);
            }

            // A unit box (1 m each way, base at the origin) for the cranes' moving parts.
            var cube = new BuildingMeshBuilder();
            cube.AddBox(new Rect2(float2.zero, new float2(0f, 1f), new float2(0.5f, 0.5f)), 0f, 1f, BuildingMeshBuilder.Crane, top: true, bottom: true);
            m_Cube = new Mesh { name = "Crane part" };
            cube.ToMesh(m_Cube);
        }

        void OnDestroy()
        {
            foreach (Chunk c in m_Chunks.Values) Destroy(c.Mesh);
            m_Chunks.Clear();
            if (m_Cube != null) Destroy(m_Cube);
            m_Damage.Dispose();
            DisposeQueries();
        }

        void DisposeQueries()
        {
            if (m_World != null && m_World.IsCreated)
            {
                m_Buildings.Dispose();
                m_Clock.Dispose();
                m_Registry.Dispose();
                m_Fires.Dispose();
            }

            m_World = null;
        }

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated || !MapSession.HasMap)
            {
                return;
            }

            if (world != m_World)
            {
                DisposeQueries();
                m_World = world;
                EntityManager em = world.EntityManager;
                m_Buildings = em.CreateEntityQuery(typeof(Building));
                m_Clock = em.CreateEntityQuery(typeof(SimClock));
                m_Registry = em.CreateEntityQuery(typeof(BuildingRegistry));
                m_Fires = em.CreateEntityQuery(ComponentType.ReadOnly<BuildingFire>());
                m_BuiltVersion = uint.MaxValue;
            }

            uint version = m_Registry.TryGetSingleton(out BuildingRegistry registry) ? registry.Version : 0u;
            SimClock clock = m_Clock.TryGetSingleton(out SimClock c) ? c : default;
            long day = SiteCount > 0 ? clock.DayNumber : m_BuiltDay;
            BuildingStyle style = CurrentStyle();
            // Fires breaking out and going out, floods rising and their repairs ending (issue #391): marks show or go.
            int damage = DamageView.Signature(m_Fires, clock.CalendarMs, DamageView.DisastersOf(world));
            // Conditions change once a month (BuildingAgeingSystem): buildings then show their new wear.
            if (version != m_BuiltVersion || day != m_BuiltDay || MapSession.Current != m_BuiltMap || AssetModels.Version != m_BuiltModels || style != m_BuiltStyle
                || BuildingAgeingSystem.Revision != m_BuiltAgeing || damage != m_BuiltDamage)
            {
                m_BuiltAgeing = BuildingAgeingSystem.Revision;
                m_BuiltDamage = damage;
                m_BuiltModels = AssetModels.Version;
                ApplyStyle(style);
                m_BuiltStyle = style;
                Rebuild(world.EntityManager, clock);
                m_BuiltVersion = version;
                m_BuiltDay = clock.DayNumber;
                m_BuiltMap = MapSession.Current;
            }

            // Buildings grown from package models: drawn as the models themselves.
            ModelPose pose = ModelPose.Standing(clock);
            // Shutters and doors follow the hours of the firm inside, when there is one.
            m_Pose = pose;
            m_CalendarMs = clock.CalendarMs;
            m_PoseOfSite ??= site => Shutters.PoseFor(m_Pose, site, m_CalendarMs);
            m_Models.Draw(pose, m_PoseOfSite);

            // Fire and flood (issue #391): flames and smoke over buildings on fire, the flood's mark on the walls.
            m_Damage.Draw(world.EntityManager, m_Cube, BuildingMeshBuilder.Crane, pose.Seconds);

            // The site kit: cabins, plant and materials, when their package is loaded.
            m_KitModels.Draw();

            DrawCranes();

            // After dark, lit windows and shop fronts glow over the glass (the use comes from each building's uv2).
            Material glow = Core.Assets.LitWindows.GlowFor(Shader.GetGlobalFloat(DarknessId)) > 0.001f
                ? AssetModels.WindowGlow(Core.Assets.WindowUse.Home) : null;
            Material snow = SeasonalModels.SnowNow;
            foreach (Chunk chunk in m_Chunks.Values)
            {
                if (!chunk.Used) continue;
                for (int s = 0; s < BuildingMeshBuilder.SlotCount; s++)
                {
                    // Worn buildings: grimy walls and roofs, windows and shop fronts boarded when abandoned (issue #389).
                    // Fire marks (issue #391): blackened by soot, or a charred shell with empty windows.
                    Material material = chunk.Wear.IsNone && chunk.Fire == FireMark.None ? m_Materials[s]
                        : WeatheredMaterials.For(m_Materials[s], chunk.Wear, chunk.Fire, s == BuildingMeshBuilder.Windows || s == BuildingMeshBuilder.ShopFront) ?? m_Materials[s];
                    Graphics.RenderMesh(new RenderParams(material) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On, receiveShadows = true },
                        chunk.Mesh, s, Matrix4x4.identity);
                }

                // Snow lying on the roofs (#387): the roofs again with the snow overlay, which only covers faces turned up.
                if (snow != null)
                {
                    var snowy = new RenderParams(snow) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off, receiveShadows = true };
                    Graphics.RenderMesh(snowy, chunk.Mesh, BuildingMeshBuilder.TileRoof, Matrix4x4.identity);
                    Graphics.RenderMesh(snowy, chunk.Mesh, BuildingMeshBuilder.FlatRoof, Matrix4x4.identity);
                }

                // Nobody lives or works in an abandoned building: its windows stay dark.
                if (glow == null || chunk.Wear.Dark || chunk.Fire == FireMark.Shell) continue;
                var lit = new RenderParams(glow) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off, receiveShadows = false };
                Graphics.RenderMesh(lit, chunk.Mesh, BuildingMeshBuilder.Windows, Matrix4x4.identity);
                Graphics.RenderMesh(lit, chunk.Mesh, BuildingMeshBuilder.ShopFront, Matrix4x4.identity);
            }
        }

        static readonly int DarknessId = Shader.PropertyToID("_OsDarkness");

        /// <summary>
        /// The regional style of this map's buildings (<see cref="BuildingStyles"/>):
        /// a real map's place, else the ruleset's country. Worked out again only
        /// when the map or the ruleset's country changes.
        /// </summary>
        BuildingStyle CurrentStyle()
        {
            TerrainMap map = MapSession.Current;
            string country = BuildingStyles.RulesetCountry ?? string.Empty;
            if (m_Style == null || !ReferenceEquals(map, m_StyleMap) || country != m_StyleCountry)
            {
                MapDefinition d = map != null ? map.Definition : default;
                bool geographic = map != null && d.IsGeographic;
                m_Style = BuildingStyles.For(BuildingStyles.RegionFor(geographic, d.CentreLatitude, d.CentreLongitude, country));
                m_StyleMap = map;
                m_StyleCountry = country;
            }

            return m_Style;
        }

        /// <summary>Gives the mesh builder the style and recolours the wall and roof materials in its colours.</summary>
        void ApplyStyle(BuildingStyle style)
        {
            m_Builder.Style = style;
            m_Builder.StyleFallbackYear = Core.Calendar.GameCalendar.YearOf(Core.Setup.GameSetup.Current.StartCalendarMs);
            for (int i = 0; i < BuildingMeshBuilder.WallSlots; i++)
            {
                m_Materials[i] = CityMaterials.Lit(ColourOf(style.Walls[i]), 0.1f);
            }

            m_Materials[BuildingMeshBuilder.TileRoof] = CityMaterials.Lit(ColourOf(style.TileRoof), 0.1f);
            m_Materials[BuildingMeshBuilder.FlatRoof] = CityMaterials.Lit(ColourOf(style.FlatRoof), 0.1f);
        }

        static Color ColourOf(uint rgb)
        {
            (float r, float g, float b) = BuildingStyles.Rgb(rgb);
            return new Color(r, g, b);
        }

        /// <summary>The tower crane's slewing top in the site kit (core.europe-construction): cab, jib, counter-jib, trolley and hook; the mast under it is the generated lattice.</summary>
        static readonly string TowerCraneModel = SiteStages.KitPackage + "/" + SiteStages.TowerCraneAsset;

        /// <summary>
        /// Tower cranes slew back and forth over their sites, the trolley runs
        /// along the jib and the hook rises and falls. Presentation only: the
        /// motion follows the frame clock and changes nothing in the city.
        /// The top is the kit's tower crane model, its named parts moved here
        /// (<see cref="DrawCraneModel"/>); boxes stand in while it loads or
        /// without the package.
        /// </summary>
        void DrawCranes()
        {
            if (m_Cranes.Count == 0) return;
            float t = Time.time;
            bool model = TryCraneModel(out AssetModel crane, out Vector3 mast, out float trolleyDrawn, out float reach);
            var rp = new RenderParams(m_Materials[BuildingMeshBuilder.Crane]) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On, receiveShadows = true };
            foreach (CraneTop c in m_Cranes)
            {
                float yaw = c.RestYaw + 70f * Mathf.Sin(t * 0.05f + c.Phase);
                Quaternion turn = Quaternion.Euler(0f, yaw, 0f);
                Vector3 along = turn * Vector3.forward;
                // The trolley runs out to the building's far side (no further than the model's jib), the hook hangs down to the work.
                float jib = model ? Mathf.Min(c.Jib, reach) : c.Jib;
                float run = 6f + (jib - 8f) * (0.5f + 0.45f * Mathf.Sin(t * 0.11f + c.Phase * 2f));
                float drop = Mathf.Max(1f, (c.Height - 2f) * (0.25f + 0.2f * (1f + Mathf.Sin(t * 0.17f + c.Phase * 3f))));
                if (model)
                {
                    // The model's slewing axis stands on the mast's top.
                    DrawCraneModel(crane, Matrix4x4.TRS(c.Top, turn, Vector3.one) * Matrix4x4.Translate(-mast), run - trolleyDrawn, drop);
                    continue;
                }

                // Slewing ring and cab.
                Part(rp, c.Top, turn, new Vector3(2.2f, 1.2f, 2.2f));
                Part(rp, c.Top + Vector3.up * 1.2f + turn * new Vector3(1.4f, 0f, 0.8f), turn, new Vector3(1.6f, 2.2f, 1.6f));
                // Jib forward, counter-jib and its weights behind, the tower top above.
                Part(rp, c.Top + Vector3.up * 1.2f + along * (c.Jib * 0.5f), turn, new Vector3(1.2f, 1.4f, c.Jib));
                Part(rp, c.Top + Vector3.up * 1.2f - along * 6f, turn, new Vector3(1.2f, 1.0f, 12f));
                Part(rp, c.Top + Vector3.up * 0.4f - along * 10.5f, turn, new Vector3(2.4f, 2.0f, 3f));
                Part(rp, c.Top + Vector3.up * 1.2f, turn, new Vector3(0.9f, 6f, 0.9f));
                // Trolley and hook on its rope.
                Vector3 trolley = c.Top + Vector3.up * 0.9f + along * run;
                Part(rp, trolley - Vector3.up * drop, turn, new Vector3(0.06f, drop, 0.06f));
                Part(rp, trolley - Vector3.up * (drop + 0.8f), turn, new Vector3(0.7f, 0.8f, 0.7f));
            }
        }

        void Part(in RenderParams rp, Vector3 baseCentre, Quaternion turn, Vector3 size) =>
            Graphics.RenderMesh(rp, m_Cube, BuildingMeshBuilder.Crane, Matrix4x4.TRS(baseCentre, turn, size));

        /// <summary>
        /// The tower crane model when it is loaded, with its points (model
        /// axes, see Tools/assets/europe_city.py): <c>mast</c>, the slewing
        /// axis on the mast's top; <c>trolley</c>, where the trolley is drawn;
        /// <c>jib-tip</c>, the furthest it runs. The last two come back as
        /// metres out from the axis along the jib (+Z).
        /// </summary>
        static bool TryCraneModel(out AssetModel model, out Vector3 mast, out float trolleyDrawn, out float reach)
        {
            mast = Vector3.zero;
            trolleyDrawn = reach = 0f;
            if (!AssetModels.TryGet(TowerCraneModel, out model)) return false;
            AssetAnimation animation = model.Asset.Definition.Animation;
            if (animation == null || !animation.TryGetPoint("mast", out AnimationPoint axis)
                || !animation.TryGetPoint("trolley", out AnimationPoint trolley) || !animation.TryGetPoint("jib-tip", out AnimationPoint tip))
            {
                return false;
            }

            // glTF is right-handed and the importer negates X: so do the points.
            mast = new Vector3((float)-axis.X, (float)axis.Y, (float)axis.Z);
            trolleyDrawn = (float)(trolley.Z - axis.Z);
            reach = (float)(tip.Z - axis.Z);
            return reach > trolleyDrawn;
        }

        /// <summary>
        /// Draws the tower crane model at <paramref name="top"/> (its model to
        /// world, slewed): the <c>carriage</c> (the trolley) moved
        /// <paramref name="run"/> metres out along the jib from where it is
        /// drawn, its <c>rope</c> (modelled 1 m long) stretched to
        /// <paramref name="rope"/> metres and the <c>hook</c> at its foot.
        /// </summary>
        static void DrawCraneModel(AssetModel model, in Matrix4x4 top, float run, float rope)
        {
            Matrix4x4 trolley = top * Matrix4x4.Translate(new Vector3(0f, 0f, run));
            Matrix4x4 hook = trolley * Matrix4x4.Translate(new Vector3(0f, 1f - rope, 0f));
            foreach (AssetModel.Part part in model.Parts)
            {
                // No snow on a crane: its parts move away from where the snow would lie.
                if (SeasonalModels.IsSnow(part.Material)) continue;
                Matrix4x4 m = AssetAnimation.NodeMatches(part.Node, "hook") ? hook * part.Local
                    : AssetAnimation.NodeMatches(part.Node, "rope") ? trolley * part.Local * Matrix4x4.Scale(new Vector3(1f, rope, 1f))
                    : AssetAnimation.NodeMatches(part.Node, "carriage") ? trolley * part.Local
                    : top * part.Local;
                Graphics.RenderMesh(new RenderParams(part.Material) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On, receiveShadows = true },
                    part.Mesh, part.SubMesh, m);
            }
        }

        static float Height(TerrainMap map, float2 p, float fallback) => map != null ? map.HeightAt(p) : fallback;

        /// <summary>
        /// Lays out the site kit for one site: cabins in the roomiest gap
        /// between the footprint and the plot edge, plant where it works.
        /// The same site always gets the same layout.
        /// </summary>
        void AddKit(in Building b, in SiteLook look, TerrainMap map)
        {
            Rect2 f = b.Footprint, plot = b.Plot;
            float yaw = AssetModels.YawOf(f.Forward);
            float2 rel = f.Centre - plot.Centre;
            float2 local = new float2(math.dot(rel, plot.Right), math.dot(rel, plot.Forward));
            float ground = b.GroundLevel; // local functions cannot capture the in parameter
            // Room between the footprint and the plot edge on each side: front, back, right, left.
            float front = plot.HalfSize.y - (local.y + f.HalfSize.y), back = plot.HalfSize.y + (local.y - f.HalfSize.y);
            float right = plot.HalfSize.x - (local.x + f.HalfSize.x), left = plot.HalfSize.x + (local.x - f.HalfSize.x);

            void Put(string id, float2 p, float turn)
            {
                m_Kit.Add(($"{SiteStages.KitPackage}/{id}", new Vector3(p.x, Height(map, p, ground), p.y), yaw + turn));
            }

            // Cabins stand along the front if there is room, else the back, else just outside the footprint's side.
            bool atFront = front >= 3.4f || front >= back;
            float gap = atFront ? front : back;
            float along = atFront ? f.HalfSize.y + math.max(1.6f, gap * 0.5f) : -f.HalfSize.y - math.max(1.6f, gap * 0.5f);
            float x0 = -f.HalfSize.x + 3.2f;
            for (int i = 0; i < look.Cabins; i++)
            {
                Put(SiteStages.Cabin, f.Point(new float2(x0 + i * 6.4f, along)), 90f);
            }

            Put(SiteStages.Toilet, f.Point(new float2(x0 + look.Cabins * 6.4f - 2f, along)), 0f);

            float side = math.max(right, left);
            float sx = right >= left ? f.HalfSize.x + math.max(2f, side * 0.5f) : -f.HalfSize.x - math.max(2f, side * 0.5f);
            if (look.Skip) Put(SiteStages.SkipAsset, f.Point(new float2(sx, f.HalfSize.y * 0.5f)), 0f);
            if (look.Materials)
            {
                Put(SiteStages.Bricks, f.Point(new float2(sx, -f.HalfSize.y * 0.1f)), 0f);
                Put(SiteStages.Rebar, f.Point(new float2(-sx, f.HalfSize.y * 0.4f)), 0f);
            }

            // Along the street, the lorry (9 m long) and the mobile crane (15 m) stay apart even on a narrow plot.
            float2 street = f.Point(new float2(math.max(f.HalfSize.x * 0.4f, 5.5f), f.HalfSize.y + math.max(3f, front * 0.5f)));
            if (look.MixerLorry) Put(SiteStages.MixerAsset, street, 90f);
            if (look.MobileCrane) Put(SiteStages.MobileCraneAsset, f.Point(new float2(-math.max(f.HalfSize.x * 0.5f, 8.5f), f.HalfSize.y + math.max(3.5f, front * 0.5f))), 90f);
            if (look.Excavator) Put(SiteStages.ExcavatorAsset, f.Point(new float2(-f.HalfSize.x * 0.3f, f.HalfSize.y * 0.2f)), 180f + (look.PhaseProgress * 120f % 90f));
            if (look.DemolitionExcavator) Put(SiteStages.DemolitionExcavatorAsset, f.Point(new float2(0f, f.HalfSize.y + 7f)), 180f);
        }

        void Rebuild(EntityManager em, in SimClock clock)
        {
            foreach (var list in m_Groups.Values) list.Clear();
            m_Models.Clear();
            m_Damage.Clear();
            m_Cranes.Clear();
            m_Kit.Clear();
            using NativeArray<Entity> entities = m_Buildings.ToEntityArray(Allocator.Temp);
            using NativeArray<Building> buildings = m_Buildings.ToComponentDataArray<Building>(Allocator.Temp);
            BuildingCount = buildings.Length;
            SiteCount = 0;
            TerrainMap terrain = MapSession.Current;
            Core.Disasters.CityDamage disasters = DamageView.DisastersOf(m_World);
            for (int i = 0; i < buildings.Length; i++)
            {
                Building b = buildings[i];
                SiteLook look;
                if (em.HasComponent<UnderConstruction>(entities[i]))
                {
                    look = SiteStages.Construction(b.SiteShape, em.GetComponentData<UnderConstruction>(entities[i]).Progress(clock.CalendarMs));
                }
                else if (em.HasComponent<UnderDemolition>(entities[i]))
                {
                    UnderDemolition work = em.GetComponentData<UnderDemolition>(entities[i]);
                    look = SiteStages.Demolition(b.SiteShape, work.Progress(clock.CalendarMs), work.StandingHeight);
                }
                else
                {
                    look = SiteStages.Construction(b.SiteShape, 1f);
                }

                bool site = look.Phase != SitePhase.Done || look.IsDemolition;
                if (site)
                {
                    SiteCount++;
                    AddKit(b, look, terrain);
                    if (look.TowerCrane)
                    {
                        float2 at = BuildingMeshBuilder.CraneBase(b.Footprint);
                        float reach = math.max(b.Footprint.HalfSize.x, b.Footprint.HalfSize.y) * 2f + 8f;
                        m_Cranes.Add(new CraneTop
                        {
                            Top = new Vector3(at.x, b.GroundLevel + look.CraneHeight, at.y),
                            Height = look.CraneHeight,
                            RestYaw = AssetModels.YawOf(-b.Footprint.Right),
                            Jib = math.clamp(reach, 25f, 70f),
                            Phase = (b.StyleSeed % 1000u) * 0.0063f,
                        });
                    }
                }

                // How worn it looks (issue #389): a finished building, by its condition and what its asset shows.
                WearLook wear = default;
                DamageLook damage = default;
                if (!site)
                {
                    AssetAnimation animation = b.AssetKey != 0 ? AssetCatalog.Current.Find(b.AssetKey)?.Definition.Animation : null;
                    if (em.HasComponent<BuildingCondition>(entities[i]))
                    {
                        BuildingCondition condition = em.GetComponentData<BuildingCondition>(entities[i]);
                        wear = Weathering.For(condition.ConditionPermille, condition.Abandoned, animation);
                    }

                    // Fire and flood (issue #391): scorch or a burnt-out shell, flames while it burns, the flood's mark.
                    damage = DamageView.LookOf(em, entities[i], clock.CalendarMs, animation, disasters);
                }

                long key = (ChunkKey(b.Footprint.Centre) << 6) | ((long)damage.MaterialIndex << 4) | (long)wear.Index;
                if (!m_Groups.TryGetValue(key, out var list)) m_Groups[key] = list = new List<(Building, SiteLook, FootprintOutline, int, Entity, DamageLook)>();
                // Its real outline when it is not a rectangle (issue #263), and its premises (#384).
                int premises = em.HasComponent<FirmSiteSlot>(entities[i]) ? em.GetComponentData<FirmSiteSlot>(entities[i]).Id : -1;
                list.Add((b, look, BuildingOutlines.Of(em, entities[i]), premises, entities[i], damage));
            }

            foreach (Chunk chunk in m_Chunks.Values) chunk.Used = false;
            TerrainMap map = MapSession.Current;
            foreach (var pair in m_Groups)
            {
                if (pair.Value.Count == 0) continue;
                if (!m_Chunks.TryGetValue(pair.Key, out Chunk chunk))
                {
                    m_Chunks[pair.Key] = chunk = new Chunk { Mesh = new Mesh { name = "Buildings" } };
                    chunk.Mesh.MarkDynamic();
                }

                chunk.Wear = WearLook.FromIndex((int)(pair.Key & 15));
                chunk.Fire = (FireMark)((pair.Key >> 4) & 3);
                m_Builder.Clear();
                foreach (var (building, look, outline, premises, entity, damage) in pair.Value)
                {
                    SlopeSurvey ground = BuildingPlacement.Survey(map, building.Footprint);
                    float lowest = ground.Lowest;
                    bool site = look.Phase != SitePhase.Done || look.IsDemolition;
                    if (site) m_Builder.AddSite(building, look, lowest);
                    if (!look.ShowBuilding) continue;
                    if (!damage.IsNone) m_Damage.Add(entity, building, damage, lowest);
                    if (building.AssetKey != 0 && AssetModels.TryGet(building.AssetKey, out AssetModel asset))
                    {
                        // The model stands at its ground floor level; a plinth or stepped base fills the slope below it.
                        m_Builder.AddBase(building, ground, BuildingMeshBuilder.WallSlotOf(building, m_Builder.Style, m_Builder.StyleFallbackYear));
                        float2 c = building.Footprint.Centre;
                        m_Models.Add(building.AssetKey, Matrix4x4.TRS(new Vector3(c.x, building.GroundLevel, c.y),
                            Quaternion.Euler(0f, AssetModels.YawOf(building.Footprint.Forward), 0f), Vector3.one),
                            chunk.Wear, chunk.Fire, Shutters.SiteFor(asset, premises));
                    }
                    else m_Builder.AddBuilding(building, ground, outline);
                }

                m_Builder.ToMesh(chunk.Mesh);
                chunk.Used = true;
            }

            // The site kit, when its package is loaded.
            m_KitModels.Clear();
            AssetCatalog catalog = AssetCatalog.Current;
            foreach (var (fullId, position, yaw) in m_Kit)
            {
                CatalogAsset kit = catalog?.Find(fullId);
                if (kit != null) m_KitModels.Add(kit.Key, position, yaw);
            }
        }

        static long ChunkKey(float2 p)
        {
            int2 c = (int2)math.floor(p / ChunkSize);
            return ((long)c.x << 32) ^ (uint)c.y;
        }
    }
}
