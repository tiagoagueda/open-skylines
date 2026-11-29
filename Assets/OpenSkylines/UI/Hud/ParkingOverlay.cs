using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Transport;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The parking map modes (issue #732; docs/design/TRAFFIC.md "Parking
    /// map modes"): how full the public parking is round each street, and how
    /// far a driver arriving at each building would walk from the car to the
    /// door (<see cref="ParkingLens"/>). They only read the parking supply.
    /// </summary>
    public static class ParkingOverlay
    {
        /// <summary>The legend's note and its totals for one built view.</summary>
        static ParkingLens s_TotalsOf;
        static ParkingTotals s_Totals;

        static LayerLens<ParkingLens> s_Occupancy, s_Walk;

        public static void Register()
        {
            s_Occupancy ??= new LayerLens<ParkingLens>
            {
                Id = "parking", Icon = IconKind.SurfaceParking, LayerName = ParkingLens.OccupancyLayerName, CellMetres = ParkingLens.CellMetres,
                Data = ParkingLensSession.Current,
                Paint = (lens, layer) => lens.PaintOccupancy(layer),
                Ramp = _ => ParkingLens.OccupancyRamp(),
                Entries = (_, ramp) => NumberLegend.Entries(ramp, v => Translations.T("{0} % taken", Mathf.RoundToInt(v)), rows: 5,
                    hiddenName: Translations.T("No public parking near")),
                Note = OccupancyNote,
            };
            s_Occupancy.ListAs("Parking");

            s_Walk ??= new LayerLens<ParkingLens>
            {
                Id = "parking-walk", Icon = IconKind.Person, LayerName = ParkingLens.WalkLayerName, CellMetres = ParkingLens.CellMetres,
                Data = ParkingLensSession.Current,
                Paint = (lens, layer) => lens.PaintWalk(layer),
                Ramp = lens => lens.WalkRamp(),
                Entries = WalkEntries,
                Note = WalkNote,
            };
            s_Walk.ListAs("Walk from car to door");
        }

        static System.Collections.Generic.IEnumerable<MapLegend.Entry> WalkEntries(ParkingLens lens, Core.Terrain.Layers.NumberRamp ramp)
        {
            yield return new MapLegend.Entry
            {
                Colour = NumberLegend.ColourOf(ramp.Rgb(lens.NoSpaceValue)),
                Name = Translations.T("No free space within {0}", DisplayUnits.Length(lens.MaxWalkMetres)),
            };
            for (int quarter = 4; quarter >= 0; quarter--)
            {
                float metres = lens.MaxWalkMetres * quarter / 4f;
                yield return new MapLegend.Entry
                {
                    Colour = NumberLegend.ColourOf(ramp.Rgb(metres)),
                    Name = quarter == 0 ? Translations.T("At the door") : DisplayUnits.Length(metres),
                };
            }
        }

        static ParkingTotals Totals(ParkingLens lens)
        {
            if (s_TotalsOf != lens)
            {
                s_TotalsOf = lens;
                s_Totals = lens.Totals();
            }

            return s_Totals;
        }

        static string OccupancyNote(ParkingLens lens, float2 at)
        {
            ParkingTotals totals = Totals(lens);
            string city = Translations.T("City: {0} of {1} public spaces taken or promised; in buildings' own yards and basements, {2} of {3}.",
                DisplayUnits.Count(totals.Public.Taken), DisplayUnits.Count(totals.Public.Spaces),
                DisplayUnits.Count(totals.Private.Taken), DisplayUnits.Count(totals.Private.Spaces));
            ParkingArea here = lens.AreaAt(at.x, at.y);
            string place = here.Spaces == 0
                ? Translations.T("Where the camera looks: no public parking within {0}.", DisplayUnits.Length(ParkingLens.AreaRadius))
                : Translations.T("Where the camera looks: {0} % of {1} public spaces taken within {2}.",
                    here.SharePercent, DisplayUnits.Count(here.Spaces), DisplayUnits.Length(ParkingLens.AreaRadius));
            return place + "\n" + city;
        }

        static string WalkNote(ParkingLens lens, float2 at)
        {
            ParkingTotals totals = Totals(lens);
            if (totals.Doors == 0) return Translations.T("No building to walk to yet.");
            string city = totals.DoorsServed == 0
                ? Translations.T("City: no building has a free space within reach.")
                : Translations.T("City: {0} on average from the car to the door; buildings with no free space within reach: {1} %.",
                    DisplayUnits.Length(totals.MeanWalkMetres), totals.UnservedPercent);
            ParkingDoor? door = lens.DoorNear(at.x, at.y, ParkingLens.AreaRadius);
            string place = string.Empty;
            if (door != null)
            {
                float? walk = lens.WalkFrom(door.Value);
                place = (walk == null
                    ? Translations.T("Where the camera looks: a driver arriving now finds no space; cars cruise for one.")
                    : Translations.T("Where the camera looks: a driver arriving now walks {0} to the door.", DisplayUnits.Length(walk.Value))) + "\n";
            }

            return place + city;
        }

        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Occupancy = null;
            s_Walk = null;
            s_TotalsOf = null;
        }
    }
}
