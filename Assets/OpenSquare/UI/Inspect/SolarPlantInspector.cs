using OpenSquare.Commands;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Utilities;
using OpenSquare.Simulation.Utilities;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// Inspects a drawn solar power plant (issue #42): a click anywhere on
    /// its site shows its panels, their peak, what it gives now and what it
    /// could give in this sun and cloud, how the panels are laid out, what it
    /// cost and its upkeep, and a button to pull it down.
    /// </summary>
    public sealed class SolarPlantInspector : IInspector
    {
        public static readonly SolarPlantInspector Instance = new SolarPlantInspector();

        public bool TryPick(EntityManager em, Ray ray, float groundDistance, out InspectTarget target, out float distance)
        {
            target = default;
            distance = float.MaxValue;
            if (float.IsInfinity(groundDistance) || groundDistance <= 0f)
            {
                return false;
            }

            Vector3 ground = ray.GetPoint(groundDistance);
            Entity plant = SolarPlants.FindAt(em, new Unity.Mathematics.float2(ground.x, ground.z));
            if (plant == Entity.Null)
            {
                return false;
            }

            target = new InspectTarget(plant);
            distance = groundDistance;
            return true;
        }

        public bool Exists(EntityManager em, in InspectTarget target) =>
            em.Exists(target.Entity) && em.HasComponent<SolarSite>(target.Entity) && em.HasComponent<UtilityFacility>(target.Entity);

        public void Fill(EntityManager em, in InspectTarget target, InspectView view)
        {
            SolarSite site = em.GetComponentData<SolarSite>(target.Entity);
            UtilityFacility facility = em.GetComponentData<UtilityFacility>(target.Entity);
            SolarPlants.Outline(em, target.Entity, out double[] xs, out double[] zs);
            view.Title(IconKind.Sun, Translations.T("Solar power plant"),
                Translations.T("{0} panels on {1}", DisplayUnits.Count(site.Panels), DisplayUnits.Area(SolarFarm.Area(xs, zs))));

            UtilityStatus.Facilities.TryGetValue(target.Entity, out FacilityStatus status);
            view.Row(IconKind.Sun, Translations.T("Peak output: {0}", Megawatts(site.PeakWatts)),
                Translations.T("The panels' rated output, in sunlight of 1000 W/m²."));
            view.Row(IconKind.PowerLine, Translations.T("Now: {0}, of {1} in this sun and cloud", Megawatts(status.Output), Megawatts(status.Available)),
                Translations.T("The power solver takes what the grid needs, up to what the sun gives the panels now."));
            if (status.Available <= 0)
            {
                view.Row(IconKind.Cloud, Translations.T("No sun on the panels now."));
            }
            else if (status.Output <= 0)
            {
                view.Row(IconKind.Warning, Translations.T("It gives nothing to the grid: join its transformer to a 15 kV line."), null, FactTone.Warning);
            }

            view.Row(IconKind.Ruler, Translations.T("Panels tilted {0}°, facing {1}, rows {2} apart", DisplayUnits.Number(site.TiltDegrees, "0"),
                site.AzimuthDegrees > 90f && site.AzimuthDegrees < 270f ? Translations.T("south") : Translations.T("north"), DisplayUnits.Length(site.PitchMetres)),
                Translations.T("Facing the equator, tilted for the latitude, with the rows far enough apart not to shade each other at noon in midwinter."));

            long upkeepCents = Difficulty.Upkeep(site.BuiltCents * UtilityCosts.UpkeepBp(SolarPlants.Type) / 10_000);
            view.Row(IconKind.Money, Translations.T("Built for {0}; upkeep {1} a year", DisplayUnits.Money(site.BuiltCents / 100.0), DisplayUnits.Money(upkeepCents / 100.0)));
            view.Note(Translations.T("Draw its site again with the solar plant tool, starting inside it, to lay the panels out again."));
            if (SolarPlants.Type is FacilityType type) NeedsChecklist.Facility(em, target.Entity, facility, type, view);   // issue #609

            Unity.Mathematics.float3 at = facility.Position;
            WindFarmInspector.PullDownRow(em, at, view);
        }

        static string Megawatts(long watts) => DisplayUnits.Number(watts / 1_000_000.0, "0.0") + " MW";
    }
}
