using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Roads.Bridges
{
    /// <summary>
    /// Works out the bridges along a road from its profile: where it must be on
    /// structures (high above the ground, over water, over anything it passes
    /// over), where piers can stand, how long each span is, which bridge type
    /// carries it, whether the deck clears what is under it, and the price.
    ///
    /// Plain arithmetic in a fixed order, with no Unity types, so every machine
    /// gets the same bridges and the design is tested without the engine.
    /// </summary>
    public static class BridgeDesigner
    {
        /// <summary>
        /// The bridges along a road. <paramref name="stations"/> run along the road
        /// in order; <paramref name="obstacles"/> are what it passes over besides
        /// water (the stations already say where the water is). <paramref name="width"/>
        /// is the deck's width.
        /// </summary>
        public static BridgeDesign Design(IReadOnlyList<BridgeStation> stations, IReadOnlyList<BridgeObstacle> obstacles, float width,
            BridgeStyle style = BridgeStyle.Auto, BridgeRules rules = null)
        {
            rules ??= BridgeRules.Current;
            var design = new BridgeDesign();
            int n = stations?.Count ?? 0;
            if (n < 2)
            {
                return design;
            }

            var all = new List<BridgeObstacle>();
            if (obstacles != null)
            {
                all.AddRange(obstacles);
            }

            AddWater(stations, rules, all);
            if (style.IsMovable())
            {
                OpenForBoats(all, rules);
            }

            foreach ((float from, float to) in Runs(stations, all, rules))
            {
                BridgeStructure structure = Structure(stations, all, from, to, width, style, rules, design.Issues);
                design.Structures.Add(structure);
            }

            CheckClearances(stations, all, design, rules);
            return design;
        }

        // ------------------------------------------------------------------ water

        /// <summary>
        /// The water the road crosses, as obstacles: each stretch of water must be
        /// cleared by the freeboard; water too narrow for boats is spanned without
        /// piers; navigable water keeps a channel free of piers over its deepest
        /// part, with its class's headroom.
        /// </summary>
        public static void AddWater(IReadOnlyList<BridgeStation> stations, BridgeRules rules, List<BridgeObstacle> into)
        {
            int n = stations.Count;
            int i = 0;
            while (i < n)
            {
                if (!stations[i].Wet)
                {
                    i++;
                    continue;
                }

                int a = i;
                float surface = float.MinValue;
                int deepest = i;
                while (i < n && stations[i].Wet)
                {
                    surface = Math.Max(surface, stations[i].Water);
                    if (stations[i].Ground < stations[deepest].Ground)
                    {
                        deepest = i;
                    }

                    i++;
                }

                int b = i - 1;

                // The channel follows the deepest water: the middle of the stations within half a metre of the deepest.
                float centreSum = 0f;
                int centreCount = 0;
                for (int k = a; k <= b; k++)
                {
                    if (stations[k].Ground <= stations[deepest].Ground + 0.5f)
                    {
                        centreSum += stations[k].Along;
                        centreCount++;
                    }
                }

                float from = a > 0 ? (stations[a - 1].Along + stations[a].Along) * 0.5f : stations[a].Along;
                float to = b < n - 1 ? (stations[b].Along + stations[b + 1].Along) * 0.5f : stations[b].Along;
                float wide = to - from;
                BridgeRules.NavigationClass? navigation = rules.NavigationFor(wide);

                into.Add(new BridgeObstacle(ObstacleKind.Water, from, to, surface + rules.Freeboard, noPiers: navigation == null));
                if (navigation != null)
                {
                    BridgeRules.NavigationClass c = navigation.Value;
                    float channel = Math.Min(wide * c.ChannelShare, c.MaxChannel);
                    float centre = Math.Max(from + channel * 0.5f, Math.Min(to - channel * 0.5f, centreSum / centreCount));
                    into.Add(new BridgeObstacle(ObstacleKind.Channel, centre - channel * 0.5f, centre + channel * 0.5f, surface + c.Clearance, noPiers: true));
                }
            }
        }

        /// <summary>
        /// A movable bridge (#39) opens for the boats that do not fit under it,
        /// so its channels need only the closed headroom over the water
        /// (<see cref="BridgeRules.MovableClosedClearance"/>), not their class's.
        /// The water's own obstacle (surface plus freeboard) still gives the level.
        /// </summary>
        static void OpenForBoats(List<BridgeObstacle> obstacles, BridgeRules rules)
        {
            for (int i = 0; i < obstacles.Count; i++)
            {
                BridgeObstacle c = obstacles[i];
                if (c.Kind != ObstacleKind.Channel) continue;
                foreach (BridgeObstacle w in obstacles)
                {
                    if (w.Kind != ObstacleKind.Water || w.To < c.From || w.From > c.To) continue;
                    float closed = w.Top - rules.Freeboard + Math.Max(rules.Freeboard, rules.MovableClosedClearance);
                    c.Top = Math.Min(c.Top, closed);
                    obstacles[i] = c;
                    break;
                }
            }
        }

        // ------------------------------------------------------------------ where

        /// <summary>
        /// Stretches on structures: where the road is high above the ground, over
        /// water, or over an obstacle; each runs one station further at both ends,
        /// onto the abutments. Stretches closer than the shortest span are joined.
        /// </summary>
        static List<(float from, float to)> Runs(IReadOnlyList<BridgeStation> stations, List<BridgeObstacle> obstacles, BridgeRules rules)
        {
            int n = stations.Count;
            var on = new bool[n];
            for (int i = 0; i < n; i++)
            {
                on[i] = stations[i].Deck - stations[i].Ground >= rules.ViaductFrom || stations[i].Wet;
            }

            foreach (BridgeObstacle o in obstacles)
            {
                for (int i = 0; i < n; i++)
                {
                    float lo = stations[Math.Max(0, i - 1)].Along, hi = stations[Math.Min(n - 1, i + 1)].Along;
                    if (o.From <= hi && o.To >= lo)
                    {
                        on[i] = true;
                    }
                }
            }

            var runs = new List<(float, float)>();
            int k = 0;
            while (k < n)
            {
                if (!on[k])
                {
                    k++;
                    continue;
                }

                int a = k;
                while (k < n && on[k]) k++;
                int b = k - 1;
                float from = stations[Math.Max(0, a - 1)].Along, to = stations[Math.Min(n - 1, b + 1)].Along;
                if (runs.Count > 0 && from - runs[runs.Count - 1].Item2 < rules.MinSpan)
                {
                    runs[runs.Count - 1] = (runs[runs.Count - 1].Item1, to);
                }
                else if (to - from > 1e-3f)
                {
                    runs.Add((from, to));
                }
            }

            return runs;
        }

        // ------------------------------------------------------------------ spans

        struct Stretch
        {
            public float From, To;

            /// <summary>No pier may stand inside: one span covers it.</summary>
            public bool Gap;

            public float Length => To - From;
        }

        static BridgeStructure Structure(IReadOnlyList<BridgeStation> stations, List<BridgeObstacle> obstacles, float from, float to, float width,
            BridgeStyle style, BridgeRules rules, List<BridgeIssue> issues)
        {
            // A chosen arch springs from where the ground is low enough: its span is fixed first.
            BridgeType? forced = Forced(style);
            bool archRegion = false;
            float archFrom = 0f, archTo = 0f;
            if (forced == BridgeType.Arch)
            {
                archRegion = ArchRegion(stations, from, to, rules, out archFrom, out archTo);
            }

            List<Stretch> stretches = Stretches(obstacles, from, to, rules, archRegion ? (archFrom, archTo) : ((float, float)?)null);
            var structure = new BridgeStructure { From = from, To = to };

            // Free stretches get evenly spaced piers; gaps are one span each.
            var spans = new List<(float from, float to)>();
            foreach (Stretch s in stretches)
            {
                if (s.Gap)
                {
                    spans.Add((s.From, s.To));
                    continue;
                }

                float spacing = Spacing(style, MeanHeight(stations, s.From, s.To), rules);
                int count = Math.Max(1, (int)Math.Ceiling(s.Length / spacing - 1e-3f));
                for (int k = 0; k < count; k++)
                {
                    spans.Add((s.From + s.Length * k / count, k == count - 1 ? s.To : s.From + s.Length * (k + 1) / count));
                }
            }

            int main = -1;
            if (archRegion)
            {
                float middle = (archFrom + archTo) * 0.5f;
                main = spans.FindIndex(x => x.from <= middle && x.to >= middle);
            }
            else if (forced.HasValue && forced.Value.IsMovable())
            {
                // The movable span is the one over the navigation channel (the widest one); without boats, the longest.
                main = ChannelSpan(spans, obstacles);
                if (main < 0) main = GrowMain(spans, forced.Value, rules);
            }
            else if (forced.HasValue && forced.Value >= BridgeType.Arch)
            {
                main = GrowMain(spans, forced.Value, rules);
            }

            for (int i = 0; i < spans.Count; i++)
            {
                (float a, float b) = spans[i];
                float length = b - a;
                BridgeType type;
                bool above = false;
                if (forced.HasValue && (forced.Value <= BridgeType.Girder || i == main))
                {
                    type = forced.Value;
                    if (length > rules.MaxSpanOf(type) + 1e-3f)
                    {
                        issues.Add(new BridgeIssue { Kind = BridgeIssueKind.StyleCannotSpan, At = (a + b) * 0.5f, Short = length - rules.MaxSpanOf(type), Type = type });
                    }

                    above = type == BridgeType.Arch && !ArchFitsUnder(stations, obstacles, a, b, rules);
                }
                else
                {
                    type = AutoType(stations, obstacles, a, b, rules);
                    if (length > rules.MaxSpanOf(type) + 1e-3f)
                    {
                        issues.Add(new BridgeIssue { Kind = BridgeIssueKind.SpanTooLong, At = (a + b) * 0.5f, Short = length - rules.MaxSpanOf(type), Type = type });
                    }
                }

                structure.Spans.Add(new BridgeSpan(a, b, type, above));
                structure.Cost += rules.SpanCost(type, length, width, MeanHeight(stations, a, b));
                if (type.IsMovable())
                {
                    structure.Cost += rules.MovableMachineryCost;
                }
                structure.DeckArea += length * (double)width;
                if (type != BridgeType.Viaduct)
                {
                    structure.LongSpanDeckArea += length * (double)width;
                }
            }

            foreach (float pier in structure.Piers)
            {
                structure.PierMetres += Math.Max(0f, DeckAt(stations, pier) - GroundAt(stations, pier));
                if (WetAt(stations, pier))
                {
                    structure.PiersInWater++;
                }
            }

            structure.Cost += structure.PiersInWater * rules.WaterPierCost;
            return structure;
        }

        /// <summary>
        /// The structure cut at the edges of everything no pier may stand on: gaps
        /// (one span each) and free stretches between them. A free stretch shorter
        /// than the shortest span is joined to a gap next to it, or to a neighbour.
        /// </summary>
        static List<Stretch> Stretches(List<BridgeObstacle> obstacles, float from, float to, BridgeRules rules, (float a, float b)? fixedSpan)
        {
            // Zones no pier may stand in, widened by the margin, clipped and merged.
            var zones = new List<(float a, float b)>();
            foreach (BridgeObstacle o in obstacles)
            {
                if (!o.NoPiers)
                {
                    continue;
                }

                float a = Math.Max(from, o.From - rules.PierMargin), b = Math.Min(to, o.To + rules.PierMargin);
                if (b > a)
                {
                    zones.Add((a, b));
                }
            }

            if (fixedSpan.HasValue)
            {
                zones.Add((Math.Max(from, fixedSpan.Value.a), Math.Min(to, fixedSpan.Value.b)));
            }

            zones.Sort((x, y) => x.a != y.a ? x.a.CompareTo(y.a) : x.b.CompareTo(y.b));
            var merged = new List<(float a, float b)>();
            foreach ((float a, float b) z in zones)
            {
                if (merged.Count > 0 && z.a <= merged[merged.Count - 1].b)
                {
                    merged[merged.Count - 1] = (merged[merged.Count - 1].a, Math.Max(merged[merged.Count - 1].b, z.b));
                }
                else
                {
                    merged.Add(z);
                }
            }

            var stretches = new List<Stretch>();
            float at = from;
            foreach ((float a, float b) in merged)
            {
                if (a > at)
                {
                    stretches.Add(new Stretch { From = at, To = a });
                }

                stretches.Add(new Stretch { From = a, To = b, Gap = true });
                at = b;
            }

            if (to > at)
            {
                stretches.Add(new Stretch { From = at, To = to });
            }

            // Fold free stretches too short for a span into a neighbouring gap (or any neighbour).
            bool changed = true;
            while (changed && stretches.Count > 1)
            {
                changed = false;
                for (int i = 0; i < stretches.Count; i++)
                {
                    Stretch s = stretches[i];
                    if (s.Gap || s.Length >= rules.MinSpan || (fixedSpan.HasValue && Touches(s, fixedSpan.Value)))
                    {
                        continue;
                    }

                    bool prevGap = i > 0 && stretches[i - 1].Gap, nextGap = i < stretches.Count - 1 && stretches[i + 1].Gap;
                    int into = prevGap ? i - 1 : nextGap ? i + 1 : i > 0 ? i - 1 : i + 1;
                    Stretch t = stretches[into];
                    t.From = Math.Min(t.From, s.From);
                    t.To = Math.Max(t.To, s.To);
                    stretches[into] = t;
                    stretches.RemoveAt(i);
                    changed = true;
                    break;
                }
            }

            // Two gaps now touching are still two spans with a pier between them, unless one is too short.
            for (int i = stretches.Count - 1; i > 0; i--)
            {
                if (stretches[i].Gap && stretches[i - 1].Gap && Math.Min(stretches[i].Length, stretches[i - 1].Length) < rules.MinSpan)
                {
                    Stretch t = stretches[i - 1];
                    t.To = stretches[i].To;
                    stretches[i - 1] = t;
                    stretches.RemoveAt(i);
                }
            }

            return stretches;
        }

        static bool Touches(in Stretch s, (float a, float b) span) =>
            Math.Abs(s.To - span.a) < 1e-3f || Math.Abs(s.From - span.b) < 1e-3f;

        /// <summary>
        /// Where a deck arch can spring from: the stretch around the deepest ground
        /// where the ground lies at least the arch's rise under the deck. The rise
        /// depends on the span, so it is found by a few rounds of narrowing.
        /// </summary>
        static bool ArchRegion(IReadOnlyList<BridgeStation> stations, float from, float to, BridgeRules rules, out float a, out float b)
        {
            a = b = 0f;
            int deepest = -1;
            for (int k = 0; k < stations.Count; k++)
            {
                if (stations[k].Along > from && stations[k].Along < to && (deepest < 0 || stations[k].Ground < stations[deepest].Ground))
                {
                    deepest = k;
                }
            }

            if (deepest < 0)
            {
                return false;
            }

            // The longer the arch, the higher it rises and the less ground is low enough for it:
            // find the longest arch that fits the ground it springs from.
            int lo = deepest, hi = deepest;
            float Region(float length, out int l, out int h)
            {
                float rise = rules.ArchRise(length), depth = rules.DepthAt(BridgeType.Arch, length);
                bool Low(int k) => stations[k].Ground <= stations[k].Deck - depth - rise;
                l = h = deepest;
                if (!Low(deepest))
                {
                    return -1f;
                }

                while (l > 0 && stations[l - 1].Along >= from && Low(l - 1)) l--;
                while (h < stations.Count - 1 && stations[h + 1].Along <= to && Low(h + 1)) h++;
                return stations[h].Along - stations[l].Along;
            }

            float shortest = rules.MinSpan, longest = Math.Min(to - from, rules.MaxSpanOf(BridgeType.Arch));
            if (Region(shortest, out _, out _) < shortest)
            {
                return false;
            }

            for (int round = 0; round < 24; round++)
            {
                float mid = (shortest + longest) * 0.5f;
                if (Region(mid, out _, out _) >= mid) shortest = mid;
                else longest = mid;
            }

            Region(shortest, out lo, out hi);
            a = stations[lo].Along;
            b = stations[hi].Along;
            return b - a >= rules.MinSpan;
        }

        static float Spacing(BridgeStyle style, float height, BridgeRules rules) => style switch
        {
            BridgeStyle.Viaduct => Math.Min(rules.SpacingAt(height), rules.MaxSpanOf(BridgeType.Viaduct)),
            BridgeStyle.Girder => Math.Max(rules.SpacingAt(height), rules.PreferredMainOf(BridgeType.Girder)),
            _ => rules.SpacingAt(height),
        };

        static BridgeType? Forced(BridgeStyle style) => style switch
        {
            BridgeStyle.Viaduct => BridgeType.Viaduct,
            BridgeStyle.Girder => BridgeType.Girder,
            BridgeStyle.Arch => BridgeType.Arch,
            BridgeStyle.CableStayed => BridgeType.CableStayed,
            BridgeStyle.Suspension => BridgeType.Suspension,
            BridgeStyle.Bascule => BridgeType.Bascule,
            BridgeStyle.Swing => BridgeType.Swing,
            BridgeStyle.VerticalLift => BridgeType.VerticalLift,
            _ => null,
        };

        /// <summary>The span over the middle of the widest navigation channel, or -1 when the bridge crosses none.</summary>
        static int ChannelSpan(List<(float from, float to)> spans, List<BridgeObstacle> obstacles)
        {
            float widest = 0f, middle = 0f;
            foreach (BridgeObstacle o in obstacles)
            {
                if (o.Kind == ObstacleKind.Channel && o.To - o.From > widest)
                {
                    widest = o.To - o.From;
                    middle = (o.From + o.To) * 0.5f;
                }
            }

            return widest > 0f ? spans.FindIndex(x => x.from <= middle && x.to >= middle) : -1;
        }

        /// <summary>
        /// For a signature bridge the player chose: the longest span, grown by
        /// taking in its shorter neighbour while it stays within the type's
        /// preferred main span. Returns the main span's index.
        /// </summary>
        static int GrowMain(List<(float from, float to)> spans, BridgeType type, BridgeRules rules)
        {
            int main = 0;
            for (int i = 1; i < spans.Count; i++)
            {
                if (spans[i].to - spans[i].from > spans[main].to - spans[main].from + 1e-3f)
                {
                    main = i;
                }
            }

            float limit = Math.Max(rules.PreferredMainOf(type), spans[main].to - spans[main].from);
            limit = Math.Min(limit, Math.Max(rules.MaxSpanOf(type), spans[main].to - spans[main].from));
            while (true)
            {
                bool hasLeft = main > 0, hasRight = main < spans.Count - 1;
                if (!hasLeft && !hasRight)
                {
                    break;
                }

                float left = hasLeft ? spans[main - 1].to - spans[main - 1].from : float.MaxValue;
                float right = hasRight ? spans[main + 1].to - spans[main + 1].from : float.MaxValue;
                bool takeLeft = left <= right;
                float grown = spans[main].to - spans[main].from + (takeLeft ? left : right);
                if (grown > limit + 1e-3f)
                {
                    break;
                }

                if (takeLeft)
                {
                    spans[main - 1] = (spans[main - 1].from, spans[main].to);
                    spans.RemoveAt(main);
                    main--;
                }
                else
                {
                    spans[main] = (spans[main].from, spans[main + 1].to);
                    spans.RemoveAt(main + 1);
                }
            }

            return main;
        }

        /// <summary>The cheapest type that spans it: viaduct, girder, a deck arch where the valley has room for one, cable-stayed, suspension.</summary>
        static BridgeType AutoType(IReadOnlyList<BridgeStation> stations, List<BridgeObstacle> obstacles, float from, float to, BridgeRules rules)
        {
            float length = to - from;
            if (length <= rules.MaxSpanOf(BridgeType.Viaduct) + 1e-3f) return BridgeType.Viaduct;
            if (length <= rules.MaxSpanOf(BridgeType.Girder) + 1e-3f) return BridgeType.Girder;
            if (length <= rules.MaxSpanOf(BridgeType.Arch) + 1e-3f && ArchFitsUnder(stations, obstacles, from, to, rules)) return BridgeType.Arch;
            if (length <= rules.MaxSpanOf(BridgeType.CableStayed) + 1e-3f) return BridgeType.CableStayed;
            return BridgeType.Suspension;
        }

        /// <summary>
        /// Whether an arch under the deck fits: from springings on the ground at
        /// both ends, rising to the deck at mid-span, clear of the ground and of
        /// everything under it.
        /// </summary>
        public static bool ArchFitsUnder(IReadOnlyList<BridgeStation> stations, IReadOnlyList<BridgeObstacle> obstacles, float from, float to, BridgeRules rules)
        {
            float length = to - from;
            float rise = rules.ArchRise(length);
            float depth = rules.DepthAt(BridgeType.Arch, length);
            bool Clear(float x)
            {
                float u = (x - from) / length;
                float v = 2f * u - 1f;
                float arch = DeckAt(stations, x) - depth - rise * v * v;
                float under = GroundAt(stations, x);
                foreach (BridgeObstacle o in obstacles)
                {
                    if (x >= o.From && x <= o.To)
                    {
                        under = Math.Max(under, o.Top);
                    }
                }

                // The springings stand on the ground: allow them to sit a little into it.
                return under <= arch + (Math.Abs(v) > 0.9f ? rise * 0.15f : 0.05f);
            }

            if (!Clear(from) || !Clear(to))
            {
                return false;
            }

            foreach (BridgeStation s in stations)
            {
                if (s.Along > from && s.Along < to && !Clear(s.Along))
                {
                    return false;
                }
            }

            foreach (BridgeObstacle o in obstacles)
            {
                if (o.From > from && o.From < to && !Clear(o.From)) return false;
                if (o.To > from && o.To < to && !Clear(o.To)) return false;
            }

            return true;
        }

        // ------------------------------------------------------------------ clearance

        /// <summary>Every obstacle must be cleared by the deck's underside; each shortfall is an issue.</summary>
        static void CheckClearances(IReadOnlyList<BridgeStation> stations, List<BridgeObstacle> obstacles, BridgeDesign design, BridgeRules rules)
        {
            foreach (BridgeObstacle o in obstacles)
            {
                float worst = 0.05f, at = float.NaN;
                void Check(float x)
                {
                    if (!SpanAt(design, x, out BridgeSpan span))
                    {
                        return;
                    }

                    float shortBy = o.Top - Underside(stations, span, x, rules);
                    if (shortBy > worst)
                    {
                        worst = shortBy;
                        at = x;
                    }
                }

                Check(o.From);
                Check(o.To);
                Check((o.From + o.To) * 0.5f);
                foreach (BridgeStation s in stations)
                {
                    if (s.Along > o.From && s.Along < o.To)
                    {
                        Check(s.Along);
                    }
                }

                if (!float.IsNaN(at))
                {
                    design.Issues.Add(new BridgeIssue { Kind = BridgeIssueKind.LowClearance, At = at, Short = worst, Over = o.Kind });
                }
            }
        }

        /// <summary>Height of the deck's underside over a point of a span: haunched girders are deeper near their piers.</summary>
        public static float Underside(IReadOnlyList<BridgeStation> stations, in BridgeSpan span, float x, BridgeRules rules)
        {
            float mid = rules.DepthAt(span.Type, span.Length), pier = rules.DepthOverPier(span.Type, span.Length);
            float v = span.Length > 1e-3f ? 2f * (x - span.From) / span.Length - 1f : 0f;
            float depth = mid + (pier - mid) * v * v;
            return DeckAt(stations, x) - depth;
        }

        static bool SpanAt(BridgeDesign design, float x, out BridgeSpan span)
        {
            foreach (BridgeStructure s in design.Structures)
            {
                foreach (BridgeSpan candidate in s.Spans)
                {
                    if (x >= candidate.From - 1e-3f && x <= candidate.To + 1e-3f)
                    {
                        span = candidate;
                        return true;
                    }
                }
            }

            span = default;
            return false;
        }

        // ------------------------------------------------------------------ profile

        static int Index(IReadOnlyList<BridgeStation> stations, float x)
        {
            int lo = 0, hi = stations.Count - 1;
            if (x <= stations[0].Along) return 0;
            if (x >= stations[hi].Along) return hi - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (stations[mid].Along <= x) lo = mid;
                else hi = mid;
            }

            return lo;
        }

        static float Lerp(IReadOnlyList<BridgeStation> stations, float x, Func<BridgeStation, float> value)
        {
            int k = Index(stations, x);
            BridgeStation a = stations[k], b = stations[Math.Min(k + 1, stations.Count - 1)];
            float run = b.Along - a.Along;
            float t = run > 1e-4f ? Math.Max(0f, Math.Min(1f, (x - a.Along) / run)) : 0f;
            return value(a) + (value(b) - value(a)) * t;
        }

        /// <summary>Road surface height at a distance along the road.</summary>
        public static float DeckAt(IReadOnlyList<BridgeStation> stations, float x) => Lerp(stations, x, s => s.Deck);

        /// <summary>Ground height at a distance along the road.</summary>
        public static float GroundAt(IReadOnlyList<BridgeStation> stations, float x) => Lerp(stations, x, s => s.Ground);

        static bool WetAt(IReadOnlyList<BridgeStation> stations, float x)
        {
            int k = Index(stations, x);
            int nearest = k + 1 < stations.Count && stations[k + 1].Along - x < x - stations[k].Along ? k + 1 : k;
            return stations[nearest].Wet;
        }

        /// <summary>Mean height of the deck above the ground between two distances along the road.</summary>
        public static float MeanHeight(IReadOnlyList<BridgeStation> stations, float from, float to)
        {
            float sum = Math.Max(0f, DeckAt(stations, from) - GroundAt(stations, from)) + Math.Max(0f, DeckAt(stations, to) - GroundAt(stations, to));
            int count = 2;
            foreach (BridgeStation s in stations)
            {
                if (s.Along > from && s.Along < to)
                {
                    sum += Math.Max(0f, s.Deck - s.Ground);
                    count++;
                }
            }

            return sum / count;
        }
    }
}
