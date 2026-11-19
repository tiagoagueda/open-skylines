using System;
using System.Collections.Generic;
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
