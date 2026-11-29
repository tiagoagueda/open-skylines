using System.Collections.Generic;
using System.Globalization;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Transport;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Simulation.Traffic;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Tools
{
    /// <summary>
    /// While the road tool is open, the roads close to capacity at their busiest
    /// hour are marked along their middle, orange near it and red over it, and
    /// pointing at one says when it is busiest and what to rebuild it as
    /// (issue #729, <see cref="RoadCapacity"/>). Reads the simulation only.
    /// </summary>
    public sealed partial class RoadTool
    {
        /// <summary>Seconds of real time between two looks for full roads.</summary>
        const float CapacitySeconds = 2f;

        const float CapacityHalfWidth = 1.4f, CapacityLift = 0.7f;

        struct FullRoad
        {
            public Entity Segment;
            public Bezier3 Curve;
            public float Length, HalfWidth;
            public RoadLoad Load;
            public RoadPeak Peak;

            /// <summary>The suggested preset's English name, or null.</summary>
            public string Upgrade;
        }

        readonly List<FullRoad> m_FullRoads = new List<FullRoad>();
        Mesh m_CapacityMesh;
        Material[] m_CapacityMaterials;
        float m_NextCapacityLook;

        /// <summary>Draws the marks, looking again every <see cref="CapacitySeconds"/>; nothing with the tool closed.</summary>
        void DrawCapacity()
        {
            if (m_Mode == Mode.None)
            {
                m_FullRoads.Clear();
                m_NextCapacityLook = 0f;
                return;
            }

            if (m_CapacityMesh == null)
            {
                m_CapacityMesh = new Mesh { name = "Roads near capacity" };
                m_CapacityMaterials = new[] { CityMaterials.Unlit(new Color(1f, 0.6f, 0.1f)), CityMaterials.Unlit(new Color(0.88f, 0.16f, 0.14f)) };
            }

            if (Time.unscaledTime >= m_NextCapacityLook)
            {
                m_NextCapacityLook = Time.unscaledTime + CapacitySeconds;
                LookForFullRoads();
                LayCapacityMarks();
            }

            if (m_FullRoads.Count == 0) return;
            for (int i = 0; i < m_CapacityMaterials.Length; i++)
            {
                if (m_CapacityMesh.GetSubMesh(i).indexCount == 0) continue;
                var parameters = new RenderParams(m_CapacityMaterials[i]) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
                Graphics.RenderMesh(parameters, m_CapacityMesh, i, Matrix4x4.identity);
            }
        }

        static RoadShapeFacts FactsOf(CrossSection section)
        {
            bool paved = true;
            foreach (LaneSpec lane in section.Lanes)
            {
                if (lane.Type == LaneType.Driving && (lane.Surface == Surface.Gravel || lane.Surface == Surface.Dirt)) paved = false;
            }

            return new RoadShapeFacts(section.Id, section.Class,
                section.Count(LaneType.Driving, LaneDirection.Forward), section.Count(LaneType.Driving, LaneDirection.Backward),
                section.Has(LaneType.Sidewalk), section.Has(LaneType.LightRail), section.Has(LaneType.Bus), paved, section.TotalWidth);
        }

        void LookForFullRoads()
        {
            m_FullRoads.Clear();
            World world = World.DefaultGameObjectInjectionWorld;
            TrafficByHour<Entity> hours = TrafficByHourSystem.Of(world);
            if (hours == null) return;
            EntityManager em = world.EntityManager;
            List<RoadShapeFacts> presets = null;
            var names = new Dictionary<string, string>();
            foreach (KeyValuePair<Entity, RoadDay> road in hours.Days)
            {
                Entity segment = road.Key;
                if (!em.Exists(segment) || !em.HasComponent<RoadSegment>(segment)) continue;
                CrossSection section = SegmentCrossSection.Read(em, segment);
                if (section.Network != TrackNetwork.Road || !BusStopRules.CarriesBuses(section)) continue;
                RoadSegment data = em.GetComponentData<RoadSegment>(segment);
                int lanes = 0;
                foreach (LaneSpec lane in section.Lanes)
                {
                    if (lane.Type == LaneType.Driving || lane.Type == LaneType.Bus) lanes++;
                }

                RoadPeak peak = hours.PeakOf(segment);
                RoadLoad load = RoadCapacity.LoadOf(peak, lanes, data.Length);
                if (load == RoadLoad.Fine) continue;

                if (presets == null)
                {
                    presets = new List<RoadShapeFacts>();
                    foreach (string id in RoadPresets.Ids)
                    {
                        CrossSection preset = RoadPresets.Get(id, GameSetup.Current.TrafficSides);
                        if (preset == null || preset.Network != TrackNetwork.Road) continue;
                        presets.Add(FactsOf(preset));
                        names[id] = preset.Name;
                    }
                }

                string upgrade = RoadCapacity.SuggestUpgrade(FactsOf(section), presets);
                m_FullRoads.Add(new FullRoad
                {
                    Segment = segment,
                    Curve = data.Curve,
                    Length = data.Length,
                    HalfWidth = section.HalfWidth,
                    Load = load,
                    Peak = peak,
                    Upgrade = upgrade != null && names.TryGetValue(upgrade, out string name) ? name : null,
                });
            }
        }

        void LayCapacityMarks()
        {
            var vertices = new List<Vector3>();
            var triangles = new[] { new List<int>(), new List<int>() };
            foreach (FullRoad road in m_FullRoads)
            {
                List<int> into = triangles[road.Load == RoadLoad.Over ? 1 : 0];
                int steps = math.max(1, (int)math.ceil(road.Length / 4f));
                int first = vertices.Count;
                for (int i = 0; i <= steps; i++)
                {
                    float t = i / (float)steps;
                    float3 p = road.Curve.Position(t);
                    float ground = MapSession.HasMap ? MapSession.GroundHeight(p.x, p.z) : p.y;
                    p.y = math.max(p.y, ground) + CapacityLift;
                    float3 right = road.Curve.Right(t) * CapacityHalfWidth;
                    vertices.Add((Vector3)(p - right));
                    vertices.Add((Vector3)(p + right));
                }

                for (int i = 0; i < steps; i++)
                {
                    int v = first + i * 2;
                    into.Add(v);
                    into.Add(v + 2);
                    into.Add(v + 1);
                    into.Add(v + 1);
                    into.Add(v + 2);
                    into.Add(v + 3);
                }
            }

            m_CapacityMesh.Clear();
            m_CapacityMesh.indexFormat = vertices.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
            m_CapacityMesh.SetVertices(vertices);
            m_CapacityMesh.subMeshCount = 2;
            for (int i = 0; i < 2; i++) m_CapacityMesh.SetTriangles(triangles[i], i);
            m_CapacityMesh.RecalculateBounds();
        }

        /// <summary>The hint's line about full roads: the marked one pointed at, else how many are marked; null with none.</summary>
        string CapacityLine()
        {
            if (m_Mode == Mode.None || m_FullRoads.Count == 0) return null;
            if (m_HasHover)
            {
                foreach (FullRoad road in m_FullRoads)
                {
                    float3 on = road.Curve.Position(road.Curve.ClosestT(m_Hover));
                    if (math.distance(on.xz, m_Hover.xz) > road.HalfWidth + 1f) continue;
                    string at = road.Peak.Hour.ToString("00", CultureInfo.InvariantCulture) + ":00";
                    string speed = DisplayUnits.Number(math.round(road.Peak.Share * 100f));
                    string line = road.Load == RoadLoad.Over
                        ? Translations.T("Over capacity at its busiest hour ({0}): traffic moves at {1} % of free speed.", at, speed)
                        : Translations.T("Near capacity at its busiest hour ({0}): traffic moves at {1} % of free speed.", at, speed);
                    return line + " " + (road.Upgrade != null
                        ? Translations.T("Suggested upgrade: {0}.", Translations.T(road.Upgrade))
                        : Translations.T("No road in the menu like it carries much more: add another way or public transport."));
                }
            }

            return Translations.T("Marked roads are near capacity (orange) or over it (red): {0}. Point at one for a suggested upgrade.", m_FullRoads.Count);
        }
    }
}
