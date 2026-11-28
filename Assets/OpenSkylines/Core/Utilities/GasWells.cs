using System;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>
    /// Gas wells on the map's natural gas deposits (issue #256, docs/GEOLOGY.md
    /// "Gas wells"): a wellhead with its own processing feeds the gas mains,
    /// beside or instead of the city gate. It reaches the deposits like an oil
    /// and gas field (<see cref="ExtractionReach"/>, the premises + 1 km, any
    /// depth), opens only where surveys show gas within reach and inside an
    /// environmental permit for oil and gas (<see cref="ExtractionPermits"/>),
    /// gives its full rate while the field holds enough, then less as it
    /// empties, and takes what it gives out of the deposits' saved extraction
    /// layers. Pure: the utility system keeps each well's running state.
    /// </summary>
    public static class GasWells
    {
        /// <summary>The wellhead's facility type in <see cref="UtilityCatalog"/>.</summary>
        public const string TypeId = "gas.well";

        /// <summary>The industry resource its deposits and permits go by (core.economy's goods.lua).</summary>
        public const string Resource = "oil_gas";

        /// <summary>The good its gas is, for <see cref="ExtractionReach.KindsFor"/>: natural gas deposits only.</summary>
        public const string Good = "natural_gas";

        /// <summary>Energy in a tonne of natural gas, kWh (lower heating value, about 47 MJ/kg).</summary>
        public const double KwhPerTonne = 13_000;

        /// <summary>
        /// How fast a field gives up what it holds, years: the well gives at
        /// most what is left in reach spread over this many years, so it
        /// keeps its full rate on a large field and declines on a small or
        /// emptying one.
        /// </summary>
        public const double DeclineYears = 5;

        /// <summary>Below this share of its rate, thousandths, a well is worked out and gives nothing.</summary>
        public const int WorkedOutPermille = 50;

        /// <summary>
        /// What a well takes out of the deposits at once, tonnes: what it gives
        /// at each solve is a fraction of a tonne, too little to take from the
        /// deposits' cells one by one, so it is kept until it adds up to this.
        /// </summary>
        public const double TakeTonnes = 50;

        /// <summary>Its place in the gas network's merit order: before the city gate (and anything else at 0), as its gas costs nothing more to give.</summary>
        public const long MeritCentsPerMwh = -1;

        const double HoursPerYear = 8_760;

        public static bool IsWell(FacilityType type) => type != null && type.Id == TypeId;

        public static int FloorAreaM2(FacilityType type) => type == null ? 0 : (int)Math.Round(type.Size * type.Size);

        /// <summary>How far from its centre a well reaches the deposits, metres.</summary>
        public static float Reach(FacilityType type) => ExtractionReach.Radius(Resource, FloorAreaM2(type));

        public static MapPoint PointAt(float x, float z) => new MapPoint((int)Math.Round(x), (int)Math.Round(z));

        /// <summary>The natural gas surveys show left within reach of a well at <paramref name="at"/>, tonnes.</summary>
        public static double KnownTonnes(ResourceDeposits deposits, FacilityType type, MapPoint at)
        {
            if (deposits == null) return 0;
            double known = 0;
            foreach ((int i, int j) in deposits.CellsAround(at.X, at.Z, Reach(type)))
            {
                known += deposits.KnownRemaining(ResourceKind.NaturalGas, i, j);
            }

            return known;
        }

        /// <summary>The natural gas truly left within reach of a well at <paramref name="at"/>, tonnes (what it can take).</summary>
        public static double RemainingTonnes(ResourceDeposits deposits, FacilityType type, MapPoint at)
        {
            if (deposits == null) return 0;
            return new ExtractionSites(deposits).RemainingTonnes(Resource, Good, at, FloorAreaM2(type));
        }

        /// <summary>
        /// Why a well cannot be sunk at <paramref name="at"/>, or null: surveys
        /// must show at least <see cref="ExtractionSites.MinimumKnownTonnes"/>
        /// of gas within reach, and, given <paramref name="permits"/>, an
        /// environmental permit for oil and gas must cover the place.
        /// </summary>
        public static string Refusal(ResourceDeposits deposits, ExtractionPermits permits, FacilityType type, MapPoint at)
        {
            if (KnownTonnes(deposits, type, at) < ExtractionSites.MinimumKnownTonnes)
            {
                return Translations.Mark("No natural gas is known here: survey the ground for it first.");
            }

            if (permits != null && !permits.Covers(Resource, at))
            {
                return Translations.Mark("Needs an environmental permit for oil and gas here.");
            }

            return null;
        }

        /// <summary>
        /// What a well can give now, watts: its rate, or less once what is left
        /// in reach (<paramref name="remainingTonnes"/>) would not last
        /// <see cref="DeclineYears"/> at it; nothing once below
        /// <see cref="WorkedOutPermille"/> of its rate.
        /// </summary>
        public static long Capacity(FacilityType type, double remainingTonnes)
        {
            if (type == null || type.Capacity <= 0 || !(remainingTonnes > 0)) return 0;
            double sustained = remainingTonnes * KwhPerTonne * 1000.0 / (DeclineYears * HoursPerYear);
            long cap = sustained >= type.Capacity ? type.Capacity : (long)Math.Floor(sustained);
            return cap * 1000 < type.Capacity * WorkedOutPermille ? 0 : cap;
        }

        /// <summary>The gas given at <paramref name="watts"/> for <paramref name="elapsedMs"/> of calendar time, tonnes.</summary>
        public static double TonnesFor(long watts, long elapsedMs) =>
            watts <= 0 || elapsedMs <= 0 ? 0 : watts * (double)elapsedMs / 3_600_000.0 / 1000.0 / KwhPerTonne;

        /// <summary>
        /// Takes <paramref name="tonnes"/> of gas out of the deposits within
        /// reach of a well, shared over the cells by what each holds; returns
        /// what was taken (less once the field is nearly empty).
        /// </summary>
        public static double Take(ResourceDeposits deposits, FacilityType type, MapPoint at, double tonnes)
        {
            if (deposits == null || !(tonnes > 0)) return 0;
            return new ExtractionSites(deposits).Extract(Resource, Good, at, FloorAreaM2(type), tonnes);
        }

        /// <summary>
        /// A well's step after a solve: what it gave (<paramref name="outputW"/>
        /// over <paramref name="elapsedMs"/>) joins <paramref name="pendingTonnes"/>;
        /// once that reaches <see cref="TakeTonnes"/> (or when
        /// <paramref name="measure"/> asks) it is taken out of the deposits and
        /// <paramref name="remainingTonnes"/> measured again. With no deposits
        /// (no map or geology), nothing is left. Returns whether it measured.
        /// </summary>
        public static bool Step(ResourceDeposits deposits, FacilityType type, MapPoint at, long outputW, long elapsedMs,
            ref double pendingTonnes, ref double remainingTonnes, bool measure)
        {
            pendingTonnes += TonnesFor(outputW, elapsedMs);
            if (!measure && pendingTonnes < TakeTonnes) return false;
            if (deposits == null)
            {
                pendingTonnes = 0;
                remainingTonnes = 0;
                return true;
            }

            if (pendingTonnes > 0) Take(deposits, type, at, pendingTonnes);
            pendingTonnes = 0;
            remainingTonnes = RemainingTonnes(deposits, type, at);
            return true;
        }
    }
}
