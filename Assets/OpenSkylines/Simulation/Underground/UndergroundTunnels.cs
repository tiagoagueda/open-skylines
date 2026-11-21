using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;
using Vector3 = System.Numerics.Vector3;

namespace OpenSkylines.Simulation.Underground
{
    /// <summary>
    /// Road tunnels: which parts of a tunnelled road run below ground, their
    /// clearance envelopes, and what digging them means (method, price, time,
    /// clashes with what is already there). The road editor plans and builds
    /// with it; the underground view draws its envelopes. Main thread only.
    /// </summary>
    public static class UndergroundTunnels
    {
        /// <summary>What the tunnels of a planned road would take.</summary>
        public struct Result
        {
            /// <summary>Metres of road in tunnel.</summary>
            public double Length;

            /// <summary>Price in euros: digging plus moving utility lines out of the way (0 in the scenario editor).</summary>
            public double Cost;

            /// <summary>Of <see cref="Cost"/>, the utility lines moved.</summary>
            public double RelocateCost;

            /// <summary>Days of works, the longest tunnel of the road.</summary>
            public int Days;

            /// <summary>The method used for the longest tunnel (the chosen one, or the recommended one).</summary>
            public DigMethod? Method;

            /// <summary>The ground most of the tunnel runs through.</summary>
            public DigClass Ground;

            /// <summary>Metres of tunnel below the water table.</summary>
            public double Wet;

            /// <summary>Why the tunnels cannot be dug, in English (translated when shown), or null.</summary>
            public string Problem;

            /// <summary>The first existing work it runs into that cannot be moved, when that is the problem.</summary>
            public UndergroundKind? BlockedBy;

            /// <summary>Metres deeper that would clear what blocks it (NaN when none).</summary>
            public float Deeper;

            public static Result operator +(Result a, Result b)
            {
                bool bLonger = b.Length > a.Length;
                return new Result
                {
                    Length = a.Length + b.Length,
                    Cost = a.Cost + b.Cost,
                    RelocateCost = a.RelocateCost + b.RelocateCost,
                    Days = math.max(a.Days, b.Days),
                    Method = bLonger ? b.Method : a.Method,
                    Ground = bLonger ? b.Ground : a.Ground,
                    Wet = a.Wet + b.Wet,
                    Problem = a.Problem ?? b.Problem,
                    BlockedBy = a.Problem != null ? a.BlockedBy : b.BlockedBy,
                    Deeper = a.Problem != null ? a.Deeper : b.Deeper,
                };
            }
        }

        /// <summary>Outside width of a tunnel for a road <paramref name="halfWidth"/> wide each side.</summary>
        public static float Width(float halfWidth) => halfWidth * 2f + RoadEngineering.TunnelWall * 2f;

        /// <summary>Outside height of a tunnel for a road of this class: floor slab, clear height, roof.</summary>
        public static float Height(RoadClass roadClass) => RoadEngineering.TunnelFloor + RoadEngineering.MinClearance(roadClass) + RoadEngineering.TunnelRoof;

        /// <summary>Height of a tunnel's centre above the road surface.</summary>
        static float CentreAbove(RoadClass roadClass) => Height(roadClass) * 0.5f - RoadEngineering.TunnelFloor;

        /// <summary>Which profile points of a tunnelled road are in a tunnel.</summary>
        public static bool[] InTunnel(TerrainMap map, float3[] profile, RoadClass roadClass)
        {
            var result = new bool[profile.Length];
            if (map == null)
            {
                return result;
            }

            float from = RoadEngineering.TunnelFrom(roadClass);
            for (int k = 0; k < profile.Length; k++)
            {
                result[k] = map.HeightAt(profile[k].xz) - profile[k].y >= from;
            }

            return result;
        }

        /// <summary>Runs of consecutive tunnel points, as first and last profile index.</summary>
        public static List<(int first, int last)> Runs(bool[] inTunnel)
        {
            var runs = new List<(int, int)>();
            int start = -1;
            for (int k = 0; k <= inTunnel.Length; k++)
            {
                bool on = k < inTunnel.Length && inTunnel[k];
                if (on && start < 0) start = k;
                if (!on && start >= 0)
                {
                    if (k - 1 > start) runs.Add((start, k - 1));
                    start = -1;
                }
            }

            return runs;
        }

        /// <summary>The envelope of one straight piece of road tunnel, the road surface at a and b.</summary>
        public static UndergroundVolume Volume(UndergroundOwner owner, float3 a, float3 b, float halfWidth, RoadClass roadClass)
        {
            float up = CentreAbove(roadClass);
            return new UndergroundVolume(owner, new Vector3(a.x, a.y + up, a.z), new Vector3(b.x, b.y + up, b.z),
                Width(halfWidth) * 0.5f, Height(roadClass) * 0.5f);
        }

        public static bool IsTunnel(EntityManager em, Entity segment) =>
            em.HasComponent<RoadSegment>(segment) && em.GetComponentData<RoadSegment>(segment).Vertical.Tunnels();

