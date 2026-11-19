using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OpenSkylines.Core.Assets
{
    public enum CheckSeverity
    {
        /// <summary>Worth knowing; nothing to fix.</summary>
        Info,
        /// <summary>Probably wrong; the asset can still be packed.</summary>
        Warning,
        /// <summary>The game would refuse or misplace the asset; packing is blocked.</summary>
        Error,
    }

    public readonly struct CheckResult
    {
        public readonly CheckSeverity Severity;
        /// <summary>Stable code, for tests and for the editor to point at a field.</summary>
        public readonly string Code;
        public readonly string Message;

        public CheckResult(CheckSeverity severity, string code, string message)
        {
            Severity = severity;
            Code = code;
            Message = message;
        }

        public override string ToString() => $"{Severity} {Code}: {Message}";
    }

    /// <summary>
    /// The checks an asset must pass before it is packed: true 1:1 size
    /// (the model's units, its declared size against the measured one, storey
    /// heights, standing on the ground), metadata that fits its type, and an
    /// underground footprint usable for clash checks. The game can run the
    /// same checks when it loads a package.
    /// </summary>
    public static class AssetChecks
    {
        /// <summary>Declared and measured sizes may differ by this much (centimetre rounding and exporter noise).</summary>
        public const double SizeTolerance = 0.05;
        public const double MinStoreyMetres = 2.4;
        public const double MaxStoreyMetres = 6.0;
        /// <summary>Taller than any real building today, with room to spare.</summary>
        public const double MaxPlausibleMetres = 1200;
        public const double MinResidentialAreaPerHousehold = 20;
        public const double MinAreaPerJob = 5;
        public const long ManyTriangles = 500_000;

        public static bool HasErrors(IEnumerable<CheckResult> results) => results.Any(r => r.Severity == CheckSeverity.Error);

        /// <summary>
        /// Runs every check. <paramref name="model"/> may be null when the model
        /// could not be read; <paramref name="missingFiles"/> lists files the
        /// model needs that are not next to it.
        /// </summary>
        public static List<CheckResult> Run(AssetDefinition asset, GltfInfo model, IEnumerable<string> missingFiles = null)
        {
            var r = new List<CheckResult>();
            void Add(CheckSeverity s, string code, string message) => r.Add(new CheckResult(s, code, message));

            // Identity and metadata.
            if (!AssetDefinition.IsValidId(asset.Id))
            {
                Add(CheckSeverity.Error, "id", "The asset id must be lower-case letters, digits, '-' or '_', such as \"corner-house\".");
            }

            if (string.IsNullOrWhiteSpace(asset.Name))
            {
                Add(CheckSeverity.Warning, "name", "The asset has no name; players will see its id.");
            }

            foreach (string z in asset.Zones.Where(z => !AssetDefinition.ZoneGroups.Contains(z)))
            {
                Add(CheckSeverity.Error, "zones", $"'{z}' is not a zone the game knows.");
            }

            if (AssetDefinition.IsGrowable(asset.Type) && asset.Zones.Count == 0)
            {
                Add(CheckSeverity.Error, "zones", $"A {AssetDefinition.TypeName(asset.Type)} building grows on zoned land: pick at least one zone it fits.");
            }

            if (asset.Storeys < 1)
            {
                Add(CheckSeverity.Error, "storeys", "A building has at least one storey.");
            }

            if (asset.Households < 0 || asset.Jobs < 0 || asset.Visitors < 0)
            {
                Add(CheckSeverity.Error, "capacity", "Capacity cannot be negative.");
            }

            CheckCapacity(asset, Add);

            // The model itself.
            if (model == null)
            {
                Add(CheckSeverity.Error, "model", "The model could not be read.");
                CheckUnderground(asset, Bounds3.Empty, Add);
                return r;
            }

            foreach (string problem in model.Problems)
            {
                Add(problem.StartsWith("the model has no meshes", StringComparison.Ordinal) ? CheckSeverity.Error : CheckSeverity.Warning, "model", Capital(problem) + ".");
            }

            foreach (string ext in model.RequiredExtensions.Where(e => !GltfInfo.SupportedExtensions.Contains(e)))
            {
                Add(CheckSeverity.Error, "extension", $"The model needs the glTF extension {ext}, which the game cannot load. Export it without compression.");
            }

            foreach (string file in missingFiles ?? Enumerable.Empty<string>())
            {
                Add(CheckSeverity.Error, "files", $"The model needs '{file}', which is not next to it. Export as .glb to keep everything in one file.");
            }

            if (model.Triangles > ManyTriangles)
            {
                Add(CheckSeverity.Warning, "triangles", $"{model.Triangles:N0} triangles is a lot for one building; cities hold thousands of them.");
            }

            Bounds3 measured = model.Bounds.Scaled(AssetDefinition.UnitsToMetres(asset.Units));
            if (measured.IsEmpty)
            {
                CheckUnderground(asset, measured, Add);
                return r;
            }

            CheckUnits(asset, measured, Add);
            CheckSize(asset, measured, Add);
            CheckPlacement(measured, Add);
            CheckStoreys(asset, Add);
            CheckUnderground(asset, measured, Add);
            return r;
        }

        static void CheckUnits(AssetDefinition asset, Bounds3 m, Action<CheckSeverity, string, string> add)
        {
            double tallest = Math.Max(m.Height, Math.Max(m.Width, m.Depth));
            if (tallest > MaxPlausibleMetres || tallest < 2.0)
            {
                ModelUnits? better = SuggestUnits(asset, m);
                string hint = better.HasValue
                    ? $" If it was made in {Long(better.Value)}, set the model units to {AssetDefinition.UnitsName(better.Value)}: the size will be converted, not scaled."
                    : " Check the units it was exported in.";
                add(CheckSeverity.Error, "units",
                    $"At {Metres(m.Width)} by {Metres(m.Depth)} and {Metres(m.Height)} tall, this is not a real building size." + hint);
            }
        }

        /// <summary>The units that would bring a wrongly scaled model to a believable building size, if one does.</summary>
        public static ModelUnits? SuggestUnits(AssetDefinition asset, Bounds3 metres)
        {
            double current = AssetDefinition.UnitsToMetres(asset.Units);
            Bounds3 raw = metres.Scaled(1 / current);
            foreach (ModelUnits u in new[] { ModelUnits.Metres, ModelUnits.Centimetres, ModelUnits.Millimetres, ModelUnits.Feet, ModelUnits.Inches })
            {
                Bounds3 b = raw.Scaled(AssetDefinition.UnitsToMetres(u));
                double largest = b.Largest;
                double perStorey = b.Height / Math.Max(1, asset.Storeys);
                if (largest >= 2.0 && largest <= MaxPlausibleMetres && perStorey >= MinStoreyMetres * 0.75 && perStorey <= MaxStoreyMetres * 3)
                {
                    return u == asset.Units ? (ModelUnits?)null : u;
                }
            }

            return null;
        }

        static void CheckSize(AssetDefinition asset, Bounds3 m, Action<CheckSeverity, string, string> add)
        {
            void Compare(string what, double declared, double actual)
            {
                if (Math.Abs(declared - actual) > Math.Max(SizeTolerance, actual * 0.01))
                {
                    add(CheckSeverity.Error, "size", $"The {what} is set to {Metres(declared)} but the model measures {Metres(actual)}. Measure again to take the model's size.");
                }
            }

            Compare("width", asset.WidthMetres, m.Width);
            Compare("depth", asset.DepthMetres, m.Depth);
            Compare("height", asset.HeightMetres, AssetDefinition.HeightAboveGround(m));
        }

        static void CheckPlacement(Bounds3 m, Action<CheckSeverity, string, string> add)
        {
            if (m.MinY > 0.25)
            {
                add(CheckSeverity.Warning, "ground", $"The model floats {Metres(m.MinY)} above the ground. Its origin should be at ground level.");
            }
            else if (m.MinY < -0.5 && m.MaxY <= 0)
            {
                add(CheckSeverity.Error, "ground", "The whole model is below the ground. Its origin should be at ground level.");
            }
            else if (m.MinY < -0.5)
            {
                add(CheckSeverity.Info, "ground", $"The model reaches {Metres(-m.MinY)} below the ground; that part is hidden like a basement.");
            }

            double offX = Math.Abs(m.CentreX), offZ = Math.Abs(m.CentreZ);
            if ((offX > 1 && offX > m.Width * 0.1) || (offZ > 1 && offZ > m.Depth * 0.1))
            {
                add(CheckSeverity.Warning, "origin", $"The model is {Metres(Math.Sqrt(offX * offX + offZ * offZ))} off its origin. Put the origin in the middle of the footprint so it sits on its plot.");
            }
        }

        static void CheckStoreys(AssetDefinition asset, Action<CheckSeverity, string, string> add)
        {
            if (asset.Storeys < 1 || asset.HeightMetres <= 0)
            {
                return;
            }

            double perStorey = asset.HeightMetres / asset.Storeys;
            bool tallSpaces = asset.Type == BuildingType.Landmark || asset.Type == BuildingType.Transport || asset.Type == BuildingType.Utility || asset.Type == BuildingType.Industrial || asset.Type == BuildingType.Agricultural;
            if (perStorey < MinStoreyMetres)
            {
                add(CheckSeverity.Warning, "storeys", $"{asset.Storeys} storeys in {Metres(asset.HeightMetres)} is {Metres(perStorey)} a storey, lower than people can stand in.");
            }
            else if (perStorey > MaxStoreyMetres * 1.5 && !tallSpaces)
            {
                add(CheckSeverity.Warning, "storeys", $"{asset.Storeys} storeys in {Metres(asset.HeightMetres)} is {Metres(perStorey)} a storey. Is the storey count right?");
            }
        }

        static void CheckCapacity(AssetDefinition asset, Action<CheckSeverity, string, string> add)
        {
            double area = asset.FloorArea;
            if (asset.Type == BuildingType.Residential && asset.Households == 0)
            {
                add(CheckSeverity.Warning, "capacity", "A residential building with no households will stay empty.");
            }

            if ((asset.Type == BuildingType.Commercial || asset.Type == BuildingType.Office || asset.Type == BuildingType.Industrial || asset.Type == BuildingType.Agricultural) && asset.Jobs == 0)
            {
                add(CheckSeverity.Warning, "capacity", $"A {AssetDefinition.TypeName(asset.Type)} building with no jobs has no one working in it.");
            }

            if (area <= 0)
            {
                return;
            }

            if (asset.Households > 0 && area / asset.Households < MinResidentialAreaPerHousehold)
            {
                add(CheckSeverity.Warning, "capacity", $"{asset.Households} households in {Area(area)} of floor is {Area(area / asset.Households)} each; homes are rarely under {MinResidentialAreaPerHousehold} m².");
            }

            if (asset.Jobs > 0 && area / asset.Jobs < MinAreaPerJob)
            {
                add(CheckSeverity.Warning, "capacity", $"{asset.Jobs} jobs in {Area(area)} of floor is {Area(area / asset.Jobs)} each, too little room to work.");
            }
        }

        static void CheckUnderground(AssetDefinition asset, Bounds3 m, Action<CheckSeverity, string, string> add)
        {
            if (asset.BasementLevels < 0)
            {
                add(CheckSeverity.Error, "basement", "Basement levels cannot be negative.");
            }

            if (asset.UndergroundDepthMetres < 1.0)
            {
                add(CheckSeverity.Error, "underground", "Every building takes at least 1 m below ground for its foundations.");
            }
            else if (asset.BasementLevels > 0 && asset.UndergroundDepthMetres < asset.BasementLevels * MinStoreyMetres)
            {
                add(CheckSeverity.Error, "underground", $"{asset.BasementLevels} basement levels need at least {Metres(asset.BasementLevels * MinStoreyMetres)} below ground, not {Metres(asset.UndergroundDepthMetres)}.");
            }

            if (!m.IsEmpty && m.MinY < -0.5 && -m.MinY > asset.UndergroundDepthMetres + SizeTolerance)
            {
                add(CheckSeverity.Error, "underground", $"The model goes {Metres(-m.MinY)} below ground but the underground depth is {Metres(asset.UndergroundDepthMetres)}; tunnels would cut through it.");
            }

            if (asset.UndergroundFootprint.Count < 3)
            {
                add(CheckSeverity.Error, "footprint", "The underground footprint needs at least three corners.");
                return;
            }

            double area = asset.FootprintArea();
            if (area < 1)
            {
                add(CheckSeverity.Error, "footprint", "The underground footprint has no area.");
                return;
            }

            if (m.IsEmpty)
            {
                return;
            }

            double ground = m.Width * m.Depth;
            if (ground > 0 && area < ground * 0.5)
            {
                add(CheckSeverity.Warning, "footprint", $"The underground footprint ({Area(area)}) covers less than half of the building ({Area(ground)}); foundations usually reach the whole of it.");
            }

            double reach = asset.UndergroundFootprint.Max(p => Math.Max(Math.Max(m.MinX - p.X, p.X - m.MaxX), Math.Max(m.MinZ - p.Z, p.Z - m.MaxZ)));
            if (reach > 20)
            {
                add(CheckSeverity.Warning, "footprint", $"The underground footprint reaches {Metres(reach)} beyond the building. That is fine for a car park, but check it.");
            }
        }

        static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);

        static string Long(ModelUnits u) => u switch
        {
            ModelUnits.Centimetres => "centimetres",
            ModelUnits.Millimetres => "millimetres",
            ModelUnits.Inches => "inches",
            ModelUnits.Feet => "feet",
            _ => "metres",
        };

        static string Metres(double m) => m.ToString(Math.Abs(m) >= 100 ? "0" : "0.##", CultureInfo.InvariantCulture) + " m";
        static string Area(double m2) => m2.ToString(m2 >= 100 ? "N0" : "0.#", CultureInfo.InvariantCulture) + " m²";
    }
}
