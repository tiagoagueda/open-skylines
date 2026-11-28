using System.Collections.Generic;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// Rooftop solar on a residential building (issue #36): how many of its
    /// homes have panels (with solar thermal panels and a heat pump), and how
    /// many panels each. The panels belong to the homes and stay when a
    /// household moves out. Saved by <see cref="RooftopSolarSaveSection"/>.
    /// </summary>
    public struct RooftopPanels : IComponentData
    {
        public int Homes;
        public byte PanelsPerHome;

        /// <summary>On a pitched roof (else flat): sets the panels' tilt and facing.</summary>
        public bool Pitched;
    }

    /// <summary>The city's rooftop solar subsidy (a singleton; none means no subsidy).</summary>
    public struct RooftopSolarPolicy : IComponentData
    {
        public RooftopSolarSubsidy Subsidy;
    }

    /// <summary>Rooftop solar at the last utility solve, for the electricity summary.</summary>
    public struct RooftopSolarTotals
    {
        public int Buildings;
        public int Homes;
        public long PeakWatts;

        /// <summary>What the panels make now, and what of it went back into the grid, watts.</summary>
        public long OutputWatts;
        public long ExportWatts;
    }

    /// <summary>
    /// The simulation's side of rooftop solar (issue #36, model in
    /// <see cref="RooftopSolar"/>): households decide once a month in
    /// <c>HouseholdMonthSystem</c> (<see cref="MonthlyStep"/>); the utility
    /// solve reads the homes with panels (<see cref="Now"/>).
    /// </summary>
    public static class RooftopSolarOps
    {
        /// <summary>The budget line the city's subsidy is paid from.</summary>
        public const string SubsidyLine = "subsidy:rooftop_solar";

        /// <summary>What the last month's decisions did, for tests and the console.</summary>
        public static int InstalledLastMonth;

        /// <summary>Buildings given their first panels this month, added once the households are done (no structural changes while they hold their buffers).</summary>
        static readonly Dictionary<Entity, RooftopPanels> s_New = new Dictionary<Entity, RooftopPanels>();

        /// <summary>Before the month's households: the policy singleton made, nothing pending.</summary>
        public static void BeginMonth(EntityManager em)
        {
            InstalledLastMonth = 0;
            s_New.Clear();
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<RooftopSolarPolicy>());
            if (q.CalculateEntityCount() == 0)
            {
                SetSubsidy(em, default);
            }
        }

        /// <summary>After the month's households: the buildings given their first panels get them.</summary>
        public static void EndMonth(EntityManager em)
        {
            foreach (KeyValuePair<Entity, RooftopPanels> kv in s_New)
            {
                if (!em.Exists(kv.Key)) continue;
                if (em.HasComponent<RooftopPanels>(kv.Key)) em.SetComponentData(kv.Key, kv.Value);
                else em.AddComponentData(kv.Key, kv.Value);
            }

            s_New.Clear();
        }

        public static RooftopSolarSubsidy Subsidy(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<RooftopSolarPolicy>());
            return q.TryGetSingleton(out RooftopSolarPolicy p) ? p.Subsidy : default;
        }

        public static void SetSubsidy(EntityManager em, in RooftopSolarSubsidy subsidy)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadWrite<RooftopSolarPolicy>());
            if (q.CalculateEntityCount() == 0)
            {
                Entity e = em.CreateEntity(typeof(RooftopSolarPolicy));
                em.SetName(e, "RooftopSolarPolicy");
            }

            q.SetSingleton(new RooftopSolarPolicy { Subsidy = subsidy });
        }

        /// <summary>
        /// One household's month: whether it puts panels on its home. Only a
        /// housed household in a finished building of homes with a roof fit for
        /// panels, whose home has none yet (the building's share of homes with
        /// panels stands for that), may; see <see cref="RooftopSolar.Decide"/>.
        /// The household pays its part from its savings, the city its share
        /// from the budget (<see cref="SubsidyLine"/>).
        /// </summary>
        public static void MonthlyStep(EntityManager em, ref Household h, NativeArray<Person> members, int today, int year, long month)
        {
            Entity building = h.HomeBuilding;
            if (h.IsHomeless || building == Entity.Null || !em.Exists(building) || !em.HasComponent<Building>(building)
                || em.HasComponent<UnderConstruction>(building) || em.HasComponent<UnderDemolition>(building))
            {
                return;
            }

            // A protected historic roof (issue #277: listed, or in a heritage area) takes no panels.
            if (OpenSkylines.Simulation.Zoning.HeritageProtection.IsProtected(em, building))
            {
                return;
            }

            Building b = em.GetComponentData<Building>(building);
            if (b.Homes <= 0 || b.MainUse != BuildingUse.Housing)
            {
                return;
            }

            bool had = em.HasComponent<RooftopPanels>(building);
            RooftopPanels panels = had ? em.GetComponentData<RooftopPanels>(building) : s_New.TryGetValue(building, out RooftopPanels pending) ? pending : new RooftopPanels
            {
                Pitched = b.Roof == RoofKind.Gable,
                PanelsPerHome = (byte)RooftopSolar.PanelsPerHome(b.Footprint.Area, b.Roof == RoofKind.Gable, b.Homes),
            };

            if (panels.PanelsPerHome <= 0 || panels.Homes >= b.Homes || RooftopSolar.Roll(h.Id, month, 1) % (uint)b.Homes < (uint)panels.Homes)
            {
                return;
            }

            RooftopSolarSubsidy city = Subsidy(em);
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget == null) city.ShareBp = 0;
            int adults = 0;
            for (int i = 0; i < members.Length; i++)
            {
                if (HouseholdRules.IsAdult(members[i], today)) adults++;
            }

            IncomeClass income = RooftopSolar.ClassOf(h.MonthlyIncomeCents, adults);
            if (!RooftopSolar.Decide(year, income, h.CashCents, panels.PanelsPerHome, RooftopSolarRules.Current, city, RooftopSolar.Roll(h.Id, month, 0), out RooftopQuote quote))
            {
                return;
            }

            if (quote.CityCents > 0)
            {
                if (!budget.CanAfford(quote.CityCents))
                {
                    return;
                }

                budget.Pay(SubsidyLine, quote.CityCents);
                city.Spend(year, quote.CityCents);
                RooftopSolarSubsidy kept = Subsidy(em);
                kept.Year = city.Year;
                kept.SpentThisYearCents = city.SpentThisYearCents;
                kept.HomesThisYear = city.HomesThisYear;
                SetSubsidy(em, kept);
            }

            h.CashCents -= quote.HouseholdCents;
            panels.Homes++;
            if (had) em.SetComponentData(building, panels);
            else s_New[building] = panels;
            InstalledLastMonth++;
        }

        /// <summary>The homes with panels in each consumer, and what panels give now.</summary>
        public sealed class Snapshot
        {
            public int[] Homes;
            public int[] PanelsPerHome;
            public int[] OutputPermille;
            public RooftopSolarTotals Totals;

            /// <summary>Every home of consumer <paramref name="i"/> has panels: it heats on electricity and takes no gas.</summary>
            public bool AllHomes(int i, in UtilityConsumer c) => Homes[i] > 0 && c.Category == ConsumerCategory.Residential && Homes[i] >= c.Units;

            /// <summary>The homes of consumer <paramref name="i"/> still on gas or district heat.</summary>
            public int OtherUnits(int i, in UtilityConsumer c) =>
                c.Category == ConsumerCategory.Residential ? System.Math.Max(0, c.Units - Homes[i]) : c.Units;
        }

        /// <summary>
        /// Rooftop solar for the solve: the homes with panels in each consumer
        /// building and what their panels give in the sun and cloud of
        /// <paramref name="calendarMs"/> (<see cref="RooftopSolar.OutputPermille"/>).
        /// </summary>
        public static Snapshot Now(EntityManager em, NativeArray<Entity> consumers, long calendarMs, int cloudPermille)
        {
            var s = new Snapshot
            {
                Homes = new int[consumers.Length],
                PanelsPerHome = new int[consumers.Length],
                OutputPermille = new int[consumers.Length],
            };

            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<RooftopPanels>());
            if (q.IsEmpty)
            {
                return s;
            }

            SkyPosition sun = SkySession.SkyAt(calendarMs).Sun;
            double latitude = SkySession.Latitude;
            int flat = RooftopSolar.OutputPermille(sun.AzimuthDegrees, sun.ElevationDegrees, cloudPermille / 1000.0, latitude, false);
            int pitched = RooftopSolar.OutputPermille(sun.AzimuthDegrees, sun.ElevationDegrees, cloudPermille / 1000.0, latitude, true);
            for (int i = 0; i < consumers.Length; i++)
            {
                if (!em.HasComponent<RooftopPanels>(consumers[i]))
                {
                    continue;
                }

                RooftopPanels p = em.GetComponentData<RooftopPanels>(consumers[i]);
                s.Homes[i] = p.Homes;
                s.PanelsPerHome[i] = p.PanelsPerHome;
                s.OutputPermille[i] = p.Pitched ? pitched : flat;
                if (p.Homes > 0)
                {
                    s.Totals.Buildings++;
                    s.Totals.Homes += p.Homes;
                    long peak = RooftopSolar.PeakWatts(p.Homes, p.PanelsPerHome);
                    s.Totals.PeakWatts += peak;
                    s.Totals.OutputWatts += peak * s.OutputPermille[i] / 1000;
                }
            }

            return s;
        }
    }

    /// <summary>
    /// Rooftop solar in saved games (issue #36): the city's subsidy (share,
    /// yearly cap, what it paid this year) and, for each building with panels,
    /// its homes with panels, panels per home and roof kind. After the
    /// buildings (410), which own the entities.
    /// </summary>
    [SaveSection]
    public sealed class RooftopSolarSaveSection : SaveSection
    {
        public override string Id => "utilities.rooftop_solar";
        public override int Version => 1;
        public override int Order => 420;

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            RooftopSolarSubsidy s = RooftopSolarOps.Subsidy(em);
            w.Out.Write(s.ShareBp);
            w.Out.Write(s.YearlyCapCents);
            w.Out.Write(s.Year);
            w.Out.Write(s.SpentThisYearCents);
            w.Out.Write(s.HomesThisYear);

            List<Entity> buildings = w.Owned(ComponentType.ReadOnly<RooftopPanels>());
            w.Out.Write(buildings.Count);
            foreach (Entity e in buildings)
            {
                RooftopPanels p = em.GetComponentData<RooftopPanels>(e);
                w.WriteEntity(e);
                w.Out.Write(p.Homes);
                w.Out.Write(p.PanelsPerHome);
                w.Out.Write(p.Pitched);
            }
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            RooftopSolarOps.SetSubsidy(em, new RooftopSolarSubsidy
            {
                ShareBp = r.In.ReadInt32(),
                YearlyCapCents = r.In.ReadInt64(),
                Year = r.In.ReadInt32(),
                SpentThisYearCents = r.In.ReadInt64(),
                HomesThisYear = r.In.ReadInt32(),
            });

            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Entity e = r.ReadEntity();
                var p = new RooftopPanels { Homes = r.In.ReadInt32(), PanelsPerHome = r.In.ReadByte(), Pitched = r.In.ReadBoolean() };
                if (e == Entity.Null || !em.Exists(e))
                {
                    continue;
                }

                if (em.HasComponent<RooftopPanels>(e)) em.SetComponentData(e, p);
                else em.AddComponentData(e, p);
            }
        }

        /// <summary>A save from before rooftop solar: no panels anywhere, no subsidy.</summary>
        public override void ReadMissing(SaveReader r) => RooftopSolarOps.SetSubsidy(r.EntityManager, default);
    }
}
