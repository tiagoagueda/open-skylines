using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Utilities;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// When the networks are solved, kept so a loaded game solves exactly when the
    /// game that was saved would have (issue #373: a machine joining a multiplayer
    /// game loads it, and must go on as the machine it joined).
    ///
    /// <para>The utility system solves every <see cref="SolveIntervalMs"/> of
    /// calendar time, and at once when the networks, the roads, the consumers or
    /// the traction load change. A solve moves things on by the time since the
    /// last (reservoirs, rivers, groundwater, stored power), so an extra solve
    /// changes the game. Before this, a loaded game always solved on its first
    /// tick, as if ten minutes had passed, because the schedule and the change
    /// marks lived only in memory. Now:</para>
    ///
    /// <list type="bullet">
    /// <item>the last and next solve times, the versions and consumers the last
    /// solve saw, and its weather are saved (<see cref="UtilitySolveSaveSection"/>);</item>
    /// <item>consumers count as changed when who they are changed (each one's
    /// persistent id and components, <see cref="ConsumerSignature"/>), not when
    /// the ECS order version moves, which starts afresh after a load;</item>
    /// <item>a loaded game's first tick puts the last solve's results back (the
    /// services each consumer gets are derived, not saved) by solving again as
    /// of the last solve's time and weather, moving nothing on; then it solves
    /// when the saved game would have.</item>
    /// </list>
    /// </summary>
    public partial class UtilitySystem
    {
        /// <summary>The saved schedule, waiting for the first tick of a loaded game.</summary>
        sealed class SavedSchedule
        {
            public long LastSolveMs, NextSolveMs;
            public uint Version, RoadVersion;
            public ulong SolvedSignature;
            public bool TractionDirty, PowerOutage, WaterOutage;
            public bool HasWeather;
            public WeatherSample Weather;
            public int Solar;
            public List<(ulong facility, long flow)> PlantFlow;
            /// <summary>The drainage and intake alarms (<see cref="DrainageAlarms"/>), or -1 in a version 1 save, which had none.</summary>
            public int Alarms = -1;
        }

        SavedSchedule m_Resume;
        int m_ConsumerOrder = -1;
        ulong m_ConsumerSignature;
        ulong m_SolvedSignature = ulong.MaxValue;
        bool m_ResultsOnly;
        bool m_HasLastWeather;
        WeatherSample m_LastWeather;
        int m_LastSolar;
        readonly Dictionary<ComponentType, ulong> m_TypeHashes = new Dictionary<ComponentType, ulong>();

        /// <summary>Works the consumers' signature out again when the ECS says their chunks changed.</summary>
        void NoteConsumers()
        {
            int order = m_Consumers.GetCombinedComponentOrderVersion(false);
            if (order == m_ConsumerOrder)
            {
                return;
            }

            m_ConsumerOrder = order;
            m_ConsumerSignature = ConsumerSignature();
        }

        /// <summary>
        /// Who the consumers are: for each, its persistent id and the stable hashes of its
        /// components, summed so the order the ECS lists them in does not count. The same on
        /// every machine with the same consumers, after a load too.
        /// </summary>
        ulong ConsumerSignature()
        {
            EntityManager em = EntityManager;
            ulong sum = 0;
            ulong count = 0;
            using NativeArray<Entity> consumers = m_Consumers.ToEntityArray(Allocator.Temp);
            foreach (Entity e in consumers)
            {
                ulong kinds = 14695981039346656037UL;
                using (NativeArray<ComponentType> types = em.GetComponentTypes(e, Allocator.Temp))
                {
                    ulong typeSum = 0;
                    foreach (ComponentType t in types)
                    {
                        if (!m_TypeHashes.TryGetValue(t, out ulong h))
                        {
                            h = TypeManager.GetTypeInfo(t.TypeIndex).StableTypeHash;
                            m_TypeHashes[t] = h;
                        }

                        typeSum += Mix(h);
                    }

                    kinds = (kinds ^ typeSum) * 1099511628211UL;
                }

                ulong id = em.HasComponent<PersistentId>(e) ? em.GetComponentData<PersistentId>(e).Value : 0UL;
                sum += Mix(kinds ^ (id * 0x9E3779B97F4A7C15UL));
                count++;
            }

            return sum ^ Mix(count);
        }

        static ulong Mix(ulong x)
        {
            x ^= x >> 33;
            x *= 0xff51afd7ed558ccdUL;
            x ^= x >> 33;
            x *= 0xc4ceb9fe1a85ec53UL;
            x ^= x >> 33;
            return x;
        }

        /// <summary>The first tick of a loaded game: the last solve's results back, then the saved schedule.</summary>
        void ResumeSchedule(SimClock clock, Entity networks)
        {
            SavedSchedule s = m_Resume;
            m_Resume = null;
            m_PowerOutage = s.PowerOutage;
            m_WaterOutage = s.WaterOutage;
            // The alarms as the saved game left them (issue #535), so the repeat below posts nothing it did not.
            DrainageAlarms = s.Alarms < 0 ? 0 : s.Alarms;
            m_PlantFlow.Clear();
            if (s.PlantFlow != null)
            {
                var byId = new Dictionary<ulong, Entity>();
                using (NativeArray<Entity> facilities = m_Facilities.ToEntityArray(Allocator.Temp))
                {
                    foreach (Entity f in facilities)
                    {
                        ulong id = PersistentIds.Of(EntityManager, f);
                        if (id != 0) byId[id] = f;
                    }
                }

                foreach ((ulong facility, long flow) in s.PlantFlow)
                {
                    if (byId.TryGetValue(facility, out Entity f)) m_PlantFlow[f] = flow;
                }
            }

            if (s.HasWeather)
            {
                m_LastWeather = s.Weather;
                m_LastSolar = s.Solar;
                m_HasLastWeather = true;
            }

            m_LastSolveMs = s.LastSolveMs;
            m_NextSolveMs = s.NextSolveMs;
            if (s.LastSolveMs != long.MinValue)
            {
                // The services each consumer gets are derived: put the last solve's back, as of its time and weather.
                CompleteDependency();
                Dictionary<Entity, long> flows = new Dictionary<Entity, long>(m_PlantFlow);
                SimClock at = clock;
                at.CalendarMs = s.LastSolveMs;
                m_ResultsOnly = true;
                // A version 1 save has no alarms: the repeat takes them up from the last solve's outcome, posting nothing.
                m_QuietAlarms = s.Alarms < 0;
                try
                {
                    Solve(at, networks);
                }
                finally
                {
                    m_ResultsOnly = false;
                    m_QuietAlarms = false;
                }

                if (s.Alarms >= 0) DrainageAlarms = s.Alarms;

                // The plants' flows the next solve starts from are the saved game's, not this repeat's.
                m_PlantFlow.Clear();
                foreach (KeyValuePair<Entity, long> kv in flows) m_PlantFlow[kv.Key] = kv.Value;
                m_PowerOutage = s.PowerOutage;
                m_WaterOutage = s.WaterOutage;

                // What the repeat added to the consumers, the saved game's last solve had added too.
                m_ConsumerOrder = -1;
                NoteConsumers();
            }

            m_Version = s.Version;
            m_RoadVersion = s.RoadVersion;
            m_SolvedSignature = s.SolvedSignature;
            m_TractionVersion = s.TractionDirty ? uint.MaxValue : TractionPower.Version;
        }

        /// <summary>Back to a new game's schedule: the first tick solves (a save without the schedule, or before reading one).</summary>
        internal void ForgetSchedule()
        {
            m_Resume = null;
            m_Version = uint.MaxValue;
            m_RoadVersion = uint.MaxValue;
            m_TractionVersion = uint.MaxValue;
            m_ConsumerOrder = -1;
            m_SolvedSignature = ulong.MaxValue;
            m_NextSolveMs = long.MinValue;
            m_LastSolveMs = long.MinValue;
            m_HasLastWeather = false;
            m_PowerOutage = false;
            m_WaterOutage = false;
            DrainageAlarms = 0;
            m_QuietAlarms = false;
            m_PlantFlow.Clear();
        }

        /// <summary>Writes the schedule (<see cref="UtilitySolveSaveSection"/>, version 2).</summary>
        internal void WriteSchedule(BinaryWriter w)
        {
            EntityManager em = EntityManager;
            if (m_Resume != null)
            {
                // Loaded and not yet ticked: the schedule as it was read.
                WriteSaved(w, m_Resume);
                return;
            }

            w.Write(m_LastSolveMs);
            w.Write(m_NextSolveMs);
            w.Write(m_Version);
            w.Write(m_RoadVersion);
            w.Write(m_SolvedSignature);
            w.Write(TractionPower.Version != m_TractionVersion);
            w.Write(m_PowerOutage);
            w.Write(m_WaterOutage);
            w.Write(m_HasLastWeather);
            if (m_HasLastWeather)
            {
                w.Write(m_LastWeather.TemperatureDeci);
                w.Write(m_LastWeather.CloudPermille);
                w.Write(m_LastWeather.RainDeciMmPerHour);
                w.Write(m_LastWeather.RunoffDeciMmPerHour);
                w.Write(m_LastSolar);
            }

            // The plants' last flows, by persistent id, in id order.
            var flows = new List<(ulong, long)>();
            foreach (KeyValuePair<Entity, long> kv in m_PlantFlow)
            {
                ulong id = PersistentIds.Of(em, kv.Key);
                if (id != 0) flows.Add((id, kv.Value));
            }

            flows.Sort((a, b) => a.Item1.CompareTo(b.Item1));
            w.Write(flows.Count);
            foreach ((ulong id, long flow) in flows)
            {
                w.Write(id);
                w.Write(flow);
            }

            // Version 2 (issue #535): the drainage and intake alarms.
            w.Write((byte)DrainageAlarms);
        }

        static void WriteSaved(BinaryWriter w, SavedSchedule s)
        {
            w.Write(s.LastSolveMs);
            w.Write(s.NextSolveMs);
            w.Write(s.Version);
            w.Write(s.RoadVersion);
            w.Write(s.SolvedSignature);
            w.Write(s.TractionDirty);
            w.Write(s.PowerOutage);
            w.Write(s.WaterOutage);
            w.Write(s.HasWeather);
            if (s.HasWeather)
            {
                w.Write(s.Weather.TemperatureDeci);
                w.Write(s.Weather.CloudPermille);
                w.Write(s.Weather.RainDeciMmPerHour);
                w.Write(s.Weather.RunoffDeciMmPerHour);
                w.Write(s.Solar);
            }

            List<(ulong facility, long flow)> flows = s.PlantFlow ?? new List<(ulong, long)>();
            w.Write(flows.Count);
            foreach ((ulong id, long flow) in flows)
            {
                w.Write(id);
                w.Write(flow);
            }

            // Not known (read from a version 1 save) stays not known.
            w.Write(s.Alarms < 0 ? UnknownAlarms : (byte)s.Alarms);
        }

        /// <summary>The alarms byte of a schedule whose alarms are not known (read from a version 1 save and not yet ticked).</summary>
        const byte UnknownAlarms = 0xFF;

        /// <summary>Reads what <see cref="WriteSchedule"/> wrote (<paramref name="version"/> 1 has no alarms); the first tick takes it up.</summary>
        internal void ReadSchedule(BinaryReader r, int version)
        {
            ForgetSchedule();
            var s = new SavedSchedule
            {
                LastSolveMs = r.ReadInt64(),
                NextSolveMs = r.ReadInt64(),
                Version = r.ReadUInt32(),
                RoadVersion = r.ReadUInt32(),
                SolvedSignature = r.ReadUInt64(),
                TractionDirty = r.ReadBoolean(),
                PowerOutage = r.ReadBoolean(),
                WaterOutage = r.ReadBoolean(),
                HasWeather = r.ReadBoolean(),
            };
            if (s.HasWeather)
            {
                int temperature = r.ReadInt32(), cloud = r.ReadInt32(), rain = r.ReadInt32(), runoff = r.ReadInt32();
                s.Weather = new WeatherSample(temperature, cloud, rain, runoff);
                s.Solar = r.ReadInt32();
            }

            int count = r.ReadInt32();
            if (count < 0 || count > 1_000_000)
            {
                throw new InvalidDataException("The utility schedule's plant flows are damaged.");
            }

            s.PlantFlow = new List<(ulong, long)>(count);
            for (int i = 0; i < count; i++)
            {
                s.PlantFlow.Add((r.ReadUInt64(), r.ReadInt64()));
            }

            if (version >= 2)
            {
                byte alarms = r.ReadByte();
                s.Alarms = alarms == UnknownAlarms ? -1 : alarms & 63;
            }

            m_Resume = s;
        }
    }

    /// <summary>
    /// The utility networks' solve schedule (<see cref="UtilitySystem"/>, UtilitySystem.Schedule.cs):
    /// whether there is a utility system, then the last and next solve times, the network and road
    /// versions and the consumers' signature the last solve saw, whether the traction load changed
    /// since, the outage flags, the last solve's weather and the plants' last flows by persistent id;
    /// from version 2 (issue #535) the drainage and intake alarms (a byte of bits, 0xFF: not known),
    /// then, after the schedule, when the "Buildings never connected" warning was last posted
    /// (<see cref="UnconnectedBuildingSystem.LastWarnMs"/>: a bool, then the calendar ms).
    /// Version 2, Order 151 (after the networks and the facilities it names). A save without it
    /// solves on the first tick, as before; a version 1 save takes its alarms up from the repeat of
    /// the last solve, posting nothing, and may warn of unconnected buildings at once.
    /// </summary>
    [SaveSection]
    public sealed class UtilitySolveSaveSection : SaveSection
    {
        public override string Id => "utilities.solve";
        public override int Version => 2;
        public override int Order => 151;

        public override void Write(SaveWriter w)
        {
            UtilitySystem system = w.EntityManager.World?.GetExistingSystemManaged<UtilitySystem>();
            w.Out.Write(system != null);
            system?.WriteSchedule(w.Out);
            long? lastWarn = w.EntityManager.World?.GetExistingSystemManaged<UnconnectedBuildingSystem>()?.LastWarnMs;
            w.Out.Write(lastWarn.HasValue);
            if (lastWarn.HasValue) w.Out.Write(lastWarn.Value);
        }

        public override void Read(SaveReader r)
        {
            UtilitySystem system = r.EntityManager.World?.GetExistingSystemManaged<UtilitySystem>();
            if (!r.In.ReadBoolean())
            {
                system?.ForgetSchedule();
                ReadLastWarn(r);
                return;
            }

            if (system != null)
            {
                system.ReadSchedule(r.In, r.Version);
                ReadLastWarn(r);
            }
            else
            {
                // No utility system in this world (a tool, a test): the bytes are left unread on purpose.
                r.In.BaseStream.Position = r.In.BaseStream.Length;
                SetLastWarn(r, null);
            }
        }

        static void ReadLastWarn(SaveReader r)
        {
            long? last = null;
            if (r.Version >= 2 && r.In.ReadBoolean()) last = r.In.ReadInt64();
            SetLastWarn(r, last);
        }

        static void SetLastWarn(SaveReader r, long? last)
        {
            UnconnectedBuildingSystem unconnected = r.EntityManager.World?.GetExistingSystemManaged<UnconnectedBuildingSystem>();
            if (unconnected != null) unconnected.LastWarnMs = last;
        }

        public override void ReadMissing(SaveReader r)
        {
            r.EntityManager.World?.GetExistingSystemManaged<UtilitySystem>()?.ForgetSchedule();
            SetLastWarn(r, null);
        }
    }
}
