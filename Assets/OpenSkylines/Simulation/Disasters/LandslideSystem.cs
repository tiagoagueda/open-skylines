using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Simulation.Sky;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Disasters
{
    /// <summary>
    /// Landslide risk and landslides in the game in progress (issues #124,
    /// #350; docs/design/LAYERS.md "Landslide risk", docs/design/DISASTERS.md
    /// "Landslide"). The world <see cref="LandslideKind"/> acts on:
    /// <list type="bullet">
    /// <item>The <c>landslide-risk</c> layer and the slopes that can slide
    /// (<see cref="LandslideHazard"/>): derived from the ground now (cut and
    /// fill included), the geology's strata and water table (with the
    /// scenario editor's overrides) and the land cover's trees, rebuilt the
    /// first time they are read after one changes; where only the ground or
    /// the water changed, only there.</item>
    /// <item>The rain of the last days soaking the ground
    /// (<see cref="SoilWaterMm"/>, saved), which raises the water table in
    /// every slope (<see cref="LandslideRisk.WaterRise"/>).</item>
    /// <item>Once a game hour (<see cref="LandslideSystem"/>): the landslide
    /// watch when the soaked slopes come close to going, and the slopes that
    /// go, each a landslide disaster that creeps for an hour before it
    /// slides; an earthquake's shaking (<see cref="Earthquakes.Happened"/>)
    /// shakes the weak ones loose at once.</item>
    /// <item>What a slide does: the ground moved (<see cref="Terraformer.Deposit"/>),
    /// buildings, roads and lines it takes or buries damaged through the
    /// shared damage model (<see cref="DisasterDamage.Where"/>, hazard
    /// <see cref="DisasterHazard.Ground"/>: repairs, road closures, refunds),
    /// and the notices.</item>
    /// </list>
    /// Main thread. Saved by <see cref="LandslideSaveSection"/>; each slide's
    /// own record is saved with the disasters.
    /// </summary>
    public sealed class LandslideSession : ILandslideWorld
    {
        static readonly LandslideSession s_World = new LandslideSession();

        /// <summary>The game's world.</summary>
        public static LandslideSession Instance => s_World;

        // ---- Saved
        /// <summary>Rain soaked into the ground and not yet drained, mm.</summary>
        public static float SoilWaterMm { get; internal set; }

        /// <summary>The last calendar hour stepped.</summary>
        public static long LastHour { get; internal set; } = long.MinValue;

        /// <summary>Whether the landslide watch is out (posted once until it is lifted).</summary>
        public static bool WatchOn { get; internal set; }

        /// <summary>Cells (hazard keys) that slid, and the game day until which rain leaves them alone.</summary>
        static readonly SortedDictionary<int, long> s_Resting = new SortedDictionary<int, long>();

        // ---- Derived
        static TerrainMap s_Map;
        static NumberLayer s_Layer;
        static LandslideHazard s_Hazard;
        static GeologyModel s_Model;
        static uint s_Geology, s_Plan, s_Strata, s_WaterTable, s_Delta;
        static bool s_Built, s_Dirty;
        static float4 s_DirtyArea;
        static EntityManager s_Em;
        static bool s_HasEm;

        /// <summary>Changes every time the layer is rebuilt (whole or in part).</summary>
        public static uint Revision { get; private set; }

        /// <summary>Stream of the hourly draws of which soaked slopes go.</summary>
        public const uint RainStream = 0x4C534C01u;

        /// <summary>At most this many slopes go by rain in one hour.</summary>
        public const int MaxRainSlidesPerHour = 3;

        /// <summary>At most this many hours are caught up after a calendar jump.</summary>
        public const int MaxCatchUpHours = 48;

        static TerrainMap Map => MapSession.HasMap ? MapSession.Current : null;

        /// <summary>The cells that slid recently (for the console and tests).</summary>
        public static IReadOnlyDictionary<int, long> Resting => s_Resting;

        // ------------------------------------------------------------------ the layer

        /// <summary>The risk layer of the open map, brought up to date; null without a map.</summary>
        public static NumberLayer Layer()
        {
            TerrainMap map = Map;
            if (map == null) return null;
            Bring(map);
            return s_Layer;
        }

        /// <summary>The slopes that can slide on the open map, brought up to date; null without a map.</summary>
        public LandslideHazard Hazard
        {
            get
            {
                TerrainMap map = Map;
                if (map == null) return null;
                Bring(map);
                return s_Hazard;
            }
        }

        /// <summary>The risk at a point now, 0 to 1 (0 without a map).</summary>
        public static float RiskAt(float x, float z)
        {
            NumberLayer layer = Layer();
            return layer == null ? 0f : layer.Sample(x, z);
        }

        static void Bring(TerrainMap map)
        {
            NumberLayer layer = LandslideRisk.Layer(map.NumberLayers);
            CategoryLayer geology = map.Geology;
            CategoryLayer plan = map.Layer(LandUsePlan.LayerName);
            CategoryLayer strata = map.Layer(GeologyOverrides.StrataLayerName);
            CategoryLayer waterTable = map.Layer(GeologyOverrides.WaterTableLayerName);
            GeologyModel model = MapGeology.Current ?? (s_Map == map && s_Model != null ? s_Model : GeologyLayer.ModelFor(map));

            if (s_Map != map)
            {
                if (s_Map != null)
                {
                    s_Map.Changed -= OnGroundChanged;
                    s_Map.WaterChanged -= OnGroundChanged;
                }

                s_Map = map;
                map.Changed += OnGroundChanged;
                map.WaterChanged += OnGroundChanged;
                s_Built = false;
            }

            bool whole = !s_Built || layer != s_Layer || model != s_Model || geology.Revision != s_Geology || plan.Revision != s_Plan
                         || strata.Revision != s_Strata || waterTable.Revision != s_WaterTable;
            // The ground changed without saying where: all of it.
            if (!whole && map.DeltaRevision != s_Delta && !s_Dirty) whole = true;
            if (!whole && !s_Dirty) return;

            s_Layer = layer;
            s_Model = model;
            s_Geology = geology.Revision;
            s_Plan = plan.Revision;
            s_Strata = strata.Revision;
            s_WaterTable = waterTable.Revision;
            s_Delta = map.DeltaRevision;

            if (whole || s_Hazard == null || s_Hazard.CellsX != layer.CellsX || s_Hazard.CellsZ != layer.CellsZ)
            {
                s_Hazard = LandslideHazard.On(layer);
                LandslideHazard hazard = s_Hazard;
                LandslideRisk.Rebuild(layer, (float x, float z, out SlipSurface s) => SurfaceAt(map, model, plan, x, z, out s),
                    (i, j, s) => hazard.Add(i, j, s));
            }
            else
            {
                RebuildArea(map, model, plan, layer, s_Hazard, s_DirtyArea);
            }

            s_Built = true;
            s_Dirty = false;
            Revision++;
        }

        static void OnGroundChanged(float4 area)
        {
            if (!s_Built) return;
            s_DirtyArea = s_Dirty ? new float4(math.min(s_DirtyArea.xy, area.xy), math.max(s_DirtyArea.zw, area.zw)) : area;
            s_Dirty = true;
        }

        /// <summary>The cells round a changed area worked out again: the same values a whole rebuild would give them.</summary>
        static void RebuildArea(TerrainMap map, GeologyModel model, CategoryLayer plan, NumberLayer layer, LandslideHazard hazard, float4 area)
        {
            // The slope reads half a cell either side: one cell more round the change.
            float pad = layer.CellSize * 1.5f;
            int i0 = Math.Max(0, (int)Math.Floor((area.x - pad - layer.OriginX) / layer.CellSize));
            int j0 = Math.Max(0, (int)Math.Floor((area.y - pad - layer.OriginZ) / layer.CellSize));
            int i1 = Math.Min(layer.CellsX - 1, (int)Math.Ceiling((area.z + pad - layer.OriginX) / layer.CellSize));
            int j1 = Math.Min(layer.CellsZ - 1, (int)Math.Ceiling((area.w + pad - layer.OriginZ) / layer.CellSize));
            for (int j = j0; j <= j1; j++)
            {
                float z = layer.CellZ(j);
                for (int i = i0; i <= i1; i++)
                {
                    float r = 0f;
                    if (SurfaceAt(map, model, plan, layer.CellX(i), z, out SlipSurface s)) r = LandslideRisk.RiskOf(s);
                    if (r > 0f)
                    {
                        layer.Set(i, j, r);
                        hazard.Add(i, j, s);
                    }
                    else
                    {
                        layer.Set(i, j, 0f);
                        hazard.Remove(i, j);
                    }
                }
            }

            layer.Flush();
        }

        /// <summary>The slip plane at a point of the ground now; false where nothing can slide (under water, gentler than <see cref="LandslideRisk.MinGrade"/>).</summary>
        static bool SurfaceAt(TerrainMap map, GeologyModel model, CategoryLayer plan, float x, float z, out SlipSurface s)
        {
            s = default;
            var xz = new float2(x, z);
            if (map.IsWater(xz)) return false;
            float d = LandslideRisk.CellMetres * 0.5f;
            float hx = map.HeightAt(xz + new float2(d, 0f)) - map.HeightAt(xz - new float2(d, 0f));
            float hz = map.HeightAt(xz + new float2(0f, d)) - map.HeightAt(xz - new float2(0f, d));
            float grade = math.sqrt(hx * hx + hz * hz) / (2f * d);
            if (!(grade >= LandslideRisk.MinGrade)) return false;
            GroundColumn column = model.ColumnAt(x, z);
            s = LandslideRisk.SurfaceOf(column, grade, GreenCover.LandTreeCover(plan.At(xz)));
            return true;
        }

        // ------------------------------------------------------------------ the world

        public float WaterRise => LandslideRisk.WaterRise(SoilWaterMm);

        public float HeightAt(float x, float z) => Map?.HeightAt(new float2(x, z)) ?? 0f;

        public bool IsWater(float x, float z) => Map?.IsWater(new float2(x, z)) ?? false;

        internal static void Attach(EntityManager em)
        {
            s_Em = em;
            s_HasEm = true;
            LandslideKind.World = s_World;
        }

        public LandslideLosses Apply(Disaster d, LandslidePlan plan, bool warned, long nowMs)
        {
            var losses = new LandslideLosses();
            TerrainMap map = Map;
            LandslideHazard hazard = s_Hazard;
            if (map == null || plan == null || plan.IsEmpty || hazard == null) return losses;

            var change = new Dictionary<int, float>();
            float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
            void Take(List<LandslideCell> cells)
            {
                foreach (LandslideCell c in cells)
                {
                    change[c.Key] = c.ChangeM;
                    float x = hazard.CellX(hazard.IOf(c.Key)), z = hazard.CellZ(hazard.JOf(c.Key));
                    minX = math.min(minX, x);
                    minZ = math.min(minZ, z);
                    maxX = math.max(maxX, x);
                    maxZ = math.max(maxZ, z);
                }
            }

            Take(plan.Source);
            Take(plan.Deposit);
            float cell = hazard.CellSize;
            var area = new float4(minX - cell, minZ - cell, maxX + cell, maxZ + cell);

            // What stood there, before the ground moves: on sliding ground wrecked by the depth it went,
            // under debris by its thickness (2.5 m buries a house).
            DamageSummary summary = s_HasEm
                ? DisasterDamage.Where(s_Em, (x, z) => IntensityPermille(hazard, change, x, z), DisasterHazard.Ground, d?.Id ?? 0,
                    DamageTargets.All, area.x, area.y, area.z, area.w)
                : default;
            losses.Toll = summary.Toll;
            losses.Roads = summary.Roads;
            losses.Lines = summary.Lines;
            losses.OutOfUse = summary.NowUnusable;

            // Earth into a reservoir sends a wave at its dam, which may go over the crest and break it (issue #584).
            var debris = new List<(float x, float z, float thicknessM)>(plan.Deposit.Count);
            foreach (LandslideCell c in plan.Deposit)
            {
                if (c.ChangeM > 0f) debris.Add((hazard.CellX(hazard.IOf(c.Key)), hazard.CellZ(hazard.JOf(c.Key)), c.ChangeM));
            }

            Utilities.DamSafetySession.SlideInto(debris, cell * cell, nowMs);

            // The ground: the scar lowered, the debris laid, blended between cells.
            Terraformer.Deposit(map, area, p => Blend(hazard, change, p.x, p.y));

            // Rain leaves what slid alone for years.
            long until = Core.Calendar.GameCalendar.FloorDiv(nowMs, Core.Calendar.GameCalendar.MsPerDay) + LandslideTriggers.RestDays;
            foreach (LandslideCell c in plan.Source) s_Resting[c.Key] = until;

            Notice(d, plan, losses, warned, nowMs);
            return losses;
        }

        /// <summary>Damage intensity at a point, thousandths: 400 plus 150 a metre on ground that slid, 400 a metre of debris; 1000 at most.</summary>
        static int IntensityPermille(LandslideHazard hazard, Dictionary<int, float> change, float x, float z)
        {
            hazard.CellOf(x, z, out int i, out int j);
            if (!change.TryGetValue(hazard.Key(i, j), out float c) || c == 0f) return 0;
            float v = c < 0f ? 400f - c * 150f : c * 400f;
            return (int)math.min(1000f, math.round(v));
        }

        /// <summary>The ground change at a point, blended between the four nearest cells.</summary>
        static float Blend(LandslideHazard hazard, Dictionary<int, float> change, float x, float z)
        {
            float fx = (x - hazard.OriginX) / hazard.CellSize, fz = (z - hazard.OriginZ) / hazard.CellSize;
            int i = (int)math.floor(fx), j = (int)math.floor(fz);
            float tx = fx - i, tz = fz - j;
            float At(int ci, int cj) =>
                (uint)ci < (uint)hazard.CellsX && (uint)cj < (uint)hazard.CellsZ && change.TryGetValue(hazard.Key(ci, cj), out float v) ? v : 0f;
            float a = At(i, j) + (At(i + 1, j) - At(i, j)) * tx;
            float b = At(i, j + 1) + (At(i + 1, j + 1) - At(i, j + 1)) * tx;
            return a + (b - a) * tz;
        }

        // ------------------------------------------------------------------ the hours

        /// <summary>One game hour: the rain soaks in, the watch, the soaked slopes that go.</summary>
        internal static void StepHour(long hour, float rainMm, uint worldSeed)
        {
            SoilWaterMm = LandslideRisk.StepSoilWater(SoilWaterMm, rainMm);
            TerrainMap map = Map;
            if (map == null) return;
            long nowMs = hour * Core.Calendar.GameCalendar.MsPerHour;
            long today = Core.Calendar.GameCalendar.FloorDiv(nowMs, Core.Calendar.GameCalendar.MsPerDay);
            ExpireResting(today);

            LandslideHazard hazard = s_World.Hazard;
            if (hazard == null || hazard.Count == 0) return;
            float rise = LandslideRisk.WaterRise(SoilWaterMm);
            int weakest = LandslideTriggers.Weakest(hazard, rise, null, s_Resting.Keys, out float fs);

            // The watch: the civil protection's word that the soaked slopes are close to going.
            if (!WatchOn && weakest >= 0 && fs < LandslideTriggers.WatchFs)
            {
                WatchOn = true;
                NotificationFeed.Post(nowMs, NotificationArea.Environment, Importance.Warning, Translations.T("Landslide watch"),
                    Translations.T("The rain of the last days ({0}) has soaked the hillsides, and the steepest are close to giving way. Keep away from steep slopes and the ground below them; see the landslide risk map.",
                        Translations.T("{0} mm", DisplayUnits.Number(SoilWaterMm, "0"))),
                    Where(hazard, weakest), DisasterIds.Landslide);
            }
            else if (WatchOn && (weakest < 0 || fs >= LandslideTriggers.WatchFs + 0.03f))
            {
                WatchOn = false;
                NotificationFeed.Post(nowMs, NotificationArea.Environment, Importance.Info, Translations.T("Landslide watch lifted"),
                    Translations.T("The ground has drained: the hillsides are no longer close to giving way."), source: DisasterIds.Landslide);
            }

            DisasterScheduler scheduler = DisasterSession.Scheduler;
            if (scheduler == null || !scheduler.Settings.Natural || !scheduler.Allows(DisasterIds.Landslide) || !(fs < LandslideTriggers.SlideFs)) return;
            double often = scheduler.ChosenFactor(DisasterIds.Landslide);   // the game's choice of how often (#765)
            List<int> seeds = LandslideTriggers.Seeds(hazard, rise, null, s_Resting.Keys, MaxRainSlidesPerHour);
            int maxActive = scheduler.Registry.Get(DisasterIds.Landslide)?.MaxActive ?? 1;
            foreach (int key in seeds)
            {
                if (!hazard.TryGet(key, out SlipSurface s)) continue;
                double chance = LandslideTriggers.ChancePerHour(LandslideRisk.FactorOfSafety(s, rise, 0f));
                DisasterRandom draw = DisasterRandom.For(worldSeed, RainStream, hour, (ulong)key);
                if (draw.NextDouble() >= chance * often) continue;
                if (scheduler.CountActive(DisasterIds.Landslide) >= maxActive) break;
                Start(scheduler, hazard, key, LandslideTrigger.Rain, rise, 0f, DisasterOrigin.Natural, null, nowMs);
            }
        }

        static void ExpireResting(long today)
        {
            if (s_Resting.Count == 0) return;
            var over = new List<int>();
            foreach (KeyValuePair<int, long> r in s_Resting)
            {
                if (r.Value < today) over.Add(r.Key);
            }

            foreach (int key in over) s_Resting.Remove(key);
        }

        /// <summary>Starts a landslide from a seed cell: the cells that will go rest from now, its record handed to the kind.</summary>
        static Disaster Start(DisasterScheduler scheduler, LandslideHazard hazard, int seedKey, LandslideTrigger trigger, float rise, float seismicK,
            DisasterOrigin origin, Disaster cause, long nowMs)
        {
            // Switched off (#765): no quake brings the slope down either, and nothing rests or is announced.
            if (origin == DisasterOrigin.Chained && !scheduler.Allows(DisasterIds.Landslide)) return null;

            // How big it will be: the cells that would go with it now.
            Func<int, float> k = seismicK > 0f ? (_ => seismicK) : (Func<int, float>)null;
            LandslidePlan preview = LandslidePlanner.Plan(hazard, seedKey, LandslideTriggers.MaxCells(1), rise, k, s_World.HeightAt, s_World.IsWater);
            if (preview.IsEmpty) return null;
            double severity = LandslideTriggers.SeverityOf(preview.Source.Count);
            long until = Core.Calendar.GameCalendar.FloorDiv(nowMs, Core.Calendar.GameCalendar.MsPerDay) + LandslideTriggers.RestDays;
            foreach (LandslideCell c in preview.Source) s_Resting[c.Key] = until;

            LandslideKind.World = s_World;
            LandslideKind.Next = new LandslideRecord { Trigger = trigger, SeedKey = seedKey, WaterRise = rise, SeismicK = seismicK };
            var place = new DisasterPlace(preview.X, preview.Z);
            Disaster d = origin == DisasterOrigin.Chained
                ? scheduler.StartChained(cause, DisasterIds.Landslide, severity, place, nowMs)
                : scheduler.Start(DisasterIds.Landslide, severity, place, origin, nowMs, out _, cause?.Id ?? 0);
            LandslideKind.Next = null;
            if (d != null && d.Phase == DisasterPhase.Warning)
            {
                NotificationFeed.Post(nowMs, NotificationArea.Environment, Importance.Critical, Translations.T("Landslide threat"),
                    Translations.T("Cracks are opening on a soaked hillside and the ground has begun to move: it may give way within the hour. Keep people away from the slope and the ground below it."),
                    new float3(preview.X, 0f, preview.Z), DisasterIds.Landslide, AlertKind.DisasterWarning);
            }

            return d;
        }

        /// <summary>An earthquake struck: the slopes its shaking brings down go at once.</summary>
        internal static void OnQuake(Earthquake quake)
        {
            DisasterScheduler scheduler = DisasterSession.Scheduler;
            if (scheduler == null || quake == null || Map == null) return;
            LandslideHazard hazard = s_World.Hazard;
            if (hazard == null || hazard.Count == 0) return;
            Disaster cause = quake.Id > 0 && quake.Id <= int.MaxValue ? scheduler.Get((int)quake.Id) : null;
            if (cause != null && cause.KindId != DisasterIds.Earthquake) cause = null;

            // The shaking at each slope that can slide (by key, worked out once).
            var push = new Dictionary<int, float>(hazard.Count);
            for (int n = 0; n < hazard.Count; n++)
            {
                int key = hazard.KeyAt(n);
                double pga = quake.At(hazard.CellX(hazard.IOf(key)), hazard.CellZ(hazard.JOf(key))).PgaG;
                push[key] = LandslideRisk.SeismicCoefficient((float)pga);
            }

            float rise = LandslideRisk.WaterRise(SoilWaterMm);
            float K(int key) => push.TryGetValue(key, out float v) ? v : 0f;
            List<int> seeds = LandslideTriggers.Seeds(hazard, rise, K, s_Resting.Keys, LandslideTriggers.MaxQuakeSlides);
            foreach (int key in seeds) Start(scheduler, hazard, key, LandslideTrigger.Earthquake, rise, K(key), DisasterOrigin.Chained, cause, quake.TimeMs);
        }

        static float3? Where(LandslideHazard hazard, int key) =>
            key < 0 ? (float3?)null : new float3(hazard.CellX(hazard.IOf(key)), 0f, hazard.CellZ(hazard.JOf(key)));

        static void Notice(Disaster d, LandslidePlan plan, in LandslideLosses losses, bool warned, long nowMs)
        {
            var rec = d?.Data as LandslideRecord;
            string cause = rec == null ? "" : rec.Trigger switch
            {
                LandslideTrigger.Rain => Translations.T("Soaked by the rain, a hillside has given way."),
                LandslideTrigger.Earthquake => Translations.T("Shaken by the earthquake, a hillside has given way."),
                _ => Translations.T("A hillside has given way."),
            };
            string body = cause + " " + Translations.T("{0} of earth slid {1} down the slope.", DisplayUnits.Volume(plan.VolumeM3), DisplayUnits.Length(plan.RunoutM));
            if (plan.IntoWater) body += " " + Translations.T("The debris ran into the water.");
            if (losses.Toll.Destroyed > 0 || losses.Toll.Damaged > 0)
                body += " " + Translations.T("Buildings destroyed: {0}; damaged: {1}.", losses.Toll.Destroyed, losses.Toll.Damaged);
            if (losses.Roads > 0) body += " " + Translations.T("Roads buried or cut: {0}, closed until they are cleared and repaired.", losses.Roads);
            if (rec != null && rec.Trigger == LandslideTrigger.Rain)
                body += " " + (warned
                    ? Translations.T("The slope was watched: people below had been warned to leave.")
                    : Translations.T("Nobody was warned: a landslide sensor on the slope would have given an hour's warning."));
            NotificationFeed.Post(nowMs, NotificationArea.Environment, Importance.Critical, Translations.T("Landslide"), body,
                new float3(plan.X, 0f, plan.Z), DisasterIds.Landslide, warned ? AlertKind.None : AlertKind.DisasterWarning);
        }

        // ------------------------------------------------------------------ saving

        public const byte FormatVersion = 1;

        public static void Write(System.IO.BinaryWriter w)
        {
            w.Write(FormatVersion);
            w.Write(SoilWaterMm);
            w.Write(LastHour);
            w.Write(WatchOn);
            w.Write(s_Resting.Count);
            foreach (KeyValuePair<int, long> r in s_Resting)
            {
                w.Write(r.Key);
                w.Write(r.Value);
            }
        }

        public static void Read(System.IO.BinaryReader r)
        {
            Reset();
            byte version = r.ReadByte();
            if (version != FormatVersion) throw new System.IO.InvalidDataException($"Unknown landslide format {version}.");
            SoilWaterMm = r.ReadSingle();
            LastHour = r.ReadInt64();
            WatchOn = r.ReadBoolean();
            int n = r.ReadInt32();
            if (n < 0 || n > 10_000_000) throw new System.IO.InvalidDataException("Bad landslide rest count.");
            for (int k = 0; k < n; k++) s_Resting[r.ReadInt32()] = r.ReadInt64();
        }

        /// <summary>Forget the soaked ground and the slides (a new game, a load without them, tests); the layer is rebuilt when next read.</summary>
        public static void Reset()
        {
            SoilWaterMm = 0f;
            LastHour = long.MinValue;
            WatchOn = false;
            s_Resting.Clear();
            s_Built = false;
            s_Dirty = false;
            LandslideKind.World = s_World;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Reset();
            if (s_Map != null)
            {
                s_Map.Changed -= OnGroundChanged;
                s_Map.WaterChanged -= OnGroundChanged;
            }

            s_Map = null;
            s_Layer = null;
            s_Hazard = null;
            s_Model = null;
            s_HasEm = false;
            s_Em = default;
            Revision = 0;
        }
    }

    /// <summary>
    /// Steps the landslides (issue #350, <see cref="LandslideSession"/>):
    /// once a game hour after the weather, the rain soaks in and the soaked
    /// slopes may go; before the disasters move on, so a slide started this
    /// hour creeps from now. Also hears the earthquakes.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(WeatherSystem))]
    [UpdateBefore(typeof(DisasterSystem))]
    public sealed partial class LandslideSystem : SystemBase
    {
        /// <summary>Lets tests stop it.</summary>
        public static bool Enabled = true;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            LandslideKind.World = LandslideSession.Instance;
            Earthquakes.Happened -= LandslideSession.OnQuake;
            Earthquakes.Happened += LandslideSession.OnQuake;
        }

        protected override void OnDestroy() => Earthquakes.Happened -= LandslideSession.OnQuake;

        protected override void OnUpdate()
        {
            CompleteDependency();
            LandslideSession.Attach(EntityManager);
            if (!Enabled || !MapSession.HasMap) return;
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            long hour = WeatherModel.HourNumber(clock.CalendarMs);
            if (LandslideSession.LastHour == long.MinValue || hour < LandslideSession.LastHour) LandslideSession.LastHour = hour;
            if (hour <= LandslideSession.LastHour) return;

            float rain = 0f;
            if (SystemAPI.TryGetSingleton(out WeatherNow now) && now.State.IsRaining) rain = now.State.PrecipitationRate;
            long from = Math.Max(LandslideSession.LastHour + 1, hour - LandslideSession.MaxCatchUpHours + 1);
            LandslideSession.LastHour = hour;
            for (long h = from; h <= hour; h++) LandslideSession.StepHour(h, rain, clock.WorldSeed);
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Enabled = true;
    }

    /// <summary>
    /// Landslides in saved games (issue #350): the rain soaked into the
    /// ground, the last hour stepped, whether the watch is out, and the
    /// slopes resting after they slid. The risk layer and the slopes are
    /// derived (rebuilt on loading); each slide's record is saved with the
    /// disasters. A save without it starts with dry ground and nothing resting.
    /// </summary>
    [SaveSection]
    public sealed class LandslideSaveSection : SaveSection
    {
        public override string Id => "disasters.landslides";
        public override int Version => 1;

        /// <summary>After the disasters (600) and their damage (610).</summary>
        public override int Order => 615;

        public override void Write(SaveWriter w) => LandslideSession.Write(w.Out);

        public override void Read(SaveReader r) => LandslideSession.Read(r.In);

        public override void ReadMissing(SaveReader r) => LandslideSession.Reset();
    }
}
