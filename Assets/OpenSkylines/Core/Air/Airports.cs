using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Air
{
    /// <summary>The kinds of airliner the airports plan for, smallest first. Part of the save format (by value).</summary>
    public enum AircraftClass : byte
    {
        /// <summary>A twin turboprop of about 70 seats (core.europe-vehicles regional-turboprop).</summary>
        Turboprop = 0,

        /// <summary>A single-aisle twin-jet of about 180 seats (core.europe-vehicles narrow-body-airliner).</summary>
        NarrowBody = 1,
    }

    /// <summary>
    /// What an airport needs to know of a kind of airliner: its seats, how
    /// long a runway it needs to take off fully loaded, how long it stands
    /// at its stand between flights, and its size on the ground. Sized to
    /// the models of core.europe-vehicles.
    /// </summary>
    public sealed class AircraftCategory
    {
        public AircraftClass Class;

        /// <summary>English, translated when shown.</summary>
        public string Name;

        /// <summary>The model, as &lt;package id&gt;/&lt;asset id&gt;.</summary>
        public string AssetId;

        public int Seats;

        /// <summary>Take-off field length at its maximum weight, at sea level on a standard day, metres.</summary>
        public int TakeOffRunM;

        /// <summary>Minutes a turnaround keeps a stand: in, unload, clean, refuel, board, out.</summary>
        public int TurnaroundMinutes;

        /// <summary>Wingspan and length, metres.</summary>
        public float SpanM;
        public float LengthM;

        /// <summary>Speed over the threshold on the approach, km/h.</summary>
        public int ApproachKmh;
    }

    /// <summary>A kind of airport the player builds (<see cref="Airports.Types"/>).</summary>
    public sealed class AirportType
    {
        public string Id;

        /// <summary>English, translated when shown.</summary>
        public string Name;

        /// <summary>The group its tool is listed in (issue #610); left out, its kind's.</summary>
        public Transport.TransportGroup Group;

        /// <summary>The terminal's model, as &lt;package id&gt;/&lt;asset id&gt;: its airside faces +Z (the runway).</summary>
        public string TerminalAsset;

        /// <summary>The terminal's size across (along the runway) and deep (towards it), metres, from its model.</summary>
        public float TerminalWidthM;
        public float TerminalDepthM;

        /// <summary>From the stand row's middle to the terminal's model origin, metres (the jet bridges or the walk out between).</summary>
        public float TerminalSetbackM;

        /// <summary>Runway length the player may choose, metres (whole <see cref="Airports.RunwayStepM"/>), and the one offered first.</summary>
        public int MinRunwayM;
        public int MaxRunwayM;
        public int DefaultRunwayM;

        /// <summary>The runway's width, metres (the models: 45 m with 7.5 m shoulders).</summary>
        public float RunwayWidthM = 45f;

        /// <summary>From the runway's centre line to the parallel taxiway's, metres (ICAO Annex 14, Table 3-1, rounded so the link taxiways fit whole pieces).</summary>
        public float TaxiwaySeparationM;

        /// <summary>
        /// Half the runway strip's width, metres: the graded, obstacle-free
        /// ground either side of the runway (ICAO Annex 14 §3.4: 75 m for a
        /// code 3 non-precision runway, 140 m for a precision approach one).
        /// </summary>
        public float StripHalfWidthM;

        /// <summary>
        /// ICAO aerodrome reference code number (3: runway 1 200 to 1 800 m;
        /// 4: 1 800 m or more) and whether the runway has a precision
        /// (instrument landing system) approach. The obstacle limitation
        /// surfaces (issue #119) follow from these.
        /// </summary>
        public int CodeNumber;
        public bool PrecisionApproach;

        /// <summary>Stands with a jet bridge at the terminal, and remote stands beyond it (walk or bus out).</summary>
        public int ContactStands;
        public int RemoteStands;

        /// <summary>From one contact stand to the next, metres (the terminal's gates); remote stands are a stand's width apart.</summary>
        public float ContactSpacingM;

        /// <summary>Whether the contact stands have jet bridges (the large terminal's bridgeheads); otherwise passengers walk out.</summary>
        public bool JetBridges;

        /// <summary>Whether it has a maintenance hangar.</summary>
        public bool Hangar;

        /// <summary>The largest airliner it is built for; a long enough runway still decides (<see cref="Airports.LargestAircraft"/>).</summary>
        public AircraftClass MaxAircraft;

        /// <summary>
        /// Take-offs and landings its single runway handles in an hour, mixed
        /// mode: fewer without an instrument landing system and rapid exit
        /// taxiways, about 40 at a busy European single-runway airport.
        /// </summary>
        public int RunwayMovementsPerHour;

        /// <summary>Passengers through the terminal in its busy hour, both ways together.</summary>
        public int TerminalPassengersPerHour;

        /// <summary>People working there: terminal, handling, tower, fire service.</summary>
        public int Jobs;

        /// <summary>Building: everything but the runway (terminal, stands, tower, fire station, hangar), cents; runway and parallel taxiway together, cents a metre.</summary>
        public long BuildingsCents;
        public long RunwayCentsPerMetre;

        /// <summary>Yearly upkeep, basis points of what it cost to build (the staff's wages come on top, issue #570).</summary>
        public int UpkeepBpPerYear = 250;

        /// <summary>Days from the order to opening (issue #570): no flights, no staff, no upkeep before. The scenario editor's open at once.</summary>
        public int ConstructionDays = 540;

        /// <summary>What an airliner pays to land, cents per seat (European airports charge by weight; per seat is the same in proportion).</summary>
        public long LandingFeeCentsPerSeat = 2_50;

        /// <summary>What the airport charges each departing passenger, cents.</summary>
        public long PassengerChargeCents = 12_00;

        /// <summary>The calendar year it can be built from.</summary>
        public int AvailableYear;

        /// <summary>Stands in all.</summary>
        public int Stands => ContactStands + RemoteStands;
    }

    /// <summary>What an airport can handle (<see cref="Airports.Capacity"/>).</summary>
    public struct AirportCapacity
    {
        /// <summary>The largest airliner its runway takes, and its passengers on a flight (seats at <see cref="Airports.LoadFactorPct"/>).</summary>
        public AircraftClass Aircraft;
        public int PassengersPerMovement;

        /// <summary>Take-offs and landings an hour the runway, and the stands, allow.</summary>
        public int RunwayMovementsPerHour;
        public int StandMovementsPerHour;

        /// <summary>Passengers an hour each part allows, both ways together.</summary>
        public int RunwayPassengersPerHour;
        public int StandPassengersPerHour;
        public int TerminalPassengersPerHour;

        /// <summary>Passengers an hour, the least of the three, and what limits it.</summary>
        public int PassengersPerHour;
        public AirportLimit Limit;

        /// <summary>Movements an hour at that (the passengers over the flights' loads, at most the runway's and the stands').</summary>
        public int MovementsPerHour;

        /// <summary>Passengers a day and a year, both ways (<see cref="Airports.BusyHoursPerDay"/>, <see cref="Airports.BusyHoursPerYear"/>).</summary>
        public int PassengersPerDay;
        public long PassengersPerYear;
    }

    /// <summary>What limits an airport's passengers (<see cref="AirportCapacity.Limit"/>).</summary>
    public enum AirportLimit : byte
    {
        Runway,
        Stands,
        Terminal,
    }

    /// <summary>
    /// Airports (issue #219; docs/AVIATION.md): the kinds the player builds,
    /// the airliners they plan for, what they handle and cost. An airport is
    /// one runway of the length and heading the player chooses
    /// (<see cref="AirportRunway"/>), with a parallel taxiway, the stands, the
    /// terminal, the tower and the fire station on one side of it
    /// (<see cref="AirportLayout"/>). Pure arithmetic in whole numbers where it
    /// decides anything; the simulation places them
    /// (Simulation/Transport/AirportSystem.cs) and keeps them in an
    /// <see cref="AirportBook"/>.
    /// </summary>
    public static class Airports
    {
        public const string AirportsPack = "core.europe-airports";
        public const string VehiclesPack = "core.europe-vehicles";

        /// <summary>Runways come in whole pieces of this length, metres (the runway models).</summary>
        public const int RunwayStepM = 60;

        /// <summary>A take-off needs this much more runway per 300 m of elevation (thinner air), percent.</summary>
        public const int ElevationPctPer300M = 7;

        /// <summary>Seats filled on a flight, percent (European airlines fly about 80 % full).</summary>
        public const int LoadFactorPct = 80;

        /// <summary>
        /// A day's passengers over the busy hour's: European airports of one
        /// to ten million passengers carry about a twelfth of the day's in
        /// the busiest hour.
        /// </summary>
        public const int BusyHoursPerDay = 12;

        /// <summary>A year's passengers over the busy hour's (the planners' peak-hour factor: about 1/3 300 at airports of that size).</summary>
        public const int BusyHoursPerYear = 3_300;

        /// <summary>Steepest the runway may climb from end to end, percent (ICAO: 1 % for code 3 and 4).</summary>
        public const float MaxGradientPct = 1f;

        /// <summary>How far the ground along the runway may stand off the straight grade between its ends, metres (graded when it is built).</summary>
        public const float MaxGradingM = 4f;

        /// <summary>Survey step along the runway, metres.</summary>
        public const float SurveyStepM = 30f;

        static IReadOnlyList<AircraftCategory> s_Aircraft => OpenSkylines.Core.Transport.TransportContent.Current.Aircraft.All;

        static IReadOnlyList<AirportType> s_Types => OpenSkylines.Core.Transport.TransportContent.Current.Airports.All;

        /// <summary>The airliners, smallest first: package data (issue #79, <see cref="OpenSkylines.Core.Transport.TransportContent"/>), the base game's in <c>core.transport/transport/aircraft.toml</c>.</summary>
        public static IReadOnlyList<AircraftCategory> Aircraft => s_Aircraft;

        /// <summary>The kinds of airport, smallest first: package data (issue #79), the base game's in <c>core.transport/transport/airports.toml</c>.</summary>
        public static IReadOnlyList<AirportType> Types => s_Types;

        public static AirportType Type(string id)
        {
            foreach (AirportType t in s_Types)
            {
                if (t.Id == id) return t;
            }

            return null;
        }

        public static AircraftCategory AircraftOf(AircraftClass c)
        {
            foreach (AircraftCategory a in s_Aircraft)
            {
                if (a.Class == c) return a;
            }

            return null;
        }

        // ---------------------------------------------------------------- the runway

        /// <summary>A runway length rounded to whole pieces (<see cref="RunwayStepM"/>) and kept within the type's range; 0 or less gives the default.</summary>
        public static int ClampRunway(AirportType type, float lengthM)
        {
            if (type == null) return 0;
            if (!(lengthM > 0f)) return type.DefaultRunwayM;
            int whole = (int)Math.Round(lengthM / RunwayStepM, MidpointRounding.AwayFromZero) * RunwayStepM;
            return Math.Max(type.MinRunwayM, Math.Min(type.MaxRunwayM, whole));
        }

        /// <summary>Runway a kind of airliner needs to take off fully loaded at this elevation (metres above sea level), metres.</summary>
        public static int RequiredRunM(AircraftCategory aircraft, float elevationM)
        {
            if (aircraft == null) return int.MaxValue;
            long extra = elevationM > 0f ? (long)Math.Round(aircraft.TakeOffRunM * (double)ElevationPctPer300M * elevationM / (300.0 * 100.0)) : 0;
            return (int)(aircraft.TakeOffRunM + extra);
        }

        /// <summary>
        /// The largest airliner that can use the runway (null when none can):
        /// one whose take-off run fits and that the airport is built for.
        /// </summary>
        public static AircraftCategory LargestAircraft(AirportType type, int runwayM, float elevationM)
        {
            AircraftCategory best = null;
            if (type == null) return null;
            foreach (AircraftCategory a in s_Aircraft)
            {
                if (a.Class <= type.MaxAircraft && RequiredRunM(a, elevationM) <= runwayM) best = a;
            }

            return best;
        }

        /// <summary>
        /// Why a runway with this survey cannot be built (untranslated), or
        /// null: its length within the type's range, no steeper than
        /// <see cref="MaxGradientPct"/> from end to end, and the ground along
        /// it within <see cref="MaxGradingM"/> of the straight grade.
        /// <paramref name="ground"/>: heights along the centre line from end A
        /// to end B, evenly spaced (at least two).
        /// </summary>
        public static string CheckProfile(AirportType type, int runwayM, IReadOnlyList<float> ground)
        {
            if (type == null) return Translations.Mark("Unknown airport type.");
            if (runwayM < type.MinRunwayM || runwayM > type.MaxRunwayM) return Translations.Mark("The runway is too short or too long for this airport.");
            if (ground == null || ground.Count < 2) return null;
            float a = ground[0], b = ground[ground.Count - 1];
            if (Math.Abs(b - a) * 100f > MaxGradientPct * runwayM) return Translations.Mark("The ground slopes too much along the runway.");
            for (int i = 1; i < ground.Count - 1; i++)
            {
                float grade = a + (b - a) * i / (ground.Count - 1);
                if (Math.Abs(ground[i] - grade) > MaxGradingM) return Translations.Mark("The ground is too uneven for a runway here: level it first.");
            }

            return null;
        }

        /// <summary>The straight grade the runway is built on: the ground at its two ends.</summary>
        public static (float a, float b) Grade(IReadOnlyList<float> ground) =>
            ground == null || ground.Count == 0 ? (0f, 0f) : (ground[0], ground[ground.Count - 1]);

        // ---------------------------------------------------------------- what it handles

        /// <summary>
        /// What an airport with this runway handles. Each part gives
        /// passengers an hour: the runway its movements, the stands theirs
        /// (each turnaround is an arrival and a departure), times a flight's
        /// passengers (the largest airliner the runway takes, seats at
        /// <see cref="LoadFactorPct"/>); the terminal its busy-hour figure.
        /// The least of the three is the airport's; a day is
        /// <see cref="BusyHoursPerDay"/> of it, a year <see cref="BusyHoursPerYear"/>.
        /// Nothing at all when no airliner can use the runway.
        /// </summary>
        public static AirportCapacity Capacity(AirportType type, int runwayM, float elevationM)
        {
            var c = new AirportCapacity();
            AircraftCategory aircraft = LargestAircraft(type, runwayM, elevationM);
            if (aircraft == null) return c;
            c.Aircraft = aircraft.Class;
            c.PassengersPerMovement = aircraft.Seats * LoadFactorPct / 100;
            c.RunwayMovementsPerHour = type.RunwayMovementsPerHour;
            c.StandMovementsPerHour = type.Stands * 2 * 60 / Math.Max(1, aircraft.TurnaroundMinutes);
            c.RunwayPassengersPerHour = c.RunwayMovementsPerHour * c.PassengersPerMovement;
            c.StandPassengersPerHour = c.StandMovementsPerHour * c.PassengersPerMovement;
            c.TerminalPassengersPerHour = type.TerminalPassengersPerHour;
            c.PassengersPerHour = c.RunwayPassengersPerHour;
            c.Limit = AirportLimit.Runway;
            if (c.StandPassengersPerHour < c.PassengersPerHour)
            {
                c.PassengersPerHour = c.StandPassengersPerHour;
                c.Limit = AirportLimit.Stands;
            }

            if (c.TerminalPassengersPerHour < c.PassengersPerHour)
            {
                c.PassengersPerHour = c.TerminalPassengersPerHour;
                c.Limit = AirportLimit.Terminal;
            }

            c.MovementsPerHour = c.PassengersPerMovement > 0 ? (c.PassengersPerHour + c.PassengersPerMovement - 1) / c.PassengersPerMovement : 0;
            c.MovementsPerHour = Math.Min(c.MovementsPerHour, Math.Min(c.RunwayMovementsPerHour, c.StandMovementsPerHour));
            c.PassengersPerDay = c.PassengersPerHour * BusyHoursPerDay;
            c.PassengersPerYear = (long)c.PassengersPerHour * BusyHoursPerYear;
            return c;
        }

        // ---------------------------------------------------------------- money

        /// <summary>What building an airport with this runway costs, cents.</summary>
        public static long BuildCostCents(AirportType type, int runwayM) =>
            type == null ? 0 : type.BuildingsCents + type.RunwayCentsPerMetre * Math.Max(0, runwayM);

        /// <summary>Its yearly upkeep, cents (<see cref="AirportType.UpkeepBpPerYear"/> of what it cost).</summary>
        public static long UpkeepCentsPerYear(AirportType type, long builtCents) =>
            type == null ? 0 : builtCents * type.UpkeepBpPerYear / 10_000;

        /// <summary>
        /// An airport's staff by skill, milli (issue #570): handling and
        /// cleaning, the trades and controllers, the engineers, the managers.
        /// Its <see cref="AirportType.Jobs"/> are split this way into posts.
        /// </summary>
        public static readonly int[] StaffSkillsMilli = { 300, 450, 200, 50 };

        /// <summary>
        /// The airliner nearest in length to a flying plane of <paramref name="lengthM"/>
        /// metres (its seats are what it carries), the smallest on a tie; null without any.
        /// </summary>
        public static AircraftCategory AircraftOfLength(double lengthM)
        {
            AircraftCategory best = null;
            foreach (AircraftCategory a in s_Aircraft)
            {
                if (best == null || Math.Abs(a.LengthM - lengthM) < Math.Abs(best.LengthM - lengthM)) best = a;
            }

            return best;
        }

        /// <summary>
        /// What one landing at an airport of <paramref name="type"/> brings in,
        /// cents (issue #570): the landing fee for its seats, and the passenger
        /// charge for those who leave on it after its turnaround (seats at
        /// <see cref="LoadFactorPct"/>). Booked when it lands.
        /// </summary>
        public static (long landing, long passengers) LandingCharges(AirportType type, int seats)
        {
            if (type == null || seats <= 0) return (0, 0);
            long departing = (long)seats * LoadFactorPct / 100;
            return (seats * Math.Max(0, type.LandingFeeCentsPerSeat), departing * Math.Max(0, type.PassengerChargeCents));
        }

        /// <summary>The runway's name, both ends: "09/27" for one running from 087° to 267°.</summary>
        public static string RunwayName(float headingDeg) => AirportRunway.Designator(headingDeg) + "/" + AirportRunway.Designator(headingDeg + 180f);
    }
}
