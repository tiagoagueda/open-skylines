using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Core.Terrain
{
    /// <summary>
    /// What a reservoir drowns at full level (issue #399): the list the dam
    /// preview shows, and what the land purchase, the resettlement and the
    /// approval are worked out from. Filled from the world by
    /// <c>Simulation.Utilities.DamClearing.Losses</c>.
    /// </summary>
    public sealed class DamLosses
    {
        /// <summary>Buildings standing (or being built) below the full level.</summary>
        public int Buildings;

        /// <summary>Of those, buildings with homes; and the homes in them.</summary>
        public int HomeBuildings, Homes;

        /// <summary>Of those, buildings with jobs (shops, offices, industry, farms); and the jobs.</summary>
        public int Businesses, Jobs;

        /// <summary>Households living below the full level, and the people in them: resettled before filling.</summary>
        public int Households, People;

        /// <summary>Floor area of the drowned buildings, m² (what is bought with them).</summary>
        public double FloorM2;

        /// <summary>Road and railway segments the water reaches, and their length, m: moved or lost.</summary>
        public int Roads, Railways;
        public double RoadM, RailM;

        /// <summary>Utility facilities (plants, pumps, substations, pipes' and lines' ends) below the full level.</summary>
        public int Facilities;

        /// <summary>Land under the water, m²: all of it, farmland, forest and other open land (the land-use plan's natural land).</summary>
        public double LandM2, FarmlandM2, NaturalM2;

        /// <summary>Protected land under the water, m²: nature, heritage, flood plain (a cell may be more than one).</summary>
        public double ProtectedNatureM2, HeritageM2, FloodPlainM2;

        /// <summary>All protected land (nature, heritage or flood plain) under the water, m² (a cell counted once).</summary>
        public double ProtectedM2;

        /// <summary>Nothing of value lies below the full level.</summary>
        public bool None => Buildings == 0 && Households == 0 && Roads == 0 && Railways == 0 && Facilities == 0 &&
                            FarmlandM2 <= 0 && ProtectedNatureM2 <= 0 && HeritageM2 <= 0;
    }

    /// <summary>
    /// What drowning costs (issue #399, today's euros, in cents): the land
    /// and buildings bought or expropriated ([ECONOMY.md], [POLITICS.md]),
    /// roads, railways and utilities moved above the water, and a grant to
    /// each household resettled. The land and the moving are part of the
    /// dam's cost, paid when building starts; the grants are paid as each
    /// household is rehoused. Pure.
    /// </summary>
    public static class DamLossRules
    {
        /// <summary>Farmland, cents per m² (30 000 EUR a hectare).</summary>
        public const long FarmlandCentsPerM2 = 300;

        /// <summary>Forest and other open land, cents per m².</summary>
        public const long NaturalCentsPerM2 = 100;

        /// <summary>Any other land (built, unplanned, scrub along the river), cents per m².</summary>
        public const long OtherLandCentsPerM2 = 50;

        /// <summary>Buildings, cents per m² of floor (bought at value).</summary>
        public const long BuildingCentsPerFloorM2 = 80_000;

        /// <summary>Each household resettled: removal and a resettlement grant, cents (15 000 EUR), paid to the household.</summary>
        public const long HouseholdGrantCents = 1_500_000;

        /// <summary>A road moved above the water, cents per metre of the drowned road (1 500 EUR/m).</summary>
        public const long RoadCentsPerM = 150_000;

        /// <summary>A railway moved above the water, cents per metre (4 000 EUR/m).</summary>
        public const long RailCentsPerM = 400_000;

        /// <summary>A utility facility moved, cents each (500 000 EUR).</summary>
        public const long FacilityCents = 50_000_000;

        /// <summary>
        /// Once everything below the full level is cleared, the reservoir waits
        /// at most this many calendar months for the households paid a grant
        /// to find a home; then it fills anyway (homelessness can last, #268).
        /// </summary>
        public const int MaxRehousingWaitMonths = 12;

        /// <summary>The land and buildings bought or expropriated.</summary>
        public static long ExpropriationCents(DamLosses l)
        {
            if (l == null) return 0;
            double other = Math.Max(0, l.LandM2 - l.FarmlandM2 - l.NaturalM2);
            double cents = l.FarmlandM2 * FarmlandCentsPerM2 + l.NaturalM2 * NaturalCentsPerM2 + other * OtherLandCentsPerM2 + l.FloorM2 * BuildingCentsPerFloorM2;
            return (long)Math.Round(cents);
        }

        /// <summary>Roads, railways and utilities moved above the water.</summary>
        public static long RelocationCents(DamLosses l) =>
            l == null ? 0 : (long)Math.Round(l.RoadM * RoadCentsPerM + l.RailM * RailCentsPerM) + l.Facilities * FacilityCents;

        /// <summary>The grants to the households resettled.</summary>
        public static long CompensationCents(DamLosses l) => l == null ? 0 : l.Households * HouseholdGrantCents;

        /// <summary>What drowning adds to the dam's cost when building starts: land, buildings, moving roads and lines.</summary>
        public static long UpfrontCents(DamLosses l) => ExpropriationCents(l) + RelocationCents(l);

        /// <summary>Everything: upfront and the grants.</summary>
        public static long TotalCents(DamLosses l) => UpfrontCents(l) + CompensationCents(l);
    }

    /// <summary>
    /// Whether a dam needs approval and how politics sees it (issue #399,
    /// contested projects #315): a large dam, or one that drowns homes,
    /// buildings, protected land or much farmland, goes to the assembly as a
    /// contested project, with sides for (jobs, power and water, flood
    /// protection downstream) and against (lost homes, land and nature).
    /// Flooding protected nature or heritage needs the tier that protects it
    /// (the state) to agree: the municipality is refused. The state's own
    /// dams go through the state's decision; god mode skips approval. Pure.
    /// </summary>
    public static class DamApproval
    {
        /// <summary>Farmland drowned from which a dam is put to the vote even when small, m² (10 ha).</summary>
        public const double VoteFarmlandM2 = 100_000;

        /// <summary>Whether the dam goes to a vote.</summary>
        public static bool NeedsVote(bool large, DamLosses l) =>
            large || (l != null && (l.Buildings > 0 || l.Households > 0 || l.ProtectedNatureM2 > 0 || l.HeritageM2 > 0 || l.FarmlandM2 >= VoteFarmlandM2));

        /// <summary>Why the municipality may not flood what it would (English, marked), or null. <paramref name="asState"/>: the state builds it, or god mode.</summary>
        public static string ProtectionRefusal(DamLosses l, bool asState)
        {
            if (asState || l == null) return null;
            if (l.HeritageM2 > 0) return Translations.Mark("The reservoir would flood protected heritage: only the state that protects it can agree.");
            if (l.ProtectedNatureM2 > 0) return Translations.Mark("The reservoir would flood a protected nature area: only the state that protects it can agree.");
            return null;
        }

        /// <summary>
        /// The proposal for a dam: a contested project at the wall
        /// (<paramref name="x"/>, <paramref name="z"/>) whose neighbours are
        /// those within <paramref name="radiusM"/> (the reservoir and its
        /// banks); <paramref name="costCents"/> is the whole cost, so the
        /// ruleset's tiers by amount apply. <paramref name="payload"/> is the
        /// command to carry out once enacted.
        /// </summary>
        public static ProposalRequest Request(int sponsor, float heightM, double areaM2, DamLosses l, long costCents, float x, float z, int radiusM, object payload)
        {
            l ??= new DamLosses();
            var city = new int[Topics.Count];
            var local = new int[Topics.Count];
            city[(int)Topic.Jobs] = 600;        // the works, then the plant
            city[(int)Topic.Services] = 800;    // power and water
            city[(int)Topic.Safety] = 300;      // flood protection downstream
            city[(int)Topic.Taxes] = -Math.Min(2_000, (int)Math.Min(2_000L, costCents / 1_000_000_000L * 100));   // every 10 M EUR, 1 %
            double nature = l.NaturalM2 + l.ProtectedNatureM2 + l.HeritageM2;
            int lostNature = (int)Math.Min(4_000, nature / 10_000d * 20);   // 20 bp a hectare
            city[(int)Topic.Pollution] = -lostNature;
            city[(int)Topic.Housing] = -Math.Min(3_000, l.Households * 30);
            local[(int)Topic.Housing] = l.Households > 0 ? -Math.Min(9_000, 3_000 + l.Households * 100) : 0;
            local[(int)Topic.Pollution] = -Math.Min(6_000, lostNature * 2 + (int)Math.Min(3_000, l.FarmlandM2 / 10_000d * 30));
            local[(int)Topic.Noise] = -400;     // the works
            local[(int)Topic.Jobs] = 400;
            int environment = -Math.Min(80, 20 + lostNature / 50);
            int social = l.Households > 0 ? -Math.Min(40, 10 + l.Households / 5) : 0;
            double hectares = Math.Round(Math.Max(areaM2, 1_000) / 10_000d, 1);
            return new ProposalRequest
            {
                Kind = Decisions.ContestedProject,
                Title = l.Households > 0 ? "A {0} dam flooding {1} and {2} homes" : "A {0} dam flooding {1}",
                TitleArgs = new object[] { LocalText.Length(heightM), LocalText.Area(hectares * 10_000), l.Households },
                CostCents = Math.Max(0, costCents),
                HasLocation = true,
                Location = new MapPoint((int)Math.Round(x), (int)Math.Round(z)),
                RadiusM = Math.Max(500, radiusM),
                SponsorParty = sponsor,
                Stance = new Ideology(0, environment, 50, social),
                CityImpactBp = city,
                LocalImpactBp = local,
                Contested = true,
                Payload = payload,
            };
        }
    }

    /// <summary>Where clearing a reservoir's land stands (issue #399); kept in saves, so values never change.</summary>
    public enum DamClearingStage : byte
    {
        /// <summary>The wall is being built: nothing cleared yet.</summary>
        Waiting = 1,

        /// <summary>The wall stands: buildings below the full level are coming down and their households are being resettled; the reservoir waits.</summary>
        Clearing = 2,

        /// <summary>Everyone has left; the reservoir may fill. Roads and lines are removed as the water reaches them.</summary>
        Cleared = 3,
    }

    /// <summary>What a drowned remain was (issue #583); kept in saves, so values never change.</summary>
    public enum DrownedKind : byte
    {
        /// <summary>A building's foundations and walls' stumps: its footprint.</summary>
        Building = 1,

        /// <summary>A stretch of road's surface.</summary>
        Road = 2,

        /// <summary>A stretch of railway's bed.</summary>
        Railway = 3,
    }

    /// <summary>
    /// What is left of something the reservoir drowned (issue #583), drawn on the banks when the water is low
    /// (as the villages under Alqueva and Vilarinho da Furna show again in dry years) and seen under the water
    /// when it is high. A building: its footprint (centre, forward and half size) at its ground level; a road or
    /// railway: a piece from (X, Z, Y) to (X2, Z2, Y2), <see cref="HalfWidth"/> either side.
    /// </summary>
    public struct DrownedRemain
    {
        public DrownedKind Kind;
        public float X, Z, Y;
        public float X2, Z2, Y2;
        public float ForwardX, ForwardZ;
        public float HalfWidth, HalfDepth;
    }

    /// <summary>
    /// A new village for the people a reservoir drowns out (issue #583, as Aldeia da Luz for Alqueva): a site the
    /// dam's builder chose near the reservoir, above its full level, where a street is laid, the land zoned for
    /// houses and the homes built as one project paid with the dam, and where the households it resettles are
    /// rehoused first.
    /// </summary>
    public sealed class DamVillage
    {
        /// <summary>The site's middle, world X/Z, and how far round it the village goes, metres.</summary>
        public float X, Z, RadiusM;

        /// <summary>Homes it is to have (the households to resettle when it was chosen), and the homes started so far.</summary>
        public int HomesWanted, HomesStarted;

        /// <summary>Households moved in from below the water.</summary>
        public int Rehoused;

        /// <summary>What it has cost so far, cents (the homes and the street).</summary>
        public long SpentCents;

        /// <summary>Its street is laid and its land zoned.</summary>
        public bool Laid;

        public bool Contains(float x, float z)
        {
            double dx = x - (double)X, dz = z - (double)Z;
            return dx * dx + dz * dz <= (double)RadiusM * RadiusM;
        }

        public bool Built => HomesStarted >= HomesWanted;
    }

    /// <summary>The rules of a resettlement village (issue #583), today's euros.</summary>
    public static class DamVillageRules
    {
        /// <summary>A home built for a resettled household, cents (a small house, its share of the street and services).</summary>
        public const long HomeCents = 12_000_000;

        /// <summary>The site must stand this far above the reservoir's full level, metres, and within this of the wall, metres.</summary>
        public const float AboveFullM = 3f, MaxFromDamM = 6_000f;

        /// <summary>A village's reach: room for each home's plot, at least and at most this, metres.</summary>
        public const float MinRadiusM = 120f, MaxRadiusM = 600f;

        /// <summary>Ground for a home, m² (its plot and its share of the street).</summary>
        public const float PlotM2PerHome = 600f;

        /// <summary>At most this many homes' buildings are started a step.</summary>
        public const int StartsPerStep = 4;

        /// <summary>How far round a site its village goes for <paramref name="homes"/> homes.</summary>
        public static float RadiusFor(int homes) =>
            Math.Max(MinRadiusM, Math.Min(MaxRadiusM, (float)Math.Sqrt(Math.Max(1, homes) * PlotM2PerHome / Math.PI) * 1.5f));

        /// <summary>Why a site will not do for a dam's village (English, marked), or null.</summary>
        public static string Refusal(float siteGround, float fullLevel, double distanceToDamM, bool underWater)
        {
            if (underWater || siteGround < fullLevel + AboveFullM) return Localization.Translations.Mark("The village must stand above the reservoir's full level.");
            if (distanceToDamM > MaxFromDamM) return Localization.Translations.Mark("Too far from the dam for its village.");
            return null;
        }
    }

    /// <summary>One dam's clearing (issue #399).</summary>
    public sealed class DamClearingEntry
    {
        /// <summary>The new village for the resettled (issue #583), or null when none was chosen. Saved from format 3.</summary>
        public DamVillage Village { get; set; }

        /// <summary>At most this many remains are kept for a reservoir (the first ones drowned).</summary>
        public const int MaxRemains = 4000;

        readonly List<DrownedRemain> m_Remains = new List<DrownedRemain>();
        readonly SortedSet<ulong> m_Fields = new SortedSet<ulong>();

        /// <summary>What the reservoir drowned, in the order it went under (issue #583), saved from format 3.</summary>
        public IReadOnlyList<DrownedRemain> Remains => m_Remains;

        /// <summary>Keeps a remain; false when the reservoir already keeps <see cref="MaxRemains"/>.</summary>
        public bool AddRemain(DrownedRemain remain)
        {
            if (m_Remains.Count >= MaxRemains) return false;
            m_Remains.Add(remain);
            return true;
        }

        /// <summary>The farm fields the water has reached (issue #583): their crops are lost while it stands on them. Saved from format 3.</summary>
        public int FieldsLost => m_Fields.Count;

        /// <summary>Records a field under the water; false when it was already.</summary>
        public bool DrownField(ulong fieldId) => m_Fields.Add(fieldId);

        public bool FieldDrowned(ulong fieldId) => m_Fields.Contains(fieldId);

        public int DamId { get; }
        public DamClearingStage Stage { get; internal set; } = DamClearingStage.Waiting;

        /// <summary>Grants paid so far, cents (on the municipality's budget for its dams).</summary>
        public long GrantsCents { get; internal set; }

        /// <summary>What has gone under so far: buildings demolished, roads and railways removed, utility facilities removed.</summary>
        /// Counted by the clearing system in OpenSkylines.Simulation (another assembly in Unity), so the setters are public.
        public int BuildingsLost { get; set; }
        public int RoadsLost { get; set; }
        public int FacilitiesLost { get; set; }

        /// <summary>The calendar month (<see cref="Calendar.GameCalendar.MonthNumber"/>) since which only paid households still homeless held the filling; <see cref="long.MinValue"/> while none.</summary>
        public long WaitingSinceMonth { get; internal set; } = long.MinValue;

        /// <summary>It filled without waiting longer for households still homeless (<see cref="DamLossRules.MaxRehousingWaitMonths"/>).</summary>
        public bool TimedOut { get; internal set; }

        readonly HashSet<uint> m_Paid = new HashSet<uint>();

        /// <summary>Households paid a grant, by id: each is paid once.</summary>
        public int Resettled => m_Paid.Count;

        public DamClearingEntry(int damId) => DamId = damId;

        /// <summary>Whether the household has had its grant.</summary>
        public bool Paid(uint household) => m_Paid.Contains(household);

        /// <summary>Records a household's grant; false (and nothing paid) when it already had one.</summary>
        public bool Pay(uint household, long cents)
        {
            if (!m_Paid.Add(household)) return false;
            GrantsCents += cents;
            return true;
        }

        /// <summary>The reservoir may fill (or need not wait).</summary>
        public bool MayFill => Stage == DamClearingStage.Cleared;

        internal void Write(BinaryWriter w)
        {
            w.Write(DamId);
            w.Write((byte)Stage);
            w.Write(GrantsCents);
            w.Write(BuildingsLost);
            w.Write(RoadsLost);
            w.Write(FacilitiesLost);
            w.Write(WaitingSinceMonth);   // version 2
            w.Write(TimedOut);
            var paid = new List<uint>(m_Paid);
            paid.Sort();
            w.Write(paid.Count);
            foreach (uint id in paid) w.Write(id);
            w.Write(m_Remains.Count);   // version 3 (issue #583)
            foreach (DrownedRemain m in m_Remains)
            {
                w.Write((byte)m.Kind);
                w.Write(m.X);
                w.Write(m.Z);
                w.Write(m.Y);
                w.Write(m.X2);
                w.Write(m.Z2);
                w.Write(m.Y2);
                w.Write(m.ForwardX);
                w.Write(m.ForwardZ);
                w.Write(m.HalfWidth);
                w.Write(m.HalfDepth);
            }

            w.Write(m_Fields.Count);
            foreach (ulong id in m_Fields) w.Write(id);
            w.Write(Village != null);
            if (Village != null)
            {
                w.Write(Village.X);
                w.Write(Village.Z);
                w.Write(Village.RadiusM);
                w.Write(Village.HomesWanted);
                w.Write(Village.HomesStarted);
                w.Write(Village.Rehoused);
                w.Write(Village.SpentCents);
                w.Write(Village.Laid);
            }
        }

        internal static DamClearingEntry Read(BinaryReader r, byte version)
        {
            var e = new DamClearingEntry(r.ReadInt32())
            {
                Stage = (DamClearingStage)r.ReadByte(),
                GrantsCents = r.ReadInt64(),
                BuildingsLost = r.ReadInt32(),
                RoadsLost = r.ReadInt32(),
                FacilitiesLost = r.ReadInt32(),
            };
            if (version >= 2)
            {
                e.WaitingSinceMonth = r.ReadInt64();
                e.TimedOut = r.ReadBoolean();
            }

            int n = r.ReadInt32();
            for (int k = 0; k < n; k++) e.m_Paid.Add(r.ReadUInt32());
            if (version >= 3)
            {
                int remains = r.ReadInt32();
                if (remains < 0 || remains > MaxRemains) throw new InvalidDataException("A reservoir's drowned remains are damaged.");
                for (int k = 0; k < remains; k++)
                {
                    e.m_Remains.Add(new DrownedRemain
                    {
                        Kind = (DrownedKind)r.ReadByte(), X = r.ReadSingle(), Z = r.ReadSingle(), Y = r.ReadSingle(), X2 = r.ReadSingle(), Z2 = r.ReadSingle(),
                        Y2 = r.ReadSingle(), ForwardX = r.ReadSingle(), ForwardZ = r.ReadSingle(), HalfWidth = r.ReadSingle(), HalfDepth = r.ReadSingle(),
                    });
                }

                int fields = r.ReadInt32();
                if (fields < 0 || fields > 10_000_000) throw new InvalidDataException("A reservoir's drowned fields are damaged.");
                for (int k = 0; k < fields; k++) e.m_Fields.Add(r.ReadUInt64());
                if (r.ReadBoolean())
                {
                    e.Village = new DamVillage
                    {
                        X = r.ReadSingle(), Z = r.ReadSingle(), RadiusM = r.ReadSingle(), HomesWanted = r.ReadInt32(), HomesStarted = r.ReadInt32(),
                        Rehoused = r.ReadInt32(), SpentCents = r.ReadInt64(), Laid = r.ReadBoolean(),
                    };
                }
            }

            return e;
        }
    }

    /// <summary>
    /// The clearing of every dam that must clear its land before filling
    /// (issue #399): built in a game, not set in the scenario editor or
    /// imported with a real map, which stand as they are. A dam not in the
    /// book fills freely. Deterministic (dams in id order); saved by
    /// <c>utilities.dam-clearing</c>.
    /// </summary>
    public sealed class DamClearingBook
    {
        /// <summary>2: the month the filling began waiting only for the homeless, and whether it stopped waiting (version 1 reads as not waiting yet). 3: the drowned remains and fields (issue #583; older reads as none).</summary>
        const byte FormatVersion = 3;

        /// <summary>The save format (<see cref="Write"/>).</summary>
        public const int SaveFormat = FormatVersion;

        /// <summary>Goes up when a remain is kept or a dam's entry goes (for drawing).</summary>
        public uint Revision { get; private set; }

        /// <summary>Keeps a remain of what dam <paramref name="damId"/>'s reservoir drowned (issue #583); false when the dam is not kept or keeps as many as it may.</summary>
        public bool AddRemain(int damId, DrownedRemain remain)
        {
            DamClearingEntry e = Get(damId);
            if (e == null || !e.AddRemain(remain)) return false;
            Revision++;
            return true;
        }

        readonly SortedDictionary<int, DamClearingEntry> m_Entries = new SortedDictionary<int, DamClearingEntry>();

        public IEnumerable<DamClearingEntry> Entries => m_Entries.Values;
        public int Count => m_Entries.Count;

        /// <summary>Starts keeping a dam's clearing (when it is started in a game).</summary>
        public DamClearingEntry Track(int damId)
        {
            if (!m_Entries.TryGetValue(damId, out DamClearingEntry e))
            {
                e = new DamClearingEntry(damId);
                m_Entries[damId] = e;
            }

            return e;
        }

        public DamClearingEntry Get(int damId) => m_Entries.TryGetValue(damId, out DamClearingEntry e) ? e : null;

        /// <summary>Whether a dam's reservoir may fill: it is not kept here, or its land is clear.</summary>
        public bool MayFill(int damId) => !m_Entries.TryGetValue(damId, out DamClearingEntry e) || e.MayFill;

        /// <summary>The wall stands: clearing begins. False when it had already begun.</summary>
        public bool Begin(int damId)
        {
            DamClearingEntry e = Get(damId);
            if (e == null || e.Stage != DamClearingStage.Waiting) return false;
            e.Stage = DamClearingStage.Clearing;
            return true;
        }

        /// <summary>
        /// Clearing moves on at <paramref name="nowMs"/>: with no building left
        /// standing below the full level, nobody living there and every
        /// household paid a grant rehoused (<paramref name="homelessLeft"/>
        /// those still homeless), the reservoir may fill. Once only the
        /// homeless hold it, it waits at most
        /// <see cref="DamLossRules.MaxRehousingWaitMonths"/> calendar months,
        /// then fills anyway (<see cref="DamClearingEntry.TimedOut"/>). Returns
        /// true when it just became clear.
        /// </summary>
        public bool Settle(int damId, int buildingsLeft, int householdsBelow, int homelessLeft, long nowMs)
        {
            DamClearingEntry e = Get(damId);
            if (e == null || e.Stage != DamClearingStage.Clearing) return false;
            if (buildingsLeft > 0 || householdsBelow > 0)
            {
                e.WaitingSinceMonth = long.MinValue;
                return false;
            }

            if (homelessLeft > 0)
            {
                long month = Calendar.GameCalendar.MonthNumber(nowMs);
                if (e.WaitingSinceMonth == long.MinValue) e.WaitingSinceMonth = month;
                if (month - e.WaitingSinceMonth < DamLossRules.MaxRehousingWaitMonths) return false;
                e.TimedOut = true;
            }

            e.Stage = DamClearingStage.Cleared;
            return true;
        }

        /// <summary>Forgets the dams that are gone.</summary>
        public void Keep(Func<int, bool> exists)
        {
            var gone = new List<int>();
            foreach (int id in m_Entries.Keys)
            {
                if (!exists(id)) gone.Add(id);
            }

            foreach (int id in gone) m_Entries.Remove(id);
            if (gone.Count > 0) Revision++;
        }

        public void Clear() => m_Entries.Clear();

        public void Write(BinaryWriter w)
        {
            w.Write(FormatVersion);
            w.Write(m_Entries.Count);
            foreach (DamClearingEntry e in m_Entries.Values) e.Write(w);
        }

        public void Read(BinaryReader r)
        {
            m_Entries.Clear();
            byte version = r.ReadByte();
            if (version > FormatVersion) throw new InvalidDataException("Dam clearing format " + version + " is newer than this game reads");
            int n = r.ReadInt32();
            for (int k = 0; k < n; k++)
            {
                DamClearingEntry e = DamClearingEntry.Read(r, version);
                m_Entries[e.DamId] = e;
            }

            Revision++;
        }
    }
}
