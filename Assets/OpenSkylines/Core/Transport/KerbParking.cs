using System;

namespace OpenSkylines.Core.Transport
{
    /// <summary>How bays are marked along a kerb. Part of the save format: append only.</summary>
    public enum ParkingLayout : byte
    {
        /// <summary>Along the kerb, one car behind the other.</summary>
        Parallel,
        /// <summary>At 45° to the kerb: more cars per metre, a wider strip.</summary>
        Angled,
        /// <summary>At right angles to the kerb: the most cars per metre, the widest strip.</summary>
        Perpendicular,
    }

    /// <summary>Who may use a parking bay. Part of the save format: append only.</summary>
    public enum BayUse : byte
    {
        /// <summary>Anyone.</summary>
        General,
        /// <summary>Drivers with a disability badge: a wider or longer bay.</summary>
        Disabled,
        /// <summary>Electric cars while they charge.</summary>
        EvCharging,
        /// <summary>Delivery vans and lorries loading and unloading.</summary>
        Loading,
        /// <summary>A taxi rank.</summary>
        Taxi,
        /// <summary>Police cars.</summary>
        Police,
        /// <summary>Ambulances.</summary>
        Ambulance,
    }

    /// <summary>Kind of charger at a road's charging bays. Part of the save format: append only.</summary>
    public enum ChargerKind : byte
    {
        /// <summary>AC, 7.4 kW single phase: for long stays (overnight, a working day).</summary>
        AcSlow,
        /// <summary>AC, 22 kW three phase: a few hours.</summary>
        AcFast,
        /// <summary>DC, 50 kW: under an hour.</summary>
        DcFast,
        /// <summary>DC, 150 kW: a short stop; needs medium voltage.</summary>
        DcHigh,
    }

    /// <summary>What each kind of charger gives and needs.</summary>
    public static class Chargers
    {
        /// <summary>Energy a typical electric car uses, kWh per km (European test cycles give 0.15 to 0.20).</summary>
        public const float CarKwhPerKm = 0.18f;

        public static readonly ChargerKind[] All = { ChargerKind.AcSlow, ChargerKind.AcFast, ChargerKind.DcFast, ChargerKind.DcHigh };

        /// <summary>Rated power of one charge point, kilowatts.</summary>
        public static float PowerKw(ChargerKind kind) => kind switch
        {
            ChargerKind.AcFast => 22f,
            ChargerKind.DcFast => 50f,
            ChargerKind.DcHigh => 150f,
            _ => 7.4f,
        };

        /// <summary>The most a car draws from it: on AC the car's own onboard charger limits it (11 kW is common), on DC the car's battery.</summary>
        public static float CarDrawKw(ChargerKind kind) => kind switch
        {
            ChargerKind.AcFast => 11f,
            ChargerKind.DcFast => 50f,
            ChargerKind.DcHigh => 120f,
            _ => 7.4f,
        };

        /// <summary>How long a car may stay in the bay, minutes: long on slow chargers, short on fast ones so the bay turns over.</summary>
        public static int MaxStayMinutes(ChargerKind kind) => kind switch
        {
            ChargerKind.AcFast => 240,
            ChargerKind.DcFast => 60,
            ChargerKind.DcHigh => 30,
            _ => 720,
        };

        /// <summary>Kilometres of range a car gains per hour of charging.</summary>
        public static float RangeKmPerHour(ChargerKind kind) => CarDrawKw(kind) / CarKwhPerKm;

        /// <summary>Share of time a charge point draws power, in thousandths, averaged over the day.</summary>
        public static int UsePermille(ChargerKind kind) => kind switch
        {
            ChargerKind.AcFast => 250,
            ChargerKind.DcFast => 150,
            ChargerKind.DcHigh => 120,
            _ => 350,
        };

        /// <summary>Average watts one charge point draws from the grid.</summary>
        public static long AverageWatts(ChargerKind kind) => (long)(PowerKw(kind) * UsePermille(kind));

        /// <summary>Whether it needs medium voltage (its own transformer) rather than the street's low-voltage cable.</summary>
        public static bool NeedsMediumVoltage(ChargerKind kind) => kind == ChargerKind.DcHigh;

        /// <summary>Lucide pictogram.</summary>
        public static string Icon(ChargerKind kind) => kind switch
        {
            ChargerKind.AcFast => "plug-zap",
            ChargerKind.DcFast => "zap",
            ChargerKind.DcHigh => "gauge",
            _ => "plug",
        };
    }

    /// <summary>
    /// How a road's kerbside parking is laid out: the layout of the bays and
    /// how many are reserved for each special use, per 100 m of kerb (a
    /// stretch shorter than 100 m still gets one when the share is set).
    /// Applies to every parking strip of the road. Plain data; part of the
    /// save format.
    /// </summary>
    [Serializable]
    public struct KerbParking : IEquatable<KerbParking>
    {
        /// <summary>Most reserved bays of one use per 100 m.</summary>
        public const int MaxPerHundred = 20;

        public ParkingLayout Layout;
        public byte Disabled;
        public byte EvCharging;
        public byte Loading;
        public byte Taxi;
        public byte Police;
        public byte Ambulance;

        /// <summary>The charger at every charging bay of the road.</summary>
        public ChargerKind Charger;

