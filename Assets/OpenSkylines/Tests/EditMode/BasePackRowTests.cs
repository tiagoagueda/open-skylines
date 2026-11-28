using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Scripting;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The base packs fill every place in a row in every zone of attached
    /// buildings on the default start date, with models that really grow there
    /// (the zoning and ruleset code it needs is Unity-only, so this is apart
    /// from <see cref="BasePackDatesTests"/>, which plain .NET runs too).
    /// </summary>
    public class BasePackRowTests
    {
        /// <summary>
        /// Plot ends that each placement is made for, so <see cref="PackBuildings.Rank"/> can judge a model there.
        /// A corner plot is open on that side too (PlotLayout).
        /// </summary>
        static PlotEnds EndsFor(string placement) => placement switch
        {
            "end-left" => PlotEnds.OpenLeft,
            "end-right" => PlotEnds.OpenRight,
            "corner-left" => PlotEnds.OpenLeft | PlotEnds.CornerLeft,
            "corner-right" => PlotEnds.OpenRight | PlotEnds.CornerRight,
            _ => PlotEnds.None,
        };

        /// <summary>
        /// Every zone group of attached buildings in the default ruleset (a
        /// land-use class without a side setback) has, on the default start
        /// date, a current model for every place in a row that really grows
        /// there: the game's own fit test (<see cref="PackBuildings.TryFit"/>:
        /// zones, uses, sizes, floor area and parking) on a plot cut to the
        /// model's width, at some depth the zone allows, and ranked as made for
        /// that place by <see cref="PackBuildings.Rank"/>. A model for anywhere
        /// also fills the middle of a row (Rank 1, "fine"); a corner or end
        /// needs one made for it, or the row shows a party wall.
        /// </summary>
        [Test]
        public void EveryAttachedZoneFillsEveryPlaceInARowOnTheDefaultStartDate()
        {
            string rulesFolder = Path.Combine(BasePackDatesTests.PackagesFolder(), "core.rules");
            string rulesFile = Path.Combine(rulesFolder, "rulesets", "default.lua");
            // The ruleset names its government (core.rules/generic): load it first, whatever ran before.
            using (ModPackage rulesPackage = ModPackage.Open(rulesFolder))
            {
                GovernanceCatalog.LoadPackage(rulesPackage);
            }

            using Ruleset rules = Ruleset.FromSource("core.rules", File.ReadAllText(rulesFile), "rulesets/default.lua",
                SimClock.Create(42, GameCalendar.DefaultStartMs));
            List<ZoneRules> attached = rules.Zones.Where(z => z.AllowsBuildings && z.SideSetback < 0.5f).ToList();
            Assert.That(attached.Select(z => z.Group).Distinct(), Is.SupersetOf(new[] { "residential", "mixed", "commercial" }), "the zones of attached buildings");

            var packages = new List<ModPackage>();
            try
            {
                foreach (string folder in Directory.GetDirectories(BasePackDatesTests.PackagesFolder(), "core.europe-*").OrderBy(f => f, System.StringComparer.Ordinal))
                {
                    if (Directory.Exists(Path.Combine(folder, "assets"))) packages.Add(ModPackage.Open(folder));
                }

                var errors = new List<string>();
                AssetCatalog catalog = AssetCatalog.Build(packages, errors);
                Assert.That(errors, Is.Empty, string.Join("\n", errors));
                List<CatalogAsset> offered = catalog.Growables.Where(a => AssetAvailability.ByDates(a.Definition, BasePackDatesTests.Start)).ToList();

                var missing = new List<string>();
                foreach (string group in attached.Select(z => z.Group).Distinct())
                {
                    foreach (string placement in AssetDefinition.Placements)
                    {
                        PlotEnds ends = EndsFor(placement);
                        int wanted = placement == "middle" ? 1 : 0;
                        bool filled = offered.Any(a =>
                        {
                            int rank = PackBuildings.Rank(a.Definition.Placement, ends, attached: true);
                            return rank >= 0 && rank <= wanted && attached.Where(z => z.Group == group).Any(z => GrowsOn(a, z, rules.Construction, ends));
                        });
                        if (!filled) missing.Add($"{group}: nothing current grows as {placement}");
                    }
                }

                Assert.That(missing, Is.Empty, string.Join("\n", missing));
            }
            finally
            {
                foreach (ModPackage p in packages) p.Dispose();
            }
        }

        /// <summary>Whether the model fits a plot of the zone cut to its width (as PlotLayout cuts plots of attached zones), at some depth the zone allows.</summary>
        static bool GrowsOn(CatalogAsset asset, ZoneRules zone, ConstructionRules construction, PlotEnds ends)
        {
            float width = (float)asset.Definition.WidthMetres;
            for (float depth = zone.MinDepth; depth <= zone.MaxDepth + 0.01f; depth += 1f)
            {
                var plot = new Plot
                {
                    Area = new Rect2(new float2(0f, -depth * 0.5f), new float2(0f, 1f), new float2(width * 0.5f, depth * 0.5f)),
                    Zone = (byte)(zone.Index + 1),
                    Ends = ends,
                };
                if (PackBuildings.TryFit(plot, zone, construction, asset, 0f, out _)) return true;
            }

            return false;
        }
    }
}
