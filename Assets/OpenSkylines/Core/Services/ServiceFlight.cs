using System;
using OpenSkylines.Core.Air;

namespace OpenSkylines.Core.Services
{
    /// <summary>
    /// Where a flying service vehicle is (issue #221, helicopters; see
    /// docs/design/SERVICES.md "Helicopters and heliports"), from its leg as
    /// the dispatcher keeps it: on the pad at its heliport while the crew
    /// launches, then straight up to <see cref="HoverMetres"/>, climbing on
    /// towards the call to <see cref="CruiseMetres"/> above the ground,
    /// straight across, down again at the far end and onto the ground;
    /// landed beside the call while on site. The way is a
    /// <see cref="FlightPath"/> (the flying model of #220, heights above the
    /// ground rather than the sea), gone along at an even pace over the
    /// leg's flying time. Pure: the presentation draws it, nothing in the
    /// simulation reads it.
    /// </summary>
    public static class ServiceFlight
    {
        /// <summary>Height flown at above the ground, metres (about 500 ft, the usual floor over a city).</summary>
        public const float CruiseMetres = 150f;

        /// <summary>Height of the vertical lift off the pad and of the hover before setting down, metres.</summary>
        public const float HoverMetres = 25f;

        /// <summary>Ground metres it takes to climb from the hover to the cruise, and to come down again (a slope of about 1 in 6).</summary>
        public const float ClimbMetres = 750f;

        /// <summary>Most it tilts nose up or down, radians (about 9°).</summary>
        public const float MaxPitch = 0.15f;

        /// <summary>A flying vehicle's pose at a moment.</summary>
        public struct Pose
        {
            /// <summary>Map metres.</summary>
            public float X;
            public float Z;

            /// <summary>Metres above the ground under it (0: on the pad or landed).</summary>
            public float Height;

            /// <summary>The way it faces, radians clockwise from north (+Z) towards east (+X), as <see cref="FlightPose.Yaw"/>.</summary>
            public float Yaw;

            /// <summary>Nose up (climbing) positive, radians.</summary>
            public float Pitch;

            /// <summary>Whether it is off the ground (its rotors turn either way).</summary>
            public bool Airborne => Height > 0f;
        }

        /// <summary>
        /// The way a flight goes from (fromX, fromZ) to (toX, toZ), heights above
        /// the ground: lift, climb, cruise, descend, set down. A short hop
        /// climbs only as high as half its length allows.
        /// </summary>
        public static FlightPath Path(float fromX, float fromZ, float toX, float toZ)
        {
            var a = new FlightPoint(fromX, 0, fromZ);
            var b = new FlightPoint(toX, 0, toZ);
            double ground = a.GroundDistanceTo(b);
            double climb = Math.Min(ClimbMetres, ground / 2);
            double top = HoverMetres + (CruiseMetres - HoverMetres) * (ClimbMetres > 0 ? climb / ClimbMetres : 1);
            double dx = toX - fromX, dz = toZ - fromZ;
            return new FlightPath(new[]
            {
                a,
                a.WithY(HoverMetres),
                a.Moved(dx, dz, climb, top),
                b.Moved(-dx, -dz, climb, top),
                b.WithY(HoverMetres),
                b,
            });
        }

        /// <summary>
        /// The pose of <paramref name="vehicle"/>, whose type's vehicles are
        /// <paramref name="spec"/>, at <paramref name="tick"/> (movement clock,
        /// fractions allowed for smooth drawing). False when it does not fly.
        /// </summary>
        public static bool TryPose(ServiceVehicle vehicle, ServiceVehicles spec, double tick, out Pose pose)
        {
            pose = default;
            if (vehicle == null || spec == null || !spec.Flies) return false;
            pose.Yaw = (float)FlightPath.Heading(new FlightPoint(vehicle.FromX, 0, vehicle.FromZ), new FlightPoint(vehicle.ToX, 0, vehicle.ToZ));
            if (vehicle.Leg == ServiceVehicleLeg.OnSite)
            {
                pose.X = vehicle.ToX;
                pose.Z = vehicle.ToZ;
                return true;
            }

            double tps = SimConstants.TicksPerSecond;
            double launch = vehicle.Leg == ServiceVehicleLeg.Outbound ? Math.Max(0, spec.LaunchSeconds) : 0;
            double total = vehicle.Until > vehicle.Departed ? (vehicle.Until - vehicle.Departed) / tps : 0;
            double flying = Math.Max(0, total - launch);
            double inAir = (tick - vehicle.Departed) / tps - launch;
            if (inAir <= 0 || flying <= 0)
            {
                // On the pad at its heliport (or wherever the leg starts), getting ready.
                pose.X = vehicle.FromX;
                pose.Z = vehicle.FromZ;
                return true;
            }

            FlightPath path = Path(vehicle.FromX, vehicle.FromZ, vehicle.ToX, vehicle.ToZ);
            FlightPose p = path.Sample(path.Length * Math.Min(1.0, inAir / flying));
            pose.X = (float)p.X;
            pose.Z = (float)p.Z;
            pose.Height = (float)Math.Max(0, p.Y);
            // A helicopter lifts and sets down level: the path's pitch only tilts it a little on the climb.
            pose.Pitch = (float)Math.Max(-MaxPitch, Math.Min(MaxPitch, p.Pitch));
            if (path.Length > 0 && inAir < flying) pose.Yaw = (float)p.Yaw;
            return true;
        }
    }
}
