using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Economy
{
    /// <summary>
    /// Optional, for an <see cref="IHouseholdDirectory"/> whose people can be
    /// trained (issue #312): the municipality pays for a job seeker's
    /// vocational course and they come out one skill level up.
    /// </summary>
    public interface ISkillTraining
    {
        /// <summary>Trains a job seeker. Returns false (and changes nothing) when they cannot be trained.</summary>
        bool Train(long personId);
    }

    /// <summary>Cheap or free municipal land for new firms of a land-use group (issue #312).</summary>
    public sealed class LandOffer
    {
        /// <summary>Land-use group of the premises ("industrial", "commercial", "office", "agricultural"...).</summary>
        public string LandUse;

        /// <summary>Share of the rent the municipality takes off, bp; 10 000 is free land.</summary>
        public int DiscountBp;

        /// <summary>How long a firm founded while the offer is on keeps it.</summary>
        public int Years;
    }

    /// <summary>A firm that took up a land offer: its discount and until when.</summary>
    public struct LandLease
    {
        public int DiscountBp;
        public long UntilMs;
    }

    /// <summary>
    /// The incentive programmes the municipality runs beyond tax relief and
    /// rent subsidies by industry (<see cref="Incentive"/>; issue #312,
    /// docs/ECONOMY.md "Incentives"):
    /// <list type="bullet">
    /// <item><b>Land.</b> Cheap or free land by land-use group
    /// (<see cref="LandOffer"/>): firms founded on premises of that group
    /// while the offer is on pay only part of their rent for its years, the
    /// budget the rest ("incentive:land"); firms of industries that use such
    /// land are founded more often.</item>
    /// <item><b>Training.</b> Up to <see cref="TrainingSeats"/> job seekers a
    /// month, unskilled ones first, are trained one skill level up at
    /// <see cref="TrainingCostCents"/> each ("incentive:training"), when the
    /// people model can train (<see cref="ISkillTraining"/>).</item>
    /// <item><b>Renovation.</b> The municipality pays
    /// <see cref="RenovationGrantBp"/> of private owners' renovations
    /// ("incentive:renovation"), which makes them renovate more often
    /// (<see cref="RenovationChancePermille"/>, read by the buildings' ageing).</item>
    /// </list>
    /// Everything happens at month end or when a firm is founded, in a fixed
    /// order, so it is deterministic. Saved with the economy (version 10).
    /// </summary>
    public sealed class IncentiveProgrammes
    {
        public const string LandLine = "incentive:land";
        public const string TrainingLine = "incentive:training";
        public const string RenovationLine = "incentive:renovation";

        /// <summary>Most job seekers trained a month.</summary>
        public const int MaxTrainingSeats = 10_000;

        /// <summary>Most a training course may cost, cents.</summary>
        public const long MaxTrainingCostCents = 100_000_00;

        public const int MaxYears = 20;

        readonly SortedDictionary<string, LandOffer> m_Land = new SortedDictionary<string, LandOffer>(StringComparer.Ordinal);
        readonly SortedDictionary<int, LandLease> m_Leases = new SortedDictionary<int, LandLease>();

        /// <summary>Land offers by land-use group, in id order.</summary>
        public IEnumerable<LandOffer> LandOffers => m_Land.Values;

        /// <summary>Firms that took up a land offer, by firm id.</summary>
        public IReadOnlyDictionary<int, LandLease> Leases => m_Leases;

        /// <summary>Job seekers trained a month at most; 0 runs no training.</summary>
        public int TrainingSeats { get; private set; }

        /// <summary>What one course costs the budget, cents.</summary>
        public long TrainingCostCents { get; private set; }

        /// <summary>People trained last month, and ever.</summary>
        public int TrainedLastMonth { get; private set; }

        public int TrainedTotal { get; private set; }

        /// <summary>Share of private owners' renovations the municipality pays, bp; 0 for none.</summary>
        public int RenovationGrantBp { get; private set; }

        /// <summary>Renovations the grant paid towards, ever.</summary>
        public int RenovationsFunded { get; private set; }

        // ---------- Setting them ----------

        /// <summary>Offers (or, with a zero discount, withdraws) cheap land; firms already on it keep theirs.</summary>
        public void SetLandOffer(string landUse, int discountBp, int years)
        {
            if (string.IsNullOrEmpty(landUse)) return;
            if (discountBp <= 0 || years <= 0) m_Land.Remove(landUse);
            else m_Land[landUse] = new LandOffer { LandUse = landUse, DiscountBp = Math.Min(discountBp, EconomyMath.BasisPoints), Years = Math.Min(years, MaxYears) };
        }

        public LandOffer LandOfferFor(string landUse) => landUse != null && m_Land.TryGetValue(landUse, out LandOffer o) ? o : null;

        public void SetTraining(int seatsPerMonth, long costCents)
        {
            TrainingSeats = Math.Max(0, Math.Min(seatsPerMonth, MaxTrainingSeats));
            TrainingCostCents = Math.Max(0, Math.Min(costCents, MaxTrainingCostCents));
        }

        public void SetRenovationGrant(int grantBp) => RenovationGrantBp = Math.Max(0, Math.Min(grantBp, EconomyMath.BasisPoints));

        // ---------- Land ----------

        /// <summary>A firm founded on premises of <paramref name="landUse"/> takes up the offer there, if any.</summary>
        public void TakeUpLand(int firmId, string landUse, long nowMs)
        {
            LandOffer o = LandOfferFor(landUse);
            if (o == null) return;
            m_Leases[firmId] = new LandLease { DiscountBp = o.DiscountBp, UntilMs = nowMs + o.Years * 365L * EconomyMath.MsPerDay };
        }

        /// <summary>The part of a firm's rent the municipality pays this month (0 without a lease or after it ran out).</summary>
        public long LandDiscountCents(int firmId, long rentCents, long nowMs) =>
            m_Leases.TryGetValue(firmId, out LandLease l) && nowMs < l.UntilMs && rentCents > 0 ? EconomyMath.ApplyBp(rentCents, l.DiscountBp) : 0;

        /// <summary>How much likelier a firm of an industry on this land is to be founded, bp of its chance (the discount).</summary>
        public int FoundingBoostBp(string landUse) => LandOfferFor(landUse)?.DiscountBp ?? 0;

        /// <summary>The firm left the land it took up (moved premises): the discount ends.</summary>
        public void EndLease(int firmId) => m_Leases.Remove(firmId);

        /// <summary>Forgets leases that ran out or whose firm is gone.</summary>
        internal void ExpireLeases(long nowMs, Func<int, bool> firmActive)
        {
            var done = new List<int>();
            foreach (KeyValuePair<int, LandLease> kv in m_Leases)
            {
                if (nowMs >= kv.Value.UntilMs || !firmActive(kv.Key)) done.Add(kv.Key);
            }

            foreach (int id in done) m_Leases.Remove(id);
        }

        // ---------- Training ----------

        /// <summary>
        /// The month's courses: job seekers below <see cref="SkillLevel.Skilled"/>
        /// first (vocational training does not make graduates), in person-id
        /// order, as long as the budget can pay. Returns how many were trained.
        /// </summary>
        public int RunTraining(IHouseholdDirectory households, MunicipalBudget budget)
        {
            TrainedLastMonth = 0;
            if (TrainingSeats <= 0 || !(households is ISkillTraining trainer)) return 0;
            var seekers = new List<JobSeeker>();
            households.GetJobSeekers(seekers);
            seekers.Sort((a, b) => a.PersonId.CompareTo(b.PersonId));
            foreach (JobSeeker j in seekers)
            {
                if (TrainedLastMonth >= TrainingSeats) break;
                if (j.Skill >= SkillLevel.Skilled) continue;
                if (!budget.CanAfford(TrainingCostCents)) break;
                if (!trainer.Train(j.PersonId)) continue;
                budget.Pay(TrainingLine, TrainingCostCents);
                TrainedLastMonth++;
                TrainedTotal++;
            }

            return TrainedLastMonth;
        }

        // ---------- Renovation ----------

        /// <summary>
        /// How much readier private owners are to renovate with the grant,
        /// thousandths of the usual chance: 1000 plus the share paid (a half
        /// makes 1500, a whole renovation 2000); 1000 while the municipality
        /// is overdrawn (no grants are paid then).
        /// </summary>
        public int RenovationChancePermille(MunicipalBudget budget) =>
            RenovationGrantBp <= 0 || budget == null || budget.Overdrawn ? 1000 : 1000 + RenovationGrantBp / 10;

        /// <summary>The grant towards a private renovation costing <paramref name="costCents"/>, paid from the budget; 0 when none is paid.</summary>
        public long PayRenovationGrant(MunicipalBudget budget, long costCents)
        {
            if (RenovationGrantBp <= 0 || budget == null || costCents <= 0) return 0;
            long grant = EconomyMath.ApplyBp(costCents, RenovationGrantBp);
            if (grant <= 0 || budget.Overdrawn || !budget.CanAfford(grant)) return 0;
            budget.Pay(RenovationLine, grant);
            RenovationsFunded++;
            return grant;
        }

        // ---------- Saving ----------

        internal void Write(BinaryWriter w)
        {
            w.Write(m_Land.Count);
            foreach (LandOffer o in m_Land.Values)
            {
                w.Write(o.LandUse);
                w.Write(o.DiscountBp);
                w.Write(o.Years);
            }

            w.Write(m_Leases.Count);
            foreach (KeyValuePair<int, LandLease> kv in m_Leases)
            {
                w.Write(kv.Key);
                w.Write(kv.Value.DiscountBp);
                w.Write(kv.Value.UntilMs);
            }

            w.Write(TrainingSeats);
            w.Write(TrainingCostCents);
            w.Write(TrainedLastMonth);
            w.Write(TrainedTotal);
            w.Write(RenovationGrantBp);
            w.Write(RenovationsFunded);
        }

        internal void Read(BinaryReader r)
        {
            Clear();
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                var o = new LandOffer { LandUse = r.ReadString(), DiscountBp = r.ReadInt32(), Years = r.ReadInt32() };
                m_Land[o.LandUse] = o;
            }

            n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                int firm = r.ReadInt32();
                m_Leases[firm] = new LandLease { DiscountBp = r.ReadInt32(), UntilMs = r.ReadInt64() };
            }

            TrainingSeats = r.ReadInt32();
            TrainingCostCents = r.ReadInt64();
            TrainedLastMonth = r.ReadInt32();
            TrainedTotal = r.ReadInt32();
            RenovationGrantBp = r.ReadInt32();
            RenovationsFunded = r.ReadInt32();
        }

        /// <summary>No programmes: a new game, or a save from before them.</summary>
        internal void Clear()
        {
            m_Land.Clear();
            m_Leases.Clear();
            TrainingSeats = 0;
            TrainingCostCents = 0;
            TrainedLastMonth = 0;
            TrainedTotal = 0;
            RenovationGrantBp = 0;
            RenovationsFunded = 0;
        }
    }

    public sealed partial class MunicipalBudget
    {
        /// <summary>Cheap land, training and renovation grants (issue #312).</summary>
        public IncentiveProgrammes Programmes { get; } = new IncentiveProgrammes();
    }
}
