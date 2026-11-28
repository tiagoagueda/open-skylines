using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Politics.Policies
{
    /// <summary>
    /// The policies a game knows, by id: the built-in ones (<see cref="PolicyDefaults"/>) and
    /// those of the loaded packages (a package's policy with a built-in's id replaces it; a
    /// later package's replaces an earlier one's).
    /// </summary>
    public sealed class PolicyCatalog
    {
        readonly SortedDictionary<string, PolicyDefinition> m_ById = new SortedDictionary<string, PolicyDefinition>(StringComparer.Ordinal);
        readonly List<string> m_Order = new List<string>();

        /// <summary>A catalogue of the built-in policies.</summary>
        public static PolicyCatalog WithDefaults()
        {
            var c = new PolicyCatalog();
            foreach (PolicyDefinition d in PolicyDefaults.All()) c.Add(d);
            return c;
        }

        /// <summary>Every policy, built-in ones first, then in the order packages added them.</summary>
        public IEnumerable<PolicyDefinition> All
        {
            get
            {
                foreach (string id in m_Order) yield return m_ById[id];
            }
        }

        public int Count => m_ById.Count;

        public PolicyDefinition Find(string id) => id != null && m_ById.TryGetValue(id, out PolicyDefinition d) ? d : null;

        public bool Contains(string id) => Find(id) != null;

        /// <summary>Adds a policy, or replaces the one with its id (keeping its place in the list).</summary>
        public void Add(PolicyDefinition d)
        {
            if (d == null || string.IsNullOrEmpty(d.Id))
            {
                throw new ArgumentException("A policy needs an id.");
            }

            if (!m_ById.ContainsKey(d.Id)) m_Order.Add(d.Id);
            m_ById[d.Id] = d;
        }
    }

    /// <summary>
    /// The running game's policies: what is defined (<see cref="Catalog"/>) and what is in
    /// force (<see cref="Book"/>). <see cref="BeginGame"/> starts each game (new or loaded)
    /// with none in force; the <c>politics.policies</c> save section then reads the saved ones.
    /// </summary>
    public static class PolicySession
    {
        static PolicyCatalog s_Catalog = PolicyCatalog.WithDefaults();

        public static PolicyCatalog Catalog => s_Catalog;

        public static PolicyBook Book { get; } = new PolicyBook();

        /// <summary>A new or loaded game: nothing in force, and these definitions (the built-in ones when null).</summary>
        public static void BeginGame(PolicyCatalog catalog = null)
        {
            s_Catalog = catalog ?? PolicyCatalog.WithDefaults();
            Book.Clear();
        }

        /// <summary>The definition of a policy in force, or null when no package defines it.</summary>
        public static PolicyDefinition Find(string id) => s_Catalog.Find(id);
    }
}
