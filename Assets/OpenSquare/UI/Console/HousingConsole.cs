using System.Globalization;
using OpenSquare.Commands;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Localization;
using OpenSquare.Core.People;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Zoning;
using OpenSquare.Simulation.People;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSquare.UI
{
    /// <summary>The <c>housing</c> console command: the social housing stock (issue #267; see docs/COMMANDS.md).</summary>
    public static class HousingConsole
    {
        public static void Register() => ConsoleCommands.Register(new ConsoleCommand
        {
            Name = "housing",
            Usage = "[social [x z] | release [x z]]",
            Help = "Shows the social housing stock and its rules; social takes the residential building where the camera looks (or at x z) into it, release gives it back to the market.",
            Run = Run,
        });

        // After the console's own commands (SubsystemRegistration).
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        static void RegisterAtStart() => Register();

        static string Run(string[] args)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return Translations.T("No game is running.");
            }

            EntityManager em = world.EntityManager;
            string sub = args.Length > 0 ? args[0].ToLowerInvariant() : string.Empty;
            float2 at;
            if (args.Length >= 3)
            {
                if (!float.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                    || !float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
                {
                    return Translations.T("Use: housing, housing social [x z] or housing release [x z].");
                }

                at = new float2(x, z);
            }
            else
            {
                at = ViewCentre();
            }

            switch (sub)
            {
                case "":
                    return Summary(em);

                case "social":
                {
                    SocialHousingRules rules = SocialHousingRules.Current;
                    if (!rules.PlayerRuns)
                    {
                        return Translations.T("Social housing is not the municipality's to run under these rules.");
                    }

                    string check = SocialHousingOps.CheckBuilding(em, SocialHousingOps.BuildingAt(em, at), out int homeId, out Building b);
                    if (check != null)
                    {
                        return Translations.T(check);
                    }

                    if (SocialHousingOps.Contains(em, homeId))
                    {
                        return Translations.T("The building is already social housing.");
                    }

                    CommandQueue.Enqueue(new TakeIntoSocialHousingCommand(at));
                    return Translations.N(b.Homes, "Taking the building with {0} home into social housing, for {1}.",
                        "Taking the building with {0} homes into social housing, for {1}.",
                        MunicipalBudget.Money(rules.MunicipalShare(rules.PriceCents(b.HousingArea))));
                }

                case "release":
                    CommandQueue.Enqueue(new ReleaseSocialHousingCommand(at));
                    return Translations.T("Giving the building back to the housing market; its tenants stay.");

                default:
                    return Translations.T("Use: housing, housing social [x z] or housing release [x z].");
            }
        }

        static string Summary(EntityManager em)
        {
            SocialHousingRules rules = SocialHousingRules.Current;
            int homes = 0, vacant = 0;
            if (CityMarkets.Housing is ZonedHousingMarket market)
            {
                homes = market.SocialHomes;
                vacant = market.SocialVacant;
            }

            var buildings = new System.Collections.Generic.List<int>();
            SocialHousingOps.HomeNumbers(em, buildings);
            long wage = ZonedHousingMarket.MinimumWageCents();
            return Translations.T("Social housing buildings: {0}. Homes: {1}. Vacant: {2}.", DisplayUnits.Count(buildings.Count), DisplayUnits.Count(homes), DisplayUnits.Count(vacant))
                   + "\n" + Translations.T("Let to households earning up to {0} a month (one person), {1} more for each further member; rent {2} of income, at least {3}.",
                       MunicipalBudget.Money(rules.IncomeCeilingCents(1, wage)), MunicipalBudget.Money(wage * rules.ExtraMemberPermille / 1000),
                       DisplayUnits.Permille(rules.RentSharePercent * 10), MunicipalBudget.Money(rules.MinimumRentCents))
                   + "\n" + Translations.T("Upkeep a month: {0}. The municipality pays {1} of costs.", MunicipalBudget.Money(Difficulty.Upkeep(rules.MonthlyUpkeepCents(homes))),
                       DisplayUnits.Permille(rules.MunicipalCostShareBp / 10));
        }

        static float2 ViewCentre()
        {
            Camera camera = Camera.main;
            if (camera == null)
            {
                return float2.zero;
            }

            var ray = new Ray(camera.transform.position, camera.transform.forward);
            if (MapSession.HasMap && MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit))
            {
                return hit.xz;
            }

            var ground = new Plane(Vector3.up, Vector3.zero);
            return ground.Raycast(ray, out float distance) ? ((float3)ray.GetPoint(distance)).xz : new float2(camera.transform.position.x, camera.transform.position.z);
        }
    }
}
