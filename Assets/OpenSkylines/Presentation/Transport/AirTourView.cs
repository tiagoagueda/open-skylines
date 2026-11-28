using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transit;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Utilities;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Transport
{
    /// <summary>
    /// Draws the balloon fields and airship masts (issue #222): the field or
    /// the hangar and mast as simple generated shapes, and every craft in the
    /// air where <see cref="AirTourPath"/> puts it, with the package's balloon
    /// model when it is loaded (a sphere over a basket until then) and a
    /// generated airship (75 m long, as a Zeppelin NT), which rides at its
    /// mast while it is not flying. Reads the simulation only.
    /// </summary>
    public sealed class AirTourView : MonoBehaviour
    {
        const int GroundBucket = 0, BuildingBucket = 1, MastBucket = 2;

        sealed class SiteView
        {
            public Entity Entity;
            public AirTourSite Site;
            public AirTourType Type;
        }

        readonly List<SiteView> m_Sites = new List<SiteView>();
        readonly UtilityMeshBuilder m_Builder = new UtilityMeshBuilder(3);
        Mesh m_Mesh, m_Cube, m_Sphere;
        Material[] m_Materials;
        Material m_Envelope, m_Basket, m_Airship, m_Gondola;
        uint m_Version = uint.MaxValue;
        World m_World;

        void Awake()
        {
            m_Mesh = new Mesh { name = "Balloon fields and airship masts" };
            m_Cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            m_Sphere = Resources.GetBuiltinResource<Mesh>("Sphere.fbx");
            m_Materials = new[]
            {
                CityMaterials.Lit(new Color(0.42f, 0.55f, 0.33f)),
                CityMaterials.Lit(new Color(0.80f, 0.80f, 0.78f), 0.3f),
                CityMaterials.Lit(new Color(0.55f, 0.20f, 0.18f), 0.3f),
            };
            m_Envelope = CityMaterials.Lit(new Color(0.85f, 0.22f, 0.18f), 0.3f);
            m_Basket = CityMaterials.Lit(new Color(0.55f, 0.40f, 0.22f));
            m_Airship = CityMaterials.Lit(new Color(0.92f, 0.92f, 0.90f), 0.5f);
            m_Gondola = CityMaterials.Lit(new Color(0.25f, 0.28f, 0.32f), 0.4f);
        }

        void OnDestroy() => Destroy(m_Mesh);

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return;
            }

            EntityManager em = world.EntityManager;
            uint version = AirTourEditor.Version(em);
            if (version != m_Version || world != m_World)
            {
                m_Version = version;
                m_World = world;
                Rebuild(em);
            }

            if (m_Sites.Count == 0)
            {
                return;
            }

            for (int i = 0; i < m_Builder.Buckets; i++)
            {
                if (m_Mesh.subMeshCount > i && m_Mesh.GetSubMesh(i).indexCount > 0)
                {
                    Graphics.RenderMesh(new RenderParams(m_Materials[i]), m_Mesh, i, Matrix4x4.identity);
                }
            }

            DrawCraft(em);
        }

        void Rebuild(EntityManager em)
        {
            m_Sites.Clear();
            m_Builder.Clear();
            foreach ((Entity e, AirTourSite site) in AirTourEditor.Sites(em))
            {
                AirTourType type = AirTourCatalog.Type(site.TypeId);
                if (type == null)
                {
                    continue;
                }

                m_Sites.Add(new SiteView { Entity = e, Site = site, Type = type });
                AddSite(type, site);
            }

            m_Builder.ToMesh(m_Mesh);
        }

        void AddSite(AirTourType type, in AirTourSite site)
        {
            float3 at = site.Position;
            float yaw = site.Heading;
            float3 forward = new float3(math.sin(yaw), 0f, math.cos(yaw));
            float3 across = new float3(forward.z, 0f, -forward.x);
            m_Builder.AddBoxAt(GroundBucket, at, at.y - 0.4f, yaw, new float3(type.Width, 0.6f, type.Length));
            if (type.Kind == AirTourKind.Balloon)
            {
                // A hut for the crews and a windsock pole at the edge of the meadow.
                float3 hut = at + forward * (type.Length * 0.5f - 8f) + across * (type.Width * 0.5f - 8f);
                m_Builder.AddBoxAt(BuildingBucket, hut, at.y, yaw, new float3(8f, 3.2f, 5f));
                float3 pole = at - forward * (type.Length * 0.5f - 4f) - across * (type.Width * 0.5f - 4f);
                m_Builder.AddBoxAt(MastBucket, pole, at.y, yaw, new float3(0.25f, 7f, 0.25f));
                return;
            }

            // The hangar at one end, the mast in front of it.
            float3 hangar = at + forward * (type.Length * 0.5f - 45f);
            m_Builder.AddBoxAt(BuildingBucket, hangar, at.y, yaw, new float3(40f, 26f, 85f));
            m_Builder.AddBoxAt(MastBucket, MastPosition(type, site), at.y, yaw, new float3(2.4f, 14f, 2.4f));
        }

        static float3 MastPosition(AirTourType type, in AirTourSite site)
        {
            float3 forward = new float3(math.sin(site.Heading), 0f, math.cos(site.Heading));
            return site.Position - forward * (type.Length * 0.5f - 50f);
        }

        void DrawCraft(EntityManager em)
        {
            using EntityQuery query = em.CreateEntityQuery(typeof(SimClock));
            if (!query.TryGetSingleton(out SimClock clock))
            {
                return;
            }

            double seconds = clock.MovementSeconds;
            foreach (SiteView view in m_Sites)
            {
                if (!em.Exists(view.Entity))
                {
                    continue;
                }

                bool airshipUp = false;
                foreach (AirTourFlight f in AirTourEditor.Flights(em, view.Entity))
                {
                    if (!f.Airborne(view.Type, clock.CalendarMs))
                    {
                        continue;
                    }

                    float3 origin = view.Type.Kind == AirTourKind.Airship ? MastPosition(view.Type, view.Site) : view.Site.Position;
                    AirTourPath.At(view.Type, f, origin.x, origin.z, clock.CalendarMs, seconds, out float x, out float height, out float z, out float yaw);
                    float share = view.Type.CruiseAltitude > 0f ? height / view.Type.CruiseAltitude : 0f;
                    float ground = MapSession.HasMap ? MapSession.GroundHeight(x, z) : origin.y;
                    float y = math.max(math.lerp(ground, origin.y, math.saturate(share)) + height, ground + math.min(height, 30f));
                    var position = new Vector3(x, y, z);
                    if (view.Type.Kind == AirTourKind.Balloon)
                    {
                        DrawBalloon(view.Type, position, yaw);
                    }
                    else
                    {
                        airshipUp = true;
                        DrawAirship(position + new Vector3(0f, 14f, 0f), yaw);
                    }
                }

                if (view.Type.Kind == AirTourKind.Airship && !airshipUp)
                {
                    // Moored: nose to the mast's head, tail downwind of it.
                    float3 mast = MastPosition(view.Type, view.Site);
                    float3 forward = new float3(math.sin(view.Site.Heading), 0f, math.cos(view.Site.Heading));
                    float3 centre = mast + forward * 38f;
                    DrawAirship(new Vector3(centre.x, mast.y + 12f, centre.z), view.Site.Heading + math.PI);
                }
            }
        }

        void DrawBalloon(AirTourType type, Vector3 position, float yaw)
        {
            Quaternion turn = Quaternion.Euler(0f, math.degrees(yaw), 0f);
            if (type.VehicleAsset != null && AssetModels.TryGet(type.VehicleAsset, out AssetModel model)
                && AssetModels.Draw(model.Asset.Key, Matrix4x4.TRS(position, turn, Vector3.one)))
            {
                return;
            }

            // Until the model is loaded: an envelope over a basket.
            Graphics.RenderMesh(new RenderParams(m_Envelope), m_Sphere, 0, Matrix4x4.TRS(position + new Vector3(0f, 16f, 0f), turn, new Vector3(16f, 18f, 16f)));
            Graphics.RenderMesh(new RenderParams(m_Basket), m_Cube, 0, Matrix4x4.TRS(position + new Vector3(0f, 0.6f, 0f), turn, new Vector3(1.8f, 1.2f, 1.8f)));
        }

        void DrawAirship(Vector3 centre, float yaw)
        {
            Quaternion turn = Quaternion.Euler(0f, math.degrees(yaw), 0f);
            Graphics.RenderMesh(new RenderParams(m_Airship), m_Sphere, 0, Matrix4x4.TRS(centre, turn, new Vector3(14f, 14f, 75f)));
            Graphics.RenderMesh(new RenderParams(m_Gondola), m_Cube, 0, Matrix4x4.TRS(centre + turn * new Vector3(0f, -7.8f, 8f), turn, new Vector3(3f, 2.4f, 12f)));
            // The tail fins.
            Graphics.RenderMesh(new RenderParams(m_Airship), m_Cube, 0, Matrix4x4.TRS(centre + turn * new Vector3(0f, 0f, -32f), turn, new Vector3(16f, 0.4f, 8f)));
            Graphics.RenderMesh(new RenderParams(m_Airship), m_Cube, 0, Matrix4x4.TRS(centre + turn * new Vector3(0f, 0f, -32f), turn, new Vector3(0.4f, 16f, 8f)));
        }
    }
}
