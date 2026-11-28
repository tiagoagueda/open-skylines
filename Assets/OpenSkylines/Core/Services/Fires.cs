using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Services
{
    /// <summary>
    /// What fire has done to a building, for whoever draws or reports it
    /// (issue #288; the <c>fire</c> degradation of docs/ASSETS.md, issue #389).
    /// </summary>
    public enum FireState : byte
    {
        /// <summary>No fire, or only smoke damage long repaired.</summary>
        None = 0,

        /// <summary>On fire now: smoke and flames.</summary>
        Burning = 1,

        /// <summary>The fire is out and the building stands, scorched, until it is renovated.</summary>
        Damaged = 2,

        /// <summary>Lost to the fire: a burnt-out shell, abandoned until it is rebuilt or replaced.</summary>
        BurntOut = 3,
    }

    /// <summary>What decides how likely a building is to catch fire (<see cref="FireRules.DailyRiskPerMillion"/>).</summary>
    public struct FireRiskCase
    {
        /// <summary>State of repair, thousandths (<c>BuildingCondition</c>, issue #269); 1000 as new.</summary>
        public int ConditionPermille;

        /// <summary>Empty and left to rot.</summary>
        public bool Abandoned;

        /// <summary>Floors above ground.</summary>
        public int Floors;

        /// <summary>Floor area by use, square metres.</summary>
        public float HousingArea;
        public float ShopsArea;
        public float OfficesArea;
        public float IndustryArea;
        public float FarmingArea;

        /// <summary>Fire-service cover at the place, 0 to 100: the <c>fire</c> effect of the stations serving it (inspections and prevention).</summary>
        public int Cover;
    }

    /// <summary>
    /// Building fires, pure arithmetic (issue #288, docs/design/SERVICES.md
    /// "Fire"). A building's risk a day comes from its use, its height, its
    /// state of repair and the fire stations' prevention; a fire grows over
    /// minutes of the movement clock, damages the building as it burns,
    /// spreads to close neighbours while it is fierce, and goes out when a
    /// fire engine has fought it, or burns out once the building is lost.
    /// </summary>
    public static class FireRules
    {
        /// <summary>The service category whose vehicles answer fires.</summary>
        public const string Category = "fire";

        /// <summary>The handler key of a building fire's call.</summary>
        public const string Kind = "fire.building";

        /// <summary>The service effect that is fire prevention (0 to 100 points).</summary>
        public const string Effect = "fire";

        /// <summary>Millionths: the amounts below are kept to the millionth so a second's growth is never rounded away.</summary>
        public const int Whole = 1_000_000;

        /// <summary>
        /// Chance a day, per million, that a housing building as new, of two
        /// floors and with no fire service, catches fire: about 1 % a year.
        /// </summary>
        public const int BaseRiskPerMillionPerDay = 30;

        /// <summary>Risk of each use against housing, per cent (kitchens and heaters are the baseline).</summary>
        public const int ShopsRiskPercent = 130;
        public const int OfficesRiskPercent = 80;
        public const int IndustryRiskPercent = 250;
        public const int FarmingRiskPercent = 150;

        /// <summary>Extra risk per floor above two, per cent, up to <see cref="MaxHeightRiskPercent"/>.</summary>
        public const int HeightRiskPercentPerFloor = 8;
        public const int MaxHeightRiskPercent = 100;

        /// <summary>Extra risk at the very bottom of repair, per cent (straight from as new): old wiring, no upkeep.</summary>
        public const int DisrepairRiskPercent = 200;

        /// <summary>Extra risk while abandoned, per cent: squatters, vandals, nobody to notice.</summary>
        public const int AbandonedRiskPercent = 50;

        /// <summary>Share of the risk full fire-service cover prevents, per cent.</summary>
        public const int CoverCutsPercent = 50;

        /// <summary>A fire's strength when it is noticed, millionths.</summary>
        public const int StartIntensity = 100_000;

        /// <summary>Seconds an unfought fire takes to grow from nothing to its full strength.</summary>
        public const int GrowSeconds = 300;

        /// <summary>Seconds a fire at full strength takes to destroy a building.</summary>
        public const int DestroySeconds = 600;

        /// <summary>A fire spreads only from this strength, millionths, and not while it is being fought.</summary>
        public const int SpreadFromIntensity = 600_000;

        /// <summary>How often a fierce fire may spread, seconds.</summary>
        public const int SpreadCheckSeconds = 30;

        /// <summary>Widest gap, metres, a fire jumps between buildings.</summary>
        public const float SpreadGapMetres = 12f;

        /// <summary>Chance a check, out of 10 000, that a fire at full strength catches a neighbour wall to wall.</summary>
        public const int SpreadChancePer10000 = 150;

        /// <summary>Most extra spreading chance the fire spread risk adds (<see cref="FireSite.SpreadExtraPercent"/>), per cent.</summary>
        public const int MaxSpreadExtraPercent = 100;

        /// <summary>Seconds a lost building burns on, unfought, before it burns out.</summary>
        public const int BurnOutSeconds = 900;

        /// <summary>
        /// Seconds after the alarm that the neighbouring towns' brigade gets
        /// there when the city has no fire engine (or none free for this long).
        /// </summary>
        public const int RegionalResponseSeconds = 900;

        /// <summary>Seconds fighting a fire takes, at least and at most (<see cref="FightSeconds"/>).</summary>
        public const int MinFightSeconds = 120;
        public const int MaxFightSeconds = 900;

        /// <summary>Damage below this, thousandths, leaves no mark once out.</summary>
        public const int ScarFromPermille = 50;

        /// <summary>Chance a day, per million, that a building catches fire.</summary>
        public static int DailyRiskPerMillion(in FireRiskCase c)
        {
            double total = Math.Max(0, c.HousingArea) + Math.Max(0, c.ShopsArea) + Math.Max(0, c.OfficesArea) + Math.Max(0, c.IndustryArea) + Math.Max(0, c.FarmingArea);
            long usePercent = 100;
            if (total > 0)
            {
                double weighted = Math.Max(0, c.HousingArea) * 100 + Math.Max(0, c.ShopsArea) * ShopsRiskPercent + Math.Max(0, c.OfficesArea) * OfficesRiskPercent
                    + Math.Max(0, c.IndustryArea) * IndustryRiskPercent + Math.Max(0, c.FarmingArea) * FarmingRiskPercent;
                usePercent = (long)Math.Round(weighted / total);
            }

            long heightPercent = 100 + Math.Min(MaxHeightRiskPercent, Math.Max(0, c.Floors - 2) * HeightRiskPercentPerFloor);
            int condition = Clamp(c.ConditionPermille, 0, 1000);
            long repairPercent = 100 + (long)DisrepairRiskPercent * (1000 - condition) / 1000 + (c.Abandoned ? AbandonedRiskPercent : 0);
            long coverPercent = 100 - (long)CoverCutsPercent * Clamp(c.Cover, 0, 100) / 100;
            long risk = (long)BaseRiskPerMillionPerDay * usePercent / 100 * heightPercent / 100 * repairPercent / 100 * coverPercent / 100;
            return (int)Math.Min(Whole, risk);
        }

        /// <summary>Seconds an engine crew takes to put out a fire in a building of this floor area.</summary>
        public static int FightSeconds(float floorArea) =>
            Clamp(MinFightSeconds + (int)(Math.Max(0f, floorArea) / 20f), MinFightSeconds, MaxFightSeconds);

        /// <summary>A building's state of repair after a fire did this much damage, thousandths.</summary>
        public static int ConditionAfter(int conditionPermille, int damagePermille) =>
            Math.Max(0, Clamp(conditionPermille, 0, 1000) - Clamp(damagePermille, 0, 1000));

        /// <summary>A deterministic number in [0, <see cref="Whole"/>) for a stream, a period and a key (a building).</summary>
        public static int Roll(uint seed, uint stream, long period, ulong key)
        {
            ulong x = seed * 0x9E3779B97F4A7C15UL ^ stream * 0xC2B2AE3D27D4EB4FUL ^ (ulong)period * 0x165667B19E3779F9UL ^ key * 0xD6E8FEB86659FD93UL;
            x ^= x >> 30;
            x *= 0xBF58476D1CE4E5B9UL;
            x ^= x >> 27;
            x *= 0x94D049BB133111EBUL;
            x ^= x >> 31;
            return (int)(x % Whole);
        }

        static int Clamp(int v, int min, int max) => v < min ? min : v > max ? max : v;
    }

    /// <summary>A building that can catch fire, for spreading (<see cref="CityFires.Step"/>).</summary>
    public struct FireSite
    {
        /// <summary>The building's persistent id.</summary>
        public ulong Id;

        /// <summary>Its centre, map metres, and a radius for its footprint.</summary>
        public float X;
        public float Z;
        public float Radius;

        /// <summary>Seconds a crew takes to fight a fire in it (<see cref="FireRules.FightSeconds"/>).</summary>
        public int FightSeconds;

        /// <summary>
        /// Extra chance, per cent, that a fire next door catches it, from the
        /// fire spread risk where it stands (issue #125:
        /// <c>Terrain.Layers.FireRisk.SpreadExtraPercent</c>; dense blocks and
        /// greenery carry fire). 0: none (100 doubles the chance).
        /// </summary>
        public int SpreadExtraPercent;
    }

    /// <summary>What happened to a fire in a step.</summary>
    public enum FireEventKind : byte
    {
        /// <summary>A neighbour caught fire from it (<see cref="FireEvent.From"/>).</summary>
        Spread = 0,

        /// <summary>The building is lost: it will be a burnt-out shell.</summary>
        Lost = 1,

        /// <summary>The fire is out (<see cref="FireEvent.DamagePermille"/>, <see cref="FireEvent.Lost"/>).</summary>
        Out = 2,
    }

    public struct FireEvent
    {
        public FireEventKind Kind;
        public ulong Building;

        /// <summary>For <see cref="FireEventKind.Spread"/>: the building it came from.</summary>
        public ulong From;

        /// <summary>For <see cref="FireEventKind.Out"/>: the damage done, thousandths, and whether the building was lost.</summary>
        public int DamagePermille;
        public bool Lost;
    }

    /// <summary>One fire burning in a building. Read only outside <see cref="CityFires"/>.</summary>
    public sealed class BuildingFireRecord
    {
        /// <summary>The building's persistent id.</summary>
        public ulong Building { get; internal set; }
        public float X { get; internal set; }
        public float Z { get; internal set; }

        /// <summary>Movement-clock tick it broke out.</summary>
        public ulong StartTick { get; internal set; }

        /// <summary>Strength and damage so far, millionths (<see cref="FireRules.Whole"/>).</summary>
        public int Intensity { get; internal set; }
        public int Damage { get; internal set; }

        /// <summary>Seconds a crew needs to put it out.</summary>
        public int FightSeconds { get; internal set; }

        /// <summary>The fire engine's call (<see cref="ServiceDispatcher"/>), or 0.</summary>
        public long Job { get; internal set; }

        /// <summary>When the neighbouring towns' brigade gets there (no engine of the city's), or 0.</summary>
        public ulong RegionalTick { get; internal set; }

        /// <summary>Fought from and until these ticks (0 while not fought), from the strength it had then.</summary>
        public ulong FoughtFrom { get; internal set; }
        public ulong FoughtUntil { get; internal set; }
        public int FoughtIntensity { get; internal set; }

        /// <summary>The building is lost (damage reached the whole), since this tick.</summary>
        public bool Lost { get; internal set; }
        public ulong LostTick { get; internal set; }

        /// <summary>The engine crew finished: it goes out at the next step.</summary>
        public bool Extinguished { get; internal set; }

        public bool Fought => FoughtFrom > 0;
        public int IntensityPercent => Intensity / (FireRules.Whole / 100);
        public int DamagePermille => Damage / (FireRules.Whole / 1000);
    }

    /// <summary>What fires have done since the game started (saved).</summary>
    public sealed class FireStats
    {
        public int Started;
        public int Spread;
        public int Lost;
        public int Extinguished;

        /// <summary>Fires the neighbouring towns' brigade came to.</summary>
        public int Regional;
    }

    /// <summary>
    /// The fires burning in the city (issue #288, docs/design/SERVICES.md
    /// "Fire"): each a <see cref="BuildingFireRecord"/> keyed by the
    /// building's persistent id. A fire calls the nearest free fire engine
    /// as an emergency (<see cref="FireRules.Category"/>, kind
    /// <see cref="FireRules.Kind"/>); this is also that call's handler: when
    /// the engine gets there the crew fights it down over the call's service
    /// time and it goes out. With no engine, or none free within
    /// <see cref="FireRules.RegionalResponseSeconds"/>, the neighbouring
    /// towns' brigade comes then. <see cref="Step"/> moves every fire on once
    /// a second of the movement clock. Pure and deterministic; saved
    /// (<see cref="Write"/>).
    /// </summary>
    public sealed class CityFires : ServiceJobHandler
    {
        /// <summary>Layout of <see cref="Write"/>.</summary>
        public const int SaveVersion = 1;

        readonly SortedDictionary<ulong, BuildingFireRecord> m_Fires = new SortedDictionary<ulong, BuildingFireRecord>();

        /// <summary>Seeds the spreading rolls (the world seed).</summary>
        public uint Seed;

        /// <summary>Random stream for spreading. Never reuse it for something else.</summary>
        public const uint SpreadStream = 0xF12E0288u;

        public FireStats Stats { get; private set; } = new FireStats();

        /// <summary>The fires burning, in building order.</summary>
        public IEnumerable<BuildingFireRecord> Fires => m_Fires.Values;

        public int Count => m_Fires.Count;

        public bool IsBurning(ulong building) => m_Fires.ContainsKey(building);

        public BuildingFireRecord Fire(ulong building) => m_Fires.TryGetValue(building, out BuildingFireRecord f) ? f : null;

        public void Clear()
        {
            m_Fires.Clear();
            Stats = new FireStats();
        }

        /// <summary>
        /// A fire breaks out in a building (false when it already burns): it calls
        /// a fire engine on <paramref name="dispatcher"/>, or with none the
        /// neighbouring towns' brigade.
        /// </summary>
        public bool Ignite(ulong building, float x, float z, int fightSeconds, ServiceDispatcher dispatcher, ulong tick)
        {
            if (building == 0 || m_Fires.ContainsKey(building)) return false;
            var fire = new BuildingFireRecord
            {
                Building = building, X = x, Z = z, StartTick = tick, Intensity = FireRules.StartIntensity,
                FightSeconds = Math.Max(1, fightSeconds),
            };
            m_Fires[building] = fire;
            Stats.Started++;
            if (dispatcher != null)
            {
                fire.Job = dispatcher.Call(new ServiceCall
                {
                    Category = FireRules.Category, Kind = FireRules.Kind, X = x, Z = z, Emergency = true,
                    ServiceSeconds = fire.FightSeconds, Target = (long)building,
                    ExpiresAfterTicks = (ulong)FireRules.RegionalResponseSeconds * SimConstants.TicksPerSecond,
                }, tick);
            }
            else
            {
                CallRegional(fire, tick);
            }

            return true;
        }

        /// <summary>The building went (demolished, replaced): its fire goes with it, and its engine is called off.</summary>
        public bool Remove(ulong building, ServiceDispatcher dispatcher, ulong tick)
        {
            if (!m_Fires.TryGetValue(building, out BuildingFireRecord fire)) return false;
            m_Fires.Remove(building);
            if (fire.Job != 0) dispatcher?.Cancel(fire.Job, tick);
            return true;
        }

        /// <summary>
        /// Moves every fire on, on whole seconds of the movement clock (other
        /// ticks do nothing): fought fires die down, the rest grow and do damage,
        /// fierce ones may spread to the <paramref name="sites"/> (asked only then),
        /// lost buildings burn out, and fires that are out end. What happened is
        /// added to <paramref name="events"/>, in building order.
        /// </summary>
        public void Step(ulong tick, ServiceDispatcher dispatcher, Func<IReadOnlyList<FireSite>> sites, List<FireEvent> events)
        {
            if (m_Fires.Count == 0 || tick % SimConstants.TicksPerSecond != 0) return;
            ulong second = tick / SimConstants.TicksPerSecond;
            bool spreadCheck = second % FireRules.SpreadCheckSeconds == 0;
            IReadOnlyList<FireSite> known = null;
            var ended = new List<BuildingFireRecord>();
            var caught = new List<(FireSite site, ulong from)>();
            foreach (BuildingFireRecord fire in m_Fires.Values)
            {
                if (!fire.Fought && fire.RegionalTick > 0 && tick >= fire.RegionalTick) StartFighting(fire, tick, fire.FightSeconds);
                if (fire.Fought)
                {
                    ulong span = Math.Max(1UL, fire.FoughtUntil - fire.FoughtFrom);
                    ulong left = tick >= fire.FoughtUntil ? 0 : fire.FoughtUntil - tick;
                    fire.Intensity = (int)((ulong)fire.FoughtIntensity * left / span);
                    // The neighbours' brigade is done when its time is up; the city's crew when its call completes.
                    if (left == 0 && fire.Job == 0) fire.Extinguished = true;
                }
                else
                {
                    fire.Intensity = Math.Min(FireRules.Whole, fire.Intensity + FireRules.Whole / FireRules.GrowSeconds);
                }

                fire.Damage = Math.Min(FireRules.Whole, fire.Damage + fire.Intensity / FireRules.DestroySeconds);
                if (!fire.Lost && fire.Damage >= FireRules.Whole)
                {
                    fire.Lost = true;
                    fire.LostTick = tick;
                    Stats.Lost++;
                    events.Add(new FireEvent { Kind = FireEventKind.Lost, Building = fire.Building });
                }

                if (fire.Extinguished
                    || (fire.Lost && !fire.Fought && tick - fire.LostTick >= (ulong)FireRules.BurnOutSeconds * SimConstants.TicksPerSecond))
                {
                    ended.Add(fire);
                    continue;
                }

                if (!spreadCheck || fire.Fought || fire.Intensity < FireRules.SpreadFromIntensity) continue;
                known ??= sites?.Invoke() ?? Array.Empty<FireSite>();
                FireSite here = FindSite(known, fire.Building);
                foreach (FireSite site in known)
                {
                    if (site.Id == fire.Building || m_Fires.ContainsKey(site.Id)) continue;
                    float dx = site.X - fire.X, dz = site.Z - fire.Z;
                    float reach = FireRules.SpreadGapMetres + site.Radius;
                    if (Math.Abs(dx) > reach + 200f || Math.Abs(dz) > reach + 200f) continue;
                    float gap = (float)Math.Sqrt(dx * dx + dz * dz) - site.Radius - here.Radius;
                    if (gap > FireRules.SpreadGapMetres) continue;
                    long chance = (long)FireRules.SpreadChancePer10000 * fire.Intensity / FireRules.Whole;
                    chance = chance * (long)Math.Round((FireRules.SpreadGapMetres - Math.Max(0f, gap)) * 100f) / (long)Math.Round(FireRules.SpreadGapMetres * 100f);
                    if (site.SpreadExtraPercent > 0) chance = chance * (100 + Math.Min(FireRules.MaxSpreadExtraPercent, site.SpreadExtraPercent)) / 100;
                    int roll = FireRules.Roll(Seed, SpreadStream, (long)second, fire.Building * 0x9E3779B1UL ^ site.Id) % 10_000;
                    if (roll < chance) caught.Add((site, fire.Building));
                }
            }

            foreach (BuildingFireRecord fire in ended)
            {
                m_Fires.Remove(fire.Building);
                if (fire.Job != 0) dispatcher?.Cancel(fire.Job, tick);
                if (fire.Fought) Stats.Extinguished++;
                events.Add(new FireEvent { Kind = FireEventKind.Out, Building = fire.Building, DamagePermille = fire.DamagePermille, Lost = fire.Lost });
            }

            foreach ((FireSite site, ulong from) in caught)
            {
                if (!Ignite(site.Id, site.X, site.Z, site.FightSeconds, dispatcher, tick)) continue;
                Stats.Spread++;
                events.Add(new FireEvent { Kind = FireEventKind.Spread, Building = site.Id, From = from });
            }
        }

        static FireSite FindSite(IReadOnlyList<FireSite> sites, ulong id)
        {
            foreach (FireSite s in sites)
            {
                if (s.Id == id) return s;
            }

            return default;
        }

        void StartFighting(BuildingFireRecord fire, ulong tick, int seconds)
        {
            fire.FoughtFrom = Math.Max(1UL, tick);
            fire.FoughtUntil = fire.FoughtFrom + (ulong)Math.Max(1, seconds) * SimConstants.TicksPerSecond;
            fire.FoughtIntensity = fire.Intensity;
        }

        void CallRegional(BuildingFireRecord fire, ulong tick)
        {
            fire.Job = 0;
            if (fire.RegionalTick > 0) return;
            fire.RegionalTick = Math.Max(tick, fire.StartTick + (ulong)FireRules.RegionalResponseSeconds * SimConstants.TicksPerSecond);
            Stats.Regional++;
        }

        BuildingFireRecord FireOf(ServiceJob job) =>
            m_Fires.TryGetValue((ulong)job.Call.Target, out BuildingFireRecord f) && f.Job == job.Id ? f : null;

        // ---------- The fire engines' call handler ----------

        /// <summary>The engine is there: the crew fights the fire down over the call's service time.</summary>
        public override void Arrived(ServiceDispatcher dispatcher, ServiceJob job, ulong tick)
        {
            BuildingFireRecord fire = FireOf(job);
            if (fire != null && !fire.Fought) StartFighting(fire, tick, job.Call.ServiceSeconds > 0 ? job.Call.ServiceSeconds : fire.FightSeconds);
        }

        /// <summary>The crew is done: the fire is out.</summary>
        public override void Completed(ServiceDispatcher dispatcher, ServiceJob job, ulong tick)
        {
            BuildingFireRecord fire = FireOf(job);
            if (fire == null) return;
            fire.Extinguished = true;
            fire.Job = 0;
        }

        /// <summary>No engine (none in the city, or none free in time): the neighbouring towns' brigade comes.</summary>
        public override void Failed(ServiceDispatcher dispatcher, ServiceJob job, ServiceJobEnd why, ulong tick)
        {
            if (why == ServiceJobEnd.Cancelled) return;
            BuildingFireRecord fire = FireOf(job);
            if (fire != null) CallRegional(fire, tick);
        }

        // ---------- Saves ----------

        /// <summary>The totals, then every fire in building order.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(Stats.Started);
            w.Write(Stats.Spread);
            w.Write(Stats.Lost);
            w.Write(Stats.Extinguished);
            w.Write(Stats.Regional);
            w.Write(m_Fires.Count);
            foreach (BuildingFireRecord f in m_Fires.Values)
            {
                w.Write(f.Building);
                w.Write(f.X);
                w.Write(f.Z);
                w.Write(f.StartTick);
                w.Write(f.Intensity);
                w.Write(f.Damage);
                w.Write(f.FightSeconds);
                w.Write(f.Job);
                w.Write(f.RegionalTick);
                w.Write(f.FoughtFrom);
                w.Write(f.FoughtUntil);
                w.Write(f.FoughtIntensity);
                w.Write(f.Lost);
                w.Write(f.LostTick);
                w.Write(f.Extinguished);
            }
        }

        public void Read(BinaryReader r, int version)
        {
            if (version < 1 || version > SaveVersion) throw new InvalidDataException($"fires: unknown layout {version}");
            m_Fires.Clear();
            Stats = new FireStats
            {
                Started = r.ReadInt32(), Spread = r.ReadInt32(), Lost = r.ReadInt32(), Extinguished = r.ReadInt32(), Regional = r.ReadInt32(),
            };
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                var f = new BuildingFireRecord
                {
                    Building = r.ReadUInt64(), X = r.ReadSingle(), Z = r.ReadSingle(), StartTick = r.ReadUInt64(),
                    Intensity = r.ReadInt32(), Damage = r.ReadInt32(), FightSeconds = r.ReadInt32(), Job = r.ReadInt64(),
                    RegionalTick = r.ReadUInt64(), FoughtFrom = r.ReadUInt64(), FoughtUntil = r.ReadUInt64(), FoughtIntensity = r.ReadInt32(),
                    Lost = r.ReadBoolean(), LostTick = r.ReadUInt64(), Extinguished = r.ReadBoolean(),
                };
                m_Fires[f.Building] = f;
            }
        }
    }
}
