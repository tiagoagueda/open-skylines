using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Disasters
{
    // Damage, rebuilding and recovery funds (issue #360; docs/design/DISASTERS.md, "Damage").
    //
    // The one damage model every disaster shares. A disaster (or a fire, a
    // flood, a dam break) damages a thing it reaches by a severity, thousandths
    // of it ruined, and a cause; the city keeps one record per damaged thing
    // until it is repaired. Repairs start after an assessment, take days by the
    // thing and how badly it is hurt, and cost money a day while they go: the
    // city pays for its streets, networks and public buildings, owners for
    // theirs. A disaster whose losses are large enough is declared a calamity
    // by the state, which then refunds part of the city's repairs, a month at a
    // time, by the ruleset's recovery rule. Integer arithmetic on saved state,
    // in key order, so every machine rebuilds the same way.

    /// <summary>What kind of thing is damaged. Saved: never reorder.</summary>
    public enum DamageTarget : byte
    {
        /// <summary>A zoned or placed building (homes, shops, offices, industry), by its persistent id.</summary>
        Building = 0,

        /// <summary>A public service building (school, clinic, station), by its persistent id.</summary>
        Service = 1,

        /// <summary>A segment of the road network, roads and tracks alike, by its persistent id.</summary>
        Road = 2,

        /// <summary>A drawn utility line: a power line, a pipe, a cable, by its persistent id.</summary>
        Line = 3,
    }

    /// <summary>
    /// What the city repairs first (issue #767, <see cref="CityDamage.Priority"/>). Saved: never reorder.
    /// </summary>
    public enum RepairPriority : byte
    {
        /// <summary>Everything at once, none ahead of another.</summary>
        None = 0,
        Roads = 1,
        Lines = 2,
        PublicBuildings = 3,

        /// <summary>The homes and other buildings the city owns (owners repair private ones in their own time).</summary>
        CityHousing = 4,
    }

    /// <summary>The city's repairs of one kind still to do (<see cref="CityDamage.Outstanding"/>).</summary>
    public struct RepairBacklog
    {
        /// <summary>Things waiting or being repaired.</summary>
        public int Things;

        /// <summary>What their repairs still cost the city, cents.</summary>
        public long CostLeftCents;

        /// <summary>The most working days any of them still needs.</summary>
        public int LongestDaysLeft;

        /// <summary>Of those things, the ones out of use.</summary>
        public int OutOfUse;
    }

    /// <summary>Which kinds of thing an area blow reaches (<c>DisasterDamage.At</c>).</summary>
    [Flags]
    public enum DamageTargets : byte
    {
        None = 0,
        Buildings = 1 << (int)DamageTarget.Building,
        Services = 1 << (int)DamageTarget.Service,
        Roads = 1 << (int)DamageTarget.Road,
        Lines = 1 << (int)DamageTarget.Line,
        All = Buildings | Services | Roads | Lines,
    }

    /// <summary>What an area blow did, all told (<c>DisasterDamage.At</c>).</summary>
    public struct DamageSummary
    {
        /// <summary>Things hurt further, of each kind.</summary>
        public int Buildings, Services, Roads, Lines;

        /// <summary>Of those, the ones put out of use with this blow.</summary>
        public int NowUnusable;

        /// <summary>For the scheduler's toll (<c>DisasterScheduler.Report</c>): buildings newly damaged, destroyed, and the repairs added.</summary>
        public DisasterToll Toll;

        public void Add(in DamageOutcome o)
        {
            if (!o.Worse || o.Record == null) return;
            switch (o.Record.Target)
            {
                case DamageTarget.Building: Buildings++; break;
                case DamageTarget.Service: Services++; break;
                case DamageTarget.Road: Roads++; break;
                default: Lines++; break;
            }

            if (o.NowUnusable) NowUnusable++;
            Toll.Add(o.Toll);
        }

        public readonly int Things => Buildings + Services + Roads + Lines;
    }

    /// <summary>How badly damaged a thing is (<see cref="DamageRules.StateOf"/>), from its severity.</summary>
    public enum DamageState : byte
    {
        /// <summary>Not damaged (below <see cref="DamageRules.DamagedFrom"/>).</summary>
        Intact = 0,

        /// <summary>Damaged but in use: a building lived in, a road half open while it is repaired, a line still carrying.</summary>
        Damaged = 1,

        /// <summary>Out of use until repaired: a building emptied, a service closed, a road closed, a line cut.</summary>
        Unusable = 2,

        /// <summary>Destroyed: out of use, rebuilt from the ground up.</summary>
        Destroyed = 3,
    }

    /// <summary>One blow to one thing: what the disaster code hands the damage model.</summary>
    public struct DamageHit
    {
        public DamageTarget Target;

        /// <summary>The thing's persistent id.</summary>
        public ulong Id;

        /// <summary>How much of it this blow ruins, thousandths (1000 destroys it).</summary>
        public int SeverityPermille;

        /// <summary>What did it (one or more hazards).</summary>
        public DisasterHazard Cause;

        /// <summary>The disaster it belongs to (<c>Disaster.Id</c>), or 0 for none: then hits of the same cause within <see cref="DamageRules.JoinEventDays"/> make one event.</summary>
        public int DisasterId;

        /// <summary>Where it is on the map, metres (for notices and the funds' news).</summary>
        public float X, Z;

        /// <summary>
        /// What rebuilding it from nothing would cost, cents; 0 to estimate it
        /// from <see cref="Size"/> (<see cref="DamageRules.ValueCents"/>).
        /// </summary>
        public long ValueCents;

        /// <summary>Its size: floor area in m² for buildings, length in metres for roads and lines.</summary>
        public float Size;

        /// <summary>Whether the city pays its repairs (its streets, networks, public and municipal buildings); else its owners do.</summary>
        public bool CityPays;
    }

    /// <summary>A damaged thing being assessed or repaired. Kept until repaired; saved.</summary>
    public sealed class DamageRecord
    {
        public DamageTarget Target { get; internal set; }
        public ulong Id { get; internal set; }

        /// <summary>Every hazard that has damaged it since it was last whole.</summary>
        public DisasterHazard Cause { get; internal set; }

        /// <summary>The damage event (<see cref="DamageEvent.Id"/>) of its latest blow.</summary>
        public int EventId { get; internal set; }

        public float X { get; internal set; }
        public float Z { get; internal set; }

        /// <summary>Damage left to repair, thousandths.</summary>
        public int SeverityPermille { get; internal set; }

        /// <summary>The damage when the repair was last planned (its latest blow), thousandths: the work brings it down from here.</summary>
        public int PeakPermille { get; internal set; }

        /// <summary>What rebuilding it from nothing costs, cents.</summary>
        public long ValueCents { get; internal set; }

        public float Size { get; internal set; }
        public bool CityPays { get; internal set; }

        /// <summary>Game day (<c>SimClock.DayNumber</c>) of its latest blow.</summary>
        public long DamagedDay { get; internal set; }

        /// <summary>Game day repairs start (after the assessment).</summary>
        public long StartDay { get; internal set; }

        /// <summary>Working days the repair takes all told, and those left.</summary>
        public int WorkDays { get; internal set; }

        public int WorkDaysLeft { get; internal set; }

        /// <summary>What the repair still costs, cents.</summary>
        public long CostLeftCents { get; internal set; }

        /// <summary>Paid for it so far (by the city or its owners), cents.</summary>
        public long PaidCents { get; internal set; }

        /// <summary>Days the work stood still because the city could not pay.</summary>
        public int WaitingDays { get; internal set; }

        /// <summary>
        /// Free for the simulation's own use, saved with the record: the
        /// building's condition before the first blow (-1 unknown).
        /// </summary>
        public int Before { get; set; } = -1;

        /// <summary>Free for the simulation's own use, saved: whether it emptied, closed or cut the thing, to undo on repair.</summary>
        public bool Closed { get; set; }

        public DamageState State => DamageRules.StateOf(SeverityPermille);

        /// <summary>How far the repair has come, 0 to 100 (0 while it is assessed).</summary>
        public int RepairedPercent => WorkDays <= 0 ? 0 : (WorkDays - WorkDaysLeft) * 100 / WorkDays;

        /// <summary>Repairs are under way (assessed, not waiting for their start).</summary>
        public bool UnderRepair(long day) => day >= StartDay;

        public DamageKey Key => new DamageKey(Target, Id);
    }

    /// <summary>A damaged thing's key: its kind and persistent id. Records are kept and stepped in this order.</summary>
    public readonly struct DamageKey : IEquatable<DamageKey>, IComparable<DamageKey>
    {
        public readonly DamageTarget Target;
        public readonly ulong Id;

        public DamageKey(DamageTarget target, ulong id)
        {
            Target = target;
            Id = id;
        }

        public int CompareTo(DamageKey o) => Target != o.Target ? Target.CompareTo(o.Target) : Id.CompareTo(o.Id);
        public bool Equals(DamageKey o) => Target == o.Target && Id == o.Id;
        public override bool Equals(object obj) => obj is DamageKey o && Equals(o);
        public override int GetHashCode() => (int)Target * 397 ^ Id.GetHashCode();
        public override string ToString() => Target + " " + Id;
    }

    /// <summary>
    /// The damage one disaster did (or one run of hits of the same cause): its
    /// losses, what the city and owners paid to repair them, and the recovery
    /// funds (<see cref="RecoveryRule"/>). Kept while anything of it is being
    /// repaired or refunds are owed, then a while longer in the history.
    /// </summary>
    public sealed class DamageEvent
    {
        public int Id { get; internal set; }

        /// <summary>The disaster's id (<c>Disaster.Id</c>), or 0 for hits without one.</summary>
        public int DisasterId { get; internal set; }

        /// <summary>Every hazard of its hits.</summary>
        public DisasterHazard Cause { get; internal set; }

        public long FirstDay { get; internal set; }
        public long LastHitDay { get; internal set; }

        /// <summary>Where its first hit was, metres.</summary>
        public float X { get; internal set; }
        public float Z { get; internal set; }

        /// <summary>Things it damaged (each counted once), and of those it put out of use and destroyed.</summary>
        public int Damaged { get; internal set; }
        public int Unusable { get; internal set; }
        public int Destroyed { get; internal set; }

        /// <summary>Things of it still being repaired.</summary>
        public int Open { get; internal set; }

        /// <summary>The repairs its hits called for, cents: the city's and the owners'.</summary>
        public long PublicLossCents { get; internal set; }
        public long PrivateLossCents { get; internal set; }

        public long LossCents => PublicLossCents + PrivateLossCents;

        /// <summary>Paid so far by the city, and by owners, cents.</summary>
        public long CityPaidCents { get; internal set; }
        public long OwnersPaidCents { get; internal set; }

        /// <summary>Declared a calamity: the state's recovery funds apply.</summary>
        public bool Declared { get; internal set; }
        public long DeclaredDay { get; internal set; }

        /// <summary>The game day the state next settles its claims (declared events).</summary>
        public long NextSettleDay { get; internal set; }

        /// <summary>The state's refunds to the city so far, and its aid to owners, cents.</summary>
        public long RefundedCents { get; internal set; }
        public long OwnerAidCents { get; internal set; }

        /// <summary>Everything repaired and settled.</summary>
        public bool Over { get; internal set; }
        public long OverDay { get; internal set; }
    }

    /// <summary>
    /// The state's help after a calamity, by ruleset (the <c>recovery</c> table
    /// of a fiscal profile, <c>core.economy/economy/fiscal.lua</c>). A disaster
    /// whose losses reach <see cref="MinLossCents"/> is declared; from then the
    /// state refunds <see cref="PublicShareBp"/> of what the city spends on its
    /// repairs, and pays owners <see cref="PrivateAidBp"/> of theirs, settled
    /// every <see cref="DamageRules.SettleDays"/> once <see cref="DelayDays"/> have passed.
    /// </summary>
    public struct RecoveryRule
    {
        public string Id;

        /// <summary>The fund's name, in English, marked for translation where it is written.</summary>
        public string Name;

        /// <summary>Least loss (the city's and owners' repairs) for the state to declare a calamity, cents.</summary>
        public long MinLossCents;

        /// <summary>Share of the city's repair spending the state refunds, bp.</summary>
        public int PublicShareBp;

        /// <summary>Share of owners' repairs the state pays them, bp.</summary>
        public int PrivateAidBp;

        /// <summary>Days from the declaration to the first settlement (the claim's paperwork).</summary>
        public int DelayDays;

        /// <summary>The rule when the ruleset gives none: half the city's repairs, after two months, for losses of a million or more.</summary>
        public static RecoveryRule Default => new RecoveryRule
        {
            Id = "disaster_recovery", Name = "Disaster recovery fund", MinLossCents = 1_000_000_00, PublicShareBp = 5_000, PrivateAidBp = 0, DelayDays = 60,
        };

        /// <summary>No state help at all.</summary>
        public static RecoveryRule None => new RecoveryRule { Id = "none", Name = "None", MinLossCents = long.MaxValue };

        public bool Helps => MinLossCents < long.MaxValue && (PublicShareBp > 0 || PrivateAidBp > 0);
    }

    /// <summary>Fiscal rules that carry a recovery rule (the ruleset's fiscal profile); others get <see cref="RecoveryRule.Default"/>.</summary>
    public interface IRecoveryRules
    {
        RecoveryRule Recovery { get; }
    }

    /// <summary>The money side of repairs, which the simulation gives the damage model each day.</summary>
    public interface IDamagePurse
    {
        /// <summary>The city pays a day of the repair of <paramref name="record"/>; false when it cannot (the work waits).</summary>
        bool TryPay(DamageRecord record, long cents);

        /// <summary>Owners pay a day of the repair of their building (the work goes on either way).</summary>
        void OwnersPay(DamageRecord record, long cents);

        /// <summary>The state refunds the city part of its repairs.</summary>
        void Refund(RecoveryRule rule, long cents);

        /// <summary>The state pays owners part of theirs.</summary>
        void AidOwners(RecoveryRule rule, long cents);
    }

    /// <summary>What a blow did (<see cref="CityDamage.Damage"/>).</summary>
    public struct DamageOutcome
    {
        public DamageRecord Record;
        public DamageState Before, After;

        /// <summary>The thing was hurt further (false when the blow added nothing).</summary>
        public bool Worse;

        /// <summary>The repair this blow added, cents.</summary>
        public long AddedCostCents;

        /// <summary>It went out of use with this blow (it was usable before).</summary>
        public bool NowUnusable => Before < DamageState.Unusable && After >= DamageState.Unusable;

        /// <summary>
        /// What to report to the scheduler for a building (<c>DisasterScheduler.Report</c>):
        /// newly damaged or newly destroyed, and the repair added. Networks add only the cost.
        /// </summary>
        public DisasterToll Toll
        {
            get
            {
                var t = new DisasterToll { CostCents = AddedCostCents };
                if (!Worse || Record == null || (Record.Target != DamageTarget.Building && Record.Target != DamageTarget.Service)) return t;
                if (After == DamageState.Destroyed && Before != DamageState.Destroyed) t.Destroyed = 1;
                else if (Before == DamageState.Intact) t.Damaged = 1;
                return t;
            }
        }
    }

    /// <summary>What a day of repairs and funds did (<see cref="CityDamage.Step"/>).</summary>
    public sealed class DamageDay
    {
        /// <summary>Records whose repair ended today (gone from the city's records): the simulation makes them whole again.</summary>
        public readonly List<DamageRecord> Repaired = new List<DamageRecord>();

        /// <summary>Records whose state changed today (a repair brought a road from closed to half open).</summary>
        public readonly List<DamageRecord> Changed = new List<DamageRecord>();

        /// <summary>Events declared a calamity today, ended today.</summary>
        public readonly List<DamageEvent> Declared = new List<DamageEvent>();
        public readonly List<DamageEvent> Ended = new List<DamageEvent>();

        public long CityPaidCents, OwnersPaidCents, RefundedCents, OwnerAidCents;

        /// <summary>Records whose work waited for money today.</summary>
        public int Waiting;

        public void Clear()
        {
            Repaired.Clear();
            Changed.Clear();
            Declared.Clear();
            Ended.Clear();
            CityPaidCents = OwnersPaidCents = RefundedCents = OwnerAidCents = 0;
            Waiting = 0;
        }
    }

    /// <summary>The numbers of the damage model, pure arithmetic. Figures are rounded game values, not one country's.</summary>
    public static class DamageRules
    {
        /// <summary>Below this a blow leaves nothing to repair, thousandths.</summary>
        public const int DamagedFrom = 50;

        /// <summary>From this a thing is out of use until repaired.</summary>
        public const int UnusableFrom = 400;

        /// <summary>From this it is destroyed.</summary>
        public const int DestroyedFrom = 900;

        /// <summary>Hits of the same cause without a disaster id join an event whose last hit was at most this many days before.</summary>
        public const int JoinEventDays = 7;

        /// <summary>The state settles a declared event's claims every this many days.</summary>
        public const int SettleDays = 30;

        /// <summary>Events over are kept in the history this many at most.</summary>
        public const int HistoryEvents = 16;

        /// <summary>Rebuilding a building, cents per m² of floor (a mid-range European build cost).</summary>
        public const long BuildingPerM2Cents = 1_200_00;

        /// <summary>Rebuilding a road or track, cents per metre (an 8 m carriageway with its base).</summary>
        public const long RoadPerMetreCents = 1_500_00;

        /// <summary>Rebuilding a utility line, cents per metre.</summary>
        public const long LinePerMetreCents = 200_00;

        /// <summary>Clearing the ruins of a destroyed thing, as a share of its value, bp.</summary>
        public const int ClearanceBp = 1_000;

        /// <summary>Whether an area blow aimed at <paramref name="targets"/> reaches things of <paramref name="target"/>.</summary>
        public static bool Reaches(DamageTargets targets, DamageTarget target) => ((int)targets & (1 << (int)target)) != 0;

        /// <summary>
        /// How much of a hazard's intensity turns into damage to a kind of
        /// thing, thousandths (1000: all of it), the worst of the hazards
        /// given: wind brings down overhead lines and roofs but hardly hurts a
        /// road; shaking breaks buildings and buried pipes; water ruins ground
        /// floors and washes out roads; ash loads roofs. Hazards that do not
        /// damage things (disease, dryness) give 0. Area blows
        /// (<c>DisasterDamage.At</c>) scale their intensity by it; a kind with
        /// its own curves (a quake's fragility, a tornado's gusts) hits things
        /// directly with the severity it worked out.
        /// </summary>
        public static int VulnerabilityPermille(DamageTarget target, DisasterHazard hazards)
        {
            int worst = 0;
            for (int bit = 0; bit < 32; bit++)
            {
                var h = (DisasterHazard)(1u << bit);
                if ((hazards & h) == 0) continue;
                int v = Vulnerability(target, h);
                if (v > worst) worst = v;
            }

            return worst;
        }

        static int Vulnerability(DamageTarget target, DisasterHazard h)
        {
            bool building = target == DamageTarget.Building || target == DamageTarget.Service;
            switch (h)
            {
                case DisasterHazard.Water: return building ? 700 : target == DamageTarget.Road ? 800 : 400;
                case DisasterHazard.Shaking: return building ? 1000 : target == DamageTarget.Road ? 700 : 900;
                case DisasterHazard.Fire: return building ? 1000 : target == DamageTarget.Road ? 150 : 600;
                case DisasterHazard.Wind: return building ? 800 : target == DamageTarget.Road ? 100 : 1200;
                case DisasterHazard.Ground: return building ? 1000 : target == DamageTarget.Road ? 1200 : 1000;
                case DisasterHazard.Impact: return 1000;
                case DisasterHazard.Ash: return building ? 400 : target == DamageTarget.Road ? 200 : 300;
                default: return 0;
            }
        }

        public static DamageState StateOf(int severityPermille) =>
            severityPermille >= DestroyedFrom ? DamageState.Destroyed
            : severityPermille >= UnusableFrom ? DamageState.Unusable
            : severityPermille >= DamagedFrom ? DamageState.Damaged
            : DamageState.Intact;

        /// <summary>Two blows, as independent shares of what is left: 500 then 500 is 750.</summary>
        public static int Combine(int a, int b)
        {
            a = Clamp(a, 0, 1000);
            b = Clamp(b, 0, 1000);
            return 1000 - (1000 - a) * (1000 - b) / 1000;
        }

        /// <summary>What rebuilding a thing of this size from nothing costs, cents.</summary>
        public static long ValueCents(DamageTarget target, float size)
        {
            double s = Math.Max(0d, double.IsNaN(size) ? 0d : size);
            switch (target)
            {
                case DamageTarget.Road: return (long)Math.Round(s * RoadPerMetreCents);
                case DamageTarget.Line: return (long)Math.Round(s * LinePerMetreCents);
                default: return (long)Math.Round(Math.Max(50d, s) * BuildingPerM2Cents);
            }
        }

        /// <summary>The repair of this much damage, cents: its share of the value, plus clearing the ruins of a destroyed thing.</summary>
        public static long RepairCostCents(long valueCents, int severityPermille)
        {
            int s = Clamp(severityPermille, 0, 1000);
            if (s < DamagedFrom || valueCents <= 0) return 0;
            long cost = valueCents / 1000 * s + valueCents % 1000 * s / 1000;
            if (s >= DestroyedFrom) cost += valueCents / 10_000 * ClearanceBp;
            return cost;
        }

        /// <summary>
        /// Working days to repair this much damage: a few for a line, weeks
        /// for a street, up to some fourteen months to rebuild a destroyed
        /// building (longer the bigger it is).
        /// </summary>
        public static int RepairDays(DamageTarget target, int severityPermille, float size)
        {
            int s = Clamp(severityPermille, 0, 1000);
            if (s < DamagedFrom) return 0;
            double scale = Math.Max(0d, double.IsNaN(size) ? 0d : size);
            switch (target)
            {
                case DamageTarget.Line:
                    return 1 + 13 * s / 1000;
                case DamageTarget.Road:
                    // A destroyed 100 m street takes some two months; long ones longer, up to a year.
                    return 3 + (int)Math.Min(360d, 57d * s / 1000 * Math.Max(1d, scale / 100d));
                default:
                    // A destroyed 1 000 m² building takes about a year; a big one up to two more months.
                    return 20 + 340 * s / 1000 + (int)Math.Min(60d, scale / 1000d * 10d * s / 1000);
            }
        }

        /// <summary>Days between the blow and the start of repairs (assessment, permits, insurers).</summary>
        public static int AssessDays(DamageTarget target, int severityPermille)
        {
            switch (target)
            {
                case DamageTarget.Line: return 1;
                case DamageTarget.Road: return 2;
                case DamageTarget.Service: return 7;
                default: return severityPermille >= DestroyedFrom ? 60 : 14;
            }
        }

        /// <summary>A day's instalment of a repair: what is left over the days left, rounded up.</summary>
        public static long Instalment(long costLeftCents, int workDaysLeft) =>
            workDaysLeft <= 0 ? Math.Max(0, costLeftCents) : (Math.Max(0, costLeftCents) + workDaysLeft - 1) / workDaysLeft;

        /// <summary>Damage left with this many working days of the repair still to go.</summary>
        public static int SeverityLeft(int peakPermille, int workDays, int workDaysLeft) =>
            workDays <= 0 ? 0 : (int)((long)Clamp(peakPermille, 0, 1000) * Clamp(workDaysLeft, 0, workDays) / workDays);

        /// <summary>A building's condition (thousandths) after damage of this severity: what is left of it.</summary>
        public static int ConditionAfter(int conditionPermille, int severityPermille) =>
            Clamp(conditionPermille, 0, 1000) * (1000 - Clamp(severityPermille, 0, 1000)) / 1000;

        static int Clamp(int v, int min, int max) => v < min ? min : v > max ? max : v;
    }

    /// <summary>
    /// The city's damage: every damaged thing (<see cref="DamageRecord"/>) by
    /// key, every damage event (<see cref="DamageEvent"/>) by id, and the
    /// totals. Disasters call <see cref="Damage"/>; the simulation calls
    /// <see cref="Step"/> once a game day and makes whole what it hands back.
    /// Saved whole by <see cref="Write"/>.
    /// </summary>
    public sealed class CityDamage
    {
        /// <summary>The save layout (<see cref="Write"/>).</summary>
        public const int SaveVersion = 3;

        /// <summary>
        /// What the city repairs first (issue #767; saved from layout 3). While any of its repairs of
        /// that kind are under way, its crews work two days a day on them and they are paid before
        /// the rest, and its other repairs go on every other day. Owners' repairs are not touched.
        /// </summary>
        public RepairPriority Priority;

        /// <summary>Whether a record is a repair of the city's of the kind <paramref name="priority"/> names.</summary>
        public static bool IsFirst(RepairPriority priority, DamageRecord r)
        {
            if (r == null || !r.CityPays) return false;
            switch (priority)
            {
                case RepairPriority.Roads: return r.Target == DamageTarget.Road;
                case RepairPriority.Lines: return r.Target == DamageTarget.Line;
                case RepairPriority.PublicBuildings: return r.Target == DamageTarget.Service;
                case RepairPriority.CityHousing: return r.Target == DamageTarget.Building;
                default: return false;
            }
        }

        /// <summary>The city's repairs of one kind still to do.</summary>
        public RepairBacklog Outstanding(RepairPriority kind)
        {
            var backlog = new RepairBacklog();
            foreach (DamageRecord r in m_Records.Values)
            {
                if (!IsFirst(kind, r)) continue;
                backlog.Things++;
                backlog.CostLeftCents += r.CostLeftCents;
                backlog.LongestDaysLeft = Math.Max(backlog.LongestDaysLeft, r.WorkDaysLeft);
                if (r.State >= DamageState.Unusable) backlog.OutOfUse++;
            }

            return backlog;
        }

        /// <summary>
        /// Whether the player was told that repairs wait for money ("Repairs on hold"), so it is said once
        /// until the repairs go on again (issue #535: saved from layout 2, so a load does not say it again).
        /// </summary>
        public bool WaitingNoticed;

        readonly SortedDictionary<DamageKey, DamageRecord> m_Records = new SortedDictionary<DamageKey, DamageRecord>();
        readonly SortedDictionary<int, DamageEvent> m_Events = new SortedDictionary<int, DamageEvent>();
        readonly DamageDay m_Day = new DamageDay();
        int m_NextEventId = 1;

        /// <summary>The recovery rule in force (from the ruleset); set by the simulation.</summary>
        public RecoveryRule Rule = RecoveryRule.Default;

        /// <summary>The last game day <see cref="Step"/> ran for (<see cref="long.MinValue"/> before the first), so days missed at high speed are caught up.</summary>
        public long LastStepDay { get; private set; } = long.MinValue;

        /// <summary>Changes whenever a record is added, changed or removed, for views.</summary>
        public uint Revision { get; private set; }

        /// <summary>Every damaged thing, in key order.</summary>
        public IEnumerable<DamageRecord> Records => m_Records.Values;

        public int Count => m_Records.Count;

        /// <summary>Every event still open and the latest ones over, oldest first.</summary>
        public IEnumerable<DamageEvent> Events => m_Events.Values;

        /// <summary>Totals of every event, cents.</summary>
        public long LossTotalCents { get; private set; }
        public long CityPaidTotalCents { get; private set; }
        public long OwnersPaidTotalCents { get; private set; }
        public long RefundedTotalCents { get; private set; }
        public long OwnerAidTotalCents { get; private set; }

        public DamageRecord Record(DamageTarget target, ulong id) => m_Records.TryGetValue(new DamageKey(target, id), out DamageRecord r) ? r : null;

        public DamageState StateOf(DamageTarget target, ulong id) => Record(target, id)?.State ?? DamageState.Intact;

        public DamageEvent Event(int id) => m_Events.TryGetValue(id, out DamageEvent e) ? e : null;

        /// <summary>The event of a disaster, or null when it did no damage (yet).</summary>
        public DamageEvent EventOfDisaster(int disasterId)
        {
            if (disasterId <= 0) return null;
            foreach (DamageEvent e in m_Events.Values)
            {
                if (e.DisasterId == disasterId) return e;
            }

            return null;
        }

        /// <summary>
        /// Damages a thing: the blow's severity combines with damage not yet
        /// repaired (<see cref="DamageRules.Combine"/>), and the repair is
        /// planned again from what is now left. A blow below
        /// <see cref="DamageRules.DamagedFrom"/> on a whole thing leaves no record.
        /// </summary>
        public DamageOutcome Damage(in DamageHit hit, long day) => Apply(hit, day, false);

        /// <summary>
        /// The same, for disasters that track the total share of a thing they
        /// have ruined (a tornado's damage so far): the damage left is raised to
        /// <see cref="DamageHit.SeverityPermille"/> if it is below, never lowered.
        /// </summary>
        public DamageOutcome RaiseTo(in DamageHit hit, long day) => Apply(hit, day, true);

        DamageOutcome Apply(in DamageHit hit, long day, bool raise)
        {
            int blow = Math.Max(0, Math.Min(1000, hit.SeverityPermille));
            var key = new DamageKey(hit.Target, hit.Id);
            m_Records.TryGetValue(key, out DamageRecord r);
            int before = r?.SeverityPermille ?? 0;
            int after = raise ? Math.Max(before, blow) : DamageRules.Combine(before, blow);
            var outcome = new DamageOutcome { Record = r, Before = DamageRules.StateOf(before), After = DamageRules.StateOf(before) };
            if (hit.Id == 0 || after <= before || (r == null && after < DamageRules.DamagedFrom))
            {
                return outcome;
            }

            DamageEvent ev = EventFor(hit, day);
            bool isNew = r == null;
            if (isNew)
            {
                r = new DamageRecord { Target = hit.Target, Id = hit.Id, X = hit.X, Z = hit.Z, Size = hit.Size, CityPays = hit.CityPays };
                r.ValueCents = hit.ValueCents > 0 ? hit.ValueCents : DamageRules.ValueCents(hit.Target, hit.Size);
                m_Records[key] = r;
            }

            if (isNew || r.EventId != ev.Id)
            {
                ev.Damaged++;
                ev.Open++;
                DamageEvent old = isNew ? null : Event(r.EventId);
                if (old != null) old.Open--;
            }

            DamageState stateBefore = DamageRules.StateOf(before);
            DamageState stateAfter = DamageRules.StateOf(after);
            if (stateBefore < DamageState.Unusable && stateAfter >= DamageState.Unusable) ev.Unusable++;
            if (stateBefore < DamageState.Destroyed && stateAfter == DamageState.Destroyed) ev.Destroyed++;

            // The loss is the repair the blow adds.
            long costBefore = r.CostLeftCents;
            r.Cause |= hit.Cause;
            r.EventId = ev.Id;
            r.SeverityPermille = after;
            r.PeakPermille = after;
            r.DamagedDay = day;
            r.CostLeftCents = Math.Max(costBefore, DamageRules.RepairCostCents(r.ValueCents, after));
            r.WorkDays = Math.Max(1, DamageRules.RepairDays(r.Target, after, r.Size));
            r.WorkDaysLeft = r.WorkDays;
            r.StartDay = day + DamageRules.AssessDays(r.Target, after);
            long added = r.CostLeftCents - costBefore;
            if (r.CityPays) ev.PublicLossCents += added;
            else ev.PrivateLossCents += added;
            LossTotalCents += added;
            ev.Cause |= hit.Cause;
            ev.LastHitDay = day;
            Revision++;

            outcome.Record = r;
            outcome.After = stateAfter;
            outcome.Worse = true;
            outcome.AddedCostCents = added;
            return outcome;
        }

        /// <summary>The event a hit belongs to: its disaster's, else a recent one of the same cause without a disaster, else a new one.</summary>
        DamageEvent EventFor(in DamageHit hit, long day)
        {
            DamageEvent found = null;
            foreach (DamageEvent e in m_Events.Values)
            {
                if (e.Over) continue;
                if (hit.DisasterId > 0 ? e.DisasterId == hit.DisasterId
                        : e.DisasterId == 0 && (e.Cause & hit.Cause) != 0 && day - e.LastHitDay <= DamageRules.JoinEventDays)
                {
                    found = e;
                }
            }

            if (found != null) return found;
            var ev = new DamageEvent
            {
                Id = m_NextEventId++, DisasterId = Math.Max(0, hit.DisasterId), Cause = hit.Cause, FirstDay = day, LastHitDay = day, X = hit.X, Z = hit.Z,
            };
            m_Events[ev.Id] = ev;
            return ev;
        }

        /// <summary>
        /// Forgets a thing without repairing it (it was demolished, replaced or
        /// renovated by its owner): its repair is no longer owed. True when it had a record.
        /// </summary>
        public bool Forget(DamageTarget target, ulong id)
        {
            var key = new DamageKey(target, id);
            if (!m_Records.TryGetValue(key, out DamageRecord r)) return false;
            m_Records.Remove(key);
            DamageEvent ev = Event(r.EventId);
            if (ev != null) ev.Open--;
            Revision++;
            return true;
        }

        /// <summary>
        /// A game day: repairs under way go on a day (each paid for that day,
        /// the city's waiting while it cannot pay), the state declares events
        /// whose losses reach the rule's threshold and settles its claims, and
        /// events with nothing left to do end. Returns what happened; the
        /// object is reused by the next step.
        /// </summary>
        public DamageDay Step(long day, IDamagePurse purse)
        {
            DamageDay d = m_Day;
            d.Clear();
            LastStepDay = day;
            List<DamageKey> done = null;

            // The kind chosen to go first (issue #767) only holds the rest back while it has repairs under way.
            bool focus = false;
            if (Priority != RepairPriority.None)
            {
                foreach (DamageRecord r in m_Records.Values)
                {
                    if (day >= r.StartDay && r.WorkDaysLeft > 0 && IsFirst(Priority, r))
                    {
                        focus = true;
                        break;
                    }
                }
            }

            // Those first are paid before the rest; within each pass, in key order.
            for (int pass = focus ? 0 : 1; pass < 2; pass++)
            {
                foreach (DamageRecord r in m_Records.Values)
                {
                    if (day < r.StartDay || r.WorkDaysLeft <= 0) continue;
                    bool first = focus && IsFirst(Priority, r);
                    if (focus && first != (pass == 0)) continue;
                    // The crews that moved to the first kind: the city's other repairs go on every other day.
                    if (focus && !first && r.CityPays && (day & 1) != 0) continue;
                    DamageState was = r.State;
                    bool worked = WorkADay(r, purse, d);
                    if (worked && first && r.WorkDaysLeft > 0) WorkADay(r, purse, d);
                    if (!worked)
                    {
                        r.WaitingDays++;
                        d.Waiting++;
                        continue;
                    }

                    if (r.WorkDaysLeft <= 0)
                    {
                        (done ??= new List<DamageKey>()).Add(r.Key);
                    }
                    else if (r.State != was)
                    {
                        d.Changed.Add(r);
                    }
                }
            }

            if (done != null)
            {
                foreach (DamageKey k in done)
                {
                    DamageRecord r = m_Records[k];
                    m_Records.Remove(k);
                    r.SeverityPermille = 0;
                    DamageEvent ev = Event(r.EventId);
                    if (ev != null) ev.Open--;
                    d.Repaired.Add(r);
                }

                Revision++;
            }

            StepFunds(day, purse, d);
            return d;
        }

        // One working day of a repair, paid for; false when the city cannot pay it.
        bool WorkADay(DamageRecord r, IDamagePurse purse, DamageDay d)
        {
            long due = DamageRules.Instalment(r.CostLeftCents, r.WorkDaysLeft);
            DamageEvent ev = Event(r.EventId);
            if (r.CityPays)
            {
                if (due > 0 && purse != null && !purse.TryPay(r, due)) return false;
                d.CityPaidCents += due;
                CityPaidTotalCents += due;
                if (ev != null) ev.CityPaidCents += due;
            }
            else
            {
                if (due > 0) purse?.OwnersPay(r, due);
                d.OwnersPaidCents += due;
                OwnersPaidTotalCents += due;
                if (ev != null) ev.OwnersPaidCents += due;
            }

            r.PaidCents += due;
            r.CostLeftCents -= due;
            r.WorkDaysLeft--;
            r.SeverityPermille = DamageRules.SeverityLeft(r.PeakPermille, r.WorkDays, r.WorkDaysLeft);
            return true;
        }

        void StepFunds(long day, IDamagePurse purse, DamageDay d)
        {
            RecoveryRule rule = Rule;
            List<int> ended = null;
            foreach (DamageEvent ev in m_Events.Values)
            {
                if (ev.Over) continue;
                if (!ev.Declared && rule.Helps && ev.LossCents >= rule.MinLossCents)
                {
                    ev.Declared = true;
                    ev.DeclaredDay = day;
                    ev.NextSettleDay = day + Math.Max(0, rule.DelayDays);
                    d.Declared.Add(ev);
                    Revision++;
                }

                bool settled = true;
                if (ev.Declared)
                {
                    long refund = Share(ev.CityPaidCents, rule.PublicShareBp) - ev.RefundedCents;
                    long aid = Share(ev.OwnersPaidCents, rule.PrivateAidBp) - ev.OwnerAidCents;
                    // Settled every SettleDays once the delay is over, and at once when the last repair is done.
                    bool due = day >= ev.NextSettleDay || (ev.Open <= 0 && day >= ev.DeclaredDay + Math.Max(0, rule.DelayDays));
                    if (due)
                    {
                        if (day >= ev.NextSettleDay) ev.NextSettleDay = day + DamageRules.SettleDays;
                        if (refund > 0)
                        {
                            purse?.Refund(rule, refund);
                            ev.RefundedCents += refund;
                            RefundedTotalCents += refund;
                            d.RefundedCents += refund;
                        }

                        if (aid > 0)
                        {
                            purse?.AidOwners(rule, aid);
                            ev.OwnerAidCents += aid;
                            OwnerAidTotalCents += aid;
                            d.OwnerAidCents += aid;
                        }

                        refund = aid = 0;
                    }

                    settled = refund <= 0 && aid <= 0;
                }

                if (ev.Open <= 0 && settled && day - ev.LastHitDay > DamageRules.JoinEventDays)
                {
                    ev.Over = true;
                    ev.OverDay = day;
                    d.Ended.Add(ev);
                    Revision++;
                }
            }

            // The history keeps the latest events over.
            int over = 0;
            foreach (DamageEvent ev in m_Events.Values)
            {
                if (ev.Over) over++;
            }

            foreach (DamageEvent ev in m_Events.Values)
            {
                if (over <= DamageRules.HistoryEvents) break;
                if (!ev.Over) continue;
                (ended ??= new List<int>()).Add(ev.Id);
                over--;
            }

            if (ended != null)
            {
                foreach (int id in ended) m_Events.Remove(id);
            }
        }

        static long Share(long cents, int bp) => cents <= 0 || bp <= 0 ? 0 : cents / 10_000 * bp + cents % 10_000 * bp / 10_000;

        public void Clear()
        {
            m_Records.Clear();
            m_Events.Clear();
            m_NextEventId = 1;
            LastStepDay = long.MinValue;
            WaitingNoticed = false;
            Priority = RepairPriority.None;
            LossTotalCents = CityPaidTotalCents = OwnersPaidTotalCents = RefundedTotalCents = OwnerAidTotalCents = 0;
            Revision++;
        }

        // ------------------------------------------------------------------ saving

        /// <summary>
        /// Layout 1: next event id, the last day stepped, the five totals, the events by id, then the
        /// records in key order. The recovery rule is not saved: it comes from the ruleset.
        /// Layout 2 (issue #535) adds <see cref="WaitingNoticed"/> at the end; layout 1 reads as not noticed.
        /// Layout 3 (issue #767) adds <see cref="Priority"/> after it; older layouts read as none first.
        /// </summary>
        public void Write(BinaryWriter o)
        {
            o.Write(m_NextEventId);
            o.Write(LastStepDay);
            o.Write(LossTotalCents);
            o.Write(CityPaidTotalCents);
            o.Write(OwnersPaidTotalCents);
            o.Write(RefundedTotalCents);
            o.Write(OwnerAidTotalCents);
            o.Write(m_Events.Count);
            foreach (DamageEvent e in m_Events.Values)
            {
                o.Write(e.Id);
                o.Write(e.DisasterId);
                o.Write((uint)e.Cause);
                o.Write(e.FirstDay);
                o.Write(e.LastHitDay);
                o.Write(e.X);
                o.Write(e.Z);
                o.Write(e.Damaged);
                o.Write(e.Unusable);
                o.Write(e.Destroyed);
                o.Write(e.Open);
                o.Write(e.PublicLossCents);
                o.Write(e.PrivateLossCents);
                o.Write(e.CityPaidCents);
                o.Write(e.OwnersPaidCents);
                o.Write(e.Declared);
                o.Write(e.DeclaredDay);
                o.Write(e.NextSettleDay);
                o.Write(e.RefundedCents);
                o.Write(e.OwnerAidCents);
                o.Write(e.Over);
                o.Write(e.OverDay);
            }

            o.Write(m_Records.Count);
            foreach (DamageRecord r in m_Records.Values)
            {
                o.Write((byte)r.Target);
                o.Write(r.Id);
                o.Write((uint)r.Cause);
                o.Write(r.EventId);
                o.Write(r.X);
                o.Write(r.Z);
                o.Write(r.SeverityPermille);
                o.Write(r.PeakPermille);
                o.Write(r.ValueCents);
                o.Write(r.Size);
                o.Write(r.CityPays);
                o.Write(r.DamagedDay);
                o.Write(r.StartDay);
                o.Write(r.WorkDays);
                o.Write(r.WorkDaysLeft);
                o.Write(r.CostLeftCents);
                o.Write(r.PaidCents);
                o.Write(r.WaitingDays);
                o.Write(r.Before);
                o.Write(r.Closed);
            }

            o.Write(WaitingNoticed);
            o.Write((byte)Priority);
        }

        public void Read(BinaryReader i, int version)
        {
            Clear();
            if (version < 1 || version > SaveVersion) throw new InvalidDataException($"damage: unknown layout {version}");
            m_NextEventId = Math.Max(1, i.ReadInt32());
            LastStepDay = i.ReadInt64();
            LossTotalCents = i.ReadInt64();
            CityPaidTotalCents = i.ReadInt64();
            OwnersPaidTotalCents = i.ReadInt64();
            RefundedTotalCents = i.ReadInt64();
            OwnerAidTotalCents = i.ReadInt64();
            int events = i.ReadInt32();
            for (int k = 0; k < events; k++)
            {
                var e = new DamageEvent
                {
                    Id = i.ReadInt32(), DisasterId = i.ReadInt32(), Cause = (DisasterHazard)i.ReadUInt32(), FirstDay = i.ReadInt64(), LastHitDay = i.ReadInt64(),
                    X = i.ReadSingle(), Z = i.ReadSingle(), Damaged = i.ReadInt32(), Unusable = i.ReadInt32(), Destroyed = i.ReadInt32(), Open = i.ReadInt32(),
                    PublicLossCents = i.ReadInt64(), PrivateLossCents = i.ReadInt64(), CityPaidCents = i.ReadInt64(), OwnersPaidCents = i.ReadInt64(),
                    Declared = i.ReadBoolean(), DeclaredDay = i.ReadInt64(), NextSettleDay = i.ReadInt64(), RefundedCents = i.ReadInt64(), OwnerAidCents = i.ReadInt64(),
                    Over = i.ReadBoolean(), OverDay = i.ReadInt64(),
                };
                m_Events[e.Id] = e;
                m_NextEventId = Math.Max(m_NextEventId, e.Id + 1);
            }

            int records = i.ReadInt32();
            for (int k = 0; k < records; k++)
            {
                var r = new DamageRecord
                {
                    Target = (DamageTarget)i.ReadByte(), Id = i.ReadUInt64(), Cause = (DisasterHazard)i.ReadUInt32(), EventId = i.ReadInt32(),
                    X = i.ReadSingle(), Z = i.ReadSingle(), SeverityPermille = i.ReadInt32(), PeakPermille = i.ReadInt32(), ValueCents = i.ReadInt64(),
                    Size = i.ReadSingle(), CityPays = i.ReadBoolean(), DamagedDay = i.ReadInt64(), StartDay = i.ReadInt64(), WorkDays = i.ReadInt32(),
                    WorkDaysLeft = i.ReadInt32(), CostLeftCents = i.ReadInt64(), PaidCents = i.ReadInt64(), WaitingDays = i.ReadInt32(),
                    Before = i.ReadInt32(), Closed = i.ReadBoolean(),
                };
                m_Records[r.Key] = r;
            }

            if (version >= 2) WaitingNoticed = i.ReadBoolean();
            if (version >= 3)
            {
                byte priority = i.ReadByte();
                if (priority > (byte)RepairPriority.CityHousing) throw new InvalidDataException($"damage: unknown repair priority {priority}");
                Priority = (RepairPriority)priority;
            }

            Revision++;
        }
    }
}
