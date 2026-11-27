using System.Collections.Generic;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// Binary min-heap ordered by a primary key, then a tie-breaker, so equal
    /// keys always come out in the same order and runs stay deterministic.
    /// </summary>
    public sealed class MinHeap<TKey, TValue>
    {
        readonly List<(TKey key, long tie, TValue value)> m_Items = new();
        readonly IComparer<TKey> m_Comparer;

        public MinHeap(IComparer<TKey> comparer = null)
        {
            m_Comparer = comparer ?? Comparer<TKey>.Default;
        }

        public int Count => m_Items.Count;

        /// <summary>Every entry, in no particular order (for saving: sort by key and tie-breaker).</summary>
        public IReadOnlyList<(TKey key, long tie, TValue value)> Items => m_Items;

        public void Clear() => m_Items.Clear();

        public void Push(TKey key, long tie, TValue value)
        {
            m_Items.Add((key, tie, value));
            int i = m_Items.Count - 1;
            while (i > 0)
            {
                int parent = (i - 1) >> 1;
                if (!Less(i, parent))
                {
                    break;
                }

                Swap(i, parent);
                i = parent;
            }
        }

        public TKey PeekKey() => m_Items[0].key;

        public TValue Pop(out TKey key)
        {
            var top = m_Items[0];
            int last = m_Items.Count - 1;
            m_Items[0] = m_Items[last];
            m_Items.RemoveAt(last);
            int i = 0;
            int count = m_Items.Count;
            while (true)
            {
                int left = 2 * i + 1;
                if (left >= count)
                {
                    break;
                }

                int smallest = left + 1 < count && Less(left + 1, left) ? left + 1 : left;
                if (!Less(smallest, i))
                {
                    break;
                }

                Swap(i, smallest);
                i = smallest;
            }

            key = top.key;
            return top.value;
        }

        bool Less(int a, int b)
        {
            int c = m_Comparer.Compare(m_Items[a].key, m_Items[b].key);
            return c < 0 || c == 0 && m_Items[a].tie < m_Items[b].tie;
        }

        void Swap(int a, int b) => (m_Items[a], m_Items[b]) = (m_Items[b], m_Items[a]);
    }
}
