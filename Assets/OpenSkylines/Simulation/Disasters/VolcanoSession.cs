using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Air;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Simulation.Transport;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Disasters
{
    /// <summary>
    /// Volcanic eruptions in the open game (issue #354; docs/design/DISASTERS.md
    /// "Volcanic eruption"). The disaster scheduler starts them
    /// (<see cref="VolcanoKind"/>, where the map has a volcano: the summits of
    /// its volcanic geology, <see cref="VolcanoVents"/>); every game hour this
    /// steps each one (<see cref="VolcanoEruption.Step"/>) and does what it does:
    /// <list type="bullet">
    /// <item>the alert levels of the unrest, each a notice; at orange the city
    /// is warned (<see cref="DisasterScheduler.Warn"/>), which the evacuation
    /// hears; a VEI 3 or bigger sets off a volcanic earthquake as it erupts;</item>
    /// <item>the lava written into the terrain as it spreads
    /// (<see cref="Terraformer.Deposit"/>), and what it buries destroyed
    /// through the shared damage model (<see cref="DisasterDamage"/>, ground
    /// and fire): buildings, roads, lines; once over, the set lava becomes
    /// volcanic geology;</item>
    /// <item>the ash, falling downwind on the ground (the saved
    /// <see cref="VolcanicAsh.LayerName"/> number layer, washed and swept away
    /// over weeks) and into the air (the air pollution field); roofs under
    /// deep ash damaged or brought down;</item>
    /// <item>the airports ash shuts (<see cref="AirTraffic.Shut"/>): ash
    /// falling on them or lying on the runways, or the whole airspace while a
    /// VEI 3 or bigger erupts.</item>
    /// </list>
    /// Stepped by <see cref="VolcanoSystem"/>; the eruptions are saved with
    /// the disasters, the hour by <see cref="VolcanoSaveSection"/>. Main thread.
    /// </summary>
    public static class VolcanoSession
    {
        /// <summary>The site builder's name (<see cref="DisasterSite.RegisterBuilder"/>).</summary>
        public const string BuilderName = "volcano.vents";

        /// <summary>Most game hours stepped at once: a longer calendar jump runs the lava for this long only.</summary>
        public const int MaxHoursAtOnce = 24 * 7;

        /// <summary>Lava within this of what the terrain shows is left until it changes more, metres.</summary>
        public const float TerrainStepM = 0.25f;

        /// <summary>A set lava flow this thick becomes volcanic geology, metres.</summary>
        public const float GeologyFromM = 1f;

        static readonly HashSet<long> s_ShutAirports = new HashSet<long>();
        static TerrainMap s_Map;

        // The speed the ash lying on each road takes (issue #580), worked out from the saved ash layer: each hour stepped, and after a load.
        static readonly Dictionary<Entity, short> s_AshRoads = new Dictionary<Entity, short>();
        static bool s_AshRoadsDirty = true;

        /// <summary>Changes whenever the ash on the roads does (the traffic puts it on the lanes); not saved.</summary>
        public static uint AshRoadsRevision { get; private set; } = 1;

        /// <summary>The speed the ash on a road takes from its users, thousandths (0 when clear, <see cref="VolcanicAsh.RoadSpeedLossPermille"/>).</summary>
        public static int AshSpeedLossPermilleOf(Entity segment) =>
            s_AshRoads.Count > 0 && segment != Entity.Null && s_AshRoads.TryGetValue(segment, out short loss) ? loss : 0;

        /// <summary>The share of its water a surface intake at a point can still treat with the ash lying there, thousandths (<see cref="VolcanicAsh.IntakeOutputPermille"/>).</summary>
        public static int IntakeOutputPermilleAt(float x, float z) => VolcanicAsh.IntakeOutputPermille(AshAt(x, z));

        /// <summary>The calendar hour last stepped, long.MinValue before the first.</summary>
        public static long LastHour { get; set; } = long.MinValue;

        /// <summary>Whether an airport is shut by ash now (<see cref="AirTraffic.Shut"/>).</summary>
        public static bool IsAirportShut(long airfieldId) => s_ShutAirports.Count > 0 && s_ShutAirports.Contains(airfieldId);

        /// <summary>Airports shut by ash now.</summary>
        public static int ShutAirports => s_ShutAirports.Count;

        /// <summary>The volcano disasters going on, oldest first.</summary>
        public static IEnumerable<Disaster> Active()
        {
            DisasterScheduler s = DisasterSession.Scheduler;
            if (s == null) yield break;
            foreach (Disaster d in s.Active)
            {
                if (d.KindId == DisasterIds.Volcano && d.Data is VolcanoEruption) yield return d;
            }
        }

        /// <summary>Millimetres of volcanic ash on the ground at a point (0 with none).</summary>
        public static float AshAt(float x, float z)
        {
            NumberLayer layer = MapSession.HasMap ? MapSession.Current.NumberLayers.Get(VolcanicAsh.LayerName) : null;
            return layer == null ? 0f : layer.Sample(x, z);
        }

        /// <summary>Registers the <c>volcano</c> feature's builder (idempotent).</summary>
        public static void Register() => DisasterSite.RegisterBuilder(BuilderName, Vents);

        /// <summary>The map's volcanoes: the summits of its volcanic ground.</summary>
        static void Vents(DisasterSite site)
        {
            TerrainMap map = MapSession.Current;
            if (map == null) return;
            GeologyModel geology = GeologyLayer.ModelFor(map);
            if (geology == null) return;
            foreach (DisasterSpot spot in VolcanoVents.Find(site.MinX, site.MinZ, site.MaxX, site.MaxZ,
                         (x, z) => geology.UnitAt(x, z) == GeologyUnit.Volcanic, (x, z) => map.HeightAt(new float2(x, z))))
            {
                site.Add(DisasterFeatures.Volcano, spot);
            }
        }

        /// <summary>Starts afresh when another map opened (a new game); a loaded game's section has set the hour already.</summary>
        static void FollowMap()
        {
            TerrainMap map = MapSession.HasMap ? MapSession.Current : null;
            if (map != s_Map)
            {
                Reset();
                s_Map = map;
            }
        }

        /// <summary>One step of the simulation: on each new calendar hour, the eruptions' hours since the last.</summary>
        internal static void Step(EntityManager em, in SimClock clock, in AirWeather weather)
        {
            FollowMap();
            TerrainMap map = MapSession.Current;
            DisasterScheduler scheduler = DisasterSession.Scheduler;
            if (map == null || scheduler == null) return;

            long now = clock.CalendarMs;
            if (s_RecheckAirports)
            {
                // A version 1 save: the airports shut as the hour last stepped left them, without a second notice (issue #536).
                s_RecheckAirports = false;
                bool erupting = false;
                foreach (Disaster _ in Active()) erupting = true;
                UpdateAirports(map, now, erupting, notify: false);
            }

            // A game just loaded (or a new map): the ash on the roads from the saved layer, as the hour last stepped left it.
            if (s_AshRoadsDirty) UpdateAshRoads(em, map.NumberLayers.Get(VolcanicAsh.LayerName));

            long hour = FloorDiv(now, GameCalendar.MsPerHour);
            if (LastHour == long.MinValue || hour < LastHour)
            {
                LastHour = hour;
                return;
            }

            if (hour == LastHour) return;
            int hours = (int)Math.Min(MaxHoursAtOnce, hour - LastHour);
            LastHour = hour;

            NumberLayer deposit = map.NumberLayers.Get(VolcanicAsh.LayerName);
            bool rain = weather.Precipitation >= AirPollution.RainFrom;

            // The ash already down is washed, blown and swept away.
            if (deposit != null && !deposit.IsEmpty)
            {
                float keep = rain ? VolcanicAsh.KeepPerRainyHour : VolcanicAsh.KeepPerHour;
                float k = 1f;
                for (int h = 0; h < hours; h++) k *= keep;

                // What goes weathers into the soil: the crops feel it later (issue #580).
                SoilFertility.WeatherAsh(deposit, SoilFertility.AshBoost(map.NumberLayers), 1f - k);
                deposit.Decay(k);
            }

            // The ash's boost to the soil fades over decades, a day at a time.
            long daysCrossed = FloorDiv(hour, 24) - FloorDiv(hour - hours, 24);
            NumberLayer boost = SoilFertility.ExistingAshBoost(map.NumberLayers);
            if (daysCrossed > 0 && boost != null && !boost.IsEmpty)
            {
                float keepBoost = 1f;
                for (long day = 0; day < Math.Min(daysCrossed, 366L); day++) keepBoost *= SoilFertility.AshBoostDailyKeep;
                boost.Decay(keepBoost);
            }

            bool any = false;
            foreach (Disaster d in new List<Disaster>(Active()))
            {
                any = true;
                StepEruption(em, scheduler, map, d, (VolcanoEruption)d.Data, now, hours, weather);
            }

            // Eruptions over: the last of their lava into the terrain and the geology, then the grid goes.
            foreach (Disaster d in scheduler.History)
            {
                if (d.KindId != DisasterIds.Volcano || !(d.Data is VolcanoEruption e) || e.Lava == null) continue;
                ApplyLava(map, e.Lava);
                PaintGeology(map, e.Lava);
                e.Lava = null;
            }

            UpdateAirports(map, now, any);

            // What the ash lying on the ground does this hour (issue #580): the roads slowed, the crops spoilt.
            deposit = map.NumberLayers.Get(VolcanicAsh.LayerName);
            UpdateAshRoads(em, deposit);
            SpoilCrops(deposit, hours);
        }

        // ------------------------------------------------------------------ ash on the ground (issue #580)

        /// <summary>
        /// The ash on the roads worked out now if a load (or a new map) left it to do: the traffic asks
        /// before it reads <see cref="AshSpeedLossPermilleOf"/> (it steps before the eruptions in a
        /// tick), so a game restored from a snapshot slows its lanes from its first tick on as the
        /// running game did (#580, SnapshotDeterminismTests).
        /// </summary>
        public static void RefreshAshRoads(EntityManager em)
        {
            if (!s_AshRoadsDirty)
            {
                return;
            }

            TerrainMap map = MapSession.HasMap ? MapSession.Current : null;
            if (map == null || map != s_Map)
            {
                return; // another map: the eruptions' own step starts afresh first
            }

            UpdateAshRoads(em, map.NumberLayers.Get(VolcanicAsh.LayerName));
        }

        /// <summary>The speed the ash takes on every road, from the ash at its middle; the revision moves when any changed.</summary>
        static void UpdateAshRoads(EntityManager em, NumberLayer deposit)
        {
            s_AshRoadsDirty = false;
            bool none = deposit == null || deposit.IsEmpty;
            if (none && s_AshRoads.Count == 0) return;
            var next = new Dictionary<Entity, short>();
            if (!none)
            {
                using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<Core.Roads.RoadSegment>());
                using Unity.Collections.NativeArray<Entity> entities = q.ToEntityArray(Unity.Collections.Allocator.Temp);
                using Unity.Collections.NativeArray<Core.Roads.RoadSegment> segments = q.ToComponentDataArray<Core.Roads.RoadSegment>(Unity.Collections.Allocator.Temp);
                for (int i = 0; i < entities.Length; i++)
                {
                    float3 mid = segments[i].Curve.Position(0.5f);
                    int loss = VolcanicAsh.RoadSpeedLossPermille(deposit.Sample(mid.x, mid.z));
                    if (loss > 0) next[entities[i]] = (short)loss;
                }
            }

            bool changed = next.Count != s_AshRoads.Count;
            if (!changed)
            {
                foreach (KeyValuePair<Entity, short> p in next)
                {
                    if (!s_AshRoads.TryGetValue(p.Key, out short was) || was != p.Value)
                    {
                        changed = true;
                        break;
                    }
                }
            }

            if (!changed) return;
            s_AshRoads.Clear();
            foreach (KeyValuePair<Entity, short> p in next) s_AshRoads[p.Key] = p.Value;
            AshRoadsRevision++;
        }

        /// <summary>The crops under the ash lose condition for each hour it lies on them (<see cref="VolcanicAsh.CropLossPermillePerHour"/>).</summary>
        static void SpoilCrops(NumberLayer deposit, int hours)
        {
            if (deposit == null || deposit.IsEmpty || hours <= 0) return;
            Core.Farming.FarmFields fields = Zoning.FarmingSession.Current;
            if (fields == null || fields.Count == 0) return;
            fields.Spoil(f => (int)Math.Min(1000L, (long)VolcanicAsh.CropLossPermillePerHour(deposit.Sample(f.X, f.Z)) * hours));
        }

        static void StepEruption(EntityManager em, DisasterScheduler scheduler, TerrainMap map, Disaster d, VolcanoEruption e, long now, int hours, in AirWeather weather)
        {
            e.Retime(d.ImpactMs, d.AftermathMs);
            e.WindFrom = weather.WindFrom;
            e.WindSpeed = weather.WindSpeed;
            bool wasErupting = e.Erupting;
            e.Step(now, (long)hours * GameCalendar.MsPerHour, (x, z) => map.HeightAt(new float2(x, z)));

            foreach (VolcanoEvent ev in e.TakeEvents())
            {
                Notify(d, e, ev);
                if (ev.Kind == VolcanoEventKind.AlertRaised && ev.Alert >= VolcanoAlert.Watch) scheduler.Warn(d, now);
                if (ev.Kind == VolcanoEventKind.EruptionBegan)
                {
                    scheduler.Warn(d, now);
                    if (e.Vei >= 3) VolcanicQuake(scheduler, d, e, now);
                }
            }

            // Ash: each hour's fall, on the ground and in the air.
            if (wasErupting || e.Erupting)
            {
                NumberLayer deposit = VolcanicAsh.Layer(map.NumberLayers);
                NumberLayer air = AirPollution.Layer(map.NumberLayers);
                int ashHours = Math.Min(hours, 24);
                for (int h = ashHours - 1; h >= 0; h--)
                {
                    float strength = e.StrengthAt(now - h * GameCalendar.MsPerHour);
                    if (strength > 0f) e.AshM3 += VolcanicAsh.Fall(deposit, h == 0 ? air : null, e.VentX, e.VentZ, e.Vei, strength, e.WindFrom, e.WindSpeed);
                }

                DamageRoofs(em, scheduler, d, e, deposit, now);
            }

            if (e.Lava != null)
            {
                ApplyLava(map, e.Lava);
                Bury(em, scheduler, d, e, now);
            }

            ReportDamage(d, e, now);
        }

        /// <summary>A volcanic earthquake as a big eruption begins (Mount St Helens 1980: magnitude 5.1), chained to it.</summary>
        static void VolcanicQuake(DisasterScheduler scheduler, Disaster d, VolcanoEruption e, long now)
        {
            if (scheduler.Registry.Get(DisasterIds.Earthquake) == null) return;
            double magnitude = 4.6 + 0.3 * (e.Vei - 3);
            double severity = SeismicHazard.SeverityOf(EarthquakeRules.InForce, magnitude);
            scheduler.StartChained(d, DisasterIds.Earthquake, severity, new DisasterPlace(e.VentX, e.VentZ), now);
        }

        // ------------------------------------------------------------------ lava

        /// <summary>Writes into the terrain what lava changed since it last did (by more than <see cref="TerrainStepM"/>).</summary>
        static void ApplyLava(TerrainMap map, LavaField lava)
        {
            if (lava.MaxI < lava.MinI) return;
            int i0 = Math.Max(0, lava.MinI), j0 = Math.Max(0, lava.MinJ), i1 = lava.MaxI, j1 = lava.MaxJ;
            bool any = false;
            for (int j = j0; j <= j1 && !any; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    if (Math.Abs(lava.ThicknessOf(i, j) - lava.AppliedOf(i, j)) >= TerrainStepM)
                    {
                        any = true;
                        break;
                    }
                }
            }

            if (!any) return;
            int w = i1 - i0 + 1;
            var change = new float[w * (j1 - j0 + 1)];
            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    float diff = lava.ThicknessOf(i, j) - lava.AppliedOf(i, j);
                    if (Math.Abs(diff) < TerrainStepM) continue;
                    change[(j - j0) * w + (i - i0)] = diff;
                }
            }

            var area = new float4(lava.OriginX + i0 * LavaField.CellM, lava.OriginZ + j0 * LavaField.CellM,
                lava.OriginX + (i1 + 1) * LavaField.CellM, lava.OriginZ + (j1 + 1) * LavaField.CellM);
            Terraformer.Deposit(map, area, p =>
            {
                if (!lava.CellOf(p.x, p.y, out int i, out int j) || i < i0 || j < j0 || i > i1 || j > j1) return 0f;
                return change[(j - j0) * w + (i - i0)];
            });

            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    float c = change[(j - j0) * w + (i - i0)];
                    if (c != 0f) lava.SetApplied(i, j, lava.AppliedOf(i, j) + c);
                }
            }
        }

        /// <summary>Everything on cells the lava buried since the last step is destroyed: buildings, roads, lines.</summary>
        static void Bury(EntityManager em, DisasterScheduler scheduler, Disaster d, VolcanoEruption e, long now)
        {
            List<int> cells = e.Lava.TakeNewlyBuried();
            if (cells.Count == 0) return;
            var buried = new HashSet<int>(cells);
            LavaField lava = e.Lava;
            int minI = int.MaxValue, minJ = int.MaxValue, maxI = int.MinValue, maxJ = int.MinValue;
            foreach (int k in cells)
            {
                int i = k % LavaField.Size, j = k / LavaField.Size;
                minI = Math.Min(minI, i);
                minJ = Math.Min(minJ, j);
                maxI = Math.Max(maxI, i);
                maxJ = Math.Max(maxJ, j);
            }

            DamageSummary summary = DisasterDamage.Where(em,
                (x, z) => lava.CellOf(x, z, out int i, out int j) && buried.Contains(j * LavaField.Size + i) ? 1000 : 0,
                DisasterHazard.Ground | DisasterHazard.Fire, d.Id, DamageTargets.All,
                lava.OriginX + minI * LavaField.CellM, lava.OriginZ + minJ * LavaField.CellM,
                lava.OriginX + (maxI + 1) * LavaField.CellM, lava.OriginZ + (maxJ + 1) * LavaField.CellM);
            int hit = summary.Buildings + summary.Services;
            e.BuildingsBuried += hit;
            e.UnreportedBuried += hit;
            if (!summary.Toll.IsZero) scheduler.Report(d, summary.Toll, now);
            BlockRoads(em, lava, buried);
        }

        /// <summary>
        /// Roads the lava buried (at their middle) are closed until it has set
        /// and cooled enough to be built over (<see cref="VolcanicAsh.LavaRoadClosedDays"/>,
        /// issue #580), whatever the damage model's repair says; in
        /// persistent-id order.
        /// </summary>
        static void BlockRoads(EntityManager em, LavaField lava, HashSet<int> buried)
        {
            var hit = new List<(ulong id, Entity e)>();
            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<Core.Roads.RoadSegment>(), ComponentType.ReadOnly<PersistentId>()))
            {
                using Unity.Collections.NativeArray<Entity> entities = q.ToEntityArray(Unity.Collections.Allocator.Temp);
                using Unity.Collections.NativeArray<Core.Roads.RoadSegment> segments = q.ToComponentDataArray<Core.Roads.RoadSegment>(Unity.Collections.Allocator.Temp);
                using Unity.Collections.NativeArray<PersistentId> ids = q.ToComponentDataArray<PersistentId>(Unity.Collections.Allocator.Temp);
                for (int k = 0; k < entities.Length; k++)
                {
                    float3 mid = segments[k].Curve.Position(0.5f);
                    if (lava.CellOf(mid.x, mid.z, out int i, out int j) && buried.Contains(j * LavaField.Size + i)) hit.Add((ids[k].Value, entities[k]));
                }
            }

            hit.Sort((a, b) => a.id.CompareTo(b.id));
            foreach ((ulong id, Entity seg) in hit) RoadBlocks.Block(em, seg, VolcanicAsh.LavaRoadClosedDays);
        }

        /// <summary>Set lava thick enough becomes volcanic ground (the geology layer's overrides).</summary>
        static void PaintGeology(TerrainMap map, LavaField lava)
        {
            if (lava.MaxI < lava.MinI) return;
            CategoryLayer geology = map.Geology;
            if (geology == null) return;
            int painted = 0;
            float radius = LavaField.CellM * 0.71f;
            for (int j = Math.Max(0, lava.MinJ); j <= lava.MaxJ; j++)
            {
                for (int i = Math.Max(0, lava.MinI); i <= lava.MaxI; i++)
                {
                    if (lava.ThicknessOf(i, j) < GeologyFromM) continue;
                    painted += GeologyPainting.Paint(geology, new float2(lava.CentreX(i), lava.CentreZ(j)), radius, GeologyUnit.Volcanic);
                }
            }

            if (painted > 0) GroundwaterSession.GeologyChanged();
        }

        // ------------------------------------------------------------------ ash

        /// <summary>Roofs under deep ash: damaged past <see cref="VolcanicAsh.RoofDamageMm"/>, brought down past <see cref="VolcanicAsh.RoofCollapseMm"/>; each level once.</summary>
        static void DamageRoofs(EntityManager em, DisasterScheduler scheduler, Disaster d, VolcanoEruption e, NumberLayer deposit, long now)
        {
            if (deposit == null || deposit.IsEmpty) return;
            deposit.Range(out _, out float deepest);
            if (deepest < VolcanicAsh.RoofDamageMm) return;
            int damaged = 0, collapsed = 0;
            DamageSummary summary = DisasterDamage.Where(em, (x, z) =>
            {
                int level = VolcanicAsh.RoofDamage(deposit.Sample(x, z));
                if (level <= 0) return 0;
                ulong key = ((ulong)math.asuint(x) << 32) | math.asuint(z);
                if (e.AshHits.TryGetValue(key, out int had) && had >= level) return 0;
                e.AshHits[key] = level;
                if (level >= 1000) collapsed++;
                else damaged++;
                return level;
            }, DisasterHazard.Ash, d.Id, DamageTargets.Buildings | DamageTargets.Services);
            e.RoofsCollapsed += collapsed;
            e.RoofsDamaged += damaged;
            e.UnreportedRoofs += collapsed + damaged;
            if (!summary.Toll.IsZero) scheduler.Report(d, summary.Toll, now);
        }

        /// <summary>Shuts the airports ash reaches, opens those it has left; a notice when that changes.</summary>
        static void UpdateAirports(TerrainMap map, long now, bool anyEruption, bool notify = true)
        {
            int before = s_ShutAirports.Count;
            s_ShutAirports.Clear();
            NumberLayer deposit = map.NumberLayers.Get(VolcanicAsh.LayerName);
            if (anyEruption || (deposit != null && !deposit.IsEmpty))
            {
                foreach (Airfield f in AirTrafficSession.Airfields)
                {
                    if (f == null || f.Runways.Count == 0) continue;
                    Runway r = f.Runways[f.LongestRunway];
                    float x = (float)((r.X0 + r.X1) * 0.5), z = (float)((r.Z0 + r.Z1) * 0.5);
                    float onRunway = deposit == null ? 0f : deposit.Sample(x, z);
                    float falling = 0f;
                    bool airspace = false;
                    foreach (Disaster d in Active())
                    {
                        var e = (VolcanoEruption)d.Data;
                        falling = Math.Max(falling, e.AshFallingAt(x, z, now));
                        airspace |= e.Erupting && VolcanoScale.ClosesAirspace(e.Vei);
                    }

                    if (VolcanicAsh.AirportShut(falling, onRunway, airspace)) s_ShutAirports.Add(f.Id);
                }
            }

            int after = s_ShutAirports.Count;
            if (!notify) return;
            if (before == 0 && after > 0)
            {
                NotificationFeed.Post(now, NotificationArea.Environment, Importance.Warning, Translations.T("Airports shut by ash"),
                    Translations.T("Volcanic ash in the air and on the runways: {0} airports are shut until it clears. No planes land or take off.", DisplayUnits.Count(after)));
            }
            else if (before > 0 && after == 0)
            {
                NotificationFeed.Post(now, NotificationArea.Environment, Importance.Info, Translations.T("Airports open again"),
                    Translations.T("The ash has cleared and the airports are open again."));
            }
        }

        // ------------------------------------------------------------------ notices

        static void Notify(Disaster d, VolcanoEruption e, in VolcanoEvent ev)
        {
            var where = new float3(e.VentX, 0f, e.VentZ);
            string zone = DisplayUnits.Length(e.EvacuationRadiusM);
            switch (ev.Kind)
            {
                case VolcanoEventKind.AlertRaised when ev.Alert == VolcanoAlert.Advisory:
                    NotificationFeed.Post(ev.AtMs, NotificationArea.Environment, Importance.Warning, Translations.T("Volcano unrest: alert yellow"),
                        Translations.T("The volcano observatory reports unrest under the volcano: swarms of small earthquakes, the ground swelling, gas. It may erupt."), where,
                        alert: AlertKind.DisasterWarning);
                    break;
                case VolcanoEventKind.AlertRaised when ev.Alert == VolcanoAlert.Watch:
                    NotificationFeed.Post(ev.AtMs, NotificationArea.Environment, Importance.Critical, Translations.T("Volcano alert orange"),
                        Translations.T("The unrest is growing: an eruption is likely within days. Get ready to evacuate everyone within {0} of the vent.", zone), where,
                        alert: AlertKind.DisasterWarning);
                    break;
                case VolcanoEventKind.AlertRaised:
                    NotificationFeed.Post(ev.AtMs, NotificationArea.Environment, Importance.Critical, Translations.T("Volcano alert red"),
                        Translations.T("An eruption is about to begin. Evacuate everyone within {0} of the vent now.", zone), where,
                        alert: AlertKind.DisasterWarning);
                    break;
                case VolcanoEventKind.EruptionBegan:
                    NotificationFeed.Post(ev.AtMs, NotificationArea.Environment, Importance.Critical, Translations.T("Volcanic eruption"),
                        Translations.T("The volcano is erupting (VEI {0}): lava is pouring out and an ash column is rising {1} high. Keep everyone out of {2} round the vent; ash will fall downwind.",
                            e.Vei, DisplayUnits.Height(VolcanoScale.ColumnKm(e.Vei) * 1000), zone), where);
                    break;
                case VolcanoEventKind.Waning:
                    NotificationFeed.Post(ev.AtMs, NotificationArea.Environment, Importance.Info, Translations.T("Eruption waning"),
                        Translations.T("The eruption is slowing down: less lava and less ash."), where);
                    break;
                case VolcanoEventKind.EruptionEnded:
                    NotificationFeed.Post(ev.AtMs, NotificationArea.Environment, Importance.Info, Translations.T("Eruption over"),
                        Translations.T("The volcano has stopped erupting. Its lava covers {0} and will take weeks to cool; the ash is being cleared.",
                            DisplayUnits.Area(e.Lava?.CoveredM2 ?? 0)), where);
                    break;
            }
        }

        /// <summary>What lava and ash destroyed, in one notice a day at most.</summary>
        static void ReportDamage(Disaster d, VolcanoEruption e, long now)
        {
            if (e.UnreportedBuried == 0 && e.UnreportedRoofs == 0) return;
            if (e.LastDamageNoticeMs != long.MinValue && now - e.LastDamageNoticeMs < DisasterTime.Day) return;
            NotificationFeed.Post(now, NotificationArea.Environment, Importance.Critical, Translations.T("Lava and ash damage"),
                Translations.T("Since the last report lava has buried {0} buildings and ash has damaged or brought down {1} roofs.",
                    DisplayUnits.Count(e.UnreportedBuried), DisplayUnits.Count(e.UnreportedRoofs)), new float3(e.VentX, 0f, e.VentZ));
            e.UnreportedBuried = e.UnreportedRoofs = 0;
            e.LastDamageNoticeMs = now;
        }

        static long FloorDiv(long a, long b) => a >= 0 ? a / b : -((-a + b - 1) / b);

        // ------------------------------------------------------------------ saving

        /// <summary>The save layout (<see cref="VolcanoSaveSection"/>): 2 adds the airports shut by ash (issue #536).</summary>
        public const int SaveVersion = 2;

        /// <summary>Most airports a save may name as shut.</summary>
        const int MaxSavedAirports = 65_536;

        /// <summary>Set by reading a version 1 save, which did not say which airports were shut: the next step works them out again, posting nothing.</summary>
        static bool s_RecheckAirports;

        /// <summary>The last hour stepped, then (version 2) the airports shut by ash, by id in id order.</summary>
        public static void Write(System.IO.BinaryWriter w)
        {
            w.Write(LastHour);
            var shut = new List<long>(s_ShutAirports);
            shut.Sort();
            w.Write(shut.Count);
            foreach (long id in shut) w.Write(id);
        }

        public static void Read(System.IO.BinaryReader r, int version = SaveVersion)
        {
            Reset();
            s_Map = MapSession.HasMap ? MapSession.Current : null;
            LastHour = r.ReadInt64();
            if (version < 2)
            {
                // Which airports were shut was not saved: work it out at the next step, as the game would have kept them.
                s_RecheckAirports = true;
                return;
            }

            int count = r.ReadInt32();
            if (count < 0 || count > MaxSavedAirports) throw new System.IO.InvalidDataException("The airports shut by volcanic ash are damaged.");
            for (int i = 0; i < count; i++) s_ShutAirports.Add(r.ReadInt64());
        }

        /// <summary>Not yet stepped, no airport shut (a new game, a save without the section, tests).</summary>
        public static void Reset()
        {
            LastHour = long.MinValue;
            s_ShutAirports.Clear();
            s_RecheckAirports = false;
            s_Map = null;
            s_AshRoads.Clear();
            s_AshRoadsDirty = true;
            AshRoadsRevision++;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }

    /// <summary>
    /// Steps the eruptions (<see cref="VolcanoSession"/>) once a game hour,
    /// after the disasters' own step (which moves their phases on) and after
    /// the air (so the ash of the hour stands in the field until the next).
    /// Hooks the airports' closing into the planes (<see cref="AirTraffic.Shut"/>).
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(DisasterSystem))]
    [UpdateAfter(typeof(Air.AirPollutionSystem))]
    public sealed partial class VolcanoSystem : SystemBase
    {
        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            VolcanoSession.Register();
            AirTrafficSession.Traffic.Shut = VolcanoSession.IsAirportShut;
        }

        protected override void OnDestroy()
        {
            if (AirTrafficSession.Traffic.Shut == (Func<long, bool>)VolcanoSession.IsAirportShut) AirTrafficSession.Traffic.Shut = null;
            VolcanoSession.Reset();
        }

        protected override void OnUpdate()
        {
            CompleteDependency();
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            AirWeather weather = SystemAPI.TryGetSingleton(out WeatherNow now) ? AirWeather.Of(now.State) : AirWeather.Default;
            VolcanoSession.Step(EntityManager, clock, weather);
        }
    }

    /// <summary>
    /// The volcanoes' hour (<c>disasters.volcano</c>, issue #354): the last
    /// calendar hour the eruptions were stepped and (version 2, issue #536)
    /// the airports shut by ash. The eruptions themselves are
    /// saved with the disasters (<see cref="DisasterSaveSection"/>), the ash
    /// with the map's number layers, the lava in the terrain. A save without
    /// it starts counting at the next hour; a version 1 save works out the
    /// airports shut at its first step, posting nothing.
    /// </summary>
    [SaveSection]
    public sealed class VolcanoSaveSection : SaveSection
    {
        public override string Id => "disasters.volcano";
        public override int Version => VolcanoSession.SaveVersion;

        /// <summary>After the disasters (600).</summary>
        public override int Order => 601;

        public override void Write(SaveWriter w) => VolcanoSession.Write(w.Out);

        public override void Read(SaveReader r) => VolcanoSession.Read(r.In, r.Version);

        public override void ReadMissing(SaveReader r) => VolcanoSession.Reset();
    }
}
