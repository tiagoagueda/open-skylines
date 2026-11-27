using System;
using OpenSkylines.Core.Assets;

namespace OpenSkylines.Core.Services
{
    /// <summary>
    /// The vehicles a service type keeps at each of its buildings (issue #281):
    /// garbage trucks at a depot, patrol cars at a police station, engines at a
    /// fire station. Declared in a type's <c>vehicles</c> table
    /// (<see cref="ServiceContentReader"/>); null on <see cref="ServiceType.Vehicles"/>
    /// means the type has none. The dispatcher (<see cref="ServiceDispatcher"/>)
    /// sends them out to calls. See docs/design/SERVICES.md, "Service vehicles".
    /// </summary>
    public sealed class ServiceVehicles
    {
        /// <summary>Vehicles per building at full staff; fewer when it is short of staff (rounded up), none when closed.</summary>
        public int Count = 1;

        /// <summary>
        /// The vehicle role it is drawn as (one of <c>AssetDefinition.VehicleRoles</c>:
        /// "refuse", "police", "fire", "ambulance", "van"...).
        /// </summary>
        public string Kind = "van";

        /// <summary>The exact vehicle model (package id/asset id), or empty to pick one of <see cref="Kind"/>.</summary>
        public string Asset = string.Empty;

        /// <summary>Length on the road, metres: the lane space it takes. At least 7.5 m drives as a heavy vehicle.</summary>
        public float LengthMetres = 6f;

        /// <summary>Top speed, km/h (roads' limits still apply).</summary>
        public float SpeedKmh = 50f;

        /// <summary>Time on site for a call that names none, seconds of the movement clock.</summary>
        public int ServiceSeconds = 60;

        /// <summary>
        /// Rounds (issue #283): calls a vehicle may answer in one run before it
        /// goes home. 1 (the default): one call per run. More: when a call is done
        /// the vehicle goes on to the nearest waiting call of the same category and
        /// kind within <see cref="RoundMetres"/>, while it has <see cref="Capacity"/>
        /// left. Garbage trucks and post vans use them.
        /// </summary>
        public int Stops = 1;

        /// <summary>What a vehicle carries, in the calls' <see cref="ServiceCall.Amount"/> units (kilograms of waste, parcels); 0: no limit.</summary>
        public int Capacity;

        /// <summary>On a round, how far the next call may be from the one just done, metres (straight line).</summary>
        public float RoundMetres = 600f;

        /// <summary>Whether a vehicle may answer more than one call per run.</summary>
        public bool Rounds => Stops > 1;

        /// <summary>Metres per second.</summary>
        public float SpeedMetresPerSecond => SpeedKmh / 3.6f;

        /// <summary>Vehicles a building has now, from its staffing (0 to 10 000) and whether it is open.</summary>
        public int FleetAt(int staffingBp, bool open)
        {
            if (!open || staffingBp <= 0 || Count <= 0) return 0;
            long scaled = (long)Count * Math.Min(staffingBp, 10_000);
            return (int)((scaled + 9_999) / 10_000);
        }

        /// <summary>Null when sound, else why not (for content authors, not translated).</summary>
        public string Check(string serviceId)
        {
            if (Count < 0 || Count > 1000) return $"service '{serviceId}': vehicle count must be 0 to 1000";
            if (Array.IndexOf(AssetDefinition.VehicleRoles, Kind) < 0)
                return $"service '{serviceId}': vehicle kind '{Kind}' must be a vehicle role ({string.Join(", ", AssetDefinition.VehicleRoles)})";
            if (!(LengthMetres >= 1f && LengthMetres <= 40f)) return $"service '{serviceId}': vehicle length must be 1 to 40 m";
            if (!(SpeedKmh >= 5f && SpeedKmh <= 200f)) return $"service '{serviceId}': vehicle speed must be 5 to 200 km/h";
            if (ServiceSeconds < 0 || ServiceSeconds > 86_400) return $"service '{serviceId}': service time must be 0 to 86400 s";
            if (Stops < 1 || Stops > 1000) return $"service '{serviceId}': vehicle stops must be 1 to 1000";
            if (Capacity < 0) return $"service '{serviceId}': vehicle capacity must be 0 or more";
            if (!(RoundMetres >= 0f && RoundMetres <= 100_000f)) return $"service '{serviceId}': round range must be 0 to 100000 m";
            return null;
        }
    }
}
