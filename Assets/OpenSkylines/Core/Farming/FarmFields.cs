using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Core.Farming
{
    /// <summary>Where a field is in its year. Part of the save format: never renumber.</summary>
    public enum FieldStage : byte
    {
        /// <summary>Nothing growing: fallow, or stubble after the harvest until the next sowing.</summary>
        Bare = 0,
        /// <summary>Just sown: bare earth in rows.</summary>
        Sown = 1,
        Growing = 2,
        /// <summary>Ready, waiting for dry weather to bring it in.</summary>
        Ripe = 3,
    }

    /// <summary>
    /// One field (issue #310): an oriented rectangle of a farm's plot, the
    /// crop in it and how far it has come. <see cref="Id"/> is the farm's
    /// persistent id times four plus the strip; <see cref="FarmId"/> the
    /// farm building's persistent id.
    /// </summary>
    public struct FarmField
    {
        public ulong Id, FarmId;
        /// <summary>Centre, the plot's forward direction (to the street) and half its width and depth, metres.</summary>
        public float X, Z, ForwardX, ForwardZ, HalfWidth, HalfDepth;
        /// <summary>How much colder than the climate's station the field is, °C (its height).</summary>
        public float CoolerBy;
        public FarmRole Role;
        /// <summary>Where it is in the arable rotation (<see cref="Crops.Choose"/>).</summary>
        public byte RotationSlot;
        public CropKind Crop;
        public FieldStage Stage;
        /// <summary>Degree days the crop has had since sowing (or the last cut).</summary>
        public float DegreeDays;
        /// <summary>The crop's health, thousandths: frost, drought and downpours take from it.</summary>
        public int ConditionPermille;
        /// <summary>The day number it entered its stage.</summary>
        public long StageDay;
        /// <summary>Warm days in a row without rain.</summary>
        public short DryDays;
        /// <summary>The last cash crop's yield against prime farmland in a good year, thousandths (before the first: what is expected).</summary>
        public int LastYieldPermille;
        public int Harvests;
        /// <summary>Served by an irrigation scheme (#398; <see cref="FarmFields.Irrigate"/>).</summary>
        public bool Irrigated;
        /// <summary>The share of yesterday's water need its scheme gave it, thousandths (0 when not irrigated).</summary>
        public short WaterPermille;
        /// <summary>The share of its need watered over the crop's season, thousandths (a running mean, a tenth a day): scales the irrigated yield.</summary>
        public short SeasonWaterPermille;

        public readonly CropDef CropDef => Crops.Of(Crop);

        /// <summary>The axis-aligned box around it, for reading layers.</summary>
        public readonly LayerArea Bounds
        {
            get
            {
                float fl = (float)Math.Sqrt(ForwardX * ForwardX + ForwardZ * ForwardZ);
                float fx = fl > 0f ? ForwardX / fl : 0f, fz = fl > 0f ? ForwardZ / fl : 1f;
                float ex = Math.Abs(fz) * HalfWidth + Math.Abs(fx) * HalfDepth;
                float ez = Math.Abs(fx) * HalfWidth + Math.Abs(fz) * HalfDepth;
                return new LayerArea(X - ex, Z - ez, X + ex, Z + ez);
            }
        }

        /// <summary>Its use of the soil now: the crop's wear while it is in the ground, none while bare.</summary>
        public readonly SoilUse SoilUse => new SoilUse(Id, X, Z, ForwardX, ForwardZ, HalfWidth, HalfDepth,
            Stage == FieldStage.Bare ? 0f : CropDef.WearPerYear);
    }

    /// <summary>A field a farm building's plot lays out (<see cref="FarmFields.Plan"/>), before its crop state.</summary>
    public struct FieldPlan
    {
        public ulong Id, FarmId;
        public float X, Z, ForwardX, ForwardZ, HalfWidth, HalfDepth, CoolerBy;
        public FarmRole Role;
    }

    /// <summary>A day of weather as the fields feel it, at the climate's station height.</summary>
    public struct FarmDay
    {
        public long DayNumber;
        /// <summary>0 = 1 January.</summary>
        public int DayOfYear;
        public float MeanTemperature, MinTemperature;
        /// <summary>Rain (and melted snow), mm.</summary>
        public float Precipitation;
        /// <summary>The field work the weather allowed, thousandths (<c>WeatherEffects.FieldWorkPermille</c>).</summary>
        public int FieldWorkPermille;
    }

    /// <summary>A harvest brought in on a day (for the totals and the notifications).</summary>
    public struct Harvest
    {
        public ulong FieldId, FarmId;
        public CropKind Crop;
        public int YieldPermille;
        /// <summary>The field's area, square metres.</summary>
        public float Area;
    }

    /// <summary>
    /// Every farm's fields and their crops (issue #310; docs/design/FARMING.md).
    /// Fields come from farm buildings' plots (<see cref="Plan"/>, kept up
    /// to date by <see cref="Sync"/>); each day (<see cref="StepDay"/>) they
    /// are sown when the season comes, grow by the degree days the weather
    /// gives, suffer frost, drought and downpours, ripen and are harvested in
    /// dry weather. A harvest's yield is the soil's (<see cref="SoilFertility.YieldPermille"/>)
    /// times how well the crop suits the climate (<see cref="Crops.SuitabilityPermille"/>)
    /// times its condition; a farm's output follows its fields' last
    /// harvests (<see cref="FarmYieldPermille"/>). Deterministic: fields in id
    /// order, no randomness, every state saved (<see cref="Write"/>).
    /// </summary>
    public sealed class FarmFields
    {
        /// <summary>2: irrigation (#398): irrigated, water and season water per field.</summary>
        public const byte Format = 2;

        /// <summary>The share of its need (thousandths) a field must be watered to count as rained on: no drought that day.</summary>
        public const int WateredPermille = 800;

        /// <summary>Strips a plot is cut into: at most three, each at least <see cref="MinStripWidth"/> wide.</summary>
        public const int MaxStrips = 3;
        public const float MinStripWidth = 30f, MinFieldDepth = 20f;
        /// <summary>The farmyard kept behind the buildings, and the track between strips, metres.</summary>
        public const float YardDepth = 8f, TrackWidth = 3f;

        /// <summary>Days after the sowing day a farm may still sow (waiting for dry weather); a sowing is forced on the last.</summary>
        public const int SowingWindowDays = 20;
        /// <summary>Days a ripe crop waits for dry weather; it loses <see cref="RipeLossPermillePerDay"/> a day after the first week.</summary>
        public const int RipeWaitDays = 14, RipeLossPermillePerDay = 20;
        /// <summary>Field work (thousandths) the weather must allow to sow or harvest.</summary>
        public const int SowWorkPermille = 700, HarvestWorkPermille = 800;

        readonly List<FarmField> m_Fields = new List<FarmField>(); // by id
        readonly Dictionary<long, int> m_SowDays = new Dictionary<long, int>();
        readonly Dictionary<long, int> m_Suitability = new Dictionary<long, int>();
        Climate m_CachedFor;

        /// <summary>The last day stepped, or long.MinValue.</summary>
        public long LastDay = long.MinValue;

        // The weather gathered hour by hour since the last day stepped.
        public long LastHour = long.MinValue;
        int m_Hours;
        double m_TemperatureSum, m_PrecipitationSum;
        float m_MinTemperature = float.MaxValue;
        long m_FieldWorkSum;

        /// <summary>Changes whenever a field's crop or stage changes or a field comes or goes (for drawing).</summary>
        public uint Revision { get; private set; }

        public IReadOnlyList<FarmField> Fields => m_Fields;
        public int Count => m_Fields.Count;

        /// <summary>Harvests all game, and the area harvested (m²).</summary>
        public long TotalHarvests { get; private set; }

        // ---------------- Layout ----------------

        /// <summary>
        /// The fields a farm's plot lays out: the ground behind the farmstead
        /// (and its yard), cut across into up to three strips with a track
        /// between. Plot and footprint are centre, half size (x across, y
        /// deep) and the plot's forward direction (to the street). None when
        /// the plot has no room behind the buildings.
        /// </summary>
        public static void Plan(ulong farmId, float plotX, float plotZ, float forwardX, float forwardZ, float plotHalfWidth, float plotHalfDepth,
            float footprintX, float footprintZ, float footprintHalfDepth, FarmRole role, float coolerBy, List<FieldPlan> into)
        {
            float fl = (float)Math.Sqrt(forwardX * forwardX + forwardZ * forwardZ);
            if (!(fl > 0f) || !(plotHalfWidth > 0f) || !(plotHalfDepth > 0f)) return;
            float fx = forwardX / fl, fz = forwardZ / fl;
            float rx = fz, rz = -fx; // right of forward

            // The footprint's back edge, along the plot's depth (forward positive).
            float local = (footprintX - plotX) * fx + (footprintZ - plotZ) * fz;
            float back = -plotHalfDepth;
            float front = Math.Min(plotHalfDepth, local - Math.Max(0f, footprintHalfDepth) - YardDepth);
            float depth = front - back;
            if (depth < MinFieldDepth) return;

            int strips = Math.Max(1, Math.Min(MaxStrips, (int)((plotHalfWidth * 2f + TrackWidth) / (MinStripWidth + TrackWidth))));
            float stripWidth = (plotHalfWidth * 2f - TrackWidth * (strips - 1)) / strips;
            float centreDepth = (front + back) * 0.5f;
            for (int k = 0; k < strips; k++)
            {
                float across = -plotHalfWidth + stripWidth * 0.5f + k * (stripWidth + TrackWidth);
                into.Add(new FieldPlan
                {
                    Id = farmId * 4UL + (ulong)k,
                    FarmId = farmId,
                    X = plotX + fx * centreDepth + rx * across,
                    Z = plotZ + fz * centreDepth + rz * across,
                    ForwardX = fx,
                    ForwardZ = fz,
                    HalfWidth = stripWidth * 0.5f,
                    HalfDepth = depth * 0.5f,
                    CoolerBy = coolerBy,
                    Role = role,
                });
            }
        }

        /// <summary>
        /// Makes the fields those <paramref name="plans"/> lay out: new fields
        /// start bare with their first crop chosen and the yield expected of
        /// it on their soil (<paramref name="fertility"/>, 0 to 1); fields kept
        /// take the new shape and role (a crop in the ground grows on); fields
        /// of farms gone are dropped. Returns whether anything changed.
        /// </summary>
        public bool Sync(List<FieldPlan> plans, Climate climate, Func<LayerArea, float> fertility, long dayNumber)
        {
            plans.Sort((a, b) => a.Id.CompareTo(b.Id));
            var next = new List<FarmField>(plans.Count);
            bool changed = false;
            int old = 0;
            foreach (FieldPlan p in plans)
            {
                if (next.Count > 0 && next[next.Count - 1].Id == p.Id) continue;
                while (old < m_Fields.Count && m_Fields[old].Id < p.Id)
                {
                    old++;
                    changed = true; // dropped
                }

                FarmField f;
                if (old < m_Fields.Count && m_Fields[old].Id == p.Id)
                {
                    f = m_Fields[old++];
                    if (f.Role != p.Role || f.X != p.X || f.Z != p.Z || f.HalfWidth != p.HalfWidth || f.HalfDepth != p.HalfDepth) changed = true;
                    bool roleChanged = f.Role != p.Role;
                    Place(ref f, p);
                    if (roleChanged && f.Stage == FieldStage.Bare) Replan(ref f, climate, dayNumber);
                    else if (roleChanged && (f.Role == FarmRole.Pasture) != (f.Crop == CropKind.Grass))
                    {
                        // Grass is ploughed in, or a crop gives way to grass, at once.
                        Replan(ref f, climate, dayNumber);
                    }
                }
                else
                {
                    f = new FarmField
                    {
                        Id = p.Id,
                        FarmId = p.FarmId,
                        RotationSlot = (byte)((p.Id + (p.FarmId * 2654435761UL >> 7)) % (ulong)Crops.RotationLength),
                        ConditionPermille = 1000,
                        StageDay = dayNumber - SowingWindowDays,
                    };
                    Place(ref f, p);
                    f.Crop = Crops.Choose(f.Role, f.RotationSlot, climate, f.CoolerBy);
                    f.LastYieldPermille = Expected(f, climate, fertility?.Invoke(f.Bounds) ?? SoilFertility.Prime);
                    changed = true;
                }

                next.Add(f);
            }

            if (old < m_Fields.Count) changed = true;
            m_Fields.Clear();
            m_Fields.AddRange(next);
            if (changed) Revision++;
            return changed;
        }

        static void Place(ref FarmField f, in FieldPlan p)
        {
            f.FarmId = p.FarmId;
            f.X = p.X;
            f.Z = p.Z;
            f.ForwardX = p.ForwardX;
            f.ForwardZ = p.ForwardZ;
            f.HalfWidth = p.HalfWidth;
            f.HalfDepth = p.HalfDepth;
            f.CoolerBy = p.CoolerBy;
            f.Role = p.Role;
        }

        void Replan(ref FarmField f, Climate climate, long dayNumber)
        {
            f.Crop = Crops.Choose(f.Role, f.RotationSlot, climate, f.CoolerBy, f.Irrigated);
            f.Stage = FieldStage.Bare;
            f.DegreeDays = 0f;
            f.ConditionPermille = 1000;
            f.StageDay = dayNumber;
        }

        /// <summary>The yield expected of a field's crop on soil this fertile in an ordinary year, thousandths.</summary>
        public int Expected(in FarmField f, Climate climate, float fertility)
        {
            CropKind crop = f.Crop;
            if (!Crops.Of(crop).CashCrop)
            {
                // A clover year: what the rotation's cash crops would give.
                crop = Crops.Choose(f.Role, 0, climate, f.CoolerBy, f.Irrigated);
            }

            return (int)((long)SoilFertility.YieldPermille(fertility) * Suitability(Crops.Of(crop), climate, f.CoolerBy, f.SeasonWaterPermille) / 1000);
        }

        /// <summary>Whether the farm building <paramref name="farmId"/> has fields (its plot then wears through them, not as a whole).</summary>
        public bool HasFields(ulong farmId)
        {
            int i = FirstOf(farmId);
            return i < m_Fields.Count && m_Fields[i].FarmId == farmId;
        }

        /// <summary>
        /// The farm's output against a farm on prime farmland in a good year,
        /// thousandths: the mean of its fields' last cash harvests (or what is
        /// expected before the first). -1 when it has no fields.
        /// </summary>
        public int FarmYieldPermille(ulong farmId)
        {
            long sum = 0;
            int n = 0;
            for (int i = FirstOf(farmId); i < m_Fields.Count && m_Fields[i].FarmId == farmId; i++)
            {
                sum += m_Fields[i].LastYieldPermille;
                n++;
            }

            return n == 0 ? -1 : (int)(sum / n);
        }

        /// <summary>The farm's fields, in id order.</summary>
        public IEnumerable<FarmField> FieldsOf(ulong farmId)
        {
            for (int i = FirstOf(farmId); i < m_Fields.Count && m_Fields[i].FarmId == farmId; i++) yield return m_Fields[i];
        }

        // Field ids are farm id * 4 + strip, so a farm's fields are together in id order.
        int FirstOf(ulong farmId)
        {
            ulong first = farmId * 4UL;
            int lo = 0, hi = m_Fields.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (m_Fields[mid].Id < first) lo = mid + 1;
                else hi = mid;
            }

            return lo;
        }

        /// <summary>Every field's use of the soil (<c>SoilFertilitySystem.Providers</c>).</summary>
        public void GatherUses(List<SoilUse> uses)
        {
            foreach (FarmField f in m_Fields) uses.Add(f.SoilUse);
        }

        /// <summary>
        /// Something from outside spoils the crops in the ground (issue #580:
        /// volcanic ash lying on the fields): each field sown, growing or ripe
        /// loses the condition <paramref name="lossPermille"/> gives it,
        /// thousandths (its harvest is that much poorer, none at 0). Fields in
        /// id order. How many lost any.
        /// </summary>
        public int Spoil(Func<FarmField, int> lossPermille)
        {
            if (lossPermille == null) return 0;
            int hit = 0;
            for (int i = 0; i < m_Fields.Count; i++)
            {
                FarmField f = m_Fields[i];
                if (f.Stage == FieldStage.Bare || f.ConditionPermille <= 0) continue;
                int loss = lossPermille(f);
                if (loss <= 0) continue;
                f.ConditionPermille = Math.Max(0, f.ConditionPermille - loss);
                m_Fields[i] = f;
                hit++;
            }

            return hit;
        }

        // ---------------- Irrigation (#398) ----------------

        /// <summary>
        /// Waters the fields for the day to come: each field in
        /// <paramref name="water"/> is irrigated and got that share of its
        /// need (thousandths, <see cref="Irrigation"/>); every other field is
        /// not irrigated. A bare field that starts or stops being irrigated
        /// chooses its crop again (an irrigated farm grows thirstier crops).
        /// </summary>
        public void Irrigate(IReadOnlyDictionary<ulong, int> water, Climate climate)
        {
            for (int i = 0; i < m_Fields.Count; i++)
            {
                FarmField f = m_Fields[i];
                int share = 0;
                bool irrigated = water != null && water.TryGetValue(f.Id, out share);
                f.WaterPermille = (short)Math.Max(0, Math.Min(1000, share));
                if (f.Irrigated != irrigated)
                {
                    f.Irrigated = irrigated;
                    if (f.Stage == FieldStage.Bare && f.Role != FarmRole.None && climate != null)
                    {
                        f.Crop = Crops.Choose(f.Role, f.RotationSlot, climate, f.CoolerBy, irrigated);
                    }

                    Revision++;
                }

                m_Fields[i] = f;
            }
        }

        // ---------------- Weather ----------------

        /// <summary>Gathers one hour of weather (once per hour: <paramref name="hourNumber"/> is remembered).</summary>
        public void AddHour(long hourNumber, float temperature, float precipitationMm, int fieldWorkPermille)
        {
            if (hourNumber == LastHour) return;
            LastHour = hourNumber;
            m_Hours++;
            m_TemperatureSum += temperature;
            m_PrecipitationSum += precipitationMm;
            m_MinTemperature = Math.Min(m_MinTemperature, temperature);
            m_FieldWorkSum += fieldWorkPermille;
        }

        /// <summary>
        /// The day's weather from the hours gathered, then starts gathering
        /// afresh. With no hours (no weather running), the climate's normal
        /// for the day: mean, half the daily range below it, no rain, fair.
        /// </summary>
        public FarmDay TakeDay(long dayNumber, int dayOfYear, Climate climate)
        {
            FarmDay day;
            if (m_Hours > 0)
            {
                day = new FarmDay
                {
                    DayNumber = dayNumber,
                    DayOfYear = dayOfYear,
                    MeanTemperature = (float)(m_TemperatureSum / m_Hours),
                    MinTemperature = m_MinTemperature,
                    Precipitation = (float)m_PrecipitationSum,
                    FieldWorkPermille = (int)(m_FieldWorkSum / m_Hours),
                };
            }
            else
            {
                float mean = climate == null ? 12f : Climate.Daily(climate.MeanTemperature, dayOfYear);
                float range = climate == null ? 8f : Climate.Daily(climate.DailyRange, dayOfYear);
                day = new FarmDay
                {
                    DayNumber = dayNumber,
                    DayOfYear = dayOfYear,
                    MeanTemperature = mean,
                    MinTemperature = mean - range * 0.5f,
                    FieldWorkPermille = 1000,
                };
            }

            m_Hours = 0;
            m_TemperatureSum = m_PrecipitationSum = 0;
            m_MinTemperature = float.MaxValue;
            m_FieldWorkSum = 0;
            return day;
        }

        // ---------------- The day ----------------

        /// <summary>
        /// One day on every field, in id order. <paramref name="fertility"/>
        /// reads the soil over a field at harvest (0 to 1). Harvests brought in
        /// are added to <paramref name="harvests"/> when given.
        /// </summary>
        public void StepDay(in FarmDay day, Climate climate, Func<LayerArea, float> fertility, List<Harvest> harvests = null)
        {
            if (day.DayNumber <= LastDay) return;
            LastDay = day.DayNumber;
            if (climate == null) return; // no climate, no seasons: the fields wait
            if (climate != m_CachedFor)
            {
                m_SowDays.Clear();
                m_Suitability.Clear();
                m_CachedFor = climate;
            }

            for (int i = 0; i < m_Fields.Count; i++)
            {
                FarmField f = m_Fields[i];
                FieldStage stage = f.Stage;
                CropKind crop = f.Crop;
                Step(ref f, day, climate, fertility, harvests);
                if (f.Stage != stage || f.Crop != crop) Revision++;
                m_Fields[i] = f;
            }
        }

        void Step(ref FarmField f, in FarmDay day, Climate climate, Func<LayerArea, float> fertility, List<Harvest> harvests)
        {
            CropDef def = f.CropDef;
            float t = day.MeanTemperature - f.CoolerBy;
            float tMin = day.MinTemperature - f.CoolerBy;
            long inStage = day.DayNumber - f.StageDay;

            switch (f.Stage)
            {
                case FieldStage.Bare:
                    if (f.Role == FarmRole.None)
                    {
                        f.Crop = CropKind.Fallow;
                        return;
                    }

                    if (def.Kind == CropKind.Fallow)
                    {
                        // A year at rest, then the rotation moves on.
                        if (inStage >= 365) NextCrop(ref f, climate, day.DayNumber);
                        return;
                    }

                    if (def.Perennial)
                    {
                        Enter(ref f, FieldStage.Growing, day.DayNumber);
                        return;
                    }

                    if (def.Repeats)
                    {
                        // Sown again a week after the last harvest while the season is warm enough for it.
                        float normal = Crops.Normal(climate, day.DayOfYear, f.CoolerBy);
                        if (inStage >= 7 && normal >= def.SowTemperature && day.FieldWorkPermille >= SowWorkPermille) Sow(ref f, day.DayNumber);
                        return;
                    }

                    int sowDay = SowDay(def, climate, f.CoolerBy);
                    if (sowDay < 0)
                    {
                        NextCrop(ref f, climate, day.DayNumber);
                        return;
                    }

                    int late = ((day.DayOfYear - sowDay) % 365 + 365) % 365;
                    if (late <= SowingWindowDays && inStage >= SowingWindowDays &&
                        (day.FieldWorkPermille >= SowWorkPermille || late == SowingWindowDays))
                    {
                        Sow(ref f, day.DayNumber);
                    }

                    return;

                case FieldStage.Sown:
                case FieldStage.Growing:
                    f.DegreeDays += Math.Max(0f, t - def.BaseTemperature);
                    Weather(ref f, def, t, tMin, day.Precipitation);
                    f.SeasonWaterPermille = (short)((f.SeasonWaterPermille * 9 + f.WaterPermille) / 10);
                    if (f.Stage == FieldStage.Sown && f.DegreeDays >= def.DegreeDays * 0.08f) Enter(ref f, FieldStage.Growing, day.DayNumber);
                    if (f.DegreeDays >= def.DegreeDays)
                    {
                        Enter(ref f, FieldStage.Ripe, day.DayNumber);
                    }
                    else if (!def.Perennial && inStage > def.SeasonDays)
                    {
                        // The season is over and it never ripened: what there is is brought in.
                        Bring(ref f, def, day, climate, fertility, harvests, f.DegreeDays / def.DegreeDays);
                    }

                    return;

                case FieldStage.Ripe:
                    if (day.FieldWorkPermille >= HarvestWorkPermille || inStage >= RipeWaitDays)
                    {
                        float kept = 1f - Math.Max(0, inStage - 7) * RipeLossPermillePerDay / 1000f;
                        Bring(ref f, def, day, climate, fertility, harvests, Math.Max(0f, kept));
                    }

                    return;
            }
        }

        static void Enter(ref FarmField f, FieldStage stage, long day)
        {
            // Sown -> Growing keeps the sowing day, so the season is counted from sowing.
            if (!(f.Stage == FieldStage.Sown && stage == FieldStage.Growing)) f.StageDay = day;
            f.Stage = stage;
        }

        static void Sow(ref FarmField f, long day)
        {
            f.Stage = FieldStage.Sown;
            f.StageDay = day;
            f.DegreeDays = 0f;
            f.ConditionPermille = 1000;
            f.DryDays = 0;
            f.SeasonWaterPermille = f.WaterPermille;
        }

        /// <summary>Frost, drought and downpours on a growing crop.</summary>
        static void Weather(ref FarmField f, CropDef def, float t, float tMin, float rain)
        {
            int loss = 0;
            if (tMin < def.FrostTemperature) loss += 50 + (int)((def.FrostTemperature - tMin) * 10f);

            // Irrigation (#398): watered enough counts as rain; a share of the need softens the drought by as much.
            if (rain >= 5f || f.WaterPermille >= WateredPermille) f.DryDays = 0;
            else if (rain < 0.5f && t > 20f) f.DryDays = (short)Math.Min(short.MaxValue, f.DryDays + 1);
            if (f.DryDays > 14) loss += (int)Math.Round(10f * def.DroughtSensitivity * (1000 - Math.Max(0, (int)f.WaterPermille)) / 1000f);

            if (rain > 50f) loss += 30;
            f.ConditionPermille = Math.Max(0, f.ConditionPermille - loss);
        }

        void Bring(ref FarmField f, CropDef def, in FarmDay day, Climate climate, Func<LayerArea, float> fertility, List<Harvest> harvests, float ripeness)
        {
            float soil = fertility?.Invoke(f.Bounds) ?? SoilFertility.Prime;
            long y = (long)SoilFertility.YieldPermille(soil) * Suitability(def, climate, f.CoolerBy, f.SeasonWaterPermille) / 1000;
            y = y * f.ConditionPermille / 1000;
            int yield = (int)Math.Round(y * Math.Max(0f, Math.Min(1f, ripeness)));
            if (def.CashCrop && f.Role != FarmRole.None) f.LastYieldPermille = def.Perennial ? (f.LastYieldPermille + yield) / 2 : yield;
            f.Harvests++;
            TotalHarvests++;
            harvests?.Add(new Harvest { FieldId = f.Id, FarmId = f.FarmId, Crop = def.Kind, YieldPermille = yield, Area = 4f * f.HalfWidth * f.HalfDepth });

            if (def.Perennial)
            {
                // Cut: it grows again.
                f.Stage = FieldStage.Growing;
                f.StageDay = day.DayNumber;
                f.DegreeDays = 0f;
                f.ConditionPermille = Math.Min(1000, f.ConditionPermille + 200);
                return;
            }

            if (def.Repeats)
            {
                f.Stage = FieldStage.Bare;
                f.StageDay = day.DayNumber;
                f.DegreeDays = 0f;
                return;
            }

            NextCrop(ref f, climate, day.DayNumber);
        }

        void NextCrop(ref FarmField f, Climate climate, long dayNumber)
        {
            f.RotationSlot = (byte)((f.RotationSlot + 1) % Crops.RotationLength);
            Replan(ref f, climate, dayNumber);
        }

        int SowDay(CropDef def, Climate climate, float coolerBy)
        {
            long key = ((long)def.Kind << 32) | (uint)(int)Math.Round(coolerBy * 10f);
            if (!m_SowDays.TryGetValue(key, out int day))
            {
                day = Crops.SowDay(def, climate, (int)Math.Round(coolerBy * 10f) / 10f);
                m_SowDays[key] = day;
            }

            return day;
        }

        /// <summary>How well a crop suits the climate, from dry farming to fully irrigated by the share of its need watered (thousandths).</summary>
        int Suitability(CropDef def, Climate climate, float coolerBy, int waterPermille)
        {
            int dry = Suitability(def, climate, coolerBy, false);
            if (waterPermille <= 0) return dry;
            int wet = Suitability(def, climate, coolerBy, true);
            return dry + (int)((long)(wet - dry) * Math.Min(1000, waterPermille) / 1000);
        }

        int Suitability(CropDef def, Climate climate, float coolerBy, bool irrigated)
        {
            if (climate != m_CachedFor)
            {
                m_SowDays.Clear();
                m_Suitability.Clear();
                m_CachedFor = climate;
            }

            long key = ((long)def.Kind << 33) | (irrigated ? 1L << 32 : 0L) | (uint)(int)Math.Round(coolerBy * 10f);
            if (!m_Suitability.TryGetValue(key, out int s))
            {
                s = Crops.SuitabilityPermille(def, climate, (int)Math.Round(coolerBy * 10f) / 10f, irrigated);
                m_Suitability[key] = s;
            }

            return s;
        }

        // ---------------- Saving ----------------

        public void Write(BinaryWriter w)
        {
            w.Write(Format);
            w.Write(LastDay);
            w.Write(LastHour);
            w.Write(m_Hours);
            w.Write(m_TemperatureSum);
            w.Write(m_PrecipitationSum);
            w.Write(m_MinTemperature);
            w.Write(m_FieldWorkSum);
            w.Write(TotalHarvests);
            w.Write(m_Fields.Count);
            foreach (FarmField f in m_Fields)
            {
                w.Write(f.Id);
                w.Write(f.FarmId);
                w.Write(f.X);
                w.Write(f.Z);
                w.Write(f.ForwardX);
                w.Write(f.ForwardZ);
                w.Write(f.HalfWidth);
                w.Write(f.HalfDepth);
                w.Write(f.CoolerBy);
                w.Write((byte)f.Role);
                w.Write(f.RotationSlot);
                w.Write((byte)f.Crop);
                w.Write((byte)f.Stage);
                w.Write(f.DegreeDays);
                w.Write(f.ConditionPermille);
                w.Write(f.StageDay);
                w.Write(f.DryDays);
                w.Write(f.LastYieldPermille);
                w.Write(f.Harvests);
                w.Write(f.Irrigated);          // format 2 (#398)
                w.Write(f.WaterPermille);
                w.Write(f.SeasonWaterPermille);
            }
        }

        public static FarmFields Read(BinaryReader r)
        {
            byte format = r.ReadByte();
            if (format < 1 || format > Format) throw new InvalidDataException($"Unknown farm fields format {format}.");
            var fields = new FarmFields
            {
                LastDay = r.ReadInt64(),
                LastHour = r.ReadInt64(),
                m_Hours = r.ReadInt32(),
                m_TemperatureSum = r.ReadDouble(),
                m_PrecipitationSum = r.ReadDouble(),
                m_MinTemperature = r.ReadSingle(),
                m_FieldWorkSum = r.ReadInt64(),
            };
            fields.TotalHarvests = r.ReadInt64();
            int count = r.ReadInt32();
            if (count < 0) throw new InvalidDataException("Negative field count.");
            for (int i = 0; i < count; i++)
            {
                var field = new FarmField
                {
                    Id = r.ReadUInt64(),
                    FarmId = r.ReadUInt64(),
                    X = r.ReadSingle(),
                    Z = r.ReadSingle(),
                    ForwardX = r.ReadSingle(),
                    ForwardZ = r.ReadSingle(),
                    HalfWidth = r.ReadSingle(),
                    HalfDepth = r.ReadSingle(),
                    CoolerBy = r.ReadSingle(),
                    Role = (FarmRole)r.ReadByte(),
                    RotationSlot = r.ReadByte(),
                    Crop = (CropKind)r.ReadByte(),
                    Stage = (FieldStage)r.ReadByte(),
                    DegreeDays = r.ReadSingle(),
                    ConditionPermille = r.ReadInt32(),
                    StageDay = r.ReadInt64(),
                    DryDays = r.ReadInt16(),
                    LastYieldPermille = r.ReadInt32(),
                    Harvests = r.ReadInt32(),
                };
                if (format >= 2)
                {
                    field.Irrigated = r.ReadBoolean();
                    field.WaterPermille = r.ReadInt16();
                    field.SeasonWaterPermille = r.ReadInt16();
                }

                fields.m_Fields.Add(field);
            }

            fields.m_Fields.Sort((a, b) => a.Id.CompareTo(b.Id));
            return fields;
        }
    }
}
