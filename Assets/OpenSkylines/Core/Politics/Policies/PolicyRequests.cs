using System;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Politics.Policies
{
    /// <summary>Where a policy would be in force, as a proposal needs it: the district's name and the area it covers.</summary>
    public struct PolicyPlace
    {
        /// <summary>0 for the whole municipality.</summary>
        public byte District;

        /// <summary>The district's name (players' text, not translated); unused city-wide.</summary>
        public string Name;

        /// <summary>The district's middle and a radius that takes it in, metres; no radius when unknown.</summary>
        public MapPoint Centre;
        public int RadiusM;

        public static PolicyPlace City => new PolicyPlace();
    }

    /// <summary>
    /// The proposals that put policies in force, change their value and repeal them (issue
    /// #318), so they go through politics like any decision: the policy's decision kind (the
    /// ruleset's approvals say who decides), where it pushes the town, and what residents
    /// where it would hold and the whole town expect of it. A district's policy is a local
    /// matter: its residents weigh it as neighbours of a project (the district's area), the rest
    /// of the town by its <see cref="PolicyDefinition.TownImpactBp"/>. A city-wide one is felt
    /// by everyone as residents. Repealing is the same with every sign turned.
    /// </summary>
    public static class PolicyRequests
    {
        /// <summary>The <see cref="ProposalEffect.Kind"/> a policy's proposal carries, so it can be carried out when its payload could not be read back.</summary>
        public const string EffectKind = "policy";

        /// <summary>The effect's target: "enact:speed_limit@3" or "repeal:speed_limit@0".</summary>
        public static string EffectTarget(bool enact, string policyId, byte district) =>
            (enact ? "enact:" : "repeal:") + policyId + "@" + district.ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>Reads <see cref="EffectTarget"/> back; false when it is not one.</summary>
        public static bool ParseEffectTarget(string target, out bool enact, out string policyId, out byte district)
        {
            enact = false;
            policyId = null;
            district = 0;
            if (string.IsNullOrEmpty(target)) return false;
            int colon = target.IndexOf(':');
            int at = target.LastIndexOf('@');
            if (colon <= 0 || at <= colon + 1) return false;
            string verb = target.Substring(0, colon);
            if (verb != "enact" && verb != "repeal") return false;
            if (!byte.TryParse(target.Substring(at + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out district)) return false;
            enact = verb == "enact";
            policyId = target.Substring(colon + 1, at - colon - 1);
            return true;
        }

        /// <summary>
        /// Putting <paramref name="policy"/> in force at <paramref name="place"/> at
        /// <paramref name="value"/>, or changing its value from <paramref name="nowValue"/> when
        /// it already is (null when it is not).
        /// </summary>
        public static ProposalRequest Enact(PolicyDefinition policy, PolicyPlace place, int value, int? nowValue, int sponsor, object payload)
        {
            int scale = policy.EffectScaleBp(value);
            if (nowValue.HasValue)
            {
                // A new value is felt as the difference from the one in force.
                scale -= policy.EffectScaleBp(nowValue.Value);
            }

            string title;
            object[] args;
            bool hasValue = policy.Value.Has;
            object valueText = !hasValue ? null : policy.Value.IsChoice ? new LocalText(policy.ValueText(value))
                : policy.IsSpeed ? LocalText.Speed(value) : (object)policy.ValueText(value);
            if (place.District == 0)
            {
                title = nowValue.HasValue ? Translations.Mark("Change {0} to {1} across the town") : hasValue ? Translations.Mark("Bring in {0} ({1}) across the town") : Translations.Mark("Bring in {0} across the town");
                args = hasValue ? new object[] { new LocalText(policy.Name), valueText } : new object[] { new LocalText(policy.Name) };
            }
            else
            {
                title = nowValue.HasValue ? Translations.Mark("Change {0} to {1} in {2}") : hasValue ? Translations.Mark("Bring in {0} ({1}) in {2}") : Translations.Mark("Bring in {0} in {2}");
                args = new object[] { new LocalText(policy.Name), valueText ?? string.Empty, place.Name ?? string.Empty };
            }

            return Request(policy, place, scale, title, args, true, value, sponsor, payload);
        }

        /// <summary>Repealing <paramref name="policy"/> at <paramref name="place"/>, where it is in force at <paramref name="nowValue"/>.</summary>
        public static ProposalRequest Repeal(PolicyDefinition policy, PolicyPlace place, int nowValue, int sponsor, object payload)
        {
            string title = place.District == 0 ? Translations.Mark("Repeal {0} across the town") : Translations.Mark("Repeal {0} in {1}");
            object[] args = place.District == 0
                ? new object[] { new LocalText(policy.Name) }
                : new object[] { new LocalText(policy.Name), place.Name ?? string.Empty };
            return Request(policy, place, -policy.EffectScaleBp(nowValue), title, args, false, 0, sponsor, payload);
        }

        static ProposalRequest Request(PolicyDefinition policy, PolicyPlace place, int scaleBp, string title, object[] args,
            bool enact, int value, int sponsor, object payload)
        {
            int Scaled(int bp) => (int)Math.Max(-10_000, Math.Min(10_000, (long)bp * scaleBp / 10_000));
            var city = new int[Topics.Count];
            var local = new int[Topics.Count];
            for (int t = 0; t < Topics.Count; t++)
            {
                if (place.District == 0)
                {
                    city[t] = Scaled(policy.ResidentImpactBp[t]);
                }
                else
                {
                    city[t] = Scaled(policy.TownImpactBp[t]);
                    local[t] = Scaled(policy.ResidentImpactBp[t]);
                }
            }

            int sign = scaleBp < 0 ? -1 : 1;
            return new ProposalRequest
            {
                Kind = string.IsNullOrEmpty(policy.Decision) ? Decisions.Policy : policy.Decision,
                Title = title,
                TitleArgs = args,
                SponsorParty = sponsor,
                HasLocation = place.District != 0 && place.RadiusM > 0,
                Location = place.Centre,
                RadiusM = place.District != 0 ? Math.Max(0, place.RadiusM) : 0,
                Stance = new Ideology(policy.Stance.Economy * sign, policy.Stance.Environment * sign, policy.Stance.Growth * sign, policy.Stance.Social * sign),
                CityImpactBp = city,
                LocalImpactBp = local,
                Effect = new ProposalEffect { Kind = EffectKind, Target = EffectTarget(enact, policy.Id, place.District), Value = value },
                Payload = payload,
            };
        }
    }
}
