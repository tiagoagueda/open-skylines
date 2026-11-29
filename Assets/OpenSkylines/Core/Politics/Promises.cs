using System;
using System.Collections.Generic;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Politics
{
    /// <summary>What a campaign promise commits to. Each is checked against what really happens.</summary>
    public enum PromiseKind : byte
    {
        /// <summary>Not raise a tax (<see cref="PromiseSpec.Target"/>) this term. Broken the day it goes up.</summary>
        FreezeTax,

        /// <summary>Lower a tax by the end of the term.</summary>
        CutTax,

        /// <summary>Build something: a park, a transit line, social housing, a school (<see cref="PromiseSpec.Target"/> is the tag building systems report).</summary>
        Build,

        /// <summary>Make residents happier on a topic (<see cref="PromiseSpec.Topic"/>) by the end of the term.</summary>
        Improve,

        /// <summary>Bring unemployment down by the end of the term.</summary>
        MoreJobs,

        /// <summary>No more debt at the end of the term than at the start. Broken the day debt grows by a tenth.</summary>
        NoNewDebt,

        /// <summary>Stop a contested proposal (<see cref="PromiseSpec.Target"/> is its id). Kept if it is rejected or struck down.</summary>
        BlockProject,
    }

    public enum PromiseStatus : byte
    {
        Open,
        Kept,
        Broken,

        /// <summary>The party did not govern, so the promise was never tested.</summary>
        Lapsed,
    }

    /// <summary>One promise as offered on the campaign list or wanted by a party.</summary>
    public struct PromiseSpec : IEquatable<PromiseSpec>
    {
        public PromiseKind Kind;
        public string Target;
        public Topic Topic;

        /// <summary>Where it pushes the town, so voters and parties can agree or not.</summary>
        public Ideology Stance;

        /// <summary>English text with <c>{0}</c> for the target's name.</summary>
        [Localised]
        public string Text;

        /// <summary>Display name of the target (a tax's name, a proposal's title), filled where known.</summary>
        public string TargetName;

        /// <summary>The promise in the player's language.</summary>
        public string Describe() => Translations.T(Text, TargetName ?? Target);

        public LocalText AsText => new LocalText(Text, TargetName ?? Target ?? string.Empty);

        public bool Equals(PromiseSpec o) => Kind == o.Kind && Target == o.Target && Topic == o.Topic;
        public override bool Equals(object obj) => obj is PromiseSpec o && Equals(o);
        public override int GetHashCode() => ((int)Kind * 397 + (Target?.GetHashCode() ?? 0)) * 31 + (int)Topic;
    }

    /// <summary>A promise a party made: remembered by voters until it is kept or broken.</summary>
    public sealed class Promise
    {
        public int Id;
        public int PartyId;
        public PromiseSpec Spec;
        public long MadeDay;

        /// <summary>The day it is judged at the latest (the next election's eve).</summary>
        public long DueDay;

        /// <summary>The measure when it was made: a tax rate, a satisfaction, unemployment, debt or a count of builds.</summary>
        public long Baseline;

        public PromiseStatus Status;
        public long SettledDay;

        /// <summary>A coalition agreement rather than a campaign promise: breaking it also strains the coalition.</summary>
        public bool CoalitionTerm;

        /// <summary>The party the agreement was made with, for coalition terms.</summary>
        public int WithParty = -1;
    }

    /// <summary>How a promise stands as a goal (issue #657).</summary>
    public readonly struct PromiseProgress
    {
        /// <summary>The bar, 0 to 10 000. For a <see cref="Holding"/> promise, the part of its time it has held.</summary>
        public readonly int Bp;

        /// <summary>It would be judged kept as things stand (or already is).</summary>
        public readonly bool Met;

        /// <summary>A promise not to do something: the bar is time held, and it is only kept at the end.</summary>
        public readonly bool Holding;

        /// <summary>The figures behind the bar, in the player's language.</summary>
        public readonly string Detail;

        public PromiseProgress(int bp, bool met, bool holding, string detail)
        {
            Bp = bp < 0 ? 0 : bp > 10_000 ? 10_000 : bp;
            Met = met;
            Holding = holding;
            Detail = detail;
        }
    }

    public sealed partial class PoliticsWorld
    {
        /// <summary>How much happier on its topic an "improve" promise asks residents to be, in basis points.</summary>
        public const int ImproveTargetBp = 300;

        /// <summary>The debt a "no new debt" promise tolerates: a tenth more, and 100 000 on top.</summary>
        static long DebtLimitCents(long baselineCents) => baselineCents + baselineCents / 10 + 10_000_000;

        /// <summary>
        /// A promise as a goal: how far along it is, by the same measures
        /// <see cref="CheckPromises"/> judges it by. Reads only.
        /// </summary>
        public PromiseProgress ProgressOf(Promise p)
        {
            bool holding = p.Spec.Kind == PromiseKind.FreezeTax || p.Spec.Kind == PromiseKind.NoNewDebt;
            switch (p.Status)
            {
                case PromiseStatus.Kept: return new PromiseProgress(10_000, true, holding, Translations.T("Kept"));
                case PromiseStatus.Broken: return new PromiseProgress(0, false, holding, Translations.T("Broken"));
                case PromiseStatus.Lapsed: return new PromiseProgress(0, false, holding, Translations.T("Never put to the test"));
            }

            long now = Measure(p.Spec);
            long length = p.DueDay - p.MadeDay;
            int elapsed = length <= 0 ? 10_000 : (int)((Day - p.MadeDay) * 10_000 / length);
            switch (p.Spec.Kind)
            {
                case PromiseKind.Build:
                {
                    bool built = now > p.Baseline;
                    return new PromiseProgress(built ? 10_000 : 0, built, false, built ? Translations.T("Built") : Translations.T("Not built yet"));
                }

                case PromiseKind.Improve:
                {
                    long gain = now - p.Baseline;
                    return new PromiseProgress((int)(Math.Max(0, gain) * 10_000 / ImproveTargetBp), gain >= ImproveTargetBp, false,
                        Translations.T("Satisfaction {0}, aiming for {1}", MunicipalBudget.SharePercent((int)now),
                            MunicipalBudget.SharePercent((int)Math.Min(10_000, p.Baseline + ImproveTargetBp))));
                }

                case PromiseKind.CutTax:
                {
                    bool cut = now < p.Baseline;
                    return new PromiseProgress(cut ? 10_000 : 0, cut, false,
                        Translations.T("The rate is {0}; it was {1}", MunicipalBudget.SharePercent((int)now), MunicipalBudget.SharePercent((int)p.Baseline)));
                }

                case PromiseKind.MoreJobs:
                {
                    bool fewer = now < p.Baseline;
                    return new PromiseProgress(fewer ? 10_000 : 0, fewer, false,
                        Translations.T("Unemployment is {0}; it was {1}", MunicipalBudget.SharePercent((int)now), MunicipalBudget.SharePercent((int)p.Baseline)));
                }

                case PromiseKind.FreezeTax:
                {
                    bool held = now <= p.Baseline;
                    return new PromiseProgress(held ? elapsed : 0, held, true,
                        Translations.T("The rate is {0}; no higher than {1}", MunicipalBudget.SharePercent((int)now), MunicipalBudget.SharePercent((int)p.Baseline)));
                }

                case PromiseKind.NoNewDebt:
                {
                    long limit = DebtLimitCents(p.Baseline);
                    bool held = now <= limit;
                    return new PromiseProgress(held ? elapsed : 0, held, true,
                        Translations.T("Debt is {0}; no more than {1}", MunicipalBudget.Money(now), MunicipalBudget.Money(limit)));
                }

                default:
                {
                    Proposal target = int.TryParse(p.Spec.Target, out int id) ? Proposal(id) : null;
                    bool stopped = target != null && target.Settled && target.Stage != ProposalStage.Enacted;
                    return new PromiseProgress(stopped ? 10_000 : 0, stopped, false,
                        stopped ? Translations.T("Stopped") : target != null && target.Stage == ProposalStage.Enacted
                            ? Translations.T("It was approved") : Translations.T("Still undecided"));
                }
            }
        }

        /// <summary>The player's party's promises still to be judged, in the order made.</summary>
        public List<Promise> OpenPlayerPromises() => m_Promises.FindAll(p => p.PartyId == PlayerPartyId && p.Status == PromiseStatus.Open);
    }

    /// <summary>The promises a campaign can choose from, and what each party wants.</summary>
    public static class PromiseCatalog
    {
        static PromiseSpec Build(string tag, [Localised] string text, Topic topic, Ideology stance) =>
            new PromiseSpec { Kind = PromiseKind.Build, Target = tag, Text = text, Topic = topic, Stance = stance };

        static PromiseSpec Improve(Topic topic, [Localised] string text, Ideology stance) =>
            new PromiseSpec { Kind = PromiseKind.Improve, Topic = topic, Text = text, Stance = stance };

        /// <summary>The fixed part of the list (taxes are added per ruleset).</summary>
        public static readonly PromiseSpec[] General =
        {
            Build("park", "Add a park", Topic.Services, new Ideology(0, 50, -10, 10)),
            Build("transit", "Build a transit line", Topic.Commute, new Ideology(-20, 40, 30, 20)),
            Build("social_housing", "Build social housing", Topic.Housing, new Ideology(-60, 0, 30, 30)),
            Build("school", "Build a school", Topic.Services, new Ideology(-30, 0, 20, 10)),
            Build("road", "Build a new road", Topic.Commute, new Ideology(20, -40, 50, 0)),
            Improve(Topic.Commute, "Shorter commutes", new Ideology(0, 0, 30, 0)),
            Improve(Topic.Pollution, "Cleaner air", new Ideology(-10, 70, -20, 10)),
            Improve(Topic.Safety, "Safer streets", new Ideology(10, 0, 0, -40)),
            Improve(Topic.Housing, "Affordable homes", new Ideology(-30, 0, 40, 20)),
            Improve(Topic.Noise, "Quieter neighbourhoods", new Ideology(0, 30, -40, 0)),
            new PromiseSpec { Kind = PromiseKind.MoreJobs, Topic = Topic.Jobs, Text = "More jobs", Stance = new Ideology(30, -20, 40, 0) },
            new PromiseSpec { Kind = PromiseKind.NoNewDebt, Topic = Topic.Taxes, Text = "No new debt", Stance = new Ideology(60, 0, -30, -10) },
        };

        /// <summary>Everything a campaign may promise under these rules.</summary>
        public static List<PromiseSpec> Options(IPoliticalRules rules)
        {
            var list = new List<PromiseSpec>();
            foreach (TaxView tax in rules.MunicipalTaxes)
            {
                list.Add(new PromiseSpec { Kind = PromiseKind.FreezeTax, Target = tax.Id, TargetName = tax.Name, Topic = Topic.Taxes, Text = "Freeze {0}", Stance = new Ideology(50, 0, 0, 0) });
                list.Add(new PromiseSpec { Kind = PromiseKind.CutTax, Target = tax.Id, TargetName = tax.Name, Topic = Topic.Taxes, Text = "Cut {0}", Stance = new Ideology(80, 0, 0, 0) });
            }

            list.AddRange(General);
            return list;
        }

        /// <summary>A party's goals from where it stands: the general promises it agrees with most, best first.</summary>
        public static List<PromiseSpec> GoalsFor(Ideology ideology)
        {
            var scored = new List<(int score, int order, PromiseSpec spec)>();
            for (int i = 0; i < General.Length; i++)
            {
                scored.Add((ideology.Agreement(General[i].Stance), i, General[i]));
            }

            scored.Sort((a, b) => a.score != b.score ? b.score.CompareTo(a.score) : a.order.CompareTo(b.order));
            var goals = new List<PromiseSpec>();
            foreach (var s in scored)
            {
                if (s.score > 0 && goals.Count < 3)
                {
                    goals.Add(s.spec);
                }
            }

            return goals;
        }
    }
}
