using System;
using System.Collections.Generic;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Core.Geology
{
    /// <summary>
    /// How far and how deep an extraction site reaches (issue #134,
    /// docs/GEOLOGY.md "Extraction sites"), by the industry's <c>resource</c>
    /// (core.economy's goods.lua). An open pit (aggregates, clay) works the
    /// ground under its premises down to its floor; a mine's galleries and a
    /// field's wells reach out from the site, the wells to any depth.
    /// </summary>
    public static class ExtractionReach
    {
        /// <summary>Radius of the premises themselves: a disc of their floor area, at least half a 32 m cell.</summary>
        public static float SiteRadius(int floorAreaM2) => Math.Max(16f, (float)Math.Sqrt(Math.Max(0, floorAreaM2) / Math.PI));

        /// <summary>How far beyond the premises the workings reach, metres.</summary>
        public static float ExtraRadius(string resource) => resource switch
        {
            "metal_ore" or "coal" or "salt" => 400f,
            "oil_gas" => 1_000f,
            "geothermal" => 500f,
            _ => 0f,
        };

        /// <summary>How deep below the original ground the workings go, metres; infinity for wells.</summary>
        public static float Depth(string resource) => resource switch
        {
            "aggregates" => 80f,
            "clay" => 20f,
            "metal_ore" => 1_000f,
            "coal" or "salt" => 800f,
            _ => float.PositiveInfinity,
        };

        public static float Radius(string resource, int floorAreaM2) => SiteRadius(floorAreaM2) + ExtraRadius(resource);

        /// <summary>
        /// The deposit kinds an output good of an industry's resource comes
        /// from: an oil and gas field's crude oil from oil, its natural gas from
        /// gas; otherwise every kind of the resource (<see cref="ResourceDeposits.ForIndustryResource"/>).
        /// </summary>
        public static ResourceKind[] KindsFor(string resource, string good)
        {
            if (resource == "oil_gas")
            {
                if (good == "crude_oil") return new[] { ResourceKind.Oil };
                if (good == "natural_gas") return new[] { ResourceKind.NaturalGas };
            }

            return ResourceDeposits.ForIndustryResource(resource);
        }
    }

    /// <summary>
    /// The economy's view of the map's deposits (<see cref="INaturalResources"/>,
    /// issue #134): an extraction site reaches the 32 m cells within
    /// <see cref="ExtractionReach.Radius"/> of its premises, down to
    /// <see cref="ExtractionReach.Depth"/> below the original ground at its
    /// centre (the deposits are placed from the original ground). It opens
    /// only where surveys show at least <see cref="MinimumKnownTonnes"/> within
    /// reach (issue #133), and, given the map's <see cref="ExtractionPermits"/>,
    /// only inside an environmental permit for its resource (issue #136). It
    /// takes what the deposits truly hold, eating them
    /// through <see cref="ResourceDeposits"/>' saved extraction layers, shared
    /// over the cells by what each has, in a fixed order. Resources that are
    /// not underground (fish, forest) never run out here, and no site reaches them.
    /// Main thread only, like the geology.
    /// </summary>
    public sealed class ExtractionSites : INaturalResources
    {
        /// <summary>What surveys must show within reach for a site to open, tonnes (MWh for geothermal).</summary>
        public const float MinimumKnownTonnes = 1_000f;

        readonly Func<ResourceDeposits> m_Deposits;

        // The ground open pits lower (issue #135); null, or returning null, leaves the ground alone.
        readonly Func<IPitGround> m_Ground;

        // The environmental permits a site needs to open (issue #136); null, or returning null, asks for none.
        readonly Func<ExtractionPermits> m_Permits;

        // The cells and what each holds above the floor, from the last RemainingTonnes, for the Extract that follows it.
        ResourceDeposits m_CacheDeposits;
        string m_CacheResource, m_CacheGood;
        MapPoint m_CacheAt;
        int m_CacheArea;
        List<(ResourceKind kind, int i, int j, float available)> m_Cache;

        /// <param name="deposits">The map's deposits now; null with no map or geology.</param>
        /// <param name="ground">The map's ground, which quarries and clay pits dig (<see cref="OpenPits"/>); null to leave it alone.</param>
        /// <param name="permits">The map's environmental permits (<see cref="ExtractionPermits"/>): a site opens only inside one for its resource; null to ask for none.</param>
        public ExtractionSites(Func<ResourceDeposits> deposits, Func<IPitGround> ground = null, Func<ExtractionPermits> permits = null)
        {
            m_Deposits = deposits ?? throw new ArgumentNullException(nameof(deposits));
            m_Ground = ground;
            m_Permits = permits;
        }

        public ExtractionSites(ResourceDeposits deposits, IPitGround ground = null, ExtractionPermits permits = null)
            : this(() => deposits, ground == null ? null : () => ground, permits == null ? null : () => permits)
        {
        }

        /// <summary>The floor of a site's workings: the original ground at its centre less the resource's depth.</summary>
        public static float FloorY(ResourceDeposits deposits, string resource, MapPoint at)
        {
            float depth = ExtractionReach.Depth(resource);
            if (float.IsPositiveInfinity(depth)) return float.NegativeInfinity;
            return deposits.Model.ColumnAt(at.X, at.Z).OriginalSurfaceY - depth;
        }

        public bool Reaches(string resource, MapPoint at, int floorAreaM2)
        {
            ResourceDeposits d = m_Deposits();
            ResourceKind[] kinds = ResourceDeposits.ForIndustryResource(resource);
            if (d == null || kinds.Length == 0) return false;
            ExtractionPermits permits = m_Permits?.Invoke();
            if (permits != null && !permits.Covers(resource, at)) return false;
            float floor = FloorY(d, resource, at);
            List<(int i, int j)> cells = d.CellsAround(at.X, at.Z, ExtractionReach.Radius(resource, floorAreaM2));
            double known = 0;
            foreach (ResourceKind kind in kinds)
            {
                foreach ((int i, int j) in cells)
                {
                    float k = d.KnownRemaining(kind, i, j);
                    if (k <= 0f || !WithinDepth(d, kind, i, j, floor)) continue;
                    known += k;
                    if (known >= MinimumKnownTonnes) return true;
                }
            }

            return false;
        }

        /// <summary>Whether a cell's deposits of a kind begin above the floor (the geology map shows the depths).</summary>
        static bool WithinDepth(ResourceDeposits d, ResourceKind kind, int i, int j, float floorY)
        {
            if (float.IsNegativeInfinity(floorY)) return true;
            foreach (Deposit deposit in d.DepositsAt(kind, i, j))
            {
                if (deposit.TopY > floorY) return true;
            }

            return false;
        }

        public double RemainingTonnes(string resource, string good, MapPoint at, int floorAreaM2)
        {
            ResourceDeposits d = m_Deposits();
            ResourceKind[] kinds = ExtractionReach.KindsFor(resource, good);
            if (d == null || kinds.Length == 0)
            {
                m_Cache = null;
                return double.PositiveInfinity;
            }

            List<(ResourceKind, int, int, float)> cells = Available(d, kinds, resource, at, floorAreaM2);
            m_CacheDeposits = d;
            m_CacheResource = resource;
            m_CacheGood = good;
            m_CacheAt = at;
            m_CacheArea = floorAreaM2;
            m_Cache = cells;
            double sum = 0;
            foreach ((_, _, _, float available) in cells) sum += available;
            return sum;
        }

        public double Extract(string resource, string good, MapPoint at, int floorAreaM2, double tonnes)
        {
            List<(ResourceKind kind, int i, int j, float available)> cells = m_Cache;
            m_Cache = null;
            if (!(tonnes > 0)) return 0;
            ResourceDeposits d = m_Deposits();
            ResourceKind[] kinds = ExtractionReach.KindsFor(resource, good);
            if (d == null || kinds.Length == 0) return tonnes;
            if (cells == null || d != m_CacheDeposits || resource != m_CacheResource || good != m_CacheGood || !at.Equals(m_CacheAt) || floorAreaM2 != m_CacheArea)
            {
                cells = Available(d, kinds, resource, at, floorAreaM2);
            }

            double total = 0;
            foreach ((_, _, _, float available) in cells) total += available;
            if (total <= 0) return 0;
            double share = Math.Min(1.0, tonnes / total);
            double taken = 0;
            var touched = new List<NumberLayer>(kinds.Length);
            foreach ((ResourceKind kind, int i, int j, float available) in cells)
            {
                float take = (float)(available * share);
                if (take <= 0f) continue;
                NumberLayer layer = d.Extracted(kind);
                layer.Add(i, j, take);
                if (!touched.Contains(layer)) touched.Add(layer);
                taken += take;
            }

            foreach (NumberLayer layer in touched) layer.Flush();
            if (taken > 0 && OpenPits.IsOpenPit(resource)) DigPit(d, resource, at, floorAreaM2);
            return taken;
        }

        /// <summary>An open pit deepens by what has been dug out of its reach (issue #135).</summary>
        void DigPit(ResourceDeposits d, string resource, MapPoint at, int floorAreaM2)
        {
            IPitGround ground = m_Ground?.Invoke();
            if (ground == null) return;
            double volume = OpenPits.ExcavatedCubicMetres(d, resource, at, floorAreaM2);
            OpenPits.Dig(ground, resource, at.X, at.Z, ExtractionReach.Radius(resource, floorAreaM2), volume);
        }

        /// <summary>The cells in reach holding some of the kinds above the floor, kind by kind, then by Z then X.</summary>
        static List<(ResourceKind, int, int, float)> Available(ResourceDeposits d, ResourceKind[] kinds, string resource, MapPoint at, int floorAreaM2)
        {
            float floor = FloorY(d, resource, at);
            List<(int i, int j)> cells = d.CellsAround(at.X, at.Z, ExtractionReach.Radius(resource, floorAreaM2));
            var list = new List<(ResourceKind, int, int, float)>();
            foreach (ResourceKind kind in kinds)
            {
                foreach ((int i, int j) in cells)
                {
                    float available = d.RemainingBetween(kind, i, j, float.PositiveInfinity, floor);
                    if (available > 0f) list.Add((kind, i, j, available));
                }
            }

            return list;
        }
    }
}
