using System.Collections.Generic;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Utilities;
using OpenSkylines.Simulation.Roads;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using NVector3 = System.Numerics.Vector3;

namespace OpenSkylines.Presentation.Roads
{
    /// <summary>
    /// The wires over streets that carry them (<see cref="CrossSection.Overhead"/>):
    /// tram contact wires over each tram track and twin trolleybus wires over
    /// the kerbside lane each way, hung from span wires between pairs of masts
    /// on the pavements. The wires sag a little between masts, and where the
    /// street rises between two mast pairs so far that a wire would come
    /// nearer than <see cref="OverheadSpans.TractionClearance"/> to the
    /// carriageway, another pair is put up where it comes closest. Display
    /// only; rebuilt when the roads or the ground change.
    /// </summary>
    public sealed class OverheadWirePresenter : MonoBehaviour
    {
        /// <summary>Usual distance between mast pairs along a street, metres.</summary>
        public const float MastSpacing = 30f;

        /// <summary>Heights above the carriageway, metres: tram contact wire, trolleybus wires, the span wire across, the masts.</summary>
        public const float TramWireHeight = 6.0f, TrolleyWireHeight = 5.8f, SpanWireHeight = 7.0f, MastHeight = 8.5f;

        /// <summary>
        /// How far a tram contact wire is pulled to either side of the track's
        /// centre at each mast, alternately, metres: the zigzag (stagger) that
        /// sweeps the wire across the pantograph's carbon strip so it wears
        /// evenly. Trolleybus wires run straight: their shoes slide along them.
        /// </summary>
        public const float TramStagger = 0.2f;

        /// <summary>Railway catenary: contact wire and messenger above the rail, and the contact wire's zigzag either side, metres.</summary>
        public const float RailContactHeight = 5.5f, RailMessengerHeight = 6.7f, RailStagger = 0.3f;

        /// <summary>Half the gap between the two trolleybus wires (positive and negative feed), metres.</summary>
        public const float TrolleyWireHalfGap = 0.3f;

        /// <summary>How far outside the kerb a mast stands, metres.</summary>
        const float MastFromKerb = 0.6f;

        /// <summary>
        /// The mast model (core.europe-catenary): its +Z faces the street, the
        /// mast stands 0.125 m behind the model's origin and the span wire's
        /// eye is 0.6 m in front of the mast at <see cref="SpanWireHeight"/>.
        /// Plain boxes when the pack is missing.
        /// </summary>
        const string MastModel = "core.europe-catenary/trolleybus-span-pole";

        /// <summary>A railway's masts: an H-beam beside each track, its cantilever reaching <see cref="CantileverReach"/> over to the wires.</summary>
        const string RailMastModel = "core.europe-catenary/rail-cantilever-mast";
        const float CantileverReach = 3f;
        const float MastBehindOrigin = 0.125f, EyeBeforeMast = 0.6f;

        const int Wire = 0, Mast = 1, Buckets = 2;
        const int WirePieces = 4;
        const int MaxAddedMasts = 16;

        readonly UtilityMeshBuilder m_Builder = new UtilityMeshBuilder(Buckets);
        Mesh m_Mesh;
        Material m_WireMaterial;
        Material m_MastMaterial;
        uint m_BuiltVersion = uint.MaxValue;
        uint m_BuiltTerrain = uint.MaxValue;
        int m_BuiltCatalog = -1;
        uint m_MastKey;
        uint m_RailMastKey;
        readonly List<(Vector3 position, float yaw)> m_Masts = new List<(Vector3, float)>();
        readonly List<(Vector3 position, float yaw)> m_RailMasts = new List<(Vector3, float)>();

        void Awake()
        {
            m_Mesh = new Mesh { name = "Overhead wires" };
            m_Mesh.MarkDynamic();
            m_WireMaterial = CityMaterials.Lit(new Color(0.16f, 0.16f, 0.17f));
            m_MastMaterial = CityMaterials.Lit(new Color(0.42f, 0.45f, 0.46f));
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
            uint version = RoadNetworkEditor.GetVersion(em);
            uint terrain = MapSession.Current?.DeltaRevision ?? 0;
            if (version != m_BuiltVersion || terrain != m_BuiltTerrain || AssetCatalog.Generation != m_BuiltCatalog)
            {
                m_BuiltVersion = version;
                m_BuiltTerrain = terrain;
                m_BuiltCatalog = AssetCatalog.Generation;
                Rebuild(em);
            }

            foreach ((Vector3 position, float yaw) in m_Masts)
            {
                AssetModels.Draw(m_MastKey, position, yaw);
            }

            foreach ((Vector3 position, float yaw) in m_RailMasts)
            {
                AssetModels.Draw(m_RailMastKey, position, yaw);
            }

            if (m_Mesh.subMeshCount < Buckets) return;
            if (m_Mesh.GetSubMesh(Wire).indexCount > 0) Graphics.RenderMesh(new RenderParams(m_WireMaterial), m_Mesh, Wire, Matrix4x4.identity);
            if (m_Mesh.GetSubMesh(Mast).indexCount > 0) Graphics.RenderMesh(new RenderParams(m_MastMaterial), m_Mesh, Mast, Matrix4x4.identity);
        }

