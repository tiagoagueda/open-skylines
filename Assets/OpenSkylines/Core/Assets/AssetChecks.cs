using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;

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
        /// <summary>The smallest believable building, in its largest dimension.</summary>
        public const double MinBuildingMetres = 2.0;
        /// <summary>The smallest believable prop (a bollard, a bin), in its largest dimension.</summary>
        public const double MinPropMetres = 0.3;
        /// <summary>Props sit on a footing or a root ball rather than foundations.</summary>
        public const double MinPropFootingMetres = 0.3;
        public const double MinResidentialAreaPerHousehold = 20;
        public const double MinAreaPerJob = 5;
        public const long ManyTriangles = 500_000;
        /// <summary>A car needs about 12.5 m² of bay and as much again of aisle; less than this per space cannot be driven.</summary>
        public const double MinAreaPerParkingSpace = 20;
        /// <summary>A 12 m bus in a 3.5 m lane, with room to pull out.</summary>
        public const double MinAreaPerBusBay = 45;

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
                Add(CheckSeverity.Error, "id", T("The asset id must be lower-case letters, digits, '-' or '_', such as \"corner-house\"."));
            }

            if (string.IsNullOrWhiteSpace(asset.Name))
            {
                Add(CheckSeverity.Warning, "name", T("The asset has no name; players will see its id."));
            }

            foreach (string z in asset.Zones.Where(z => !AssetDefinition.ZoneGroups.Contains(z)))
            {
                Add(CheckSeverity.Error, "zones", T("'{0}' is not a zone the game knows.", z));
            }

            if (AssetDefinition.IsGrowable(asset.Type) && asset.Zones.Count == 0)
            {
                Add(CheckSeverity.Error, "zones", T("This type of building grows on zoned land: pick at least one zone it fits."));
            }

            if (asset.Storeys < 1)
            {
                Add(CheckSeverity.Error, "storeys", T("A building has at least one storey."));
            }

            if (asset.Households < 0 || asset.Jobs < 0 || asset.Visitors < 0)
            {
                Add(CheckSeverity.Error, "capacity", T("Capacity cannot be negative."));
            }

            CheckCapacity(asset, Add);
            CheckVehicle(asset, Add);
            CheckTransport(asset, Add);

            // The model itself.
            if (model == null)
            {
                Add(CheckSeverity.Error, "model", T("The model could not be read."));
                if (asset.Type != BuildingType.Vehicle) CheckUnderground(asset, Bounds3.Empty, Add);
                return r;
            }

            foreach (string problem in model.Problems)
            {
                Add(CheckSeverity.Warning, "model", problem);
            }

            if (model.MeshCount == 0)
            {
                Add(CheckSeverity.Error, "model", T("The model has no meshes in its scene."));
            }

            foreach (string ext in model.RequiredExtensions.Where(e => !GltfInfo.SupportedExtensions.Contains(e)))
            {
                Add(CheckSeverity.Error, "extension", T("The model needs the glTF extension {0}, which the game cannot load. Export it without compression.", ext));
            }

            foreach (string file in missingFiles ?? Enumerable.Empty<string>())
            {
                Add(CheckSeverity.Error, "files", T("The model needs '{0}', which is not next to it. Export as .glb to keep everything in one file.", file));
            }

            if (model.Triangles > ManyTriangles)
            {
                Add(CheckSeverity.Warning, "triangles", T("{0} triangles is a lot for one building; cities hold thousands of them.", DisplayUnits.Number(model.Triangles)));
            }

            Bounds3 measured = model.Bounds.Scaled(AssetDefinition.UnitsToMetres(asset.Units));
            if (measured.IsEmpty)
            {
                if (asset.Type != BuildingType.Vehicle) CheckUnderground(asset, measured, Add);
                return r;
            }

            CheckUnits(asset, measured, Add);
            CheckSize(asset, measured, Add);
            CheckPlacement(measured, Add);
            if (asset.Type == BuildingType.Vehicle)
            {
                // Vehicles have no storeys and nothing underground; a hull below the waterline is fine.
                return r;
            }

            CheckStoreys(asset, Add);
            CheckUnderground(asset, measured, Add);
            return r;
        }

        static void CheckUnits(AssetDefinition asset, Bounds3 m, Action<CheckSeverity, string, string> add)
        {
            double tallest = Math.Max(m.Height, Math.Max(m.Width, m.Depth));
            if (tallest > MaxPlausibleMetres || tallest < MinSize(asset.Type))
            {
                ModelUnits? better = SuggestUnits(asset, m);
                string size = T("At {0} by {1} and {2} tall, this is not a real building size.", Metres(m.Width), Metres(m.Depth), Metres(m.Height));
                string hint = better.HasValue
                    ? T("If it was made in {0}, set the model units to {1}: the size will be converted, not scaled.", Long(better.Value), AssetDefinition.UnitsName(better.Value))
                    : T("Check the units it was exported in.");
                // TRANSLATORS: two sentences of a check result, joined.
                add(CheckSeverity.Error, "units", T("{0} {1}", size, hint));
            }
        }

        /// <summary>The smallest believable size of an asset of this type, in its largest dimension.</summary>
        public static double MinSize(BuildingType type) => type == BuildingType.Prop || type == BuildingType.Vehicle ? MinPropMetres : MinBuildingMetres;

        /// <summary>Faster than any vehicle the game models (airliners cruise near 900 km/h).</summary>
        public const double MaxVehicleKmh = 1200;

        /// <summary>The units that would bring a wrongly scaled model to a believable building size, if one does. With storeys below 1 (unknown), only the overall size is judged.</summary>
        public static ModelUnits? SuggestUnits(AssetDefinition asset, Bounds3 metres)
        {
            double current = AssetDefinition.UnitsToMetres(asset.Units);
            Bounds3 raw = metres.Scaled(1 / current);
            foreach (ModelUnits u in new[] { ModelUnits.Metres, ModelUnits.Centimetres, ModelUnits.Millimetres, ModelUnits.Feet, ModelUnits.Inches })
            {
                Bounds3 b = raw.Scaled(AssetDefinition.UnitsToMetres(u));
                double largest = b.Largest;
                double perStorey = b.Height / Math.Max(1, asset.Storeys);
                bool storeysFit = asset.Storeys < 1 || (perStorey >= MinStoreyMetres * 0.75 && perStorey <= MaxStoreyMetres * 3);
                if (largest >= MinSize(asset.Type) && largest <= MaxPlausibleMetres && storeysFit)
                {
                    return u == asset.Units ? (ModelUnits?)null : u;
                }
            }

            return null;
        }

        static void CheckSize(AssetDefinition asset, Bounds3 m, Action<CheckSeverity, string, string> add)
        {
            void Compare([Localised] string what, double declared, double actual)
            {
                if (Math.Abs(declared - actual) > Math.Max(SizeTolerance, actual * 0.01))
                {
                    add(CheckSeverity.Error, "size", T(what, Metres(declared), Metres(actual)));
                }
            }

            Compare("The width is set to {0} but the model measures {1}. Measure again to take the model's size.", asset.WidthMetres, m.Width);
            Compare("The depth is set to {0} but the model measures {1}. Measure again to take the model's size.", asset.DepthMetres, m.Depth);
            Compare("The height is set to {0} but the model measures {1}. Measure again to take the model's size.", asset.HeightMetres, AssetDefinition.HeightAboveGround(m));
        }

        static void CheckPlacement(Bounds3 m, Action<CheckSeverity, string, string> add)
        {
            if (m.MinY > 0.25)
            {
                add(CheckSeverity.Warning, "ground", T("The model floats {0} above the ground. Its origin should be at ground level.", Metres(m.MinY)));
            }
            else if (m.MinY < -0.5 && m.MaxY <= 0)
            {
                add(CheckSeverity.Error, "ground", T("The whole model is below the ground. Its origin should be at ground level."));
            }
            else if (m.MinY < -0.5)
            {
                add(CheckSeverity.Info, "ground", T("The model reaches {0} below the ground; that part is hidden like a basement.", Metres(-m.MinY)));
            }

            double offX = Math.Abs(m.CentreX), offZ = Math.Abs(m.CentreZ);
            if ((offX > 1 && offX > m.Width * 0.1) || (offZ > 1 && offZ > m.Depth * 0.1))
            {
                add(CheckSeverity.Warning, "origin", T("The model is {0} off its origin. Put the origin in the middle of the footprint so it sits on its plot.", Metres(Math.Sqrt(offX * offX + offZ * offZ))));
            }
        }

        static void CheckStoreys(AssetDefinition asset, Action<CheckSeverity, string, string> add)
        {
            if (asset.Storeys < 1 || asset.HeightMetres <= 0 || asset.Type == BuildingType.Prop)
            {
                return;
            }

            double perStorey = asset.HeightMetres / asset.Storeys;
            bool tallSpaces = asset.Type == BuildingType.Landmark || asset.Type == BuildingType.Transport || asset.Type == BuildingType.Utility || asset.Type == BuildingType.Industrial || asset.Type == BuildingType.Agricultural;
            if (perStorey < MinStoreyMetres)
            {
                add(CheckSeverity.Warning, "storeys", Translations.N(asset.Storeys, "{0} storey in {1} is lower than people can stand in.", "{0} storeys in {1} is {2} a storey, lower than people can stand in.", asset.Storeys, Metres(asset.HeightMetres), Metres(perStorey)));
            }
            else if (perStorey > MaxStoreyMetres * 1.5 && !tallSpaces)
            {
                add(CheckSeverity.Warning, "storeys", Translations.N(asset.Storeys, "{0} storey of {1} is very tall. Is the storey count right?", "{0} storeys in {1} is {2} a storey. Is the storey count right?", asset.Storeys, Metres(asset.HeightMetres), Metres(perStorey)));
            }
        }

        static void CheckCapacity(AssetDefinition asset, Action<CheckSeverity, string, string> add)
        {
            double area = asset.FloorArea;
            if (asset.Type == BuildingType.Residential && asset.Households == 0)
            {
                add(CheckSeverity.Warning, "capacity", T("A residential building with no households will stay empty."));
            }

            if ((asset.Type == BuildingType.Commercial || asset.Type == BuildingType.Office || asset.Type == BuildingType.Industrial || asset.Type == BuildingType.Agricultural) && asset.Jobs == 0)
            {
                add(CheckSeverity.Warning, "capacity", T("A building of this type with no jobs has no one working in it."));
            }

            if (area <= 0)
            {
                return;
            }

            if (asset.Households > 0 && area / asset.Households < MinResidentialAreaPerHousehold)
            {
                add(CheckSeverity.Warning, "capacity", Translations.N(asset.Households, "{0} household in {1} of floor is too little room for a home.", "{0} households in {1} of floor is {2} each; homes are rarely under {3}.", asset.Households, Area(area), Area(area / asset.Households), Area(MinResidentialAreaPerHousehold)));
            }

            if (asset.Jobs > 0 && area / asset.Jobs < MinAreaPerJob)
            {
                add(CheckSeverity.Warning, "capacity", Translations.N(asset.Jobs, "{0} job in {1} of floor is too little room to work.", "{0} jobs in {1} of floor is {2} each, too little room to work.", asset.Jobs, Area(area), Area(area / asset.Jobs)));
            }
        }

        static void CheckVehicle(AssetDefinition asset, Action<CheckSeverity, string, string> add)
        {
            if (asset.Type != BuildingType.Vehicle)
            {
                return;
            }

            if (asset.MaxSpeedKmh <= 0 || asset.MaxSpeedKmh > MaxVehicleKmh)
            {
                add(CheckSeverity.Error, "vehicle", T("A vehicle needs a top speed between 1 and {0} km/h.", DisplayUnits.Number((long)MaxVehicleKmh)));
            }

            if (asset.Passengers < 0 || asset.CargoTonnes < 0)
            {
                add(CheckSeverity.Error, "vehicle", T("Passengers and cargo cannot be negative."));
            }
        }

        static void CheckTransport(AssetDefinition asset, Action<CheckSeverity, string, string> add)
        {
            if (!asset.HasTransport)
            {
                return;
            }

            if (asset.ParkingSpaces < 0 || asset.ParkingLevels < 0 || asset.BusBays < 0 || asset.StopBays < 0)
            {
                add(CheckSeverity.Error, "transport", T("Parking spaces, levels, bus bays and stop bays cannot be negative."));
                return;
            }

            if (asset.ParkingSpaces > 0 && asset.ParkingLevels < 1)
            {
                add(CheckSeverity.Error, "transport", T("A car park has its spaces on at least one level."));
                return;
            }

            // Basements may reach beyond the building above them: use whichever is larger.
            double plan = Math.Max(asset.WidthMetres * asset.DepthMetres, asset.UndergroundFootprint.Count >= 3 ? asset.FootprintArea() : 0);
            if (plan <= 0)
            {
                return;
            }

            if (asset.ParkingSpaces > 0 && plan * asset.ParkingLevels / asset.ParkingSpaces < MinAreaPerParkingSpace)
            {
                add(CheckSeverity.Warning, "transport", Translations.N(asset.ParkingSpaces, "{0} parking space on {1} of floor is too little room to drive in.", "{0} parking spaces on {1} of floor is {2} each; a car needs at least {3} with its share of the aisle.", asset.ParkingSpaces, Area(plan * asset.ParkingLevels), Area(plan * asset.ParkingLevels / asset.ParkingSpaces), Area(MinAreaPerParkingSpace)));
            }

            if (asset.BusBays > 0 && plan / asset.BusBays < MinAreaPerBusBay)
            {
                add(CheckSeverity.Warning, "transport", Translations.N(asset.BusBays, "{0} bus bay on {1} is too little room for a bus.", "{0} bus bays on {1} is {2} each; a bus needs at least {3}.", asset.BusBays, Area(plan), Area(plan / asset.BusBays), Area(MinAreaPerBusBay)));
            }
        }

        static void CheckUnderground(AssetDefinition asset, Bounds3 m, Action<CheckSeverity, string, string> add)
        {
            if (asset.BasementLevels < 0)
            {
                add(CheckSeverity.Error, "basement", T("Basement levels cannot be negative."));
            }

            bool prop = asset.Type == BuildingType.Prop;
            if (prop && asset.UndergroundDepthMetres < MinPropFootingMetres)
            {
                add(CheckSeverity.Error, "underground", T("Street furniture and trees take at least {0} below ground for a footing or roots.", Metres(MinPropFootingMetres)));
            }
            else if (!prop && asset.UndergroundDepthMetres < 1.0)
            {
                add(CheckSeverity.Error, "underground", T("Every building takes at least 1 m below ground for its foundations."));
            }
            else if (asset.BasementLevels > 0 && asset.UndergroundDepthMetres < asset.BasementLevels * MinStoreyMetres)
            {
                add(CheckSeverity.Error, "underground", Translations.N(asset.BasementLevels, "{0} basement level needs at least {1} below ground, not {2}.", "{0} basement levels need at least {1} below ground, not {2}.", asset.BasementLevels, Metres(asset.BasementLevels * MinStoreyMetres), Metres(asset.UndergroundDepthMetres)));
            }

            if (!m.IsEmpty && m.MinY < -0.5 && -m.MinY > asset.UndergroundDepthMetres + SizeTolerance)
            {
                add(CheckSeverity.Error, "underground", T("The model goes {0} below ground but the underground depth is {1}; tunnels would cut through it.", Metres(-m.MinY), Metres(asset.UndergroundDepthMetres)));
            }

            if (asset.UndergroundFootprint.Count < 3)
            {
                add(CheckSeverity.Error, "footprint", T("The underground footprint needs at least three corners."));
                return;
            }

            double area = asset.FootprintArea();
            if (area < (prop || asset.Type == BuildingType.Utility ? 0.05 : 1))
            {
                add(CheckSeverity.Error, "footprint", T("The underground footprint has no area."));
                return;
            }

            if (m.IsEmpty)
            {
                return;
            }

            // Trees, lamps, pylons and water towers spread far wider above ground than their footing.
            bool spreads = prop || asset.Type == BuildingType.Utility;
            double ground = m.Width * m.Depth;
            if (ground > 0 && area < ground * 0.5 && !spreads)
            {
                add(CheckSeverity.Warning, "footprint", T("The underground footprint ({0}) covers less than half of the building ({1}); foundations usually reach the whole of it.", Area(area), Area(ground)));
            }

            double reach = asset.UndergroundFootprint.Max(p => Math.Max(Math.Max(m.MinX - p.X, p.X - m.MaxX), Math.Max(m.MinZ - p.Z, p.Z - m.MaxZ)));
            if (reach > 20)
            {
                add(CheckSeverity.Warning, "footprint", T("The underground footprint reaches {0} beyond the building. That is fine for a car park, but check it.", Metres(reach)));
            }
        }

        static string Long(ModelUnits u) => u switch
        {
            ModelUnits.Centimetres => T("centimetres"),
            ModelUnits.Millimetres => T("millimetres"),
            ModelUnits.Inches => T("inches"),
            ModelUnits.Feet => T("feet"),
            _ => T("metres"),
        };

        static string T([Localised] string english) => Translations.T(english);
        static string T([Localised] string englishFormat, params object[] args) => Translations.T(englishFormat, args);

        /// <summary>A length in metres to the centimetre: the asset editor always works in true metres.</summary>
        public static string Metres(double m) =>
            Translations.TC(DisplayUnits.UnitContext, "{0} m", m.ToString(Math.Abs(m) >= 100 ? "#,0" : "#,0.##", Translations.Culture));

        public static string Area(double m2) =>
            Translations.TC(DisplayUnits.UnitContext, "{0} m²", m2.ToString(m2 >= 100 ? "#,0" : "#,0.#", Translations.Culture));
    }
}
