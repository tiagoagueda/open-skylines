using System;
using System.Collections.Generic;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Core.People
{
    /// <summary>A housed household's month at its home, for the rent map mode: what the home cost, its income and savings, in cents.</summary>
    public readonly struct HouseholdCost
    {
        public readonly float X, Z;
        public readonly int CostCents, IncomeCents;
        public readonly long CashCents;

        public HouseholdCost(float x, float z, int costCents, int incomeCents, long cashCents)
        {
            X = x;
            Z = z;
            CostCents = costCents;
            IncomeCents = incomeCents;
            CashCents = cashCents;
        }
    }

    /// <summary>What homes cost against incomes in one area, and who was displaced from it in the past year.</summary>
    public struct AffordabilityArea
    {
        /// <summary>Households living there.</summary>
        public int Households;

        /// <summary>Their homes' cost and their incomes last month, summed, in cents.</summary>
        public long CostCents, IncomeCents;

        /// <summary>Households paying more than they can afford (<see cref="HomeMoving.RentTooHigh"/>).</summary>
        public int OverBudget;

        /// <summary>Households displaced in the past year, by <see cref="DisplacementKind"/>.</summary>
        public int MovedForCost, LeftForCost, LostHome;

        public int Displaced => MovedForCost + LeftForCost + LostHome;

        /// <summary>The share of income that homes take, in percent, at most 100 (100 with costs and no income); 0 with neither.</summary>
        public int SharePercent => Affordability.SharePercent(CostCents, IncomeCents);

        /// <summary>The households' mean cost and income, in cents.</summary>
        public long MeanCostCents => Households > 0 ? CostCents / Households : 0;
        public long MeanIncomeCents => Households > 0 ? IncomeCents / Households : 0;
    }

    /// <summary>
    /// Rent and affordability per area (issue #754): what housing costs
    /// (<c>Household.MonthlyRentCents</c>: a tenant's rent, or an owner's
    /// upkeep and mortgage instalment) against what the households there earn,
    /// blended over <see cref="Radius"/> metres, and the households displaced
    /// from there in the past year. Derived for the map modes only: the
    /// simulation never reads it. Plain C#; <c>AffordabilitySession</c>
    /// gathers it in the game.
    /// </summary>
    public sealed class Affordability
    {
        public const string RentLayerName = "rent-burden";
        public const string DisplacementLayerName = "displacement";

        /// <summary>How far round a place households and events count, metres.</summary>
        public const float Radius = 150f;

        /// <summary>How far from a home or an event the map is coloured, metres.</summary>
        public const float PaintRadius = 48f;

        /// <summary>Cell size of the layers, metres.</summary>
        public const float CellMetres = 16f;

        readonly SpotGrid<HouseholdCost> m_Homes = new SpotGrid<HouseholdCost>(Radius);
        readonly SpotGrid<DisplacementKind> m_Events = new SpotGrid<DisplacementKind>(Radius);
        AffordabilityArea m_City;

        public Affordability(IEnumerable<HouseholdCost> homes, IEnumerable<DisplacementEvent> events, int today)
        {
            if (homes != null)
            {
                foreach (HouseholdCost h in homes)
                {
                    m_Homes.Add(h.X, h.Z, h);
                    Count(ref m_City, h);
                }
            }

            if (events != null)
            {
                foreach (DisplacementEvent e in events)
                {
                    if (!DisplacementHistory.Recent(e.Day, today)) continue;
                    m_Events.Add(e.X, e.Z, e.Kind);
                    Count(ref m_City, e.Kind);
                }
            }
        }

        /// <summary>The whole city.</summary>
        public AffordabilityArea City => m_City;

        /// <summary>The households within <see cref="Radius"/> metres of a place, and those displaced from there.</summary>
        public AffordabilityArea At(float x, float z)
        {
            var area = new AffordabilityArea();
            m_Homes.Within(x, z, Radius, h => Count(ref area, h));
            m_Events.Within(x, z, Radius, k => Count(ref area, k));
            return area;
        }

        public static int SharePercent(long costCents, long incomeCents)
        {
            if (incomeCents <= 0) return costCents > 0 ? 100 : 0;
            long share = (Math.Max(0, costCents) * 100 + incomeCents / 2) / incomeCents;
            return (int)Math.Min(100, share);
        }

        /// <summary>
        /// Green to a fifth of income, pale at 30 %, orange at the
        /// <see cref="HomeMoving.RentSharePercent"/> households can bear, dark red from 60 %.
        /// </summary>
        public static NumberRamp RentRamp() => NumberRamp.Of(0.5f, (20f, 0x1A7837), (30f, 0xF4F1E4), (HomeMoving.RentSharePercent, 0xEF8A62), (60f, 0x8B0F24));

        /// <summary>Households displaced within <see cref="Radius"/> metres: pale at 1, deep purple from 20.</summary>
        public static NumberRamp DisplacementRamp() => NumberRamp.Of(0.5f, (1f, 0xFDD49E), (5f, 0xFC8D59), (10f, 0xD7301F), (20f, 0x54278F));

        /// <summary>Colours the places where people live by the share of income their area's homes take (1 to 100). Returns the cells coloured.</summary>
        public int PaintRent(NumberLayer layer) =>
            m_Homes.PaintNear(layer, PaintRadius, (x, z) =>
            {
                var area = new AffordabilityArea();
                m_Homes.Within(x, z, Radius, h => Count(ref area, h));
                // 0 is "nothing here", so a share of nothing is drawn as 1.
                return area.Households > 0 ? Math.Max(1, area.SharePercent) : 0f;
            });

        /// <summary>Colours the places households were displaced from by how many within <see cref="Radius"/> metres. Returns the cells coloured.</summary>
        public int PaintDisplacement(NumberLayer layer) =>
            m_Events.PaintNear(layer, PaintRadius, (x, z) =>
            {
                int n = 0;
                m_Events.Within(x, z, Radius, _ => n++);
                return n;
            });

        static void Count(ref AffordabilityArea area, in HouseholdCost h)
        {
            area.Households++;
            area.CostCents += Math.Max(0, h.CostCents);
            area.IncomeCents += Math.Max(0, h.IncomeCents);
            if (HomeMoving.RentTooHigh(h.CostCents, h.IncomeCents, h.CashCents)) area.OverBudget++;
        }

        static void Count(ref AffordabilityArea area, DisplacementKind kind)
        {
            if (kind == DisplacementKind.MovedForCost) area.MovedForCost++;
            else if (kind == DisplacementKind.LeftForCost) area.LeftForCost++;
            else area.LostHome++;
        }
    }
}