        void Rebuild(EntityManager em)
        {
            m_Builder.Clear();
            m_Masts.Clear();
            m_RailMasts.Clear();
            CatalogAsset mast = AssetCatalog.Current?.Find(MastModel);
            m_MastKey = mast?.Key ?? 0;
            m_RailMastKey = AssetCatalog.Current?.Find(RailMastModel)?.Key ?? 0;
            using EntityQuery query = em.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadSegment> segments = query.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                CrossSection section = SegmentCrossSection.Read(em, entities[i]);
                if (section == null || section.Overhead == OverheadWires.None)
                {
                    continue;
                }

                AddStreet(segments[i].TrimmedCurve, section);
            }

            m_Builder.ToMesh(m_Mesh);
        }

        /// <summary>The wires of one street: which lines run where across it, then masts, span wires and the wires between them.</summary>
        void AddStreet(in Bezier3 curve, CrossSection section)
        {
            var lines = WireLines(section);
            if (lines.Count == 0)
            {
                return;
            }

            List<float> stations = Stations(curve, lines);
            if (section.Network == TrackNetwork.Rail)
            {
                AddRailMasts(curve, section, stations);
            }

            float2 kerbs = section.CarriagewayEdges();
            float left = kerbs.x - MastFromKerb, right = kerbs.y + MastFromKerb;
            foreach (float t in stations)
            {
                if (section.Network == TrackNetwork.Rail) break; // A railway hangs its wires from its own masts, no span wires.
                float3 centre = curve.Position(t);
                float3 across = curve.Right(t);
                float yaw = math.atan2(across.z, -across.x);
                float3 a = centre + across * left, b = centre + across * right;
                AddMast(a, across, centre.y, yaw);
                AddMast(b, -across, centre.y, yaw);
                float3 eyeA = a + across * (m_MastKey != 0 ? EyeBeforeMast : 0f), eyeB = b - across * (m_MastKey != 0 ? EyeBeforeMast : 0f);
                m_Builder.AddSpan(Wire, eyeA + new float3(0f, SpanWireHeight, 0f), eyeB + new float3(0f, SpanWireHeight, 0f), 0.02f, true);
            }

            foreach ((float offset, float height, float stagger) in lines)
            {
                for (int k = 1; k < stations.Count; k++)
                {
                    // Pulled alternately to either side at each mast (the zigzag), straight between.
                    float before = offset + (k % 2 == 0 ? stagger : -stagger), after = offset + (k % 2 == 0 ? -stagger : stagger);
                    NVector3 from = N(curve.Position(stations[k - 1]) + curve.Right(stations[k - 1]) * before + new float3(0f, height, 0f));
                    NVector3 to = N(curve.Position(stations[k]) + curve.Right(stations[k]) * after + new float3(0f, height, 0f));
                    float3 previous = F(from);
                    for (int p = 1; p <= WirePieces; p++)
                    {
                        float3 next = F(OverheadSpans.WireAt(from, to, p / (float)WirePieces, OverheadSpans.TractionTautness));
                        m_Builder.AddSpan(Wire, previous, next, 0.02f, true);
                        previous = next;
                    }
                }
            }
        }

        /// <summary>
        /// A railway's masts at each station: one beside every track, on the
        /// outside of the formation (the right of a single track), its
        /// cantilever reaching back over the track to the wires.
        /// </summary>
        void AddRailMasts(in Bezier3 curve, CrossSection section, List<float> stations)
        {
            foreach (float t in stations)
            {
                float3 centre = curve.Position(t);
                float3 across = curve.Right(t);
                for (int i = 0; i < section.Lanes.Count; i++)
                {
                    if (section.Lanes[i].Type != LaneType.Rail) continue;
                    float offset = section.LaneOffset(i);
                    float side = offset >= 0f ? 1f : -1f;
                    float3 foot = centre + across * (offset + side * CantileverReach);
                    float3 toward = -across * side;
                    if (m_RailMastKey != 0)
                    {
                        m_RailMasts.Add((new Vector3(foot.x, centre.y, foot.z), AssetModels.YawOf(toward.xz)));
                    }
                    else
                    {
                        m_Builder.AddBoxAt(Mast, foot, centre.y, math.atan2(across.z, -across.x), new float3(0.3f, MastHeight, 0.3f));
                    }
                }
            }
        }

