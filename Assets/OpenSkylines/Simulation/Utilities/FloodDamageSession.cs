using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;
using Unity.Entities;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>What floods have cost, and who paid (issue #241).</summary>
    public struct FloodLosses
    {
        /// <summary>Buildings water got into, streets damaged, cars flooded in basement car parks.</summary>
        public int Buildings, Streets, Vehicles;

        /// <summary>Repairs the city pays: public buildings and streets, cents.</summary>
        public long CityCents;

        /// <summary>Paid by the households living in flooded homes, and by the firms in flooded premises, cents.</summary>
        public long HouseholdCents, FirmCents;

        /// <summary>
        /// Losses nobody in the game pays: vacant premises and empty homes
        /// (their owners are not kept), the stand-in blocks, households that
        /// cannot afford their share, cents.
        /// </summary>
        public long UnpaidCents;

        public readonly long TotalCents => CityCents + HouseholdCents + FirmCents + UnpaidCents;

        public void Add(in FloodLosses o)
        {
            Buildings += o.Buildings;
            Streets += o.Streets;
            Vehicles += o.Vehicles;
            CityCents += o.CityCents;
            HouseholdCents += o.HouseholdCents;
            FirmCents += o.FirmCents;
            UnpaidCents += o.UnpaidCents;
        }
    }

    /// <summary>
    /// Flood damage in the game in progress (issue #241): one
    /// <see cref="FloodDamageRecord"/> per building and per street that a
    /// flood has damaged, kept while the water stands and the repair goes on;
    /// what the flood under way has cost so far, and floods since the game
    /// began. Stepped by the utility system after each solve
    /// (<see cref="FloodDamage"/>), read by firms' premises
    /// (<see cref="Zoning.FirmSiteServices"/>), the inspect panel and the
    /// <c>flood</c> console command. Saved (<see cref="FloodDamageSaveSection"/>).
    /// </summary>
    public static class FloodDamageSession
    {
        static readonly Dictionary<Entity, FloodDamageRecord> s_Buildings = new Dictionary<Entity, FloodDamageRecord>();
        static readonly Dictionary<Entity, FloodDamageRecord> s_Roads = new Dictionary<Entity, FloodDamageRecord>();
        static TerrainMap s_Map;
        static FloodLosses s_Event, s_Total;

        /// <summary>Damaged buildings (by their entity) while under water or being repaired.</summary>
        public static Dictionary<Entity, FloodDamageRecord> Buildings
        {
            get
            {
                CheckMap();
                return s_Buildings;
            }
        }

        /// <summary>Damaged streets (by their road segment) while under water or being repaired.</summary>
        public static Dictionary<Entity, FloodDamageRecord> Roads
        {
            get
            {
                CheckMap();
                return s_Roads;
            }
        }

        /// <summary>The flood under way (or the last, until the next begins): what it has cost so far.</summary>
        public static ref FloodLosses Event
        {
            get
            {
                CheckMap();
                return ref s_Event;
            }
        }

        /// <summary>Every flood since the game began.</summary>
        public static ref FloodLosses Total
        {
            get
            {
                CheckMap();
                return ref s_Total;
            }
        }

        /// <summary>Whether a flood is being charged now: some building or street was damaged and water still stands in one.</summary>
        public static bool Active { get; set; }

        /// <summary>Changes whenever damage is charged or a repair ends, for panels.</summary>
        public static uint Revision { get; set; }

        /// <summary>A building's flood damage, if a flood damaged it and it is not repaired yet.</summary>
        public static bool TryGetBuilding(Entity building, out FloodDamageRecord record) => Buildings.TryGetValue(building, out record);

        /// <summary>The damage (thousandths) the repairs going on at a building make up for, or 0 when none are.</summary>
        public static int RepairPermille(Entity building, long nowMs) =>
            Buildings.TryGetValue(building, out FloodDamageRecord r) && FloodDamage.Repairing(r, nowMs) ? r.DamagePermille : 0;

        /// <summary>No damage anywhere (a new game, a save without the section, tests).</summary>
        public static void Reset()
        {
            s_Buildings.Clear();
            s_Roads.Clear();
            s_Event = default;
            s_Total = default;
            Active = false;
            s_Map = MapSession.HasMap ? MapSession.Current : null;
            Revision++;
        }

        static void CheckMap()
        {
            TerrainMap map = MapSession.HasMap ? MapSession.Current : null;
            if (map != s_Map)
            {
                Reset();
            }
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Reset();
            s_Map = null;
        }
    }

    /// <summary>
    /// Flood damage under repair, and what floods have cost (issue #241):
    /// buildings, then streets, each in persistent-id order, then the flood
    /// under way and the totals. After the buildings, whose entities it names.
    /// </summary>
    [SaveSection]
    public sealed class FloodDamageSaveSection : SaveSection
    {
        public override string Id => "utilities.flooddamage";
        public override int Version => 1;

        /// <summary>After the buildings (410).</summary>
        public override int Order => 415;

        public override void Write(SaveWriter w)
        {
            WriteRecords(w, FloodDamageSession.Buildings);
            WriteRecords(w, FloodDamageSession.Roads);
            WriteLosses(w, FloodDamageSession.Event);
            WriteLosses(w, FloodDamageSession.Total);
            w.Out.Write(FloodDamageSession.Active);
        }

        public override void Read(SaveReader r)
        {
            FloodDamageSession.Reset();
            ReadRecords(r, FloodDamageSession.Buildings);
            ReadRecords(r, FloodDamageSession.Roads);
            FloodDamageSession.Event = ReadLosses(r);
            FloodDamageSession.Total = ReadLosses(r);
            FloodDamageSession.Active = r.In.ReadBoolean();
        }

        public override void ReadMissing(SaveReader r) => FloodDamageSession.Reset();

        static void WriteRecords(SaveWriter w, Dictionary<Entity, FloodDamageRecord> records)
        {
            EntityManager em = w.EntityManager;
            var kept = new List<(ulong id, Entity e, FloodDamageRecord r)>();
            foreach (KeyValuePair<Entity, FloodDamageRecord> kv in records)
            {
                ulong id = PersistentIds.Of(em, kv.Key);
                if (id != 0)
                {
                    kept.Add((id, kv.Key, kv.Value));
                }
            }

            kept.Sort((a, b) => a.id.CompareTo(b.id));
            w.Out.Write(kept.Count);
            foreach ((ulong _, Entity e, FloodDamageRecord r) in kept)
            {
                w.WriteEntity(e);
                w.Out.Write(r.ChargedDepthMm);
                w.Out.Write(r.DamagePermille);
                w.Out.Write(r.ChargedCents);
                w.Out.Write(r.RepairUntilMs);
                w.Out.Write(r.Wet);
                w.Out.Write(r.VehiclesCharged);
            }
        }

        static void ReadRecords(SaveReader r, Dictionary<Entity, FloodDamageRecord> into)
        {
            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Entity e = r.ReadEntity();
                var record = new FloodDamageRecord
                {
                    ChargedDepthMm = r.In.ReadInt32(),
                    DamagePermille = r.In.ReadInt32(),
                    ChargedCents = r.In.ReadInt64(),
                    RepairUntilMs = r.In.ReadInt64(),
                    Wet = r.In.ReadBoolean(),
                    VehiclesCharged = r.In.ReadBoolean(),
                };
                if (e != Entity.Null)
                {
                    into[e] = record;
                }
            }
        }

        static void WriteLosses(SaveWriter w, in FloodLosses l)
        {
            w.Out.Write(l.Buildings);
            w.Out.Write(l.Streets);
            w.Out.Write(l.Vehicles);
            w.Out.Write(l.CityCents);
            w.Out.Write(l.HouseholdCents);
            w.Out.Write(l.FirmCents);
            w.Out.Write(l.UnpaidCents);
        }

        static FloodLosses ReadLosses(SaveReader r) => new FloodLosses
        {
            Buildings = r.In.ReadInt32(),
            Streets = r.In.ReadInt32(),
            Vehicles = r.In.ReadInt32(),
            CityCents = r.In.ReadInt64(),
            HouseholdCents = r.In.ReadInt64(),
            FirmCents = r.In.ReadInt64(),
            UnpaidCents = r.In.ReadInt64(),
        };
    }
}
