using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Economy
{
    /// <summary>
    /// What the economy needs of one neighbouring municipality to trade with
    /// it (issue #304): its figures (<c>NeighbourMunicipality</c>, issue #334)
    /// and where it lies as seen from the map (<see cref="Anchor"/>: the middle
    /// of its land along the map edge, where roads and railways leave towards it).
    /// </summary>
    public struct NeighbourRegionView
    {
        /// <summary>Its number on the territory layer (2 to 254).</summary>
        public byte Territory;

        /// <summary>Its name as the territory gives it (not translated); empty for invented maps.</summary>
        public string Name;

        public int Population;
        public int Jobs;

        /// <summary>Unemployment in tenths of a percent: the more there is, the less its commuters ask for.</summary>
        public int UnemploymentPermille;

        /// <summary>Whether it has land on the map; one without trades through no link.</summary>
        public bool HasAnchor;

        public MapPoint Anchor;
    }

    // Neighbouring municipalities as trade regions (issue #304; docs/design/ECONOMY.md, "Neighbouring municipalities").
    public sealed partial class EconomyWorld
    {
        /// <summary>The unemployment, in tenths of a percent, at which a neighbour's commuters ask for the city's going wage.</summary>
        public const int NeighbourReferenceUnemploymentPermille = 65;

        /// <summary>In-commuters a neighbour lends per thousand residents, by skill level.</summary>
        static readonly int[] s_CommutersPerThousand = { 12, 14, 7, 2 };

        /// <summary>The region trading for a neighbouring municipality, by its territory number, or null.</summary>
        public ExternalRegion NeighbourRegion(byte territory)
        {
            if (territory == 0) return null;
            foreach (ExternalRegion r in m_Regions)
            {
                if (r.Territory == territory) return r;
            }

            return null;
        }

        /// <summary>
        /// Brings the neighbouring municipalities' trade regions up to date:
        /// one region each (added the first time, by territory number, after
        /// those already there, so ids never move), its daily demand and
        /// supply scaled by its residents and jobs, its in-commuters by its
        /// residents, and the links it trades through by where it lies. A
        /// summed region that is not in the list any more (one the player came
        /// to govern, issue #305) keeps its id, so saved in-commuters still
        /// point at it, but trades nothing and lends no new workers. Call it
        /// whenever the figures change (once a month); the same figures leave
        /// everything as it was.
        /// </summary>
        public void SyncNeighbours(IReadOnlyList<NeighbourRegionView> neighbours)
        {
            var seen = new HashSet<byte>();
            bool placesChanged = false;
            if (neighbours != null)
            {
                foreach (NeighbourRegionView v in neighbours)
                {
                    if (v.Territory == 0 || !seen.Add(v.Territory)) continue;
                    ExternalRegion r = NeighbourRegion(v.Territory);
                    bool added = r == null;
                    if (added)
                    {
                        r = AddRegion(new ExternalRegion
                        {
                            Name = string.IsNullOrEmpty(v.Name) ? "Neighbouring municipality " + v.Territory : v.Name,
                            Kind = RegionKind.Neighbour,
                            Territory = v.Territory,
                            Population = 0,
                            Jobs = 0,
                        });
                        placesChanged = true;
                    }

                    if (r.HasAnchor != v.HasAnchor || !r.Anchor.Equals(v.Anchor))
                    {
                        r.HasAnchor = v.HasAnchor;
                        r.Anchor = v.Anchor;
                        placesChanged = true;
                    }

                    // The same figures change nothing, so syncing again after loading a game keeps it as saved.
                    if (!added && r.Population == v.Population && r.Jobs == v.Jobs && r.UnemploymentPermille == v.UnemploymentPermille) continue;
                    ScaleRegion(r, v.Population, v.Jobs);
                    r.UnemploymentPermille = v.UnemploymentPermille;
                    long wantedPermille = 1000 - Math.Max(-100, Math.Min(100, v.UnemploymentPermille - NeighbourReferenceUnemploymentPermille));
                    for (int s = 0; s < GoodDef.SkillCount; s++)
                    {
                        r.WageCents[s] = Labour[s].WageCents * wantedPermille / 1000;
                    }
                }
            }

            // Neighbours no longer summed (governed, or gone from the territory) trade nothing.
            foreach (ExternalRegion r in m_Regions)
            {
                if (r.Territory == 0 || seen.Contains(r.Territory)) continue;
                if (r.Population != 0 || r.Jobs != 0) ScaleRegion(r, 0, 0);
                if (r.HasAnchor)
                {
                    r.HasAnchor = false;
                    placesChanged = true;
                }
            }

            if (placesChanged) AssignLinkRegions();
        }

        /// <summary>
        /// Sets a neighbouring region's daily limits from its residents and
        /// jobs: it buys for its households and its firms (per good,
        /// <c>(residents + 2 x jobs)</c> times a person's daily need) and
        /// sells what its firms make (<c>2 x jobs</c> times it), so a town of
        /// ordinary size, with a job for every other resident, buys twice what
        /// it sells. Its in-commuters follow its residents; those already
        /// working in the city stay counted.
        /// </summary>
        void ScaleRegion(ExternalRegion region, int population, int jobs)
        {
            population = Math.Max(population, 0);
            jobs = Math.Max(jobs, 0);
            for (int s = 0; s < GoodDef.SkillCount; s++)
            {
                // Only the change: those already hired came out of the old figure.
                int before = (int)((long)Math.Max(region.Population, 0) * s_CommutersPerThousand[s] / 1000);
                int after = (int)((long)population * s_CommutersPerThousand[s] / 1000);
                region.CommutersAvailable[s] += after - before;
            }

            region.Population = population;
            region.Jobs = jobs;
            for (int g = 0; g < Catalog.Goods.Count; g++)
            {
                GoodDef good = Catalog.Goods[g];
                long perPerson = Math.Max(good.HouseholdMicroPerPersonDay, 200) / 1000 + 1;
                region.DemandMuPerDay[g] = perPerson * (population + 2L * jobs);
                region.SupplyMuPerDay[g] = perPerson * 2L * jobs;
            }
        }

        /// <summary>
        /// Which neighbouring regions each link to the outside world also
        /// leads to (<see cref="ExternalLink.Regions"/>): a road or railway
        /// leads to the neighbour whose anchor is nearest it (ties to the lower
        /// region id), and a neighbour that is nearest to none still trades
        /// through the road or railway nearest its anchor (ties to the lower
        /// link id). Links that lead to a region of their own, and ports,
        /// airports and pipelines, lead only where they say. A pure function
        /// of the links and the regions, so a loaded game gets the same.
        /// </summary>
        void AssignLinkRegions()
        {
            var anchored = new List<ExternalRegion>();
            foreach (ExternalRegion r in m_Regions)
            {
                if (r.Kind == RegionKind.Neighbour && r.Territory != 0 && r.HasAnchor) anchored.Add(r);
            }

            var extra = new List<int>[m_Links.Count];
            for (int i = 0; i < m_Links.Count; i++)
            {
                ExternalLink l = m_Links[i];
                if (!LeadsToNeighbours(l) || anchored.Count == 0) continue;
                ExternalRegion best = null;
                long bestD = long.MaxValue;
                foreach (ExternalRegion r in anchored)
                {
                    long d = r.Anchor.DistanceTo(l.View.Position);
                    if (d < bestD)
                    {
                        bestD = d;
                        best = r;
                    }
                }

                extra[i] = new List<int> { best.Id };
            }

            foreach (ExternalRegion r in anchored)
            {
                bool served = false;
                int nearest = -1;
                long nearestD = long.MaxValue;
                for (int i = 0; i < m_Links.Count; i++)
                {
                    if (!LeadsToNeighbours(m_Links[i])) continue;
                    if (extra[i] != null && extra[i].Contains(r.Id)) served = true;
                    long d = r.Anchor.DistanceTo(m_Links[i].View.Position);
                    if (d < nearestD)
                    {
                        nearestD = d;
                        nearest = i;
                    }
                }

                if (!served && nearest >= 0) extra[nearest].Add(r.Id);
            }

            for (int i = 0; i < m_Links.Count; i++)
            {
                ExternalLink l = m_Links[i];
                if (extra[i] == null)
                {
                    l.Regions = new[] { l.View.RegionId };
                    continue;
                }

                extra[i].Sort();
                var all = new int[extra[i].Count + 1];
                all[0] = l.View.RegionId;
                extra[i].CopyTo(all, 1);
                l.Regions = all;
            }

            CountLinkCommuters();
        }

        /// <summary>Whether a link also leads to the neighbours around: a road or railway to the outside world.</summary>
        static bool LeadsToNeighbours(ExternalLink l) => l.View.RegionId == 0 && (l.View.Mode == TransportMode.Road || l.View.Mode == TransportMode.Rail);

        /// <summary>Whether trading with <paramref name="candidate"/> beats trading with <paramref name="best"/> at the same price: a neighbour is nearer than the world market.</summary>
        static bool NearerAtSamePrice(ExternalRegion candidate, ExternalRegion best) =>
            best != null && candidate.Kind == RegionKind.Neighbour && best.Kind == RegionKind.OutsideWorld;
    }

    /// <summary>
    /// Where each neighbouring municipality lies as seen from the map
    /// (<see cref="NeighbourRegionView.Anchor"/>, issue #304): the middle of
    /// its land along the map edge, sampled every <c>step</c> metres just
    /// inside it, where the roads and railways that leave the map cross into
    /// it; for one that does not reach the edge, the middle of its land on
    /// the map. Whole metres from a fixed sampling, so every machine gets the same.
    /// </summary>
    public static class NeighbourAnchors
    {
        /// <summary>Samples across the map, each way, for neighbours that do not reach the edge.</summary>
        public const int InlandSamples = 64;

        /// <param name="territoryAt">The territory layer's value at a point (X east, Z north, metres from the map's centre).</param>
        public static SortedDictionary<byte, MapPoint> Find(Func<double, double, byte> territoryAt, double width, double length, double step)
        {
            var sums = new SortedDictionary<byte, (long X, long Z, long N)>();
            var result = new SortedDictionary<byte, MapPoint>();
            if (territoryAt == null || width <= 0 || length <= 0) return result;
            step = Math.Max(1.0, step);
            int hw = (int)Math.Floor(width * 0.5), hl = (int)Math.Floor(length * 0.5);
            int inset = (int)Math.Max(1, Math.Min(step * 0.5, Math.Min(hw, hl)));
            int stepM = (int)Math.Ceiling(step);

            void Sample(int x, int z)
            {
                byte value = territoryAt(x, z);
                if (value < 2 || value == byte.MaxValue) return;
                sums.TryGetValue(value, out (long X, long Z, long N) s);
                sums[value] = (s.X + x, s.Z + z, s.N + 1);
            }

            for (int x = -hw + inset; x <= hw - inset; x += stepM)
            {
                Sample(x, -hl + inset);
                Sample(x, hl - inset);
            }

            for (int z = -hl + inset + stepM; z <= hl - inset - stepM; z += stepM)
            {
                Sample(-hw + inset, z);
                Sample(hw - inset, z);
            }

            foreach (KeyValuePair<byte, (long X, long Z, long N)> kv in sums)
            {
                result[kv.Key] = new MapPoint((int)(kv.Value.X / kv.Value.N), (int)(kv.Value.Z / kv.Value.N));
            }

            // Neighbours with no land along the edge: the middle of what they have inland.
            var inland = new SortedDictionary<byte, (long X, long Z, long N)>();
            for (int j = 0; j < InlandSamples; j++)
            {
                int z = -hl + (int)((2L * hl * (2 * j + 1)) / (2 * InlandSamples));
                for (int i = 0; i < InlandSamples; i++)
                {
                    int x = -hw + (int)((2L * hw * (2 * i + 1)) / (2 * InlandSamples));
                    byte value = territoryAt(x, z);
                    if (value < 2 || value == byte.MaxValue || result.ContainsKey(value)) continue;
                    inland.TryGetValue(value, out (long X, long Z, long N) s);
                    inland[value] = (s.X + x, s.Z + z, s.N + 1);
                }
            }

            foreach (KeyValuePair<byte, (long X, long Z, long N)> kv in inland)
            {
                result[kv.Key] = new MapPoint((int)(kv.Value.X / kv.Value.N), (int)(kv.Value.Z / kv.Value.N));
            }

            return result;
        }
    }
}
