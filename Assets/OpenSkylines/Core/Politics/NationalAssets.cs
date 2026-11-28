using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Core.Politics
{
    /// <summary>Who holds a national asset after god mode bought or sold it (issue #330). Append only: saved.</summary>
    public enum AssetHolder : byte
    {
        /// <summary>The player's municipality (a shared service counts as the municipality's).</summary>
        Municipality,
        /// <summary>An association of municipalities or a metropolitan authority.</summary>
        Region,
        State,
        /// <summary>A private company: a concession or a privatisation.</summary>
        Private,
    }

    /// <summary>The kinds of national assets god mode trades, each under its state permission.</summary>
    public enum NationalAssetGroup : byte
    {
        /// <summary>A road class (<c>roads.motorway</c>): <see cref="Permissions.StateRoads"/>.</summary>
        Roads,
        /// <summary>A kind of railway line (<c>rail.high_speed</c>): <see cref="Permissions.StateRail"/>.</summary>
        Rail,
        /// <summary>A utility layer (<c>utilities.power.transmission</c>, the national grid): <see cref="Permissions.StateGrid"/>.</summary>
        Utilities,
        /// <summary>A public service category (<c>services.health</c>): <see cref="Permissions.StateServices"/>.</summary>
        Services,
    }

    /// <summary>One sale or purchase, as it was made.</summary>
    public sealed class AssetDeal
    {
        public long CalendarMs;
        public string Key;
        public AssetHolder From;
        public AssetHolder To;

        /// <summary>What the buyer paid the seller, cents.</summary>
        public long PriceCents;
    }

    /// <summary>
    /// The national assets god mode has bought or sold (issue #330,
    /// docs/POLITICS.md "National assets"). Ownership in the game is by kind,
    /// from the ruleset (road classes, rail kinds, utility layers, service
    /// categories); a deal moves a whole kind from one holder to another, as
    /// a privatisation or a nationalisation does: the motorways to a private
    /// concession, the high-voltage grid to the municipality, the hospitals
    /// back to the state. The state is always the buyer or the seller.
    /// The ruleset's owner queries (<see cref="RoadCostRules.OwnerOf"/>,
    /// <see cref="RailRules.OwnerOf"/>, <see cref="UtilityLayerRule.Owner"/>,
    /// <see cref="ServiceOwnership.OwnerOf"/>) ask here first, so a deal
    /// changes who may build and change the asset (its permission) and who
    /// pays its upkeep everywhere at once. Deterministic, saved
    /// (<c>politics.national-assets</c>).
    /// </summary>
    public sealed class NationalAssets
    {
        /// <summary>The layout of <see cref="Write"/>; bump it and read the old one when it changes.</summary>
        public const byte Layout = 1;

        /// <summary>The default price: this share of what the asset would cost to build again, basis points (half: it is not new).</summary>
        public const int BookValueBp = 5_000;

        /// <summary>The deals remembered for the panel and the console.</summary>
        public const int MaxDeals = 64;

        static NationalAssets s_Current;
        static int s_Stamp;

        /// <summary>The game in progress's.</summary>
        public static NationalAssets Current
        {
            get => s_Current ??= new NationalAssets();
            set
            {
                s_Current = value;
                s_Stamp++;
            }
        }

        /// <summary>Changes with every deal and every new register, so cached figures (the roads' upkeep) are worked out again.</summary>
        public static int Stamp => s_Stamp;

        /// <summary>A new game: nothing bought or sold.</summary>
        public static void Reset() => Current = null;

        readonly SortedDictionary<string, AssetHolder> m_Holders = new SortedDictionary<string, AssetHolder>(StringComparer.Ordinal);
        readonly List<AssetDeal> m_Deals = new List<AssetDeal>();

        /// <summary>The assets no longer held as the ruleset says, by key, with their holder.</summary>
        public IEnumerable<KeyValuePair<string, AssetHolder>> Holders => m_Holders;

        /// <summary>The latest deals, oldest first.</summary>
        public IReadOnlyList<AssetDeal> Deals => m_Deals;

        /// <summary>What the state received for what it sold minus what it paid, cents.</summary>
        public long StateProceedsCents { get; private set; }

        /// <summary>What the municipality received minus what it paid, cents.</summary>
        public long CityProceedsCents { get; private set; }

        // ---- Keys ----

        static readonly string[] s_RoadKeys = BuildRoadKeys();
        static readonly string[] s_RailKeys = BuildRailKeys();
        static readonly string[] s_UtilityKeys = BuildUtilityKeys();

        static string[] BuildRoadKeys()
        {
            var values = (RoadClass[])Enum.GetValues(typeof(RoadClass));
            int max = 0;
            foreach (RoadClass c in values) max = Math.Max(max, (int)c);
            var keys = new string[max + 1];
            foreach (RoadClass c in values) keys[(int)c] = "roads." + RoadCostRules.Key(c);
            return keys;
        }

        static string[] BuildRailKeys()
        {
            var values = (RailKind[])Enum.GetValues(typeof(RailKind));
            int max = 0;
            foreach (RailKind k in values) max = Math.Max(max, (int)k);
            var keys = new string[max + 1];
            foreach (RailKind k in values) keys[(int)k] = "rail." + k.Key();
            return keys;
        }

        static string[] BuildUtilityKeys()
        {
            var values = (UtilityLayer[])Enum.GetValues(typeof(UtilityLayer));
            int max = 0;
            foreach (UtilityLayer l in values) max = Math.Max(max, (int)l);
            var keys = new string[max + 1];
            foreach (UtilityLayer l in values)
            {
                (string network, string part) = UtilityRules.RulesetPart(l);
                keys[(int)l] = "utilities." + network + "." + part;
            }

            return keys;
        }

        public static string RoadKey(RoadClass c) => s_RoadKeys[(int)c];
        public static string RailKey(RailKind k) => s_RailKeys[(int)k];
        public static string UtilityKey(UtilityLayer l) => s_UtilityKeys[(int)l];
        public static string ServiceKey(string categoryId) => "services." + categoryId;

        /// <summary>
        /// Reads an asset's key from what a player types: <c>roads.motorway</c>,
        /// <c>rail.high_speed</c> (or <c>rail.hs</c>), <c>utilities.power.transmission</c>
        /// (<c>grid</c> for short), <c>services.health</c>. False with a reason
        /// (English, to translate) for anything else, ports and airports among
        /// them (the game has none yet).
        /// </summary>
        public static bool TryParse(string text, out string key, out NationalAssetGroup group, out string reason)
        {
            key = null;
            group = default;
            reason = null;
            string t = (text ?? string.Empty).Trim().ToLowerInvariant();
            if (t == "grid") t = UtilityKey(UtilityLayer.PowerTransmission);
            int dot = t.IndexOf('.');
            string head = dot < 0 ? t : t.Substring(0, dot);
            string rest = dot < 0 ? string.Empty : t.Substring(dot + 1);
            switch (head)
            {
                case "roads":
                case "road":
                    foreach (RoadClass c in (RoadClass[])Enum.GetValues(typeof(RoadClass)))
                    {
                        if (RoadCostRules.Key(c) != rest) continue;
                        key = RoadKey(c);
                        group = NationalAssetGroup.Roads;
                        return true;
                    }

                    break;
                case "rail":
                    if (RailKindExtensions.TryParse(rest, out RailKind kind))
                    {
                        key = RailKey(kind);
                        group = NationalAssetGroup.Rail;
                        return true;
                    }

                    break;
                case "utilities":
                case "utility":
                    foreach (UtilityLayer l in (UtilityLayer[])Enum.GetValues(typeof(UtilityLayer)))
                    {
                        if (UtilityKey(l) != "utilities." + rest) continue;
                        key = UtilityKey(l);
                        group = NationalAssetGroup.Utilities;
                        return true;
                    }

                    break;
                case "services":
                case "service":
                    if (rest.Length > 0 && (ServiceRegistry.Current?.FindCategory(rest) != null || (ServiceOwnership.Current?.Names(rest) ?? false)))
                    {
                        key = ServiceKey(rest);
                        group = NationalAssetGroup.Services;
                        return true;
                    }

                    break;
                case "ports":
                case "port":
                case "airports":
                case "airport":
                    reason = Translations.Mark("The game has no ports or airports to sell yet.");
                    return false;
            }

            reason = Translations.Mark("There is no such national asset.");
            return false;
        }

        /// <summary>The state permission a deal over the group needs.</summary>
        public static string PermissionOf(NationalAssetGroup group) => group switch
        {
            NationalAssetGroup.Roads => Permissions.StateRoads,
            NationalAssetGroup.Rail => Permissions.StateRail,
            NationalAssetGroup.Utilities => Permissions.StateGrid,
            _ => Permissions.StateServices,
        };

        // ---- What the owner queries ask ----

        static bool TryHolder(string key, out AssetHolder holder)
        {
            holder = default;
            NationalAssets a = s_Current;
            return a != null && a.m_Holders.Count > 0 && key != null && a.m_Holders.TryGetValue(key, out holder);
        }

        /// <summary>The owner of a road class when god mode traded it.</summary>
        public static bool TryRoad(RoadClass c, out TransportOwner owner)
        {
            owner = default;
            if ((int)c >= s_RoadKeys.Length || !TryHolder(s_RoadKeys[(int)c], out AssetHolder h)) return false;
            owner = ToTransport(h);
            return true;
        }

        /// <summary>The owner of a kind of railway line when god mode traded it.</summary>
        public static bool TryRail(RailKind k, out TransportOwner owner)
        {
            owner = default;
            if ((int)k >= s_RailKeys.Length || !TryHolder(s_RailKeys[(int)k], out AssetHolder h)) return false;
            owner = ToTransport(h);
            return true;
        }

        /// <summary>The owner of a utility layer when god mode traded it (a private holder is the state's side: outside supply).</summary>
        public static bool TryUtility(UtilityLayer l, out UtilityOwner owner)
        {
            owner = default;
            if ((int)l >= s_UtilityKeys.Length || !TryHolder(s_UtilityKeys[(int)l], out AssetHolder h)) return false;
            owner = ToUtility(h);
            return true;
        }

        /// <summary>Who runs a service category when god mode traded it.</summary>
        public static bool TryService(string categoryId, out ServiceOwner owner)
        {
            owner = default;
            NationalAssets a = s_Current;
            if (a == null || a.m_Holders.Count == 0 || string.IsNullOrEmpty(categoryId) || !TryHolder(ServiceKey(categoryId), out AssetHolder h)) return false;
            owner = ToService(h);
            return true;
        }

        public static TransportOwner ToTransport(AssetHolder h) => h switch
        {
            AssetHolder.Municipality => TransportOwner.Municipal,
            AssetHolder.Region => TransportOwner.Regional,
            AssetHolder.State => TransportOwner.State,
            _ => TransportOwner.Private,
        };

        public static AssetHolder FromTransport(TransportOwner o) => o switch
        {
            TransportOwner.Municipal => AssetHolder.Municipality,
            TransportOwner.Regional => AssetHolder.Region,
            TransportOwner.State => AssetHolder.State,
            _ => AssetHolder.Private,
        };

        public static UtilityOwner ToUtility(AssetHolder h) => h switch
        {
            AssetHolder.Municipality => UtilityOwner.Municipal,
            AssetHolder.Region => UtilityOwner.Regional,
            _ => UtilityOwner.State,
        };

        public static AssetHolder FromUtility(UtilityOwner o) => o switch
        {
            UtilityOwner.Municipal => AssetHolder.Municipality,
            UtilityOwner.Regional => AssetHolder.Region,
            _ => AssetHolder.State,
        };

        public static ServiceOwner ToService(AssetHolder h) => h switch
        {
            AssetHolder.Municipality => ServiceOwner.Municipality,
            AssetHolder.Region => ServiceOwner.Intermunicipal,
            AssetHolder.State => ServiceOwner.State,
            _ => ServiceOwner.Private,
        };

        public static AssetHolder FromService(ServiceOwner o) => o switch
        {
            ServiceOwner.Municipality or ServiceOwner.Shared => AssetHolder.Municipality,
            ServiceOwner.Intermunicipal => AssetHolder.Region,
            ServiceOwner.State => AssetHolder.State,
            _ => AssetHolder.Private,
        };

        /// <summary>Who holds an asset now: after any deal, else as the ruleset in force says.</summary>
        public static AssetHolder HolderOf(string key)
        {
            if (!TryParse(key, out string k, out NationalAssetGroup group, out _)) return AssetHolder.Municipality;
            string rest = k.Substring(k.IndexOf('.') + 1);
            switch (group)
            {
                case NationalAssetGroup.Roads:
                    foreach (RoadClass c in (RoadClass[])Enum.GetValues(typeof(RoadClass)))
                    {
                        if (RoadKey(c) == k) return FromTransport(RoadCostRules.Current.OwnerOf(c));
                    }

                    break;
                case NationalAssetGroup.Rail:
                    RailKindExtensions.TryParse(rest, out RailKind kind);
                    return FromTransport(RailRules.Current.OwnerOf(kind));
                case NationalAssetGroup.Utilities:
                    foreach (UtilityLayer l in (UtilityLayer[])Enum.GetValues(typeof(UtilityLayer)))
                    {
                        if (UtilityKey(l) == k) return FromUtility(UtilityRules.Current.Layer(l).Owner);
                    }

                    break;
                case NationalAssetGroup.Services:
                    return FromService(ServiceOwnership.OwnerIn(rest));
            }

            return AssetHolder.Municipality;
        }

        /// <summary>Who would hold it under the ruleset alone, without the deals.</summary>
        public AssetHolder RulesetHolderOf(string key)
        {
            if (key == null || !m_Holders.TryGetValue(key, out AssetHolder traded)) return HolderOf(key);
            m_Holders.Remove(key);
            try
            {
                return HolderOf(key);
            }
            finally
            {
                m_Holders[key] = traded;
            }
        }

        // ---- Deals ----

        /// <summary>
        /// Why the asset cannot go to <paramref name="to"/> (English, to
        /// translate), or null. Only god mode trades national assets, and the
        /// state is always one side: the municipality, a region or a company
        /// buys from the state, or the state buys from them.
        /// </summary>
        public static string Check(string key, AssetHolder to, bool godMode)
        {
            if (!godMode) return Translations.Mark("Only the state buys and sells national assets (god mode).");
            if (!TryParse(key, out string k, out _, out string reason)) return reason;
            AssetHolder from = HolderOf(k);
            if (from == to) return Translations.Mark("It already belongs to them.");
            if (from != AssetHolder.State && to != AssetHolder.State) return Translations.Mark("The state must be the buyer or the seller.");
            return null;
        }

        /// <summary>The default price of an asset that would cost <paramref name="replacementCents"/> to build again.</summary>
        public static long BookValue(long replacementCents) =>
            EconomyMath.MulDiv(Math.Max(0, replacementCents), BookValueBp, EconomyMath.BasisPoints);

        /// <summary>
        /// Moves the asset to <paramref name="to"/> for <paramref name="priceCents"/>
        /// (after <see cref="Check"/>; nothing checked here) and books the
        /// proceeds of both public sides. Returns the deal. A deal that gives
        /// the asset back to the holder the ruleset names leaves no trace in
        /// the holders, so the ruleset's owner applies again.
        /// </summary>
        public AssetDeal Transfer(string key, AssetHolder to, long priceCents, long calendarMs)
        {
            if (!TryParse(key, out string k, out _, out _)) throw new ArgumentException("not a national asset: " + key, nameof(key));
            long price = Math.Max(0, priceCents);
            AssetHolder from = HolderOf(k);
            m_Holders.Remove(k);
            if (HolderOf(k) != to) m_Holders[k] = to;

            if (from == AssetHolder.State) StateProceedsCents += price;
            if (to == AssetHolder.State) StateProceedsCents -= price;
            if (from == AssetHolder.Municipality) CityProceedsCents += price;
            if (to == AssetHolder.Municipality) CityProceedsCents -= price;

            var deal = new AssetDeal { CalendarMs = calendarMs, Key = k, From = from, To = to, PriceCents = price };
            m_Deals.Add(deal);
            if (m_Deals.Count > MaxDeals) m_Deals.RemoveRange(0, m_Deals.Count - MaxDeals);
            s_Stamp++;
            return deal;
        }

        // ---- Saving ----

        public void Write(BinaryWriter o)
        {
            o.Write(Layout);
            o.Write(m_Holders.Count);
            foreach (KeyValuePair<string, AssetHolder> e in m_Holders)
            {
                o.Write(e.Key);
                o.Write((byte)e.Value);
            }

            o.Write(StateProceedsCents);
            o.Write(CityProceedsCents);
            o.Write(m_Deals.Count);
            foreach (AssetDeal d in m_Deals)
            {
                o.Write(d.CalendarMs);
                o.Write(d.Key);
                o.Write((byte)d.From);
                o.Write((byte)d.To);
                o.Write(d.PriceCents);
            }
        }

        public static NationalAssets Read(BinaryReader i)
        {
            byte layout = i.ReadByte();
            if (layout > Layout) throw new InvalidDataException($"national assets layout {layout} is newer than this game's {Layout}");
            var a = new NationalAssets();
            int count = i.ReadInt32();
            for (int n = 0; n < count; n++)
            {
                string key = i.ReadString();
                a.m_Holders[key] = (AssetHolder)i.ReadByte();
            }

            a.StateProceedsCents = i.ReadInt64();
            a.CityProceedsCents = i.ReadInt64();
            int deals = i.ReadInt32();
            for (int n = 0; n < deals; n++)
            {
                a.m_Deals.Add(new AssetDeal
                {
                    CalendarMs = i.ReadInt64(),
                    Key = i.ReadString(),
                    From = (AssetHolder)i.ReadByte(),
                    To = (AssetHolder)i.ReadByte(),
                    PriceCents = i.ReadInt64(),
                });
            }

            return a;
        }
    }
}
