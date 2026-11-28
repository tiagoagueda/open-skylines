using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// The rules of public transport in the game in progress: fares, how
    /// people choose a mode, the operators and who runs each mode. Read from
    /// the ruleset's <c>transit</c> table when one is activated (see
    /// docs/RULESETS.md); <see cref="Default"/> until then: the municipality
    /// runs the buses through its own company, at Portuguese and European
    /// prices of 2024.
    /// </summary>
    public sealed class TransitRules
    {
        static TransitRules s_Current;

        public static TransitRules Current
        {
            get => s_Current ??= Default();
            set => s_Current = value;
        }

        public FareRules Fares = new FareRules();
        public ModeChoiceParams ModeChoice = new ModeChoiceParams();

        /// <summary>Taxi licences and the meter (issue #184), from <c>transit.taxis</c>.</summary>
        public TaxiRules Taxis = new TaxiRules();

        /// <summary>Shared bikes and e-scooters: operator, fares, stocking and rebalancing (issue #175), from <c>transit.bike_share</c>.</summary>
        public BikeShareRules BikeShare = new BikeShareRules();

        /// <summary>Ride-hailing, robotaxis, car sharing and self-driving cars (issues #422 to #424), from <c>transit.on_demand</c>.</summary>
        public OnDemandRules OnDemand = new OnDemandRules();

        /// <summary>Helicopter flight paths over the dense town (issue #425), from <c>transit.helicopters</c>.</summary>
        public HelicopterRules Helicopters = new HelicopterRules();

        readonly List<TransitOperator> m_Operators = new List<TransitOperator>();
        readonly Dictionary<TransitMode, string> m_DefaultOperator = new Dictionary<TransitMode, string>();

        /// <summary>Longest people wait at a stop before giving up and going another way, seconds of the movement clock.</summary>
        public int MaxWaitSeconds = 30 * 60;

        public IReadOnlyList<TransitOperator> Operators => m_Operators;

        public TransitOperator Operator(string id)
        {
            foreach (TransitOperator o in m_Operators)
            {
                if (o.Id == id)
                {
                    return o;
                }
            }

            return null;
        }

        public void SetOperator(TransitOperator op)
        {
            if (op?.Id == null)
            {
                throw new ArgumentNullException(nameof(op));
            }

            m_Operators.RemoveAll(o => o.Id == op.Id);
            m_Operators.Add(op);
        }

        /// <summary>The operator a new line of a mode gets; the municipal company when the rules name none.</summary>
        public TransitOperator DefaultOperatorFor(TransitMode mode) =>
            (m_DefaultOperator.TryGetValue(mode, out string id) ? Operator(id) : null) ?? Operator(TransitOperator.MunicipalId) ?? m_Operators[0];

        public void SetDefaultOperator(TransitMode mode, string operatorId) => m_DefaultOperator[mode] = operatorId;

        /// <summary>
        /// A single ticket €1.80 (integrated, 60 minutes to change), a monthly
        /// pass €40 (Portugal's metropolitan passes since 2019), children up to
        /// 12 free, students a quarter off, over-65s half price. A municipal
        /// company, and a concessionaire on a gross-cost contract at €3.20 a
        /// bus-kilometre, which the player may switch lines to.
        /// </summary>
        public static TransitRules Default()
        {
            var r = new TransitRules();
            r.SetOperator(new TransitOperator { Id = TransitOperator.MunicipalId, Name = Translations.Mark("Municipal transport company"), Kind = OperatorKind.Municipal });
            r.SetOperator(new TransitOperator
            {
                Id = "concession", Name = Translations.Mark("Concessionaire"), Kind = OperatorKind.Concession,
                Contract = ConcessionContract.GrossCost, PricePerKmCents = 320,
            });
            return r;
        }
    }
}
