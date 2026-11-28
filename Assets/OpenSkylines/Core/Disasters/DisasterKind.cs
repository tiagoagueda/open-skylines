using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Disasters
{
    /// <summary>What a disaster does to what it reaches; damage, warnings and response read it.</summary>
    [Flags]
    public enum DisasterHazard : uint
    {
        None = 0,

        /// <summary>Water standing or flowing where it should not (floods, a tsunami, a dam break).</summary>
        Water = 1 << 0,

        /// <summary>The ground shaking (an earthquake, a meteor's shock).</summary>
        Shaking = 1 << 1,

        /// <summary>Fire (a wildfire, fires after a quake or a lightning strike).</summary>
        Fire = 1 << 2,

        /// <summary>Wind (storms, a tornado).</summary>
        Wind = 1 << 3,

        /// <summary>The ground moving or giving way (landslides, subsidence, lava).</summary>
        Ground = 1 << 4,

        /// <summary>A blow from outside: a meteor's impact, a monster's feet.</summary>
        Impact = 1 << 5,

        /// <summary>Ash on roofs, roads and in the air.</summary>
        Ash = 1 << 6,

        /// <summary>Illness among people (an epidemic).</summary>
        Disease = 1 << 7,

        /// <summary>Too little water (drought).</summary>
        Dryness = 1 << 8,
    }

    /// <summary>Why a disaster happened.</summary>
    public enum DisasterOrigin : byte
    {
        /// <summary>By itself, from the scheduler, at the setup's frequency.</summary>
        Natural = 0,

        /// <summary>Set off by hand in god mode (<c>Cheats.GodModeDisasters</c>, issue #343).</summary>
        ByHand = 1,

        /// <summary>Brought on by another disaster (<see cref="Disaster.CauseId"/>): a tsunami after an offshore quake.</summary>
        Chained = 2,

        /// <summary>A scenario's script or the game's own code (a scripted event).</summary>
        Scripted = 3,
    }

    /// <summary>
    /// The phases every disaster goes through, in order (docs/design/DISASTERS.md).
    /// A phase may last no time at all (an earthquake has no warning).
    /// </summary>
    public enum DisasterPhase : byte
    {
        /// <summary>Coming: it can be foreseen (a storm forecast) but has not struck. Warning systems (#357) decide who knows.</summary>
        Warning = 0,

        /// <summary>Striking now: damage happens.</summary>
        Impact = 1,

        /// <summary>Struck; the response, the clean-up and the counting of losses go on.</summary>
        Aftermath = 2,

        /// <summary>Over: kept only in the history.</summary>
        Over = 3,
    }

    /// <summary>Where a disaster is: a point on the map, how far it reaches, and an optional thing it is about (a dam's id).</summary>
    public struct DisasterPlace : IEquatable<DisasterPlace>
    {
        /// <summary>Metres east and north on the map.</summary>
        public float X, Z;

        /// <summary>How far from (X, Z) it reaches, metres; 0 lets the kind decide (<see cref="DisasterKind.RadiusM"/>).</summary>
        public float RadiusM;

        /// <summary>The id of the thing it happens to (a dam, a river reach, a volcano), or -1.</summary>
        public int TargetId;

        public DisasterPlace(float x, float z, float radiusM = 0f, int targetId = -1)
        {
            X = x;
            Z = z;
            RadiusM = radiusM;
            TargetId = targetId;
        }

        public readonly bool Equals(DisasterPlace o) => X == o.X && Z == o.Z && RadiusM == o.RadiusM && TargetId == o.TargetId;

        public override readonly bool Equals(object obj) => obj is DisasterPlace o && Equals(o);

        public override readonly int GetHashCode() => X.GetHashCode() ^ Z.GetHashCode() * 31 ^ TargetId * 17;
    }

    /// <summary>
    /// One kind of disaster (an earthquake, a river flood): its name, how
    /// often it happens for real, where it can happen, how it unfolds and
    /// what it does. Kinds are stateless: what one disaster of the kind holds
    /// is on its <see cref="Disaster"/> (<see cref="Disaster.Data"/>, saved
    /// through <see cref="WriteData"/>). Register a kind with
    /// <see cref="DisasterRegistry"/>: every concrete subclass with a
    /// parameterless constructor in an OpenSkylines assembly is found by
    /// itself. The API is described in docs/design/DISASTERS.md; keep it stable.
    /// </summary>
    public abstract class DisasterKind
    {
        /// <summary>Stable id, saved: lower case, dots for families ("flood.river"). See the table of ids in DISASTERS.md.</summary>
        public abstract string Id { get; }

        /// <summary>The player's name for it, in English, marked for translation (<c>Translations.Mark("Earthquake")</c>).</summary>
        public abstract string Name { get; }

        /// <summary>What it does to what it reaches.</summary>
        public virtual DisasterHazard Hazards => DisasterHazard.None;

        /// <summary>
        /// Disasters of this kind a year, at the realistic frequency (1), on a
        /// map where it can happen (<see cref="Needs"/>). The frequency
        /// weight: the setup's frequency and the ruleset multiply it. 0 for a
        /// kind that never happens by itself.
        /// </summary>
        public virtual double YearlyRate => 0d;

        /// <summary>Only by hand in god mode, never by itself (a giant monster).</summary>
        public virtual bool GodModeOnly => false;

        /// <summary>
        /// Map features (<see cref="DisasterFeatures"/>) of which the map needs
        /// at least one for it to happen by itself; empty for anywhere.
        /// </summary>
        public virtual IReadOnlyList<string> Needs => Array.Empty<string>();

        /// <summary>At most this many of the kind at once (natural ones; by hand ignores it).</summary>
        public virtual int MaxActive => 1;

        /// <summary>Whether it can happen by itself on this map.</summary>
        public virtual bool AllowedAt(DisasterSite site)
        {
            IReadOnlyList<string> needs = Needs;
            if (needs == null || needs.Count == 0) return true;
            if (site == null) return false;
            foreach (string f in needs)
            {
                if (site.Has(f)) return true;
            }

            return false;
        }

        /// <summary>Disasters a year here at frequency 1 (<see cref="YearlyRate"/> where allowed). Override to scale with the place (more coast, more risk).</summary>
        public virtual double RateAt(DisasterSite site) => !GodModeOnly && AllowedAt(site) ? YearlyRate : 0d;

        /// <summary>A severity, 0 (barely) to 1 (the worst the kind does): small ones are common, big ones rare.</summary>
        public virtual double DrawSeverity(ref DisasterRandom random) => Math.Pow(random.NextDouble(), 2.5);

        /// <summary>
        /// Where one of this severity happens: by default a spot of the first
        /// needed feature the map has (weighted), else anywhere on the map.
        /// False when there is nowhere for it.
        /// </summary>
        public virtual bool TryPlace(DisasterSite site, double severity, ref DisasterRandom random, out DisasterPlace place)
        {
            place = default;
            if (site == null) return false;
            IReadOnlyList<string> needs = Needs;
            if (needs != null && needs.Count > 0)
            {
                foreach (string f in needs)
                {
                    if (site.TryPick(f, ref random, out DisasterSpot spot))
                    {
                        place = new DisasterPlace(spot.X, spot.Z, RadiusM(severity), spot.TargetId);
                        return true;
                    }
                }

                return false;
            }

            if (site.MaxX <= site.MinX || site.MaxZ <= site.MinZ) return false;
            place = new DisasterPlace(random.NextFloat(site.MinX, site.MaxX), random.NextFloat(site.MinZ, site.MaxZ), RadiusM(severity));
            return true;
        }

        /// <summary>How long before it strikes it can be foreseen at best, calendar ms (a storm: days; a quake: 0).</summary>
        public virtual long LeadTimeMs(double severity) => 0;

        /// <summary>How long it strikes for, calendar ms.</summary>
        public virtual long ImpactMs(double severity) => DisasterTime.Hour;

        /// <summary>How long the aftermath lasts before it is over, calendar ms.</summary>
        public virtual long AftermathMs(double severity) => 7 * DisasterTime.Day;

        /// <summary>How far it reaches from its place, metres, when the place does not say.</summary>
        public virtual float RadiusM(double severity) => (float)(300 + 2_700 * Clamp01(severity));

        /// <summary>
        /// How hard it hits at a point now, 0 (not at all) to 1: what damage,
        /// evacuation and response read. By default only while it strikes, the
        /// severity falling off to 0 at the radius. Override for a real
        /// footprint (a flood's depth, a tornado's path).
        /// </summary>
        public virtual float IntensityAt(Disaster d, float x, float z, long nowMs)
        {
            if (d == null || d.Phase != DisasterPhase.Impact) return 0f;
            float r = d.Place.RadiusM > 0 ? d.Place.RadiusM : RadiusM(d.Severity);
            if (r <= 0) return 0f;
            float dx = x - d.Place.X, dz = z - d.Place.Z;
            float dist = (float)Math.Sqrt(dx * dx + dz * dz);
            if (dist >= r) return 0f;
            float fall = 1f - dist / r;
            return (float)Clamp01(d.Severity) * fall * fall * (3f - 2f * fall);
        }

        /// <summary>Whether it posts its own notices (else the disaster session posts a plain one for each phase).</summary>
        public virtual bool PostsOwnNotices => false;

        /// <summary>
        /// Whether it takes its own dead and hurt from the households (issue
        /// #580: the earthquake, tornado, tsunami, meteor, monster and floods): the
        /// disaster response (#359) then draws no one hurt of its own for it,
        /// and answers the kind's toll.
        /// </summary>
        public virtual bool CountsOwnCasualties => false;

        // ------------------------------------------------------------------ the disaster's life, main thread

        /// <summary>Just made, in the warning phase (lead time may be 0: <see cref="OnImpact"/> follows at once). Set <see cref="Disaster.Data"/> here.</summary>
        public virtual void OnScheduled(Disaster d, DisasterContext ctx) { }

        /// <summary>It strikes: start the damage (a quake's shaking, a flood's water, a fire's first cells).</summary>
        public virtual void OnImpact(Disaster d, DisasterContext ctx) { }

        /// <summary>Each scheduler step while it strikes or in its aftermath (<see cref="Disaster.Phase"/> says which).</summary>
        public virtual void OnStep(Disaster d, DisasterContext ctx) { }

        /// <summary>It stopped striking.</summary>
        public virtual void OnAftermath(Disaster d, DisasterContext ctx) { }

        /// <summary>It is over: undo what should not stay (flood bodies that drained).</summary>
        public virtual void OnOver(Disaster d, DisasterContext ctx) { }

        // ------------------------------------------------------------------ saving

        /// <summary>Saves <see cref="Disaster.Data"/>. Written in a block of its own, so a kind that is gone is skipped.</summary>
        public virtual void WriteData(Disaster d, BinaryWriter w) { }

        /// <summary>Reads what <see cref="WriteData"/> wrote (<paramref name="length"/> bytes).</summary>
        public virtual void ReadData(Disaster d, BinaryReader r, int length) { }

        public override string ToString() => Id;

        internal static double Clamp01(double v) => v < 0 ? 0 : v > 1 ? 1 : double.IsNaN(v) ? 0 : v;
    }

    /// <summary>The ids of the game's disaster kinds (saved: never change one). See docs/design/DISASTERS.md "Ids".</summary>
    public static class DisasterIds
    {
        public const string RiverFlood = "flood.river";         // #344
        public const string CoastalFlood = "flood.coastal";     // #345
        public const string Earthquake = "earthquake";          // #346
        public const string Wildfire = "wildfire";              // #347
        public const string Storm = "storm";                    // #348
        public const string Tornado = "tornado";                // #349
        public const string Landslide = "landslide";            // #350
        public const string Drought = "drought";                // #351
        public const string Tsunami = "tsunami";                // #352
        public const string Epidemic = "epidemic";              // #353
        public const string Volcano = "volcano";                // #354
        public const string Meteor = "meteor";                  // #355
        public const string Monster = "monster";                // #356
        public const string DamBreak = "dam.break";             // #401, on DamSafetySession.Break
    }

    /// <summary>Calendar spans in milliseconds, for kinds' timings.</summary>
    public static class DisasterTime
    {
        public const long Minute = 60_000L;
        public const long Hour = 60 * Minute;
        public const long Day = 24 * Hour;

        /// <summary>Hours in a mean year (365.25 days).</summary>
        public const double HoursPerYear = 8_766d;
    }

    /// <summary>
    /// What a kind's callbacks get: the scheduler (to start chained
    /// disasters, report losses), the time, the map's site and a random stream.
    /// </summary>
    public sealed class DisasterContext
    {
        public DisasterScheduler Scheduler { get; internal set; }

        /// <summary>Calendar ms now.</summary>
        public long NowMs { get; internal set; }

        /// <summary>Calendar ms since the last step (0 on the step a disaster starts).</summary>
        public long ElapsedMs { get; internal set; }

        public DisasterSite Site => Scheduler?.Site;

        /// <summary>A random stream for this disaster at this time, the same on every machine; <paramref name="salt"/> tells draws apart.</summary>
        public DisasterRandom Random(Disaster d, uint salt = 0) =>
            DisasterRandom.For(Scheduler?.Seed ?? 0, DisasterScheduler.StreamId ^ 0x0F0F0F0Fu ^ salt, NowMs / DisasterTime.Minute, (ulong)(d?.Id ?? 0));
    }

    /// <summary>
    /// A small deterministic random stream (SplitMix64), the same on every
    /// machine and in plain .NET. Keyed like <c>SimRandom.ForKey</c>.
    /// </summary>
    public struct DisasterRandom
    {
        ulong m_State;

        public DisasterRandom(ulong seed) => m_State = seed;

        /// <summary>The stream for (seed, stream id, period, key).</summary>
        public static DisasterRandom For(uint seed, uint streamId, long period, ulong key)
        {
            ulong a = Mix(((ulong)seed << 32 | streamId) ^ 0x9E3779B97F4A7C15UL);
            ulong b = Mix(a ^ (ulong)period * 0xBF58476D1CE4E5B9UL);
            return new DisasterRandom(Mix(b ^ key * 0x94D049BB133111EBUL));
        }

        public ulong NextULong()
        {
            m_State += 0x9E3779B97F4A7C15UL;
            return Mix(m_State);
        }

        /// <summary>[0, 1).</summary>
        public double NextDouble() => (NextULong() >> 11) * (1.0 / (1UL << 53));

        /// <summary>[min, max).</summary>
        public float NextFloat(float min, float max) => min + (float)NextDouble() * (max - min);

        /// <summary>[0, count).</summary>
        public int NextInt(int count) => count <= 0 ? 0 : (int)(NextDouble() * count);

        static ulong Mix(ulong z)
        {
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        /// <summary>A stable 32-bit hash of a kind's id (FNV-1a), so each kind's draws do not depend on which others exist.</summary>
        public static uint HashId(string id)
        {
            uint h = 2166136261u;
            if (id != null)
            {
                foreach (char c in id)
                {
                    h ^= c;
                    h *= 16777619u;
                }
            }

            return h;
        }
    }
}
