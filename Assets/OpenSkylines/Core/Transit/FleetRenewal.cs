using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// Auto-replace of worn vehicles (issue #719): when a vehicle is worn out
    /// and the player chose a model to replace its type with, it is sold and
    /// that model bought in its place, on the same line. Where the model is
    /// another one, the line's mix of types moves over one vehicle at a time.
    /// See docs/TRANSIT.md "Replacing worn vehicles".
    /// </summary>
    public static class FleetRenewal
    {
        /// <summary>Below this condition (10 000 new) a vehicle is worn.</summary>
        public const int WornConditionBp = 4_000;

        /// <summary>Worn: past its service life, by age or distance, or in poor condition.</summary>
        public static bool IsWorn(FleetVehicle v, long day) => v.ConditionBp < WornConditionBp || FleetEconomics.IsPastLife(v, day);

        /// <summary>
        /// A line's types after one of its vehicles of <paramref name="from"/>
        /// becomes a <paramref name="to"/>. The line keeps its own type while it
        /// still runs one, else the new model becomes it. False when the line
        /// runs no <paramref name="from"/>, or would run more than
        /// <see cref="FleetMix.MaxTypes"/> types.
        /// </summary>
        public static bool TryMoveOne(in FleetDemand line, string from, string to, out FleetDemand after)
        {
            after = line;
            List<FleetShare> shares = line.Shares();
            int at = shares.FindIndex(s => s.TypeId == from);
            if (at < 0 || string.IsNullOrEmpty(to)) return false;
            if (from == to) return true;

            if (shares[at].Count > 1) shares[at] = new FleetShare(from, shares[at].Count - 1);
            else shares.RemoveAt(at);
            int into = shares.FindIndex(s => s.TypeId == to);
            if (into >= 0) shares[into] = new FleetShare(to, shares[into].Count + 1);
            else shares.Add(new FleetShare(to, 1));
            if (shares.Count > FleetMix.MaxTypes) return false;

            string own = line.TypeId; // an in or out parameter cannot be used in a lambda
            if (!shares.Exists(s => s.TypeId == own)) own = after.TypeId = to;
            shares.RemoveAll(s => s.TypeId == own);
            after.Mix = shares.Count > 0 ? shares.ToArray() : null;
            return true;
        }
    }

    public sealed partial class TransitFleet
    {
        readonly SortedDictionary<string, string> m_Renewals = new SortedDictionary<string, string>(StringComparer.Ordinal);

        /// <summary>The auto-replace rules (issue #719): worn vehicles of a type (the key) are replaced by a model (the value, which may be the same type).</summary>
        public IReadOnlyDictionary<string, string> Renewals => m_Renewals;

        /// <summary>The model worn vehicles of a type are replaced by, or null when they are kept.</summary>
        public string RenewalOf(string typeId) => typeId != null && m_Renewals.TryGetValue(typeId, out string to) ? to : null;

        /// <summary>Sets what replaces worn vehicles of a type; a null or empty <paramref name="to"/> keeps them.</summary>
        public void SetRenewal(string from, string to)
        {
            if (string.IsNullOrEmpty(from)) return;
            if (string.IsNullOrEmpty(to)) m_Renewals.Remove(from);
            else m_Renewals[from] = to;
        }

        /// <summary>
        /// Replaces the worn vehicles that have a rule, in fleet-number order.
        /// Only those <paramref name="covered"/> by the rules (by operator); one
        /// in the workshop or charging waits. A vehicle on a line is replaced
        /// when the line can run the model (<paramref name="fits"/>) and
        /// <paramref name="tryBuy"/> pays for it: it is sold
        /// (<paramref name="sold"/> gets what it fetched) and the model takes
        /// its place as the line's, with <paramref name="demands"/> changed
        /// where the model is another type (the caller then gives the lines
        /// their vehicles, <see cref="Reconcile"/>). One no line needs (idle, or
        /// of a type its line no longer runs) is sold and not replaced. Returns
        /// the vehicles sold; the lines whose types changed go into
        /// <paramref name="changed"/>.
        /// </summary>
        public int Renew(long day, IList<FleetDemand> demands, Func<string, bool> covered, Func<FleetDemand, TransitVehicleType, bool> fits,
            Func<TransitVehicleType, bool> tryBuy, Action<FleetVehicle, long> sold, ICollection<int> changed)
        {
            if (m_Renewals.Count == 0) return 0;
            int count = 0;
            foreach (FleetVehicle v in m_Vehicles.ToArray())
            {
                string to = RenewalOf(v.TypeId);
                if (to == null || (covered != null && !covered(v.OperatorId))) continue;
                if (v.State == FleetVehicleState.Workshop || v.State == FleetVehicleState.Charging || !FleetRenewal.IsWorn(v, day)) continue;

                int line = -1;
                for (int i = 0; v.Line != 0 && i < demands.Count; i++)
                {
                    if (demands[i].Line == v.Line) line = i;
                }

                bool needed = line >= 0 && demands[line].Shares().Exists(s => s.TypeId == v.TypeId);
                if (!needed)
                {
                    Retire(v, day, sold);
                    count++;
                    continue;
                }

                TransitVehicleType model = TransitVehicleCatalog.Type(to);
                if (model == null || !FleetRenewal.TryMoveOne(demands[line], v.TypeId, to, out FleetDemand after)) continue;
                if (to != v.TypeId && fits != null && !fits(demands[line], model)) continue;
                if (tryBuy != null && !tryBuy(model)) continue;

                if (to != v.TypeId)
                {
                    demands[line] = after;
                    if (changed != null && !changed.Contains(after.Line)) changed.Add(after.Line);
                }

                int on = v.Line;
                string operatorId = v.OperatorId;
                Retire(v, day, sold);
                FleetVehicle bought = Buy(model, operatorId, day);
                bought.Line = on;
                bought.State = FleetVehicleState.Spare;
                count++;
            }

            return count;
        }

        /// <summary>Sells it and tells <paramref name="sold"/> what it fetched. (Sold first: a null <paramref name="sold"/> must not skip the sale.)</summary>
        void Retire(FleetVehicle v, long day, Action<FleetVehicle, long> sold)
        {
            long cents = Sell(v.Id, day);
            sold?.Invoke(v, cents);
        }
    }
}
