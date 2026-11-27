using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation;
using OpenSkylines.Simulation.Traffic;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// A player action kept for the before and after replay: a private copy of
    /// the command, with every <see cref="Entity"/> it names (fields of type
    /// Entity, Entity[] or List&lt;Entity&gt;) written down as the entity's
    /// <see cref="PersistentId"/>, so the copy can be pointed at the same
    /// things in another world restored from a snapshot.
    /// </summary>
    public sealed class ReplayAction
    {
        static readonly MethodInfo s_Clone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);

        public readonly ulong Tick;
        public readonly int Issuer;
        readonly ISimCommand m_Template;
        readonly List<(FieldInfo field, int index, ulong id)> m_Entities;

        ReplayAction(ulong tick, int issuer, ISimCommand template, List<(FieldInfo, int, ulong)> entities)
        {
            Tick = tick;
            Issuer = issuer;
            m_Template = template;
            m_Entities = entities;
        }

        public Type CommandType => m_Template.GetType();

        /// <summary>
        /// Keeps an applied command. Returns null when it names an entity that
        /// has no id in <paramref name="ids"/> (made after the snapshot): such
        /// an action cannot be pointed at anything in the replay.
        /// </summary>
        public static ReplayAction From(CommandQueue.Entry entry, IReadOnlyDictionary<Entity, ulong> ids)
        {
            var entities = new List<(FieldInfo, int, ulong)>();
            foreach (FieldInfo field in EntityFields(entry.Command.GetType()))
            {
                object value = field.GetValue(entry.Command);
                if (value is Entity e)
                {
                    if (!Resolve(e, ids, out ulong id)) return null;
                    entities.Add((field, -1, id));
                }
                else if (value is IList<Entity> list)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (!Resolve(list[i], ids, out ulong id)) return null;
                        entities.Add((field, i, id));
                    }
                }
            }

            return new ReplayAction(entry.Tick, entry.Issuer, (ISimCommand)s_Clone.Invoke(entry.Command, null), entities);
        }

        /// <summary>A fresh copy of the command for one replay, its entities those of <paramref name="entities"/>; false when one is missing.</summary>
        public bool TryBuild(IReadOnlyDictionary<ulong, Entity> entities, out ISimCommand command)
        {
            command = (ISimCommand)s_Clone.Invoke(m_Template, null);
            var copied = new HashSet<FieldInfo>();
            foreach ((FieldInfo field, int index, ulong id) in m_Entities)
            {
                Entity target = Entity.Null;
                if (id != 0 && !entities.TryGetValue(id, out target))
                {
                    command = null;
                    return false;
                }

                if (index < 0)
                {
                    field.SetValue(command, target);
                    continue;
                }

                object value = field.GetValue(command);
                if (copied.Add(field))
                {
                    // The template's list is shared by every copy: give this one its own.
                    value = value is Entity[] array ? array.Clone() : new List<Entity>((IEnumerable<Entity>)value);
                    field.SetValue(command, value);
                }

                ((IList<Entity>)value)[index] = target;
            }

            return true;
        }

        static bool Resolve(Entity e, IReadOnlyDictionary<Entity, ulong> ids, out ulong id)
        {
            if (e == Entity.Null)
            {
                id = 0;
                return true;
            }

            return ids.TryGetValue(e, out id);
        }

        static IEnumerable<FieldInfo> EntityFields(Type type)
        {
            for (Type t = type; t != null && t != typeof(object); t = t.BaseType)
            {
                foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (f.FieldType == typeof(Entity) || f.FieldType == typeof(Entity[]) || f.FieldType == typeof(List<Entity>))
                    {
                        yield return f;
                    }
                }
            }
        }

        /// <summary>Every entity with a persistent id in the world, both ways.</summary>
        public static Dictionary<Entity, ulong> IdsOf(EntityManager em)
        {
            var ids = new Dictionary<Entity, ulong>();
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<PersistentId>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<PersistentId> values = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                ids[entities[i]] = values[i].Value;
            }

            return ids;
        }
    }

    /// <summary>
    /// One replay of the before and after comparison (issue #104): a second
    /// world, made of the simulation systems only, restored from a snapshot
    /// (save chunks) and run for a number of ticks, with the player's
    /// <see cref="ReplayAction"/>s applied on the ticks they were first applied
    /// on. The simulation is deterministic, so two replays of the same
    /// snapshot and actions end in the same state; replaying without and with
    /// the actions shows what they changed.
    ///
    /// <para>What it keeps apart from the game: its own entities; the command
    /// queue and history (<see cref="CommandQueue.Isolate"/>); notification
    /// toasts (<see cref="NotificationFeed.Silent"/>). What it does not: the
    /// game's static sessions (economy, markets, politics, notifications'
    /// contents...), which its sections' loads and its systems write. Whoever
    /// runs a replay beside a city must put the city back from its own save
    /// afterwards (the comparison view reopens it, as loading a save does).
    /// Scripted systems (rules, politics, mods' Lua) do not run in a replay,
    /// in either half, so both halves stay comparable.</para>
    ///
    /// <para>Run replays one at a time: the snapshot's static sessions are
    /// loaded when a replay is made, and its ticks then change them, so make
    /// the next replay only when the last one is done.</para>
    /// </summary>
    public sealed class DayReplay : IDisposable
    {
        /// <summary>Assemblies whose systems never run in a replay: scripts and anything drawn.</summary>
        static readonly string[] s_LeftOut = { "OpenSkylines.Scripting", "OpenSkylines.Presentation", "OpenSkylines.UI" };

        World m_World;
        ComponentSystemGroup m_Tick;
        EntityQuery m_Clock;
        readonly ReplayScript<ReplayAction> m_Script = new ReplayScript<ReplayAction>();
        readonly Dictionary<ulong, Entity> m_Entities = new Dictionary<ulong, Entity>();
        readonly List<ReplayAction> m_Due = new List<ReplayAction>();

        public ulong StartTick { get; }
        public ulong EndTick { get; }
        public CityTotals StartTotals { get; }

        /// <summary>Actions that could not be applied: an entity they name is not in the replay.</summary>
        public int Skipped { get; private set; }

        /// <summary>Actions applied so far.</summary>
        public int Applied { get; private set; }

        /// <summary>Warnings from restoring the snapshot.</summary>
        public readonly List<string> Warnings = new List<string>();

        public EntityManager EntityManager => m_World.EntityManager;

        public ulong Tick => m_Clock.TryGetSingleton(out SimClock clock) ? clock.Tick : 0;

        public bool Done => Tick >= EndTick;

        /// <summary>Share of the replay run, 0 to 1.</summary>
        public float Progress => EndTick <= StartTick ? 1f : Math.Min(1f, (Tick - StartTick) / (float)(EndTick - StartTick));

        /// <param name="snapshot">The chunks of a save (<see cref="WorldSaver.Capture"/>).</param>
        /// <param name="actions">Actions to apply, in the order they were applied; those before the snapshot's tick are left out.</param>
        /// <param name="ticks">Ticks to run.</param>
        /// <param name="systems">The systems to run (placed by their UpdateInGroup attributes, under the tick groups, which are added when missing); null for every simulation system (<see cref="SimulationSystems"/>).</param>
        public DayReplay(IReadOnlyList<SaveChunk> snapshot, IEnumerable<ReplayAction> actions, long ticks, IReadOnlyList<Type> systems = null)
        {
            m_World = new World("Before and after replay", WorldFlags.Simulation);
            try
            {
                var types = new List<Type>(systems ?? SimulationSystems());
                foreach (Type group in new[] { typeof(SimulationTickGroup), typeof(SimTickBeginGroup) })
                {
                    if (!types.Contains(group)) types.Add(group);
                }

                DefaultWorldInitialization.AddSystemsToRootLevelSystemGroups(m_World, types);
                m_Tick = m_World.GetExistingSystemManaged<SimulationTickGroup>();
                m_Tick.RateManager = null; // one update, one tick
                m_Clock = m_World.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());

                using (Isolate())
                {
                    WorldSaver.Restore(m_World.EntityManager, snapshot, SaveRegistry.Sections, Warnings);
                }

                foreach (KeyValuePair<Entity, ulong> pair in ReplayAction.IdsOf(m_World.EntityManager))
                {
                    m_Entities[pair.Value] = pair.Key;
                }

                StartTick = Tick;
                EndTick = StartTick + (ulong)Math.Max(0, ticks);
                foreach (ReplayAction a in actions ?? Enumerable.Empty<ReplayAction>())
                {
                    m_Script.Add(a.Tick, a);
                }

                m_Script.SkipBefore(StartTick);
                StartTotals = Totals(m_World);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>
        /// Runs up to <paramref name="maxTicks"/> ticks (fewer at the end);
        /// returns true when the replay has run all its ticks.
        /// </summary>
        public bool Step(int maxTicks)
        {
            using (Isolate())
            {
                for (int i = 0; i < maxTicks && !Done; i++)
                {
                    ulong tick = Tick;
                    m_Due.Clear();
                    m_Script.TakeDue(tick, m_Due);
                    foreach (ReplayAction action in m_Due)
                    {
                        if (action.TryBuild(m_Entities, out ISimCommand command))
                        {
                            CommandQueue.Enqueue(command, action.Issuer);
                            Applied++;
                        }
                        else
                        {
                            Skipped++;
                        }
                    }

                    m_Tick.Update();
                }

                m_World.EntityManager.CompleteAllTrackedJobs();
                m_World.Unmanaged.ResetUpdateAllocator();
            }

            return Done;
        }

        /// <summary>The span's measures so far.</summary>
        public DayMeasures Measures() => BeforeAfter.Measure(StartTotals, Totals(m_World));

        /// <summary>The replay's state hash (<see cref="WorldSaver.StateHash"/>).</summary>
        public ulong StateHash()
        {
            using (Isolate())
            {
                return WorldSaver.StateHash(m_World.EntityManager);
            }
        }

        public void Dispose()
        {
            if (m_World != null && m_World.IsCreated)
            {
                m_World.Dispose();
            }

            m_World = null;
            m_Tick = null;
        }

        /// <summary>
        /// Every system that runs in the game's <see cref="SimulationTickGroup"/>
        /// (and the group itself), minus scripts and anything drawn.
        /// </summary>
        public static List<Type> SimulationSystems()
        {
            var result = new List<Type>();
            foreach (Type t in DefaultWorldInitialization.GetAllSystems(WorldSystemFilterFlags.Default))
            {
                if (s_LeftOut.Contains(t.Assembly.GetName().Name))
                {
                    continue;
                }

                if (t == typeof(SimulationTickGroup) || InTickGroup(t))
                {
                    result.Add(t);
                }
            }

            return result;
        }

        static bool InTickGroup(Type t)
        {
            for (int depth = 0; t != null && depth < 16; depth++)
            {
                var attribute = (UpdateInGroupAttribute)Attribute.GetCustomAttribute(t, typeof(UpdateInGroupAttribute), true);
                if (attribute == null)
                {
                    return false;
                }

                if (attribute.GroupType == typeof(SimulationTickGroup))
                {
                    return true;
                }

                t = attribute.GroupType;
            }

            return false;
        }

        /// <summary>The city's running totals in <paramref name="world"/> (the game's, or a replay's).</summary>
        public static CityTotals Totals(World world)
        {
            var totals = new CityTotals();
            TrafficSim sim = TrafficSystem.Of(world);
            if (sim != null)
            {
                TrafficStats s = sim.Stats;
                totals.TripsAdded = s.TripsAdded;
                totals.Arrived = s.Arrived;
                totals.Failed = (long)s.NoRoute + s.GridlockRemovals + s.StuckRemovals + s.FloodRemovals + s.EditRemovals;
                totals.GridlocksFound = s.GridlocksFound;
                totals.TripSeconds = s.TripSeconds;
                totals.TollCents = s.TollCents;
                totals.Moving = (long)sim.ActiveCount + sim.PendingCount;
            }

            totals.BalanceCents = EconomySession.Current?.Budget?.BalanceCents ?? 0;
            using (EntityQuery people = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<PopulationStats>()))
            {
                if (people.TryGetSingleton(out PopulationStats stats))
                {
                    totals.Residents = stats.Residents;
                    totals.UnemploymentPermille = stats.UnemploymentPermille;
                }
            }

            return totals;
        }

        static IDisposable Isolate() => new Scope();

        /// <summary>Keeps the game's command queue and toasts out of the replay while it runs.</summary>
        sealed class Scope : IDisposable
        {
            readonly IDisposable m_Commands = CommandQueue.Isolate();
            readonly bool m_WasSilent = NotificationFeed.Silent;

            public Scope() => NotificationFeed.Silent = true;

            public void Dispose()
            {
                NotificationFeed.Silent = m_WasSilent;
                m_Commands.Dispose();
            }
        }
    }
}
