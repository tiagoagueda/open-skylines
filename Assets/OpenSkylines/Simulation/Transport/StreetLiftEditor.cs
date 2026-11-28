using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transit;
using OpenSkylines.Simulation.Roads;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Vector3 = System.Numerics.Vector3;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>A placed public street lift (<see cref="StreetLifts"/>). Part of the save format.</summary>
    public struct StreetLift : IComponentData
    {
        /// <summary>Type id from <see cref="StreetLifts.Types"/>.</summary>
        public FixedString64Bytes Type;

        /// <summary>The foot of the shaft, on the ground of the lower street.</summary>
        public float3 Bottom;

        /// <summary>Where the footbridge from the top of the shaft lands, on the ground of the upper street.</summary>
        public float3 Top;

        /// <summary>What it cost to build, cents (0 when the editor placed it).</summary>
        public long CostCents;

        /// <summary>Metres climbed.</summary>
        public readonly float Rise => math.max(0f, Top.y - Bottom.y);

        /// <summary>The footbridge's length on the map, metres.</summary>
        public readonly float Bridge => math.distance(Bottom.xz, Top.xz);
    }

    /// <summary>
    /// Every change to street lifts (docs/TRANSIT.md, "Street lifts"), called by
    /// the commands so edits replay the same. A lift stands with its foot on a
    /// lower street and its footbridge landing on an upper one; each end must
    /// have a street corner with a sidewalk in reach at its level, which the
    /// walking network joins it to (<see cref="StreetLiftLinks"/>). Traffic
    /// rebuilds its network when <see cref="Version"/> changes.
    /// </summary>
    public static class StreetLiftEditor
    {
        /// <summary>Changes on every lift built or removed and on every load, so traffic and the upkeep follow.</summary>
        public static uint Version { get; private set; }

        public static void Touch() => Version++;

        /// <summary>Every lift, in persistent-id order (the order they are linked and saved in).</summary>
        public static List<(Entity entity, StreetLift lift)> Lifts(EntityManager em)
        {
            var result = new List<(ulong id, Entity entity, StreetLift lift)>();
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<StreetLift>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<StreetLift> lifts = query.ToComponentDataArray<StreetLift>(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                result.Add((PersistentIds.Of(em, entities[i]), entities[i], lifts[i]));
            }

            result.Sort((a, b) => a.id != b.id ? a.id.CompareTo(b.id) : a.entity.Index.CompareTo(b.entity.Index));
            return result.ConvertAll(r => (r.entity, r.lift));
        }

        static Vector3 V(float3 p) => new Vector3(p.x, p.y, p.z);

        /// <summary>The lifts as the walking network sees them, in persistent-id order; lifts of a type no longer known are left out.</summary>
        public static List<StreetLiftSpan> Spans(EntityManager em)
        {
            var spans = new List<StreetLiftSpan>();
            foreach ((Entity e, StreetLift l) in Lifts(em))
            {
                StreetLiftType type = StreetLifts.Type(l.Type.ToString());
                if (type != null)
                {
                    spans.Add(new StreetLiftSpan(PersistentIds.Of(em, e), V(l.Bottom), V(l.Top), StreetLifts.CrossingSeconds(type, l.Rise, l.Bridge)));
                }
            }

            return spans;
        }

        /// <summary>Running costs of every lift a year, cents.</summary>
        public static long UpkeepCentsPerYear(EntityManager em)
        {
            long total = 0;
            foreach ((Entity _, StreetLift l) in Lifts(em))
            {
                StreetLiftType type = StreetLifts.Type(l.Type.ToString());
                if (type != null)
                {
                    // Lifts the editor placed for nothing still cost to run: as if bought at today's price.
                    long built = l.CostCents > 0 ? l.CostCents : StreetLifts.BuildCostCents(type, l.Rise, l.Bridge);
                    total += StreetLifts.UpkeepCentsPerYear(type, built);
                }
            }

            return total;
        }

        static float GroundAt(float3 p) => MapSession.HasMap ? MapSession.GroundHeight(p.x, p.z) : p.y;

        /// <summary>Both ends on the ground, the lower first.</summary>
        public static (float3 bottom, float3 top) Ends(float3 a, float3 b)
        {
            a.y = GroundAt(a);
            b.y = GroundAt(b);
            return a.y <= b.y ? (a, b) : (b, a);
        }

        /// <summary>What the lift between these ground points costs to build, cents (0 for an unknown type).</summary>
        public static long CostCents(StreetLiftType type, float3 a, float3 b)
        {
            if (type == null)
            {
                return 0;
            }

            (float3 bottom, float3 top) = Ends(a, b);
            return StreetLifts.BuildCostCents(type, top.y - bottom.y, math.distance(bottom.xz, top.xz));
        }

        /// <summary>
        /// Why a lift cannot link these two ends, or null if it can. Heights are
        /// taken from the ground; the lower end is the foot.
        /// </summary>
        public static string Check(EntityManager em, StreetLiftType type, float3 a, float3 b)
        {
            (float3 bottom, float3 top) = Ends(a, b);
            string reason = StreetLifts.Check(type, V(bottom), V(top));
            if (reason != null)
            {
                return reason;
            }

            if (MapSession.HasMap)
            {
                foreach (float3 p in new[] { bottom, top })
                {
                    if (!MapSession.Current.Definition.Contains(p.xz))
                    {
                        return Translations.Mark("Outside the map.");
                    }

                    if (MapSession.Current.IsWater(p.xz))
                    {
                        return Translations.Mark("Cannot stand in the water.");
                    }
                }
            }

            List<Vector3> corners = StreetLiftLinks.CornersOf(LaneNetworkSystem.Get(em)?.Network);
            int foot = StreetLifts.Anchor(V(bottom), corners);
            if (foot < 0)
            {
                return Translations.Mark("Its foot must be near a street with a sidewalk.");
            }

            if (StreetLifts.Anchor(V(top), corners, foot) < 0)
            {
                return Translations.Mark("Its footbridge must land near a street with a sidewalk on the upper level.");
            }

            foreach ((Entity _, StreetLift other) in Lifts(em))
            {
                if (math.distance(other.Bottom.xz, bottom.xz) < 10f)
                {
                    return Translations.Mark("Another lift stands there.");
                }
            }

            return HeightRefusal(type, bottom, top);
        }

        /// <summary>The footbridge's railings over its deck, and half its width, metres.</summary>
        const float BridgeTop = 1.2f, BridgeHalfWidth = 1.5f;

        /// <summary>
        /// Why a lift from <paramref name="bottom"/> to <paramref name="top"/>
        /// (both on the ground) may not be built under the height limits (issue
        /// #573), with the wording the service tool gives a building, or null:
        /// the tower to its model's top as the view stands it (its upper
        /// landing at the upper street) or to the machine room over the shaft,
        /// and the footbridge to the upper street.
        /// </summary>
        public static string HeightRefusal(StreetLiftType type, float3 bottom, float3 top)
        {
            if (type == null || !MapSession.HasMap || MapSession.Current.HeightLimits.IsEmpty) return null;
            float rise = math.max(0f, top.y - bottom.y);
            float2 toTop = top.xz - bottom.xz;
            float2 forward = math.lengthsq(toTop) > 1e-4f ? math.normalize(toTop) : new float2(0f, 1f);
            var footprint = new Core.Zoning.Rect2(bottom.xz, forward, new float2(type.Width, type.Depth) * 0.5f);
            float raise = type.ModelRise > 0f ? rise - type.ModelRise : 0f;
            float model = OverheadStructures.ModelHeight(type.AssetId, float.NaN);
            float height = float.IsNaN(model) ? rise + StreetLifts.Headroom : raise + model;
            if (OverheadStructures.HeightLimitRefusal(MapSession.Current, footprint, bottom.y, math.max(0f, height)) is string tower)
            {
                return tower;
            }

            var bridge = new List<(float x, float z, float top)> { (bottom.x, bottom.z, top.y + BridgeTop), (top.x, top.z, top.y + BridgeTop) };
            return OverheadStructures.LineHeightRefusal(bridge, BridgeHalfWidth);
        }

        /// <summary>
        /// Builds a lift between two points (either order); returns it, or
        /// Entity.Null with the reason. <paramref name="costCents"/> is its
        /// price (0 in the editor).
        /// </summary>
        public static Entity Place(EntityManager em, StreetLiftType type, float3 a, float3 b, bool editor, out string reason, out long costCents)
        {
            costCents = 0;
            reason = Check(em, type, a, b);
            if (reason != null)
            {
                return Entity.Null;
            }

            (float3 bottom, float3 top) = Ends(a, b);
            costCents = editor ? 0 : StreetLifts.BuildCostCents(type, top.y - bottom.y, math.distance(bottom.xz, top.xz));
            Entity e = em.CreateEntity(typeof(StreetLift));
            PersistentIds.Assign(em, e);
            em.SetComponentData(e, new StreetLift
            {
                Type = new FixedString64Bytes(type.Id),
                Bottom = bottom,
                Top = top,
                CostCents = costCents,
            });
            Touch();
            return e;
        }

        /// <summary>The lift whose foot or top landing is nearest a point on the map, within <paramref name="radius"/>, or Entity.Null.</summary>
        public static Entity Find(EntityManager em, float3 p, float radius)
        {
            Entity best = Entity.Null;
            float bestDistance = radius;
            foreach ((Entity e, StreetLift l) in Lifts(em))
            {
                float d = math.min(math.distance(l.Bottom.xz, p.xz), math.distance(l.Top.xz, p.xz));
                if (d <= bestDistance && (best == Entity.Null || d < bestDistance))
                {
                    bestDistance = d;
                    best = e;
                }
            }

            return best;
        }

        /// <summary>Takes down the lift at a point. Returns the type id removed, or null.</summary>
        public static string Remove(EntityManager em, float3 p, float radius)
        {
            Entity e = Find(em, p, radius);
            if (e == Entity.Null)
            {
                return null;
            }

            string type = em.GetComponentData<StreetLift>(e).Type.ToString();
            em.DestroyEntity(e);
            Touch();
            return type;
        }
    }

    /// <summary>
    /// Keeps the street lifts' running costs on the budget (attendants, power,
    /// inspections and maintenance, <see cref="StreetLiftType.UpkeepBpPerYear"/>),
    /// as the monthly recurring cost <c>transport.lifts</c>. Recomputed when a
    /// lift is built or removed, a game is loaded, or the economy is replaced.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(SimTickBeginGroup))]
    public sealed partial class StreetLiftUpkeepSystem : SystemBase
    {
        public const string UpkeepId = "transport.lifts";

        uint m_Version = uint.MaxValue;
        MunicipalBudget m_Budget;

        protected override void OnCreate() => RequireForUpdate<SimClock>();

        protected override void OnUpdate()
        {
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget == null || (budget == m_Budget && StreetLiftEditor.Version == m_Version))
            {
                return;
            }

            m_Budget = budget;
            m_Version = StreetLiftEditor.Version;
            budget.SetRecurring(UpkeepId, Translations.Mark("Street lifts: running costs"), StreetLiftEditor.UpkeepCentsPerYear(EntityManager) / 12);
        }
    }
}
