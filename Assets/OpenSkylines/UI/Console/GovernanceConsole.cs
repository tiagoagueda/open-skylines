using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.UI
{
    /// <summary>The <c>gov</c> console command: the government hierarchy, who holds what, and team changes (see docs/COMMANDS.md).</summary>
    static class GovernanceConsole
    {
        // A territorial office (a district manager, a parish president) takes the district's number after the player (appoint) or the office (role).
        const string Usage = "[tree | office <id> | appoint <office> <player|ai> [district] [permission...] | dismiss <office> <player|ai> | delegate <office> <player|ai> [permission...] | resign <office> | role <office> [district] | speak | party <id> | run | team]";

        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "gov",
                Usage = Usage,
                Help = "Shows your offices and what they allow, the government hierarchy, or an office; appoints, dismisses and delegates; 'role' moves you into an office to try its tools; 'speak', 'party' and 'run' speak out against the head, change party and run against the head; 'team' shows loyalty and former members.",
                Run = Run,
            });
        }

        static string Run(string[] args)
        {
            GovernanceState s = GovernanceSession.Current;
            if (s == null)
            {
                return Translations.T("No government yet: start or load a game.");
            }

            string verb = args.Length == 0 ? string.Empty : args[0].ToLowerInvariant();
            switch (verb)
            {
                case "":
                    return Mine(s);
                case "tree":
                    return Tree(s);
                case "office" when args.Length >= 2:
                    return Office(s, args[1]);
                case "appoint" when args.Length >= 3 && TryPlayer(args[2], out int a):
                    if (s.Definition.Office(args[1])?.Territorial == true)
                    {
                        byte district = args.Length >= 4 && TryDistrict(args[3], out byte n) ? n : (byte)0;
                        return Queue(new AppointCommand(args[1], a, args.Skip(district == 0 ? 3 : 4), district));
                    }

                    return Queue(new AppointCommand(args[1], a, args.Skip(3)));
                case "dismiss" when args.Length >= 3 && TryPlayer(args[2], out int d):
                    return Queue(new DismissCommand(args[1], d));
                case "delegate" when args.Length >= 3 && TryPlayer(args[2], out int g):
                    return Queue(new DelegateCommand(args[1], g, args.Skip(3)));
                case "resign" when args.Length >= 2:
                    return Queue(new ResignCommand(args[1]));
                case "speak":
                    return Queue(new SpeakOutCommand());
                case "party" when args.Length >= 2 && int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int party):
                    return Queue(new ChangePartyCommand(party));
                case "run":
                    return Queue(new RunAgainstMayorCommand());
                case "team":
                    return Team(s);
                case "role" when args.Length >= 2:
                    if (s.Definition.Office(args[1]) == null)
                    {
                        return Translations.T("Unknown office {0}. Try 'gov tree'.", args[1]);
                    }

                    return Queue(new TakeOfficeCommand(args[1], GovernanceSession.LocalPlayer,
                        args.Length >= 3 && TryDistrict(args[2], out byte at) ? at : (byte)0));
                default:
                    return "Usage: gov " + Usage;
            }
        }

        static string Queue(ISimCommand command)
        {
            CommandQueue.Enqueue(command);
            return Translations.T("Done at the next tick; the timeline says if it was refused.");
        }

        static bool TryPlayer(string word, out int player)
        {
            if (word.Equals("ai", StringComparison.OrdinalIgnoreCase))
            {
                player = GovernanceActors.Ai;
                return true;
            }

            // Players are numbered from 1 for people, from 0 inside the game.
            bool ok = int.TryParse(word, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= 1;
            player = ok ? n - 1 : GovernanceActors.Ai;
            return ok;
        }

        static bool TryDistrict(string word, out byte district) =>
            byte.TryParse(word, NumberStyles.Integer, CultureInfo.InvariantCulture, out district) && district > 0;

        static string Who(int player) => GovernanceText.Who(player, GovernanceSession.LocalPlayer);

        // A holder, with the district they serve in a territorial office.
        static string Holder(OfficeDefinition o, OfficeHolder h) =>
            o.Territorial ? Who(h.Player) + " (" + Translations.T("district {0}", h.Territory) + ")" : Who(h.Player);

        static string Mine(GovernanceState s)
        {
            int me = GovernanceSession.LocalPlayer;
            var sb = new StringBuilder();
            sb.AppendLine(Translations.T("Government: {0}", s.Definition.Name));
            List<OfficeDefinition> held = s.OfficesOf(me).ToList();
            sb.AppendLine(Translations.T("Your offices: {0}", held.Count == 0 ? "-" : string.Join(", ", held.Select(o => o.Name))));
            List<OfficeDefinition> acting = s.ActingFor(me).ToList();
            if (acting.Count > 0)
            {
                sb.AppendLine(Translations.T("You also run, until someone is appointed: {0}", string.Join(", ", acting.Select(o => o.Name))));
            }

            sb.Append(Translations.T("You may: {0}", string.Join(", ", s.PermissionsOf(me).Select(GovernanceText.Name))));
            return sb.ToString();
        }

        static string Tree(GovernanceState s)
        {
            GovernanceDefinition d = s.Definition;
            var sb = new StringBuilder();
            foreach (GovernmentTier level in d.Levels)
            {
                int depth = d.PathTo(level.Id).Count() - 1;
                sb.Append(new string(' ', depth * 2)).Append(level.Name).Append(" [").Append(DataTable.SnakeCase(level.Kind.ToString())).AppendLine("]");
                foreach (OfficeDefinition o in d.Offices.Where(o => o.Level == level.Id))
                {
                    string holders = s.IsVacant(o.Id)
                        ? (s.ActingPlayers(o.Id).Count > 0 ? Translations.T("vacant, run by {0}", string.Join(", ", s.ActingPlayers(o.Id).Select(Who))) : Translations.T("vacant"))
                        : string.Join(", ", s.HoldersOf(o.Id).Select(h => Holder(o, h)));
                    string above = o.ReportsTo == null ? string.Empty : " ← " + (d.Office(o.ReportsTo)?.Name ?? o.ReportsTo);
                    sb.Append(new string(' ', depth * 2 + 2)).Append(o.Id).Append(": ").Append(o.Name).Append(above).Append(" · ").AppendLine(holders);
                }
            }

            return sb.ToString().TrimEnd();
        }

        /// <summary>The team's politics: how loyal each party colleague the game plays is, and what former members do.</summary>
        static string Team(GovernanceState s)
        {
            var sb = new StringBuilder();
            foreach (OfficeDefinition o in s.Definition.Offices)
            {
                int loyalty = s.LoyaltyOf(o.Id);
                if (loyalty >= 0)
                {
                    sb.AppendLine(Translations.T("{0}: a party colleague, loyalty {1}%", o.Name, loyalty / 100));
                }
            }

            foreach (FormerMember f in s.FormerMembers)
            {
                string office = f.Office == null ? "-" : s.Definition.Office(f.Office)?.Name ?? f.Office;
                string fate = f.Fate == FormerMemberFate.RunsAgainstMayor ? Translations.T("runs against the head")
                    : f.Fate == FormerMemberFate.ChangedParty ? Translations.T("changed party")
                    : Translations.T("undecided");
                sb.AppendLine(Translations.T("Former {0}: {1} ({2})", office, Who(f.Player), fate));
            }

            int me = GovernanceSession.LocalPlayer;
            if (s.IsRunningAgainstHead(me))
            {
                sb.AppendLine(Translations.T("You run against the head at the next election."));
            }

            string text = sb.ToString().TrimEnd();
            return text.Length == 0 ? Translations.T("No party colleagues in the team and nobody has left it.") : text;
        }

        static string Office(GovernanceState s, string id)
        {
            GovernanceDefinition d = s.Definition;
            OfficeDefinition o = d.Office(id);
            if (o == null)
            {
                return Translations.T("Unknown office {0}. Try 'gov tree'.", id);
            }

            var sb = new StringBuilder();
            sb.AppendLine($"{o.Name} ({o.Id}) · {d.Level(o.Level)?.Name}");
            switch (o.Filling)
            {
                case OfficeFilling.Election:
                    sb.AppendLine(o.ElectedBy == null ? Translations.T("Elected by the voters") : Translations.T("Elected through {0}", d.Body(o.ElectedBy)?.Name ?? o.ElectedBy));
                    break;
                case OfficeFilling.Appointment:
                    sb.AppendLine(Translations.T("Appointed by {0}", d.Office(o.AppointedBy)?.Name ?? o.AppointedBy) + (o.AppointmentVote ? " · " + Translations.T("needs a vote") : string.Empty));
                    break;
                case OfficeFilling.ExOfficio:
                    sb.AppendLine(Translations.T("Held by whoever is {0}", d.Office(o.HolderOf)?.Name ?? o.HolderOf));
                    break;
            }

            if (o.DismissedBy.Count > 0)
            {
                sb.AppendLine(Translations.T("Can be dismissed by {0}", string.Join(", ", o.DismissedBy.Select(b => d.Office(b)?.Name ?? b))) + (o.DismissalVote ? " · " + Translations.T("needs a vote") : string.Empty));
            }

            sb.AppendLine(o.Playable switch
            {
                Playability.Yes => Translations.T("Playable"),
                Playability.GodMode => Translations.T("Playable in god mode"),
                _ => Translations.T("Run by the game"),
            });
            sb.AppendLine(Translations.T("May: {0}", string.Join(", ", d.PermissionsOf(o).Select(GovernanceText.Name))));
            if (o.Delegated)
            {
                sb.AppendLine(Translations.T("Can be given: {0}", string.Join(", ", Permissions.Expand(o.Delegable, d.KnownPermissions).Select(GovernanceText.Name))));
            }

            if (o.Territorial)
            {
                sb.AppendLine(Translations.T("Each holder serves one district and acts on the map only there"));
            }

            sb.Append(Translations.T("Held by: {0}", s.IsVacant(o.Id) ? "-" : string.Join(", ", s.HoldersOf(o.Id).Select(h => Holder(o, h)))));
            return sb.ToString();
        }
    }
}