        /// <summary>A mast at the foot <paramref name="foot"/>, its arm facing the street along <paramref name="towardStreet"/>.</summary>
        void AddMast(float3 foot, float3 towardStreet, float baseY, float boxYaw)
        {
            if (m_MastKey != 0)
            {
                float3 origin = foot + towardStreet * MastBehindOrigin;
                m_Masts.Add((new Vector3(origin.x, baseY, origin.z), AssetModels.YawOf(towardStreet.xz)));
            }
            else
            {
                m_Builder.AddBoxAt(Mast, foot, baseY, boxYaw, new float3(0.28f, MastHeight, 0.28f));
            }
        }

        /// <summary>
        /// The wires across a street, as (offset from the centre line, height, zigzag either side):
        /// a contact wire over each tram track; a pair over the kerbside
        /// driving or bus lane each way for trolleybuses.
        /// </summary>
        static List<(float offset, float height, float stagger)> WireLines(CrossSection section)
        {
            var lines = new List<(float, float, float)>();
            if ((section.Overhead & OverheadWires.TramCatenary) != 0)
            {
                for (int i = 0; i < section.Lanes.Count; i++)
                {
                    if (section.Lanes[i].Type == LaneType.LightRail) lines.Add((section.LaneOffset(i), TramWireHeight, TramStagger));
                }
            }

            if ((section.Overhead & OverheadWires.RailCatenary) != 0)
            {
                for (int i = 0; i < section.Lanes.Count; i++)
                {
                    if (section.Lanes[i].Type != LaneType.Rail) continue;
                    lines.Add((section.LaneOffset(i), RailContactHeight, RailStagger));
                    lines.Add((section.LaneOffset(i), RailMessengerHeight, 0f));
                }
            }

            if ((section.Overhead & OverheadWires.Trolleybus) != 0)
            {
                foreach (LaneDirection direction in new[] { LaneDirection.Forward, LaneDirection.Backward })
                {
                    int kerbside = -1;
                    for (int i = 0; i < section.Lanes.Count; i++)
                    {
                        LaneSpec lane = section.Lanes[i];
                        if ((lane.Type == LaneType.Driving || lane.Type == LaneType.Bus) && lane.Direction == direction &&
                            (kerbside < 0 || math.abs(section.LaneOffset(i)) > math.abs(section.LaneOffset(kerbside))))
                        {
                            kerbside = i;
                        }
                    }

                    if (kerbside >= 0)
                    {
                        float o = section.LaneOffset(kerbside);
                        lines.Add((o - TrolleyWireHalfGap, TrolleyWireHeight, 0f));
                        lines.Add((o + TrolleyWireHalfGap, TrolleyWireHeight, 0f));
                    }
                }
            }

            return lines;
        }

        /// <summary>
        /// Where the mast pairs stand along the street (curve parameters): about
        /// every <see cref="MastSpacing"/> metres, plus one where a wire would
        /// sag nearer than the clearance to the street rising beneath it.
        /// </summary>
        static List<float> Stations(in Bezier3 curve, List<(float offset, float height, float stagger)> lines)
        {
            float length = curve.Length();
            int count = math.max(1, (int)math.round(length / MastSpacing));
            var ts = new List<float>(count + 1);
            for (int i = 0; i <= count; i++) ts.Add(i / (float)count);

            float lowest = float.MaxValue;
            foreach ((float _, float h, float _) in lines) lowest = math.min(lowest, h);
            for (int added = 0; added < MaxAddedMasts; added++)
            {
                int worstSpan = -1;
                float worstT = 0f, worst = 0f;
                for (int i = 0; i + 1 < ts.Count; i++)
                {
                    if ((ts[i + 1] - ts[i]) * length < OverheadSpans.ShortestSpan * 2f) continue;
                    NVector3 from = N(curve.Position(ts[i]) + new float3(0f, lowest, 0f));
                    NVector3 to = N(curve.Position(ts[i + 1]) + new float3(0f, lowest, 0f));
                    for (int k = 1; k < 8; k++)
                    {
                        float f = k / 8f, t = math.lerp(ts[i], ts[i + 1], f);
                        float shortfall = OverheadSpans.TractionClearance - (OverheadSpans.WireAt(from, to, f, OverheadSpans.TractionTautness).Y - curve.Position(t).y);
                        if (shortfall > worst)
                        {
                            worst = shortfall;
                            worstSpan = i;
                            worstT = t;
                        }
                    }
                }

                if (worstSpan < 0) break;
                ts.Insert(worstSpan + 1, worstT);
            }

            return ts;
        }

        static NVector3 N(float3 v) => new NVector3(v.x, v.y, v.z);

        static float3 F(NVector3 v) => new float3(v.X, v.Y, v.Z);
    }
}
