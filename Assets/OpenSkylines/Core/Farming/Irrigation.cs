using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Farming
{
    /// <summary>Where an irrigation scheme takes its water. Part of the save format: never renumber.</summary>
    public enum IrrigationSource : byte
    {
        /// <summary>An outlet at a dam (#394), drawn from its reservoir's account (#395) as a <c>DamDraw</c> of purpose irrigation.</summary>
        Reservoir = 0,
        /// <summary>An intake on a river (#393): takes a share of what flows above the river's minimum.</summary>
        River = 1,
    }

    /// <summary>
    /// One irrigation scheme (issue #398): an outlet or intake and the main
    /// canal it feeds, a polyline from the source (<see cref="Xs"/>[0],
    /// <see cref="Zs"/>[0]). Farm fields within <see cref="ServeM"/> of the
    /// canal are its irrigation district; those above <see cref="OutletLevel"/>
    /// are reached by pumping.
    /// </summary>
    public sealed class IrrigationScheme
    {
        public int Id { get; internal set; }
        public IrrigationSource Source;
        /// <summary>The dam whose reservoir feeds it (<see cref="IrrigationSource.Reservoir"/>), else 0.</summary>
        public int DamId;
        /// <summary>The canal, metres east and north; the first point is the outlet or intake.</summary>
        public float[] Xs, Zs;
        /// <summary>The water's level at the outlet, metres above sea level: fields below it are watered by gravity.</summary>
        public float OutletLevel;
        /// <summary>How far either side of the canal its branches reach, metres.</summary>
        public float ServeM = Irrigation.DefaultServeM;
        /// <summary>What it cost to build, cents (its upkeep follows).</summary>
        public long CostCents;
        /// <summary>The day it was built.</summary>
        public long BuiltDay;

        /// <summary>What it asked of its source for the day, m³ (canal losses included).</summary>
        public double DemandM3PerDay { get; internal set; }
        /// <summary>What its source gave on the last day, m³.</summary>
        public double SuppliedM3PerDay { get; internal set; }
        /// <summary>What it got of what it asked, thousandths (1000 when it asked nothing).</summary>
        public int SharePermille { get; internal set; } = 1000;
        /// <summary>Water lifted by its pumps on the last day, m³ times metres.</summary>
        public double PumpedM3m { get; internal set; }
        /// <summary>Fields in its district and their area, m².</summary>
        public int Fields { get; internal set; }
        public double AreaM2 { get; internal set; }
        /// <summary>Water delivered all game, m³.</summary>
        public double TotalM3 { get; internal set; }

        /// <summary>The key of its draw on the dam (<c>Dam.SetDraw</c>).</summary>
        public string DrawKey => "irrigation:" + Id;

        /// <summary>The demand as a steady flow, m³/s.</summary>
        public double DemandM3s => DemandM3PerDay / Irrigation.SecondsPerDay;

        public double LengthM
        {
            get
            {
                double sum = 0;
                for (int k = 1; k < Xs.Length; k++)
                {
                    double dx = Xs[k] - Xs[k - 1], dz = Zs[k] - Zs[k - 1];
                    sum += Math.Sqrt(dx * dx + dz * dz);
                }

                return sum;
            }
        }

        /// <summary>The distance from a point to the canal, metres.</summary>
        public double DistanceTo(float x, float z)
        {
            double best = double.MaxValue;
            for (int k = 1; k < Xs.Length; k++)
            {
                double ax = Xs[k - 1], az = Zs[k - 1], bx = Xs[k], bz = Zs[k];
                double vx = bx - ax, vz = bz - az, len2 = vx * vx + vz * vz;
                double t = len2 > 0 ? Math.Max(0, Math.Min(1, ((x - ax) * vx + (z - az) * vz) / len2)) : 0;
                double px = ax + vx * t - x, pz = az + vz * t - z;
                best = Math.Min(best, px * px + pz * pz);
            }

            return Xs.Length == 1 ? Math.Sqrt((Xs[0] - x) * (Xs[0] - x) + (Zs[0] - z) * (Zs[0] - z)) : Math.Sqrt(best);
        }

        /// <summary>Its upkeep, cents a month.</summary>
        public long UpkeepCentsPerMonth => CostCents * Irrigation.UpkeepPermillePerYear / 12_000;
    }

    /// <summary>
    /// The numbers of irrigation (issue #398; docs/design/DAMS.md
    /// "Irrigation"): what crops need by the weather, canal losses, costs and
    /// fees.
    /// </summary>
    public static class Irrigation
    {
        public const double SecondsPerDay = 86_400d;

        /// <summary>How far either side of a canal its branches reach, metres.</summary>
        public const float DefaultServeM = 300f;
        public const float MinServeM = 50f, MaxServeM = 1000f;

        /// <summary>The highest a scheme's pumps lift water above its outlet, metres; fields higher are out of reach.</summary>
        public const float MaxLiftM = 60f;

        /// <summary>Of the water let into the canals, what reaches the crops, thousandths (seepage and evaporation on the way).</summary>
        public const int EfficiencyPermille = 750;

        /// <summary>Of rain, what the crops use, thousandths.</summary>
        public const int EffectiveRainPermille = 800;

        /// <summary>Of what a river carries above its minimum flow, the share an intake may take, thousandths.</summary>
        public const int RiverTakePermille = 500;

        /// <summary>A lined canal with its branches and gates, cents a metre; the outlet or intake works.</summary>
        public const long CanalCentsPerM = 25_000, WorksCents = 5_000_000;

        /// <summary>Upkeep a year, thousandths of the cost.</summary>
        public const int UpkeepPermillePerYear = 10;

        /// <summary>The water fee the farms pay the scheme, cents a m³ delivered.</summary>
        public const double FeeCentsPerM3 = 3;

        /// <summary>Pumping, cents a m³ lifted a metre (about 0.004 kWh at 15 cents).</summary>
        public const double PumpCentsPerM3m = 0.06;

        /// <summary>Of the canals' losses (<see cref="EfficiencyPermille"/>), what seeps into the ground, thousandths; the rest evaporates.</summary>
        public const int SeepagePermilleOfLoss = 800;

        /// <summary>Of the water that reaches the fields, what goes on below the roots to the water table (return flow), thousandths.</summary>
        public const int PercolationPermille = 100;

        /// <summary>
        /// What a scheme gives back to the ground water now (issue #583), m³/s, and where: of what its source
        /// gave on the last day (<see cref="IrrigationScheme.SuppliedM3PerDay"/>), the canals' seepage
        /// (<see cref="SeepagePermilleOfLoss"/> of their losses) and the fields' percolation
        /// (<see cref="PercolationPermille"/> of what reached them), spread along the canal by the length of
        /// each stretch (its fields lie within reach of it), at each stretch's middle. Empty when it gave nothing.
        /// </summary>
        public static List<(float x, float z, double m3s)> Recharge(IrrigationScheme s)
        {
            var result = new List<(float, float, double)>();
            if (s == null || s.Xs == null || s.Xs.Length == 0 || !(s.SuppliedM3PerDay > 0)) return result;
            double supplied = s.SuppliedM3PerDay / SecondsPerDay;
            double lost = supplied * (1000 - EfficiencyPermille) / 1000d;
            double total = lost * SeepagePermilleOfLoss / 1000d + (supplied - lost) * PercolationPermille / 1000d;
            double length = s.LengthM;
            if (s.Xs.Length == 1 || !(length > 0))
            {
                result.Add((s.Xs[0], s.Zs[0], total));
                return result;
            }

            for (int k = 1; k < s.Xs.Length; k++)
            {
                double dx = s.Xs[k] - s.Xs[k - 1], dz = s.Zs[k] - s.Zs[k - 1];
                double stretch = Math.Sqrt(dx * dx + dz * dz);
                if (stretch <= 0) continue;
                result.Add(((s.Xs[k] + s.Xs[k - 1]) * 0.5f, (s.Zs[k] + s.Zs[k - 1]) * 0.5f, total * stretch / length));
            }

            return result;
        }

        /// <summary>What a canal along these points costs to build, cents.</summary>
        public static long CostCents(float[] xs, float[] zs)
        {
            var s = new IrrigationScheme { Xs = xs, Zs = zs };
            return WorksCents + (long)Math.Round(s.LengthM * CanalCentsPerM);
        }

        /// <summary>
        /// Reference evapotranspiration, mm a day, from the day's mean
        /// temperature: a grass crop's water use, about 5 mm on a 25 °C day,
        /// none at freezing.
        /// </summary>
        public static double Et0MmPerDay(double meanC) => meanC <= 0 ? 0 : Math.Min(10, 0.2 * meanC + 0.4);

        /// <summary>The crop coefficient: a crop's water use against grass at its stage (0 bare or fallow).</summary>
        public static double CropCoefficient(CropKind crop, FieldStage stage)
        {
            if (crop == CropKind.Fallow) return 0;
            switch (stage)
            {
                case FieldStage.Sown:
                    return 0.5;
                case FieldStage.Growing:
                    return crop switch
                    {
                        CropKind.Maize => 1.15,
                        CropKind.Potatoes => 1.1,
                        CropKind.Vegetables => 1.05,
                        CropKind.Sorghum => 0.9,
                        CropKind.Grass => 0.9,
                        CropKind.Clover => 0.95,
                        _ => 1.0,
                    };
                case FieldStage.Ripe:
                    return 0.3;
                default:
                    return 0;
            }
        }

        /// <summary>What a field needs watered on a day of this weather, mm: its crop's use less the rain it gets.</summary>
        public static double NeedMm(in FarmField f, double meanC, double rainMm)
        {
            double use = Et0MmPerDay(meanC - f.CoolerBy) * CropCoefficient(f.Crop, f.Stage);
            return Math.Max(0, use - Math.Max(0, rainMm) * EffectiveRainPermille / 1000d);
        }

        public static double AreaM2(in FarmField f) => 4.0 * f.HalfWidth * f.HalfDepth;
    }

    /// <summary>
    /// The irrigation schemes of a map (issue #398). Each day, in this order:
    /// <see cref="TakeSupply"/> (what each source gave of what was asked),
    /// <see cref="Serve"/> (which fields each scheme waters and with what
    /// share, for <see cref="FarmFields.Irrigate"/>), the fields' day, then
    /// <see cref="Plan"/> (what each scheme asks for the next day, from the
    /// day's weather and its fields' crops). A field belongs to the first
    /// scheme (by id) whose canal passes within reach and whose pumps can
    /// lift water to it. Deterministic: schemes and fields in id order;
    /// everything saved (<see cref="Write"/>).
    /// </summary>
    public sealed class IrrigationWorks
    {
        public const byte Format = 1;

        readonly List<IrrigationScheme> m_Schemes = new List<IrrigationScheme>();
        readonly Dictionary<ulong, (int scheme, float lift)> m_Served = new Dictionary<ulong, (int, float)>();
        readonly Dictionary<ulong, int> m_Water = new Dictionary<ulong, int>();
        int m_NextId = 1;
        double m_FeeCarry, m_PumpCarry;

        public IReadOnlyList<IrrigationScheme> Schemes => m_Schemes;

        /// <summary>Changes when a scheme comes or goes.</summary>
        public uint Revision { get; private set; }

        public IrrigationScheme Get(int id)
        {
            foreach (IrrigationScheme s in m_Schemes)
            {
                if (s.Id == id) return s;
            }

            return null;
        }

        /// <summary>Adds a scheme (its canal at least two points), giving it the next id.</summary>
        public IrrigationScheme Add(IrrigationScheme scheme)
        {
            if (scheme?.Xs == null || scheme.Zs == null || scheme.Xs.Length < 2 || scheme.Xs.Length != scheme.Zs.Length)
            {
                throw new ArgumentException("A scheme needs a canal of two points or more", nameof(scheme));
            }

            scheme.Id = m_NextId++;
            scheme.ServeM = Math.Max(Irrigation.MinServeM, Math.Min(Irrigation.MaxServeM, scheme.ServeM));
            m_Schemes.Add(scheme);
            Revision++;
            return scheme;
        }

        public bool Remove(int id)
        {
            IrrigationScheme s = Get(id);
            if (s == null) return false;
            m_Schemes.Remove(s);
            Revision++;
            return true;
        }

        /// <summary>Every scheme's upkeep, cents a month.</summary>
        public long UpkeepCentsPerMonth
        {
            get
            {
                long sum = 0;
                foreach (IrrigationScheme s in m_Schemes) sum += s.UpkeepCentsPerMonth;
                return sum;
            }
        }

        /// <summary>
        /// What each scheme's source gave on the last day, m³
        /// (<paramref name="suppliedM3"/>: of the dam's draw, or the river's
        /// share), against what it asked: its share for the fields.
        /// </summary>
        public void TakeSupply(Func<IrrigationScheme, double> suppliedM3)
        {
            foreach (IrrigationScheme s in m_Schemes)
            {
                double got = s.DemandM3PerDay > 0 ? Math.Max(0, Math.Min(s.DemandM3PerDay, suppliedM3?.Invoke(s) ?? 0)) : 0;
                s.SuppliedM3PerDay = got;
                s.SharePermille = s.DemandM3PerDay > 0 ? (int)Math.Round(1000 * got / s.DemandM3PerDay) : 1000;
                s.TotalM3 += got;
            }
        }

        /// <summary>
        /// Which fields each scheme waters (<paramref name="groundAt"/>: the
        /// ground's height at a point, for the pumps' lift) and the share of
        /// their need each gets: the map for <see cref="FarmFields.Irrigate"/>.
        /// </summary>
        public IReadOnlyDictionary<ulong, int> Serve(FarmFields fields, Func<float, float, float> groundAt)
        {
            m_Served.Clear();
            m_Water.Clear();
            foreach (IrrigationScheme s in m_Schemes)
            {
                s.Fields = 0;
                s.AreaM2 = 0;
            }

            if (fields == null || m_Schemes.Count == 0) return m_Water;
            foreach (FarmField f in fields.Fields)
            {
                if (f.Role == FarmRole.None) continue;
                foreach (IrrigationScheme s in m_Schemes)
                {
                    if (s.DistanceTo(f.X, f.Z) > s.ServeM) continue;
                    float ground = groundAt?.Invoke(f.X, f.Z) ?? s.OutletLevel;
                    float lift = Math.Max(0f, ground - s.OutletLevel);
                    if (lift > Irrigation.MaxLiftM) continue;
                    m_Served[f.Id] = (s.Id, lift);
                    m_Water[f.Id] = s.SharePermille;
                    s.Fields++;
                    s.AreaM2 += Irrigation.AreaM2(f);
                    break;
                }
            }

            return m_Water;
        }

        /// <summary>Whether a field is in a scheme's district (after <see cref="Serve"/>), and which.</summary>
        public int SchemeOf(ulong fieldId) => m_Served.TryGetValue(fieldId, out var s) ? s.scheme : 0;

        /// <summary>
        /// What each scheme asks for the next day: its fields' need under the
        /// day's weather (<paramref name="day"/>, at the station: each field
        /// colder by its height), over the canals' efficiency; and the water
        /// its pumps will lift.
        /// </summary>
        public void Plan(FarmFields fields, in FarmDay day)
        {
            var demand = new Dictionary<int, (double m3, double m3m)>();
            if (fields != null)
            {
                foreach (FarmField f in fields.Fields)
                {
                    if (!m_Served.TryGetValue(f.Id, out var served)) continue;
                    double m3 = Irrigation.NeedMm(f, day.MeanTemperature, day.Precipitation) / 1000d * Irrigation.AreaM2(f);
                    if (m3 <= 0) continue;
                    double gross = m3 * 1000d / Irrigation.EfficiencyPermille;
                    demand.TryGetValue(served.scheme, out var d);
                    demand[served.scheme] = (d.m3 + gross, d.m3m + gross * served.lift);
                }
            }

            foreach (IrrigationScheme s in m_Schemes)
            {
                demand.TryGetValue(s.Id, out var d);
                s.DemandM3PerDay = d.m3;
                s.PumpedM3m = d.m3m;
            }
        }

        /// <summary>
        /// The money of the last day: the fees the farms paid for the water
        /// delivered and what the pumps cost, whole cents (fractions carried
        /// over to the next day).
        /// </summary>
        public (long feeCents, long pumpCents) TakeMoney()
        {
            foreach (IrrigationScheme s in m_Schemes)
            {
                m_FeeCarry += s.SuppliedM3PerDay * Irrigation.FeeCentsPerM3;
                double share = s.DemandM3PerDay > 0 ? s.SuppliedM3PerDay / s.DemandM3PerDay : 0;
                m_PumpCarry += s.PumpedM3m * share * Irrigation.PumpCentsPerM3m;
            }

            long fee = (long)Math.Floor(m_FeeCarry), pump = (long)Math.Floor(m_PumpCarry);
            m_FeeCarry -= fee;
            m_PumpCarry -= pump;
            return (fee, pump);
        }

        public void Clear()
        {
            m_Schemes.Clear();
            m_Served.Clear();
            m_Water.Clear();
            m_NextId = 1;
            m_FeeCarry = m_PumpCarry = 0;
            Revision++;
        }

        // ---------------- Saving ----------------

        public void Write(BinaryWriter w)
        {
            w.Write(Format);
            w.Write(m_NextId);
            w.Write(m_FeeCarry);
            w.Write(m_PumpCarry);
            w.Write(m_Schemes.Count);
            foreach (IrrigationScheme s in m_Schemes)
            {
                w.Write(s.Id);
                w.Write((byte)s.Source);
                w.Write(s.DamId);
                w.Write(s.Xs.Length);
                for (int k = 0; k < s.Xs.Length; k++)
                {
                    w.Write(s.Xs[k]);
                    w.Write(s.Zs[k]);
                }

                w.Write(s.OutletLevel);
                w.Write(s.ServeM);
                w.Write(s.CostCents);
                w.Write(s.BuiltDay);
                w.Write(s.DemandM3PerDay);
                w.Write(s.SuppliedM3PerDay);
                w.Write(s.SharePermille);
                w.Write(s.PumpedM3m);
                w.Write(s.TotalM3);
            }
        }

        /// <summary>Reads what <see cref="Write"/> wrote. The districts are worked out again on the next day (<see cref="Serve"/>).</summary>
        public static IrrigationWorks Read(BinaryReader r)
        {
            byte format = r.ReadByte();
            if (format < 1 || format > Format) throw new InvalidDataException($"Unknown irrigation format {format}.");
            var works = new IrrigationWorks { m_NextId = r.ReadInt32(), m_FeeCarry = r.ReadDouble(), m_PumpCarry = r.ReadDouble() };
            int count = r.ReadInt32();
            if (count < 0) throw new InvalidDataException("Negative scheme count.");
            for (int c = 0; c < count; c++)
            {
                var s = new IrrigationScheme { Id = r.ReadInt32(), Source = (IrrigationSource)r.ReadByte(), DamId = r.ReadInt32() };
                int points = r.ReadInt32();
                if (points < 0) throw new InvalidDataException("Negative canal length.");
                s.Xs = new float[points];
                s.Zs = new float[points];
                for (int k = 0; k < points; k++)
                {
                    s.Xs[k] = r.ReadSingle();
                    s.Zs[k] = r.ReadSingle();
                }

                s.OutletLevel = r.ReadSingle();
                s.ServeM = r.ReadSingle();
                s.CostCents = r.ReadInt64();
                s.BuiltDay = r.ReadInt64();
                s.DemandM3PerDay = r.ReadDouble();
                s.SuppliedM3PerDay = r.ReadDouble();
                s.SharePermille = r.ReadInt32();
                s.PumpedM3m = r.ReadDouble();
                s.TotalM3 = r.ReadDouble();
                works.m_Schemes.Add(s);
                works.m_NextId = Math.Max(works.m_NextId, s.Id + 1);
            }

            works.m_Schemes.Sort((a, b) => a.Id.CompareTo(b.Id));
            return works;
        }
    }
}
