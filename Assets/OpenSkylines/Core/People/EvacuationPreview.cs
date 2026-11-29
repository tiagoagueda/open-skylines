using System.Collections.Generic;

namespace OpenSkylines.Core.People
{
    /// <summary>
    /// What ordering a drawn circle evacuated would move (issue #615), shown
    /// while it is drawn: who lives in it, how many are likely to leave, and
    /// the shelter places left outside it. An estimate of
    /// <see cref="EvacuationLedger.Step"/>'s work. Pure.
    /// </summary>
    public struct EvacuationPreview
    {
        /// <summary>Households living in the circle and under no order yet, and their people.</summary>
        public int Households, People;

        /// <summary>People living in the circle who are already under an order in force.</summary>
        public int AlreadyOrdered;

        /// <summary>Of <see cref="People"/>, about how many leave (<see cref="EvacuationLedger.ComplianceBp"/>).</summary>
        public int ExpectedToLeave;

        /// <summary>Open shelters out of danger with the circle ordered, and their places not yet taken.</summary>
        public int Shelters, FreePlaces;

        /// <summary>Open shelters the circle (or an order in force) takes in: nobody is sent to them.</summary>
        public int SheltersInDanger;

        /// <summary>Places of a shelter not yet taken.</summary>
        public static int Free(in ShelterPlace shelter, EvacuationLedger ledger)
        {
            int taken = ledger?.PeopleIn(shelter.Id) ?? 0;
            return shelter.Places > taken ? shelter.Places - taken : 0;
        }

        /// <summary>Whether people are sent to a shelter: it lies outside every order in force and outside the drawn circle.</summary>
        public static bool Usable(in ShelterPlace shelter, EvacuationLedger ledger, in EvacuationCircle? drawn) =>
            !(drawn.HasValue && drawn.Value.Contains(shelter.X, shelter.Z)) && !(ledger?.InZone(shelter.X, shelter.Z) ?? false);

        public static EvacuationPreview Of(IReadOnlyList<EvacuationHome> homes, IReadOnlyList<ShelterPlace> shelters, EvacuationLedger ledger, in EvacuationCircle circle)
        {
            var preview = new EvacuationPreview();
            if (homes != null)
            {
                foreach (EvacuationHome home in homes)
                {
                    if (!circle.Contains(home.X, home.Z)) continue;
                    if (ledger?.InZone(home.X, home.Z) ?? false)
                    {
                        preview.AlreadyOrdered += home.People;
                    }
                    else
                    {
                        preview.Households++;
                        preview.People += home.People;
                    }
                }
            }

            preview.ExpectedToLeave = (int)((long)preview.People * EvacuationLedger.ComplianceBp / 10_000);
            if (shelters == null) return preview;
            foreach (ShelterPlace shelter in shelters)
            {
                if (Usable(shelter, ledger, circle))
                {
                    preview.Shelters++;
                    preview.FreePlaces += Free(shelter, ledger);
                }
                else
                {
                    preview.SheltersInDanger++;
                }
            }

            return preview;
        }
    }
}
