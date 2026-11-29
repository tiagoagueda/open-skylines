using System.Globalization;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Utilities;
using Unity.Entities;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The <c>nationalassets</c> console command: god mode buys and sells national assets (issue #330; see
    /// docs/COMMANDS.md). Not <c>assets</c>, which lists the packages' assets (issue #618).
    /// </summary>
    public static class NationalAssetConsole
    {
        const string Command = "nationalassets";
        const string Usage = "[value <asset> | sell <asset> <municipality|region|private> [euros] | buy <asset> [euros]]";

        public static void Register() => ConsoleCommands.Register(new ConsoleCommand
        {
            Name = "nationalassets",
            Usage = Usage,
            Help = "God mode: lists who holds the national assets (roads.trunk, roads.motorway, rail.high_speed, grid, services.health...) and what they are worth; the state sells one to the municipality, a region or a company, or buys it back, at its book value or a price in euros.",
            Run = Run,
        });

        // After the console's own commands (SubsystemRegistration).
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        static void RegisterAtStart() => Register();

        static string Run(string[] args)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return Translations.T("No game is running.");
            }

            EntityManager em = world.EntityManager;
            string verb = args.Length == 0 ? string.Empty : args[0].ToLowerInvariant();
            switch (verb)
            {
                case "":
                    return List(em);
                case "value" when args.Length >= 2:
                    if (!NationalAssets.TryParse(args[1], out string key, out _, out string reason)) return Translations.T(reason);
                    return Translations.T("{0}: {1}, worth {2}.", NationalAssetValuation.Name(key),
                        NationalAssetValuation.HolderName(NationalAssets.HolderOf(key)), Worth(em, key));
                case "sell" when args.Length >= 3:
                    if (!TryHolder(args[2], out AssetHolder to)) return "Usage: " + Command + " " + Usage;
                    return Queue(args[1], to, args.Length >= 4 ? args[3] : null);
                case "buy" when args.Length >= 2:
                    return Queue(args[1], AssetHolder.State, args.Length >= 3 ? args[2] : null);
                default:
                    return "Usage: " + Command + " " + Usage;
            }
        }

        static string Queue(string asset, AssetHolder to, string euros)
        {
            long price = -1;
            if (euros != null)
            {
                if (!double.TryParse(euros, NumberStyles.Float, CultureInfo.InvariantCulture, out double e) || e < 0)
                {
                    return Translations.T("The price must be a number of euros.");
                }

                price = (long)System.Math.Round(e * 100.0);
            }

            string refusal = NationalAssets.Check(asset, to, Core.Setup.GameSetup.Current.Has(Core.Setup.Cheats.GodModeGovernment));
            if (refusal != null) return Translations.T(refusal);
            CommandQueue.Enqueue(new TransferNationalAssetCommand(asset, to, price));
            return Translations.T("Done at the next tick; the timeline says if it was refused.");
        }

        static bool TryHolder(string word, out AssetHolder holder)
        {
            switch ((word ?? string.Empty).ToLowerInvariant())
            {
                case "municipality": case "city": case "town": holder = AssetHolder.Municipality; return true;
                case "region": case "regional": holder = AssetHolder.Region; return true;
                case "private": case "company": holder = AssetHolder.Private; return true;
                case "state": holder = AssetHolder.State; return true;
                default: holder = default; return false;
            }
        }

        static string Worth(EntityManager em, string key) =>
            MunicipalBudget.Money(NationalAssets.BookValue(NationalAssetValuation.ReplacementCents(em, key)));

        static string List(EntityManager em)
        {
            var text = new StringBuilder();
            text.Append(Translations.T("National assets and who holds them:"));
            void Line(string key) => text.Append("\n  ").Append(key).Append(": ")
                .Append(NationalAssetValuation.Name(key)).Append(", ")
                .Append(NationalAssetValuation.HolderName(NationalAssets.HolderOf(key))).Append(", ")
                .Append(Worth(em, key));

            Line(NationalAssets.RoadKey(RoadClass.Trunk));
            Line(NationalAssets.RoadKey(RoadClass.Motorway));
            foreach (RailKind kind in (RailKind[])System.Enum.GetValues(typeof(RailKind))) Line(NationalAssets.RailKey(kind));
            Line(NationalAssets.UtilityKey(UtilityLayer.PowerTransmission));
            Line(NationalAssets.UtilityKey(UtilityLayer.PowerGeneration));
            Line(NationalAssets.UtilityKey(UtilityLayer.GasTransmission));
            foreach (ServiceCategory c in ServiceRegistry.Current.Categories) Line(NationalAssets.ServiceKey(c.Id));

            NationalAssets assets = NationalAssets.Current;
            if (assets.Deals.Count > 0)
            {
                text.Append('\n').Append(Translations.T("Deals:"));
                foreach (AssetDeal d in assets.Deals)
                {
                    text.Append("\n  ").Append(Translations.T("{0} from {1} to {2} for {3}", NationalAssetValuation.Name(d.Key),
                        NationalAssetValuation.HolderName(d.From), NationalAssetValuation.HolderName(d.To), MunicipalBudget.Money(d.PriceCents)));
                }

                text.Append('\n').Append(Translations.T("The state received {0} net, the city {1}.",
                    MunicipalBudget.Money(assets.StateProceedsCents), MunicipalBudget.Money(assets.CityProceedsCents)));
            }

            if (!Core.Setup.GameSetup.Current.Has(Core.Setup.Cheats.GodModeGovernment))
            {
                text.Append('\n').Append(Translations.T("Only god mode buys and sells them."));
            }

            return text.ToString();
        }
    }
}
