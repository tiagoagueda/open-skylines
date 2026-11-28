using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Disasters
{
    /// <summary>
    /// Ids of the map features disasters need (<see cref="DisasterKind.Needs"/>).
    /// The disaster session fills the built-in ones from the map; a disaster's
    /// own code may add features (<see cref="DisasterSite.Builders"/>), with a
    /// new id here or its own string.
    /// </summary>
    public static class DisasterFeatures
    {
        /// <summary>Land next to the sea (built in: from the terrain and the sea level).</summary>
        public const string Coast = "coast";

        /// <summary>A river line (built in: the river reaches, weighted by flow).</summary>
        public const string River = "river";

        /// <summary>A finished dam (built in: the dams; <see cref="DisasterSpot.TargetId"/> is the dam's id).</summary>
        public const string Dam = "dam";

        /// <summary>Steep slopes (built in: from the terrain).</summary>
        public const string Slope = "slope";

        /// <summary>An active fault or seismic zone (from geology; added by the earthquake).</summary>
        public const string Fault = "fault";

        /// <summary>A volcano (from geology; added by the volcano).</summary>
        public const string Volcano = "volcano";

        /// <summary>Forest or scrub that can burn (added by the wildfire).</summary>
        public const string Vegetation = "vegetation";

        /// <summary>People living on the map (built in: the map's centre while anyone lives there; added to by the epidemic).</summary>
        public const string People = "people";
    }

    /// <summary>One place a feature is at, with how much of it there is (spots are picked in proportion to <see cref="Weight"/>).</summary>
    public struct DisasterSpot
    {
        public float X, Z;
        public float Weight;

        /// <summary>The id of the thing there (a dam), or -1.</summary>
        public int TargetId;

        public DisasterSpot(float x, float z, float weight = 1f, int targetId = -1)
        {
            X = x;
            Z = z;
            Weight = weight;
            TargetId = targetId;
        }
    }

    /// <summary>
    /// What the map offers disasters: its bounds and where each feature is.
    /// Worked out from saved state (the terrain, rivers, dams), so it is the
    /// same on every machine; the session rebuilds it once a game day
    /// (<see cref="Builders"/> fill it) and the scheduler reads it.
    /// </summary>
    public sealed class DisasterSite
    {
        readonly SortedDictionary<string, List<DisasterSpot>> m_Spots = new SortedDictionary<string, List<DisasterSpot>>(StringComparer.Ordinal);

        /// <summary>The map's playable bounds, metres.</summary>
        public float MinX, MinZ, MaxX, MaxZ;

        public DisasterSite() { }

        public DisasterSite(float minX, float minZ, float maxX, float maxZ)
        {
            MinX = minX;
            MinZ = minZ;
            MaxX = maxX;
            MaxZ = maxZ;
        }

        /// <summary>The features the map has, in order.</summary>
        public IEnumerable<string> Features => m_Spots.Keys;

        /// <summary>Whether the map has any spot of a feature.</summary>
        public bool Has(string feature) => feature != null && m_Spots.TryGetValue(feature, out List<DisasterSpot> s) && s.Count > 0;

        /// <summary>The spots of a feature (empty when none).</summary>
        public IReadOnlyList<DisasterSpot> SpotsOf(string feature) =>
            feature != null && m_Spots.TryGetValue(feature, out List<DisasterSpot> s) ? s : (IReadOnlyList<DisasterSpot>)Array.Empty<DisasterSpot>();

        /// <summary>Adds a spot of a feature. Add in a fixed order (the picks depend on it).</summary>
        public void Add(string feature, DisasterSpot spot)
        {
            if (string.IsNullOrEmpty(feature) || !(spot.Weight > 0)) return;
            if (!m_Spots.TryGetValue(feature, out List<DisasterSpot> list)) m_Spots[feature] = list = new List<DisasterSpot>();
            list.Add(spot);
        }

        /// <summary>Adds a spot of a feature.</summary>
        public void Add(string feature, float x, float z, float weight = 1f, int targetId = -1) => Add(feature, new DisasterSpot(x, z, weight, targetId));

        /// <summary>Total weight of a feature's spots (how much of it the map has).</summary>
        public double Amount(string feature)
        {
            double sum = 0;
            foreach (DisasterSpot s in SpotsOf(feature)) sum += s.Weight;
            return sum;
        }

        /// <summary>Picks a spot of a feature in proportion to the weights.</summary>
        public bool TryPick(string feature, ref DisasterRandom random, out DisasterSpot spot)
        {
            spot = default;
            IReadOnlyList<DisasterSpot> spots = SpotsOf(feature);
            if (spots.Count == 0) return false;
            double total = Amount(feature);
            double u = random.NextDouble() * total;
            foreach (DisasterSpot s in spots)
            {
                u -= s.Weight;
                if (u < 0)
                {
                    spot = s;
                    return true;
                }
            }

            spot = spots[spots.Count - 1];
            return true;
        }

        /// <summary>Forgets every spot.</summary>
        public void Clear() => m_Spots.Clear();

        /// <summary>Whether a point is on the map.</summary>
        public bool Contains(float x, float z) => x >= MinX && x <= MaxX && z >= MinZ && z <= MaxZ;

        // ------------------------------------------------------------------ saving

        /// <summary>Most features and spots a saved site may hold (a damaged save is refused, not allocated).</summary>
        public const int MaxSavedFeatures = 1024, MaxSavedSpots = 1 << 20;

        /// <summary>
        /// The site as built (issue #537: saved, so a load goes on with the day's site instead of building it again
        /// from that moment's dams, rivers and buildings): the bounds, then each feature in name order with its
        /// spots in the order they were added (x, z, weight, target id).
        /// </summary>
        public void Write(System.IO.BinaryWriter w)
        {
            w.Write(MinX);
            w.Write(MinZ);
            w.Write(MaxX);
            w.Write(MaxZ);
            w.Write(m_Spots.Count);
            foreach (KeyValuePair<string, List<DisasterSpot>> f in m_Spots)
            {
                w.Write(f.Key);
                w.Write(f.Value.Count);
                foreach (DisasterSpot s in f.Value)
                {
                    w.Write(s.X);
                    w.Write(s.Z);
                    w.Write(s.Weight);
                    w.Write(s.TargetId);
                }
            }
        }

        /// <summary>Reads what <see cref="Write"/> wrote.</summary>
        public static DisasterSite Read(System.IO.BinaryReader r)
        {
            var site = new DisasterSite(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            int features = r.ReadInt32();
            if (features < 0 || features > MaxSavedFeatures) throw new System.IO.InvalidDataException("The disaster site's features are damaged.");
            int total = 0;
            for (int k = 0; k < features; k++)
            {
                string name = r.ReadString();
                int spots = r.ReadInt32();
                if (spots < 0 || spots > MaxSavedSpots - total) throw new System.IO.InvalidDataException("The disaster site's spots are damaged.");
                total += spots;
                for (int i = 0; i < spots; i++)
                {
                    site.Add(name, new DisasterSpot(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadInt32()));
                }
            }

            return site;
        }

        // ------------------------------------------------------------------ builders

        static readonly SortedDictionary<string, Action<DisasterSite>> s_Builders = new SortedDictionary<string, Action<DisasterSite>>(StringComparer.Ordinal);

        /// <summary>
        /// The code that fills a site, by a name of its own ("core.coast",
        /// "earthquake.faults"), run in name order each time the session
        /// rebuilds the site. A disaster adds its feature's builder once
        /// (registering the same name again replaces it). Builders read saved
        /// state only, never the frame or the camera.
        /// </summary>
        public static IEnumerable<KeyValuePair<string, Action<DisasterSite>>> Builders => s_Builders;

        public static void RegisterBuilder(string name, Action<DisasterSite> build)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("A builder needs a name.", nameof(name));
            if (build == null) s_Builders.Remove(name);
            else s_Builders[name] = build;
        }

        public static void UnregisterBuilder(string name)
        {
            if (name != null) s_Builders.Remove(name);
        }

        /// <summary>Clears the site and runs every builder on it. A builder that throws is skipped (its feature stays missing).</summary>
        public void Rebuild(Action<string, Exception> onError = null)
        {
            Clear();
            foreach (KeyValuePair<string, Action<DisasterSite>> b in s_Builders)
            {
                try
                {
                    b.Value(this);
                }
                catch (Exception e)
                {
                    onError?.Invoke(b.Key, e);
                }
            }
        }
    }
}
