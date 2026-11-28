using OpenSkylines.Core.Saving;

namespace OpenSkylines.Simulation.People
{
    /// <summary>
    /// The road metres each household's car trips drove so far this month
    /// (issue #575, <see cref="Core.Transport.CarMileage"/>), for the car bill
    /// the month's household step charges. Read after the trips in traffic
    /// (540), whose reading starts their store afresh. A save without this
    /// section counted nothing yet: the month's bill then has only the
    /// kilometres driven after the load.
    /// </summary>
    [SaveSection]
    public sealed class CarMileageSaveSection : SaveSection
    {
        public override string Id => "people.car-mileage";
        public override int Version => 1;

        /// <summary>After the trips in traffic (540).</summary>
        public override int Order => 545;

        public override void Write(SaveWriter w)
        {
            HouseholdTraffic trips = HouseholdTrafficSystem.Of(w.EntityManager.World);
            w.Out.Write(trips != null);
            trips?.Mileage.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            HouseholdTraffic trips = HouseholdTrafficSystem.Of(r.EntityManager.World);
            if (!r.In.ReadBoolean())
            {
                trips?.Mileage.Clear();
                return;
            }

            var mileage = trips?.Mileage ?? new Core.Transport.CarMileage();
            mileage.Read(r.In);
        }

        public override void ReadMissing(SaveReader r) => HouseholdTrafficSystem.Of(r.EntityManager.World)?.Mileage.Clear();
    }
}
