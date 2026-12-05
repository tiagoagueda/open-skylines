using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using OpenSquare.Core.Roads.Lanes;

namespace OpenSquare.Core.Roads
{
    /// <summary>
    /// Streets (issue #627): a street is a run of road segments one after the
    /// other, with one id and one name. This is the road network as streets
    /// see it, Unity-free: which segment continues which at a node, how new
    /// segments join streets or start new ones, a street's segments in order,
    /// and the pieces on either side of a node. The game copies its segments
    /// in (<c>StreetEditor</c>), runs this, and writes the result back.
    ///
    /// <para>At a node a segment is continued by the arm that runs on
    /// straightest from it, when each is the other's straightest: of the same
    /// road class, bending at most <see cref="MaxBendDegrees"/>, and of the
    /// same name when both have one (imported streets). Where only two
    /// segments meet (a bend, or a road drawn on from an end) the one goes on
    /// into the other whatever the angle and the class. A roundabout's ring is
    /// never the same street as the roads that meet it.</para>
    /// </summary>
    public sealed class StreetNetwork
    {
        /// <summary>Most a street may bend at a junction and still go on, degrees.</summary>
        public const float MaxBendDegrees = 45f;

        static readonly float s_MinStraightness = (float)Math.Cos(MaxBendDegrees * Math.PI / 180.0);

        /// <summary>One segment as streets see it.</summary>
        public sealed class Piece
        {
            /// <summary>The segment's key (the caller's: an entity index, a persistent id), unique; lower keys are dealt with first.</summary>
            public long Id;

            /// <summary>Its end nodes' keys.</summary>
            public long Start, End;

            /// <summary>The way it leaves each end, on the ground plane (need not be of length 1).</summary>
            public Vector2 StartOut, EndOut;

            public RoadClass Class;

            /// <summary>Part of a roundabout's ring.</summary>
            public bool Ring;

            /// <summary>Its street's name; empty for none yet.</summary>
            public string Name = string.Empty;

            /// <summary>Its street's id; 0 for none yet.</summary>
            public uint Street;

            /// <summary>Metres.</summary>
            public float Length;
        }

        readonly List<Piece> m_Pieces = new List<Piece>();
        readonly Dictionary<long, List<int>> m_AtNode = new Dictionary<long, List<int>>();

        public IReadOnlyList<Piece> Pieces => m_Pieces;

        /// <summary>Adds a segment; returns its index.</summary>
        public int Add(Piece piece)
        {
            int index = m_Pieces.Count;
            m_Pieces.Add(piece);
            m_ByStreet = null;
            Arms(piece.Start, create: true).Add(index);
            if (piece.End != piece.Start) Arms(piece.End, create: true).Add(index);
            return index;
        }

        List<int> Arms(long node, bool create = false)
        {
            if (m_AtNode.TryGetValue(node, out List<int> arms)) return arms;
            if (!create) return s_None;
            arms = new List<int>();
            m_AtNode[node] = arms;
            return arms;
        }

        static readonly List<int> s_None = new List<int>();

        /// <summary>The segments at a node, as indices.</summary>
        public IReadOnlyList<int> At(long node) => Arms(node);

        static Vector2 Out(Piece p, long node)
        {
            Vector2 d = p.Start == node ? p.StartOut : p.EndOut;
            float length = d.Length();
            return length > 1e-6f ? d / length : Vector2.Zero;
        }

        /// <summary>The node at one end of a segment.</summary>
        public long NodeOf(int piece, bool atStart) => atStart ? m_Pieces[piece].Start : m_Pieces[piece].End;

        static bool Named(Piece p) => !string.IsNullOrEmpty(p.Name);

        /// <summary>Whether two segments meeting at a node of <paramref name="arms"/> segments may be one street there, angle apart.</summary>
        static bool Joinable(Piece a, Piece b, int arms)
        {
            if (a.Ring != b.Ring) return false;
            if (Named(a) && Named(b)) return string.Equals(a.Name, b.Name, StringComparison.Ordinal);
            return arms == 2 || a.Class == b.Class;
        }

        /// <summary>The segment at <paramref name="node"/> that runs on straightest from <paramref name="piece"/> and may be its street; -1 for none.</summary>
        int Straightest(int piece, long node)
        {
            List<int> arms = Arms(node);
            Piece p = m_Pieces[piece];
            Vector2 d = Out(p, node);
            int best = -1;
            float bestScore = float.NegativeInfinity;
            foreach (int a in arms)
            {
                if (a == piece) continue;
                Piece other = m_Pieces[a];
                if (other.Start == other.End || !Joinable(p, other, arms.Count)) continue;
                // 1 straight on, -1 straight back.
                float straight = -Vector2.Dot(d, Out(other, node));
                bool sameName = Named(p) && Named(other);
                if (arms.Count > 2 && !sameName && straight < s_MinStraightness) continue;
                if (straight > bestScore + 1e-6f || (Math.Abs(straight - bestScore) <= 1e-6f && best >= 0 && other.Id < m_Pieces[best].Id))
                {
                    best = a;
                    bestScore = straight;
                }
            }

            return best;
        }

