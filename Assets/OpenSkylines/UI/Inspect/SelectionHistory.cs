using System;
using System.Collections.Generic;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The selected card's history (issue #458): what was looked at, in
    /// order, with a place in it, like a browser's back and forward. Opening
    /// something new drops what was ahead of the place; opening what is
    /// shown already changes nothing. The trail is the last few entries up
    /// to the place (school &gt; pupil &gt; household). Unity-free, tested in
    /// .NET (<c>SelectionHistoryTests</c>).
    /// </summary>
    public sealed class SelectionHistory<T>
    {
        readonly List<T> m_Items = new List<T>();
        readonly Func<T, T, bool> m_Same;
        int m_At = -1;

        /// <summary>Entries kept; the oldest go first.</summary>
        public readonly int Capacity;

        public SelectionHistory(Func<T, T, bool> same, int capacity = 32)
        {
            m_Same = same ?? throw new ArgumentNullException(nameof(same));
            Capacity = Math.Max(1, capacity);
        }

        public int Count => m_Items.Count;

        /// <summary>The place in the history (-1 while empty).</summary>
        public int Index => m_At;

        public bool HasCurrent => m_At >= 0;

        public T Current => m_At >= 0 ? m_Items[m_At] : default;

        public bool CanGoBack => m_At > 0;

        public bool CanGoForward => m_At >= 0 && m_At < m_Items.Count - 1;

        public T this[int index] => m_Items[index];

        /// <summary>Looks at <paramref name="item"/>: after the place, dropping what was ahead of it.</summary>
        public void Open(T item)
        {
            if (m_At >= 0 && m_Same(m_Items[m_At], item))
            {
                m_Items[m_At] = item;
                return;
            }

            if (m_At < m_Items.Count - 1) m_Items.RemoveRange(m_At + 1, m_Items.Count - m_At - 1);
            m_Items.Add(item);
            if (m_Items.Count > Capacity) m_Items.RemoveRange(0, m_Items.Count - Capacity);
            m_At = m_Items.Count - 1;
        }

        /// <summary>One step back; false at the start.</summary>
        public bool Back()
        {
            if (!CanGoBack) return false;
            m_At--;
            return true;
        }

        /// <summary>One step forward; false at the end.</summary>
        public bool Forward()
        {
            if (!CanGoForward) return false;
            m_At++;
            return true;
        }

        /// <summary>Jumps to an entry of the history (a click on the trail).</summary>
        public bool GoTo(int index)
        {
            if (index < 0 || index >= m_Items.Count) return false;
            m_At = index;
            return true;
        }

        /// <summary>
        /// Drops the entries <paramref name="gone"/> says no longer exist (a
        /// demolished building), keeping the place on the nearest earlier
        /// entry that does. Returns how many went.
        /// </summary>
        public int RemoveAll(Predicate<T> gone)
        {
            int removed = 0;
            for (int i = m_Items.Count - 1; i >= 0; i--)
            {
                if (!gone(m_Items[i])) continue;
                m_Items.RemoveAt(i);
                removed++;
                if (i <= m_At) m_At--;
            }

            if (m_At < 0 && m_Items.Count > 0) m_At = 0;
            return removed;
        }

        /// <summary>The indices of the trail: at most <paramref name="length"/> entries ending at the place, oldest first.</summary>
        public List<int> Trail(int length)
        {
            var trail = new List<int>();
            if (m_At < 0) return trail;
            for (int i = Math.Max(0, m_At - Math.Max(1, length) + 1); i <= m_At; i++) trail.Add(i);
            return trail;
        }

        /// <summary>Forgets everything (a city ends).</summary>
        public void Clear()
        {
            m_Items.Clear();
            m_At = -1;
        }
    }
}
