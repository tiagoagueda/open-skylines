using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Politics.Policies
{
    /// <summary>One policy in force: where, at what value, since when.</summary>
    public struct PolicyInForce
    {
        public string Id;

        /// <summary>The district it is in force in; 0 for the whole municipality.</summary>
        public byte District;

        /// <summary>Its value, in its mechanism's unit (0 for a policy without one).</summary>
        public int Value;

        /// <summary>The calendar day it was enacted (or its value last changed).</summary>
        public long SinceDay;

        public bool CityWide => District == 0;
    }

    /// <summary>
    /// The policies in force (issue #318): game state, changed only by enacting and repealing
    /// them (the policy commands, once politics approves), kept in (id, district) order so it
    /// writes the same bytes on every machine. A policy may be in force city-wide and in some
    /// districts at once: a district's own entry is what holds there (<see cref="At"/>).
    /// Saved in the <c>politics.policies</c> section (<see cref="Write"/>).
    /// </summary>
    public sealed class PolicyBook
    {
        /// <summary>The layout <see cref="Write"/> writes (the section's version).</summary>
        public const int SaveVersion = 1;

        readonly List<PolicyInForce> m_InForce = new List<PolicyInForce>();

        /// <summary>The modal filters each district's low-traffic neighbourhood put up, so repealing it takes down only those.</summary>
        readonly SortedDictionary<byte, List<PolicyFilter>> m_Filters = new SortedDictionary<byte, List<PolicyFilter>>();

        /// <summary>The filters a district's low-traffic neighbourhood put up (<see cref="LowTrafficPlan"/>), in road order; empty for none.</summary>
        public IReadOnlyList<PolicyFilter> FiltersOf(byte district) =>
            m_Filters.TryGetValue(district, out List<PolicyFilter> f) ? f : (IReadOnlyList<PolicyFilter>)Array.Empty<PolicyFilter>();

        /// <summary>Notes the filters a district's low-traffic neighbourhood put up (none forgets them).</summary>
        public void SetFilters(byte district, IEnumerable<PolicyFilter> filters)
        {
            var list = new List<PolicyFilter>(filters ?? Array.Empty<PolicyFilter>());
            list.Sort((a, b) => a.Road != b.Road ? a.Road.CompareTo(b.Road) : a.AtStart.CompareTo(b.AtStart));
            if (list.Count == 0) m_Filters.Remove(district);
            else m_Filters[district] = list;
            Revision++;
        }

        /// <summary>Goes up whenever a policy is enacted, changed, repealed or read from a save.</summary>
        public uint Revision { get; private set; }

        /// <summary>Every policy in force, by id then district.</summary>
        public IReadOnlyList<PolicyInForce> All => m_InForce;

        public int Count => m_InForce.Count;

        static int Compare(string idA, byte districtA, string idB, byte districtB)
        {
            int c = string.CompareOrdinal(idA, idB);
            return c != 0 ? c : districtA.CompareTo(districtB);
        }

        int IndexOf(string id, byte district)
        {
            int lo = 0, hi = m_InForce.Count - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                int c = Compare(m_InForce[mid].Id, m_InForce[mid].District, id, district);
                if (c == 0) return mid;
                if (c < 0) lo = mid + 1;
                else hi = mid - 1;
            }

            return ~lo;
        }

        /// <summary>The entry for exactly this policy and district (0: the city-wide one).</summary>
        public bool TryGet(string id, byte district, out PolicyInForce entry)
        {
            int i = id == null ? -1 : IndexOf(id, district);
            entry = i >= 0 ? m_InForce[i] : default;
            return i >= 0;
        }

        public bool IsInForce(string id, byte district) => TryGet(id, district, out _);

        /// <summary>
        /// What holds at a place in <paramref name="district"/> (0 for land in no district): the
        /// district's own entry, else the city-wide one.
        /// </summary>
        public bool At(string id, byte district, out PolicyInForce entry) =>
            district != 0 && TryGet(id, district, out entry) || TryGet(id, 0, out entry);

        /// <summary>Puts a policy in force (or changes its value); whether anything changed.</summary>
        public bool Enact(string id, byte district, int value, long day)
        {
            if (string.IsNullOrEmpty(id))
            {
                throw new ArgumentException("A policy needs an id.", nameof(id));
            }

            int i = IndexOf(id, district);
            if (i >= 0)
            {
                if (m_InForce[i].Value == value)
                {
                    return false;
                }

                m_InForce[i] = new PolicyInForce { Id = id, District = district, Value = value, SinceDay = day };
            }
            else
            {
                m_InForce.Insert(~i, new PolicyInForce { Id = id, District = district, Value = value, SinceDay = day });
            }

            Revision++;
            return true;
        }

        /// <summary>Repeals a policy where it is in force; whether it was.</summary>
        public bool Repeal(string id, byte district)
        {
            int i = id == null ? -1 : IndexOf(id, district);
            if (i < 0)
            {
                return false;
            }

            m_InForce.RemoveAt(i);
            Revision++;
            return true;
        }

        /// <summary>Drops every policy of a district that is gone (its number may be given to a new one); the ids dropped.</summary>
        public List<string> RemoveDistrict(byte district)
        {
            var gone = new List<string>();
            if (district == 0)
            {
                return gone;
            }

            for (int i = m_InForce.Count - 1; i >= 0; i--)
            {
                if (m_InForce[i].District == district)
                {
                    gone.Insert(0, m_InForce[i].Id);
                    m_InForce.RemoveAt(i);
                }
            }

            // Filters a neighbourhood put up stay on the streets as the city's own.
            if (m_Filters.Remove(district) || gone.Count > 0) Revision++;
            return gone;
        }

        /// <summary>The districts (and 0 for city-wide) where a policy is in force, in order.</summary>
        public List<byte> WhereInForce(string id)
        {
            var where = new List<byte>();
            foreach (PolicyInForce p in m_InForce)
            {
                if (p.Id == id) where.Add(p.District);
            }

            return where;
        }

        public void Clear()
        {
            m_InForce.Clear();
            m_Filters.Clear();
            Revision++;
        }

        /// <summary>
        /// Writes every policy in force, in order: id, district, value, day; then the filters
        /// low-traffic neighbourhoods put up, by district: road key, which end.
        /// </summary>
        public void Write(BinaryWriter w)
        {
            w.Write(m_InForce.Count);
            foreach (PolicyInForce p in m_InForce)
            {
                w.Write(p.Id);
                w.Write(p.District);
                w.Write(p.Value);
                w.Write(p.SinceDay);
            }

            w.Write(m_Filters.Count);
            foreach (KeyValuePair<byte, List<PolicyFilter>> e in m_Filters)
            {
                w.Write(e.Key);
                w.Write(e.Value.Count);
                foreach (PolicyFilter f in e.Value)
                {
                    w.Write(f.Road);
                    w.Write(f.AtStart);
                }
            }
        }

        /// <summary>
        /// Replaces the policies with those <see cref="Write"/> wrote. Policies no definition
        /// knows any more (a package was removed) are dropped with a warning when
        /// <paramref name="known"/> is given.
        /// </summary>
        public void Read(BinaryReader r, int version = SaveVersion, Func<string, bool> known = null, List<string> warnings = null)
        {
            int count = r.ReadInt32();
            if (count < 0 || count > 100_000)
            {
                throw new InvalidDataException($"The save has {count} policies in force.");
            }

            var read = new List<PolicyInForce>(count);
            for (int k = 0; k < count; k++)
            {
                var p = new PolicyInForce { Id = r.ReadString(), District = r.ReadByte(), Value = r.ReadInt32(), SinceDay = r.ReadInt64() };
                if (string.IsNullOrEmpty(p.Id))
                {
                    throw new InvalidDataException("The save has a policy in force with no id.");
                }

                if (known != null && !known(p.Id))
                {
                    warnings?.Add($"The policy '{p.Id}' was in force, but no loaded package defines it any more; it was dropped.");
                    continue;
                }

                read.Add(p);
            }

            read.Sort((a, b) => Compare(a.Id, a.District, b.Id, b.District));
            for (int k = read.Count - 1; k > 0; k--)
            {
                if (Compare(read[k].Id, read[k].District, read[k - 1].Id, read[k - 1].District) == 0) read.RemoveAt(k);
            }

            int districts = r.ReadInt32();
            if (districts < 0 || districts > 255)
            {
                throw new InvalidDataException($"The save has filters for {districts} low-traffic neighbourhoods.");
            }

            var filters = new SortedDictionary<byte, List<PolicyFilter>>();
            for (int k = 0; k < districts; k++)
            {
                byte district = r.ReadByte();
                int n = r.ReadInt32();
                if (n < 0 || n > 1_000_000)
                {
                    throw new InvalidDataException($"The save has {n} filters in one low-traffic neighbourhood.");
                }

                var list = new List<PolicyFilter>(n);
                for (int f = 0; f < n; f++) list.Add(new PolicyFilter(r.ReadUInt64(), r.ReadBoolean()));
                if (list.Count > 0) filters[district] = list;
            }

            m_InForce.Clear();
            m_InForce.AddRange(read);
            m_Filters.Clear();
            foreach (KeyValuePair<byte, List<PolicyFilter>> e in filters) m_Filters[e.Key] = e.Value;
            Revision++;
        }
    }
}
