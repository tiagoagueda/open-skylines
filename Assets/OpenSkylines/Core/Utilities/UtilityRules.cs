using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>Which level of government owns a utility layer.</summary>
    public enum UtilityOwner : byte
    {
        /// <summary>National, or a private firm: reaches the map as outside supply at connection points the player requests.</summary>
        State,
        /// <summary>An association of municipalities or a metropolitan authority: the player builds with it.</summary>
        Regional,
        /// <summary>The player's municipality (alone or shared with the state).</summary>
        Municipal,
    }

    /// <summary>Who runs a municipal layer day to day.</summary>
    public enum UtilityOperator : byte
    {
        /// <summary>The municipality itself (a municipal service, like the Portuguese SMAS).</summary>
        Direct,
        /// <summary>A company under a concession contract: it builds and runs the network for the municipality.</summary>
        Concession,
    }

    /// <summary>The rule for one layer of a utility.</summary>
    public sealed class UtilityLayerRule
    {
        public UtilityLayer Layer;

        UtilityOwner m_Owner;

        /// <summary>Who owns the layer: the ruleset's owner (<see cref="RulesetOwner"/>), unless god mode bought or sold it (<see cref="Politics.NationalAssets"/>, issue #330).</summary>
        public UtilityOwner Owner
        {
            get => Politics.NationalAssets.TryUtility(Layer, out UtilityOwner traded) ? traded : m_Owner;
            set => m_Owner = value;
        }

        /// <summary>The owner the ruleset names, whatever god mode traded.</summary>
        public UtilityOwner RulesetOwner => m_Owner;

        /// <summary>The municipality may also build this layer itself, though another level owns it (municipal generation, a municipal well).</summary>
        public bool MunicipalMayBuild;

        public UtilityOperator DefaultOperator;
        public bool ConcessionAllowed;

        /// <summary>Concession: share of the operator's revenue paid to the municipality, basis points; below 0, the ruleset's <see cref="UtilityRules.Concessions"/> rent.</summary>
        public int ConcessionRentBp = -1;

        public bool PlayerMayBuild => Owner != UtilityOwner.State || MunicipalMayBuild;
    }

    /// <summary>
    /// The river below a dam (issue #395, the ruleset's <c>rivers</c> table):
    /// the minimum (ecological) flow a dam must let through, a share of the
    /// river's mean flow there (never more than comes in), and the fine for
    /// each cubic metre the river went without, charged monthly to the dam's owner.
    /// </summary>
    public sealed class RiverRules
    {
        /// <summary>The minimum flow, thousandths of the mean flow (Portuguese practice: about a tenth).</summary>
        public int MinimumFlowPermille = 100;

        /// <summary>The fine for each cubic metre below the minimum, cents.</summary>
        public long FineCentsPerM3 = 5;

        public RiverRules Clone() => (RiverRules)MemberwiseClone();
    }

    /// <summary>
    /// Ownership and service standards of the utilities. Owners come from the
    /// ruleset's <c>networks</c> table (see docs/RULESETS.md), turned into
    /// these rules when a ruleset is activated (<c>Rules.Activate</c>);
    /// <see cref="Default"/> applies until then. Water pressure limits follow
    /// Portuguese practice (Decreto Regulamentar 23/95) for every ruleset.
    /// </summary>
    public sealed class UtilityRules
    {
        static UtilityRules s_Current;

        /// <summary>The rules of the game in progress; <see cref="Default"/> until a ruleset sets them.</summary>
        public static UtilityRules Current
        {
            get => s_Current ??= Default();
            set => s_Current = value;
        }

        readonly Dictionary<UtilityLayer, UtilityLayerRule> m_Layers = new Dictionary<UtilityLayer, UtilityLayerRule>();

        /// <summary>Least water pressure at a building's connection, kilopascals, plus <see cref="MinPressurePerFloorKpa"/> for each floor above the ground floor.</summary>
        public int MinPressureBaseKpa = 100;
        public int MinPressurePerFloorKpa = 40;

        /// <summary>Most water pressure allowed at a building's connection, kilopascals.</summary>
        public int MaxPressureKpa = 600;

        /// <summary>The terms of new concession contracts (issue #243), from the ruleset's <c>concessions</c> table.</summary>
        public ConcessionTerms Concessions = new ConcessionTerms();

        /// <summary>The minimum flow below dams and its fines (issue #395), from the ruleset's <c>rivers</c> table.</summary>
        public RiverRules Rivers = new RiverRules();

        /// <summary>
        /// The municipality's share of the upkeep and running of the lines and works of the layers a regional
        /// body owns (an association of municipalities, a metropolitan authority), basis points; from the
        /// ruleset's <c>regional_networks.cost_share</c> (issue #578, from #21). 0 by default: the regional body
        /// recovers its costs through what it sells (bulk water is bought by the unit).
        /// </summary>
        public int RegionalCostShareBp;

        /// <summary>The rent a new contract for this layer pays, basis points.</summary>
        public int ConcessionRentFor(UtilityLayer layer)
        {
            int bp = Layer(layer).ConcessionRentBp;
            return bp >= 0 ? bp : Concessions.RentBp;
        }

        public IEnumerable<UtilityLayerRule> Layers => m_Layers.Values;

        public UtilityLayerRule Layer(UtilityLayer layer) =>
            m_Layers.TryGetValue(layer, out UtilityLayerRule r) ? r : throw new ArgumentException($"no rule for utility layer {layer}");

        public void Set(UtilityLayerRule rule) => m_Layers[rule.Layer] = rule;

        public bool PlayerMayBuild(UtilityLayer layer) => Layer(layer).PlayerMayBuild;

        /// <summary>Least pressure a building with this many floors (ground floor included) needs, kilopascals.</summary>
        public int MinPressureKpa(int floors) => MinPressureBaseKpa + MinPressurePerFloorKpa * Math.Max(0, floors - 1);

        /// <summary>The ruleset's network and part for each layer, as in a ruleset's <c>networks</c> table.</summary>
        public static (string network, string part) RulesetPart(UtilityLayer layer) => layer switch
        {
            UtilityLayer.PowerGeneration => ("power", "generation"),
            UtilityLayer.PowerTransmission => ("power", "transmission"),
            UtilityLayer.PowerHighVoltage => ("power", "high"),
            UtilityLayer.PowerMediumVoltage => ("power", "medium"),
            UtilityLayer.PowerLowVoltage => ("power", "low"),
            UtilityLayer.WaterSources => ("water", "sources"),
            UtilityLayer.WaterBulk => ("water", "bulk"),
            UtilityLayer.SewageCollection => ("sewage", "collection"),
            UtilityLayer.SewageTreatment => ("sewage", "treatment"),
            UtilityLayer.StormDrainage => ("sewage", "storm"),
            UtilityLayer.GasTransmission => ("gas", "transmission"),
            UtilityLayer.GasDistribution => ("gas", "distribution"),
            UtilityLayer.TelecomBackbone => ("telecom", "backbone"),
            UtilityLayer.TelecomAccess => ("telecom", "access"),
            UtilityLayer.TelecomRadio => ("telecom", "radio"),
            UtilityLayer.HeatingProduction => ("heating", "production"),
            UtilityLayer.HeatingDistribution => ("heating", "distribution"),
            _ => ("water", "distribution"),
        };

        /// <summary>The municipality owns and runs everything directly.</summary>
        public static UtilityRules Default() => FromOwners((_, __) => UtilityOwner.Municipal);

        /// <summary>
        /// Rules from an owner per ruleset part (<see cref="RulesetPart"/>).
        /// Whoever owns generation and water sources, the municipality may
        /// build its own (municipal solar, a town well). Every municipal layer
        /// is run directly at first and may go to a concession.
        /// </summary>
        public static UtilityRules FromOwners(Func<string, string, UtilityOwner> owner)
        {
            var rules = new UtilityRules();
            foreach (UtilityLayer layer in Enum.GetValues(typeof(UtilityLayer)))
            {
                (string network, string part) = RulesetPart(layer);
                UtilityOwner o = owner(network, part);
                rules.Set(new UtilityLayerRule
                {
                    Layer = layer,
                    Owner = o,
                    MunicipalMayBuild = layer == UtilityLayer.PowerGeneration || layer == UtilityLayer.WaterSources || layer == UtilityLayer.HeatingProduction,
                    DefaultOperator = UtilityOperator.Direct,
                    ConcessionAllowed = o == UtilityOwner.Municipal,
                });
            }

            return rules;
        }
    }
}
