using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// Finds buildings never connected to a network the city has: after each
    /// utility solve it records which of the electricity grid, the water mains
    /// and the sewers reach each finished building (<see cref="UtilityHookup"/>);
    /// one none of them has ever reached, half a day after it was finished,
    /// is never connected (a cut or a dry main later is an outage instead). A
    /// network counts once it reaches any building, so a town on wells and
    /// cesspits is not nagged. The player hears of them in one warning a day at
    /// most, each building once, with a place to jump to; the "Never connected"
    /// map mode shows them all.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(UtilitySystem))]
    public sealed partial class UnconnectedBuildingSystem : SystemBase
    {
        /// <summary>Networks some building is on at the last solve: only these are expected of the rest.</summary>
        public static HookupNetworks Applicable { get; private set; }

        /// <summary>Buildings never connected to at least one applicable network, and to each, at the last solve.</summary>
        public static int Count { get; private set; }
        public static int NoPower { get; private set; }
        public static int NoWater { get; private set; }
        public static int NoSewer { get; private set; }

        EntityQuery m_Buildings, m_Clock;
        uint m_Revision = uint.MaxValue;
        long? m_LastWarnMs;

        /// <summary>
        /// When the last "Buildings never connected" warning was posted (null: none yet), which keeps them a day
        /// apart. Saved with the utility schedule (<see cref="UtilitySolveSaveSection"/>, issue #535), so a load
        /// does not warn again at once.
        /// </summary>
        public long? LastWarnMs
        {
            get => m_LastWarnMs;
            set => m_LastWarnMs = value;
        }

        protected override void OnCreate()
        {
            m_Clock = GetEntityQuery(ComponentType.ReadOnly<SimClock>());
            m_Buildings = GetEntityQuery(ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<UtilityConsumer>(),
                ComponentType.ReadOnly<UtilityService>(), ComponentType.ReadWrite<UtilityHookup>());
            RequireForUpdate(m_Clock);
        }

        protected override void OnUpdate()
        {
            if (UtilityStatus.Revision == m_Revision)
            {
                return;
            }

            m_Revision = UtilityStatus.Revision;
            Check(m_Clock.GetSingleton<SimClock>().CalendarMs);
        }

        /// <summary>For tests and the console: look again now, as after a solve.</summary>
        public void CheckNow() => Check(m_Clock.GetSingleton<SimClock>().CalendarMs);

        void Check(long now)
        {
            using NativeArray<Entity> entities = m_Buildings.ToEntityArray(Allocator.Temp);
            using NativeArray<UtilityService> services = m_Buildings.ToComponentDataArray<UtilityService>(Allocator.Temp);
            using NativeArray<UtilityConsumer> consumers = m_Buildings.ToComponentDataArray<UtilityConsumer>(Allocator.Temp);
            // Not a using declaration: its elements are written back below, which C# refuses for a using variable.
            NativeArray<UtilityHookup> hookups = m_Buildings.ToComponentDataArray<UtilityHookup>(Allocator.Temp);
            try
            {
                Check(now, entities, services, consumers, hookups);
            }
            finally
            {
                hookups.Dispose();
            }
        }

        void Check(long now, NativeArray<Entity> entities, NativeArray<UtilityService> services,
            NativeArray<UtilityConsumer> consumers, NativeArray<UtilityHookup> hookups)
        {

            // What reaches each building now, and which networks the city has at all.
            var reached = new HookupNetworks[entities.Length];
            HookupNetworks applicable = HookupNetworks.None;
            for (int i = 0; i < entities.Length; i++)
            {
                reached[i] = Hookup.Reached(services[i].Power, services[i].Water, services[i].Sewage);
                applicable |= reached[i];
            }

            int count = 0, noPower = 0, noWater = 0, noSewer = 0, unreported = 0;
            int newPower = 0, newWater = 0, newSewer = 0;
            float3? first = null;
            for (int i = 0; i < entities.Length; i++)
            {
                UtilityHookup h = hookups[i];
                h.State.Observe(reached[i], now);
                h.Missing = h.State.NeverConnected(applicable, now);
                if (h.Missing != HookupNetworks.None)
                {
                    count++;
                    if ((h.Missing & HookupNetworks.Power) != 0) noPower++;
                    if ((h.Missing & HookupNetworks.Water) != 0) noWater++;
                    if ((h.Missing & HookupNetworks.Sewage) != 0) noSewer++;
                }

                HookupNetworks fresh = h.State.Unreported(applicable, now);
                if (fresh != HookupNetworks.None)
                {
                    unreported++;
                    first ??= consumers[i].Position;
                }

                hookups[i] = h;
            }

            // One warning for all the buildings found since the last, a day apart at most; each building is reported once.
            if (Hookup.MayWarn(unreported, m_LastWarnMs, now))
            {
                for (int i = 0; i < entities.Length; i++)
                {
                    UtilityHookup h = hookups[i];
                    HookupNetworks fresh = h.State.Unreported(applicable, now);
                    if (fresh == HookupNetworks.None)
                    {
                        continue;
                    }

                    if ((fresh & HookupNetworks.Power) != 0) newPower++;
                    if ((fresh & HookupNetworks.Water) != 0) newWater++;
                    if ((fresh & HookupNetworks.Sewage) != 0) newSewer++;
                    h.State.Warned |= fresh;
                    hookups[i] = h;
                }

                m_LastWarnMs = now;
                NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Warning, Translations.T("Buildings never connected"),
                    Translations.T("{0} buildings have never been connected: {1} to electricity, {2} to water, {3} to the sewers. Lay the networks along their streets; the Never connected map mode shows them.",
                        unreported, newPower, newWater, newSewer),
                    first);
            }

            for (int i = 0; i < entities.Length; i++)
            {
                EntityManager.SetComponentData(entities[i], hookups[i]);
            }

            Applicable = applicable;
            Count = count;
            NoPower = noPower;
            NoWater = noWater;
            NoSewer = noSewer;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Applicable = HookupNetworks.None;
            Count = NoPower = NoWater = NoSewer = 0;
        }
    }
}