        /// <summary>
        /// The segment that continues <paramref name="piece"/>'s street at one of
        /// its ends: each the other's straightest there. -1 for none (a dead end,
        /// a fork's other branch, a road meeting another at a T).
        /// </summary>
        public int Continuation(int piece, bool atStart)
        {
            Piece p = m_Pieces[piece];
            if (p.Start == p.End) return -1;
            long node = atStart ? p.Start : p.End;
            int next = Straightest(piece, node);
            return next >= 0 && Straightest(next, node) == piece ? next : -1;
        }

        /// <summary>Whether a street goes through a node by a segment other than these two (so a new one may not join it there).</summary>
        bool StreetElsewhereAt(long node, uint street, int a, int b)
        {
            foreach (int arm in Arms(node))
            {
                if (arm != a && arm != b && m_Pieces[arm].Street == street) return true;
            }

            return false;
        }

        /// <summary>
        /// Gives every segment without a street one, lowest <see cref="Piece.Id"/>
        /// first. A segment that continues a street (drawn on from its end, or
        /// across a junction straight on) joins it and takes its name; any other
        /// starts a new street, with the next id, which runs on through every
        /// unassigned segment that continues it. Segments with a name (an
        /// import's, an older save's) also join, and run on through, segments
        /// of their name that they touch, at any angle. A new street takes the name its
        /// segments already have (an import's) or, without one,
        /// <paramref name="nameNew"/>'s (the street's id, its first segment and
        /// the names in use). Returns the indices of the segments changed.
        /// </summary>
        public List<int> Assign(Func<uint, Piece, ICollection<string>, string> nameNew)
        {
            m_ByStreet = null;
            var changed = new List<int>();
            var order = new List<int>();
            uint next = 1;
            var names = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < m_Pieces.Count; i++)
            {
                Piece p = m_Pieces[i];
                if (p.Street == 0) order.Add(i);
                else
                {
                    next = Math.Max(next, p.Street + 1);
                    if (Named(p)) names.Add(p.Name);
                }
            }

            if (order.Count == 0) return changed;
            order.Sort((a, b) => m_Pieces[a].Id.CompareTo(m_Pieces[b].Id));
            var run = new List<int>();
            var queue = new Queue<int>();
            foreach (int start in order)
            {
                Piece first = m_Pieces[start];
                if (first.Street != 0) continue;

                uint street = 0;
                string name = string.Empty;
                for (int end = 0; end < 2 && street == 0; end++)
                {
                    int c = Continuation(start, end == 0);
                    if (c < 0 || m_Pieces[c].Street == 0) continue;
                    if (StreetElsewhereAt(NodeOf(start, end == 0), m_Pieces[c].Street, start, c)) continue;
                    street = m_Pieces[c].Street;
                    name = m_Pieces[c].Name ?? string.Empty;
                }

                // A named segment (an import, an older save) joins a street of its name that it touches, at any angle.
                for (int end = 0; end < 2 && street == 0 && Named(first); end++)
                {
                    foreach (int arm in Arms(NodeOf(start, end == 0)))
                    {
                        Piece other = m_Pieces[arm];
                        if (other.Street == 0 || other.Ring != first.Ring || !string.Equals(other.Name, first.Name, StringComparison.Ordinal)) continue;
                        if (street == 0 || other.Street < street) street = other.Street;
                    }

                    if (street != 0) name = first.Name;
                }

                bool fresh = street == 0;
                if (fresh)
                {
                    street = next++;
                    name = first.Name ?? string.Empty;
                }

                // The street runs on through the unassigned segments that continue it, both ways,
                // and through those of its name that touch it.
                run.Clear();
                first.Street = street;
                run.Add(start);
                queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    int x = queue.Dequeue();
                    for (int end = 0; end < 2; end++)
                    {
                        int c = Continuation(x, end == 0);
                        foreach (int arm in Arms(NodeOf(x, end == 0)))
                        {
                            Piece other = m_Pieces[arm];
                            if (other.Street != 0 || other.Start == other.End) continue;
                            bool sameName = name.Length > 0 && string.Equals(other.Name, name, StringComparison.Ordinal) && other.Ring == m_Pieces[x].Ring;
                            if (arm != c && !sameName) continue;
                            if (Named(other) && name.Length > 0 && !sameName) continue;
                            if (name.Length == 0 && Named(other)) name = other.Name;
                            other.Street = street;
                            run.Add(arm);
                            queue.Enqueue(arm);
                        }
                    }
                }

