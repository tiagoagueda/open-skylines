using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Core.Assets
{
    /// <summary>
    /// The edits the asset editor makes that touch more than one field, kept
    /// here (Unity-free) so they are tested and so the editor stays a thin
    /// layer of fields: changing an asset's type, a vehicle's role, mode,
    /// seats and energy sources, a landmark's real-world location typed as
    /// text, and a package's dependency rows. See docs/ASSETS.md, "Using it".
    /// </summary>
    public static class AssetEditing
    {
        static readonly Regex s_Osm = new Regex(@"^(?:https?://(?:www\.)?openstreetmap\.org/)?(node|way|relation)[/ ]([0-9]{1,15})/?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        // ---------- Type ----------

        /// <summary>
        /// Changes an asset's type. Zones that were the old type's defaults
        /// follow the new type. A new vehicle gets the typical figures of its
        /// role (unless it already has its own) and loses what vehicles
        /// cannot have and the file would not keep: zones, a real-world
        /// location and the landmark table.
        /// </summary>
        public static void SetType(AssetDefinition a, BuildingType type)
        {
            if (a.Type == type)
            {
                return;
            }

            bool defaultZones = a.Zones.SequenceEqual(AssetDefinition.DefaultZones(a.Type));
            a.Type = type;
            if (defaultZones)
            {
                a.Zones = AssetDefinition.DefaultZones(type);
            }

            if (type == BuildingType.Vehicle)
            {
                a.Zones = new List<string>();
                a.Location = null;
                a.Unique = false;
                a.RealName = string.Empty;
                if (!HasOwnFigures(a.Spec))
                {
                    ResetVehicleSpec(a);
                }
            }
        }

        // ---------- Vehicles ----------

        /// <summary>The role the game uses for this vehicle: its own, or the one guessed from its size and load.</summary>
        public static string EffectiveRole(AssetDefinition a) => a.Role.Length > 0 ? a.Role : AssetDefinition.GuessRole(a);

        /// <summary>The figures a file with only mode, speed, passengers and cargo would get (<see cref="VehicleSpec.Defaults"/>).</summary>
        public static VehicleSpec DefaultSpec(AssetDefinition a) =>
            VehicleSpec.Defaults(EffectiveRole(a), a.Mode, a.Passengers, a.CargoTonnes, a.DepthMetres);

        /// <summary>Replaces every performance, capacity detail, energy, emissions and cost figure with the typicals for the role, keeping the passengers.</summary>
        public static void ResetVehicleSpec(AssetDefinition a)
        {
            a.Spec = DefaultSpec(a);
            a.Passengers = a.Spec.Passengers;
        }

        /// <summary>Whether the vehicle's figures are still exactly the typicals for its role, mode, load and length.</summary>
        public static bool IsDefaultSpec(AssetDefinition a) => SpecText(a.Spec) == SpecText(DefaultSpec(a));

        /// <summary>
        /// Applies a change to a vehicle's role, mode, load or length. While
        /// its figures are the typicals of the old values they move to the
        /// typicals of the new ones; figures the author has typed are kept.
        /// </summary>
        public static void EditVehicle(AssetDefinition a, Action<AssetDefinition> change)
        {
            bool wasDefault = IsDefaultSpec(a);
            change(a);
            if (wasDefault)
            {
                ResetVehicleSpec(a);
            }
        }

        /// <summary>Seats for passengers; the passengers are seats plus standing.</summary>
        public static void SetSeats(AssetDefinition a, int seats)
        {
            a.Spec.Seats = Math.Max(0, seats);
            a.Passengers = a.Spec.Passengers;
        }

        /// <summary>Standing places; the passengers are seats plus standing.</summary>
        public static void SetStanding(AssetDefinition a, int standing)
        {
            a.Spec.Standing = Math.Max(0, standing);
            a.Passengers = a.Spec.Passengers;
        }

        /// <summary>
        /// The second energy source of a hybrid or dual-mode vehicle. None
        /// makes it a single-source vehicle; a first second source makes a
        /// single-source powertrain parallel, as a file without a powertrain
        /// is read.
        /// </summary>
        public static void SetSecondary(AssetDefinition a, EnergySource source)
        {
            VehicleSpec s = a.Spec;
            s.Secondary = source;
            if (source == EnergySource.None)
            {
                s.SecondaryPerKm = 0;
                s.SecondaryRangeKm = 0;
                s.Powertrain = PowertrainKind.Single;
            }
            else if (s.Powertrain == PowertrainKind.Single)
            {
                s.Powertrain = PowertrainKind.Parallel;
            }
        }

        /// <summary>The electrification systems as the editor shows them: "25kV 50Hz AC, 1.5kV DC".</summary>
        public static string PowerSystemsText(VehicleSpec s) => string.Join(", ", s.PowerSystems.Select(p => p.ToString()));

        /// <summary>Reads electrification systems separated by commas or semicolons; empty for any. False, changing nothing, when one is not read.</summary>
        public static bool TrySetPowerSystems(VehicleSpec s, string text)
        {
            var parsed = new List<OpenSkylines.Core.Rail.PowerSystem>();
            foreach (string part in (text ?? string.Empty).Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).Where(p => p.Length > 0))
            {
                if (!OpenSkylines.Core.Rail.PowerSystem.TryParse(part, out OpenSkylines.Core.Rail.PowerSystem p) || p.IsNone)
                {
                    return false;
                }

                if (!parsed.Contains(p))
                {
                    parsed.Add(p);
                }
            }

            s.PowerSystems = parsed.ToArray();
            return true;
        }

        static bool HasOwnFigures(VehicleSpec s) => s.PriceEuros > 0 || s.LifeYears > 0 || s.PowerKw > 0 || s.EmptyMassTonnes > 0 || s.Primary != EnergySource.None;

        static string SpecText(VehicleSpec s)
        {
            var w = new TomlWriter();
            s.Write(w);
            return w.ToString();
        }

        // ---------- Real-world location ----------

        /// <summary>A location's latitude and longitude as the editor shows them: "38.7272065, -9.1890835"; empty for none.</summary>
        public static string CoordinatesText(AssetLocation l) => l == null
            ? string.Empty
            : string.Format(CultureInfo.InvariantCulture, "{0:0.#######}, {1:0.#######}", l.Latitude, l.Longitude);

        /// <summary>
        /// Reads a latitude and longitude in WGS 84 degrees as maps copy
        /// them: "38.7272065, -9.1890835", "38.7272065 -9.1890835", or with
        /// hemispheres, "38.7272065 N, 9.1890835 W" (° signs allowed). Rounded
        /// to 7 decimals (about a centimetre). False when it is not two numbers
        /// on the Earth.
        /// </summary>
        public static bool TryParseCoordinates(string text, out double latitude, out double longitude)
        {
            latitude = longitude = 0;
            string s = (text ?? string.Empty).Replace("°", " ").Trim();
            string[] parts = s.Contains(",")
                ? s.Split(',')
                : Regex.Split(s, @"(?<=[0-9NSEWnsew])\s+(?=[-+0-9])");
            if (parts.Length != 2 || !TryDegrees(parts[0], "N", "S", out latitude) || !TryDegrees(parts[1], "E", "W", out longitude))
            {
                return false;
            }

            latitude = Math.Round(latitude, 7);
            longitude = Math.Round(longitude, 7);
            return latitude >= -90 && latitude <= 90 && longitude >= -180 && longitude <= 180;
        }

        static bool TryDegrees(string text, string positive, string negative, out double degrees)
        {
            string t = text.Trim();
            int sign = 1;
            if (t.EndsWith(positive, StringComparison.OrdinalIgnoreCase))
            {
                t = t.Substring(0, t.Length - 1).Trim();
            }
            else if (t.EndsWith(negative, StringComparison.OrdinalIgnoreCase))
            {
                t = t.Substring(0, t.Length - 1).Trim();
                sign = -1;
            }

            bool ok = double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out degrees) && !double.IsNaN(degrees) && !double.IsInfinity(degrees);
            if (ok && sign < 0)
            {
                if (degrees < 0) return false; // "-9 W" is ambiguous
                degrees = -degrees;
            }

            return ok;
        }

        /// <summary>
        /// Sets where an asset stands in the real world from typed text:
        /// empty removes the location, coordinates add or move it (keeping its
        /// heading, elevation and OpenStreetMap reference). False, changing
        /// nothing, when the text is not read.
        /// </summary>
        public static bool TrySetCoordinates(AssetDefinition a, string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                a.Location = null;
                return true;
            }

            if (!TryParseCoordinates(text, out double lat, out double lon))
            {
                return false;
            }

            a.Location ??= new AssetLocation();
            a.Location.Latitude = lat;
            a.Location.Longitude = lon;
            return true;
        }

        /// <summary>An optional figure as text: empty for NaN (not given).</summary>
        public static string OptionalText(double value) => double.IsNaN(value) ? string.Empty : value.ToString("0.##", CultureInfo.InvariantCulture);

        /// <summary>Reads an optional figure: empty is NaN (not given). False when it is not a number.</summary>
        public static bool TryParseOptional(string text, out double value)
        {
            value = double.NaN;
            string t = (text ?? string.Empty).Trim();
            return t.Length == 0 || (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && !double.IsNaN(value) && !double.IsInfinity(value));
        }

        /// <summary>
        /// An OpenStreetMap reference in the file's form ("node/1165292664",
        /// "way/123", "relation/9"), also from a pasted openstreetmap.org link
        /// or "way 123"; empty stays empty. Null when it is not one.
        /// </summary>
        public static string NormaliseOsm(string text)
        {
            string t = (text ?? string.Empty).Trim();
            if (t.Length == 0)
            {
                return string.Empty;
            }

            Match m = s_Osm.Match(t);
            return m.Success ? m.Groups[1].Value.ToLowerInvariant() + "/" + m.Groups[2].Value : null;
        }

        // ---------- Dependencies and conflicts ----------

        /// <summary>Replaces one row of a dependency or conflict list (an id and a version range), trimmed.</summary>
        public static void SetEntry(List<KeyValuePair<string, string>> entries, int index, string id, string range)
        {
            if (index < 0 || index >= entries.Count)
            {
                return;
            }

            entries[index] = new KeyValuePair<string, string>((id ?? string.Empty).Trim(), (range ?? string.Empty).Trim());
        }

        /// <summary>Adds an empty row (written as nothing until it has an id).</summary>
        public static void AddEntry(List<KeyValuePair<string, string>> entries) => entries.Add(new KeyValuePair<string, string>(string.Empty, "*"));

        /// <summary>
        /// What is wrong with one row; None when it is fine or still empty.
        /// Matches what the game's manifest reader refuses, so the editor can
        /// mark the row itself.
        /// </summary>
        public static DependencyProblem CheckEntry(string id, string range, string ownId)
        {
            string i = (id ?? string.Empty).Trim();
            if (i.Length == 0)
            {
                return DependencyProblem.None;
            }

            if (!ModManifest.IsValidId(i))
            {
                return DependencyProblem.Id;
            }

            if (i == (ownId ?? string.Empty).Trim())
            {
                return DependencyProblem.Self;
            }

            string r = (range ?? string.Empty).Trim();
            return r.Length == 0 || VersionRange.TryParse(r, out _, out _) ? DependencyProblem.None : DependencyProblem.Range;
        }
    }

    /// <summary>What <see cref="AssetEditing.CheckEntry"/> found wrong with a dependency or conflict row.</summary>
    public enum DependencyProblem
    {
        None,
        /// <summary>Not a package id (lower-case, dotted, such as someone.props).</summary>
        Id,
        /// <summary>The package's own id.</summary>
        Self,
        /// <summary>Not a version range.</summary>
        Range,
    }
}
