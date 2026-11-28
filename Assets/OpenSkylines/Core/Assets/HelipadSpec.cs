using System;
using System.Collections.Generic;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Core.Assets
{
    /// <summary>
    /// A helipad on a building (issue #425): asset.toml's <c>[helipad]</c>
    /// table, a feature any building asset may declare, as an office tower's
    /// roof. Passenger helicopter shuttles may use it when its approach is
    /// clear of the buildings around (<see cref="Obstructions"/>).
    /// <code>
    /// [helipad]
    /// height_m = 120.0        # the pad above the ground (the roof); 0: at ground level
    /// size_m = 20.0           # the pad across (the largest helicopter's length over the rotors, D)
    /// approach_heading = 0.0  # the way helicopters come in and leave, degrees clockwise from the model's +Z
    /// passengers = true       # false: emergency services only
    /// </code>
    /// </summary>
    public sealed class HelipadSpec
    {
        public const string Table = "helipad";

        /// <summary>The approach and departure surface rises one in eight from the pad's edge (ICAO Annex 14 vol. II, a performance class 1 heliport: 12.5 %), out to <see cref="ApproachLengthM"/>.</summary>
        public const double ApproachSlope = 0.125;
        public const double ApproachLengthM = 1_000.0;

        /// <summary>The approach surface widens to this either side of its line at its far end, metres (from half the pad at its edge).</summary>
        public const double ApproachHalfWidthM = 100.0;

        public double HeightM;
        public double SizeM = 20.0;
        public double ApproachHeading;
        public bool Passengers = true;

        /// <summary>Reads an asset's <c>[helipad]</c> table; null when it has none. Throws <see cref="ModException"/> when it is wrong.</summary>
        public static HelipadSpec Read(string id, Dictionary<string, object> asset)
        {
            if (asset == null || !asset.TryGetValue(Table, out object o)) return null;
            if (!(o is Dictionary<string, object> t)) throw new ModException($"{id}: [helipad] must be a table");
            var s = new HelipadSpec();
            foreach (KeyValuePair<string, object> kv in t)
            {
                switch (kv.Key)
                {
                    case "height_m": s.HeightM = Num(id, kv); break;
                    case "size_m": s.SizeM = Num(id, kv); break;
                    case "approach_heading": s.ApproachHeading = Num(id, kv); break;
                    case "passengers":
                        if (!(kv.Value is bool b)) throw new ModException($"{id}: [helipad] passengers must be true or false");
                        s.Passengers = b;
                        break;
                    default: throw new ModException($"{id}: [helipad] has no key '{kv.Key}' (height_m, size_m, approach_heading, passengers)");
                }
            }

            if (s.HeightM < 0 || s.HeightM > 1_000) throw new ModException($"{id}: [helipad] height_m must be 0 to 1000");
            if (s.SizeM < 10 || s.SizeM > 60) throw new ModException($"{id}: [helipad] size_m must be 10 to 60");
            if (s.ApproachHeading < -360 || s.ApproachHeading > 360) throw new ModException($"{id}: [helipad] approach_heading must be -360 to 360");
            return s;
        }

        static double Num(string id, KeyValuePair<string, object> kv) => kv.Value switch
        {
            long l => l,
            double d => d,
            _ => throw new ModException($"{id}: [helipad] {kv.Key} must be a number"),
        };

        /// <summary>Writes the table back (the asset editor's <see cref="AssetDefinition.ToToml"/>).</summary>
        public void Write(TomlWriter w)
        {
            w.Table(Table);
            w.Set("height_m", HeightM);
            w.Set("size_m", SizeM);
            w.Set("approach_heading", ApproachHeading);
            w.Set("passengers", Passengers);
        }

        /// <summary>
        /// The obstacles that pierce the pad's approach and departure surface, by
        /// their index in <paramref name="obstacles"/>: buildings (x, z, top above
        /// the ground, radius) within the surface that rises
        /// <see cref="ApproachSlope"/> from the pad (at <paramref name="padX"/>,
        /// <paramref name="padZ"/>, its height above the ground
        /// <see cref="HeightM"/> over <paramref name="padGround"/>) along
        /// <paramref name="headingDegrees"/> (the building's yaw plus the
        /// approach heading) and the opposite way (departure). The ground under
        /// each obstacle is taken as the pad's. Empty: clear.
        /// </summary>
        public List<int> Obstructions(float padX, float padZ, float headingDegrees, IReadOnlyList<(float x, float z, float top, float radius)> obstacles)
        {
            var hits = new List<int>();
            if (obstacles == null) return hits;
            double yaw = headingDegrees * Math.PI / 180.0;
            double fx = Math.Sin(yaw), fz = Math.Cos(yaw);
            double half = SizeM * 0.5;
            for (int i = 0; i < obstacles.Count; i++)
            {
                (float x, float z, float top, float radius) = obstacles[i];
                double dx = x - padX, dz = z - padZ;
                double along = Math.Abs(dx * fx + dz * fz), across = Math.Abs(-dx * fz + dz * fx);
                double from = along - radius - half;
                if (from > ApproachLengthM) continue;
                from = Math.Max(0, from);
                double width = half + (ApproachHalfWidthM - half) * (from / ApproachLengthM);
                if (across - radius > width) continue;
                double surface = HeightM + from * ApproachSlope;
                if (top > surface) hits.Add(i);
            }

            return hits;
        }
    }
}