        /// <summary>Adds the envelopes of every road tunnel, segment by segment in entity order.</summary>
        public static void AddVolumes(EntityManager em, List<UndergroundVolume> into)
        {
            if (!MapSession.HasMap)
            {
                return;
            }

            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>());
            using Unity.Collections.NativeArray<Entity> entities = query.ToEntityArray(Unity.Collections.Allocator.Temp);
            var sorted = new List<Entity>(entities.Length);
            foreach (Entity e in entities) sorted.Add(e);
            sorted.Sort((a, b) => a.Index.CompareTo(b.Index));
            foreach (Entity e in sorted)
            {
                RoadSegment s = em.GetComponentData<RoadSegment>(e);
                if (!s.Vertical.Tunnels())
                {
                    continue;
                }

                RoadClass roadClass = ClassOf(em, e);
                float halfWidth = SegmentCrossSection.HalfWidth(em, e);
                AddVolumes(new UndergroundOwner(UndergroundKind.Tunnel, e.Index), RoadGrading.CurveProfile(s.Curve), halfWidth, roadClass, into);
            }
        }

        /// <summary>Adds the envelopes of the tunnel parts of a profile.</summary>
        public static void AddVolumes(UndergroundOwner owner, float3[] profile, float halfWidth, RoadClass roadClass, List<UndergroundVolume> into)
        {
            bool[] tunnel = InTunnel(MapSession.Current, profile, roadClass);
            for (int k = 1; k < profile.Length; k++)
            {
                if (tunnel[k - 1] && tunnel[k])
                {
                    into.Add(Volume(owner, profile[k - 1], profile[k], halfWidth, roadClass));
                }
            }
        }

        public static RoadClass ClassOf(EntityManager em, Entity segment) =>
            em.HasComponent<RoadCrossSectionInfo>(segment) ? em.GetComponentData<RoadCrossSectionInfo>(segment).Class : RoadClass.Local;

        static float Surface(float x, float z) => MapSession.GroundHeight(x, z);

        /// <summary>
        /// Prices the tunnels of a planned road's profile: each run dug with
        /// <paramref name="method"/> (null: the recommended one for that run),
        /// checked against <paramref name="existing"/> (the city's underground,
        /// leaving out the roads in <paramref name="exempt"/>, which it joins).
        /// Utility lines in the way are moved at a price; anything else stops it.
        /// </summary>
        public static Result Assess(float3[] profile, bool[] inTunnel, float halfWidth, RoadClass roadClass, DigMethod? method,
            IReadOnlyList<UndergroundVolume> existing, HashSet<int> exempt, bool priced)
        {
            var total = new Result { Deeper = float.NaN };
            List<(int first, int last)> runs = Runs(inTunnel);
            if (runs.Count == 0)
            {
                return total;
            }

            var others = new List<UndergroundVolume>();
            if (existing != null)
            {
                foreach (UndergroundVolume v in existing)
                {
                    if (exempt != null && (v.Kind == UndergroundKind.Tunnel || v.Kind == UndergroundKind.UtilityLine) && exempt.Contains(v.Owner.Index))
                    {
                        // Its own street's lines and the tunnels it joins.
                        continue;
                    }

                    others.Add(v);
                }
            }

            var owner = new UndergroundOwner(UndergroundKind.Tunnel, -1);
            float width = Width(halfWidth), height = Height(roadClass), up = CentreAbove(roadClass);
            foreach ((int first, int last) in runs)
            {
                var route = new List<Vector3>();
                var volumes = new List<UndergroundVolume>();
                for (int k = first; k <= last; k++)
                {
                    route.Add(new Vector3(profile[k].x, profile[k].y + up, profile[k].z));
                    if (k > first) volumes.Add(Volume(owner, profile[k - 1], profile[k], halfWidth, roadClass));
                }

                var run = new Result { Deeper = float.NaN };
                DigPlan plan = DigPlanner.Plan(route, width, height, GroundModel.Current, Surface);
                run.Length = plan.Length;
                run.Ground = plan.MainGround;
                run.Wet = plan.LengthBelowWaterTable;
                DigMethod? use = method ?? plan.Recommended;
                if (use == null)
                {
                    run.Problem = Core.Localization.Translations.Mark("No dig method can build this tunnel here.");
                }
                else
                {
                    DigEstimate e = plan.Estimate(use.Value);
                    run.Method = use;
                    run.Days = e.Days;
                    if (!e.Feasible)
                    {
                        run.Problem = e.Reason;
                    }
                    else if (priced)
                    {
                        run.Cost = e.CostCents / 100.0;
                    }
                }

                ClashResolution clash = ClashCheck.Resolve(volumes, others, Surface, RoadEngineering.TunnelMinCover);
                if (!clash.Clear)
                {
                    if (clash.CanRelocate)
                    {
                        if (priced)
                        {
                            run.RelocateCost = clash.RelocateCents / 100.0;
                            run.Cost += run.RelocateCost;
                        }
                    }
                    else if (run.Problem == null)
                    {
                        List<Clash> clashes = ClashCheck.Find(volumes, others);
                        foreach (Clash c in clashes)
                        {
                            if (c.Owner.Kind != UndergroundKind.UtilityLine)
                            {
                                run.BlockedBy = c.Owner.Kind;
                                break;
                            }
                        }

                        run.Deeper = clash.Deeper;
                        run.Problem = BlockedText(run.BlockedBy);
                    }
                }

                total += run;
            }

            return total;
        }

        static string BlockedText(UndergroundKind? kind) => kind switch
        {
            UndergroundKind.Foundation => Core.Localization.Translations.Mark("Runs into the basement of a building."),
            UndergroundKind.CarPark => Core.Localization.Translations.Mark("Runs into an underground car park."),
            UndergroundKind.Tunnel => Core.Localization.Translations.Mark("Runs into another tunnel."),
            UndergroundKind.Station => Core.Localization.Translations.Mark("Runs into a station."),
            _ => Core.Localization.Translations.Mark("Runs into something below ground."),
        };
    }
}
