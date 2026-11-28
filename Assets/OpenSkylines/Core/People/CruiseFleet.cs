using System;
using System.Collections.Generic;
using System.Numerics;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Shipping;

namespace OpenSkylines.Core.People
{
    /// <summary>
    /// The day's cruise ships on the water (issue #217 over the boats of
    /// #214): each call (<see cref="CruiseCall"/>) comes in from the map's
    /// edge as a boat of its class (<see cref="BoatTypeOf"/>) shortly before it
    /// is due, lies at its berth, and sails out to the edge when its passengers
    /// are back aboard. The boats are the owner <see cref="Owner"/>'s, tagged
    /// with the call's <see cref="CruiseCall.Vessel"/>, so a loaded game finds
    /// them again; they are drawn only (the passengers' day does not wait for
    /// them). Whether a ship can come in at all (<see cref="CanReach"/>) is
    /// decided when the calls are drawn: water deep and wide enough and room
    /// under the bridges, movable ones opening.
    /// </summary>
    public sealed class CruiseFleet : IBoatOwner
    {
        /// <summary>The boats' owner name.</summary>
        public const string Owner = "cruise";

        /// <summary>A ship comes in from the edge this long before it is due alongside, minutes.</summary>
        public const int ApproachMinutes = 120;

        /// <summary>How far from its berth a ship may join the water network, metres.</summary>
        public const float BerthReachMetres = 1500f;

        /// <summary>Edge nodes tried for a way in, nearest the berth first.</summary>
        public const int EdgesTried = 3;

        /// <summary>The boat type of a class: the boats' own <c>cruise-ship</c> for <see cref="CruiseShipClass.Large"/>, the others added once with their sizes; each is drawn with the core.europe-vehicles model of its id.</summary>
        public static BoatType BoatTypeOf(CruiseShipClass c)
        {
            string id = c == CruiseShipClass.Large ? "cruise-ship" : c switch
            {
                CruiseShipClass.Expedition => "cruise-ship-expedition",
                CruiseShipClass.Small => "cruise-ship-small",
                CruiseShipClass.Midsize => "cruise-ship-midsize",
                _ => "cruise-ship-mega",
            };
            BoatType type = BoatTypes.Get(id);
            if (type != null) return type;
            CruiseShip ship = CruiseCalls.Ship(c);
            type = new BoatType
            {
                Id = id,
                Name = c switch
                {
                    CruiseShipClass.Expedition => Translations.Mark("Expedition cruise ship"),
                    CruiseShipClass.Small => Translations.Mark("Small cruise ship"),
                    CruiseShipClass.Midsize => Translations.Mark("Mid-sized cruise ship"),
                    CruiseShipClass.Mega => Translations.Mark("Giant cruise ship"),
                    _ => Translations.Mark("Cruise ship"),
                },
                Kind = BoatKind.Cruise,
                Model = "core.europe-vehicles/" + id,
                LengthM = ship.LengthMetres, BeamM = ship.BeamMetres, DraughtM = ship.DraughtMetres, AirDraughtM = ship.AirDraughtMetres,
                SpeedMs = 10f, AccelerationMs2 = 0.04f, Passengers = ship.Passengers,
            };
            BoatTypes.Register(type);
            return type;
        }

        static BoatFit FitOf(in CruiseShip ship) => new BoatFit(ship.DraughtMetres, ship.BeamMetres, ship.AirDraughtMetres, 10f);

        /// <summary>
        /// Whether <paramref name="ship"/> can come in from the map's edge to a
        /// berth at <paramref name="shipAt"/>: a node it floats at within
        /// <see cref="BerthReachMetres"/> of it, and a route there from one of
        /// the <see cref="EdgesTried"/> edge nodes nearest it that fits its
        /// draught, beam and height under the bridges (<paramref name="gates"/>:
        /// the movable bridges that open).
        /// </summary>
        public static bool CanReach(WaterwayNetwork network, IReadOnlyList<int> edges, in CruiseShip ship, MapPoint shipAt, IBoatGates gates)
        {
            if (network == null || edges == null || edges.Count == 0) return true;
            BoatFit fit = FitOf(ship);
            var at = new Vector2(shipAt.X, shipAt.Z);
            int berth = network.NearestNode(at, fit.Draught, BerthReachMetres);
            if (berth < 0) return false;
            foreach (int edge in NearestEdges(network, edges, at))
            {
                if (edge == berth || network.FindRoute(edge, berth, fit, gates) != null) return true;
            }

            return false;
        }

