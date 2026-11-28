using System.Collections.Generic;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Transport;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Transport
{
    /// <summary>
    /// Draws car parks, bus depots and stops with their models from the
    /// starter pack (<see cref="AssetModels"/>; a box until a model has
    /// loaded, or where it cannot be), and the cars parked
    /// on the kerbs and in surface car parks: the catalog's car models
    /// (<see cref="Traffic.TrafficPresenter.ModelsFor"/>, as the traffic draws), one
    /// picked for each bay so it keeps its look, a box while none is loaded.
    /// Reads the simulation only.
    /// </summary>
    public sealed class TransportView : MonoBehaviour
    {
        const int Batch = 1023;

        static readonly Color ParkedColor = new(0.55f, 0.58f, 0.62f);
        static readonly Color FallbackColor = new(0.6f, 0.6f, 0.62f);

        readonly List<(Vector3 position, float yaw, string type, float platformEdge)> m_Facilities = new();

        /// <summary>Which of <see cref="m_Facilities"/> are stops beside tram track, drawn as <see cref="TramStopModel"/>.</summary>
        readonly HashSet<int> m_TramStops = new();

        /// <summary>
        /// The tram stop's platform with its shelter (#436), drawn for a stop
        /// beside tram track; the taxi rank's shelter and sign, on the pavement
        /// at each taxi rank's kerb (#436, <see cref="Core.Transit.TaxiRank"/>).
        /// </summary>
        public const string TramStopModel = "core.europe-transit/tram-stop", TaxiRankModel = "core.europe-transit/taxi-rank";

        /// <summary>How far along the rank's kerb from its first bay the shelter stands, and how far from the kerb lane's middle when no pavement is known, metres.</summary>
        const float RankAlong = 2f, RankAside = 2.6f;
        readonly List<Matrix4x4> m_Parked = new();
        readonly Matrix4x4[] m_Buffer = new Matrix4x4[Batch];
        Mesh m_Cube;
        uint m_Version = uint.MaxValue;

        /// <summary>The car models parked cars are drawn as, for <see cref="m_CarsFor"/> and <see cref="m_CarsSide"/>.</summary>
        CatalogAsset[] m_CarModels = System.Array.Empty<CatalogAsset>();
        int m_CarsFor = -1;
        Core.Setup.TrafficSide m_CarsSide;

        void Awake()
        {
            m_Cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
        }

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return;
            }

            EntityManager em = world.EntityManager;
            uint version = TransportEditor.Version(em);
            if (version != m_Version)
            {
                m_Version = version;
                m_Facilities.Clear();
                m_TramStops.Clear();
                foreach ((Entity e, TransportFacility f) in TransportEditor.Facilities(em))
                {
                    // A station's platforms stand either side of the railway it faces: how far each edge is from its middle.
                    TransportFacilityType type = TransportCatalog.Type(f.Type.ToString());
                    if (type != null && type.IsUndergroundStation)
                    {
                        // Underground (issue #203): only its stair heads show at street level; the box is in the underground view.
                        if (em.HasBuffer<Simulation.Underground.StationEntrance>(e))
                        {
                            foreach (Simulation.Underground.StationEntrance x in em.GetBuffer<Simulation.Underground.StationEntrance>(e, true))
                            {
                                m_Facilities.Add((x.Position, math.degrees(x.Yaw), f.Type.ToString(), -1f));
                            }
                        }

                        continue;
                    }

                    float edge = -1f;
                    if (type != null && type.PlatformMetres > 0f)
                    {
                        Entity rail = Simulation.Roads.RoadNetworkEditor.FindSegment(em, f.Position, 60f, out _, Core.Roads.Lanes.TrackNetwork.Rail);
                        if (rail != Entity.Null) edge = Core.Roads.Lanes.RailSections.PlatformEdge(Core.Roads.SegmentCrossSection.Read(em, rail));
                    }

                    m_Facilities.Add((f.Position, math.degrees(f.Yaw), f.Type.ToString(), edge));
                    // A stop beside tram track is a tram stop: drawn as one (#436).
                    if (type != null && type.Kind == TransportFacilityKind.BusStop && !type.OffStreet && TransportEditor.BesideTramTrack(em, e))
                    {
                        m_TramStops.Add(m_Facilities.Count - 1);
                    }
                }
            }

            for (int i = 0; i < m_Facilities.Count; i++)
            {
                (Vector3 position, float yaw, string typeId, float edge) = m_Facilities[i];
                if (m_TramStops.Contains(i) && AssetModels.Draw(TramStopModel, position, yaw)) continue;
                TransportFacilityType type = TransportCatalog.Type(typeId);
                if (type != null && type.PlatformMetres > 0f && !type.IsUndergroundStation)
                {
                    // The platform in front of the building, and (on a railway with tracks each way) its twin across the line.
                    float near = type.Depth * 0.5f + TransportFacilityType.PlatformGap + TransportFacilityType.PlatformWidth * 0.5f;
                    DrawPlatform(position, yaw, type, near);
                    if (edge > 0f) DrawPlatform(position, yaw, type, near + TransportFacilityType.PlatformWidth + 2f * edge);
                }

                DrawFacility(position, yaw, type);
            }

            DrawParked(TransportSystem.Of(world), em);
        }

        public const string PlatformModel = "core.europe-transit/rail-platform", CanopyModel = "core.europe-transit/platform-canopy";

        /// <summary>
        /// A rail station's platform: 20 m sections along the building's front
        /// (between it and the track), its whole length, with a canopy over the
        /// middle third.
        /// </summary>
        static void DrawPlatform(Vector3 position, float yaw, TransportFacilityType type, float z)
        {
            const float section = 20f;
            int sections = Mathf.Max(1, Mathf.CeilToInt(type.PlatformMetres / section));
            Quaternion turn = Quaternion.Euler(0f, yaw, 0f);
            for (int i = 0; i < sections; i++)
            {
                float x = (i + 0.5f) * section - sections * section * 0.5f;
                Vector3 at = position + turn * new Vector3(x, 0f, z);
                at.y = MapSession.GroundHeight(at.x, at.z);
                AssetModels.Draw(PlatformModel, at, yaw);
                if (i >= sections / 3 && i < sections - sections / 3)
                {
                    AssetModels.Draw(CanopyModel, at, yaw);
                }
            }
        }

        void DrawFacility(Vector3 position, float yaw, TransportFacilityType type)
        {

            if (type == null || AssetModels.Draw(type.AssetId, position, yaw))
            {
                return;
            }

            float height = type.Kind == TransportFacilityKind.BusStop ? 2.5f : type.IsUnderground ? 0.2f : 6f;
            Matrix4x4 box = Matrix4x4.TRS(position, Quaternion.Euler(0f, yaw, 0f), Vector3.one)
                            * Matrix4x4.TRS(new Vector3(0f, height * 0.5f, 0f), Quaternion.identity, new Vector3(type.Width, height, type.Depth));
            Graphics.RenderMesh(new RenderParams(CityMaterials.Lit(FallbackColor)), m_Cube, 0, box);
        }

        /// <summary>
        /// One parked car standing on the ground at <paramref name="ground"/>, facing <paramref name="heading"/>:
        /// a car model picked from its place and bay (so it keeps its look while it stays), or a box
        /// of <paramref name="size"/> while none is loaded.
        /// </summary>
        void DrawCar(long placeKey, int bay, Vector3 ground, Quaternion heading, Vector3 size)
        {
            if (m_CarModels.Length > 0)
            {
                uint pick = math.hash(new int3((int)placeKey, (int)(placeKey >> 32), bay));
                CatalogAsset model = m_CarModels[(int)(pick % (uint)m_CarModels.Length)];
                if (AssetModels.Draw(model.Key, ground, heading.eulerAngles.y))
                {
                    return;
                }
            }

            m_Parked.Add(Matrix4x4.TRS(ground + Vector3.up * (size.y * 0.5f), heading, size));
        }

        /// <summary>The private cars' models, as the traffic picks them (fitting the road traffic side), again when the catalog or the side changes.</summary>
        void RefreshCarModels()
        {
            Core.Setup.TrafficSide side = Core.Setup.GameSetup.Current?.TrafficSides.Road ?? Core.Setup.TrafficSide.Right;
            if (m_CarsFor == AssetCatalog.Generation && m_CarsSide == side) return;
            m_CarModels = Traffic.TrafficPresenter.ModelsFor(Simulation.Traffic.AgentProfile.Car);
            m_CarsFor = AssetCatalog.Generation;
            m_CarsSide = side;
        }

        /// <summary>
        /// A taxi rank's shelter and sign on the pavement by its first bay,
        /// facing the kerb: on the walkway the rank is reached by, else beside
        /// the kerb lane on the kerb's side of the traffic.
        /// </summary>
        static void DrawTaxiRank(ParkingPlace place, TrafficNetwork network)
        {
            if (place.KerbLane < 0 || place.KerbLane >= network.Lanes.Count) return;
            Polyline kerb = network.Lanes[place.KerbLane].Path;
            float d = math.clamp(place.KerbStart + RankAlong, 0f, kerb.Length);
            float3 bay = kerb.PointAt(d);
            float3 ahead = kerb.DirectionAt(d);
            float3 at;
            if (place.WalkLane >= 0 && place.WalkLane < network.Lanes.Count && network.Lanes[place.WalkLane].IsWalkway)
            {
                Polyline walk = network.Lanes[place.WalkLane].Path;
                at = walk.PointAt(math.clamp(place.WalkDistance, 0f, walk.Length));
            }
            else
            {
                bool leftHand = Core.Setup.GameSetup.Current?.TrafficSides.Road == Core.Setup.TrafficSide.Left;
                float3 right = math.normalizesafe(new float3(ahead.z, 0f, -ahead.x));
                at = bay + right * (leftHand ? -RankAside : RankAside);
            }

            float3 toKerb = bay - at;
            if (math.lengthsq(toKerb.xz) < 1e-4f) return;
            at.y = MapSession.GroundHeight(at.x, at.z);
            AssetModels.Draw(TaxiRankModel, at, AssetModels.YawOf(math.normalize(toKerb.xz)));
        }

        void DrawParked(TransportSystem system, EntityManager em)
        {
            ParkingTraffic parking = system?.Parking;
            TrafficNetwork network = parking?.Traffic?.Network;
            if (network == null)
            {
                return;
            }

            m_Parked.Clear();
            RefreshCarModels();
            var size = new Vector3(1.8f, 1.5f, 4.5f);
            foreach (ParkingPlace place in parking.Supply.Places)
            {
                if (place.Use == BayUse.Taxi && place.Kind == ParkingPlaceKind.Kerb && place.Capacity > 0)
                {
                    DrawTaxiRank(place, network);
                }

                if (place.Parked == 0)
                {
                    continue;
                }

                if (place.Kind == ParkingPlaceKind.Kerb && place.KerbLane >= 0 && place.KerbLane < network.Lanes.Count)
                {
                    Polyline path = network.Lanes[place.KerbLane].Path;
                    for (int i = 0; i < place.Parked; i++)
                    {
                        float d = math.min(place.KerbStart + (i + 0.5f) * place.BayMetres, path.Length);
                        float3 p = path.PointAt(d);
                        float3 ahead = path.PointAt(math.min(d + 1f, path.Length)) - path.PointAt(math.max(d - 1f, 0f));
                        p.y = MapSession.GroundHeight(p.x, p.z);
                        var heading = Quaternion.LookRotation(new Vector3(ahead.x, 0f, ahead.z).normalized + new Vector3(0f, 0f, 1e-4f)) *
                            Quaternion.Euler(0f, place.BayAngle, 0f);
                        DrawCar(place.Key, i, p, heading, size);
                    }
                }
            }

            // Cars in surface car parks fill the bays from the entrance back.
            foreach ((Entity e, TransportFacility f) in TransportEditor.Facilities(em))
            {
                TransportFacilityType type = TransportCatalog.Type(f.Type.ToString());
                if (type == null || type.Kind != TransportFacilityKind.SurfaceParking)
                {
                    continue;
                }

                ParkingPlace place = parking.Supply.ByKey((long)Core.Saving.PersistentIds.Of(em, e));
                if (place == null)
                {
                    continue;
                }

                int rows = type.SpacesPerLevel / 2;
                var rotation = Quaternion.Euler(0f, math.degrees(f.Yaw), 0f);
                for (int i = 0; i < place.Parked; i++)
                {
                    int side = i % 2 == 0 ? 1 : -1;
                    int bay = rows - 1 - i / 2;
                    var local = new Vector3(side * 5.5f, 0f, -type.Depth * 0.5f + 1f + (bay + 0.5f) * 2.5f);
                    Vector3 world = (Vector3)f.Position + rotation * local;
                    DrawCar(place.Key, i, world, rotation * Quaternion.Euler(0f, 90f * side, 0f), size);
                }
            }

            var parameters = new RenderParams(CityMaterials.Lit(ParkedColor)) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On, receiveShadows = true };
            for (int start = 0; start < m_Parked.Count; start += Batch)
            {
                int count = Mathf.Min(Batch, m_Parked.Count - start);
                m_Parked.CopyTo(start, m_Buffer, 0, count);
                parameters.worldBounds = Rendering.InstanceBounds.Of(m_Cube, m_Buffer, 0, count);
                GraphicsGuard.RenderMeshInstanced(parameters, m_Cube, 0, m_Buffer, count);
            }
        }
    }
}
