using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Politics.Policies;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Simulation.Roads;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Puts a policy in force (or changes its value) city-wide or in a district (issues #318
    /// and #319). While politics runs, a player's policy goes through it first under the
    /// policy's decision kind (<c>policy</c> unless it names another): where the ruleset wants
    /// a vote, a consultation or a referendum, the command becomes a proposal and its approved
    /// copy is carried out once enacted. A policy the rules would refuse anyway (no such policy,
    /// the wrong scope, a value out of range, already in force so) is refused at once, without
    /// a proposal. Carried out, it is noted in <see cref="PolicySession.Book"/> (which the
    /// mechanisms read: speed limits, property taxes, heavy-traffic bans, parking rules) and
    /// drives the mechanisms that keep their own state (modal filters, asset dates).
    /// </summary>
    public sealed class EnactPolicyCommand : PolicyCommand
    {
        /// <summary>The value; null for the policy's default.</summary>
        public readonly int? Value;

        public EnactPolicyCommand(string policyId, byte district, int? value = null) : this(policyId, district, value, GameSession.IsScenarioEditor)
        {
        }

        public EnactPolicyCommand(string policyId, byte district, int? value, bool approved) : base(policyId, district, approved)
        {
            Value = value;
        }

        public EnactPolicyCommand AsApproved() => new EnactPolicyCommand(PolicyId, District, Value, approved: true);

        protected override string Check(PolicyDefinition policy, PolicyBook book)
        {
            int value = Value ?? policy.DefaultValue;
            if (!policy.InRange(value))
            {
                return Translations.Mark("That value is outside what the policy allows.");
            }

            return book.TryGet(PolicyId, District, out PolicyInForce now) && now.Value == value
                ? Translations.Mark("That policy is already in force there.")
                : null;
        }

        protected override ProposalRequest Request(PolicyDefinition policy, PolicyBook book, PolicyPlace place)
        {
            int? now = book.TryGet(PolicyId, District, out PolicyInForce e) ? e.Value : (int?)null;
            return PolicyRequests.Enact(policy, place, Value ?? policy.DefaultValue, now, CommandSponsor.Of(this), AsApproved());
        }

        protected override string CarryOut(EntityManager em, ulong tick, PolicyDefinition policy, PolicyBook book, long day) =>
            PolicyMechanisms.Enact(em, tick, policy, District, Value ?? policy.DefaultValue, day);

        public override string PayloadId => "politics.policy.enact";

        public override void WritePayload(BinaryWriter o)
        {
            base.WritePayload(o);
            o.Write(Value.HasValue);
            o.Write(Value ?? 0);
        }

        [ProposalPayloadReader("politics.policy.enact")]
        static EnactPolicyCommand ReadPayload(BinaryReader i)
        {
            string id = i.ReadString();
            byte district = i.ReadByte();
            bool approved = i.ReadBoolean();
            bool has = i.ReadBoolean();
            int value = i.ReadInt32();
            return new EnactPolicyCommand(id, district, has ? value : (int?)null, approved);
        }
    }

    /// <summary>
    /// Repeals a policy where it is in force (issue #318): through politics like enacting it,
    /// with every expected effect turned round. Carried out, the mechanisms it drove go back
    /// (the filters it put up, the assets it banned or kept; the rest read the book).
    /// </summary>
    public sealed class RepealPolicyCommand : PolicyCommand
    {
        public RepealPolicyCommand(string policyId, byte district) : this(policyId, district, GameSession.IsScenarioEditor)
        {
        }

        public RepealPolicyCommand(string policyId, byte district, bool approved) : base(policyId, district, approved)
        {
        }

        public RepealPolicyCommand AsApproved() => new RepealPolicyCommand(PolicyId, District, approved: true);

        protected override string Check(PolicyDefinition policy, PolicyBook book) =>
            book.IsInForce(PolicyId, District) ? null : Translations.Mark("That policy is not in force there.");

        protected override ProposalRequest Request(PolicyDefinition policy, PolicyBook book, PolicyPlace place)
        {
            book.TryGet(PolicyId, District, out PolicyInForce e);
            return PolicyRequests.Repeal(policy, place, e.Value, CommandSponsor.Of(this), AsApproved());
        }

        protected override string CarryOut(EntityManager em, ulong tick, PolicyDefinition policy, PolicyBook book, long day) =>
            PolicyMechanisms.Repeal(em, tick, policy, District);

        public override string PayloadId => "politics.policy.repeal";

        [ProposalPayloadReader("politics.policy.repeal")]
        static RepealPolicyCommand ReadPayload(BinaryReader i) => new RepealPolicyCommand(i.ReadString(), i.ReadByte(), i.ReadBoolean());
    }

    /// <summary>What enacting and repealing a policy have in common: the checks, the way through politics, the timeline.</summary>
    public abstract class PolicyCommand : ISimCommand, IProposalPayload, IIssuedCommand
    {
        /// <summary>Who issued it (set by ApplyCommandsSystem): its proposal, when it goes to politics, is their party's (issue #546).</summary>
        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        public readonly string PolicyId;

        /// <summary>The district; 0 for the whole municipality.</summary>
        public readonly byte District;

        /// <summary>Already approved (by politics), or made in the scenario editor: carry it out without asking.</summary>
        [Net.RulesOnly] public readonly bool Approved;

        /// <summary>Why it was refused (English, marked for translation), or null.</summary>
        public string Refusal { get; private set; }

        /// <summary>Politics took it as a proposal: nothing changed yet; its approved copy is carried out once enacted.</summary>
        public bool Proposed { get; private set; }

        /// <summary>It was carried out.</summary>
        public bool Applied { get; private set; }

        protected PolicyCommand(string policyId, byte district, bool approved)
        {
            PolicyId = policyId;
            District = district;
            Approved = approved;
        }

        public void Apply(EntityManager em, ulong tick)
        {
            Refusal = null;
            Proposed = false;
            Applied = false;
            long now = CalendarMs(em);
            PolicyDefinition policy = PolicySession.Find(PolicyId);
            PolicyBook book = PolicySession.Book;
            Refusal = policy == null ? Translations.Mark("There is no such policy.")
                : District != 0 && (!MapSession.HasMap || !MapSession.Current.Districts.Contains(District)) ? Translations.Mark("There is no such district.")
                : !policy.Allows(District) ? (District == 0 ? Translations.Mark("This policy can only be put in force in a district.") : Translations.Mark("This policy can only be put in force across the whole town."))
                : Check(policy, book);
            if (Refusal == null && !Approved && PoliticsSession.Current != null)
            {
                if (!PoliticsSession.Gate(Request(policy, book, PolicyMechanisms.PlaceOf(District)), out _))
                {
                    Proposed = true;
                    return;
                }
            }

            if (Refusal == null)
            {
                Refusal = CarryOut(em, tick, policy, book, GameCalendar.DayNumber(now));
                Applied = Refusal == null;
            }

            if (Refusal != null)
            {
                NotificationFeed.Post(now, NotificationArea.Politics, Importance.Info, Translations.T("Not done"), Translations.T(Refusal), source: "politics");
            }
            else
            {
                string where = District == 0 ? Translations.T("across the town") : MapSession.Current.Districts.Find(District)?.Name ?? string.Empty;
                NotificationFeed.Post(now, NotificationArea.Politics, Importance.Notable,
                    this is RepealPolicyCommand ? Translations.T("Policy repealed: {0} ({1})", Translations.T(policy.Name), where)
                        : Translations.T("Policy in force: {0} ({1})", Translations.T(policy.Name), where),
                    source: "politics");
            }
        }

        /// <summary>Why the rules refuse it at once (English, marked), or null.</summary>
        protected abstract string Check(PolicyDefinition policy, PolicyBook book);

        /// <summary>The proposal that asks politics.</summary>
        protected abstract ProposalRequest Request(PolicyDefinition policy, PolicyBook book, PolicyPlace place);

        /// <summary>Does it; null, or why it could not be done (English, marked).</summary>
        protected abstract string CarryOut(EntityManager em, ulong tick, PolicyDefinition policy, PolicyBook book, long day);

        // Kept in saved games while its proposal is open.
        public abstract string PayloadId { get; }

        public virtual void WritePayload(BinaryWriter o)
        {
            o.Write(PolicyId ?? string.Empty);
            o.Write(District);
            o.Write(Approved);
        }

        static long CalendarMs(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            return q.TryGetSingleton(out SimClock clock) ? clock.CalendarMs : 0;
        }
    }

    /// <summary>
    /// What policies do on the ground (issue #319), for the policy commands. Speed limits,
    /// property taxes, heavy-traffic bans (issue #167) and parking charges, time limits and
    /// permits (issue #183, laid over the district's own rules) are read from
    /// <see cref="PolicySession.Book"/> where they apply (the lane network, the economy, the
    /// parking supply); the rest keep state of their own, which is set here: a low-traffic
    /// neighbourhood's modal filters (issue #168) and asset date overrides.
    /// </summary>
    public static class PolicyMechanisms
    {
        /// <summary>Where a district is, for a proposal: its name, middle and a radius that takes it in.</summary>
        public static PolicyPlace PlaceOf(byte district)
        {
            if (district == 0 || !MapSession.HasMap)
            {
                return PolicyPlace.City;
            }

            TerrainMap map = MapSession.Current;
            var place = new PolicyPlace { District = district, Name = map.Districts.Find(district)?.Name ?? string.Empty };
            if (DistrictLayer.Shapes(map.DistrictCells).TryGetValue(district, out DistrictLayer.Shape shape))
            {
                place.Centre = new MapPoint((int)math.round(shape.LabelAt.x), (int)math.round(shape.LabelAt.y));
                place.RadiusM = (int)math.ceil(math.distance(shape.Min, shape.Max) * 0.5f + map.DistrictCells.CellSize);
            }

            return place;
        }

        /// <summary>Puts a policy in force and drives its mechanism; null, or why the mechanism could not.</summary>
        public static string Enact(EntityManager em, ulong tick, PolicyDefinition policy, byte district, int value, long day)
        {
            PolicyBook book = PolicySession.Book;
            int? before = book.TryGet(policy.Id, district, out PolicyInForce was) ? was.Value : (int?)null;
            switch (policy.Mechanism)
            {
                case PolicyMechanism.LowTraffic:
                    if (before.HasValue) TakeDownFilters(em, district, before.Value);
                    book.SetFilters(district, PutUpFilters(em, district, value));
                    break;
            }

            if (policy.AssetDates.Count > 0 && district == 0)
            {
                var dates = new SetAssetDateOverridesCommand(AssetDateSource.Policy, policy.Id, policy.AssetDates);
                dates.Apply(em, tick);
            }

            book.Enact(policy.Id, district, value, day);
            return null;
        }

        /// <summary>Repeals a policy and takes its mechanism's part back; null, or why it could not.</summary>
        public static string Repeal(EntityManager em, ulong tick, PolicyDefinition policy, byte district)
        {
            PolicyBook book = PolicySession.Book;
            if (!book.TryGet(policy.Id, district, out PolicyInForce was))
            {
                return Translations.Mark("That policy is not in force there.");
            }

            book.Repeal(policy.Id, district);
            switch (policy.Mechanism)
            {
                case PolicyMechanism.LowTraffic:
                    TakeDownFilters(em, district, was.Value);
                    book.SetFilters(district, null);
                    break;
            }

            if (policy.AssetDates.Count > 0 && district == 0)
            {
                new RemoveAssetDateOverridesCommand(AssetDateSource.Policy, policy.Id).Apply(em, tick);
            }

            return null;
        }

        /// <summary>A district is being deleted: its policies go with it (no vote: there is nothing left to decide about).</summary>
        public static void ForgetDistrict(EntityManager em, ulong tick, byte district)
        {
            if (district == 0)
            {
                return;
            }

            PolicyBook book = PolicySession.Book;
            foreach (PolicyInForce p in new List<PolicyInForce>(book.All))
            {
                if (p.District != district) continue;
                PolicyDefinition d = PolicySession.Find(p.Id);
                if (d != null) Repeal(em, tick, d, district);
            }

            book.RemoveDistrict(district);
        }

        /// <summary>What a low-traffic neighbourhood's filters stop: 1 bollards, 2 bus gates.</summary>
        public static VehicleMask FilterOf(int value) => value == 2 ? ModalFilters.BusGate : ModalFilters.Bollards;

        /// <summary>
        /// Puts up a low-traffic neighbourhood's filters in a district (<see cref="LowTrafficPlan"/>)
        /// where its local streets have none yet; the filters put up.
        /// </summary>
        static List<PolicyFilter> PutUpFilters(EntityManager em, byte district, int value)
        {
            var placed = new List<PolicyFilter>();
            if (!MapSession.HasMap)
            {
                return placed;
            }

            Dictionary<ulong, Entity> byKey = Streets(em, district, out List<LowTrafficPlan.Street> streets);
            VehicleMask mask = FilterOf(value);
            foreach (PolicyFilter f in LowTrafficPlan.Filters(streets))
            {
                Entity segment = byKey[f.Road];
                RoadSegment data = em.GetComponentData<RoadSegment>(segment);
                Entity node = f.AtStart ? data.Start : data.End;
                // A filter the city already put there stays as it is, and stays the city's.
                if (ModalFilterEditor.Get(em, node, segment) != VehicleMask.None) continue;
                if (ModalFilterEditor.Set(em, node, segment, mask, out _)) placed.Add(f);
            }

            return placed;
        }

        /// <summary>Takes down the filters a district's neighbourhood put up, where they are still as it left them.</summary>
        static void TakeDownFilters(EntityManager em, byte district, int value)
        {
            IReadOnlyList<PolicyFilter> filters = PolicySession.Book.FiltersOf(district);
            if (filters.Count == 0)
            {
                return;
            }

            var byKey = new Dictionary<ulong, Entity>();
            using (EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>()))
            using (NativeArray<Entity> segments = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity s in segments) byKey[LaneNetworkSystem.SegmentKey(em, s)] = s;
            }

            VehicleMask mask = ModalFilters.Normalize(FilterOf(value));
            foreach (PolicyFilter f in filters)
            {
                if (!byKey.TryGetValue(f.Road, out Entity segment)) continue; // the road is gone
                RoadSegment data = em.GetComponentData<RoadSegment>(segment);
                Entity node = f.AtStart ? data.Start : data.End;
                if (ModalFilterEditor.Get(em, node, segment) == mask) ModalFilterEditor.Set(em, node, segment, VehicleMask.None, out _);
            }
        }

        /// <summary>Every road as the neighbourhood plan sees it, nodes numbered by their persistent ids; and each road by its key.</summary>
        static Dictionary<ulong, Entity> Streets(EntityManager em, byte district, out List<LowTrafficPlan.Street> streets)
        {
            TerrainMap map = MapSession.Current;
            var byKey = new Dictionary<ulong, Entity>();
            streets = new List<LowTrafficPlan.Street>();
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>());
            using NativeArray<Entity> segments = query.ToEntityArray(Allocator.Temp);

            // Node numbers in persistent id order, so the plan (its ties) is the same after a load.
            var nodeKeys = new SortedSet<ulong>();
            foreach (Entity s in segments)
            {
                RoadSegment data = em.GetComponentData<RoadSegment>(s);
                nodeKeys.Add(LaneNetworkSystem.SegmentKey(em, data.Start));
                nodeKeys.Add(LaneNetworkSystem.SegmentKey(em, data.End));
            }

            var nodeNumber = new Dictionary<ulong, int>();
            foreach (ulong k in nodeKeys) nodeNumber[k] = nodeNumber.Count;

            foreach (Entity s in segments)
            {
                RoadSegment data = em.GetComponentData<RoadSegment>(s);
                CrossSection section = SegmentCrossSection.Read(em, s);
                if (section == null || !SetRoadLorryBanCommand.CarriesLorries(section)) continue; // footways and railways are not streets here
                ulong key = LaneNetworkSystem.SegmentKey(em, s);
                byte at = DistrictLayer.At(map, data.Curve.Position(0.5f).xz);
                bool inner = at == district && section.Class == RoadClass.Local && !RoadCosts.IsState(section);
                var lanes = new List<(LaneType, LaneDirection)>();
                foreach (LaneSpec lane in section.Lanes) lanes.Add((lane.Type, lane.Direction));
                byKey[key] = s;
                streets.Add(new LowTrafficPlan.Street
                {
                    Key = key,
                    Start = nodeNumber[LaneNetworkSystem.SegmentKey(em, data.Start)],
                    End = nodeNumber[LaneNetworkSystem.SegmentKey(em, data.End)],
                    Inner = inner,
                    Filterable = ModalFilters.CanFilter(lanes),
                });
            }

            return byKey;
        }
    }
}