        /// <summary>The edge nodes nearest a point, up to <see cref="EdgesTried"/>, nearest first (ties by id).</summary>
        static List<int> NearestEdges(WaterwayNetwork network, IReadOnlyList<int> edges, Vector2 at)
        {
            var list = new List<(float d, int id)>();
            foreach (int id in edges)
            {
                WaterwayNode n = network.Node(id);
                if (n != null) list.Add((Vector2.DistanceSquared(n.Position, at), id));
            }

            list.Sort((a, b) => a.d != b.d ? a.d.CompareTo(b.d) : a.id.CompareTo(b.id));
            var result = new List<int>();
            for (int i = 0; i < list.Count && i < EdgesTried; i++) result.Add(list[i].id);
            return result;
        }

        /// <summary>
        /// Brings the day's ships on the water up to <paramref name="nowMs"/>:
        /// those due within <see cref="ApproachMinutes"/> (and not an hour late)
        /// come in from the nearest edge node they can; those whose sailing time
        /// has come, and any lying at a berth with no call today, sail out to the
        /// edge. <paramref name="calls"/> are the calls of <paramref name="day"/>.
        /// </summary>
        public void Step(BoatTraffic traffic, IReadOnlyList<CruiseCall> calls, int day, long nowMs)
        {
            WaterwayNetwork network = traffic?.Network;
            if (network == null) return;
            traffic.SetOwner(Owner, this);
            int minute = (int)((nowMs - (long)day * GameCalendar.MsPerDay) / GameCalendar.MsPerMinute);
            var byTag = new Dictionary<long, Boat>();
            foreach (Boat b in traffic.Boats)
            {
                if (b.Owner == Owner) byTag[b.Tag] = b;
            }

            List<int> edges = null;
            var due = new HashSet<long>();
            if (calls != null)
            {
                foreach (CruiseCall c in calls)
                {
                    due.Add(c.Vessel);
                    byTag.TryGetValue(c.Vessel, out Boat boat);
                    if (boat == null)
                    {
                        if (minute < c.ArriveMinute - ApproachMinutes || minute > c.ArriveMinute + 60 || minute >= c.SailMinute) continue;
                        edges ??= network.EdgeNodes();
                        var to = new Vector2(c.ShipAt.X, c.ShipAt.Z);
                        foreach (int edge in NearestEdges(network, edges, to))
                        {
                            WaterwayNode from = network.Node(edge);
                            if (traffic.Spawn(BoatTypeOf(c.Ship), from.Position, to, Owner, c.Vessel, BerthReachMetres) != null) break;
                        }
                    }
                    else if (minute >= c.SailMinute && boat.State == BoatState.Docked)
                    {
                        SailOut(traffic, network, boat, ref edges);
                    }
                }
            }

            foreach (KeyValuePair<long, Boat> kv in byTag)
            {
                if (!due.Contains(kv.Key) && kv.Value.State == BoatState.Docked) SailOut(traffic, network, kv.Value, ref edges);
            }
        }

        static void SailOut(BoatTraffic traffic, WaterwayNetwork network, Boat boat, ref List<int> edges)
        {
            edges ??= network.EdgeNodes();
            foreach (int edge in NearestEdges(network, edges, boat.Position))
            {
                if (traffic.SendTo(boat, edge)) return;
            }

            traffic.Despawn(boat.Id);
        }

        /// <summary>In at its berth it lies there; out at the edge it leaves the game.</summary>
        public void Arrived(BoatTraffic traffic, Boat boat)
        {
            WaterwayNode node = boat.ToNode >= 0 ? traffic.Network?.Node(boat.ToNode) : null;
            if (node != null && node.AtEdge) return;
            traffic.Dock(boat);
        }
    }
}