        /// <summary>The special uses, in the order bays are given out when the kerb is too short for all of them (most needed first).</summary>
        public static readonly BayUse[] Reserved =
        {
            BayUse.Ambulance, BayUse.Disabled, BayUse.Police, BayUse.Taxi, BayUse.Loading, BayUse.EvCharging,
        };

        public static KerbParking Of(ParkingLayout layout) => new KerbParking { Layout = layout };

        public bool HasReserved => Disabled + EvCharging + Loading + Taxi + Police + Ambulance > 0;

        /// <summary>Reserved bays of a use per 100 m of kerb.</summary>
        public int PerHundred(BayUse use) => use switch
        {
            BayUse.Disabled => Disabled,
            BayUse.EvCharging => EvCharging,
            BayUse.Loading => Loading,
            BayUse.Taxi => Taxi,
            BayUse.Police => Police,
            BayUse.Ambulance => Ambulance,
            _ => 0,
        };

        /// <summary>The same layout with <paramref name="perHundred"/> bays of a use per 100 m (clamped to 0 to <see cref="MaxPerHundred"/>).</summary>
        public KerbParking With(BayUse use, int perHundred)
        {
            KerbParking k = this;
            byte n = (byte)Math.Clamp(perHundred, 0, MaxPerHundred);
            switch (use)
            {
                case BayUse.Disabled: k.Disabled = n; break;
                case BayUse.EvCharging: k.EvCharging = n; break;
                case BayUse.Loading: k.Loading = n; break;
                case BayUse.Taxi: k.Taxi = n; break;
                case BayUse.Police: k.Police = n; break;
                case BayUse.Ambulance: k.Ambulance = n; break;
            }

            return k;
        }

        /// <summary>Depth of the parking strip from the kerb, metres: 2.2 parallel, 4.8 angled, 5.0 perpendicular.</summary>
        public static float StripWidth(ParkingLayout layout) => layout switch
        {
            ParkingLayout.Angled => 4.8f,
            ParkingLayout.Perpendicular => 5.0f,
            _ => 2.2f,
        };

        /// <summary>
        /// Kerb length one bay takes, metres. Parallel: 5.5 m (a car and room to
        /// pull out), longer for vans, ambulances and disabled drivers (room to
        /// get out at the back). Perpendicular: 2.5 m wide, 3.5 m for disabled
        /// drivers and ambulances. Angled at 45°: the perpendicular width over sin 45°.
        /// </summary>
        public static float BayLength(ParkingLayout layout, BayUse use)
        {
            if (layout == ParkingLayout.Parallel)
            {
                return use switch
                {
                    BayUse.Disabled => 6.5f,
                    BayUse.Loading => 10f,
                    BayUse.Ambulance => 8f,
                    _ => 5.5f,
                };
            }

            float width = use switch
            {
                BayUse.Disabled => 3.5f,
                BayUse.Ambulance => 3.5f,
                BayUse.Loading => 3.5f,
                _ => 2.5f,
            };
            return layout == ParkingLayout.Angled ? width * 1.41421356f : width;
        }

        public float BayLength(BayUse use) => BayLength(Layout, use);

        /// <summary>
        /// Bays of each use along a kerb of this length, indexed by <see cref="BayUse"/>.
        /// Reserved bays are counted first (rounded up from the share per
        /// 100 m), dropped from the least needed when the kerb is too short;
        /// the rest of the kerb holds general bays.
        /// </summary>
        public int[] Split(float metres)
        {
            var bays = new int[7];
            if (metres <= 0f)
            {
                return bays;
            }

            float left = metres;
            foreach (BayUse use in Reserved)
            {
                int per = PerHundred(use);
                if (per == 0)
                {
                    continue;
                }

                int wanted = Math.Max(1, (int)Math.Ceiling(per * metres / 100f - 1e-4f));
                float length = BayLength(use);
                int fit = Math.Min(wanted, (int)Math.Floor(left / length + 1e-4f));
                bays[(int)use] = fit;
                left -= fit * length;
            }

            bays[(int)BayUse.General] = (int)Math.Floor(left / BayLength(BayUse.General) + 1e-4f);
            return bays;
        }

        /// <summary>Kerb length the reserved bays of a split take, metres; general bays start after it.</summary>
        public float ReservedMetres(int[] split)
        {
            float m = 0f;
            foreach (BayUse use in Reserved)
            {
                m += split[(int)use] * BayLength(use);
            }

            return m;
        }

        public bool Equals(KerbParking other) =>
            Layout == other.Layout && Disabled == other.Disabled && EvCharging == other.EvCharging && Loading == other.Loading &&
            Taxi == other.Taxi && Police == other.Police && Ambulance == other.Ambulance && Charger == other.Charger;

        public override bool Equals(object obj) => obj is KerbParking other && Equals(other);

        public override int GetHashCode() => HashCode.Combine((int)Layout, Disabled, EvCharging, Loading, Taxi, Police, Ambulance, (int)Charger);

        public override string ToString()
        {
            string text = Layout.ToString().ToLowerInvariant();
            foreach (BayUse use in Reserved)
            {
                if (PerHundred(use) > 0)
                {
                    text += $" {use.ToString().ToLowerInvariant()} {PerHundred(use)}/100 m";
                    if (use == BayUse.EvCharging)
                    {
                        text += $" ({Charger}, {Chargers.PowerKw(Charger):0.#} kW)";
                    }
                }
            }

            return text;
        }
    }
}
