using System;
using System.Collections.Generic;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;

namespace OpenSkylines.Core.Services
{
    /// <summary>
    /// Universities, polytechnics and colleges (issue #293, docs/design/SERVICES.md
    /// "Higher education"): services whose demand is <see cref="ServiceDemand.Students"/>
    /// and whose effect is <c>university</c>. Pure arithmetic, shared by the people
    /// simulation's Burst job and the services.
    /// <list type="bullet">
    /// <item><b>Students from the city</b> are served by the coverage like any
    /// client: the nearest university with room for all the students of a home.
    /// Each month at a place counts towards their study quality (the same running
    /// mean as pupils', <see cref="Schooling.Attend"/>); a student with no place in
    /// the city studies elsewhere at <see cref="Schooling.StandInQuality"/>.</item>
    /// <item><b>Graduates</b>: the chance of finishing a degree at
    /// <c>Demography.DegreeAge</c> follows that quality (<see cref="DegreeChancePercent"/>);
    /// a degree makes a professional on the labour market (<c>Demography.SkillFor</c>),
    /// so a good university raises the education of the city's workforce.</item>
    /// <item><b>Students from outside</b>: the room the city's own students leave
    /// is taken by students from the neighbouring municipalities and the rest of
    /// the country (<see cref="OutsideStudents"/>). Worked out from the month's
    /// assignment and the neighbours, both saved, so nothing more is saved.</item>
    /// </list>
    /// </summary>
    public static class HigherEducation
    {
        /// <summary>Students in higher education per thousand residents (Portugal, 2023: about 446 000 for 10.6 million).</summary>
        public const int StudentsPerThousand = 42;

        /// <summary>Share, in percent, of the neighbours' students who would come to the city's universities while they have room.</summary>
        public const int NeighbourDrawPercent = 25;

        /// <summary>Students from the rest of the country who apply to the city's universities in any case (a university draws nationally).</summary>
        public const int CountryApplicants = 400;

        /// <summary>
        /// Chance, in percent, of finishing a degree at <c>Demography.DegreeAge</c>
        /// from the study quality, 0 to 100: 80 % at the stand-in's quality (a
        /// university elsewhere, as before #293), 60 % at none, 95 % at most.
        /// </summary>
        public static int DegreeChancePercent(int quality) => Math.Max(55, Math.Min(95, 60 + quality * 40 / 100));

        /// <summary>Students from outside who would study in the city with room enough: a share of the neighbours' students and the country's applicants.</summary>
        public static int OutsideApplicants(long neighboursPopulation)
        {
            long fromNeighbours = Math.Max(0L, neighboursPopulation) * StudentsPerThousand / 1000 * NeighbourDrawPercent / 100;
            return (int)Math.Min(int.MaxValue, fromNeighbours + CountryApplicants);
        }

        /// <summary>The neighbouring municipalities' residents, summed.</summary>
        public static long NeighboursPopulation(INeighbourOutlooks neighbours)
        {
            long sum = 0;
            if (neighbours == null) return 0;
            for (int i = 0; i < neighbours.Count; i++)
            {
                sum += Math.Max(0, neighbours.Get(i).Population);
            }

            return sum;
        }

        /// <summary>
        /// Students from outside at each open higher-education building of the
        /// assignment: the room left after the city's own students (capacity
        /// times staffing, less the load), filled by <paramref name="applicants"/>
        /// building by building in id order. Buildings with none are left out.
        /// </summary>
        public static Dictionary<int, int> OutsideStudents(ServiceCoverageMap map, int applicants)
        {
            var result = new Dictionary<int, int>();
            if (map == null || applicants <= 0) return result;
            var spare = new List<(int id, int room)>();
            foreach (ServicePoint p in map.Points)
            {
                ServiceType t = map.Registry.Find(p.TypeKey);
                if (!p.Open || t == null || t.Demand != ServiceDemand.Students) continue;
                long room = EconomyMath.MulDiv(t.Capacity, Math.Max(0, Math.Min(EconomyMath.BasisPoints, p.StaffingBp)), EconomyMath.BasisPoints);
                int left = (int)Math.Max(0L, room - map.Load(p.Id));
                if (left > 0) spare.Add((p.Id, left));
            }

            spare.Sort((a, b) => a.id.CompareTo(b.id));
            int remaining = applicants;
            foreach ((int id, int room) in spare)
            {
                if (remaining <= 0) break;
                int take = Math.Min(room, remaining);
                result[id] = take;
                remaining -= take;
            }

            return result;
        }

        /// <summary>Students from outside at one building (see <see cref="OutsideStudents(ServiceCoverageMap, int)"/>); 0 if none.</summary>
        public static int OutsideStudentsAt(ServiceCoverageMap map, int applicants, int buildingId) =>
            OutsideStudents(map, applicants).TryGetValue(buildingId, out int n) ? n : 0;
    }
}
