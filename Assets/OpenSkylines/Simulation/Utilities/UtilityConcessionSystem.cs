using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>A concession contract in force, on the <see cref="UtilityNetworks"/> singleton; one per layer, in layer order.</summary>
    [InternalBufferCapacity(0)]
    public struct ConcessionContractElement : IBufferElementData
    {
        public ConcessionContract Contract;
    }

    /// <summary>
    /// The concession contracts of the game (issue #243), kept on the
    /// <see cref="UtilityNetworks"/> singleton: signed when a layer is handed
    /// to a concessionaire, ended when the city takes it back or the term
    /// runs out unrenewed. See <see cref="UtilityConcessions"/> for the terms.
    /// </summary>
    public static class ConcessionContracts
    {
        /// <summary>The contract for a layer, if one is in force.</summary>
        public static bool TryGet(EntityManager em, UtilityLayer layer, out ConcessionContract contract)
        {
            contract = default;
            Entity e = UtilityEditor.GetOrCreateNetworks(em);
            if (!em.HasBuffer<ConcessionContractElement>(e)) return false;
            DynamicBuffer<ConcessionContractElement> all = em.GetBuffer<ConcessionContractElement>(e, true);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i].Contract.Layer == layer)
                {
                    contract = all[i].Contract;
                    return true;
                }
            }

            return false;
        }

        /// <summary>Every contract in force, in layer order.</summary>
        public static List<ConcessionContract> All(EntityManager em)
        {
            var list = new List<ConcessionContract>();
            Entity e = UtilityEditor.GetOrCreateNetworks(em);
            if (!em.HasBuffer<ConcessionContractElement>(e)) return list;
            foreach (ConcessionContractElement c in em.GetBuffer<ConcessionContractElement>(e, true)) list.Add(c.Contract);
            return list;
        }

        /// <summary>Puts a contract in force, replacing any for its layer.</summary>
        public static void Set(EntityManager em, in ConcessionContract contract)
        {
            Entity e = UtilityEditor.GetOrCreateNetworks(em);
            DynamicBuffer<ConcessionContractElement> all = em.HasBuffer<ConcessionContractElement>(e)
                ? em.GetBuffer<ConcessionContractElement>(e)
                : em.AddBuffer<ConcessionContractElement>(e);
            int at = 0;
            for (; at < all.Length; at++)
            {
                if (all[at].Contract.Layer == contract.Layer)
                {
                    all[at] = new ConcessionContractElement { Contract = contract };
                    return;
                }

                if (all[at].Contract.Layer > contract.Layer) break;
            }

            all.Insert(at, new ConcessionContractElement { Contract = contract });
        }

        /// <summary>Signs a contract for a layer under the current rules' terms, dated <paramref name="nowMs"/>.</summary>
        public static ConcessionContract Sign(EntityManager em, UtilityLayer layer, long nowMs)
        {
            UtilityRules rules = UtilityRules.Current;
            ConcessionContract c = UtilityConcessions.Sign(layer, rules.Concessions, nowMs, rules.ConcessionRentFor(layer));
            Set(em, c);
            return c;
        }

        /// <summary>Ends the contract for a layer, if any.</summary>
        public static void End(EntityManager em, UtilityLayer layer)
        {
            Entity e = UtilityEditor.GetOrCreateNetworks(em);
            if (!em.HasBuffer<ConcessionContractElement>(e)) return;
            DynamicBuffer<ConcessionContractElement> all = em.GetBuffer<ConcessionContractElement>(e);
            for (int i = all.Length - 1; i >= 0; i--)
            {
                if (all[i].Contract.Layer == layer) all.RemoveAt(i);
            }
        }

        /// <summary>What the city owes to take a layer back now (0 without a contract, or with one in default).</summary>
        public static long CompensationDue(EntityManager em, UtilityLayer layer, long nowMs) =>
            TryGet(em, layer, out ConcessionContract c) ? UtilityConcessions.Compensation(c, nowMs) : 0;

        /// <summary>Calendar time now, or null without a clock (tests, the menu).</summary>
        public static long? Now(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            return q.CalculateEntityCount() == 1 ? q.GetSingleton<SimClock>().CalendarMs : (long?)null;
        }
    }

    /// <summary>
    /// Runs the concession contracts (issue #243). Each layer a concessionaire
    /// runs has a contract (one is signed for a layer handed over without one:
    /// an old save, a ruleset's default). When a month is over, each contract
    /// is settled: the concessionaire pays the city its rent, a share of what
    /// it billed its customers that month ("concession:rent"), and a penalty
    /// when fewer of its connected customers are served than the contract asks
    /// ("concession:penalties"); billing is the month of what buildings used at
    /// the last solve, at the ruleset's tariffs, as <see cref="UtilityBilling"/>
    /// bills them. At the end of its term a contract is renewed, or the layer
    /// returns to the municipality. Nothing is booked in the scenario editor.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(UtilityCostSystem))]
    public sealed partial class UtilityConcessionSystem : SystemBase
    {
        public const string RentLine = "concession:rent";
        public const string PenaltyLine = "concession:penalties";
        public const string CompensationLine = "concession:compensation";

        /// <summary>Changes when a contract is signed, settled, renewed or ends, for panels.</summary>
        public static uint Revision { get; private set; }

        EntityQuery m_Clock;
        EntityQuery m_Networks;

        protected override void OnCreate()
        {
            m_Clock = GetEntityQuery(ComponentType.ReadOnly<SimClock>());
            m_Networks = GetEntityQuery(ComponentType.ReadOnly<UtilityNetworks>());
        }

        protected override void OnUpdate()
        {
            if (m_Clock.CalculateEntityCount() != 1 || m_Networks.CalculateEntityCount() != 1) return;
            Step(EntityManager, m_Clock.GetSingleton<SimClock>().CalendarMs);
        }

        /// <summary>Signs missing contracts, drops stale ones and settles every contract whose month is over.</summary>
        public static void Step(EntityManager em, long nowMs)
        {
            UtilityRules rules = UtilityRules.Current;
            UtilityNetworks networks = UtilityEditor.GetNetworks(em);

            // Contracts follow who runs each layer.
            List<ConcessionContract> due = ConcessionContracts.All(em);
            uint signedBits = 0;
            foreach (ConcessionContract c in due) signedBits |= 1u << (int)c.Layer;
            uint concededBits = 0;
            foreach (UtilityLayerRule rule in rules.Layers)
            {
                if (rule.Owner == UtilityOwner.Municipal && networks.Operator(rule.Layer, rules) == UtilityOperator.Concession) concededBits |= 1u << (int)rule.Layer;
            }

            if (concededBits != signedBits)
            {
                foreach (UtilityLayerRule rule in rules.Layers)
                {
                    uint bit = 1u << (int)rule.Layer;
                    if ((concededBits & bit) != 0 && (signedBits & bit) == 0) ConcessionContracts.Sign(em, rule.Layer, nowMs);
                    else if ((concededBits & bit) == 0 && (signedBits & bit) != 0) ConcessionContracts.End(em, rule.Layer);
                }

                Revision++;
                due = ConcessionContracts.All(em);
            }

            due.RemoveAll(c => !UtilityConcessions.Due(c, nowMs));
            if (due.Count == 0) return;

            Dictionary<UtilityLayer, Tally> tallies = Count(em, rules, networks);
            MunicipalBudget budget = GameSession.IsScenarioEditor ? null : EconomySession.Current?.Budget;
            foreach (ConcessionContract before in due)
            {
                ConcessionContract c = before;
                tallies.TryGetValue(c.Layer, out Tally t);
                ConcessionMonth month = UtilityConcessions.Settle(ref c, t.BillingCents, UtilityConcessions.ServedBp(t.Served, t.Customers), nowMs);
                if (budget != null)
                {
                    budget.Receive(RentLine, month.RentCents);
                    budget.Receive(PenaltyLine, month.PenaltyCents);
                }

                if (month.Expired)
                {
                    ConcessionContracts.End(em, c.Layer);
                    UtilityEditor.SetOperator(em, c.Layer, UtilityOperator.Direct);
                }
                else
                {
                    ConcessionContracts.Set(em, c);
                }
            }

            Revision++;
        }

        struct Tally
        {
            public long BillingCents;
            public long Customers;
            public long Served;
        }

        /// <summary>A month of each layer's billing and its customers served now.</summary>
        static Dictionary<UtilityLayer, Tally> Count(EntityManager em, UtilityRules rules, UtilityNetworks networks)
        {
            var tallies = new Dictionary<UtilityLayer, Tally>();
            RoadCostRules tariffs = RoadCostRules.Current;
            UtilityOperator OperatorOf(UtilityLayer layer) => networks.Operator(layer, rules);

            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityConsumer>(), ComponentType.ReadOnly<UtilityService>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<UtilityConsumer> consumers = query.ToComponentDataArray<UtilityConsumer>(Allocator.Temp);
            using NativeArray<UtilityService> services = query.ToComponentDataArray<UtilityService>(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                UtilityService s = services[i];
                foreach (UtilityLayerRule rule in rules.Layers)
                {
                    if (!Served(rule.Layer, s, out bool served)) continue;
                    tallies.TryGetValue(rule.Layer, out Tally t);
                    t.Customers++;
                    if (served) t.Served++;
                    tallies[rule.Layer] = t;
                }

                // Billed as UtilityBilling bills: each home of a block its share, firms their premises.
                UtilityBill bill;
                long times = 1;
                if (consumers[i].Category == ConsumerCategory.Residential)
                {
                    UtilityMeter each = UtilityTariffs.TypicalHome(new[] { (s.Meter, consumers[i].Units) }, out long homes);
                    bill = UtilityTariffs.Bill(each, tariffs, rules, OperatorOf);
                    times = homes;
                }
                else if (em.HasComponent<FirmSiteSlot>(entities[i]))
                {
                    bill = UtilityTariffs.Bill(s.Meter, tariffs, rules, OperatorOf);
                }
                else
                {
                    continue;
                }

                foreach (UtilityBillLine line in UtilityTariffs.Lines)
                {
                    UtilityLayer layer = UtilityTariffs.LayerOf(line);
                    tallies.TryGetValue(layer, out Tally t);
                    t.BillingCents += bill[line] * times;
                    tallies[layer] = t;
                }
            }

            return tallies;
        }

        /// <summary>Whether a building is a customer of a layer's network (connected to it), and whether it is served now.</summary>
        static bool Served(UtilityLayer layer, in UtilityService s, out bool served)
        {
            switch (layer)
            {
                case UtilityLayer.PowerGeneration:
                case UtilityLayer.PowerTransmission:
                case UtilityLayer.PowerHighVoltage:
                case UtilityLayer.PowerMediumVoltage:
                case UtilityLayer.PowerLowVoltage:
                    served = s.Power == PowerService.On;
                    return s.Power != PowerService.NotConnected;
                case UtilityLayer.WaterSources:
                case UtilityLayer.WaterBulk:
                case UtilityLayer.WaterDistribution:
                    served = s.Water == WaterService.Ok;
                    return s.Water != WaterService.NotConnected;
                case UtilityLayer.SewageCollection:
                case UtilityLayer.SewageTreatment:
                    served = s.Sewage == DrainService.Ok;
                    return s.Sewage != DrainService.NotConnected;
                case UtilityLayer.StormDrainage:
                    served = s.Storm == DrainService.Ok;
                    return s.Storm != DrainService.NotConnected;
                case UtilityLayer.GasTransmission:
                case UtilityLayer.GasDistribution:
                    served = s.Gas == PowerService.On;
                    return s.Gas != PowerService.NotConnected;
                case UtilityLayer.HeatingProduction:
                case UtilityLayer.HeatingDistribution:
                    served = s.Heat == PowerService.On;
                    return s.Heat != PowerService.NotConnected;
                default:
                    // Telecommunications: a line, and as fast as people expect.
                    served = !s.BroadbandShort;
                    return s.Data != TelecomTechnology.None;
            }
        }
    }

    /// <summary>
    /// The concession contracts in force (issue #243), in layer order: each
    /// one's layer, months signed, ending and next to settle, terms, renewals,
    /// months below the standard, last month's billing and service, and the
    /// rent and penalties paid. After <c>utilities.networks</c>, whose
    /// singleton holds them. A save without it signs a contract, dated the
    /// month it opens in, for each layer already under a concession.
    /// </summary>
    [SaveSection]
    public sealed class UtilityConcessionSaveSection : SaveSection
    {
        public override string Id => "utilities.concessions";
        public override int Version => 1;

        /// <summary>After the networks (150) and solar plants (151).</summary>
        public override int Order => 153;

        public override void Write(SaveWriter w)
        {
            List<ConcessionContract> all = ConcessionContracts.All(w.EntityManager);
            w.Out.Write(all.Count);
            foreach (ConcessionContract c in all)
            {
                w.Out.Write((byte)c.Layer);
                w.Out.Write(c.SignedMonth);
                w.Out.Write(c.EndsMonth);
                w.Out.Write(c.NextMonth);
                w.Out.Write(c.TermYears);
                w.Out.Write(c.RentBp);
                w.Out.Write(c.ServiceTargetBp);
                w.Out.Write(c.PenaltyBp);
                w.Out.Write(c.CompensationBp);
                w.Out.Write(c.DefaultMonths);
                w.Out.Write(c.Renew);
                w.Out.Write(c.Renewals);
                w.Out.Write(c.BreachMonths);
                w.Out.Write(c.LastBillingCents);
                w.Out.Write(c.LastServedBp);
                w.Out.Write(c.RentPaidCents);
                w.Out.Write(c.PenaltiesPaidCents);
            }
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            Entity e = UtilityEditor.GetOrCreateNetworks(em);
            if (em.HasBuffer<ConcessionContractElement>(e)) em.GetBuffer<ConcessionContractElement>(e).Clear();
            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                ConcessionContracts.Set(em, new ConcessionContract
                {
                    Layer = (UtilityLayer)r.In.ReadByte(),
                    SignedMonth = r.In.ReadInt64(),
                    EndsMonth = r.In.ReadInt64(),
                    NextMonth = r.In.ReadInt64(),
                    TermYears = r.In.ReadInt32(),
                    RentBp = r.In.ReadInt32(),
                    ServiceTargetBp = r.In.ReadInt32(),
                    PenaltyBp = r.In.ReadInt32(),
                    CompensationBp = r.In.ReadInt32(),
                    DefaultMonths = r.In.ReadInt32(),
                    Renew = r.In.ReadBoolean(),
                    Renewals = r.In.ReadInt32(),
                    BreachMonths = r.In.ReadInt32(),
                    LastBillingCents = r.In.ReadInt64(),
                    LastServedBp = r.In.ReadInt32(),
                    RentPaidCents = r.In.ReadInt64(),
                    PenaltiesPaidCents = r.In.ReadInt64(),
                });
            }
        }

        public override void ReadMissing(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            Entity e = UtilityEditor.GetOrCreateNetworks(em);
            if (em.HasBuffer<ConcessionContractElement>(e)) em.GetBuffer<ConcessionContractElement>(e).Clear();
        }
    }
}
