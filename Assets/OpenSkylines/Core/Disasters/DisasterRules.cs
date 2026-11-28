using System;
using System.Collections.Generic;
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
            };
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_Current = null;
    }
}
