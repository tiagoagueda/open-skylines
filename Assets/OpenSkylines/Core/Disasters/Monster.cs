using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Disasters
{
    /// <summary>
    /// A giant creature of god mode's monster attack (issue #356,
    /// docs/design/DISASTERS.md "Giant-monster attack"): how big it is, how it
    /// walks and which model draws it. The game's creatures are its own,
    /// original designs (Tools/assets/creatures.py); a mod may add others
    /// with <see cref="Register"/>.
    /// </summary>
    public sealed class MonsterSpecies
    {
        /// <summary>Stable id, saved.</summary>
        public string Id;

        /// <summary>The player's name for it, in English, marked for translation.</summary>
        public string Name;

        /// <summary>The model that draws it, "package/asset" (a prop whose id starts <see cref="MonsterSpecies.AssetPrefix"/>).</summary>
        public string Asset;

        /// <summary>Its length nose to tail and width across the legs, metres: the ground it covers.</summary>
        public float LengthM, WidthM;

        /// <summary>Walking speed, metres a second of the movement clock.</summary>
        public float WalkMs;

        /// <summary>One stride (a foot back where it was), metres: its legs swing once a stride.</summary>
        public float StrideM;

        /// <summary>How fast it turns, degrees a second.</summary>
        public float TurnDegreesPerS;

        /// <summary>How long it roams the place it came for, seconds of walking.</summary>
        public float RampageS;

        /// <summary>How far from the place it came for it roams, metres.</summary>
        public float RoamM;

        /// <summary>How far out to sea it rises (and goes back to), metres from the shore.</summary>
        public float OffshoreM;

        /// <summary>Props whose id starts with this are creatures: drawn by the disaster, never in the props menu.</summary>
        public const string AssetPrefix = "creature-";

        /// <summary>
        /// The Lodomar (from the Portuguese "lodo", mud, and "mar", the sea):
        /// a beast of estuary mud the height of a tower block, on four pillar
        /// legs, a ridge of basalt columns down its back and three pale eyes
        /// across a broad, flat head. The game's own creature.
        /// </summary>
        public static readonly MonsterSpecies Lodomar = new MonsterSpecies
        {
            Id = "lodomar",
            Name = Localization.Translations.Mark("Lodomar"),
            Asset = "core.creatures/creature-lodomar",
            LengthM = 126f,
            WidthM = 35f,
            WalkMs = 6f,
            StrideM = 30f,
            TurnDegreesPerS = 12f,
            RampageS = 240f,
            RoamM = 450f,
            OffshoreM = 500f,
        };

        static readonly SortedDictionary<string, MonsterSpecies> s_All = new SortedDictionary<string, MonsterSpecies>(StringComparer.Ordinal)
        {
            [Lodomar.Id] = Lodomar,
        };

        /// <summary>Every species, by id.</summary>
        public static IEnumerable<MonsterSpecies> All => s_All.Values;

        /// <summary>The species of an id; the Lodomar for an unknown one (a mod's that is gone).</summary>
        public static MonsterSpecies Find(string id) => id != null && s_All.TryGetValue(id, out MonsterSpecies s) ? s : Lodomar;

        /// <summary>Adds or replaces a species (a mod's creature).</summary>
        public static void Register(MonsterSpecies species)
        {
            if (species == null || string.IsNullOrEmpty(species.Id)) throw new ArgumentException("A species needs an id.", nameof(species));
            s_All[species.Id] = species;
        }
    }

    /// <summary>Where a monster is in its attack.</summary>
    public enum MonsterStage : byte
    {
        /// <summary>Rising from the sea (or walking in from the edge of the map) towards the place it came for.</summary>
        Arriving = 0,

        /// <summary>Roaming round that place.</summary>
        Rampaging = 1,

        /// <summary>Going back where it came from.</summary>
        Leaving = 2,

        /// <summary>Gone: the attack is over.</summary>
        Gone = 3,
    }

    /// <summary>One foot coming down: where, how wide, and which foot (0 front left, 1 hind right, 2 front right, 3 hind left).</summary>
    public struct MonsterFootfall
    {
        public float X, Z, RadiusM;
        public byte Foot;
    }

    /// <summary>
    /// One monster's walk (issue #356): it rises offshore of the coast
    /// nearest the place it came for (or walks in from the nearest edge of a
    /// map without a coast), walks there, roams round it from one spot to the
    /// next for <see cref="MonsterSpecies.RampageS"/>, then walks back where
    /// it came from and is gone. Every choice comes from a
    /// <see cref="DisasterRandom"/> stream, so a replay walks the same way.
    /// What it treads on is <see cref="IntensityAt"/>: the ground under its
    /// body, swept along its last step; damage reads that (issue #360).
    /// Plain data, saved by <see cref="Write"/>.
    /// </summary>
    public sealed class MonsterWalk
    {
        public string SpeciesId = MonsterSpecies.Lodomar.Id;
        public MonsterStage Stage;

        /// <summary>Where it is, metres; where it was at the start of its last step.</summary>
        public float X, Z, PrevX, PrevZ;

        /// <summary>Which way it faces, radians clockwise from north (+Z).</summary>
        public float Yaw;

        /// <summary>The place it came for, where it rose (and goes back to), and where it is heading now.</summary>
        public float TargetX, TargetZ, EntryX, EntryZ, GoalX, GoalZ;

        /// <summary>Metres walked so far (its legs swing by it).</summary>
        public double Travelled;

        /// <summary>Seconds of roaming left, and how far round the target it roams, metres.</summary>
        public float RampageLeftS, RoamM;

        /// <summary>Feet that have come down so far.</summary>
        public int Footfalls;

        /// <summary>Its seconds of walking so far.</summary>
        public double AgeS;

        /// <summary>The longest an attack lasts, seconds of walking, whatever happens (a goal it cannot reach).</summary>
        public const double MaxAgeS = 3_600;

        /// <summary>Close enough to a goal to count as there, metres.</summary>
        public const float ArriveM = 25f;

        public MonsterSpecies Species => MonsterSpecies.Find(SpeciesId);

        public bool Gone => Stage == MonsterStage.Gone;

        /// <summary>
        /// A monster of <paramref name="species"/> coming for (targetX, targetZ)
        /// on a map of <paramref name="site"/>'s bounds: it rises offshore of
        /// the coast spot nearest the target (<see cref="DisasterFeatures.Coast"/>),
        /// else at the nearest edge of the map. A worse attack (<paramref name="severity"/>,
        /// 0 to 1) roams longer and wider: half to one and a half times the
        /// species' <see cref="MonsterSpecies.RampageS"/> and <see cref="MonsterSpecies.RoamM"/>.
        /// </summary>
        public static MonsterWalk Begin(MonsterSpecies species, DisasterSite site, float targetX, float targetZ, double severity = 0.5)
        {
            species ??= MonsterSpecies.Lodomar;
            float scale = 0.5f + (float)DisasterKind.Clamp01(severity);
            var w = new MonsterWalk
            {
                SpeciesId = species.Id,
                Stage = MonsterStage.Arriving,
                RampageLeftS = species.RampageS * scale,
                RoamM = species.RoamM * scale,
            };
            if (site != null && site.MaxX > site.MinX && site.MaxZ > site.MinZ)
            {
                targetX = Clamp(targetX, site.MinX, site.MaxX);
                targetZ = Clamp(targetZ, site.MinZ, site.MaxZ);
            }

            w.TargetX = targetX;
            w.TargetZ = targetZ;
            (w.EntryX, w.EntryZ) = EntryFor(species, site, targetX, targetZ);
            w.X = w.PrevX = w.SweptX = w.EntryX;
            w.Z = w.PrevZ = w.SweptZ = w.EntryZ;
            w.GoalX = targetX;
            w.GoalZ = targetZ;
            w.Yaw = (float)Math.Atan2(targetX - w.X, targetZ - w.Z);
            return w;
        }

        /// <summary>Where a monster coming for (x, z) rises: offshore of the nearest coast, else the nearest edge of the map.</summary>
        public static (float x, float z) EntryFor(MonsterSpecies species, DisasterSite site, float x, float z)
        {
            if (site == null) return (x, z);
            IReadOnlyList<DisasterSpot> coast = site.SpotsOf(DisasterFeatures.Coast);
            if (coast.Count > 0)
            {
                DisasterSpot best = coast[0];
                double bestD = double.MaxValue;
                foreach (DisasterSpot s in coast)
                {
                    double d = Sq(s.X - x) + Sq(s.Z - z);
                    if (d < bestD)
                    {
                        bestD = d;
                        best = s;
                    }
                }

                // Out to sea: on from the shore, away from the target.
                float dx = best.X - x, dz = best.Z - z;
                float len = (float)Math.Sqrt(dx * dx + dz * dz);
                if (len < 1f)
                {
                    dx = 0f;
                    dz = 1f;
                    len = 1f;
                }

                float ex = best.X + dx / len * species.OffshoreM, ez = best.Z + dz / len * species.OffshoreM;
                return site.MaxX > site.MinX ? (Clamp(ex, site.MinX, site.MaxX), Clamp(ez, site.MinZ, site.MaxZ)) : (ex, ez);
            }

            if (!(site.MaxX > site.MinX && site.MaxZ > site.MinZ)) return (x, z);
            // The nearest edge, straight out from the target.
            float west = x - site.MinX, east = site.MaxX - x, south = z - site.MinZ, north = site.MaxZ - z;
            float least = Math.Min(Math.Min(west, east), Math.Min(south, north));
            if (least == west) return (site.MinX, z);
            if (least == east) return (site.MaxX, z);
            if (least == south) return (x, site.MinZ);
            return (x, site.MaxZ);
        }

        /// <summary>
        /// Walks for <paramref name="seconds"/> (of the movement clock): turns
        /// towards its goal, steps forwards, picks the next spot to roam when
        /// it gets there, and adds each foot that comes down to
        /// <paramref name="footfalls"/> (may be null).
        /// </summary>
        public void Step(double seconds, ref DisasterRandom random, List<MonsterFootfall> footfalls = null)
        {
            PrevX = X;
            PrevZ = Z;
            if (Stage == MonsterStage.Gone || !(seconds > 0)) return;
            MonsterSpecies s = Species;
            AgeS += seconds;
            if (AgeS > MaxAgeS)
            {
                Stage = MonsterStage.Gone;
                return;
            }

            // Short sub-steps, so a long step (a slow frame, a fast pace) walks the same path.
            const double SubS = 0.5;
            while (seconds > 1e-9 && Stage != MonsterStage.Gone)
            {
                double dt = Math.Min(SubS, seconds);
                seconds -= dt;
                SubStep(s, dt, ref random, footfalls);
            }
        }

        void SubStep(MonsterSpecies s, double dt, ref DisasterRandom random, List<MonsterFootfall> footfalls)
        {
            float dx = GoalX - X, dz = GoalZ - Z;
            float dist = (float)Math.Sqrt(dx * dx + dz * dz);
            if (dist <= ArriveM)
            {
                Arrived(s, ref random);
                return;
            }

            // Turn towards the goal; walk on while roughly facing it, slower while turning round.
            float want = (float)Math.Atan2(dx, dz);
            float diff = WrapPi(want - Yaw);
            float maxTurn = (float)(s.TurnDegreesPerS * Math.PI / 180.0 * dt);
            Yaw = WrapPi(Yaw + Math.Max(-maxTurn, Math.Min(maxTurn, diff)));
            float pace = Math.Abs(diff) > Math.PI / 2 ? 0.35f : 1f;
            float step = (float)Math.Min(dist, s.WalkMs * pace * dt);
            double before = Travelled;
            X += (float)Math.Sin(Yaw) * step;
            Z += (float)Math.Cos(Yaw) * step;
            Travelled += step;
            if (Stage == MonsterStage.Rampaging) RampageLeftS -= (float)dt;
            if (Stage == MonsterStage.Rampaging && RampageLeftS <= 0f) Leave();

            // A foot comes down every quarter stride, in a walking order round the four.
            double quarter = s.StrideM / 4.0;
            if (quarter <= 0) return;
            long a = (long)Math.Floor(before / quarter), b = (long)Math.Floor(Travelled / quarter);
            for (long n = a + 1; n <= b; n++)
            {
                Footfalls++;
                footfalls?.Add(FootAt(s, (byte)(n & 3)));
            }
        }

        void Arrived(MonsterSpecies s, ref DisasterRandom random)
        {
            switch (Stage)
            {
                case MonsterStage.Arriving:
                    Stage = MonsterStage.Rampaging;
                    NextRoam(s, ref random);
                    break;
                case MonsterStage.Rampaging:
                    if (RampageLeftS <= 0f) Leave();
                    else NextRoam(s, ref random);
                    break;
                case MonsterStage.Leaving:
                    Stage = MonsterStage.Gone;
                    break;
            }
        }

        void NextRoam(MonsterSpecies s, ref DisasterRandom random)
        {
            // A spot round the target, at least a body length from where it stands, so it keeps moving.
            for (int i = 0; i < 8; i++)
            {
                double angle = random.NextDouble() * 2 * Math.PI;
                double r = (RoamM > 0 ? RoamM : s.RoamM) * Math.Sqrt(random.NextDouble());
                float gx = TargetX + (float)(Math.Sin(angle) * r), gz = TargetZ + (float)(Math.Cos(angle) * r);
                if (Sq(gx - X) + Sq(gz - Z) >= Sq(s.LengthM) || i == 7)
                {
                    GoalX = gx;
                    GoalZ = gz;
                    return;
                }
            }
        }

        /// <summary>Stops roaming and heads back where it rose.</summary>
        public void Leave()
        {
            if (Stage == MonsterStage.Gone) return;
            Stage = MonsterStage.Leaving;
            RampageLeftS = 0f;
            GoalX = EntryX;
            GoalZ = EntryZ;
        }

        MonsterFootfall FootAt(MonsterSpecies s, byte foot)
        {
            // Feet: front left, hind right, front right, hind left. Left is +X in the model, east of a creature facing north.
            float along = foot == 0 || foot == 2 ? s.LengthM * 0.16f : -s.LengthM * 0.17f;
            float across = foot == 0 || foot == 3 ? s.WidthM * 0.32f : -s.WidthM * 0.32f;
            float sin = (float)Math.Sin(Yaw), cos = (float)Math.Cos(Yaw);
            // Forward is (sin, cos); the creature's left (+X of the model) is (cos, -sin) once turned.
            return new MonsterFootfall
            {
                X = X + sin * along + cos * across,
                Z = Z + cos * along - sin * across,
                RadiusM = s.WidthM * 0.2f,
                Foot = foot,
            };
        }

        /// <summary>
        /// How hard it treads at a point, 0 to 1: 1 under its body (a capsule
        /// as long and wide as it is, swept from where it was at the start of
        /// its last step to where it is now), falling to 0 a half width beyond.
        /// 0 once gone.
        /// </summary>
        public float IntensityAt(float x, float z) => Stage == MonsterStage.Gone ? 0f : Trodden(x, z, PrevX, PrevZ);

        /// <summary>Where the last damage pass left it (<see cref="MarkSwept"/>), metres.</summary>
        public float SweptX, SweptZ;

        /// <summary>How far it has walked since the last damage pass, metres.</summary>
        public float SweptM => (float)Math.Sqrt(Sq(X - SweptX) + Sq(Z - SweptZ));

        /// <summary>
        /// Like <see cref="IntensityAt"/>, but over all the ground it has
        /// covered since the last damage pass (<see cref="MarkSwept"/>), so a
        /// pass every few steps misses nothing it walked over. Not 0 once gone:
        /// the last pass still counts what it trod on the way out.
        /// </summary>
        public float SweptIntensityAt(float x, float z) => Trodden(x, z, SweptX, SweptZ);

        /// <summary>The ground <see cref="SweptIntensityAt"/> covers, metres: (minX, minZ, maxX, maxZ).</summary>
        public (float minX, float minZ, float maxX, float maxZ) SweptBounds()
        {
            MonsterSpecies s = Species;
            float reach = s.LengthM * 0.5f + s.WidthM * 0.75f;
            return (Math.Min(SweptX, X) - reach, Math.Min(SweptZ, Z) - reach, Math.Max(SweptX, X) + reach, Math.Max(SweptZ, Z) + reach);
        }

        /// <summary>A damage pass is done: the next one starts from here.</summary>
        public void MarkSwept()
        {
            SweptX = X;
            SweptZ = Z;
        }

        float Trodden(float x, float z, float fromX, float fromZ)
        {
            MonsterSpecies s = Species;
            float half = s.LengthM * 0.5f, r = s.WidthM * 0.5f;
            float fx = (float)Math.Sin(Yaw), fz = (float)Math.Cos(Yaw);
            // The body's axis, swept: from the tail where it was to the head where it is.
            float ax = fromX - fx * half, az = fromZ - fz * half;
            float bx = X + fx * half, bz = Z + fz * half;
            float d = DistanceToSegment(x, z, ax, az, bx, bz);
            if (d <= r) return 1f;
            float fall = r * 0.5f;
            if (d >= r + fall) return 0f;
            float t = 1f - (d - r) / fall;
            return t * t * (3f - 2f * t);
        }

        static float DistanceToSegment(float px, float pz, float ax, float az, float bx, float bz)
        {
            float vx = bx - ax, vz = bz - az;
            float len2 = vx * vx + vz * vz;
            float t = len2 > 1e-6f ? ((px - ax) * vx + (pz - az) * vz) / len2 : 0f;
            t = t < 0f ? 0f : t > 1f ? 1f : t;
            float cx = ax + vx * t - px, cz = az + vz * t - pz;
            return (float)Math.Sqrt(cx * cx + cz * cz);
        }

        static float WrapPi(double a)
        {
            while (a > Math.PI) a -= 2 * Math.PI;
            while (a < -Math.PI) a += 2 * Math.PI;
            return (float)a;
        }

        static float Clamp(float v, float lo, float hi) => v < lo ? lo : v > hi ? hi : v;

        static double Sq(double v) => v * v;

        // ------------------------------------------------------------------ saving

        /// <summary>The layout version <see cref="Write"/> writes.</summary>
        public const int DataVersion = 1;

        public void Write(BinaryWriter w)
        {
            w.Write((byte)DataVersion);
            w.Write(SpeciesId ?? string.Empty);
            w.Write((byte)Stage);
            w.Write(X);
            w.Write(Z);
            w.Write(PrevX);
            w.Write(PrevZ);
            w.Write(Yaw);
            w.Write(TargetX);
            w.Write(TargetZ);
            w.Write(EntryX);
            w.Write(EntryZ);
            w.Write(GoalX);
            w.Write(GoalZ);
            w.Write(Travelled);
            w.Write(RampageLeftS);
            w.Write(RoamM);
            w.Write(Footfalls);
            w.Write(AgeS);
            w.Write(SweptX);
            w.Write(SweptZ);
        }

        public static MonsterWalk Read(BinaryReader r)
        {
            int version = r.ReadByte();
            if (version != DataVersion) throw new InvalidDataException($"Unknown monster data version {version}.");
            return new MonsterWalk
            {
                SpeciesId = r.ReadString(),
                Stage = (MonsterStage)r.ReadByte(),
                X = r.ReadSingle(),
                Z = r.ReadSingle(),
                PrevX = r.ReadSingle(),
                PrevZ = r.ReadSingle(),
                Yaw = r.ReadSingle(),
                TargetX = r.ReadSingle(),
                TargetZ = r.ReadSingle(),
                EntryX = r.ReadSingle(),
                EntryZ = r.ReadSingle(),
                GoalX = r.ReadSingle(),
                GoalZ = r.ReadSingle(),
                Travelled = r.ReadDouble(),
                RampageLeftS = r.ReadSingle(),
                RoamM = r.ReadSingle(),
                Footfalls = r.ReadInt32(),
                AgeS = r.ReadDouble(),
                SweptX = r.ReadSingle(),
                SweptZ = r.ReadSingle(),
            };
        }
    }

    /// <summary>
    /// The giant-monster attack (issue #356, docs/design/DISASTERS.md
    /// "Giant-monster attack"): an unrealistic disaster, only ever set off by
    /// hand in god mode (<see cref="GodModeOnly"/>, through
    /// <c>TriggerDisasterCommand</c>), never by the scheduler. A
    /// <see cref="MonsterSpecies.Lodomar"/> rises from the sea nearest the
    /// place (or walks in from the edge of the map), roams round it and goes
    /// back; it strikes for as long as it walks, and treads down what is under
    /// it (<see cref="IntensityAt"/>, an <see cref="DisasterHazard.Impact"/>).
    /// It walks on the movement clock, at its own speed whatever the
    /// calendar's pace. Its walk is the disaster's <see cref="Disaster.Data"/>.
    /// </summary>
    public sealed class MonsterKind : DisasterKind
    {
        public override string Id => DisasterIds.Monster;

        public override string Name => Localization.Translations.Mark("Giant monster");

        public override DisasterHazard Hazards => DisasterHazard.Impact;

        public override bool GodModeOnly => true;

        /// <summary>The people in what it treads on, from the households (issue #580, <c>MonsterAttackSystem</c>).</summary>
        public override bool CountsOwnCasualties => true;

        /// <summary>No warning: nobody sees it coming.</summary>
        public override long LeadTimeMs(double severity) => 0;

        /// <summary>
        /// A bound only: the attack strikes until the monster is gone
        /// (<see cref="OnStep"/> then starts the aftermath). Long enough for
        /// <see cref="MonsterWalk.MaxAgeS"/> of walking at the slowest pace.
        /// </summary>
        public override long ImpactMs(double severity) =>
            (long)(MonsterWalk.MaxAgeS * SimConstants.TicksPerSecond * Calendar.GameCalendar.MsPerTick(Calendar.CalendarPace.MonthPerHour)) + DisasterTime.Minute;

        public override long AftermathMs(double severity) => 3 * DisasterTime.Day;

        /// <summary>Where it roams, with half its length: what evacuation clears.</summary>
        public override float RadiusM(double severity) =>
            MonsterSpecies.Lodomar.RoamM * (0.5f + (float)Clamp01(severity)) + MonsterSpecies.Lodomar.LengthM * 0.5f;

        /// <summary>A severity: by hand, any is as likely.</summary>
        public override double DrawSeverity(ref DisasterRandom random) => random.NextDouble();

        /// <summary>It comes for the city: the middle of where people live, else the middle of the map.</summary>
        public override bool TryPlace(DisasterSite site, double severity, ref DisasterRandom random, out DisasterPlace place)
        {
            place = default;
            if (site == null) return false;
            if (site.TryPick(DisasterFeatures.People, ref random, out DisasterSpot spot))
            {
                place = new DisasterPlace(spot.X, spot.Z, RadiusM(severity));
                return true;
            }

            if (!(site.MaxX > site.MinX && site.MaxZ > site.MinZ)) return false;
            place = new DisasterPlace((site.MinX + site.MaxX) * 0.5f, (site.MinZ + site.MaxZ) * 0.5f, RadiusM(severity));
            return true;
        }

        public override void OnScheduled(Disaster d, DisasterContext ctx)
        {
            d.Data = MonsterWalk.Begin(MonsterSpecies.Lodomar, ctx?.Site, d.Place.X, d.Place.Z, d.Severity);
        }

        public override void OnStep(Disaster d, DisasterContext ctx)
        {
            if (d.Phase != DisasterPhase.Impact) return;
            if (!(d.Data is MonsterWalk walk)) d.Data = walk = MonsterWalk.Begin(MonsterSpecies.Lodomar, ctx.Site, d.Place.X, d.Place.Z, d.Severity);   // data a save could not read
            double seconds = MovementSeconds(ctx.ElapsedMs, Setup.GameSetup.Current?.Pace ?? Calendar.GameCalendar.DefaultPace);
            DisasterRandom random = ctx.Random(d, (uint)walk.Footfalls);
            walk.Step(seconds, ref random);
            if (walk.Gone)
            {
                // Gone back to the sea: the aftermath starts at the next step.
                d.AftermathMs = Math.Min(d.AftermathMs, ctx.NowMs);
                d.OverMs = d.AftermathMs + AftermathMs(d.Severity);
            }
        }

        /// <summary>Ended early (the console, a scenario): the monster is gone at once.</summary>
        public override void OnAftermath(Disaster d, DisasterContext ctx)
        {
            if (d.Data is MonsterWalk walk) walk.Stage = MonsterStage.Gone;
        }

        public override float IntensityAt(Disaster d, float x, float z, long nowMs) =>
            d != null && d.Phase == DisasterPhase.Impact && d.Data is MonsterWalk walk ? walk.IntensityAt(x, z) : 0f;

        /// <summary>The seconds of the movement clock in <paramref name="calendarMs"/> of the calendar at a pace.</summary>
        public static double MovementSeconds(long calendarMs, Calendar.CalendarPace pace)
        {
            int perTick = Calendar.GameCalendar.MsPerTick(pace);
            if (perTick <= 0 || calendarMs <= 0) return 0;
            return calendarMs / (double)perTick / SimConstants.TicksPerSecond;
        }

        /// <summary>The monster of an active attack, or null.</summary>
        public static MonsterWalk WalkOf(Disaster d) => d != null && d.Active && d.KindId == DisasterIds.Monster ? d.Data as MonsterWalk : null;

        public override void WriteData(Disaster d, BinaryWriter w)
        {
            if (d.Data is MonsterWalk walk) walk.Write(w);
        }

        public override void ReadData(Disaster d, BinaryReader r, int length)
        {
            try
            {
                d.Data = length > 0 ? MonsterWalk.Read(r) : null;
            }
            catch (InvalidDataException)
            {
                d.Data = null;   // a newer layout: the next step starts the walk afresh
            }
        }
    }
}
