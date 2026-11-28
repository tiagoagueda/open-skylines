using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Shipping
{
    /// <summary>What a boat is for; the systems that run each kind own their boats (<see cref="Boat.Owner"/>).</summary>
    public enum BoatKind : byte
    {
        Pleasure,
        Ferry,
        Cargo,
        Cruise,
        Fishing,
        Service,
    }

    /// <summary>
    /// A type of boat: its size (draught, beam, air draught, length), speed
    /// and handling, and the vehicle model it is drawn with
    /// (<see cref="Model"/>, a vehicle asset of mode "water").
    /// </summary>
    public sealed class BoatType
    {
        public string Id;
        public string Name;
        public BoatKind Kind;

        /// <summary>Full id of the vehicle asset drawn for it ("core.europe-vehicles/ro-pax-ferry"), or null for a plain hull.</summary>
        public string Model;

        public float LengthM;
        public float BeamM;
        public float DraughtM;
        public float AirDraughtM;

        /// <summary>Service speed, metres a second.</summary>
        public float SpeedMs;

        /// <summary>Speeding up and slowing down, metres a second squared.</summary>
        public float AccelerationMs2 = 0.1f;

        public int Passengers;
        public float CargoTonnes;

        public BoatFit Fit => new BoatFit(DraughtM, BeamM, AirDraughtM, SpeedMs);
    }

    /// <summary>The boat types of the game; other systems and mods add theirs (<see cref="Register"/>).</summary>
    public static class BoatTypes
    {
        static readonly List<BoatType> s_All = new List<BoatType>();

        static BoatTypes() => AddDefaults();

        static void AddDefaults()
        {
            // Sizes of real boats of each kind; the models' own length, beam and height.
            s_All.Add(new BoatType
            {
                Id = "motor-launch", Name = Translations.Mark("Motor launch"), Kind = BoatKind.Pleasure, Model = "core.europe-vehicles/motor-launch",
                LengthM = 9f, BeamM = 3f, DraughtM = 0.9f, AirDraughtM = 3f, SpeedMs = 8f, AccelerationMs2 = 0.4f, Passengers = 8,
            });
            s_All.Add(new BoatType
            {
                Id = "sailing-yacht", Name = Translations.Mark("Sailing yacht"), Kind = BoatKind.Pleasure, Model = "core.europe-vehicles/sailing-yacht",
                LengthM = 12f, BeamM = 4f, DraughtM = 2f, AirDraughtM = 17f, SpeedMs = 3.5f, AccelerationMs2 = 0.2f, Passengers = 6,
            });
            s_All.Add(new BoatType
            {
                Id = "ro-pax-ferry", Name = Translations.Mark("Ro-pax ferry"), Kind = BoatKind.Ferry, Model = "core.europe-vehicles/ro-pax-ferry",
                LengthM = 110f, BeamM = 20f, DraughtM = 4.8f, AirDraughtM = 24f, SpeedMs = 10.8f, AccelerationMs2 = 0.08f,
                Passengers = 800, CargoTonnes = 1500f,
            });
            s_All.Add(new BoatType
            {
                Id = "container-feeder", Name = Translations.Mark("Container feeder"), Kind = BoatKind.Cargo, Model = "core.europe-vehicles/container-feeder",
                LengthM = 140f, BeamM = 23f, DraughtM = 8.5f, AirDraughtM = 28f, SpeedMs = 9.2f, AccelerationMs2 = 0.05f,
                CargoTonnes = 12000f,
            });
            s_All.Add(new BoatType
            {
                Id = "river-barge", Name = Translations.Mark("River barge"), Kind = BoatKind.Cargo, Model = "core.europe-vehicles/river-barge",
                LengthM = 86f, BeamM = 9.5f, DraughtM = 2.8f, AirDraughtM = 6f, SpeedMs = 4f, AccelerationMs2 = 0.05f,
                CargoTonnes = 1500f,
            });
            s_All.Add(new BoatType
            {
                Id = "cruise-ship", Name = Translations.Mark("Cruise ship"), Kind = BoatKind.Cruise, Model = "core.europe-vehicles/cruise-ship",
                LengthM = 290f, BeamM = 36f, DraughtM = 8.5f, AirDraughtM = 60f, SpeedMs = 10f, AccelerationMs2 = 0.04f,
                Passengers = 3000,
            });
            s_All.Add(new BoatType
            {
                Id = "fishing-trawler", Name = Translations.Mark("Fishing trawler"), Kind = BoatKind.Fishing, Model = "core.europe-vehicles/fishing-trawler",
                LengthM = 22f, BeamM = 7f, DraughtM = 3.2f, AirDraughtM = 9f, SpeedMs = 5.5f, AccelerationMs2 = 0.1f,
                CargoTonnes = 40f,
            });
            s_All.Add(new BoatType
            {
                Id = "harbour-tug", Name = Translations.Mark("Harbour tug"), Kind = BoatKind.Service, Model = "core.europe-vehicles/harbour-tug",
                LengthM = 30f, BeamM = 10f, DraughtM = 4.5f, AirDraughtM = 12f, SpeedMs = 6.5f, AccelerationMs2 = 0.2f,
            });
        }

        public static IReadOnlyList<BoatType> All => s_All;

        /// <summary>The type with this id, or null.</summary>
        public static BoatType Get(string id)
        {
            foreach (BoatType t in s_All)
            {
                if (t.Id == id) return t;
            }

            return null;
        }

        /// <summary>Adds a type, or replaces the one with its id.</summary>
        public static void Register(BoatType type)
        {
            if (type == null || string.IsNullOrEmpty(type.Id)) throw new ArgumentException("A boat type needs an id.", nameof(type));
            for (int i = 0; i < s_All.Count; i++)
            {
                if (s_All[i].Id == type.Id)
                {
                    s_All[i] = type;
                    return;
                }
            }

            s_All.Add(type);
        }

        /// <summary>Back to the game's own types only (tests).</summary>
        public static void Reset()
        {
            s_All.Clear();
            AddDefaults();
        }
    }

    public enum BoatState : byte
    {
        /// <summary>Under way along its route.</summary>
        Sailing,

        /// <summary>Stopped before a movable bridge, waiting for it to open.</summary>
        Waiting,

        /// <summary>At the end of its route; its owner decides what next (otherwise it leaves the game).</summary>
        Arrived,

        /// <summary>Moored by its owner (at a berth) until sent on or taken out.</summary>
        Docked,
    }

    /// <summary>
    /// One boat on the water (issue #214): its type, who runs it and their own
    /// reference, its route and how far along it is. Moves only by
    /// <see cref="BoatTraffic.Step"/>. Part of the save format.
    /// </summary>
    public sealed class Boat
    {
        public int Id;
        public BoatType Type;

        /// <summary>The system that runs it ("ferries", "cargo", "cruise", "fishing"...): it hears of its arrival.</summary>
        public string Owner;

        /// <summary>The owner's own reference (a line, a shipment, a call), saved with it.</summary>
        public long Tag;

        public BoatState State;

        /// <summary>The course it follows and each piece's speed limit.</summary>
        public readonly List<Vector2> Path = new List<Vector2>();
        public readonly List<float> Limits = new List<float>();

        /// <summary>The movable bridges ahead and behind, in order; <see cref="NextGate"/> is the first not yet passed.</summary>
        public readonly List<RouteGate> Gates = new List<RouteGate>();
        public int NextGate;

        /// <summary>Metres along <see cref="Path"/>.</summary>
        public float Along;

        /// <summary>Metres a second now.</summary>
        public float Speed;

        /// <summary>The node its route ends at, or -1 (a point off the network).</summary>
        public int ToNode = -1;

        /// <summary>Seconds it has waited at bridges on this route.</summary>
        public float WaitedSeconds;

        /// <summary>Seconds since it set out on this route.</summary>
        public float SailedSeconds;

        internal float[] m_Cumulative = Array.Empty<float>();

        public float Length => m_Cumulative.Length == 0 ? 0f : m_Cumulative[m_Cumulative.Length - 1];
        public float Remaining => Math.Max(0f, Length - Along);

        public Vector2 Destination => Path.Count > 0 ? Path[Path.Count - 1] : Vector2.Zero;

        internal void Measure()
        {
            m_Cumulative = new float[Path.Count];
            for (int i = 1; i < Path.Count; i++)
            {
                m_Cumulative[i] = m_Cumulative[i - 1] + Vector2.Distance(Path[i - 1], Path[i]);
            }
        }

        int PieceAt(float along)
        {
            int lo = 0, hi = m_Cumulative.Length - 1;
            if (hi <= 0) return 0;
            // The last point whose distance is at or before 'along'.
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (m_Cumulative[mid] <= along) lo = mid;
                else hi = mid - 1;
            }

            return Math.Min(lo, m_Cumulative.Length - 2);
        }

        /// <summary>Where it is on the water.</summary>
        public Vector2 Position => PointAt(Along);

        /// <summary>The way it faces (a unit vector), along its course.</summary>
        public Vector2 Heading
        {
            get
            {
                if (Path.Count < 2) return new Vector2(0f, 1f);
                int i = PieceAt(Along);
                Vector2 d = Path[i + 1] - Path[i];
                float l = d.Length();
                return l > 1e-4f ? d / l : new Vector2(0f, 1f);
            }
        }

        public Vector2 PointAt(float along)
        {
            if (Path.Count == 0) return Vector2.Zero;
            if (Path.Count == 1) return Path[0];
            int i = PieceAt(along);
            float span = m_Cumulative[i + 1] - m_Cumulative[i];
            float t = span > 1e-6f ? Math.Max(0f, Math.Min(1f, (along - m_Cumulative[i]) / span)) : 0f;
            return Vector2.Lerp(Path[i], Path[i + 1], t);
        }

        /// <summary>The speed limit where it is now.</summary>
        public float LimitAt(float along) => Limits.Count == 0 ? float.PositiveInfinity : Limits[Math.Min(Limits.Count - 1, PieceAt(along))];
    }

    /// <summary>
    /// A movable bridge (issue #39) as boats see it: how high it opens, and
    /// whether it lets a boat through now. A boat that does not fit under it
    /// closed stops short and asks every step until it may pass, then says
    /// when it is through.
    /// </summary>
    public interface IBoatGate
    {
        /// <summary>Headroom when open, metres (+∞ for a bascule or swing bridge).</summary>
        float OpenClearance { get; }

        /// <summary>A boat waiting at the bridge asks to pass: true once it is open for it. Called every step while it waits.</summary>
        bool RequestPassage(long key, Boat boat);

        /// <summary>The boat is through; the bridge may close.</summary>
        void Passed(long key, Boat boat);
    }

    /// <summary>What the system running a kind of boat hears (<see cref="BoatTraffic.SetOwner"/>).</summary>
    public interface IBoatOwner
    {
        /// <summary>
        /// The boat reached the end of its route. Send it on
        /// (<see cref="BoatTraffic.SendTo(Boat, int)"/>), dock it
        /// (<see cref="BoatTraffic.Dock"/>) or take it out
        /// (<see cref="BoatTraffic.Despawn"/>); a boat left as it is leaves the game.
        /// </summary>
        void Arrived(BoatTraffic traffic, Boat boat);
    }

    /// <summary>
    /// The boats on the water (issue #214) and how they move: each follows
    /// its route at its own speed under the lanes' limits, speeding up and
    /// slowing down gently, stops before movable bridges it does not fit under
    /// until they open, and on arrival is handed to its owner. Ferries,
    /// cargo, cruise and fishing (issues #215-#218) and the sea lanes at the
    /// map's edge (#223) each spawn their own boats here under their own owner
    /// name. Deterministic: boats step in id order; saved by <see cref="Write"/>.
    /// </summary>
    public sealed class BoatTraffic : IBoatGates
    {
        public const int FormatVersion = 1;

        /// <summary>Most boats at once.</summary>
        public int MaxBoats = 2000;

        /// <summary>Metres a boat keeps short of a closed bridge, on top of half its length.</summary>
        public float StopShort = 30f;

        readonly List<Boat> m_Boats = new List<Boat>();
        readonly Dictionary<long, IBoatGate> m_Gates = new Dictionary<long, IBoatGate>();
        readonly Dictionary<string, IBoatOwner> m_Owners = new Dictionary<string, IBoatOwner>();
        int m_NextId = 1;

        public WaterwayNetwork Network;

        /// <summary>Any boat arrived (before its owner hears), for counts and the view.</summary>
        public event Action<Boat> AnyArrived;

        /// <summary>Counts spawns, despawns and arrivals, for views.</summary>
        public uint Revision { get; private set; }

        public BoatTraffic(WaterwayNetwork network = null)
        {
            Network = network;
        }

        /// <summary>Every boat, in id order.</summary>
        public IReadOnlyList<Boat> Boats => m_Boats;

        public int Count => m_Boats.Count;

        public Boat Get(int id)
        {
            int i = IndexOf(id);
            return i >= 0 ? m_Boats[i] : null;
        }

        int IndexOf(int id)
        {
            int lo = 0, hi = m_Boats.Count - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                int c = m_Boats[mid].Id.CompareTo(id);
                if (c == 0) return mid;
                if (c < 0) lo = mid + 1;
                else hi = mid - 1;
            }

            return -1;
        }

        /// <summary>How many boats an owner has on the water.</summary>
        public int CountOf(string owner)
        {
            int n = 0;
            foreach (Boat b in m_Boats) if (b.Owner == owner) n++;
            return n;
        }

        // ------------------------------------------------------------------ owners and gates

        /// <summary>Who hears when an owner's boats arrive (set again to replace; null to clear).</summary>
        public void SetOwner(string owner, IBoatOwner handler)
        {
            if (handler == null) m_Owners.Remove(owner);
            else m_Owners[owner] = handler;
        }

        /// <summary>Registers a movable bridge's gate for the crossings of a key (null to take it away).</summary>
        public void SetGate(long key, IBoatGate gate)
        {
            if (gate == null) m_Gates.Remove(key);
            else m_Gates[key] = gate;
            GatesRevision++;
        }

        /// <summary>Counts changes to the gates registered (routes worked out before may be stale).</summary>
        public uint GatesRevision { get; private set; }

        public IBoatGate Gate(long key) => m_Gates.TryGetValue(key, out IBoatGate g) ? g : null;

        float IBoatGates.OpenClearance(long key) => m_Gates.TryGetValue(key, out IBoatGate g) ? g.OpenClearance : float.NaN;

        /// <summary>The boats waiting at the crossings of a key, in id order (the bridge's queue).</summary>
        public List<Boat> WaitingAt(long key)
        {
            var list = new List<Boat>();
            foreach (Boat b in m_Boats)
            {
                if (b.State == BoatState.Waiting && b.NextGate < b.Gates.Count && b.Gates[b.NextGate].Key == key) list.Add(b);
            }

            return list;
        }

        // ------------------------------------------------------------------ spawning

        /// <summary>Why a spawn or a sending failed (untranslated), or null.</summary>
        public string LastRefusal { get; private set; }

        /// <summary>
        /// Puts a boat on the water at a node, bound for another, or returns
        /// null (<see cref="LastRefusal"/> says why: too many boats, no route
        /// for its size).
        /// </summary>
        public Boat Spawn(BoatType type, int fromNode, int toNode, string owner, long tag = 0)
        {
            if (!CanSpawn(type)) return null;
            WaterwayRoute route = Network.FindRoute(fromNode, toNode, type.Fit, this);
            return route == null ? Refuse(Translations.Mark("No way across the water for a boat this size.")) : SpawnOnRoute(type, route, owner, tag);
        }

        /// <summary>Puts a boat on the water at a place, bound for another, both joined to the nearest node it floats at.</summary>
        public Boat Spawn(BoatType type, Vector2 from, Vector2 to, string owner, long tag = 0, float reach = float.PositiveInfinity)
        {
            if (!CanSpawn(type)) return null;
            WaterwayRoute route = Network.FindRoute(from, to, type.Fit, this, reach);
            return route == null ? Refuse(Translations.Mark("No way across the water for a boat this size.")) : SpawnOnRoute(type, route, owner, tag);
        }

        /// <summary>Puts a boat on a route worked out already (a ferry line's own course).</summary>
        public Boat SpawnOnRoute(BoatType type, WaterwayRoute route, string owner, long tag = 0)
        {
            if (type == null || route == null || route.Points.Count == 0)
            {
                return Refuse(Translations.Mark("No route."));
            }

            if (m_Boats.Count >= MaxBoats)
            {
                return Refuse(Translations.Mark("Too many boats on the water."));
            }

            var boat = new Boat { Id = m_NextId++, Type = type, Owner = owner ?? "", Tag = tag };
            Follow(boat, route);
            m_Boats.Add(boat); // ids only grow: the list stays in id order
            Revision++;
            LastRefusal = null;
            return boat;
        }

        bool CanSpawn(BoatType type)
        {
            if (Network == null)
            {
                Refuse(Translations.Mark("There is no water network."));
                return false;
            }

            if (type == null)
            {
                Refuse(Translations.Mark("Unknown boat type."));
                return false;
            }

            if (m_Boats.Count >= MaxBoats)
            {
                Refuse(Translations.Mark("Too many boats on the water."));
                return false;
            }

            return true;
        }

        Boat Refuse(string why)
        {
            LastRefusal = why;
            return null;
        }

        static void Follow(Boat boat, WaterwayRoute route)
        {
            boat.Path.Clear();
            boat.Path.AddRange(route.Points);
            boat.Limits.Clear();
            boat.Limits.AddRange(route.Limits);
            while (boat.Limits.Count < Math.Max(0, boat.Path.Count - 1)) boat.Limits.Add(float.PositiveInfinity);
            boat.Gates.Clear();
            boat.Gates.AddRange(route.Gates);
            boat.NextGate = 0;
            boat.Along = 0f;
            boat.ToNode = route.ToNode;
            boat.WaitedSeconds = 0f;
            boat.SailedSeconds = 0f;
            boat.State = BoatState.Sailing;
            boat.Measure();
        }

        /// <summary>Sends a boat from where it is to a node; false (and it stays as it was) when there is no way.</summary>
        public bool SendTo(Boat boat, int toNode)
        {
            WaterwayNode node = Network?.Node(toNode);
            if (boat == null || node == null)
            {
                Refuse(Translations.Mark("No route."));
                return false;
            }

            WaterwayRoute route = Network.FindRoute(boat.Position, node.Position, boat.Type.Fit, this);
            if (route == null)
            {
                Refuse(Translations.Mark("No way across the water for a boat this size."));
                return false;
            }

            route.ToNode = toNode;
            Follow(boat, route);
            Revision++;
            return true;
        }

        /// <summary>Sends a boat from where it is to a place.</summary>
        public bool SendTo(Boat boat, Vector2 to)
        {
            if (boat == null || Network == null) return false;
            WaterwayRoute route = Network.FindRoute(boat.Position, to, boat.Type.Fit, this);
            if (route == null)
            {
                Refuse(Translations.Mark("No way across the water for a boat this size."));
                return false;
            }

            Follow(boat, route);
            Revision++;
            return true;
        }

        /// <summary>Sends a boat along a route worked out already, from its start.</summary>
        public void SendOnRoute(Boat boat, WaterwayRoute route)
        {
            Follow(boat, route);
            Revision++;
        }

        /// <summary>Moors a boat where it is until it is sent on or taken out.</summary>
        public void Dock(Boat boat)
        {
            if (boat == null) return;
            boat.State = BoatState.Docked;
            boat.Speed = 0f;
            Revision++;
        }

        /// <summary>Takes a boat out of the game; false when it was not there.</summary>
        public bool Despawn(int id)
        {
            int i = IndexOf(id);
            if (i < 0) return false;
            Boat b = m_Boats[i];
            m_Boats.RemoveAt(i);
            // A boat taken out under an open bridge lets it close.
            if (b.NextGate < b.Gates.Count && b.Gates[b.NextGate].Granted)
            {
                Gate(b.Gates[b.NextGate].Key)?.Passed(b.Gates[b.NextGate].Key, b);
            }

            Revision++;
            return true;
        }

        /// <summary>Takes out every boat of an owner (its system was switched off), returning how many.</summary>
        public int DespawnAll(string owner)
        {
            int n = 0;
            foreach (Boat b in m_Boats.ToArray())
            {
                if (b.Owner == owner && Despawn(b.Id)) n++;
            }

            return n;
        }

        // ------------------------------------------------------------------ moving

        /// <summary>Moves every boat on by <paramref name="seconds"/>, in id order; arrivals are handed to their owners after.</summary>
        public void Step(float seconds)
        {
            if (seconds <= 0f) return;
            List<Boat> arrived = null;
            foreach (Boat b in m_Boats)
            {
                if (b.State == BoatState.Docked || b.State == BoatState.Arrived) continue;
                if (Move(b, seconds))
                {
                    (arrived ??= new List<Boat>()).Add(b);
                }
            }

            if (arrived == null) return;
            foreach (Boat b in arrived)
            {
                Revision++;
                AnyArrived?.Invoke(b);
                if (m_Owners.TryGetValue(b.Owner, out IBoatOwner owner))
                {
                    owner.Arrived(this, b);
                }

                if (b.State == BoatState.Arrived && IndexOf(b.Id) >= 0)
                {
                    Despawn(b.Id);
                }
            }
        }

        /// <summary>One boat's step; true when it reached the end of its route.</summary>
        bool Move(Boat b, float dt)
        {
            b.SailedSeconds += dt;
            float half = b.Type.LengthM * 0.5f;

            // Where it must be able to stop: short of the next closed bridge, or the end.
            float stopAt = b.Length;
            if (b.NextGate < b.Gates.Count)
            {
                RouteGate g = b.Gates[b.NextGate];
                if (!g.Granted)
                {
                    IBoatGate gate = Gate(g.Key);
                    float stopLine = Math.Max(0f, g.Along - half - StopShort);
                    if (gate == null)
                    {
                        // The bridge was taken away or made fixed: nothing to wait for.
                        g.Granted = true;
                    }
                    else if (b.Along >= stopLine - 1f || stopLine - b.Along <= Braking(b))
                    {
                        // Close enough to ask: it opens, or the boat stops at the line.
                        g.Granted = gate.RequestPassage(g.Key, b);
                    }

                    b.Gates[b.NextGate] = g;
                    if (!g.Granted)
                    {
                        stopAt = Math.Min(stopAt, stopLine);
                    }
                }
            }

            float limit = Math.Min(b.Type.SpeedMs, b.LimitAt(b.Along));
            float a = Math.Max(0.01f, b.Type.AccelerationMs2);
            float room = Math.Max(0f, stopAt - b.Along);
            // Never faster than it can stop in the room left.
            float target = Math.Min(limit, (float)Math.Sqrt(2f * a * room));
            if (b.Speed < target) b.Speed = Math.Min(target, b.Speed + a * dt);
            else b.Speed = Math.Max(target, b.Speed - a * 2f * dt);

            float step = b.Speed * dt;
            if (room <= 0.5f && stopAt < b.Length)
            {
                // At the line of a closed bridge: it waits.
                b.Speed = 0f;
                b.State = BoatState.Waiting;
                b.WaitedSeconds += dt;
                return false;
            }

            if (step < 0.05f && room < 2f)
            {
                // Crawling the last metres: close the gap.
                step = Math.Min(room, Math.Max(step, 0.5f * dt));
            }

            b.Along = Math.Min(b.Length, b.Along + Math.Min(step, room + 0.001f));
            b.State = BoatState.Sailing;

            // Through a bridge once its stern is past.
            while (b.NextGate < b.Gates.Count && b.Gates[b.NextGate].Granted && b.Along >= b.Gates[b.NextGate].Along + half)
            {
                RouteGate g = b.Gates[b.NextGate];
                Gate(g.Key)?.Passed(g.Key, b);
                b.NextGate++;
            }

            if (b.Along >= b.Length - 0.01f)
            {
                b.Along = b.Length;
                b.Speed = 0f;
                b.State = BoatState.Arrived;
                return true;
            }

            return false;
        }

        static float Braking(Boat b)
        {
            float a = Math.Max(0.01f, b.Type.AccelerationMs2);
            return b.Speed * b.Speed / (2f * a) + b.Speed;
        }

        // ------------------------------------------------------------------ saving

        /// <summary>Writes every boat, in id order, with its route.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(FormatVersion);
            w.Write(m_NextId);
            w.Write(m_Boats.Count);
            foreach (Boat b in m_Boats)
            {
                w.Write(b.Id);
                w.Write(b.Type.Id);
                w.Write(b.Owner ?? "");
                w.Write(b.Tag);
                w.Write((byte)b.State);
                w.Write(b.Along);
                w.Write(b.Speed);
                w.Write(b.ToNode);
                w.Write(b.WaitedSeconds);
                w.Write(b.SailedSeconds);
                w.Write(b.Path.Count);
                for (int i = 0; i < b.Path.Count; i++)
                {
                    w.Write(b.Path[i].X);
                    w.Write(b.Path[i].Y);
                    w.Write(i < b.Limits.Count ? b.Limits[i] : float.PositiveInfinity);
                }

                w.Write(b.Gates.Count);
                foreach (RouteGate g in b.Gates)
                {
                    w.Write(g.Along);
                    w.Write(g.Key);
                    w.Write(g.Granted);
                }

                w.Write(b.NextGate);
            }
        }

        /// <summary>
        /// Reads what <see cref="Write"/> wrote, replacing every boat. A boat of
        /// a type this game no longer has is left out (and <paramref name="dropped"/> counts it).
        /// </summary>
        public void Read(BinaryReader r, out int dropped)
        {
            dropped = 0;
            int version = r.ReadInt32();
            if (version > FormatVersion)
            {
                throw new InvalidDataException($"Boat format {version} is newer than this game ({FormatVersion}).");
            }

            m_Boats.Clear();
            m_NextId = r.ReadInt32();
            int count = r.ReadInt32();
            for (int k = 0; k < count; k++)
            {
                var b = new Boat { Id = r.ReadInt32() };
                string type = r.ReadString();
                b.Type = BoatTypes.Get(type);
                b.Owner = r.ReadString();
                b.Tag = r.ReadInt64();
                b.State = (BoatState)r.ReadByte();
                b.Along = r.ReadSingle();
                b.Speed = r.ReadSingle();
                b.ToNode = r.ReadInt32();
                b.WaitedSeconds = r.ReadSingle();
                b.SailedSeconds = r.ReadSingle();
                int points = r.ReadInt32();
                for (int i = 0; i < points; i++)
                {
                    b.Path.Add(new Vector2(r.ReadSingle(), r.ReadSingle()));
                    float limit = r.ReadSingle();
                    if (i < points - 1) b.Limits.Add(limit);
                }

                int gates = r.ReadInt32();
                for (int i = 0; i < gates; i++)
                {
                    b.Gates.Add(new RouteGate(r.ReadSingle(), r.ReadInt64()) { Granted = r.ReadBoolean() });
                }

                b.NextGate = r.ReadInt32();
                b.Measure();
                if (b.Type == null)
                {
                    dropped++;
                    continue;
                }

                m_Boats.Add(b);
            }

            m_Boats.Sort((x, y) => x.Id.CompareTo(y.Id));
            Revision++;
        }

        /// <summary>No boats (a new game); owners and gates stay registered.</summary>
        public void Clear()
        {
            m_Boats.Clear();
            m_NextId = 1;
            Revision++;
        }
    }
}
