using System.Collections.Generic;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Core.Politics
{
    // Politics talks to the rest of the game only through these interfaces.
    // Each has a stand-in (Stubs.cs) so politics runs before the real system
    // exists; the real one replaces it by setting the matching property of
    // PoliticsSession.Services. Every method is called on the main thread, at
    // a fixed point in the tick, in a fixed order.

    // ---------------- Rules ----------------

    /// <summary>An elected body as politics needs it.</summary>
    public struct BodyView
    {
        public string Id;
        public string Name;
    }

    /// <summary>A tax the municipality may set, with its legal range.</summary>
    public struct TaxView
    {
        public string Id;
        public string Name;
        public int DefaultRateBp;
        public int MinRateBp;
        public int MaxRateBp;
    }

    /// <summary>
    /// The political rules of the ruleset in force: elections, seats and who
    /// approves what. The scripting layer implements it over the ruleset.
    /// </summary>
    public interface IPoliticalRules
    {
        string Id { get; }

        /// <summary>Elected bodies, in the ruleset's order.</summary>
        IReadOnlyList<BodyView> Bodies { get; }

        /// <summary>The body whose most voted list gives the mayor.</summary>
        string MayorFrom { get; }

        /// <summary>Most consecutive terms a mayor may serve; 0 for no limit.</summary>
        int MaxConsecutiveTerms { get; }

        int TermYears { get; }

        /// <summary>The first local election day on or after <paramref name="from"/>.</summary>
        CalendarDate NextElection(CalendarDate from, int gameStartYear);

        int SeatsFor(string bodyId, long electors);

        int[] AllocateSeats(string bodyId, long[] votes, int seats, uint seed);

        /// <summary>Who must approve a decision of a kind (see <see cref="Decisions"/>) costing <paramref name="cents"/>.</summary>
        ApprovalRule ApprovalFor(string kind, long cents);

        /// <summary>Taxes whose rate the municipality sets.</summary>
        IReadOnlyList<TaxView> MunicipalTaxes { get; }

        /// <summary>
        /// Projects that need consent (issue #315): names or "prefix*"
        /// patterns as <see cref="ContestedProjects"/> describes, such as
        /// "service:garbage.landfill" or "utility:power.coal".
        /// </summary>
        IReadOnlyList<string> ContestedProjects { get; }
    }

    // ---------------- People and households ----------------

    /// <summary>
    /// A household as politics sees it: who can vote, a few traits that shape
    /// their views, and what their life is like (the lived experience their
    /// opinions come from). Values the people model does not know yet stay at
    /// their defaults and read as neutral.
    /// </summary>
    public struct VoterHousehold
    {
        public int Id;
        public MapPoint Home;

        /// <summary>Residents old enough to vote in local elections.</summary>
        public int Electors;

        /// <summary>Age of the oldest adult, in years.</summary>
        public int AgeYears;

        /// <summary>All income last month after tax, in cents.</summary>
        public long MonthlyIncomeCents;

        /// <summary>0 none, 1 basic, 2 secondary, 3 higher.</summary>
        public int Education;

        public bool OwnsHome;
        public bool Religious;

        /// <summary>Average one-way commute of the household's workers, in minutes; 0 when nobody commutes.</summary>
        public int CommuteMinutes;

        /// <summary>Rent or mortgage as a share of income, in basis points.</summary>
        public int HousingCostShareBp;

        /// <summary>How well schools, health, police, fire and parks reach the home, 0 to 10 000 (5 000 is typical).</summary>
        public int ServiceAccessBp;

        /// <summary>Air and water pollution at home, 0 (clean) to 10 000.</summary>
        public int PollutionBp;

        /// <summary>Noise at home, 0 (quiet) to 10 000.</summary>
        public int NoiseBp;

        /// <summary>Crime around the home, 0 (none) to 10 000.</summary>
        public int CrimeBp;

        /// <summary>Adults looking for work.</summary>
        public int Unemployed;

        /// <summary>Local taxes and fees paid last month, in cents.</summary>
        public long LocalTaxCents;
    }

    /// <summary>Households and their lives, from the people model.</summary>
    public interface IVoterDirectory
    {
        /// <summary>Every household of the governed municipality, ordered by id.</summary>
        void GetVoters(List<VoterHousehold> into);
    }

    // ---------------- The city ----------------

    /// <summary>City-wide figures politics reads, from the economy and the rules state.</summary>
    public interface ICityReadings
    {
        long MoneyCents { get; }
        long DebtCents { get; }
        int UnemploymentRateBp { get; }

        /// <summary>The rate of a municipal tax now, in basis points.</summary>
        int TaxRateBp(string taxId);
    }

    /// <summary>The services politics runs on. Replace one to plug a real system in.</summary>
    public sealed class PoliticsServices
    {
        /// <summary>The electorate: the stand-in until a game starts, then the people model's households (<c>PeopleVoters</c>, issue #314).</summary>
        public IVoterDirectory Voters = new StubVoters();
        public ICityReadings City = new StubCity();

        /// <summary>How the policies in force where households live move their satisfaction (issue #318); null for none.</summary>
        public IPolicyOpinion Policies;
    }

    // ---------------- Policies ----------------

    /// <summary>What the policies in force mean to a household (issue #318, <c>Policies.PolicyOpinion</c>).</summary>
    public interface IPolicyOpinion
    {
        /// <summary>
        /// The shift in the household's satisfaction with a topic from the policies in force
        /// where it lives, basis points (positive: happier). Added to what its life is like
        /// (<see cref="Electorate.Target"/>), so it is felt slowly, as the rest is.
        /// </summary>
        int TopicShiftBp(in VoterHousehold household, Topic topic);
    }
}