                if (name.Length == 0) name = nameNew?.Invoke(street, first, names) ?? string.Empty;
                if (name.Length > 0) names.Add(name);
                foreach (int r in run)
                {
                    m_Pieces[r].Name = name;
                    changed.Add(r);
                }
            }

            return changed;
        }

        /// <summary>The indices of a street's segments.</summary>
        public List<int> Of(uint street)
        {
            if (m_ByStreet == null)
            {
                // Built once and kept until the next Add or Assign: every street's segments in one pass.
                m_ByStreet = new Dictionary<uint, List<int>>();
                for (int i = 0; i < m_Pieces.Count; i++)
                {
                    if (!m_ByStreet.TryGetValue(m_Pieces[i].Street, out List<int> of)) m_ByStreet[m_Pieces[i].Street] = of = new List<int>();
                    of.Add(i);
                }
            }

            return m_ByStreet.TryGetValue(street, out List<int> list) ? new List<int>(list) : new List<int>();
        }

        Dictionary<uint, List<int>> m_ByStreet;

        /// <summary>Metres between two house numbers on one side of a street (<see cref="HouseNumber"/>).</summary>
        public const float NumberSpacing = 20f;

        /// <summary>
        /// A house number (issue #627): by how far along its street the house
        /// stands from the street's start (<see cref="Ordered"/>), one pair of
        /// numbers every <see cref="NumberSpacing"/> metres, odd on the left
        /// going along the street and even on the right, from 1 and 2.
        /// </summary>
        public static int HouseNumber(float along, bool left)
        {
            int pair = (int)Math.Floor(Math.Max(0f, along) / NumberSpacing);
            return pair * 2 + (left ? 1 : 2);
        }

        /// <summary>Each of a street's segments with how far along the street it begins, metres, and whether it runs the street's way.</summary>
        public Dictionary<int, (float from, bool forward)> Along(uint street)
        {
            var along = new Dictionary<int, (float, bool)>();
            float walked = 0f;
            foreach ((int piece, bool forward) in Ordered(street))
            {
                along[piece] = (walked, forward);
                walked += m_Pieces[piece].Length;
            }

            return along;
        }

        /// <summary>A street's length, metres.</summary>
        public float LengthOf(uint street)
        {
            float length = 0f;
            foreach (int i in Of(street)) length += m_Pieces[i].Length;
            return length;
        }

        /// <summary>
        /// A street's segments in order from one end, each with whether it runs
        /// that way (start to end). It starts at the lowest-keyed segment with
        /// an end no other of the street's segments meets (any, for a loop); a
        /// branch's segments follow once the main run ends.
        /// </summary>
        public List<(int piece, bool forward)> Ordered(uint street)
        {
            List<int> all = Of(street);
            var result = new List<(int, bool)>();
            var seen = new HashSet<int>();
            all.Sort((a, b) => m_Pieces[a].Id.CompareTo(m_Pieces[b].Id));
            while (seen.Count < all.Count)
            {
                // A free end to start from: a segment one of whose ends meets no other segment of the street.
                int begin = -1;
                bool forward = true;
                foreach (int i in all)
                {
                    if (seen.Contains(i)) continue;
                    if (begin < 0)
                    {
                        begin = i;
                        forward = true;
                    }

                    if (!Joins(i, m_Pieces[i].Start, street, seen))
                    {
                        begin = i;
                        forward = true;
                        break;
                    }

                    if (!Joins(i, m_Pieces[i].End, street, seen))
                    {
                        begin = i;
                        forward = false;
                        break;
                    }
                }

                int at = begin;
                while (at >= 0)
                {
                    seen.Add(at);
                    result.Add((at, forward));
                    long node = forward ? m_Pieces[at].End : m_Pieces[at].Start;
                    int next = -1;
                    foreach (int arm in Arms(node))
                    {
                        if (seen.Contains(arm) || m_Pieces[arm].Street != street) continue;
                        if (next < 0 || m_Pieces[arm].Id < m_Pieces[next].Id) next = arm;
                    }

                    if (next >= 0) forward = m_Pieces[next].Start == node;
                    at = next;
                }
            }

            return result;
        }

        /// <summary>Whether another unseen segment of the street meets this one at a node.</summary>
        bool Joins(int piece, long node, uint street, HashSet<int> seen)
        {
            foreach (int arm in Arms(node))
            {
                if (arm != piece && !seen.Contains(arm) && m_Pieces[arm].Street == street) return true;
            }

            return false;
        }

        /// <summary>
        /// The segments of <paramref name="piece"/>'s street on its side of
        /// <paramref name="node"/>: all those reached from it without going
        /// through that node. What splitting the street there takes away.
        /// </summary>
        public List<int> SideOf(int piece, long node)
        {
            uint street = m_Pieces[piece].Street;
            var side = new List<int> { piece };
            var seen = new HashSet<int> { piece };
            var queue = new Queue<int>();
            queue.Enqueue(piece);
            while (queue.Count > 0)
            {
                Piece x = m_Pieces[queue.Dequeue()];
                foreach (long end in new[] { x.Start, x.End })
                {
                    if (end == node) continue;
                    foreach (int arm in Arms(end))
                    {
                        if (m_Pieces[arm].Street != street || !seen.Add(arm)) continue;
                        side.Add(arm);
                        queue.Enqueue(arm);
                    }
                }
            }

            side.Sort();
            return side;
        }

        /// <summary>Whether two streets meet at a node.</summary>
        public bool Touch(uint a, uint b)
        {
            foreach (List<int> arms in m_AtNode.Values)
            {
                bool hasA = false, hasB = false;
                foreach (int arm in arms)
                {
                    hasA |= m_Pieces[arm].Street == a;
                    hasB |= m_Pieces[arm].Street == b;
                }

                if (hasA && hasB) return true;
            }

            return false;
        }

        // ---------- Saving ----------

        /// <summary>Format of <see cref="Write"/> (the street-names section's version).</summary>
        public const int Version = 2;

        /// <summary>
        /// Writes streets: each street's id and name, in id order, then each
        /// segment's key and street, in key order. Version 2 of the street-names
        /// section (version 1 is <see cref="StreetNames.Write"/>: names by segment).
        /// </summary>
        public static void Write(BinaryWriter w, IEnumerable<KeyValuePair<uint, string>> streets, IEnumerable<KeyValuePair<long, uint>> segments)
        {
            var named = new List<KeyValuePair<uint, string>>();
            foreach (KeyValuePair<uint, string> s in streets)
            {
                if (s.Key != 0) named.Add(new KeyValuePair<uint, string>(s.Key, StreetNames.Clean(s.Value)));
            }

            named.Sort((a, b) => a.Key.CompareTo(b.Key));
            var members = new List<KeyValuePair<long, uint>>();
            foreach (KeyValuePair<long, uint> m in segments)
            {
                if (m.Value != 0) members.Add(m);
            }

            members.Sort((a, b) => a.Key.CompareTo(b.Key));
            w.Write(named.Count);
            foreach (KeyValuePair<uint, string> s in named)
            {
                w.Write(s.Key);
                w.Write(s.Value);
            }

            w.Write(members.Count);
            foreach (KeyValuePair<long, uint> m in members)
            {
                w.Write(m.Key);
                w.Write(m.Value);
            }
        }

        /// <summary>
        /// Reads what <see cref="Write"/> wrote: the streets' names by id (cleaned)
        /// and the segments' streets by key. A count the stream cannot hold is
        /// refused before anything is read; a segment of a street not listed is dropped.
        /// </summary>
        public static void Read(BinaryReader r, out Dictionary<uint, string> streets, out List<KeyValuePair<long, uint>> segments)
        {
            int count = r.ReadInt32();
            Check(r, count, 5);
            streets = new Dictionary<uint, string>(Math.Min(count, 4096));
            for (int i = 0; i < count; i++)
            {
                uint id = r.ReadUInt32();
                string name = StreetNames.Clean(r.ReadString());
                if (id != 0) streets[id] = name;
            }

            count = r.ReadInt32();
            Check(r, count, 12);
            segments = new List<KeyValuePair<long, uint>>(Math.Min(count, 4096));
            for (int i = 0; i < count; i++)
            {
                long key = r.ReadInt64();
                uint street = r.ReadUInt32();
                if (streets.ContainsKey(street)) segments.Add(new KeyValuePair<long, uint>(key, street));
            }
        }

        static void Check(BinaryReader r, int count, int least)
        {
            long left = r.BaseStream.CanSeek ? r.BaseStream.Length - r.BaseStream.Position : long.MaxValue;
            if (count < 0 || count > StreetNames.MaxNames || (long)count * least > left) throw new InvalidDataException($"Bad street count {count}.");
        }
    }
}
