using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Scripting
{
    /// <summary>The political rules of a ruleset, as the politics model reads them.</summary>
    public sealed class RulesetPolitics : IPoliticalRules
    {
        readonly Ruleset m_Ruleset;
        readonly List<BodyView> m_Bodies;
        readonly List<TaxView> m_Taxes;

        /// <summary>The clock seat functions run under (they are Lua and may read the date).</summary>
        public SimClock Clock;

        /// <summary>The municipality's name, given to seat functions.</summary>
        public string Municipality = string.Empty;

        public RulesetPolitics(Ruleset ruleset)
        {
            m_Ruleset = ruleset;
            m_Bodies = ruleset.Elections.Bodies.Select(b => new BodyView { Id = b.Id, Name = b.Name }).ToList();
            m_Taxes = ruleset.Taxes.Where(t => t.MunicipalitySetsRate)
                .Select(t => new TaxView { Id = t.Id, Name = t.Name, DefaultRateBp = t.DefaultRateBp, MinRateBp = t.MinRateBp, MaxRateBp = t.MaxRateBp })
                .ToList();
        }

        public Ruleset Ruleset => m_Ruleset;
        public string Id => m_Ruleset.FullId;
        public IReadOnlyList<BodyView> Bodies => m_Bodies;
        public string MayorFrom => m_Ruleset.Elections.MayorFrom ?? m_Bodies.FirstOrDefault().Id;
        public int MaxConsecutiveTerms => m_Ruleset.Elections.MaxConsecutiveTerms;
        public int TermYears => m_Ruleset.Elections.TermYears;
        public IReadOnlyList<TaxView> MunicipalTaxes => m_Taxes;
        public IReadOnlyList<string> ContestedProjects => m_Ruleset.ContestedProjects;

        public CalendarDate NextElection(CalendarDate from, int gameStartYear) => m_Ruleset.Elections.NextElection(from, gameStartYear);

        public int SeatsFor(string bodyId, long electors) => m_Ruleset.SeatsFor(bodyId, electors, Municipality, Clock);

        public int[] AllocateSeats(string bodyId, long[] votes, int seats, uint seed) => m_Ruleset.AllocateSeats(bodyId, votes, seats, seed);

        public ApprovalRule ApprovalFor(string kind, long cents)
        {
            ApprovalTier tier = m_Ruleset.ApprovalFor(kind, cents);
            return new ApprovalRule
            {
                By = tier.By == ApproverKind.Body ? Approver.Body
                    : tier.By == ApproverKind.Referendum ? Approver.Referendum
                    : tier.By == ApproverKind.State ? Approver.State
                    : Approver.Mayor,
                BodyId = tier.BodyId,
                Majority = tier.Majority == Majority.Absolute ? VoteMajority.Absolute
                    : tier.Majority == Majority.TwoThirds ? VoteMajority.TwoThirds
                    : VoteMajority.Simple,
                ConsultationDays = tier.ConsultationDays,
                StateOpinion = tier.StateOpinion,
                ReferendumAllowed = tier.ReferendumAllowed,
            };
        }
    }
}
