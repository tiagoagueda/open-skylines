using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Services;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// God mode buys or sells a national asset (issue #330, docs/POLITICS.md
    /// "National assets"): a whole road class, kind of railway, utility layer
    /// or public service moves from one holder to another
    /// (<see cref="NationalAssets.Transfer"/>), the state always being the
    /// buyer or the seller. From then on the new holder builds and changes
    /// it (the state's permission or the municipality's) and pays its upkeep.
    /// The price is <see cref="PriceCents"/>, or below 0 its book value
    /// (<see cref="NationalAssetValuation"/>: half of what what is built of it
    /// would cost again). When the municipality buys, the city pays it and
    /// must afford it; when it sells, the city receives it (budget line
    /// <see cref="Line"/>). The state's side is the national treasury
    /// (<see cref="NationalAssets.StateProceedsCents"/>), not the yearly
    /// budget it sets aside for the town (<see cref="StateBudget"/>). Needs
    /// the group's state permission (<see cref="NationalAssets.PermissionOf"/>)
    /// and the god-mode cheat; outside the political process, no vote.
    /// </summary>
    public sealed class TransferNationalAssetCommand : ISimCommand, IGovernedCommand
    {
        /// <summary>The budget line deals are booked on.</summary>
        public const string Line = "property:national_assets";

        /// <summary>The asset as typed (<c>roads.motorway</c>, <c>rail.high_speed</c>, <c>grid</c>, <c>services.health</c>).</summary>
        public readonly string Asset;

        public readonly AssetHolder To;

        /// <summary>What the buyer pays, cents; below 0, the book value.</summary>
        public readonly long PriceCents;

        /// <summary>The deal made, or null when refused or not applied yet.</summary>
        public AssetDeal Deal { get; private set; }

        /// <summary>Why it was refused (English, to translate), or null.</summary>
        public string Reason { get; private set; }

        public TransferNationalAssetCommand(string asset, AssetHolder to, long priceCents = -1)
        {
            Asset = asset;
            To = to;
            PriceCents = priceCents;
        }

        /// <summary>The state's permission for the asset's kind: roads, rail, the grid or services.</summary>
        public string Permission =>
            NationalAssets.TryParse(Asset, out _, out NationalAssetGroup group, out _) ? NationalAssets.PermissionOf(group) : Permissions.StateOversight;

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Transfer(entityManager);
            if (Reason != null)
            {
                NotificationFeed.Post(RulesCommandUtil.CalendarMs(entityManager), NotificationArea.Politics, Importance.Info,
                    Translations.T("The national asset was not sold"), Translations.T(Reason), null, "politics");
            }
        }

        void Transfer(EntityManager entityManager)
        {
            bool god = GameSetup.Current.Has(Cheats.GodModeGovernment);
            if ((Reason = NationalAssets.Check(Asset, To, god)) != null) return;
            NationalAssets.TryParse(Asset, out string key, out _, out _);

            long price = PriceCents >= 0 ? PriceCents : NationalAssets.BookValue(NationalAssetValuation.ReplacementCents(entityManager, key));
            AssetHolder from = NationalAssets.HolderOf(key);
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (To == AssetHolder.Municipality && budget != null && price > 0 && !budget.CanAfford(price))
            {
                Reason = Translations.Mark("The city cannot afford it.");
                return;
            }

            long now = RulesCommandUtil.CalendarMs(entityManager);
            Deal = NationalAssets.Current.Transfer(key, To, price, now);
            if (budget != null && price > 0)
            {
                if (To == AssetHolder.Municipality) budget.Pay(Line, price);
                else if (from == AssetHolder.Municipality) budget.Receive(Line, price);
            }

            // The roads' and services' upkeep are booked again under the new owner (NationalAssets.Stamp).
            NotificationFeed.Post(now, NotificationArea.Politics, Importance.Info, Translations.T("National asset sold"),
                Translations.T("{0} went from {1} to {2} for {3}.",
                    NationalAssetValuation.Name(key), NationalAssetValuation.HolderName(from), NationalAssetValuation.HolderName(To), MunicipalBudget.Money(price)),
                null, "politics");
        }
    }

    /// <summary>What a national asset is worth and how it is named (issue #330).</summary>
    public static class NationalAssetValuation
    {
        /// <summary>
        /// What building again what stands of the asset would cost, cents: the
        /// roads or lines of its class or kind (<see cref="RoadCosts.Build"/>),
        /// the utility lines and facilities of its layer, or the service
        /// buildings of its category.
        /// </summary>
        public static long ReplacementCents(EntityManager em, string key)
        {
            if (!NationalAssets.TryParse(key, out string k, out NationalAssetGroup group, out _)) return 0;
            long cents = 0;
            switch (group)
            {
                case NationalAssetGroup.Roads:
                case NationalAssetGroup.Rail:
                    using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>()))
                    using (NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp))
                    using (NativeArray<RoadSegment> data = q.ToComponentDataArray<RoadSegment>(Allocator.Temp))
                    {
                        for (int i = 0; i < entities.Length; i++)
                        {
                            CrossSection section = SegmentCrossSection.Read(em, entities[i]);
                            if (KeyOf(section) == k) cents += RoadCosts.Build(section, data[i].Length).Total;
                        }
                    }

                    break;
                case NationalAssetGroup.Utilities:
                    using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityLine>()))
                    using (NativeArray<UtilityLine> lines = q.ToComponentDataArray<UtilityLine>(Allocator.Temp))
                    {
                        foreach (UtilityLine l in lines)
                        {
                            LineType type = UtilityCatalog.Line(l.Type.ToString());
                            if (type != null && NationalAssets.UtilityKey(type.Layer) == k) cents += (long)(type.CostCentsPerKm * (double)l.Length / 1000.0);
                        }
                    }

                    using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityFacility>()))
                    using (NativeArray<UtilityFacility> facilities = q.ToComponentDataArray<UtilityFacility>(Allocator.Temp))
                    {
                        foreach (UtilityFacility f in facilities)
                        {
                            FacilityType type = UtilityCatalog.Facility(f.Type.ToString());
                            if (type != null && NationalAssets.UtilityKey(type.Layer) == k) cents += type.CostCents;
                        }
                    }

                    break;
                case NationalAssetGroup.Services:
                    using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<ServiceBuilding>()))
                    using (NativeArray<ServiceBuilding> buildings = q.ToComponentDataArray<ServiceBuilding>(Allocator.Temp))
                    {
                        foreach (ServiceBuilding b in buildings)
                        {
                            ServiceType type = ServiceRegistry.Current.Find(b.TypeKey);
                            if (type != null && NationalAssets.ServiceKey(type.CategoryId) == k) cents += type.BuildCostCents;
                        }
                    }

                    break;
            }

            return cents;
        }

        /// <summary>The asset key a road or railway of this cross-section belongs to (as <see cref="RoadCosts.OwnerOf"/> decides its owner).</summary>
        public static string KeyOf(CrossSection section)
        {
            if (section?.Id == RailSections.GaugeChangerId) return NationalAssets.RailKey(RailKind.HighSpeed);
            return RailSections.RailOf(section) is RailCrossSection rail
                ? NationalAssets.RailKey(rail.Kind)
                : NationalAssets.RoadKey(section?.Class ?? RoadClass.Local);
        }

        /// <summary>The asset's name, translated: "Motorways", "High-speed lines", the layer's or the service's name.</summary>
        public static string Name(string key)
        {
            if (!NationalAssets.TryParse(key, out string k, out NationalAssetGroup group, out _)) return key;
            string rest = k.Substring(k.IndexOf('.') + 1);
            switch (group)
            {
                case NationalAssetGroup.Roads:
                    return rest switch
                    {
                        "local" => Translations.T("Local streets"),
                        "collector" => Translations.T("Collector roads"),
                        "arterial" => Translations.T("Arterial roads"),
                        "rural" => Translations.T("Rural roads"),
                        "motorway" => Translations.T("Motorways"),
                        "footway" => Translations.T("Footways"),
                        "trunk" => Translations.T("Trunk roads"),
                        _ => k,
                    };
                case NationalAssetGroup.Rail:
                    return rest switch
                    {
                        "light_rail" => Translations.T("Light rail lines"),
                        "metro" => Translations.T("Metro lines"),
                        "commuter" => Translations.T("Commuter rail lines"),
                        "heavy" => Translations.T("Main railway lines"),
                        "high_speed" => Translations.T("High-speed lines"),
                        _ => k,
                    };
                case NationalAssetGroup.Services:
                    ServiceCategory category = ServiceRegistry.Current.FindCategory(rest);
                    return category != null ? Translations.T(category.Name) : rest;
                default:
                    return k == NationalAssets.UtilityKey(UtilityLayer.PowerTransmission) ? Translations.T("The high-voltage grid") : k;
            }
        }

        public static string HolderName(AssetHolder h) => h switch
        {
            AssetHolder.Municipality => Translations.T("the municipality"),
            AssetHolder.Region => Translations.T("the region"),
            AssetHolder.State => Translations.T("the state"),
            _ => Translations.T("a private company"),
        };
    }
}
