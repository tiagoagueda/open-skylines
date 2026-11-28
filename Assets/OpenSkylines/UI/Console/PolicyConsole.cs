using System;
using System.Globalization;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Districts;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics.Policies;
using OpenSkylines.Core.Terrain;

namespace OpenSkylines.UI
{
    /// <summary>The <c>policy</c> console command (issues #318, #319): the policies, those in force, and enacting or repealing one (see docs/COMMANDS.md).</summary>
    static class PolicyConsole
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        const string Usage = "Usage: policy [list | <id> [town|<district>] [value] | repeal <id> [town|<district>]]";

        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "policy",
                Usage = "[list | <id> [town|<district>] [value] | repeal <id> [town|<district>]]",
                Help = "Shows the policies in force; lists every policy with its values; or proposes putting one in force (or a new value) or repealing it, across the town or in a district (by number or name). It goes through politics as the rules say.",
                Run = Policy,
            });
        }

        static string Policy(string[] args)
        {
            PolicyBook book = PolicySession.Book;
            PolicyCatalog catalog = PolicySession.Catalog;
            if (args.Length == 0)
            {
                if (book.Count == 0) return Translations.T("No policy is in force.");
                var b = new StringBuilder();
                foreach (PolicyInForce p in book.All)
                {
                    PolicyDefinition d = catalog.Find(p.Id);
                    if (b.Length > 0) b.Append('\n');
                    b.Append(d == null ? p.Id : Translations.T(d.Name)).Append(": ").Append(Where(p.District));
                    if (d != null && d.Value.Has) b.Append(", ").Append(Shown(d, p.Value));
                }

                return b.ToString();
            }

            if (args[0].Equals("list", StringComparison.OrdinalIgnoreCase))
            {
                var b = new StringBuilder();
                foreach (PolicyDefinition d in catalog.All)
                {
                    if (b.Length > 0) b.Append('\n');
                    b.Append(d.Id).Append(" - ").Append(Translations.T(d.Name));
                    string scope = d.Scopes == PolicyScopes.District ? Translations.T("districts") : d.Scopes == PolicyScopes.City ? Translations.T("the town") : Translations.T("the town or districts");
                    b.Append(" (").Append(scope);
                    if (d.Value.Has)
                    {
                        b.Append("; ").Append(d.Value.IsChoice ? Choices(d) : $"{d.Value.Min.ToString(Inv)}..{d.Value.Max.ToString(Inv)} {d.Value.Unit}".TrimEnd())
                            .Append(", ").Append(Translations.T("default")).Append(' ').Append(Shown(d, d.Value.Default));
                    }

                    b.Append(')');
                }

                return b.ToString();
            }

            bool repeal = args[0].Equals("repeal", StringComparison.OrdinalIgnoreCase);
            int at = repeal ? 1 : 0;
            if (args.Length <= at) return Usage;
            PolicyDefinition policy = catalog.Find(args[at]);
            if (policy == null) return Translations.T("No policy '{0}'. Try 'policy list'.", args[at]);

            // The place comes next: "town", or a district by number or name. A last plain number of a
            // policy with a value is the value ("policy speed_limit 30" is across the town).
            byte district = 0;
            int next = at + 1;
            if (args.Length > next)
            {
                string place = args[next];
                bool lastNumber = args.Length == next + 1 && policy.Value.Has && !repeal && int.TryParse(place, NumberStyles.Integer, Inv, out _);
                if (place.Equals("town", StringComparison.OrdinalIgnoreCase))
                {
                    next++;
                }
                else if (!lastNumber)
                {
                    if (!FindDistrict(place, out district)) return Translations.T("No district '{0}'.", place);
                    next++;
                }
            }

            if (repeal)
            {
                CommandQueue.Enqueue(new RepealPolicyCommand(policy.Id, district));
                return Translations.T("Repealing {0} ({1}): it goes through politics as the rules say.", Translations.T(policy.Name), Where(district));
            }

            int? value = null;
            if (args.Length > next)
            {
                if (!int.TryParse(args[next], NumberStyles.Integer, Inv, out int v)) return Usage;
                value = v;
            }

            CommandQueue.Enqueue(new EnactPolicyCommand(policy.Id, district, value));
            return Translations.T("Proposing {0} ({1}): it goes through politics as the rules say.", Translations.T(policy.Name), Where(district));
        }

        static bool FindDistrict(string arg, out byte id)
        {
            id = 0;
            if (!MapSession.HasMap) return false;
            DistrictSet districts = MapSession.Current.Districts;
            if (byte.TryParse(arg, NumberStyles.Integer, Inv, out byte n) && districts.Contains(n))
            {
                id = n;
                return true;
            }

            foreach (District d in districts.All)
            {
                if (string.Equals(d.Name, arg, StringComparison.OrdinalIgnoreCase))
                {
                    id = d.Id;
                    return true;
                }
            }

            return false;
        }

        static string Where(byte district) =>
            district == 0 ? Translations.T("across the town") : (MapSession.HasMap ? MapSession.Current.Districts.Find(district)?.Name : null) ?? district.ToString(Inv);

        static string Shown(PolicyDefinition d, int value) => d.Value.IsChoice ? Translations.T(d.ValueText(value)) : d.ValueText(value);

        static string Choices(PolicyDefinition d)
        {
            var b = new StringBuilder();
            for (int i = 0; i < d.Value.Choices.Count; i++)
            {
                if (i > 0) b.Append(", ");
                b.Append((d.Value.Min + i).ToString(Inv)).Append(' ').Append(Translations.T(d.Value.Choices[i]));
            }

            return b.ToString();
        }
    }
}
