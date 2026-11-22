using System;
using System.Collections.Generic;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks.Parallel;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Core.Networks
{
    /// <summary>
    /// The real presets behind parallel strands: road cross-sections, rail
    /// presets in the rules in force, utility line types and package props,
    /// with their true widths. Shared by the parallel tool's preview and the
    /// command that builds, so both see the same widths.
    /// </summary>
    public sealed class ParallelStrandCatalog : IStrandCatalog
    {
        /// <summary>Room a tree's trunk and pit take across, metres; the canopy may overhang its neighbours.</summary>
        public const double TreeFootprint = 1.0;

        /// <summary>Room an overhead line's poles take across, metres.</summary>
        public const double PoleFootprint = 0.6;

        public static readonly ParallelStrandCatalog Instance = new ParallelStrandCatalog();

        static TrafficSides Sides => GameSetup.Current?.TrafficSides ?? TrafficSides.Default;

        public bool TryFootprint(ParallelStrand strand, out StrandFootprint footprint, out string problem)
        {
            footprint = default;
            problem = null;
            switch (strand.Kind)
            {
                case StrandKind.Road:
                {
                    CrossSection section = Road(strand.Preset);
                    if (section == null)
                    {
                        problem = Translations.T("Unknown road preset '{0}'.", strand.Preset);
                        return false;
                    }

                    footprint = new StrandFootprint(section.TotalWidth, Translations.T(section.Name));
                    return true;
                }

                case StrandKind.Rail:
                {
                    RailCrossSection section = Rail(strand.Preset, out string bad);
                    if (section == null)
                    {
                        problem = bad != null ? Translations.T("Unknown rail word '{0}'.", bad) : Translations.T("Unknown rail preset '{0}'.", strand.Preset);
                        return false;
                    }

                    double cess = section.Strips.Count > 0 && section.Strips[0].Type == RailStripType.Cess ? section.Strips[0].Width : 0.0;
                    footprint = new StrandFootprint(section.TotalWidth, Translations.T(section.Name), cess);
                    return true;
                }

                case StrandKind.Utility:
                {
                    LineType type = UtilityCatalog.Line(strand.Preset);
                    if (type == null)
                    {
                        problem = Translations.T("Unknown line type '{0}'.", strand.Preset);
                        return false;
                    }

                    // Pipes take their bore and a little bedding; cables a narrow trench.
                    double width = type.Overhead ? PoleFootprint : type.Kind == UtilityKind.Power ? 0.4 : type.Rating / 1000.0 + 0.3;
                    footprint = new StrandFootprint(width, Translations.T(type.Name, type.NameArgument), underground: !type.Overhead);
                    return true;
                }

                default:
                {
                    CatalogAsset asset = AssetCatalog.Current.Find(strand.Preset) ?? AssetCatalog.Current.FindLoose(strand.Preset);
                    if (asset == null)
                    {
                        problem = Translations.T("Unknown prop '{0}'. Type assets props for the list.", strand.Preset);
                        return false;
                    }

                    AssetDefinition d = asset.Definition;
                    double width = d.Id.Contains("tree")
                        ? TreeFootprint
                        : Math.Max(0.3, Math.Min(2.0, Math.Min(d.WidthMetres, d.DepthMetres)));
                    footprint = new StrandFootprint(width, Translations.T(d.Name));
                    return true;
                }
            }
        }

        /// <summary>The road preset laid out for the game's traffic side, or null.</summary>
        public static CrossSection Road(string id) => RoadPresets.Get(id, Sides.Road);

        /// <summary>
        /// The rail preset with this id, or composed from its words
        /// (<c>heavy single none</c>) in the rules in force; null with the first
        /// word not understood when it cannot be.
        /// </summary>
        public static RailCrossSection Rail(string preset, out string badWord)
        {
            badWord = null;
            if (string.IsNullOrWhiteSpace(preset))
            {
                return null;
            }

            RailCrossSection byId = RailPresets.Get(preset);
            if (byId != null)
            {
                return byId;
            }

            var choice = new RailPresetChoice();
            var words = new List<string>(preset.Split(new[] { ' ', ',', '+' }, StringSplitOptions.RemoveEmptyEntries));
            badWord = choice.Apply(words, RailRules.Current);
            if (badWord != null)
            {
                return null;
            }

            try
            {
                return choice.Section(RailRules.Current);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        /// <summary>The prop's full id as placed (a loose id found in one package becomes its full id).</summary>
        public static string PropId(string preset) =>
            (AssetCatalog.Current.Find(preset) ?? AssetCatalog.Current.FindLoose(preset))?.FullId ?? preset;
    }
}
