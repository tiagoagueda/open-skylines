using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using Unity.Entities;

namespace OpenSkylines.Simulation.Services
{
    /// <summary>
    /// Runs the police (issue #285, docs/design/SERVICES.md "Police") once per
    /// movement-clock tick, after the service vehicles
    /// (<see cref="ServiceDispatchSystem"/>):
    /// <list type="bullet">
    /// <item>each new game hour, draws the hour's incidents from the crime
    /// layer (#287) and calls patrol cars to them as emergencies;</item>
    /// <item>every <see cref="PoliceRules.PatrolRoundSeconds"/>, sends spare
    /// cars to patrol the worst streets near their stations;</item>
    /// <item>files the arrests made since the last update with the courts
    /// (<see cref="JusticeStore.FileCases"/>, #286);</item>
    /// <item>each new game day, lets the police presence fade.</item>
    /// </list>
    /// Saved by <see cref="PoliceSaveSection"/>.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(ServiceDispatchSystem))]
    public sealed partial class PoliceSystem : SystemBase
    {
        ServiceDispatcher m_Dispatcher;
        int m_PendingArrests;

        /// <summary>The world's police: incidents, totals, arrests (subscribe to <see cref="PoliceDepartment.Arrested"/>).</summary>
        public PoliceDepartment Department { get; } = new PoliceDepartment();

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            Department.Arrested += _ => m_PendingArrests++;
            m_Dispatcher = World.GetOrCreateSystemManaged<ServiceDispatchSystem>().Dispatcher;
            Department.Attach(m_Dispatcher);
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            ServiceDispatcher dispatcher = Dispatcher();
            Department.Seed = clock.WorldSeed;
            FileArrests();
            if (dispatcher == null) return;

            NumberLayerSet layers = MapSession.HasMap ? MapSession.Current.NumberLayers : null;
            Department.Presence = layers?.Get(PoliceRules.PresenceLayer);
            long hour = GameCalendar.FloorDiv(clock.CalendarMs, GameCalendar.MsPerHour);
            ulong roundTicks = (ulong)PoliceRules.PatrolRoundSeconds * SimConstants.TicksPerSecond;
            bool newHour = hour != Department.LastHour;
            bool patrolRound = clock.Tick % roundTicks == 0;
            if (newHour || patrolRound)
            {
                List<ServicePoint> points = ServiceBuildings.Points(EntityManager);
                bool police = HasPolice(points);
                if (police && layers != null && Department.Presence == null)
                {
                    Department.Presence = layers.GetOrCreateMetres(PoliceRules.PresenceLayer, NumberLayerKind.Saved, PoliceRules.PresenceCellMetres, 0f, 0f, 100f, 0.5f);
                }

                NumberLayer crime = police ? layers?.Get(PoliceRules.CrimeLayer) : null;
                if (newHour) Department.RollIncidents(dispatcher, crime, hour, clock.Tick);
                if (police && patrolRound) Department.PlanPatrols(dispatcher, points, crime, (long)(clock.Tick / roundTicks), clock.Tick);
            }

            if (clock.StartedNewDay) Department.FadePresence();
        }

        /// <summary>
        /// Whether the city has any police building with cars (open or not):
        /// without one there are no incidents to answer, so none are drawn
        /// (crime still counts its recorded crimes itself).
        /// </summary>
        static bool HasPolice(List<ServicePoint> points)
        {
            ServiceRegistry registry = ServiceRegistry.Current;
            foreach (ServicePoint p in points)
            {
                ServiceType t = registry.Find(p.TypeKey);
                if (t?.Vehicles != null && t.Vehicles.Count > 0 && t.CategoryId == PoliceRules.Category) return true;
            }

            return false;
        }

        ServiceDispatcher Dispatcher()
        {
            ServiceDispatcher d = ServiceDispatchSystem.Of(World);
            if (d != m_Dispatcher && d != null) Department.Attach(d);
            m_Dispatcher = d;
            return d;
        }

        void FileArrests()
        {
            if (m_PendingArrests <= 0) return;
            JusticeStore.FileCases(EntityManager, m_PendingArrests);
            m_PendingArrests = 0;
        }

        /// <summary>The police of a world, or null when it has no such system.</summary>
        public static PoliceDepartment Of(World world) => world == null || !world.IsCreated ? null : world.GetExistingSystemManaged<PoliceSystem>()?.Department;

        /// <summary>Arrests not yet filed with the courts (saved, so a game saved mid-tick loses none).</summary>
        internal int PendingArrests
        {
            get => m_PendingArrests;
            set => m_PendingArrests = value;
        }

        /// <summary>Hands the handlers to the dispatcher again (after a load replaced its state; handlers are kept, but a new dispatcher needs them).</summary>
        internal void Reattach()
        {
            m_Dispatcher = null;
            Dispatcher();
        }
    }

    /// <summary>
    /// The police in saved games (<see cref="PoliceDepartment.Write"/>): the
    /// totals, the last hour drawn and the incidents not yet over, with the
    /// arrests not yet filed. Read after the service vehicles
    /// (<see cref="ServiceDispatchSaveSection"/>, 545), whose jobs answer the
    /// incidents; incidents whose job is gone are counted unanswered. The
    /// presence layer is a saved number layer (<c>core.number-layers</c>).
    /// A save without it had no police.
    /// </summary>
    [SaveSection]
    public sealed class PoliceSaveSection : SaveSection
    {
        public override string Id => "services.police";
        public override int Version => PoliceDepartment.SaveVersion;

        /// <summary>Right after the service vehicles (545).</summary>
        public override int Order => 546;

        public override void Write(SaveWriter w)
        {
            PoliceSystem system = w.EntityManager.World.GetExistingSystemManaged<PoliceSystem>();
            w.Out.Write(system != null);
            if (system == null) return;
            w.Out.Write(system.PendingArrests);
            system.Department.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            PoliceSystem system = r.EntityManager.World.GetExistingSystemManaged<PoliceSystem>();
            if (!r.In.ReadBoolean())
            {
                Reset(r, system);
                return;
            }

            int pending = r.In.ReadInt32();
            if (system == null)
            {
                new PoliceDepartment().Read(r.In, r.Version); // skip it
                return;
            }

            system.PendingArrests = pending;
            system.Department.Read(r.In, r.Version);
            Reconcile(r, system);
        }

        public override void ReadMissing(SaveReader r) => Reset(r, r.EntityManager.World.GetExistingSystemManaged<PoliceSystem>());

        static void Reset(SaveReader r, PoliceSystem system)
        {
            if (system == null) return;
            system.PendingArrests = 0;
            system.Department.Clear();
            Reconcile(r, system);
        }

        static void Reconcile(SaveReader r, PoliceSystem system)
        {
            system.Reattach();
            ServiceDispatcher dispatcher = ServiceDispatchSystem.Of(r.EntityManager.World);
            if (dispatcher != null) system.Department.Reconcile(dispatcher);
        }
    }
}
