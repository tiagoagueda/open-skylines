using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Economy
{
    public enum FirmState : byte
    {
        Active,
        Closed,
    }

    /// <summary>One job filled at a firm.</summary>
    public struct Employee
    {
        /// <summary>Person id from the people model; negative for in-commuters from outside.</summary>
        public long PersonId;

        /// <summary>Household paid the wage, or -1 for an in-commuter.</summary>
        public int HouseholdId;

        public SkillLevel Skill;
        public long MonthlyWageCents;

        /// <summary>Region an in-commuter comes from, or -1.</summary>
        public int RegionId;
    }

    /// <summary>A firm's figures for one calendar month, in cents.</summary>
    public struct FirmAccounts
    {
        public long Sales;
        public long Exports;
        public long Inputs;
        public long Freight;
        public long Wages;
        public long Rent;
        public long Taxes;

        public long Revenue => Sales + Exports;
        public long Costs => Inputs + Freight + Wages + Rent + Taxes;
        public long Profit => Revenue - Costs;
    }

    /// <summary>
    /// A firm: an agent with its own stock, prices, workers and cash. Founded,
    /// grown, shrunk, moved and closed by <see cref="EconomyWorld"/>.
    /// </summary>
    public sealed class Firm
    {
        public int Id { get; internal set; }
        public IndustryDef Industry { get; internal set; }
        public FirmState State { get; internal set; }
        public int SiteId { get; internal set; }
        public MapPoint Position { get; internal set; }
        public int FloorAreaM2 { get; internal set; }
        public long FoundedMs { get; internal set; }

        public long Cash { get; internal set; }

        /// <summary>Stock per good, in milli-units.</summary>
        public long[] Stock { get; internal set; }

        /// <summary>Ordered and on the way, per good, in milli-units.</summary>
        public long[] InTransit { get; internal set; }

        /// <summary>Asking price per good this firm offers, cents per unit.</summary>
        public long[] Price { get; internal set; }

        /// <summary>Average cost of what is on the shelf (retail), cents per unit.</summary>
        public long[] UnitCost { get; internal set; }

        /// <summary>Sold yesterday and today so far, per good, in milli-units (for prices and stock targets).</summary>
        public long[] SoldToday { get; internal set; }
        public long[] SoldYesterday { get; internal set; }

        /// <summary>Jobs the firm wants, in total; split by its industry's skill mix.</summary>
        public int TargetWorkers { get; internal set; }

        public List<Employee> Employees { get; } = new List<Employee>();

        public FirmAccounts ThisMonth;
        public FirmAccounts LastMonth;

        /// <summary>Months in a row the firm made a loss.</summary>
        public int LossMonths { get; internal set; }

        /// <summary>Months in a row it could not find workers or sell.</summary>
        public int IdleMonths { get; internal set; }

        /// <summary>
        /// Share of its usual work it does today, thousandths, after the
        /// utilities at its premises (<see cref="FirmOutages"/>): 1000 with
        /// everything, 0 when an outage shuts it. Set each morning; not saved.
        /// </summary>
        public int WorkPermille { get; internal set; } = FirmOutages.Full;

        /// <summary>What holds it back today ("no power", "no water", "slow broadband"), English, or null.</summary>
        public string Hindered { get; internal set; }

        /// <summary>Tax relief granted when it was founded under an incentive, in bp of its business taxes, and until when.</summary>
        public int TaxReliefBp { get; internal set; }
        public long TaxReliefUntilMs { get; internal set; }

        public int Workers => Employees.Count;

        /// <summary>When it is open: its industry's hours, varied by its id (issue #272). Not saved: derived.</summary>
        public OpeningHours Hours => Industry != null ? Industry.Hours.VariedFor(Id) : default;

        /// <summary>
        /// Whether it is open for business at a calendar time: active, and
        /// within its <see cref="Hours"/>. An outage that shuts it today
        /// (<see cref="WorkPermille"/> 0) keeps it closed too.
        /// </summary>
        public bool IsOpenAt(long calendarMs) => State == FirmState.Active && WorkPermille > 0 && Hours.IsOpenAt(calendarMs);

        /// <summary>Minute of the day this person's shift starts here (see <see cref="OpeningHours.ShiftStartMinute"/>).</summary>
        public int ShiftStartMinute(long personId) =>
            Hours.ShiftStartMinute(personId, Industry != null && Industry.CustomerFacing);

        public int WorkersAt(SkillLevel skill)
        {
            int n = 0;
            foreach (Employee e in Employees)
            {
                if (e.Skill == skill) n++;
            }

            return n;
        }

        /// <summary>Jobs wanted at a skill level, from the target and the skill mix.</summary>
        public int TargetAt(SkillLevel skill)
        {
            // Largest-remainder split, so the levels always add up to the target.
            int[] mix = Industry.SkillMixMilli;
            int total = 0;
            int[] share = new int[GoodDef.SkillCount];
            for (int s = 0; s < share.Length; s++)
            {
                share[s] = TargetWorkers * mix[s] / 1000;
                total += share[s];
            }

            for (int left = TargetWorkers - total, s = 0; left > 0; s = (s + 1) % share.Length)
            {
                if (mix[s] > 0)
                {
                    share[s]++;
                    left--;
                }
            }

            return share[(int)skill];
        }

        /// <summary>A month's sales, cents, under which a shop's trade is weak: two fifths of what its workers could sell.</summary>
        public long WeakSalesCents => Industry.SalesCentsPerWorkerDay * System.Math.Max(1, Workers) * 25 * 40 / 100;

        /// <summary>Most workers its premises hold.</summary>
        public int Capacity => System.Math.Max(Industry.MinWorkers, System.Math.Min(Industry.MaxWorkers, FloorAreaM2 / System.Math.Max(1, Industry.FloorAreaPerWorkerM2)));

        public override string ToString() => $"{Industry.Id}#{Id}";
    }

    public enum RegionKind : byte
    {
        /// <summary>A neighbouring municipality, summed per district.</summary>
        Neighbour,
        /// <summary>Everything beyond: the country and the world market.</summary>
        OutsideWorld,
    }

    /// <summary>
    /// A summed market outside the governed municipality: a neighbouring
    /// district or the world. It buys and sells every good at its own price,
    /// up to what it can absorb or supply in a day, and lends and borrows
    /// workers. Neighbouring municipalities each get one, scaled by their
    /// residents and jobs (issue #304, <see cref="EconomyWorld.SyncNeighbours"/>);
    /// one stops trading when someone governs it and it switches to full
    /// agents (issue #305).
    /// </summary>
    public sealed class ExternalRegion
    {
        public int Id { get; internal set; }
        public string Name { get; set; }
        public RegionKind Kind { get; set; }
        public int Population { get; set; }

        /// <summary>Jobs in the region: its firms buy inputs and sell what they make. 0 when not given: half its residents.</summary>
        public int Jobs { get; set; }

        /// <summary>The neighbouring municipality it stands for (its territory number, 2 to 254), or 0.</summary>
        public byte Territory { get; set; }

        /// <summary>A neighbouring municipality's unemployment when last synced, in tenths of a percent (its commuters' wage asks follow it).</summary>
        public int UnemploymentPermille { get; internal set; }

        /// <summary>Where it lies as seen from the map, for the links it trades through; false when it has no land on the map.</summary>
        public bool HasAnchor { get; internal set; }
        public MapPoint Anchor { get; internal set; }

        /// <summary>Price per good at the region, cents per unit.</summary>
        public long[] Price { get; internal set; }

        /// <summary>Most it buys from the city a day, per good, milli-units (long.MaxValue for the world).</summary>
        public long[] DemandMuPerDay { get; internal set; }

        /// <summary>Most it sells to the city a day, per good, milli-units.</summary>
        public long[] SupplyMuPerDay { get; internal set; }

        /// <summary>Already bought from / sold to the city today.</summary>
        public long[] BoughtToday { get; internal set; }
        public long[] SoldToday { get; internal set; }

        /// <summary>Workers per skill willing to commute in, and their wage expectation per month in cents.</summary>
        public int[] CommutersAvailable { get; } = new int[GoodDef.SkillCount];
        public long[] WageCents { get; } = new long[GoodDef.SkillCount];

        public override string ToString() => Name;
    }

    /// <summary>A connection to a region, with what it carried today.</summary>
    public sealed class ExternalLink
    {
        public ExternalLinkView View;
        public long UsedKgToday;

        /// <summary>
        /// In-commuters who come in by it: those of its region whose nearest link
        /// (carrying commuters) to their workplace it is. Worked out again from the
        /// jobs before each day's hiring, so it is not saved.
        /// </summary>
        public int Commuters;

        /// <summary>
        /// The regions it leads to: its own (<see cref="ExternalLinkView.RegionId"/>) first, then the
        /// neighbouring municipalities that trade through it (issue #304). Worked out from the links
        /// and the regions, so it is not saved.
        /// </summary>
        public int[] Regions = Array.Empty<int>();

        /// <summary>How many regions it leads to (<see cref="RegionAt"/>); without <see cref="Regions"/>, just its own.</summary>
        public int RegionCount => Regions.Length == 0 ? 1 : Regions.Length;

        public int RegionAt(int index) => Regions.Length == 0 ? View.RegionId : Regions[index];

        /// <summary>Whether it leads to a region.</summary>
        public bool Serves(int regionId) => Regions.Length == 0 ? View.RegionId == regionId : Array.IndexOf(Regions, regionId) >= 0;

        public int Id => View.Id;
        public bool HasRoom(long kg) => View.CapacityKgPerDay == 0 || (View.CapacityKgPerDay > 0 && UsedKgToday + kg <= View.CapacityKgPerDay);

        /// <summary>Freight it can still carry today, in kilograms (long.MaxValue without a limit; 0 when it carries none).</summary>
        public long RoomKg => View.CapacityKgPerDay == 0 ? long.MaxValue : Math.Max(0, View.CapacityKgPerDay - UsedKgToday);

        /// <summary>Whether it carries in-commuters at all (roads and railways that let anyone in).</summary>
        public bool CarriesCommuters => (View.Mode == TransportMode.Road || View.Mode == TransportMode.Rail) && View.CommutersPerDay >= 0;

        /// <summary>Whether one more in-commuter can come in by it.</summary>
        public bool HasCommuterRoom => CarriesCommuters && (View.CommutersPerDay == 0 || Commuters < View.CommutersPerDay);
    }

    /// <summary>Monthly figures of one good across the municipality, in milli-units and cents.</summary>
    public struct GoodStats
    {
        public long ProducedMu;
        public long ConsumedMu;
        public long ImportedMu;
        public long ExportedMu;
        public long SoldToHouseholdsMu;

        /// <summary>Wanted but not found anywhere (shortage), in milli-units.</summary>
        public long UnmetMu;

        /// <summary>Value of imports and of household purchases made outside, in cents: room for a local firm.</summary>
        public long ImportValueCents;

        /// <summary>
        /// Money that left the city for this good, in cents: imports (at the price paid, freight apart), household
        /// shopping outside and outside hauliers. Unlike <see cref="ImportValueCents"/>, no shortages (issue #748).
        /// </summary>
        public long ImportCents;

        /// <summary>Money outside buyers paid for this good, in cents: exports (at the price there, before freight) and hotel guests' rooms.</summary>
        public long ExportCents;

        /// <summary>Sum and count of local transaction prices, for the average.</summary>
        public long PriceSumCents;
        public long PriceCount;

        public long AveragePriceCents => PriceCount == 0 ? 0 : PriceSumCents / PriceCount;
    }

    /// <summary>Labour market of one skill level.</summary>
    public struct SkillMarket
    {
        /// <summary>Going monthly wage, in cents. Follows supply and demand.</summary>
        public long WageCents;
        public int Employed;
        public int InCommuters;
        public int Vacancies;
        public int Seekers;

        /// <summary>Residents working in the regions (issue #302); not in <see cref="Employed"/>. Counted from <see cref="EconomyWorld.OutsideJobs"/>, not saved.</summary>
        public int OutCommuters;
    }
}
