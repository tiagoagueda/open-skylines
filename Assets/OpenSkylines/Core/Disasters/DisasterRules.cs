using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;

namespace OpenSkylines.Core.Disasters
{
    /// <summary>
    /// The ruleset's say on disasters (its <c>disasters</c> table, see
    /// docs/RULESETS.md "Disasters"): a factor on the new-game frequency and
    /// one per kind. Set by <c>Rules.Use</c> when a game starts; the defaults
    /// (1 for all) without a ruleset.
    /// </summary>
    public sealed class DisasterRules
    {
        /// <summary>Times the setup's frequency (<c>disasters.frequency</c>).</summary>
        public double Frequency = 1d;

        /// <summary>Per kind id, times its rate (<c>disasters.kinds</c>); kinds left out are 1.</summary>
        public readonly SortedDictionary<string, double> Kinds = new SortedDictionary<string, double>(StringComparer.Ordinal);

        public double KindFactor(string kindId) => kindId != null && Kinds.TryGetValue(kindId, out double f) ? f : 1d;

        /// <summary>The rules in force; never null.</summary>
        public static DisasterRules Current
        {
            get => s_Current ??= new DisasterRules();
            set => s_Current = value;
        }

        static DisasterRules s_Current;

        /// <summary>
        /// The scheduler's settings for a game's setup under these rules:
        /// natural disasters when the setup has them on, the setup's frequency
        /// times the ruleset's, the per-kind factors, and god mode from the cheat.
        /// </summary>
        public DisasterSettings SettingsFor(GameSetup setup)
        {
            setup ??= new GameSetup();
            double frequency = Math.Max(0d, setup.DisasterFrequency) * Math.Max(0d, Frequency);
            return new DisasterSettings
            {
                Natural = setup.Disasters == DisasterSetting.On,
                Frequency = double.IsNaN(frequency) ? 1d : frequency,
                GodMode = setup.Has(Cheats.GodModeDisasters),
                KindFactor = Kinds.Count == 0 ? (Func<string, double>)null : KindFactor,
                Chosen = setup.DisasterKinds,
            };
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_Current = null;
    }

    /// <summary>
    /// The player's choice of which kinds of disaster happen and how often
    /// (issue #765, <see cref="GameSetup.DisasterKinds"/>): a percent per kind,
    /// 100 when not listed, 0 for never. Lines are "kind id=percent".
    /// </summary>
    public static class DisasterChoices
    {
        public const int Never = 0, Usual = 100, Most = 400;

        /// <summary>The choices offered, percent.</summary>
        public static readonly int[] Steps = { Never, 25, 50, Usual, 200, Most };

        /// <summary>Their names, English, in the order of <see cref="Steps"/>.</summary>
        public static readonly string[] StepNames =
        {
            Translations.Mark("Never"), Translations.Mark("Rarely"), Translations.Mark("Less often"),
            Translations.Mark("As usual"), Translations.Mark("More often"), Translations.Mark("Very often"),
        };

        /// <summary>
        /// Whether the player may choose for this kind: not one that only god mode sets off.
        /// </summary>
        public static bool Offered(DisasterKind kind) => kind != null && !kind.GodModeOnly;

        /// <summary>A kind's percent in these lines (100 when not listed or not readable).</summary>
        public static int PercentOf(IReadOnlyList<string> lines, string kindId)
        {
            if (lines == null || string.IsNullOrEmpty(kindId)) return Usual;
            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i];
                if (line == null || line.Length <= kindId.Length + 1 || line[kindId.Length] != '=' || !line.StartsWith(kindId, StringComparison.Ordinal)) continue;
                return int.TryParse(line.Substring(kindId.Length + 1), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out int percent) ? Math.Min(Most, percent) : Usual;
            }

            return Usual;
        }

        /// <summary>The lines with a kind set to a percent (a new array, in ordinal order; 100 takes its line away).</summary>
        public static string[] With(IReadOnlyList<string> lines, string kindId, int percent)
        {
            percent = Math.Max(Never, Math.Min(Most, percent));
            var all = new List<string>();
            string prefix = kindId + "=";
            if (lines != null)
            {
                foreach (string line in lines)
                {
                    if (!string.IsNullOrEmpty(line) && !line.StartsWith(prefix, StringComparison.Ordinal)) all.Add(line);
                }
            }

            if (percent != Usual) all.Add(prefix + percent.ToString(System.Globalization.CultureInfo.InvariantCulture));
            all.Sort(StringComparer.Ordinal);
            return all.ToArray();
        }

        /// <summary>Whether a kind happens at all in a game with this setup.</summary>
        public static bool Allows(GameSetup setup, string kindId) => PercentOf(setup?.DisasterKinds, kindId) > Never;

        /// <summary>The offered step nearest a percent, as an index into <see cref="Steps"/>.</summary>
        public static int StepOf(int percent)
        {
            int best = 0;
            for (int i = 1; i < Steps.Length; i++)
            {
                if (Math.Abs(Steps[i] - percent) < Math.Abs(Steps[best] - percent)) best = i;
            }

            return best;
        }
    }
}
