using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Core.Assets
{
    /// <summary>One asset of a loaded package: its definition and where its files are.</summary>
    public sealed class CatalogAsset
    {
        /// <summary>Stable number of the full id (<see cref="AssetCatalog.KeyOf"/>): what buildings, props and saves store.</summary>
        public uint Key { get; internal set; }

        /// <summary>&lt;package id&gt;/&lt;asset id&gt;.</summary>
        public string FullId { get; internal set; }

        public ModPackage Package { get; internal set; }
        public AssetDefinition Definition { get; internal set; }

        /// <summary>Path of the model inside the package.</summary>
        public string ModelPath => $"{AssetDefinition.Folder}/{Definition.Id}/{Definition.Model}";

        /// <summary>Metres per model unit.</summary>
        public double Scale => AssetDefinition.UnitsToMetres(Definition.Units);

        public override string ToString() => FullId;
    }

    /// <summary>
    /// Every asset of the packages a game loaded, in load order: what zoning
    /// may grow, the props and trees the player may place, and the vehicles
    /// traffic draws. Built once when a game starts (<c>GameContent</c>), from
    /// the same <see cref="AssetDefinition.ReadAll"/> the asset editor uses.
    /// The order only depends on the package set, never on the file system,
    /// so every machine with the same packages picks the same assets.
    /// </summary>
    public sealed class AssetCatalog
    {
        readonly List<CatalogAsset> m_All = new List<CatalogAsset>();
        readonly Dictionary<uint, CatalogAsset> m_ByKey = new Dictionary<uint, CatalogAsset>();
        readonly Dictionary<string, CatalogAsset> m_ById = new Dictionary<string, CatalogAsset>(StringComparer.Ordinal);

        /// <summary>The catalog of the running game (empty until a game starts).</summary>
        public static AssetCatalog Current { get; set; } = new AssetCatalog();

        /// <summary>Changes whenever <see cref="Current"/> is replaced, so views know to reload.</summary>
        public static int Generation { get; private set; }

        public IReadOnlyList<CatalogAsset> All => m_All;

        /// <summary>Buildings that grow on zoned land, in load order.</summary>
        public IReadOnlyList<CatalogAsset> Growables { get; private set; } = Array.Empty<CatalogAsset>();

        /// <summary>Street furniture, trees and port facilities (any asset with a [port] table, #436) the player can place.</summary>
        public IReadOnlyList<CatalogAsset> Props { get; private set; } = Array.Empty<CatalogAsset>();

        public IReadOnlyList<CatalogAsset> Vehicles { get; private set; } = Array.Empty<CatalogAsset>();

        /// <summary>Landmarks the player can place by hand (at most once each when unique).</summary>
        public IReadOnlyList<CatalogAsset> Landmarks { get; private set; } = Array.Empty<CatalogAsset>();

        /// <summary>Assets with a real-world [location], for real maps to place by themselves.</summary>
        public IReadOnlyList<CatalogAsset> Located { get; private set; } = Array.Empty<CatalogAsset>();

        /// <summary>Seasonal looks: which model each asset with seasonal variants shows in each season (<see cref="SeasonalVariants"/>).</summary>
        public SeasonalVariants Seasons { get; private set; } = SeasonalVariants.Empty;

        public CatalogAsset Find(uint key) => key != 0 && m_ByKey.TryGetValue(key, out CatalogAsset a) ? a : null;

        public CatalogAsset Find(string fullId) => fullId != null && m_ById.TryGetValue(fullId, out CatalogAsset a) ? a : null;

        /// <summary>
        /// An asset by full id, or by its own id alone when only one package has
        /// it (<c>tree-plane</c> for <c>core.europe-starter/tree-plane</c>).
        /// </summary>
        public CatalogAsset FindLoose(string id)
        {
            CatalogAsset exact = Find(id);
            if (exact != null || string.IsNullOrEmpty(id) || id.Contains('/')) return exact;
            List<CatalogAsset> matches = m_All.Where(a => a.Definition.Id == id).ToList();
            return matches.Count == 1 ? matches[0] : null;
        }

        /// <summary>Whether an asset suits a road traffic side: made for both, or for that one (<see cref="AssetDefinition.TrafficSide"/>).</summary>
        public static bool FitsSide(CatalogAsset asset, Setup.TrafficSide side) =>
            asset.Definition.TrafficSide.Length == 0 || asset.Definition.TrafficSide == (side == Setup.TrafficSide.Left ? "left" : "right");

        /// <summary>
        /// The version of an asset for a road traffic side: itself when it suits
        /// it, else its counterpart, the same id with "-lh" added (left-hand
        /// traffic) or taken off (right-hand), when there is one that suits.
        /// </summary>
        public CatalogAsset ForSide(CatalogAsset asset, Setup.TrafficSide side)
        {
            if (asset == null || FitsSide(asset, side)) return asset;
            const string Lh = "-lh";
            string other = side == Setup.TrafficSide.Left ? asset.FullId + Lh
                : asset.FullId.EndsWith(Lh, StringComparison.Ordinal) ? asset.FullId.Substring(0, asset.FullId.Length - Lh.Length) : null;
            CatalogAsset counterpart = Find(other);
            return counterpart != null && FitsSide(counterpart, side) ? counterpart : asset;
        }

        /// <summary>Road vehicles for a role ("car", "bus"...), in load order.</summary>
        public List<CatalogAsset> VehiclesFor(string role, VehicleMode mode = VehicleMode.Road) =>
            Vehicles.Where(v => v.Definition.Mode == mode && RoleOf(v.Definition) == role).ToList();

        /// <summary>A vehicle's role: the one its file names, or a guess.</summary>
        public static string RoleOf(AssetDefinition vehicle) =>
            string.IsNullOrEmpty(vehicle.Role) ? AssetDefinition.GuessRole(vehicle) : vehicle.Role;

        /// <summary>
        /// The number saves and the simulation keep for an asset: FNV-1a of its
        /// full id, never 0 (0 means "no asset"). The same on every machine.
        /// </summary>
        public static uint KeyOf(string fullId)
        {
            uint h = 2166136261u;
            foreach (char c in fullId)
            {
                h ^= c;
                h *= 16777619u;
            }

            return h == 0 ? 1u : h;
        }

        /// <summary>
        /// Reads the assets of <paramref name="loadOrder"/>. Unreadable assets and
        /// assets whose key clashes with an earlier one are left out and reported
        /// in <paramref name="errors"/>; a model missing from its package too.
        /// </summary>
        public static AssetCatalog Build(IEnumerable<ModPackage> loadOrder, List<string> errors = null)
        {
            var catalog = new AssetCatalog();
            foreach (ModPackage package in loadOrder)
            {
                foreach (AssetDefinition definition in AssetDefinition.ReadAll(package, errors))
                {
                    string fullId = AssetDefinition.FullId(package.Id, definition.Id);
                    var asset = new CatalogAsset { Key = KeyOf(fullId), FullId = fullId, Package = package, Definition = definition };
                    if (!package.Exists(asset.ModelPath))
                    {
                        errors?.Add($"{fullId}: model '{definition.Model}' is not in the package");
                        continue;
                    }

                    if (catalog.m_ByKey.TryGetValue(asset.Key, out CatalogAsset clash))
                    {
                        errors?.Add($"{fullId}: its key clashes with {clash.FullId}; rename one of them");
                        continue;
                    }

                    catalog.m_All.Add(asset);
                    catalog.m_ByKey[asset.Key] = asset;
                    catalog.m_ById[fullId] = asset;
                }
            }

            catalog.Growables = catalog.m_All.Where(a => AssetDefinition.IsGrowable(a.Definition.Type)).ToList();
            // A seasonal look of another asset is not placed by itself: placing the base shows it in its season.
            catalog.Seasons = SeasonalVariants.Build(catalog);
            // Creatures (props named creature-...) are drawn by god mode's monster attack, never placed by hand (issue #356).
            // Port facilities (a [port] table) are placed by hand like props wherever they stand: quays and pontoons, and the
            // cranes and ferry terminals drawn as transport buildings (#436). So is a building that says props_menu (#618).
            catalog.Props = catalog.m_All.Where(a => (a.Definition.Type == BuildingType.Prop || ((a.Definition.Port != null || a.Definition.PropsMenu) && a.Definition.Type != BuildingType.Vehicle && !AssetDefinition.IsGrowable(a.Definition.Type)))
                && !catalog.Seasons.IsVariant(a.Key)
                && !(a.Definition.Id ?? string.Empty).StartsWith(Disasters.MonsterSpecies.AssetPrefix, System.StringComparison.Ordinal)).ToList();
            catalog.Vehicles = catalog.m_All.Where(a => a.Definition.Type == BuildingType.Vehicle).ToList();
            catalog.Landmarks = catalog.m_All.Where(a => a.Definition.Type == BuildingType.Landmark).ToList();
            catalog.Located = catalog.m_All.Where(a => a.Definition.Location != null && a.Definition.Location.IsValid && a.Definition.Type != BuildingType.Vehicle && !AssetDefinition.IsGrowable(a.Definition.Type)).ToList();
            return catalog;
        }

        /// <summary>Metres kept clear between a real-world asset and the edge of the map.</summary>
        public const double LocatedMargin = 50;

        /// <summary>
        /// The real-world assets that stand on a geographic map centred on
        /// (<paramref name="centreLatitude"/>, <paramref name="centreLongitude"/>),
        /// with their map positions and headings, in catalog order. A new game
        /// on a map made from a real place places them there by itself.
        /// </summary>
        public List<(CatalogAsset Asset, double X, double Z, double Heading)> LocatedOn(double centreLatitude, double centreLongitude, double width, double length)
        {
            var result = new List<(CatalogAsset, double, double, double)>();
            foreach (CatalogAsset a in Located)
            {
                AssetLocation l = a.Definition.Location;
                if (l.TryToMap(centreLatitude, centreLongitude, width, length, LocatedMargin, out double x, out double z))
                {
                    result.Add((a, x, z, l.Heading));
                }
            }

            return result;
        }

        /// <summary>Puts a catalog in force for the running game.</summary>
        public static void Use(AssetCatalog catalog)
        {
            Current = catalog ?? new AssetCatalog();
            Generation++;
        }
    }
}
