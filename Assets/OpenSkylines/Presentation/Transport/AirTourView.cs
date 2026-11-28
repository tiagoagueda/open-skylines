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
    /// Draws the balloon fields and airship masts (issue #222): the field as a
    /// simple generated shape, the airship's hangar and mast as their package
    /// models (core.europe-airports; boxes until they load), and every craft in the
    /// air where <see cref="AirTourPath"/> puts it, with the package's balloon
    /// model when it is loaded (a sphere over a basket until then) and the
    /// package's 75 m airship (generated shapes until it loads), which rides
    /// at its mast, nose in the cup, while it is not flying. Reads the simulation only.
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

            foreach (SiteView view in m_Sites)
            {
                if (view.Type.Kind == AirTourKind.Airship)
                {
                    DrawHangarAndMast(view);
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

            if (type.Kind == AirTourKind.Helicopter)
            {
                // A helipad (#425): a raised square pad, a small terminal and a windsock pole.
                m_Builder.AddBoxAt(BuildingBucket, at, at.y, yaw, new float3(22f, 0.4f, 22f));
                float3 office = at + forward * (type.Length * 0.5f - 6f);
                m_Builder.AddBoxAt(BuildingBucket, office, at.y, yaw, new float3(12f, 3.2f, 6f));
                float3 sock = at - forward * (type.Length * 0.5f - 3f) - across * (type.Width * 0.5f - 3f);
                m_Builder.AddBoxAt(MastBucket, sock, at.y, yaw, new float3(0.2f, 6f, 0.2f));
                return;
            }

            // The hangar and the mast are drawn every frame (DrawHangarAndMast): their package models, or boxes until they load.
        }

        /// <summary>Hangar size (across, height, along), metres: the core.europe-airports/airship-hangar model's, for the stand-in box.</summary>
        static readonly Vector3 HangarSize = new Vector3(30f, 25f, 90f);

        /// <summary>Height of a moored airship's nose, at the mast's head (the airship-mast model's nose cup), metres.</summary>
        const float MastHeadHeight = 12f;

        /// <summary>The hangar's middle: at the far end of the site, its door (the model's -Z) towards the field and the mast.</summary>
        static float3 HangarPosition(AirTourType type, in AirTourSite site)
        {
            float3 forward = new float3(math.sin(site.Heading), 0f, math.cos(site.Heading));
            return site.Position + forward * (type.Length * 0.5f - 50f);
        }

        /// <summary>The mast's foot: out on the field in front of the hangar door, with room behind it for the moored airship to swing.</summary>
        static float3 MastPosition(AirTourType type, in AirTourSite site)
        {
            float3 forward = new float3(math.sin(site.Heading), 0f, math.cos(site.Heading));
            return site.Position - forward * (type.Length * 0.5f - 85f);
        }

        void DrawHangarAndMast(SiteView view)
        {
            float yaw = view.Site.Heading;
            float3 hangar = HangarPosition(view.Type, view.Site);
            float3 mast = MastPosition(view.Type, view.Site);
            DrawModelOrBox(view.Type.HangarAsset, new Vector3(hangar.x, hangar.y, hangar.z), yaw, HangarSize, m_Materials[BuildingBucket]);
            // The mast's nose cup (the model's +Z) faces the moored airship, which lies away from the hangar.
            DrawModelOrBox(view.Type.MastAsset, new Vector3(mast.x, mast.y, mast.z), yaw + math.PI, new Vector3(2.4f, MastHeadHeight + 1.8f, 2.4f), m_Materials[MastBucket]);
        }

        void DrawModelOrBox(string asset, Vector3 foot, float yaw, Vector3 size, Material material)
        {
            Quaternion turn = Quaternion.Euler(0f, math.degrees(yaw), 0f);
            if (asset != null && AssetModels.TryGet(asset, out AssetModel model)
                && AssetModels.Draw(model.Asset.Key, Matrix4x4.TRS(foot, turn, Vector3.one)))
            {
                return;
            }

            // Until the model is loaded, or without one: a box of its size.
            Graphics.RenderMesh(new RenderParams(material), m_Cube, 0, Matrix4x4.TRS(foot + new Vector3(0f, size.y * 0.5f, 0f), turn, size));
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
                        airshipUp = view.Type.Kind == AirTourKind.Airship;
                        // An airship's envelope is drawn about its middle, 14 m above its gondola; a helicopter (#425) by its skids.
                        DrawAirship(view.Type, position + new Vector3(0f, view.Type.Kind == AirTourKind.Airship ? 14f : 0f, 0f), yaw);
                    }
                }

                if (view.Type.Kind == AirTourKind.Airship && !airshipUp)
                {
                    // Moored: nose in the mast's cup, the envelope away from the hangar.
                    float3 mast = MastPosition(view.Type, view.Site);
                    float3 forward = new float3(math.sin(view.Site.Heading), 0f, math.cos(view.Site.Heading));
                    float3 centre = mast - forward * 38f;
                    DrawAirship(view.Type, new Vector3(centre.x, mast.y + MastHeadHeight, centre.z), view.Site.Heading);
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

        /// <summary>Height of the airship model's envelope centre above its origin (the ground under its landing wheel).</summary>
        const float AirshipEnvelopeCentre = 10.3f;

        void DrawAirship(AirTourType type, Vector3 centre, float yaw)
        {
            Quaternion turn = Quaternion.Euler(0f, math.degrees(yaw), 0f);
            if (type.VehicleAsset != null && AssetModels.TryGet(type.VehicleAsset, out AssetModel model)
                && AssetModels.Draw(model.Asset.Key, Matrix4x4.TRS(centre - new Vector3(0f, AirshipEnvelopeCentre, 0f), turn, Vector3.one)))
            {
                return;
            }

            // Until the model is loaded, or without one: an envelope, a gondola and tail fins.
            Graphics.RenderMesh(new RenderParams(m_Airship), m_Sphere, 0, Matrix4x4.TRS(centre, turn, new Vector3(14f, 14f, 75f)));
            Graphics.RenderMesh(new RenderParams(m_Gondola), m_Cube, 0, Matrix4x4.TRS(centre + turn * new Vector3(0f, -7.8f, 8f), turn, new Vector3(3f, 2.4f, 12f)));
            // The tail fins.
            Graphics.RenderMesh(new RenderParams(m_Airship), m_Cube, 0, Matrix4x4.TRS(centre + turn * new Vector3(0f, 0f, -32f), turn, new Vector3(16f, 0.4f, 8f)));
            Graphics.RenderMesh(new RenderParams(m_Airship), m_Cube, 0, Matrix4x4.TRS(centre + turn * new Vector3(0f, 0f, -32f), turn, new Vector3(0.4f, 16f, 8f)));
        }
    }
}
