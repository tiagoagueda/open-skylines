using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Services;
using OpenSkylines.Scripting;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The service types of core.europe-services name the pack's models (the
    /// Lua service loader is Unity-only, so this is apart from
    /// <see cref="EuropeServicesPackTests"/>, which plain .NET runs too).
    /// </summary>
    public class EuropeServicesContentTests
    {
        [Test]
        public void DeathcareAndCivilProtectionTypesHaveTheirModels()
        {
            using ModPackage package = ModPackage.Open(EuropeServicesPackTests.PackageFolder());
            var errors = new List<string>();
            ServiceRegistry r = ServiceContent.LoadRegistry(new[] { package }, SimClock.Create(42, GameCalendar.DefaultStartMs), errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            Dictionary<string, AssetDefinition> a = EuropeServicesPackTests.Assets();
            foreach ((string type, string asset) in new[]
                     {
                         ("deathcare.crematorium", "crematorium"),
                         ("civil_protection.shelter", "emergency-shelter"),
                         ("civil_protection.siren", "warning-siren"),
                         ("civil_protection.river_gauge", "river-gauge"),
                         ("civil_protection.fire_watch", "fire-watch-camera"),
                         ("civil_protection.seismic", "seismic-station"),
                         ("civil_protection.tide_gauge", "tide-gauge"),
                         ("civil_protection.weather_radar", "weather-radar"),
                         ("civil_protection.centre", "civil-protection-centre"),
                     })
            {
                Assert.That(r.ForAsset($"{EuropeServicesPackTests.Services}/{asset}")?.Id, Is.EqualTo(type), asset);
                Assert.That(a[asset].Jobs, Is.EqualTo(r.Find(type).Staff), $"{asset}: jobs match the type's staff");
            }
        }
    }
}
