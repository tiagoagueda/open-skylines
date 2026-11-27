using System.Collections.Generic;

namespace OpenSkylines.Core.Economy
{
    /// <summary>One in-commuter as the people model needs them to travel (issue #212).</summary>
    public struct InCommuterPlace
    {
        /// <summary>The economy's id for them (negative: in-commuters have no person in the people model).</summary>
        public long PersonId;

        public int FirmId;

        /// <summary>Where they work.</summary>
        public MapPoint Work;

        /// <summary>Minute of the day their shift starts (<see cref="Firm.ShiftStartMinute"/>).</summary>
        public int ShiftStartMinute;

        /// <summary>The external link they come in by (<see cref="ExternalLink"/>; the nearest of their region's that carries commuters), -1 for none.</summary>
        public int LinkId;
        public TransportMode LinkMode;
        public MapPoint LinkPosition;
    }

    /// <summary>
    /// The in-commuters (issue #212): every worker of an active firm who lives
    /// outside the city, with where they work, when their shift starts and the
    /// link they come in by, so the people model can send them through the
    /// streets. Firms and their workers in order, so it is the same in a loaded game.
    /// </summary>
    public sealed partial class EconomyWorld
    {
        /// <summary>Adds every in-commuter to <paramref name="into"/>, firms in order and each firm's workers in order.</summary>
        public void InCommuterPlaces(List<InCommuterPlace> into)
        {
            foreach (Firm f in m_Firms)
            {
                if (f == null || f.State != FirmState.Active) continue;
                foreach (Employee e in f.Employees)
                {
                    if (e.HouseholdId >= 0) continue;
                    ExternalLink l = e.RegionId >= 0 ? CommuterLink(e.RegionId, f.Position) : null;
                    into.Add(new InCommuterPlace
                    {
                        PersonId = e.PersonId,
                        FirmId = f.Id,
                        Work = f.Position,
                        ShiftStartMinute = f.ShiftStartMinute(e.PersonId),
                        LinkId = l?.Id ?? -1,
                        LinkMode = l?.View.Mode ?? TransportMode.Road,
                        LinkPosition = l?.View.Position ?? default,
                    });
                }
            }
        }
    }
}
