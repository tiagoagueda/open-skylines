using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>A wind turbine as the wake model sees it: where it stands, its rotor, and whether it is at sea.</summary>
    public readonly struct WindTurbineSite
    {
        public readonly float X, Z;
        public readonly float RotorDiameter;
        public readonly bool Offshore;

        public WindTurbineSite(float x, float z, float rotorDiameter, bool offshore)
        {
            X = x;
            Z = z;
            RotorDiameter = Math.Max(1f, rotorDiameter);
            Offshore = offshore;
        }
    }

    /// <summary>One turbine's wind this hour, for the wind farm panel (issue #246): the free wind at its hub, what the wakes upwind leave of it, and its output.</summary>
    public readonly struct WindTurbineReading
    {
        /// <summary>The free wind at the hub before any wake, m/s (<see cref="WindFarms.HubSpeed"/>).</summary>
        public readonly float FreeSpeed;

        /// <summary>The share of the free wind left by the wakes of the turbines upwind, thousandths (1000: none).</summary>
        public readonly int WakePermille;

        /// <summary>Output, thousandths of its rating (<see cref="WindFarms.OutputPermille"/>).</summary>
        public readonly int OutputPermille;

        public WindTurbineReading(float freeSpeed, int wakePermille, int outputPermille)
        {
            FreeSpeed = freeSpeed;
            WakePermille = wakePermille;
            OutputPermille = outputPermille;
        }

        /// <summary>The wind the rotor meets, wakes and all, m/s.</summary>
        public float Speed => WakePermille < 1000 ? FreeSpeed * Math.Max(0, WakePermille) / 1000f : FreeSpeed;
    }

    /// <summary>A wind farm at the last solve: what its substation has behind it on the array cables.</summary>
    public struct WindFarmSummary
    {
        /// <summary>Turbines with a cable path to the substation's 30 kV side.</summary>
        public int Turbines;

        /// <summary>Watts the turbines give now (nothing when the substation is not on the grid).</summary>
        public long OutputWatts;

        /// <summary>Their rating together, watts.</summary>
        public long RatedWatts;

        /// <summary>Watts the wind would let them give now, wakes and all, if the grid takes it.</summary>
        public long AvailableWatts;
    }

    /// <summary>
    /// Wind farms, on land and offshore (issue #43). The player places every
    /// turbine one by one (<see cref="OutputProfile.Wind"/> producers in
    /// <see cref="UtilityCatalog"/>), joins them with 30 kV array cables
    /// (<see cref="ArrayCableId"/>) to the farm's substation, its service
    /// building (a transformer whose low side is <see cref="ArrayRating"/>),
    /// and connects that to a medium- or high-voltage line. The power solver
    /// does the rest: a turbine with no cable path to a substation on the
    /// grid has nowhere to send its power, so it makes nothing.
    ///
    /// Each turbine's output follows the hour's mean wind
    /// (<see cref="WeatherState"/>, saved with the weather) at its hub
    /// (<see cref="WeatherEffects.WindAtHeight"/>), faster on exposed ground
    /// (<see cref="Relief"/>) and over the open sea, slowed in the wakes of
    /// the turbines upwind of it (<see cref="WakePermille"/>, a Jensen wake
    /// model), through the power curve of <see cref="WindField.TurbinePower"/>:
    /// nothing below cut-in, full at rated speed, stopped in a storm. A lone
    /// onshore turbine on flat ground gives exactly
    /// <see cref="WindField.TurbinePermille"/>. Everything depends only on
    /// saved state (the weather, the map, where the turbines stand), so it
    /// needs nothing saved of its own. Plain C#.
    /// </summary>
    public static class WindFarms
    {
        /// <summary>Voltage of the array cables and the turbines' connection, units of 100 V (30 kV).</summary>
        public const ushort ArrayRating = 300;

        /// <summary>The array cable's line type id.</summary>
        public const string ArrayCableId = "power.wind_array_cable";

        /// <summary>Roughness of the open sea, metres: the wind hardly slows towards the water.</summary>
        public const float SeaRoughness = 0.0002f;

        /// <summary>The 10 m wind over the open sea against the weather's reading on land: no hills, trees or towns to slow it.</summary>
        public const float SeaWindFactor = 1.2f;

        /// <summary>Least distance between two turbines, in rotor diameters of the larger.</summary>
        public const float SpacingRotors = 3f;

        /// <summary>How fast a wake widens with distance downwind (the Jensen wake decay constant): faster over rough land than over the sea.</summary>
        public const float WakeDecayLand = 0.075f, WakeDecaySea = 0.04f;

        /// <summary>Thrust coefficient of a turbine working below rated speed.</summary>
        public const float ThrustCoefficient = 0.8f;

        /// <summary>How far the relief is measured round a turbine, metres.</summary>
        public const float ReliefRadius = 600f;

        /// <summary>Wind gained per metre the site stands above its surroundings (a ridge), and the limits of that gain or loss.</summary>
        public const float ExposurePerMetre = 0.002f, MinExposure = 0.85f, MaxExposure = 1.3f;

        /// <summary>A large turbine's sound power, dB(A) re 1 pW, heard from its nacelle.</summary>
        public const float SoundPowerDb = 105f;

        /// <summary>The noise model takes line sources: a turbine is a short line this long at its hub.</summary>
        public const float NoiseLineMetres = 10f;

        /// <summary>The wind when the sky does not run (tests, the stand-in climate): a moderate north-westerly, as on the Portuguese coast.</summary>
        public static WeatherState StandInWind => new WeatherState { WindSpeed = 5.5f, WindGust = 8f, WindFrom = 315f };

        public static bool IsTurbine(FacilityType type) => type != null && type.Output == OutputProfile.Wind && type.Role == FacilityRole.Producer;

        public static bool IsOffshore(FacilityType type) => IsTurbine(type) && type.Site == SiteRequirement.OpenSea;

        /// <summary>A wind farm's substation: a transformer with the array cables' voltage on its low side.</summary>
        public static bool IsSubstation(FacilityType type) => type != null && type.Role == FacilityRole.Transformer && type.LowRating == ArrayRating;

        /// <summary>The models that may stand where the ground is land (water false) or sea, in catalogue order: what the placement tool offers there.</summary>
        public static List<FacilityType> ModelsFor(bool sea)
        {
            var models = new List<FacilityType>();
            foreach (FacilityType f in UtilityCatalog.Facilities)
            {
                if (IsTurbine(f) && IsOffshore(f) == sea)
                {
                    models.Add(f);
                }
            }

            return models;
        }

        // ---------------------------------------------------------------- placement

        /// <summary>Least distance between two turbines, metres.</summary>
        public static float Spacing(FacilityType a, FacilityType b) =>
            SpacingRotors * Math.Max(a?.RotorDiameterM ?? 0f, b?.RotorDiameterM ?? 0f);

        /// <summary>
        /// Why a turbine cannot stand here, or null: an onshore model on land
        /// only, an offshore one in the sea only and no deeper than its
        /// foundation allows, and every turbine at least <see cref="Spacing"/>
        /// from the others. <paramref name="water"/>: the spot is under
        /// water; <paramref name="sea"/>: that water is the sea (tidal);
        /// <paramref name="depth"/>: metres of water there.
        /// </summary>
        public static string PlacementRefusal(FacilityType type, float x, float z, bool water, bool sea, float depth,
            IEnumerable<(FacilityType type, float x, float z)> others)
        {
            if (!IsTurbine(type))
            {
                return null;
            }

            if (IsOffshore(type))
            {
                if (!water || !sea)
                {
                    return Translations.Mark("An offshore turbine stands in the sea: use an onshore model on land.");
                }

                if (type.MaxWaterDepthM > 0f && depth > type.MaxWaterDepthM)
                {
                    return Translations.Mark("The sea is too deep here for the turbine's foundation.");
                }
            }
            else if (water)
            {
                return Translations.Mark("An onshore turbine stands on land: use an offshore model in the sea.");
            }

            if (others != null)
            {
                foreach ((FacilityType otherType, float ox, float oz) in others)
                {
                    if (!IsTurbine(otherType))
                    {
                        continue;
                    }

                    float dx = ox - x, dz = oz - z, spacing = Spacing(type, otherType);
                    if (dx * dx + dz * dz < spacing * spacing)
                    {
                        return Translations.Mark("Too close to another wind turbine: each would steal the other's wind.");
                    }
                }
            }

            return null;
        }

        // ---------------------------------------------------------------- the wind at the hub

        /// <summary>
        /// How far a site stands above its surroundings, metres: its ground
        /// less the mean of eight points <see cref="ReliefRadius"/> round it
        /// (negative in a valley). <paramref name="ground"/> gives the ground
        /// height at (x, z).
        /// </summary>
        public static float Relief(Func<float, float, float> ground, float x, float z)
        {
            if (ground == null)
            {
                return 0f;
            }

            double sum = 0.0;
            for (int k = 0; k < 8; k++)
            {
                double a = k * Math.PI / 4.0;
                sum += ground(x + (float)(Math.Sin(a) * ReliefRadius), z + (float)(Math.Cos(a) * ReliefRadius));
            }

            float relief = ground(x, z) - (float)(sum / 8.0);
            return float.IsNaN(relief) ? 0f : relief;
        }

        /// <summary>The wind on a site of this relief against flat ground: more on a ridge, less in a valley.</summary>
        public static float Exposure(float reliefMetres) =>
            float.IsNaN(reliefMetres) ? 1f : Math.Max(MinExposure, Math.Min(MaxExposure, 1f + ExposurePerMetre * reliefMetres));

        /// <summary>
        /// The free wind at a turbine's hub this hour, m/s, before any wake:
        /// on land the log profile over rough ground (<see cref="WindField.HubRoughness"/>)
        /// times the site's <see cref="Exposure"/>; offshore the stronger sea
        /// wind (<see cref="SeaWindFactor"/>) over smooth water.
        /// </summary>
        public static float HubSpeed(in WeatherState w, FacilityType type, float reliefMetres)
        {
            float hub = type != null && type.HubHeightM > 0f ? type.HubHeightM : WindField.HubHeight;
            if (IsOffshore(type))
            {
                var sea = new WeatherState { WindSpeed = Math.Max(0f, w.WindSpeed) * SeaWindFactor };
                return WeatherEffects.WindAtHeight(sea, hub, SeaRoughness);
            }

            return WeatherEffects.WindAtHeight(w, hub, WindField.HubRoughness) * Exposure(reliefMetres);
        }

        // ---------------------------------------------------------------- wakes

        /// <summary>
        /// The share of the free wind turbine <paramref name="index"/> of
        /// <paramref name="turbines"/> catches, thousandths (1000: no wake),
        /// with the wind from <paramref name="fromDegrees"/> (clockwise from
        /// north; X east, Z north). Each turbine upwind whose wake (widening
        /// by <see cref="WakeDecayLand"/> or <see cref="WakeDecaySea"/> per
        /// metre) reaches it takes (1 - √(1 - Ct)) (r / r_wake)² of the wind;
        /// wakes add as the root of the sum of their squares. Each deficit is
        /// rounded to whole thousandths and summed as integers, so the answer
        /// does not depend on the order of the list.
        /// </summary>
        public static int WakePermille(IReadOnlyList<WindTurbineSite> turbines, int index, float fromDegrees)
        {
            if (turbines == null || index < 0 || index >= turbines.Count)
            {
                return 1000;
            }

            double a = (float.IsNaN(fromDegrees) ? 0f : fromDegrees) * Math.PI / 180.0;
            double ux = Math.Sin(a), uz = Math.Cos(a);   // towards where the wind comes from
            WindTurbineSite me = turbines[index];
            double decay = me.Offshore ? WakeDecaySea : WakeDecayLand;
            double initial = 1.0 - Math.Sqrt(1.0 - ThrustCoefficient);
            long squares = 0;
            for (int j = 0; j < turbines.Count; j++)
            {
                if (j == index)
                {
                    continue;
                }

                WindTurbineSite other = turbines[j];
                double dx = other.X - me.X, dz = other.Z - me.Z;
                double upwind = dx * ux + dz * uz;          // how far upwind of me it stands
                if (!(upwind > 1.0))
                {
                    continue;
                }

                double lateral = Math.Abs(dx * uz - dz * ux);
                double r = other.RotorDiameter * 0.5;
                double wake = r + decay * upwind;
                if (lateral >= wake + me.RotorDiameter * 0.25)
                {
                    continue;
                }

                long deficit = (long)Math.Round(1000.0 * initial * (r / wake) * (r / wake));
                squares += deficit * deficit;
            }

            long total = (long)Math.Round(Math.Sqrt(squares));
            return (int)Math.Max(0, 1000 - Math.Min(1000, total));
        }

        // ---------------------------------------------------------------- output

        /// <summary>
        /// A turbine's output this hour, thousandths of its rating: the
        /// power curve (<see cref="WindField.TurbinePower"/>) at its hub's
        /// free wind (<see cref="HubSpeed"/>) times the share left by the
        /// wakes (<see cref="WakePermille"/>).
        /// </summary>
        public static int OutputPermille(in WeatherState w, FacilityType type, float reliefMetres, int wakePermille)
        {
            float speed = HubSpeed(w, type, reliefMetres);
            if (wakePermille < 1000)
            {
                speed *= Math.Max(0, wakePermille) / 1000f;
            }

            return (int)Math.Round(1000.0 * WindField.TurbinePower(speed));
        }

        /// <summary>Every turbine's output this hour, thousandths of its rating, wakes and all; the lists run in parallel.</summary>
        public static int[] OutputsPermille(in WeatherState w, IReadOnlyList<FacilityType> types, IReadOnlyList<WindTurbineSite> sites, IReadOnlyList<float> reliefs)
        {
            WindTurbineReading[] readings = Readings(w, types, sites, reliefs);
            var permille = new int[readings.Length];
            for (int i = 0; i < readings.Length; i++)
            {
                permille[i] = readings[i].OutputPermille;
            }

            return permille;
        }

        /// <summary>Every turbine's free hub wind, wake share and output this hour (issue #246); the lists run in parallel, as for <see cref="OutputsPermille"/>.</summary>
        public static WindTurbineReading[] Readings(in WeatherState w, IReadOnlyList<FacilityType> types, IReadOnlyList<WindTurbineSite> sites, IReadOnlyList<float> reliefs)
        {
            var readings = new WindTurbineReading[sites.Count];
            for (int i = 0; i < sites.Count; i++)
            {
                float relief = reliefs != null && i < reliefs.Count ? reliefs[i] : 0f;
                int wake = WakePermille(sites, i, w.WindFrom);
                readings[i] = new WindTurbineReading(HubSpeed(w, types[i], relief), wake, OutputPermille(w, types[i], relief, wake));
            }

            return readings;
        }

        // ---------------------------------------------------------------- farms

        /// <summary>
        /// Which points the array cables join: for each of
        /// <paramref name="count"/> points, the smallest point index it is
        /// cabled to (itself if none). Points with the same root are one
        /// farm's array; independent of the order of the cables.
        /// </summary>
        public static int[] Arrays(int count, IEnumerable<(int a, int b)> cables)
        {
            var parent = new int[count];
            for (int i = 0; i < count; i++)
            {
                parent[i] = i;
            }

            int Find(int i)
            {
                while (parent[i] != i)
                {
                    parent[i] = parent[parent[i]];
                    i = parent[i];
                }

                return i;
            }

            if (cables != null)
            {
                foreach ((int a, int b) in cables)
                {
                    if (a < 0 || b < 0 || a >= count || b >= count)
                    {
                        continue;
                    }

                    int ra = Find(a), rb = Find(b);
                    if (ra != rb)
                    {
                        // The smaller index becomes the root, so the result does not depend on the cables' order.
                        if (ra < rb) parent[rb] = ra;
                        else parent[ra] = rb;
                    }
                }
            }

            var roots = new int[count];
            for (int i = 0; i < count; i++)
            {
                roots[i] = Find(i);
            }

            return roots;
        }

        // ---------------------------------------------------------------- noise

        /// <summary>
        /// A turbine for the noise model (issue #110): a short line source at
        /// its hub of <see cref="SoundPowerDb"/> in all, which from more than
        /// a few metres away is heard as the point source it is.
        /// </summary>
        public static NoiseLine NoiseOf(FacilityType type, float x, float baseY, float z)
        {
            float hub = baseY + (type != null && type.HubHeightM > 0f ? type.HubHeightM : WindField.HubHeight);
            float half = NoiseLineMetres * 0.5f;
            return new NoiseLine(x - half, hub, z, x + half, hub, z, SoundPowerDb - 10f * (float)Math.Log10(NoiseLineMetres));
        }
    }
}
