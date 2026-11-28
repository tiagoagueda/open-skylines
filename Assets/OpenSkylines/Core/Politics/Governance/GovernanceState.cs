using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Politics
{
    /// <summary>Who acts, besides human players (who are numbered from 0).</summary>
    public static class GovernanceActors
    {
        /// <summary>The game's AI, holding an office no human plays.</summary>
        public const int Ai = -1;

        /// <summary>The rules themselves: ruleset and scenario scripts, and decisions politics already approved. Never refused.</summary>
        public const int Rules = -2;

        /// <summary>The player on this machine in a single-player game.</summary>
        public const int LocalPlayer = 0;

        public static bool IsHuman(int actor) => actor >= 0;
    }

    /// <summary>
    /// Where an act happens, for territorial offices (issue #327): a
    /// district's number (1 to 255; the map's districts are the
    /// municipality's territories: parishes, communes déléguées), or one of
    /// the values below.
    /// </summary>
    public static class GovernedPlace
    {
        /// <summary>Somewhere, anywhere: what a player may do at all (the toolbar, the team panel).</summary>
        public const int Anywhere = -2;

        /// <summary>An act on the whole municipality, at no place (a tax, a service level): a territorial office's place-bound grants do not reach it.</summary>
        public const int CityWide = -1;

        /// <summary>A place on the map outside every district: no territorial office's.</summary>
        public const int NoDistrict = 0;
    }

    /// <summary>What happens to offices nobody holds.</summary>
    public enum VacancyPolicy : byte
    {
        /// <summary>The appointer runs them (single player: the mayor has every tool until they appoint someone).</summary>
        AppointerActs,

        /// <summary>The AI runs them, following the head's party line (co-op).</summary>
        Ai,
    }

    /// <summary>A holder of an office and what was delegated to them.</summary>
    public sealed class OfficeHolder
    {
        public int Player { get; internal set; }

        /// <summary>Grants handed down by the appointer (a pelouro, a délégation), sorted.</summary>
        public IReadOnlyList<string> Delegated { get; internal set; } = Array.Empty<string>();

        /// <summary>Calendar time the holder took the office.</summary>
        public long SinceMs { get; internal set; }

        /// <summary>
        /// For a territorial office (<see cref="OfficeDefinition.Territorial"/>):
        /// the district the holder serves, 0 for none (they then act nowhere on
        /// the map). Always 0 for other offices.
        /// </summary>
        public byte Territory { get; internal set; }
    }

    public enum GovernanceOutcome : byte
    {
        Done,
        Refused,

        /// <summary>Allowed, but politics must approve it first (decision kind in <see cref="GovernanceResult.DecisionKind"/>). Do it again with approved = true once enacted.</summary>
        NeedsVote,
    }

    public readonly struct GovernanceResult
    {
        public readonly GovernanceOutcome Outcome;

        /// <summary>Why it was refused, in English (translate before showing).</summary>
        public readonly string Reason;

        /// <summary>For <see cref="GovernanceOutcome.NeedsVote"/>: <c>office_appointment</c> or <c>office_dismissal</c>.</summary>
        public readonly string DecisionKind;

        GovernanceResult(GovernanceOutcome outcome, string reason, string kind)
        {
            Outcome = outcome;
            Reason = reason;
            DecisionKind = kind;
        }

        public static GovernanceResult Done => new GovernanceResult(GovernanceOutcome.Done, null, null);
        public static GovernanceResult Refused(string reason) => new GovernanceResult(GovernanceOutcome.Refused, reason, null);
        public static GovernanceResult Vote(string kind) => new GovernanceResult(GovernanceOutcome.NeedsVote, null, kind);

        public bool IsDone => Outcome == GovernanceOutcome.Done;
        public override string ToString() => Outcome == GovernanceOutcome.Refused ? $"Refused: {Reason}" : Outcome.ToString();
    }

    public enum GovernanceEventKind : byte
    {
        Elected,
        Seated,
        Unseated,
        Appointed,
        Dismissed,
        Resigned,
        Delegated,

        /// <summary>The head lost office, so everyone they appointed leaves with them.</summary>
        TermEnded,

        /// <summary>The holder dropped out of a live game; the game runs the office until they return (issue #376).</summary>
        CoveredByAi,

        /// <summary>The holder is back from a drop and acts in the office again.</summary>
        Returned,
    }

    /// <summary>A change of who holds what, for the news, the UI and saves.</summary>
    public sealed class GovernanceEvent
    {
        public GovernanceEventKind Kind { get; internal set; }
        public string Office { get; internal set; }
        public int Player { get; internal set; }

        /// <summary>Who did it (an actor), or <see cref="GovernanceActors.Rules"/> for elections.</summary>
        public int By { get; internal set; }

        public long AtMs { get; internal set; }
    }

    /// <summary>Kinds of decision a governance change may put to politics (see the ruleset's approvals).</summary>
    public static class GovernanceDecisions
    {
        public const string Appointment = "office_appointment";
        public const string Dismissal = "office_dismissal";
    }

    /// <summary>
    /// Who holds which office in the running game, and so what each player
    /// may do. Plain C#, deterministic (ordinal-sorted everywhere, no
    /// randomness); changed only through the methods below, which the
    /// command layer calls at tick boundaries.
    /// </summary>
    public sealed partial class GovernanceState
    {
        /// <summary>2: each holder's territory (issue #327). 3: the team's politics, after the history (issue #328, GovernanceTeamPolitics.cs). 4: players who dropped out, after the team (issue #376, GovernanceCover.cs).</summary>
        public const int SaveVersion = 4;
        const int MaxHistory = 200;

        readonly SortedDictionary<string, List<OfficeHolder>> m_Holders = new SortedDictionary<string, List<OfficeHolder>>(StringComparer.Ordinal);
        readonly List<GovernanceEvent> m_History = new List<GovernanceEvent>();

        public GovernanceDefinition Definition { get; }
        public VacancyPolicy Vacancies { get; set; }

        /// <summary>The player who hosts the game: they alone set the game's pace and weather.</summary>
        public int Host { get; set; } = GovernanceActors.LocalPlayer;

        /// <summary>The player acting as central government (god mode), or <see cref="GovernanceActors.Ai"/>.</summary>
        public int GodModePlayer { get; private set; } = GovernanceActors.Ai;

        /// <summary>Calendar time stamped on events.</summary>
        public long NowMs { get; set; }

        /// <summary>Recent changes, oldest first (at most 200).</summary>
        public IReadOnlyList<GovernanceEvent> History => m_History;

        public event Action<GovernanceEvent> Changed;

        public GovernanceState(GovernanceDefinition definition, VacancyPolicy vacancies = VacancyPolicy.AppointerActs)
        {
            Definition = definition ?? throw new ArgumentNullException(nameof(definition));
            Vacancies = vacancies;
        }

        // ---- reading -----------------------------------------------------------

        /// <summary>The holders of an office (an ex officio office: its source's holders).</summary>
        public IReadOnlyList<OfficeHolder> HoldersOf(string officeId)
        {
            OfficeDefinition o = Definition.Office(officeId);
            if (o == null)
            {
                return Array.Empty<OfficeHolder>();
            }

            if (o.Filling == OfficeFilling.ExOfficio)
            {
                return HoldersOf(o.HolderOf);
            }

            return m_Holders.TryGetValue(officeId, out List<OfficeHolder> list) ? list : (IReadOnlyList<OfficeHolder>)Array.Empty<OfficeHolder>();
        }

        /// <summary>The holders of a territorial office who serve district <paramref name="territory"/> (any other office: all its holders).</summary>
        public IReadOnlyList<OfficeHolder> HoldersIn(string officeId, byte territory)
        {
            OfficeDefinition o = Definition.Office(officeId);
            IReadOnlyList<OfficeHolder> all = HoldersOf(officeId);
            return o != null && o.Territorial ? all.Where(h => h.Territory == territory).ToList() : all;
        }

        /// <summary>The district <paramref name="player"/> serves in a territorial office, or 0 (none, or they do not hold it).</summary>
        public byte TerritoryOf(int player, string officeId) =>
            HoldersOf(officeId).Where(h => h.Player == player).Select(h => h.Territory).DefaultIfEmpty((byte)0).First();

        public bool Holds(int player, string officeId) => HoldersOf(officeId).Any(h => h.Player == player);

        public bool IsVacant(string officeId) => HoldersOf(officeId).Count == 0;

        /// <summary>No human holds it (or every one who does dropped out, issue #376), so the game runs it.</summary>
        public bool RunByAi(string officeId) =>
            !HoldersOf(officeId).Any(h => GovernanceActors.IsHuman(h.Player) && !m_Dropped.Contains(h.Player)) && ActingPlayers(officeId).Count == 0;

        /// <summary>The single holder of the head office, or <see cref="GovernanceActors.Ai"/>.</summary>
        public int Head => HoldersOf(Definition.HeadOffice).Select(h => h.Player).DefaultIfEmpty(GovernanceActors.Ai).First();

        /// <summary>Offices <paramref name="player"/> holds, in script order.</summary>
        public IEnumerable<OfficeDefinition> OfficesOf(int player) => Definition.Offices.Where(o => Holds(player, o.Id));

        /// <summary>Vacant offices <paramref name="player"/> runs as appointer (<see cref="VacancyPolicy.AppointerActs"/>).</summary>
        public IEnumerable<OfficeDefinition> ActingFor(int player) => Definition.Offices.Where(o => !Holds(player, o.Id) && ActingPlayers(o.Id).Contains(player));

        /// <summary>Humans running a vacant appointed office because they hold (or run) its appointer (not those who dropped out: the AI runs it for them).</summary>
        public IReadOnlyList<int> ActingPlayers(string officeId) => ActingPlayersCounting(officeId, int.MinValue);

        // As ActingPlayers, counting `present` even if they dropped out (what the game covers for them).
        IReadOnlyList<int> ActingPlayersCounting(string officeId, int present)
        {
            if (Vacancies != VacancyPolicy.AppointerActs)
            {
                return Array.Empty<int>();
            }

            var result = new List<int>();
            OfficeDefinition o = Definition.Office(officeId);
            for (int guard = 0; o != null && guard <= Definition.Offices.Count; guard++)
            {
                if (!IsVacant(o.Id))
                {
                    if (o.Id != officeId)
                    {
                        result.AddRange(HoldersOf(o.Id).Select(h => h.Player).Where(p => GovernanceActors.IsHuman(p) && (p == present || !m_Dropped.Contains(p))));
                    }

                    break;
                }

                if (o.Filling != OfficeFilling.Appointment)
                {
                    break;
                }

                o = Definition.Office(o.AppointedBy);
            }

            return result.Distinct().OrderBy(p => p).ToList();
        }

        /// <summary>Every permission <paramref name="player"/> has now somewhere, sorted (a territorial office's count, though only inside its territory).</summary>
        public SortedSet<string> PermissionsOf(int player) => PermissionsAt(player, GovernedPlace.Anywhere);

        /// <summary>
        /// The permissions <paramref name="player"/> has at <paramref name="place"/>:
        /// a district's number, or a <see cref="GovernedPlace"/> value. A
        /// territorial office's place-bound grants (<see cref="Permissions.IsPlaceBound"/>)
        /// count only in the district its holder serves (and
        /// <see cref="GovernedPlace.Anywhere"/>); its others count everywhere.
        /// A new set the caller may change.
        /// </summary>
        public SortedSet<string> PermissionsAt(int player, int place) => new SortedSet<string>(CachedPermissionsAt(player, place), StringComparer.Ordinal);

        // ---- the permission cache (issue #558) ----------------------------------
        //
        // The HUD asks for every tool each frame and ApplyCommandsSystem for every
        // place of every command; working the set out walks every office with
        // LINQ. Sets are kept per (player, place) and dropped as soon as anything
        // they are made from differs: rather than a list of mutation sites to keep
        // in step (holders change in this file, GovernanceCover.cs and
        // GovernanceTeamPolitics.cs, Host from outside), the cache keeps a
        // fingerprint of those inputs (holder lists, holders, their players,
        // territories and delegations, the players who dropped out, the host and
        // the vacancy policy) and compares it on each use, which allocates nothing.

        readonly Dictionary<long, SortedSet<string>> m_PermissionCache = new Dictionary<long, SortedSet<string>>();
        readonly List<object> m_CacheRefs = new List<object>();
        readonly List<int> m_CacheInts = new List<int>();

        /// <summary>The cached permissions of <paramref name="player"/> at <paramref name="place"/>: never to be changed.</summary>
        SortedSet<string> CachedPermissionsAt(int player, int place)
        {
            if (!CacheStillValid())
            {
                m_PermissionCache.Clear();
                FillCacheKey();
            }

            long key = ((long)player << 32) | (uint)place;
            if (!m_PermissionCache.TryGetValue(key, out SortedSet<string> set))
            {
                set = ComputePermissionsAt(player, place);
                m_PermissionCache[key] = set;
            }

            return set;
        }

        bool CacheStillValid()
        {
            int r = 0, n = 0;
            if (m_CacheInts.Count == 0)
            {
                return false;
            }

            bool Ref(object o) => r < m_CacheRefs.Count && ReferenceEquals(m_CacheRefs[r++], o);
            bool Int(int v) => n < m_CacheInts.Count && m_CacheInts[n++] == v;

            if (!Int(Host) || !Int((int)Vacancies) || !Int(m_Dropped.Count) || !Int(m_Holders.Count) || !Ref(Definition.Offices) || !Ref(Definition.KnownPermissions))
            {
                return false;
            }

            foreach (int p in m_Dropped)
            {
                if (!Int(p)) return false;
            }

            foreach (KeyValuePair<string, List<OfficeHolder>> pair in m_Holders)
            {
                if (!Ref(pair.Value) || !Int(pair.Value.Count)) return false;
                foreach (OfficeHolder h in pair.Value)
                {
                    if (!Ref(h) || !Ref(h.Delegated) || !Int(h.Player) || !Int(h.Territory) || !Int(h.Delegated.Count)) return false;
                }
            }

            return r == m_CacheRefs.Count && n == m_CacheInts.Count;
        }

        void FillCacheKey()
        {
            m_CacheRefs.Clear();
            m_CacheInts.Clear();
            m_CacheInts.Add(Host);
            m_CacheInts.Add((int)Vacancies);
            m_CacheInts.Add(m_Dropped.Count);
            m_CacheInts.Add(m_Holders.Count);
            m_CacheRefs.Add(Definition.Offices);
            m_CacheRefs.Add(Definition.KnownPermissions);
            foreach (int p in m_Dropped)
            {
                m_CacheInts.Add(p);
            }

            foreach (KeyValuePair<string, List<OfficeHolder>> pair in m_Holders)
            {
                m_CacheRefs.Add(pair.Value);
                m_CacheInts.Add(pair.Value.Count);
                foreach (OfficeHolder h in pair.Value)
                {
                    m_CacheRefs.Add(h);
                    m_CacheRefs.Add(h.Delegated);
                    m_CacheInts.Add(h.Player);
                    m_CacheInts.Add(h.Territory);
                    m_CacheInts.Add(h.Delegated.Count);
                }
            }
        }

        SortedSet<string> ComputePermissionsAt(int player, int place)
        {
            var result = new SortedSet<string>(StringComparer.Ordinal);
            if (player == GovernanceActors.Rules)
            {
                result.UnionWith(Definition.KnownPermissions);
                return result;
            }

            if (m_Dropped.Contains(player))
            {
                // Dropped out (issue #376): the game acts in their offices until they return.
                return result;
            }

            foreach (OfficeDefinition o in Definition.Offices)
            {
                // The AI also acts with the seats of players who dropped out, as they would.
                List<OfficeHolder> seats = HoldersOf(o.Id).Where(h => h.Player == player || (player == GovernanceActors.Ai && m_Dropped.Contains(h.Player))).ToList();
                if (seats.Count > 0)
                {
                    // Several seats only for the AI, a party colleague in each district of a territorial office.
                    foreach (OfficeHolder held in seats)
                    {
                        List<string> granted = Permissions.Expand(o.Grants.Concat(held.Delegated), Definition.KnownPermissions);
                        bool here = !o.Territorial || place == GovernedPlace.Anywhere || (held.Territory != 0 && place == held.Territory);
                        result.UnionWith(here ? granted : granted.Where(p => !Permissions.IsPlaceBound(p)));
                    }
                }
                else if (ActingPlayers(o.Id).Contains(player))
                {
                    // Running a vacant office gives its own powers; what could be delegated to it stays with whoever has it.
                    result.UnionWith(Permissions.Expand(o.Grants, Definition.KnownPermissions));
                }
                else if (player == GovernanceActors.Ai && !o.Territorial && o.Filling != OfficeFilling.ExOfficio && IsVacant(o.Id) && RunByAi(o.Id))
                {
                    // The game runs an office nobody holds or runs (co-op vacancies, the AI's own team): it acts with the office's powers (issue #328).
                    result.UnionWith(Permissions.Expand(o.Grants, Definition.KnownPermissions));
                }
            }

            if (player == Host)
            {
                result.UnionWith(Definition.KnownPermissions.Where(p => p.StartsWith("game.", StringComparison.Ordinal)));
            }

            return result;
        }

        /// <summary>True when <paramref name="actor"/> may do what <paramref name="permission"/> covers somewhere (the toolbar's question). A null or empty permission is always allowed.</summary>
        public bool Allows(int actor, string permission) => AllowsAt(actor, permission, GovernedPlace.Anywhere);

        /// <summary>True when <paramref name="actor"/> may do what <paramref name="permission"/> covers at <paramref name="place"/> (see <see cref="PermissionsAt"/>).</summary>
        public bool AllowsAt(int actor, string permission, int place)
        {
            if (string.IsNullOrEmpty(permission) || actor == GovernanceActors.Rules)
            {
                return true;
            }

            return CachedPermissionsAt(actor, place).Contains(permission);
        }

        /// <summary>True when <paramref name="actor"/> holds, or runs, <paramref name="officeId"/>.</summary>
        public bool ActsAs(int actor, string officeId) =>
            actor == GovernanceActors.Rules || (!m_Dropped.Contains(actor) && (Holds(actor, officeId) || ActingPlayers(officeId).Contains(actor)));

        // ---- elections ---------------------------------------------------------

        /// <summary>
        /// An election (or a motion) put <paramref name="player"/> in an
        /// elected single-holder office. When the holder changes, everyone
        /// the office appointed, directly or not, leaves too.
        /// </summary>
        public void SetElected(string officeId, int player, byte territory = 0)
        {
            OfficeDefinition o = Require(officeId);
            if (o.Filling != OfficeFilling.Election)
            {
                throw new InvalidOperationException($"'{officeId}' is not elected");
            }

            if (o.Territorial)
            {
                // One holder per territory (a parish's president): only that territory's seat changes hands.
                List<OfficeHolder> seats = List(officeId);
                if (seats.Count(h => h.Territory == territory) == 1 && seats.Any(h => h.Territory == territory && h.Player == player))
                {
                    return;
                }

                seats.RemoveAll(h => h.Territory == territory || h.Player == player);
                seats.Add(new OfficeHolder { Player = player, SinceMs = NowMs, Territory = territory });
                Sort(seats);
                Record(GovernanceEventKind.Elected, officeId, player, GovernanceActors.Rules);
                return;
            }

            int before = HoldersOf(officeId).Select(h => h.Player).DefaultIfEmpty(int.MinValue).First();
            if (before == player && HoldersOf(officeId).Count == 1)
            {
                return;
            }

            EndTermOfAppointees(officeId);
            m_Holders[officeId] = new List<OfficeHolder> { new OfficeHolder { Player = player, SinceMs = NowMs } };
            Record(GovernanceEventKind.Elected, officeId, player, GovernanceActors.Rules);
        }

        /// <summary>Gives a seat in an elected office with several holders (a councillor).</summary>
        public bool Seat(string officeId, int player, byte territory = 0)
        {
            OfficeDefinition o = Require(officeId);
            List<OfficeHolder> list = List(officeId);
            territory = o.Territorial ? territory : (byte)0;
            if (o.Filling != OfficeFilling.Election || list.Any(h => h.Player == player) || list.Count(h => h.Territory == territory) >= o.MaxHolders)
            {
                return false;
            }

            list.Add(new OfficeHolder { Player = player, SinceMs = NowMs, Territory = territory });
            Sort(list);
            Record(GovernanceEventKind.Seated, officeId, player, GovernanceActors.Rules);
            return true;
        }

        public bool Unseat(string officeId, int player)
        {
            if (!m_Holders.TryGetValue(officeId, out List<OfficeHolder> list) || list.RemoveAll(h => h.Player == player) == 0)
            {
                return false;
            }

            Record(GovernanceEventKind.Unseated, officeId, player, GovernanceActors.Rules);
            return true;
        }

        /// <summary>
        /// Follows the election: the player wins the head office, or sits in
        /// the opposition office (when the hierarchy has one) and the AI
        /// takes the head office.
        /// </summary>
        public void SyncElection(int player, bool playerIsHead)
        {
            string head = Definition.HeadOffice;
            string opposition = Definition.OppositionOffice;
            if (playerIsHead)
            {
                SetElected(head, player);
                if (opposition != null && Holds(player, opposition))
                {
                    Unseat(opposition, player);
                }
            }
            else
            {
                if (Holds(player, head) || IsVacant(head))
                {
                    SetElected(head, GovernanceActors.Ai);
                }

                if (opposition != null && !Holds(player, opposition))
                {
                    Seat(opposition, player);
                }
            }
        }

        /// <summary>God mode: <paramref name="player"/> also holds the state's head office (or nobody, with <see cref="GovernanceActors.Ai"/>).</summary>
        public void SetGodMode(int player)
        {
            string state = Definition.StateOffice;
            if (GodModePlayer == player || state == null)
            {
                GodModePlayer = player;
                return;
            }

            GodModePlayer = player;
            SetElected(state, player);
        }

        /// <summary>
        /// Moves <paramref name="player"/> out of every office and into
        /// <paramref name="officeId"/>, outside the rules (the host's dev
        /// console, to try a role's tools). The office's previous holder, if it
        /// has one holder, makes way; an emptied head office goes to the AI.
        /// A territorial office is taken in district <paramref name="territory"/>
        /// (0: none, acting nowhere on the map), whose seats alone count.
        /// </summary>
        public void TakeOffice(int player, string officeId, byte territory = 0)
        {
            OfficeDefinition target = Require(officeId);
            if (target.Filling == OfficeFilling.ExOfficio)
            {
                throw new InvalidOperationException($"'{officeId}' is held ex officio; take '{target.HolderOf}' instead");
            }

            foreach (KeyValuePair<string, List<OfficeHolder>> pair in m_Holders)
            {
                if (pair.Value.RemoveAll(h => h.Player == player) > 0)
                {
                    Record(GovernanceEventKind.Resigned, pair.Key, player, GovernanceActors.Rules);
                }
            }

            List<OfficeHolder> list = List(officeId);
            territory = target.Territorial ? territory : (byte)0;
            int there = list.FindIndex(h => h.Territory == territory);
            if (there >= 0 && list.Count(h => h.Territory == territory) >= target.MaxHolders)
            {
                list.RemoveAt(there);
            }

            list.Add(new OfficeHolder { Player = player, SinceMs = NowMs, Delegated = target.Delegable.ToList(), Territory = territory });
            Sort(list);
            Record(target.Filling == OfficeFilling.Election ? GovernanceEventKind.Elected : GovernanceEventKind.Appointed, officeId, player, GovernanceActors.Rules);

            if (IsVacant(Definition.HeadOffice))
            {
                m_Holders[Definition.HeadOffice] = new List<OfficeHolder> { new OfficeHolder { Player = GovernanceActors.Ai, SinceMs = NowMs } };
            }
        }

        // ---- the team ----------------------------------------------------------

        /// <summary>
        /// <paramref name="actor"/> puts <paramref name="target"/> (a player,
        /// or <see cref="GovernanceActors.Ai"/>) in an appointed office, handing
        /// them <paramref name="delegated"/> grants from the office's
        /// delegable list. With <paramref name="approved"/> false an office
        /// that needs a vote answers <see cref="GovernanceOutcome.NeedsVote"/>.
        /// A territorial office is filled for district <paramref name="territory"/>
        /// (required; ignored for other offices), and its seats count per district.
        /// </summary>
        public GovernanceResult Appoint(int actor, string officeId, int target, IEnumerable<string> delegated = null, bool approved = false, byte territory = 0)
        {
            OfficeDefinition o = Definition.Office(officeId);
            if (o == null)
            {
                return GovernanceResult.Refused(Translations.Mark("There is no such office"));
            }

            if (o.Filling != OfficeFilling.Appointment)
            {
                return GovernanceResult.Refused(Translations.Mark("This office is not filled by appointment"));
            }

            if (GovernanceActors.IsHuman(target) && !Playable(o, target))
            {
                return GovernanceResult.Refused(Translations.Mark("This office is run by the game"));
            }

            if (!ActsAs(actor, o.AppointedBy) || !Allows(actor, Permissions.TeamAppoint))
            {
                return GovernanceResult.Refused(Translations.Mark("Only the office's appointer can fill it"));
            }

            List<OfficeHolder> list = List(officeId);
            // A person holds one seat; the AI (party colleagues) may hold one in each district of a territorial office.
            bool aiElsewhere = target == GovernanceActors.Ai && o.Territorial;
            if (list.Any(h => h.Player == target && (!aiElsewhere || h.Territory == territory)))
            {
                return GovernanceResult.Refused(Translations.Mark("They already hold this office"));
            }

            if (!o.Territorial)
            {
                territory = 0;
            }
            else if (territory == 0)
            {
                return GovernanceResult.Refused(Translations.Mark("Choose the district this office serves"));
            }

            if (list.Count(h => h.Territory == territory) >= o.MaxHolders)
            {
                return GovernanceResult.Refused(o.Territorial ? Translations.Mark("This office is full in that district") : Translations.Mark("This office is full"));
            }

            string refusal = CheckDelegation(actor, o, delegated, out List<string> grants);
            if (refusal != null)
            {
                return GovernanceResult.Refused(refusal);
            }

            if (o.AppointmentVote && !approved && actor != GovernanceActors.Rules)
            {
                return GovernanceResult.Vote(GovernanceDecisions.Appointment);
            }

            list.Add(new OfficeHolder { Player = target, Delegated = grants, SinceMs = NowMs, Territory = territory });
            Sort(list);
            Record(GovernanceEventKind.Appointed, officeId, target, actor);
            return GovernanceResult.Done;
        }

        /// <summary>
        /// <paramref name="actor"/> removes <paramref name="target"/> from an
        /// office. Allowed to the offices in its <c>dismissed_by</c>, and to
        /// anyone above an appointed office in the chain of command. The
        /// dismissed player stays in the game. For a territorial office,
        /// <paramref name="territory"/> other than 0 removes only the seat in
        /// that district (the AI may hold one in several).
        /// </summary>
        public GovernanceResult Dismiss(int actor, string officeId, int target, bool approved = false, byte territory = 0)
        {
            OfficeDefinition o = Definition.Office(officeId);
            if (o == null || !m_Holders.TryGetValue(officeId, out List<OfficeHolder> list) ||
                list.All(h => h.Player != target || (o.Territorial && territory != 0 && h.Territory != territory)))
            {
                return GovernanceResult.Refused(Translations.Mark("They do not hold this office"));
            }

            if (!MayDismiss(actor, o) || !Allows(actor, Permissions.TeamDismiss))
            {
                return GovernanceResult.Refused(Translations.Mark("Only someone above this office can remove its holder"));
            }

            if (o.DismissalVote && !approved && actor != GovernanceActors.Rules)
            {
                return GovernanceResult.Vote(GovernanceDecisions.Dismissal);
            }

            list.RemoveAll(h => h.Player == target && (territory == 0 || !o.Territorial || h.Territory == territory));
            Record(GovernanceEventKind.Dismissed, officeId, target, actor);
            OnDismissed(officeId, target);
            return GovernanceResult.Done;
        }

        /// <summary>A holder leaves an appointed office of their own accord.</summary>
        public GovernanceResult Resign(int player, string officeId)
        {
            OfficeDefinition o = Definition.Office(officeId);
            if (o == null || !m_Holders.TryGetValue(officeId, out List<OfficeHolder> list) || list.All(h => h.Player != player))
            {
                return GovernanceResult.Refused(Translations.Mark("They do not hold this office"));
            }

            if (o.Filling != OfficeFilling.Appointment)
            {
                return GovernanceResult.Refused(Translations.Mark("An elected office is left at the next election"));
            }

            list.RemoveAll(h => h.Player == player);
            Record(GovernanceEventKind.Resigned, officeId, player, player);
            return GovernanceResult.Done;
        }

        /// <summary>The appointer changes what a holder of a delegated office may do (a pelouro given or taken back).</summary>
        public GovernanceResult Delegate(int actor, string officeId, int target, IEnumerable<string> grants)
        {
            OfficeDefinition o = Definition.Office(officeId);
            OfficeHolder holder = o == null ? null : HoldersOf(officeId).FirstOrDefault(h => h.Player == target);
            if (holder == null)
            {
                return GovernanceResult.Refused(Translations.Mark("They do not hold this office"));
            }

            if (!o.Delegated)
            {
                return GovernanceResult.Refused(Translations.Mark("Nothing can be delegated to this office"));
            }

            if (!ActsAs(actor, o.AppointedBy) || !Allows(actor, Permissions.TeamDelegate))
            {
                return GovernanceResult.Refused(Translations.Mark("Only the office's appointer can change what it may do"));
            }

            string refusal = CheckDelegation(actor, o, grants, out List<string> checkedGrants);
            if (refusal != null)
            {
                return GovernanceResult.Refused(refusal);
            }

            IReadOnlyList<string> before = holder.Delegated;
            holder.Delegated = checkedGrants;
            OnDelegationChanged(officeId, target, before, checkedGrants);
            Record(GovernanceEventKind.Delegated, officeId, target, actor);
            return GovernanceResult.Done;
        }

        // ---- what an actor may do, for the team panel (the same checks as above, without acting) ----

        /// <summary>True when <paramref name="actor"/> may fill a seat of <paramref name="officeId"/> now: it is appointed, has a free seat, and the actor runs its appointer with <c>team.appoint</c>. A vote may still be needed.</summary>
        public bool CanAppoint(int actor, string officeId)
        {
            OfficeDefinition o = Definition.Office(officeId);
            return o != null && o.Filling == OfficeFilling.Appointment && (o.Territorial || HoldersOf(officeId).Count < o.MaxHolders) &&
                   ActsAs(actor, o.AppointedBy) && Allows(actor, Permissions.TeamAppoint);
        }

        /// <summary>As <see cref="CanAppoint"/>, for a seat serving district <paramref name="territory"/> of a territorial office (other offices: the district is ignored).</summary>
        public bool CanAppointIn(int actor, string officeId, byte territory)
        {
            OfficeDefinition o = Definition.Office(officeId);
            if (o == null || !CanAppoint(actor, officeId))
            {
                return false;
            }

            return !o.Territorial || (territory != 0 && HoldersIn(officeId, territory).Count < o.MaxHolders);
        }

        /// <summary>True when <paramref name="actor"/> may remove holders of <paramref name="officeId"/> (an ex officio office: never, its source's holders are removed there).</summary>
        public bool CanDismiss(int actor, string officeId)
        {
            OfficeDefinition o = Definition.Office(officeId);
            return o != null && o.Filling != OfficeFilling.ExOfficio && MayDismiss(actor, o) && Allows(actor, Permissions.TeamDismiss);
        }

        /// <summary>True when <paramref name="actor"/> may change what the holders of <paramref name="officeId"/> are given.</summary>
        public bool CanDelegate(int actor, string officeId)
        {
            OfficeDefinition o = Definition.Office(officeId);
            return o != null && o.Delegated && ActsAs(actor, o.AppointedBy) && Allows(actor, Permissions.TeamDelegate);
        }

        /// <summary>True when <paramref name="player"/>, a person, may hold <paramref name="officeId"/> (it is playable, or playable in god mode and they are its player).</summary>
        public bool IsPlayableBy(string officeId, int player)
        {
            OfficeDefinition o = Definition.Office(officeId);
            return o != null && Playable(o, player);
        }

        bool Playable(OfficeDefinition o, int player) =>
            o.Playable == Playability.Yes || (o.Playable == Playability.GodMode && player == GodModePlayer);

        bool MayDismiss(int actor, OfficeDefinition o)
        {
            if (actor == GovernanceActors.Rules)
            {
                return true;
            }

            if (o.DismissedBy.Any(by => ActsAs(actor, by)))
            {
                return true;
            }

            return o.Filling == OfficeFilling.Appointment &&
                   Definition.Offices.Any(above => Definition.IsAbove(above.Id, o.Id) && ActsAs(actor, above.Id));
        }

        string CheckDelegation(int actor, OfficeDefinition o, IEnumerable<string> delegated, out List<string> grants)
        {
            grants = (delegated ?? Enumerable.Empty<string>()).Distinct().OrderBy(g => g, StringComparer.Ordinal).ToList();
            if (grants.Count == 0)
            {
                return null;
            }

            if (!o.Delegated)
            {
                return Translations.Mark("Nothing can be delegated to this office");
            }

            SortedSet<string> own = PermissionsOf(actor);
            foreach (string g in grants)
            {
                if (!Permissions.IsWellFormed(g) || !o.Delegable.Any(d => CoversGrant(d, g)))
                {
                    return Translations.Mark("That cannot be delegated to this office");
                }

                List<string> covered = Permissions.Expand(new[] { g }, Definition.KnownPermissions);
                if (covered.Count == 0 || covered.Any(p => !own.Contains(p)))
                {
                    return Translations.Mark("You cannot delegate what you may not do yourself");
                }
            }

            return null;
        }

        // True when every permission grant g covers is also covered by d.
        bool CoversGrant(string d, string g) =>
            Permissions.Expand(new[] { g }, Definition.KnownPermissions).All(p => Permissions.Covers(d, p));

        void EndTermOfAppointees(string officeId)
        {
            foreach (OfficeDefinition o in Definition.Offices)
            {
                if (o.Filling != OfficeFilling.Appointment || !AppointedUnder(o, officeId) || !m_Holders.TryGetValue(o.Id, out List<OfficeHolder> list))
                {
                    continue;
                }

                foreach (OfficeHolder h in list)
                {
                    Record(GovernanceEventKind.TermEnded, o.Id, h.Player, GovernanceActors.Rules);
                }

                list.Clear();
            }
        }

        bool AppointedUnder(OfficeDefinition o, string officeId)
        {
            for (int guard = 0; o != null && o.Filling == OfficeFilling.Appointment && guard <= Definition.Offices.Count; guard++)
            {
                if (o.AppointedBy == officeId)
                {
                    return true;
                }

                o = Definition.Office(o.AppointedBy);
            }

            return false;
        }

        OfficeDefinition Require(string officeId) =>
            Definition.Office(officeId) ?? throw new ArgumentException($"no office '{officeId}' in {Definition.Id}", nameof(officeId));

        List<OfficeHolder> List(string officeId)
        {
            if (!m_Holders.TryGetValue(officeId, out List<OfficeHolder> list))
            {
                list = new List<OfficeHolder>();
                m_Holders[officeId] = list;
            }

            return list;
        }

        static void Sort(List<OfficeHolder> list) => list.Sort((a, b) => a.Player.CompareTo(b.Player));

        void Record(GovernanceEventKind kind, string office, int player, int by)
        {
            var e = new GovernanceEvent { Kind = kind, Office = office, Player = player, By = by, AtMs = NowMs };
            m_History.Add(e);
            if (m_History.Count > MaxHistory)
            {
                m_History.RemoveAt(0);
            }

            Changed?.Invoke(e);
        }

        // ---- saving ------------------------------------------------------------

        public void Write(BinaryWriter o)
        {
            o.Write(SaveVersion);
            o.Write(Definition.Id);
            o.Write((byte)Vacancies);
            o.Write(Host);
            o.Write(GodModePlayer);
            o.Write(NowMs);
            List<KeyValuePair<string, List<OfficeHolder>>> filled = m_Holders.Where(p => p.Value.Count > 0).ToList();
            o.Write(filled.Count);
            foreach (KeyValuePair<string, List<OfficeHolder>> pair in filled)
            {
                o.Write(pair.Key);
                o.Write(pair.Value.Count);
                foreach (OfficeHolder h in pair.Value)
                {
                    o.Write(h.Player);
                    o.Write(h.SinceMs);
                    o.Write(h.Territory);
                    o.Write(h.Delegated.Count);
                    foreach (string g in h.Delegated)
                    {
                        o.Write(g);
                    }
                }
            }

            o.Write(m_History.Count);
            foreach (GovernanceEvent e in m_History)
            {
                o.Write((byte)e.Kind);
                o.Write(e.Office);
                o.Write(e.Player);
                o.Write(e.By);
                o.Write(e.AtMs);
            }

            WriteTeam(o);
            WriteCover(o);
        }

        /// <summary>
        /// Reads a state written by <see cref="Write"/> under
        /// <paramref name="definition"/>. Offices the definition no longer
        /// has are dropped, so a game survives an edited script.
        /// </summary>
        public static GovernanceState Read(BinaryReader i, GovernanceDefinition definition)
        {
            int version = i.ReadInt32();
            if (version < 1 || version > SaveVersion)
            {
                throw new InvalidDataException($"governance save version {version} is not supported");
            }

            i.ReadString();   // the definition it was saved under; offices are matched by id below
            var s = new GovernanceState(definition, (VacancyPolicy)i.ReadByte())
            {
                Host = i.ReadInt32(),
            };
            s.GodModePlayer = i.ReadInt32();
            s.NowMs = i.ReadInt64();
            int offices = i.ReadInt32();
            for (int k = 0; k < offices; k++)
            {
                string id = i.ReadString();
                int count = i.ReadInt32();
                var list = new List<OfficeHolder>();
                for (int h = 0; h < count; h++)
                {
                    var holder = new OfficeHolder { Player = i.ReadInt32(), SinceMs = i.ReadInt64() };
                    holder.Territory = version >= 2 ? i.ReadByte() : (byte)0;   // version 1: no territories yet
                    int grants = i.ReadInt32();
                    var g = new List<string>();
                    for (int n = 0; n < grants; n++)
                    {
                        g.Add(i.ReadString());
                    }

                    holder.Delegated = g;
                    list.Add(holder);
                }

                if (definition.Office(id) != null)
                {
                    s.m_Holders[id] = list;
                }
            }

            int events = i.ReadInt32();
            for (int k = 0; k < events; k++)
            {
                s.m_History.Add(new GovernanceEvent
                {
                    Kind = (GovernanceEventKind)i.ReadByte(),
                    Office = i.ReadString(),
                    Player = i.ReadInt32(),
                    By = i.ReadInt32(),
                    AtMs = i.ReadInt64(),
                });
            }

            if (version >= 3)
            {
                s.ReadTeam(i);   // versions 1 and 2: the team starts loyal, nobody fired yet
            }

            if (version >= 4)
            {
                s.ReadCover(i);   // versions 1 to 3: nobody dropped out
            }

            return s;
        }
    }
}
