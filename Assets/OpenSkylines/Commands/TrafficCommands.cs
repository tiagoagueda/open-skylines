using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Lays a demo grid of streets with lanes, sidewalks and signals at a point on
    /// the map and fills it with car and pedestrian trips. A stand-in until lanes
    /// come from the player's roads; trips are drawn from the world seed so the
    /// demo replays the same.
    /// </summary>
    public sealed class StartTrafficDemoCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.First(CommandLimits.Range("Size", Size, 2, 12), CommandLimits.Range("Trips", Trips, 0, 20000));

        public readonly float3 Origin;
        public readonly int Size;
        public readonly int Trips;

        /// <summary>The ruleset's junction priority and crossing rule, read by the caller (commands can't see rulesets).</summary>
        public readonly PriorityRule Priority;
        public readonly bool PedestriansFirstAtCrossings;

        public StartTrafficDemoCommand(float3 origin, int size = 4, int trips = 400, PriorityRule priority = PriorityRule.YieldToRight,
            bool pedestriansFirstAtCrossings = true)
        {
            Origin = origin;
            Size = math.clamp(size, 2, 12);
            Trips = math.clamp(trips, 0, 20000);
            Priority = priority;
            PedestriansFirstAtCrossings = pedestriansFirstAtCrossings;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            TrafficSystem system = entityManager.World.GetExistingSystemManaged<TrafficSystem>();
            if (system == null)
            {
                return;
            }

            var grid = new GridNetwork.Options
            {
                Columns = Size,
                Rows = Size,
                Origin = Origin - new float3((Size - 1) * 50f, 0f, (Size - 1) * 50f),
                DriveOnRight = GameSetup.Current.TrafficSides.Road == TrafficSide.Right,
                Priority = Priority,
                PedestriansFirstAtCrossings = PedestriansFirstAtCrossings,
            };
            TrafficNetwork network = GridNetwork.Build(grid);
            var sim = new TrafficSim(network);
            system.StartDemo(sim, grid); // with its grid, so the demo is saved and a loaded game (a joiner) runs it too

            AddRandomTripsCommand.AddRandomTrips(entityManager, sim, Trips, tick);
        }
    }

    /// <summary>
    /// Adds trips between random points of the current traffic network (the
    /// player's roads, or the demo grid): 70 % by car, 30 % on foot, leaving over
    /// the next five minutes. Cars park near where they go, on the kerb or in a
    /// car park, for half an hour to four hours, and the driver walks the rest
    /// (see <see cref="ParkingTraffic"/>). A stand-in until households make
    /// their own trips; drawn from the world seed and the tick, so it replays
    /// the same.
    /// </summary>
    public sealed class AddRandomTripsCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Range("Trips", Trips, 0, 20000);

        public readonly int Trips;

        public AddRandomTripsCommand(int trips)
        {
            Trips = math.clamp(trips, 0, 20000);
        }

        /// <summary>Trips actually added (some pairs have no route).</summary>
        public int Added { get; private set; }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            TrafficSim sim = TrafficSystem.Of(entityManager.World);
            if (sim != null)
            {
                Added = AddRandomTrips(entityManager, sim, Trips, tick);
            }
        }

        internal static int AddRandomTrips(EntityManager entityManager, TrafficSim sim, int trips, ulong tick)
        {
            TrafficNetwork network = sim.Network;
            using EntityQuery query = entityManager.CreateEntityQuery(typeof(SimClock));
            uint seed = query.TryGetSingleton(out SimClock clock) ? clock.WorldSeed : 1u;
            var random = Random.CreateFromIndex(seed ^ (uint)tick);

            // Stays come from their own stream, so the trips themselves are drawn as they were before parking.
            var stays = Random.CreateFromIndex((seed ^ (uint)tick) + 0x9E3779B9u);
            ParkingTraffic parking = TransportSystem.Of(entityManager.World)?.Parking;
            if (parking != null && parking.Traffic != sim)
            {
                parking = null;
            }

            // Electric cars from a third stream, so the trips and stays are drawn as they were before.
            var evDraw = Random.CreateFromIndex((seed ^ (uint)tick) + 0x3C6EF372u);
            TransportRules rules = TransportRules.Current;
            bool cityHasChargers = parking != null && parking.Supply.BaysFor(BayUse.EvCharging) > 0;
            if (parking != null && parking.Fleet.Cars.Count == 0)
            {
                parking.Fleet.SetModels(BatteryCars());
            }

            var driving = new List<int>();
            var sidewalks = new List<int>();
            foreach (Lane lane in network.Lanes)
            {
                if (lane.IsWalkway)
                {
                    sidewalks.Add(lane.Id);
                }
                else if (TrafficNetwork.Allows(lane.Kind, TravelMode.Car))
                {
                    driving.Add(lane.Id);
                }
            }

            int added = 0;
            for (int i = 0; i < trips; i++)
            {
                bool walk = sidewalks.Count > 0 && (driving.Count == 0 || random.NextFloat() < 0.3f);
                List<int> lanes = walk ? sidewalks : driving;
                if (lanes.Count == 0)
                {
                    break;
                }

                int from = lanes[random.NextInt(lanes.Count)];
                int to = lanes[random.NextInt(lanes.Count)];
                float fromDist = random.NextFloat(0.1f, 0.9f) * network.Lanes[from].Length;
                float toDist = random.NextFloat(0.1f, 0.9f) * network.Lanes[to].Length;
                ulong depart = tick + (ulong)random.NextInt(0, 5 * 60 * SimConstants.TicksPerSecond);
                if (!walk && parking != null)
                {
                    ulong stay = (ulong)stays.NextInt(30 * 60, 4 * 60 * 60) * (ulong)SimConstants.TicksPerSecond;
                    float2 a = network.Lanes[from].Path.PointAt(fromDist).xz;
                    float2 b = network.Lanes[to].Path.PointAt(toDist).xz;
                    // Some private cars are electric: one of the fleet, its battery carried from its last trip.
                    bool electric = evDraw.NextInt(0, 100) < rules.EvSharePercent;
                    uint pick = evDraw.NextUInt();
                    EvCar car = electric ? parking.Fleet.Take(depart, pick, rules, cityHasChargers) : null;
                    if (parking.AddCarTrip(a, b, depart, stay, car) >= 0)
                    {
                        added++;
                    }

                    continue;
                }

                if (sim.AddTrip(walk ? TravelMode.Walk : TravelMode.Car, from, fromDist, to, toDist, depart) >= 0)
                {
                    added++;
                }
            }

            return added;
        }

        /// <summary>The battery cars of the vehicle packs, as usable Wh and Wh per km, in catalog order.</summary>
        internal static List<(long capacityWh, int whPerKm)> BatteryCars()
        {
            var models = new List<(long, int)>();
            if (AssetCatalog.Current == null)
            {
                return models;
            }

            foreach (CatalogAsset v in AssetCatalog.Current.VehiclesFor("car"))
            {
                VehicleSpec spec = v.Definition.Spec;
                if (spec != null && spec.Primary == EnergySource.Battery && spec.PrimaryPerKm > 0 && spec.PrimaryRangeKm > 0)
                {
                    models.Add(((long)System.Math.Round(spec.PrimaryPerKm * spec.PrimaryRangeKm * 1000), (int)System.Math.Round(spec.PrimaryPerKm * 1000)));
                }
            }

            return models;
        }
    }

    /// <summary>
    /// Chooses where traffic moves every tick (detailed) and where it moves by
    /// events. A command, not a camera setting, because the choice can change
    /// trip times slightly and replays must agree.
    /// </summary>
    public sealed class SetTrafficDetailCommand : ISimCommand
    {
        public readonly DetailMode Mode;

        /// <summary>Min X, min Z, max X, max Z, in map metres, for <see cref="DetailMode.Area"/>.</summary>
        public readonly float4 Area;

        public SetTrafficDetailCommand(DetailMode mode, float4 area = default)
        {
            Mode = mode;
            Area = area;
        }

        public void Apply(EntityManager entityManager, ulong tick) => TrafficSystem.Of(entityManager.World)?.SetDetail(Mode, Area);
    }

    /// <summary>
    /// What one player's cameras look at, for <see cref="DetailMode.Views"/>: up to
    /// <see cref="DetailViews.MaxRectsPerViewer"/> rectangles, snapped
    /// (<see cref="DetailViews.Snap"/>); none clears them. Sent by
    /// <c>TrafficDetailFollower</c> when the views change, never read from a camera
    /// inside the simulation, so every machine and every replay details the same lanes.
    /// The issuer is the viewer, so each player only moves their own views.
    /// </summary>
    public sealed class SetTrafficViewCommand : ISimCommand, IIssuedCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.First(CommandLimits.Given("Rects", Rects), CommandLimits.Count("Rects", Rects, 256));

        public readonly DetailRect[] Rects;

        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        public SetTrafficViewCommand(DetailRect[] rects)
        {
            Rects = rects ?? System.Array.Empty<DetailRect>();
        }

        public void Apply(EntityManager entityManager, ulong tick) => TrafficSystem.Of(entityManager.World)?.SetView(Issuer, Rects);
    }

    /// <summary>Ends the demo grid, or empties the roads of traffic: traffic starts over on the player's roads.</summary>
    public sealed class ClearTrafficCommand : ISimCommand
    {
        public void Apply(EntityManager entityManager, ulong tick) =>
            entityManager.World.GetExistingSystemManaged<TrafficSystem>()?.UseRoads();
    }
}
