using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Multiplayer
{
    /// <summary>One line of a <see cref="DedicatedSeating"/>: who (a slot or a name) and what (the mayor, an office, or watching).</summary>
    public sealed class DedicatedSeat
    {
        /// <summary>The player's number in the lobby (0 to 15; written 1 to 16, as "#1"), or -1 when the line names a player by name.</summary>
        public int Player = -1;

        /// <summary>The player's name as written (matched ignoring case), or null when the line names a slot.</summary>
        public string Name;

        /// <summary>The office id, or empty for the head of the municipality (the mayor).</summary>
        public string Office = string.Empty;

        /// <summary>The player watches: never seated by the plan, nor made mayor as the first to come.</summary>
        public bool Watch;

        public bool IsHead => !Watch && Office.Length == 0;
    }

    /// <summary>
    /// Who gets which office on a dedicated server (#448; docs/MULTIPLAYER.md,
    /// "Lobby"): <c>-osroles</c> on its command line, as text or as a file.
    /// Each entry is <c>who=what</c>, separated by commas, semicolons or
    /// lines: <c>who</c> is a player's name (matched ignoring case) or a slot
    /// (<c>#1</c> is the first player number, as the lobby shows it);
    /// <c>what</c> is <c>mayor</c> (or <c>head</c>: the head of the governed
    /// municipality, whatever the ruleset calls it), <c>watch</c>, or an
    /// office id of the ruleset (<c>treasurer</c>, <c>transport</c> in <c>core.rules/generic</c>).
    /// A line starting with <c>#</c> and a space is a comment.
    ///
    /// The lobby (<see cref="LobbyController.Seating"/>) seats each player who
    /// comes and matches an entry, slot before name; a seated player who
    /// leaves before the start is unseated, and seated again on coming back.
    /// When the plan names a mayor, nobody else becomes mayor by coming first,
    /// and the server's lobby waits for that mayor (<see cref="StartProblem"/>);
    /// otherwise the first player without an entry becomes mayor, as without a
    /// plan. Pure and deterministic: it only proposes lobby changes, which the
    /// coordinator sequences like any other. Names are not proof of who
    /// someone is: anyone may join under any name.
    /// </summary>
    public sealed class DedicatedSeating
    {
        /// <summary>Entries in a plan at most.</summary>
        public const int MaxEntries = 64;

        /// <summary>A plan's text at most (characters), inline or from a file.</summary>
        public const int MaxTextChars = 16 * 1024;

        readonly List<DedicatedSeat> m_Seats;

        DedicatedSeating(List<DedicatedSeat> seats)
        {
            m_Seats = seats;
        }

        public IReadOnlyList<DedicatedSeat> Seats => m_Seats;

        /// <summary>The plan names who is mayor.</summary>
        public bool NamesAMayor => m_Seats.Any(s => s.IsHead);

        /// <summary>
        /// Reads a plan; null, with the reasons in <paramref name="errors"/>
        /// (English, for the log), when any entry is wrong. Never throws.
        /// </summary>
        public static DedicatedSeating Parse(string text, List<string> errors)
        {
            errors ??= new List<string>();
            int before = errors.Count;
            if (text == null || text.Length > MaxTextChars)
            {
                errors.Add($"a seating plan is at most {MaxTextChars} characters");
                return null;
            }

            var seats = new List<DedicatedSeat>();
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in text.Split('\n', '\r', ',', ';'))
            {
                string entry = raw.Trim();
                if (entry.Length == 0 || IsComment(entry))
                {
                    continue;
                }

                if (seats.Count >= MaxEntries)
                {
                    errors.Add($"a seating plan has at most {MaxEntries} entries");
                    break;
                }

                int eq = entry.IndexOf('=');
                if (eq <= 0 || eq == entry.Length - 1)
                {
                    errors.Add($"\"{Clip(entry)}\": write who=what, for example Ana=mayor or #2=treasurer");
                    continue;
                }

                string who = entry.Substring(0, eq).Trim();
                string what = entry.Substring(eq + 1).Trim();
                var seat = new DedicatedSeat();
                if (who.StartsWith("#", StringComparison.Ordinal))
                {
                    if (!int.TryParse(who.Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out int slot) || slot < 1 || slot > LobbyState.MaxPlayers)
                    {
                        errors.Add($"\"{Clip(who)}\": a slot is #1 to #{LobbyState.MaxPlayers}");
                        continue;
                    }

                    seat.Player = slot - 1;
                }
                else
                {
                    seat.Name = LobbyState.CleanName(who);
                    if (seat.Name == null)
                    {
                        errors.Add($"\"{Clip(who)}\": a name is 1 to {LobbyState.MaxNameChars} characters, without control characters");
                        continue;
                    }
                }

                string key = seat.Name ?? who;
                if (!keys.Add(key))
                {
                    errors.Add($"\"{Clip(who)}\" is named twice");
                    continue;
                }

                string lower = what.ToLowerInvariant();
                if (lower == "mayor" || lower == "head")
                {
                    seat.Office = string.Empty;
                }
                else if (lower == "watch")
                {
                    seat.Watch = true;
                }
                else if (what.Length > 0 && LobbyState.IsOfficeId(what))
                {
                    seat.Office = what;
                }
                else
                {
                    errors.Add($"\"{Clip(what)}\": an office is mayor, watch, or an office id of the ruleset (lower-case, like treasurer)");
                    continue;
                }

                if (seat.IsHead && seats.Any(s => s.IsHead))
                {
                    errors.Add("a seating plan names one mayor at most");
                    continue;
                }

                seats.Add(seat);
            }

            return errors.Count == before ? new DedicatedSeating(seats) : null;
        }

        /// <summary>
        /// The plan of <c>-osroles</c>: the switch's value itself when it has
        /// an <c>=</c> (<c>"Ana=mayor,Rui=treasurer"</c>), else the file it
        /// names (local, the server operator's own; at most
        /// <see cref="MaxTextChars"/> characters). Null, with reasons, when it
        /// cannot be read or is wrong.
        /// </summary>
        public static DedicatedSeating FromSwitch(string value, List<string> errors)
        {
            errors ??= new List<string>();
            if (string.IsNullOrWhiteSpace(value))
            {
                errors.Add("-osroles needs a plan (Ana=mayor,Rui=treasurer) or a file");
                return null;
            }

            if (value.IndexOf('=') >= 0)
            {
                return Parse(value, errors);
            }

            try
            {
                var file = new System.IO.FileInfo(value);
                if (!file.Exists)
                {
                    errors.Add($"no seating plan file {value}");
                    return null;
                }

                if (file.Length > MaxTextChars * 4L)
                {
                    errors.Add($"the seating plan file {value} is too big (at most {MaxTextChars} characters)");
                    return null;
                }

                return Parse(System.IO.File.ReadAllText(file.FullName), errors);
            }
            catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException || e is System.Security.SecurityException)
            {
                errors.Add($"cannot read the seating plan file {value}: {e.Message}");
                return null;
            }
        }

        static bool IsComment(string entry) => entry[0] == '#' && (entry.Length == 1 || char.IsWhiteSpace(entry[1]));

        static string Clip(string s) => s.Length <= 40 ? s : s.Substring(0, 40) + "…";

        /// <summary>The entry for <paramref name="player"/>: their slot's, else their name's, else null.</summary>
        public DedicatedSeat For(LobbyPlayer player)
        {
            if (player == null)
            {
                return null;
            }

            return m_Seats.FirstOrDefault(s => s.Player == player.Number)
                ?? m_Seats.FirstOrDefault(s => s.Name != null && string.Equals(s.Name, player.Name, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// The changes that bring <paramref name="lobby"/> in line with the
        /// plan, issued by <paramref name="by"/> (the dedicated server), in
        /// the order to sequence them: unseat seated players who left, seat
        /// the players the plan names, then (if the plan names no mayor and
        /// nobody connected is mayor) the first connected player with no entry
        /// as mayor. Empty when the lobby already agrees. A change the lobby
        /// then refuses (an office taken twice) is simply not applied.
        /// </summary>
        public List<LobbyChange> Changes(LobbyState lobby, int by)
        {
            var changes = new List<LobbyChange>();
            if (lobby == null)
            {
                return changes;
            }

            var seats = new Dictionary<int, (string office, bool seated)>();
            foreach (LobbyPlayer p in lobby.Players)
            {
                LobbySeat s = lobby.SeatOf(p.Number);
                if (s != null && !p.Connected)
                {
                    changes.Add(LobbyChange.Unseat(by, p.Number));
                    continue;
                }

                seats[p.Number] = s == null ? (null, false) : (s.Office, true);
            }

            bool headTaken = seats.Values.Any(v => v.seated && v.office.Length == 0);
            foreach (LobbyPlayer p in lobby.Players.Where(x => x.Connected))
            {
                DedicatedSeat entry = For(p);
                if (entry == null || entry.Watch)
                {
                    continue;
                }

                (string office, bool seated) now = seats[p.Number];
                if (now.seated && now.office == entry.Office && lobby.SeatOf(p.Number).Municipality == LobbyState.GovernedMunicipality)
                {
                    continue;
                }

                if (entry.IsHead && headTaken)
                {
                    // Someone else is mayor (the plan names a mayor, so only a name twice can do that): leave them be.
                    continue;
                }

                changes.Add(LobbyChange.Seat(by, p.Number, LobbyState.GovernedMunicipality, entry.Office));
                headTaken |= entry.IsHead;
            }

            if (!NamesAMayor && !headTaken)
            {
                LobbyPlayer first = lobby.Players.FirstOrDefault(p => p.Connected && !seats[p.Number].seated && For(p) == null);
                if (first != null)
                {
                    changes.Add(LobbyChange.Seat(by, first.Number, LobbyState.GovernedMunicipality));
                }
            }

            return changes;
        }

        /// <summary>
        /// Why a dedicated server's lobby should not start yet under this
        /// plan, or null: when the plan names a mayor, the game waits until
        /// that mayor is seated. English (translate before showing).
        /// </summary>
        public string StartProblem(LobbyState lobby)
        {
            if (lobby == null || !NamesAMayor)
            {
                return null;
            }

            int head = lobby.HeadOf(LobbyState.GovernedMunicipality);
            DedicatedSeat entry = head < 0 ? null : For(lobby.Player(head));
            return entry != null && entry.IsHead ? null : Translations.Mark("Waiting for the mayor the seating plan names.");
        }
    }
}
