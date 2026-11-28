using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The base packs' availability dates (Tools/assets/asset_dates.py): every
    /// building and vehicle has one, and a new game on the default start date
    /// still grows every zone, fills every place in a row (in each zone of
    /// attached buildings, see <see cref="BasePackRowTests"/>), and can buy a
    /// vehicle in every role on either traffic side, so the calendar gate
    /// (<see cref="AssetAvailability"/>) leaves a sensible set.
    /// </summary>
    public class BasePackDatesTests
    {
        internal static string PackagesFolder()
        {
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string d = Path.GetFullPath(start); d != null; d = Path.GetDirectoryName(d))
                {
                    string candidate = Path.Combine(d, "Assets", "StreamingAssets", "Packages");
                    if (Directory.Exists(Path.Combine(candidate, "core.europe-starter")))
                    {
                        return candidate;
                    }
                }
            }

            Assert.Fail("Assets/StreamingAssets/Packages not found");
            return null;
        }

        static List<AssetDefinition> BaseAssets()
        {
            var all = new List<AssetDefinition>();
            foreach (string folder in Directory.GetDirectories(PackagesFolder(), "core.europe-*").OrderBy(f => f, System.StringComparer.Ordinal))
            {
                if (!Directory.Exists(Path.Combine(folder, "assets"))) continue;
                using ModPackage package = ModPackage.Open(folder);
                var errors = new List<string>();
                all.AddRange(AssetDefinition.ReadAll(package, errors));
                Assert.That(errors, Is.Empty, string.Join("\n", errors));
            }

            Assert.That(all.Count, Is.GreaterThan(300), "the base packs");
            return all;
        }

        internal static readonly CalendarDate Start = GameCalendar.ToDate(GameCalendar.DefaultStartMs);

        static bool Growable(AssetDefinition a) => a.Zones.Count > 0 &&
            (a.Type == BuildingType.Residential || a.Type == BuildingType.Commercial || a.Type == BuildingType.Office ||
             a.Type == BuildingType.Industrial || a.Type == BuildingType.Agricultural);

        [Test]
        public void EveryBuildingAndVehicleHasADate()
        {
            var missing = BaseAssets().Where(a => a.Type != BuildingType.Prop && !a.Available.HasValue).Select(a => a.Id).ToList();
            Assert.That(missing, Is.Empty, "no available date: " + string.Join(", ", missing));
        }

        [Test]
        public void DatesAreInOrderAndNothingIsStillToComeAtTheDefaultStart()
        {
            foreach (AssetDefinition a in BaseAssets())
            {
                if (a.Available.HasValue && a.Discontinued.HasValue)
                {
                    Assert.That(AssetDate.CompareShared(a.Available.Value, a.Discontinued.Value), Is.LessThan(0), a.Id);
                }

                if (a.Available.HasValue)
                {
                    Assert.That(a.Available.Value.Year, Is.LessThanOrEqualTo(Start.Year), a.Id + " is not out yet on the default start date");
                }
            }
        }

        [Test]
        public void EveryZoneStillGrowsOnTheDefaultStartDate()
        {
            List<AssetDefinition> offered = BaseAssets().Where(a => Growable(a) && AssetAvailability.ByDates(a, Start)).ToList();
            foreach (string zone in new[] { "residential", "mixed", "commercial", "industrial", "agricultural" })
            {
                int count = offered.Count(a => a.Zones.Contains(zone));
                Assert.That(count, Is.GreaterThanOrEqualTo(4), $"{zone}: only {count} growables offered on the default start date");
            }

            Assert.That(offered.Count(a => a.Type == BuildingType.Office), Is.GreaterThanOrEqualTo(3), "offices");
        }

        [Test]
        public void EveryPlaceInARowIsStillFilledOnTheDefaultStartDate()
        {
            List<AssetDefinition> offered = BaseAssets().Where(a => Growable(a) && AssetAvailability.ByDates(a, Start)).ToList();
            foreach (string placement in AssetDefinition.Placements)
            {
                Assert.That(offered.Any(a => a.Placement == placement), Is.True, $"nothing grows as {placement} on the default start date");
            }
        }

        [Test]
        public void EveryVehicleRoleCanStillBeBoughtOnTheDefaultStartDate()
        {
            List<AssetDefinition> vehicles = BaseAssets().Where(a => a.Type == BuildingType.Vehicle).ToList();
            foreach (string role in vehicles.Select(v => v.Role).Distinct())
            {
                foreach (string side in new[] { "right", "left" })
                {
                    bool any = vehicles.Any(v => v.Role == role && (v.TrafficSide.Length == 0 || v.TrafficSide == side) && AssetAvailability.ByDates(v, Start));
                    Assert.That(any, Is.True, $"no {role} for {side}-hand traffic on the default start date");
                }
            }
        }

        [Test]
        public void SomeHistoricStylesAndVehiclesAreDiscontinued()
        {
            Dictionary<string, AssetDefinition> a = BaseAssets().GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First());
            foreach (string id in new[] { "haussmann-block", "georgian-townhouse", "heritage-tram", "terrace-flemish-middle" })
            {
                Assert.That(a[id].Discontinued.HasValue, Is.True, id);
                Assert.That(AssetAvailability.ByDates(a[id], Start), Is.False, id + " is not built any more");
            }

            Assert.That(AssetAvailability.ByDates(a["haussmann-block"], new CalendarDate(1880, 6, 1)), Is.True, "a Haussmann block in 1880");
            Assert.That(AssetAvailability.ByDates(a["timber-apartments"], new CalendarDate(1990, 1, 1)), Is.False, "no CLT flats in 1990");
            Assert.That(AssetAvailability.ByDates(a["hill-tram"], Start), Is.True, "metre-gauge lines keep a tram");
        }
    }
}
