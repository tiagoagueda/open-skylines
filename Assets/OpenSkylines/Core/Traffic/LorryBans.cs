using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Politics.Policies;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Core.Traffic
{
    /// <summary>How far a heavy-traffic ban keeps lorries off a road (issue #167).</summary>
    public enum LorryBan : byte
    {
        /// <summary>No ban: lorries drive here as on any road.</summary>
        None = 0,

        /// <summary>
        /// No through lorries ("except for access"): lorries may drive in to load and unload
        /// at a place on the road and back out, but routes avoid it otherwise
        /// (<see cref="LorryBans.AccessPenaltySeconds"/>).
        /// </summary>
        ExceptAccess = 1,

        /// <summary>No lorries at all: routes never enter the road; places on it are served by vans.</summary>
        All = 2,
    }

    /// <summary>
    /// Heavy-traffic and lorry bans (issue #167; docs/design/TRAFFIC.md, "Lorry bans"): kept off
    /// single roads by a traffic order (this store, by the road's persistent id, the key its
    /// lanes are keyed by), or off a whole district by the <c>lorry_ban</c> policy
    /// (<c>PolicyMechanism.LorryBan</c>, issue #318, enacted through politics). A road takes the
    /// stricter of its own ban and its district's (<see cref="For"/>). The lane network
    /// builder turns it into lane permissions: <see cref="LorryBan.All"/> takes
    /// <see cref="VehicleMask.Lorry"/> off the road's lanes (<see cref="AllowedOn"/>), so the
    /// traffic lanes are closed to lorries (<c>Lane.ClosedTo</c>) as a motorway's overtaking lane
    /// is (<see cref="LorryRules"/>, issue #166); <see cref="LorryBan.ExceptAccess"/> marks them
    /// for lorries' access only (<see cref="AccessOnlyOn"/>, <c>Lane.AccessOnlyFor</c>), which the
    /// pathfinder charges a lorry <see cref="AccessPenaltySeconds"/> to enter from a lane that is
    /// not, so lorries drive in only to reach a place there. Vans are cars, never lorries.
    /// <para>
    /// Kept with the map (<c>TerrainMap.LorryBans</c>) and saved in the
    /// <c>traffic.lorry_bans</c> section, in key order, so it is the same on every machine.
    /// Set with <see cref="SetRoad"/> (<c>SetRoadLorryBanCommand</c>, the traffic office's).
    /// </para>
    /// </summary>
    public sealed class LorryBans
    {
        /// <summary>The layout <see cref="Write"/> writes (the <c>traffic.lorry_bans</c> section's version).</summary>
        public const int Version = 1;

        /// <summary>
        /// What entering a road a lorry may use for access only costs a lorry's route, seconds
        /// (from a road it may use freely): through lorries take a detour of up to ten minutes
        /// round it, and a lorry bound for a place there pays it once, whichever way it comes.
        /// </summary>
        public const float AccessPenaltySeconds = 600f;

        readonly SortedDictionary<ulong, LorryBan> m_Roads = new SortedDictionary<ulong, LorryBan>();

        /// <summary>Goes up whenever a ban is set, lifted or read from a save.</summary>
        public uint Revision { get; private set; }

        /// <summary>Roads with a ban of their own, in key order.</summary>
        public IEnumerable<KeyValuePair<ulong, LorryBan>> Roads => m_Roads;

        public int RoadCount => m_Roads.Count;

        /// <summary>Whether no road has a ban of its own.</summary>
        public bool IsEmpty => m_Roads.Count == 0;

        /// <summary>A road's own ban (none when it has none; its district's may still apply).</summary>
        public LorryBan OfRoad(ulong roadKey) => m_Roads.TryGetValue(roadKey, out LorryBan ban) ? ban : LorryBan.None;

        /// <summary>The ban on a road: the stricter of its own and <paramref name="district"/>, its district's (the policy's).</summary>
        public LorryBan For(ulong roadKey, LorryBan district) => Stricter(OfRoad(roadKey), district);

        /// <summary>A <c>lorry_ban</c> policy's value as a ban: 1 no through lorries, 2 (or more) no lorries, else none.</summary>
        public static LorryBan FromPolicyValue(int value) => value <= 0 ? LorryBan.None : value == 1 ? LorryBan.ExceptAccess : LorryBan.All;

        /// <summary>
        /// The ban the policies in force put on a district's roads (<paramref name="district"/> 0:
        /// land in no district, only a city-wide one): the strictest heavy-traffic policy there
        /// (<see cref="PolicyEffects.LorryBan"/>); none without a book.
        /// </summary>
        public static LorryBan DistrictBan(PolicyBook book, PolicyCatalog catalog, byte district) =>
            book == null || catalog == null || book.Count == 0 ? LorryBan.None : FromPolicyValue(PolicyEffects.LorryBan(book, catalog, district));

        /// <summary>Whether any heavy-traffic policy is in force (anywhere).</summary>
        public static bool AnyPolicy(PolicyBook book, PolicyCatalog catalog)
        {
            if (book == null || catalog == null)
            {
                return false;
            }

            foreach (PolicyInForce p in book.All)
            {
                if (catalog.Find(p.Id)?.Mechanism == PolicyMechanism.LorryBan) return true;
            }

            return false;
        }

        /// <summary>
        /// A stamp that changes whenever the roads' bans may have: <paramref name="roads"/>' revision,
        /// the heavy-traffic policies in force (ids, districts, values) and, while any is,
        /// <paramref name="districtRevision"/> (the district layer's and the districts': repainting
        /// moves roads in or out of a banned district). The lanes are rebuilt when it changes.
        /// </summary>
        public static ulong Stamp(LorryBans roads, PolicyBook book, PolicyCatalog catalog, uint districtRevision)
        {
            ulong h = 0xCBF29CE484222325UL ^ (roads?.Revision ?? 0u);
            bool any = false;
            if (book != null && catalog != null)
            {
                foreach (PolicyInForce p in book.All)
                {
                    if (catalog.Find(p.Id)?.Mechanism != PolicyMechanism.LorryBan) continue;
                    foreach (char c in p.Id) h = (h ^ c) * 0x100000001B3UL;
                    h = (h ^ p.District) * 0x100000001B3UL;
                    h = (h ^ (uint)p.Value) * 0x100000001B3UL;
                    any = true;
                }
            }

            return any ? (h ^ districtRevision) * 0x100000001B3UL : h;
        }

        /// <summary>The stricter of two bans.</summary>
        public static LorryBan Stricter(LorryBan a, LorryBan b) => (LorryBan)Math.Max((byte)Clean(a), (byte)Clean(b));

        /// <summary>A ban as stored: unknown values (a newer save) count as <see cref="LorryBan.All"/>.</summary>
        public static LorryBan Clean(LorryBan ban) => ban > LorryBan.All ? LorryBan.All : ban;

        /// <summary>Sets or (with <see cref="LorryBan.None"/>) lifts a road's own ban; whether anything changed.</summary>
        public bool SetRoad(ulong roadKey, LorryBan ban)
        {
            ban = Clean(ban);
            if (OfRoad(roadKey) == ban)
            {
                return false;
            }

            if (ban == LorryBan.None) m_Roads.Remove(roadKey);
            else m_Roads[roadKey] = ban;
            Revision++;
            return true;
        }

        /// <summary>Lifts every ban (a save without the section).</summary>
        public void Clear()
        {
            m_Roads.Clear();
            Revision++;
        }

        /// <summary>Lifts the bans of roads that are gone (<paramref name="exists"/> false for their key); how many.</summary>
        public int Prune(Func<ulong, bool> exists)
        {
            var gone = new List<ulong>();
            foreach (ulong key in m_Roads.Keys)
            {
                if (!exists(key)) gone.Add(key);
            }

            foreach (ulong key in gone) m_Roads.Remove(key);
            if (gone.Count > 0) Revision++;
            return gone.Count;
        }

        /// <summary>
        /// Who may use a road lane under a ban: <see cref="LorryBan.All"/> takes lorries off it;
        /// anything else leaves <paramref name="allowed"/> as it is.
        /// </summary>
        public static VehicleMask AllowedOn(VehicleMask allowed, LorryBan ban) =>
            Clean(ban) == LorryBan.All ? allowed & ~VehicleMask.Lorry : allowed;

        /// <summary>
        /// Who may use a road lane only for access under a ban: lorries, under
        /// <see cref="LorryBan.ExceptAccess"/> on a lane they may use (<paramref name="allowed"/>); none otherwise.
        /// </summary>
        public static VehicleMask AccessOnlyOn(VehicleMask allowed, LorryBan ban) =>
            Clean(ban) == LorryBan.ExceptAccess && (allowed & VehicleMask.Lorry) != 0 ? VehicleMask.Lorry : VehicleMask.None;

        /// <summary>
        /// What a route pays to go from a lane to the next: <see cref="AccessPenaltySeconds"/> when
        /// the next lane is for the vehicle's access only (<paramref name="toAccessOnly"/>) and the
        /// lane it comes from is not (it enters the area); nothing otherwise.
        /// </summary>
        public static float EntryPenalty(bool fromAccessOnly, bool toAccessOnly) =>
            toAccessOnly && !fromAccessOnly ? AccessPenaltySeconds : 0f;

        /// <summary>Writes the roads' bans in key order: key, then ban.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(m_Roads.Count);
            foreach (KeyValuePair<ulong, LorryBan> e in m_Roads)
            {
                w.Write(e.Key);
                w.Write((byte)e.Value);
            }
        }

        /// <summary>Replaces the bans with those <see cref="Write"/> wrote (<paramref name="version"/>: the section's).</summary>
        public void Read(BinaryReader r, int version = Version)
        {
            int roads = r.ReadInt32();
            if (roads < 0 || roads > 10_000_000)
            {
                throw new InvalidDataException($"The save has {roads} roads with a lorry ban.");
            }

            var readRoads = new SortedDictionary<ulong, LorryBan>();
            for (int i = 0; i < roads; i++)
            {
                ulong key = r.ReadUInt64();
                var ban = Clean((LorryBan)r.ReadByte());
                if (ban != LorryBan.None) readRoads[key] = ban;
            }

            m_Roads.Clear();
            foreach (KeyValuePair<ulong, LorryBan> e in readRoads) m_Roads[e.Key] = e.Value;
            Revision++;
        }
    }
}
