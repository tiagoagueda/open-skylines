using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Politics
{
    /// <summary>One holder of an office as the team panel shows it, with what the viewer may do about them.</summary>
    public sealed class TeamSeat
    {
        public int Player { get; internal set; }

        /// <summary>What the appointer handed them, as single permissions, sorted.</summary>
        public IReadOnlyList<string> Delegated { get; internal set; } = Array.Empty<string>();

        public long SinceMs { get; internal set; }

        /// <summary>The district they serve in a territorial office (0: none); 0 for other offices.</summary>
        public byte Territory { get; internal set; }

        public bool IsViewer { get; internal set; }
        public bool IsHuman => GovernanceActors.IsHuman(Player);

        /// <summary>The viewer may remove them (perhaps through a vote: <see cref="TeamOffice.DismissNeedsVote"/>).</summary>
        public bool CanDismiss { get; internal set; }

        /// <summary>This is the viewer, in an appointed office they may leave.</summary>
        public bool CanResign { get; internal set; }

        /// <summary>The viewer may change what they are given.</summary>
        public bool CanDelegate { get; internal set; }
    }

    /// <summary>One office as the team panel shows it: who holds it, who runs it while vacant, and what the viewer may do.</summary>
    public sealed class TeamOffice
    {
        public OfficeDefinition Office { get; internal set; }
        public GovernmentTier Level { get; internal set; }
        public IReadOnlyList<TeamSeat> Seats { get; internal set; } = Array.Empty<TeamSeat>();
        public bool Vacant => Seats.Count == 0;

        /// <summary>People running it while it is vacant (its appointer, in single player).</summary>
        public IReadOnlyList<int> Acting { get; internal set; } = Array.Empty<int>();

        /// <summary>No person holds or runs it: the game does.</summary>
        public bool RunByGame { get; internal set; }

        /// <summary>The viewer holds it.</summary>
        public bool Held { get; internal set; }

        /// <summary>Free seats; for a territorial office, summed over the districts the panel was given.</summary>
        public int FreeSeats { get; internal set; }

        /// <summary>For a territorial office: the districts (of those the panel was given) with a free seat, sorted; appointments name one.</summary>
        public IReadOnlyList<byte> FreeTerritories { get; internal set; } = Array.Empty<byte>();

        /// <summary>The viewer may fill a seat now (perhaps through a vote: <see cref="AppointNeedsVote"/>).</summary>
        public bool CanAppoint { get; internal set; }

        public bool AppointNeedsVote => Office.AppointmentVote;
        public bool DismissNeedsVote => Office.DismissalVote;

        /// <summary>Whom the viewer may appoint: <see cref="GovernanceActors.Ai"/> (a party colleague) and people who may hold it and do not yet.</summary>
        public IReadOnlyList<int> Candidates { get; internal set; } = Array.Empty<int>();

        /// <summary>What every holder may do, as single permissions.</summary>
        public IReadOnlyList<string> Permissions { get; internal set; } = Array.Empty<string>();

        /// <summary>What the viewer could hand a holder: the office's delegable permissions the viewer has.</summary>
        public IReadOnlyList<string> Delegable { get; internal set; } = Array.Empty<string>();
    }

    /// <summary>
    /// The team panel's model: every office of the hierarchy, level by
    /// level, with its holders and the actions open to the viewer. Plain
    /// C#; the panel reads it and acts through the governance commands, so
    /// the rules are still checked when the command applies.
    /// </summary>
    public static class GovernanceTeam
    {
        /// <summary>
        /// The offices, from the top level down and in script order within a
        /// level. <paramref name="players"/> are the people in the game (the
        /// co-op roster); without it, the viewer and anyone holding an office.
        /// <paramref name="territories"/> are the map's districts, for the
        /// seats of territorial offices (issue #327); without them, no district
        /// has a free seat.
        /// </summary>
        public static List<TeamOffice> Offices(GovernanceState s, int viewer, IEnumerable<int> players = null, IEnumerable<byte> territories = null)
        {
            List<byte> districts = (territories ?? Enumerable.Empty<byte>()).Where(t => t != 0).Distinct().OrderBy(t => t).ToList();
            GovernanceDefinition d = s.Definition;
            List<int> people = (players ?? d.Offices.SelectMany(o => s.HoldersOf(o.Id)).Select(h => h.Player))
                .Append(viewer).Where(GovernanceActors.IsHuman).Distinct().OrderBy(p => p).ToList();
            SortedSet<string> own = s.PermissionsOf(viewer);
            var result = new List<TeamOffice>();
            foreach (GovernmentTier level in d.Levels)
            {
                foreach (OfficeDefinition o in d.Offices.Where(o => o.Level == level.Id))
                {
                    result.Add(Build(s, o, level, viewer, people, own, districts));
                }
            }

            return result;
        }

        static TeamOffice Build(GovernanceState s, OfficeDefinition o, GovernmentTier level, int viewer, List<int> people, SortedSet<string> own, List<byte> districts)
        {
            GovernanceDefinition d = s.Definition;
            IReadOnlyList<OfficeHolder> holders = s.HoldersOf(o.Id);
            bool mayDismiss = s.CanDismiss(viewer, o.Id);
            bool mayDelegate = s.CanDelegate(viewer, o.Id);
            var seats = holders.Select(h => new TeamSeat
            {
                Player = h.Player,
                Delegated = Permissions.Expand(h.Delegated, d.KnownPermissions),
                SinceMs = h.SinceMs,
                Territory = o.Territorial ? h.Territory : (byte)0,
                IsViewer = h.Player == viewer,
                CanDismiss = mayDismiss,
                CanResign = h.Player == viewer && o.Filling == OfficeFilling.Appointment,
                CanDelegate = mayDelegate,
            }).ToList();

            bool canAppoint = s.CanAppoint(viewer, o.Id);
            var candidates = new List<int>();
            if (canAppoint)
            {
                // A party colleague can serve each district of a territorial office.
                if (o.Territorial || holders.All(h => h.Player != GovernanceActors.Ai))
                {
                    candidates.Add(GovernanceActors.Ai);
                }

                candidates.AddRange(people.Where(p => holders.All(h => h.Player != p) && s.IsPlayableBy(o.Id, p)));
            }

            // A territorial office's seats count per district.
            List<byte> freeTerritories = o.Territorial
                ? districts.Where(t => s.HoldersIn(o.Id, t).Count < o.MaxHolders).ToList()
                : new List<byte>();
            int freeSeats = o.Territorial
                ? districts.Sum(t => Math.Max(0, o.MaxHolders - s.HoldersIn(o.Id, t).Count))
                : Math.Max(0, o.MaxHolders - holders.Count);
            if (o.Territorial && freeTerritories.Count == 0)
            {
                canAppoint = false;
            }

            return new TeamOffice
            {
                Office = o,
                Level = level,
                Seats = seats,
                Acting = s.ActingPlayers(o.Id),
                RunByGame = s.RunByAi(o.Id),
                Held = holders.Any(h => h.Player == viewer),
                FreeSeats = freeSeats,
                FreeTerritories = freeTerritories,
                CanAppoint = canAppoint && candidates.Count > 0,
                Candidates = candidates,
                Permissions = d.PermissionsOf(o),
                Delegable = Permissions.Expand(o.Delegable, d.KnownPermissions).Where(own.Contains).ToList(),
            };
        }

        /// <summary>What a holder is given after the viewer turns <paramref name="permission"/> on or off: the list for <c>DelegateCommand</c>.</summary>
        public static List<string> Toggle(IEnumerable<string> delegated, string permission)
        {
            var set = new SortedSet<string>(delegated ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            if (!set.Remove(permission))
            {
                set.Add(permission);
            }

            return set.ToList();
        }

        /// <summary>The Lucide pictogram of a permission's area (<c>finance.taxes</c>: coins).</summary>
        public static string AreaIcon(string permission)
        {
            int dot = permission?.IndexOf('.') ?? -1;
            string area = dot < 0 ? permission ?? string.Empty : permission.Substring(0, dot);
            switch (area)
            {
                case "roads": return "route";
                case "terrain": return "mountain";
                case "planning": return "layout-grid";
                case "buildings": return "building-2";
                case "props": return "trees";
                case "utilities": return "zap";
                case "services": return "hospital";
                case "transport": return "bus";
                case "finance": return "coins";
                case "politics": return "vote";
                case "team": return "users";
                case "state": return "landmark";
                case "game": return "gamepad-2";
                default: return "package";
            }
        }

        /// <summary>How an office is filled and removed, one line each, translated: the office's tooltip.</summary>
        public static string Describe(GovernanceDefinition d, OfficeDefinition o)
        {
            var lines = new List<string> { o.Name };
            switch (o.Filling)
            {
                case OfficeFilling.Election:
                    lines.Add(o.ElectedBy == null ? Translations.T("Elected by the voters") : Translations.T("Elected through {0}", d.Body(o.ElectedBy)?.Name ?? o.ElectedBy));
                    break;
                case OfficeFilling.Appointment:
                    lines.Add(Translations.T("Appointed by {0}", d.Office(o.AppointedBy)?.Name ?? o.AppointedBy) + (o.AppointmentVote ? " · " + Translations.T("needs a vote") : string.Empty));
                    break;
                case OfficeFilling.ExOfficio:
                    lines.Add(Translations.T("Held by whoever is {0}", d.Office(o.HolderOf)?.Name ?? o.HolderOf));
                    break;
            }

            if (o.DismissedBy.Count > 0)
            {
                lines.Add(Translations.T("Can be dismissed by {0}", string.Join(", ", o.DismissedBy.Select(b => d.Office(b)?.Name ?? b))) + (o.DismissalVote ? " · " + Translations.T("needs a vote") : string.Empty));
            }

            if (o.Playable != Playability.Yes)
            {
                lines.Add(o.Playable == Playability.GodMode ? Translations.T("Playable in god mode") : Translations.T("Run by the game"));
            }

            return string.Join("\n", lines);
        }
    }
}
