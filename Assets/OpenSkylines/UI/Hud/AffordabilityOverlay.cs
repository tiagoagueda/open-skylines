using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Simulation.People;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The rent and displacement map modes (issue #754; docs/design/LAND.md
    /// "Rent and affordability"): the share of income homes take round each
    /// place, and where households were pushed out of their homes in the past
    /// year (<see cref="Affordability"/>). They only read the city.
    /// </summary>
    public static class AffordabilityOverlay
    {
        static LayerLens<Affordability> s_Rent, s_Displacement;

        public static void Register()
        {
            s_Rent ??= new LayerLens<Affordability>
            {
                Id = "rent", Icon = IconKind.Home, LayerName = Affordability.RentLayerName, CellMetres = Affordability.CellMetres,
                Data = AffordabilitySession.Current,
                Paint = (map, layer) => map.PaintRent(layer),
                Ramp = _ => Affordability.RentRamp(),
                Entries = RentEntries,
                Note = RentNote,
            };
            s_Rent.ListAs("Rent and affordability");

            s_Displacement ??= new LayerLens<Affordability>
            {
                Id = "displacement", Icon = IconKind.Warning, LayerName = Affordability.DisplacementLayerName, CellMetres = Affordability.CellMetres,
                Data = AffordabilitySession.Current,
                Paint = (map, layer) => map.PaintDisplacement(layer),
                Ramp = _ => Affordability.DisplacementRamp(),
                Entries = (_, ramp) => NumberLegend.Entries(ramp, v => Translations.T("Households displaced: {0}", Mathf.RoundToInt(v)), rows: 5,
                    hiddenName: Translations.T("Nobody displaced")),
                Note = DisplacementNote,
            };
            s_Displacement.ListAs("Displacement");
        }

        static IEnumerable<MapLegend.Entry> RentEntries(Affordability map, NumberRamp ramp)
        {
            foreach (int share in new[] { 60, HomeMoving.RentSharePercent, 30, 20 })
            {
                yield return new MapLegend.Entry
                {
                    Colour = NumberLegend.ColourOf(ramp.Rgb(share)),
                    Name = Translations.T("{0} % of income", share),
                };
            }

            yield return new MapLegend.Entry { Colour = new Color(0, 0, 0, 0), Name = Translations.T("Nobody lives here") };
        }

        static string Money(long cents) => DisplayUnits.Money(cents / 100.0);

        static string RentNote(Affordability map, float2 at)
        {
            AffordabilityArea city = map.City;
            if (city.Households == 0) return Translations.T("No household has paid for a home yet.");
            AffordabilityArea here = map.At(at.x, at.y);
            string place = here.Households == 0
                ? Translations.T("Where the camera looks: nobody lives within {0}.", DisplayUnits.Length(Affordability.Radius))
                : Translations.T("Where the camera looks: homes take {0} % of income ({1} of {2} a month on average); households paying more than they can afford: {3} of {4}.",
                    here.SharePercent, Money(here.MeanCostCents), Money(here.MeanIncomeCents), DisplayUnits.Count(here.OverBudget), DisplayUnits.Count(here.Households));
            return place + "\n" + Translations.T("City: {0} % of income; households paying more than they can afford: {1} of {2}. A home's cost is the rent, or an owner's upkeep and mortgage.",
                city.SharePercent, DisplayUnits.Count(city.OverBudget), DisplayUnits.Count(city.Households));
        }

        static string DisplacementNote(Affordability map, float2 at)
        {
            AffordabilityArea city = map.City;
            if (city.Displaced == 0) return Translations.T("No household was displaced in the past year.");
            AffordabilityArea here = map.At(at.x, at.y);
            return Translations.T("Where the camera looks, past year: {0} moved for a cheaper home, {1} left the city unable to pay, {2} lost their home.",
                    DisplayUnits.Count(here.MovedForCost), DisplayUnits.Count(here.LeftForCost), DisplayUnits.Count(here.LostHome))
                + "\n" + Translations.T("City, past year: {0} moved for a cheaper home, {1} left the city unable to pay, {2} lost their home.",
                    DisplayUnits.Count(city.MovedForCost), DisplayUnits.Count(city.LeftForCost), DisplayUnits.Count(city.LostHome));
        }

        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Rent = null;
            s_Displacement = null;
        }
    }
}
