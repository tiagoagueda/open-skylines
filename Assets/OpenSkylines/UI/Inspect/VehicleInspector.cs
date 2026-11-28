using System;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Cameras;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Presentation.Cameras;
using OpenSkylines.Presentation.Traffic;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Inspects a vehicle (issue #90): a car, an electric car, a bicycle, a
    /// delivery van or lorry, a bus, trolleybus, tram or train. Picked from
    /// the traffic as drawn (moving vehicles, and a line's vehicles standing
    /// at a stop), it shows the kind and model, the speed against the limit
    /// where it is (or why it stands), how far it still goes; for a line's
    /// vehicle its line, next stop, terminus and load; for an electric car or
    /// a trolleybus its battery; for a delivery what it carries and to whom.
    /// A button has the camera follow it, and <see cref="VehicleRouteView"/>
    /// draws the way it still has to go while the panel is open.
    /// Reads the simulation only.
    /// </summary>
    public sealed class VehicleInspector : IInspector
    {
        public static readonly VehicleInspector Instance = new VehicleInspector();

        /// <summary>Metres added each side of a vehicle when picking, so a thin one is not hard to click.</summary>
        const float PickSlack = 0.6f;

        /// <summary>Where a vehicle is now and what it is, from the traffic and the lines.</summary>
        internal struct Spot
        {
            public TrafficSim Sim;

            /// <summary>The traffic agent driving it, or null while a line's vehicle stands at a stop or in the depot.</summary>
            public TrafficAgent Agent;

            /// <summary>A line's vehicle: its line and run.</summary>
            public BusService.Line Line;
            public BusService.Run Run;

            public AgentProfile Profile;
            public TravelMode Mode;
            public bool Standing;
            public bool InDepot;

            /// <summary>Its front, on the ground or the deck, and the way it faces (unit, level).</summary>
            public float3 Front;
            public float3 Forward;

            /// <summary>The middle of its first car (the whole vehicle unless a train).</summary>
            public float3 Centre => Front - Forward * (FirstCar * 0.5f);

            public float FirstCar => Profile == null ? 4.5f : Profile.Length / math.max(1, Profile.Cars);
        }

        public bool TryPick(EntityManager em, Ray ray, float groundDistance, out InspectTarget target, out float distance)
        {
            target = default;
            distance = float.MaxValue;
            TrafficSim sim = TrafficSystem.Of(em.World);
            if (sim == null)
            {
                return false;
            }

            BusService buses = TransportSystem.Of(em.World)?.Buses;
            bool found = false;
            foreach (int id in sim.Active)
            {
                TrafficAgent agent = sim.Agents[id];
                if (agent.Finished || !agent.IsVehicle)
                {
                    continue;
                }

                float t = Hit(ray, agent.Profile, agent.Mode, back =>
                {
                    sim.GetPoseBehind(agent, back, out float3 p, out float3 dir);
                    return (p, dir);
                });

                if (!InspectMaths.InFrontOfGround(t, groundDistance) || t >= distance)
                {
                    continue;
                }

                distance = t;
                // A line's vehicle is kept by its run: at each stop it leaves the traffic.
                target = buses != null && buses.TryRunOf(id, out BusService.Line line, out int run)
                    ? new InspectTarget(Entity.Null, VehicleFacts.RunTarget(line.Number, run))
                    : new InspectTarget(Entity.Null, id);
                found = true;
            }

            // Buses, trams and trains standing at a stop, where the traffic presenter draws them.
            if (buses != null)
            {
                foreach (BusService.Line line in buses.Lines)
                {
                    for (int i = 0; i < line.Runs.Count; i++)
                    {
                        BusService.Run run = line.Runs[i];
                        if (run.Agent >= 0 || (run.At < 0 && !run.ShortLeg) || run.Lane < 0 || run.Lane >= sim.Network.Lanes.Count || sim.Tick >= run.ReadyTick || line.IsAway(run))
                        {
                            continue;
                        }

                        Polyline path = sim.Network.Lanes[run.Lane].Path;
                        float front = math.clamp(run.Distance, 0f, path.Length);
                        float t = Hit(ray, line.Profile, line.Travel, back =>
                        {
                            float b = math.clamp(front - back, 0f, path.Length);
                            return (path.PointAt(b), path.DirectionAt(b));
                        });

                        if (!InspectMaths.InFrontOfGround(t, groundDistance) || t >= distance)
                        {
                            continue;
                        }

                        distance = t;
                        target = new InspectTarget(Entity.Null, VehicleFacts.RunTarget(line.Number, i));
                        found = true;
                    }
                }
            }

            return found;
        }

        /// <summary>Where a ray first meets a vehicle (each car of a train), or <see cref="InspectMaths.Miss"/>.</summary>
        static float Hit(Ray ray, AgentProfile profile, TravelMode mode, Func<float, (float3 at, float3 dir)> behind)
        {
            (float width, float height) = SizeOf(profile, mode);
            int cars = math.max(1, profile.Cars);
            float car = profile.Length / cars;
            Vector3 o = ray.origin, d = ray.direction;
            float best = InspectMaths.Miss;
            for (int k = 0; k < cars; k++)
            {
                (float3 at, float3 dir) = behind(k * car);
                at = OnGround(at);
                float2 f = math.normalizesafe(dir.xz, new float2(0f, 1f));
                float2 c = at.xz - f * (car * 0.5f);
                float t = InspectMaths.RayBox(o.x, o.y, o.z, d.x, d.y, d.z, c.x, c.y, f.x, f.y, width * 0.5f + PickSlack, car * 0.5f, at.y, at.y + height);
                if (t != InspectMaths.Miss && (best == InspectMaths.Miss || t < best))
                {
                    best = t;
                }
            }

            return best;
        }

        /// <summary>Rough width and height of a vehicle, metres, for picking and the camera.</summary>
        internal static (float width, float height) SizeOf(AgentProfile profile, TravelMode mode) => mode switch
        {
            TravelMode.Bike => (0.8f, 1.8f),
            TravelMode.Train => (3f, 4.2f),
            TravelMode.Tram => (2.65f, 3.6f),
            TravelMode.Bus => (2.55f, 3.3f),
            _ => profile == null ? (1.85f, 1.6f)
                : profile.Length >= AgentProfile.HeavyFromLength ? (2.55f, 3.8f)
                : profile.Length >= 5.5f ? (2.1f, 2.6f)
                : (1.85f, 1.6f),
        };

        /// <summary>On the ground, or up on a viaduct at the lane's own height (as the traffic presenter draws it).</summary>
        internal static float3 OnGround(float3 p)
        {
            float ground = MapSession.GroundHeight(p.x, p.z);
            p.y = p.y - ground > RoadEngineering.ViaductFrom * 0.5f ? p.y : ground;
            return p;
        }

        public bool Exists(EntityManager em, in InspectTarget target) => Locate(em.World, target.Id, out _);

        /// <summary>Finds a vehicle by its target id: a traffic agent still on its trip, or a line's run still running.</summary>
        internal static bool Locate(World world, long id, out Spot spot)
        {
            spot = default;
            TrafficSim sim = TrafficSystem.Of(world);
            spot.Sim = sim;
            if (VehicleFacts.IsRun(id))
            {
                (int number, int index) = VehicleFacts.RunOf(id);
                BusService.Line line = TransportSystem.Of(world)?.Buses?.LineByNumber(number);
                if (line == null || index < 0 || index >= line.Runs.Count)
                {
                    return false;
                }

                BusService.Run run = line.Runs[index];
                spot.Line = line;
                spot.Run = run;
                spot.Profile = line.Profile;
                spot.Mode = line.Travel;
                if (sim != null && run.Agent >= 0 && run.Agent < sim.Agents.Count && !sim.Agents[run.Agent].Finished)
                {
                    spot.Agent = sim.Agents[run.Agent];
                    spot.Profile = spot.Agent.Profile;
                    Pose(sim, spot.Agent, ref spot);
                }
                else if (sim != null && run.Lane >= 0 && run.Lane < sim.Network.Lanes.Count)
                {
                    Polyline path = sim.Network.Lanes[run.Lane].Path;
                    float d = math.clamp(run.Distance, 0f, path.Length);
                    spot.Standing = true;
                    spot.Front = OnGround(path.PointAt(d));
                    spot.Forward = Level(path.DirectionAt(d));
                }
                else
                {
                    spot.InDepot = true;
                }

                return true;
            }

            if (sim == null || id < 0 || id >= sim.Agents.Count)
            {
                return false;
            }

            TrafficAgent agent = sim.Agents[(int)id];
            if (agent.Finished || !agent.IsVehicle || agent.Route == null)
            {
                return false;
            }

            spot.Agent = agent;
            spot.Profile = agent.Profile;
            spot.Mode = agent.Mode;
            Pose(sim, agent, ref spot);
            return true;
        }

        static void Pose(TrafficSim sim, TrafficAgent agent, ref Spot spot)
        {
            sim.GetPose(agent, out float3 p, out float3 dir);
            spot.Front = OnGround(p);
            spot.Forward = Level(dir);
        }

        internal static float3 Level(float3 dir)
        {
            float2 f = math.normalizesafe(dir.xz, new float2(0f, 1f));
            return new float3(f.x, 0f, f.y);
        }

        /// <summary>What a located vehicle is.</summary>
        internal static VehicleKind KindOf(World world, in Spot spot)
        {
            if (spot.Line != null)
            {
                return VehicleFacts.OfTransit(spot.Line.Mode);
            }

            TrafficAgent agent = spot.Agent;
            switch (agent.Mode)
            {
                case TravelMode.Bike: return VehicleKind.Bicycle;
                case TravelMode.Train: return VehicleKind.Train;
                case TravelMode.Tram: return VehicleKind.Tram;
                case TravelMode.Bus: return VehicleKind.Bus;
            }

            TrafficFreightCarrier freight = world.GetExistingSystemManaged<TrafficSystem>()?.Freight;
            if (freight != null && freight.TryOnBoard(agent.Id, out TrafficFreightCarrier.OnBoard load))
            {
                return VehicleFacts.OfDelivery(load.Load.Vehicle);
            }

            ParkingTraffic parking = TransportSystem.Of(world)?.Parking;
            if (parking != null && parking.TryCarTrip(agent.Id, out ParkingTraffic.CarTripView trip) && trip.Car != null)
            {
                return VehicleKind.ElectricCar;
            }

            return (agent.Profile.ClassFor(agent.Mode) & VehicleClasses.Lorry) != 0 ? VehicleKind.Lorry : VehicleKind.Car;
        }

        public void Fill(EntityManager em, in InspectTarget target, InspectView view)
        {
            World world = em.World;
            if (!Locate(world, target.Id, out Spot spot))
            {
                return;
            }

            VehicleRouteView.Ensure();
            VehicleKind kind = KindOf(world, spot);
            string model = ModelName(world, spot, kind);
            view.Title(IconOf(kind), Translations.T(VehicleFacts.Name(kind)), model);

            OnTheWay(spot, view);
            if (spot.Line != null)
            {
                Transit(world, spot, view);
            }
            else if (kind == VehicleKind.Van || kind == VehicleKind.Lorry || kind == VehicleKind.ArticulatedLorry)
            {
                Freight(world, spot, view);
            }
            else if (kind == VehicleKind.Car || kind == VehicleKind.ElectricCar)
            {
                Car(world, spot, view);
            }

            FollowRow(target, kind, spot, view);
        }

        /// <summary>Speed against the limit (or why it stands), how far it still goes, and how long it has been on its way.</summary>
        static void OnTheWay(in Spot spot, InspectView view)
        {
            view.Section(IconKind.Traffic, Translations.T("On its way"));
            if (spot.InDepot)
            {
                view.Row(IconKind.BusDepot, Translations.T("In the depot"));
                return;
            }

            if (spot.Standing)
            {
                BusService.Run run = spot.Run;
                if (run.ShortLeg)
                {
                    view.Row(IconKind.Wait, Translations.T("Waiting at a passing place for the single track ahead"), null, FactTone.Warning);
                }
                else if (run.At >= 0 && run.At < spot.Line.Round.Count)
                {
                    int stop = StopNumber(spot.Line, run.At);
                    view.Row(IconKind.BusStop, stop > 0 ? Translations.T("At stop {0}", stop) : Translations.T("At a stop"),
                        Translations.T("Passengers get off and on while it stands"));
                }

                return;
            }

            TrafficSim sim = spot.Sim;
            TrafficAgent agent = spot.Agent;
            RouteStep step = agent.CurrentStep;
            float limit = sim.Network.SpeedLimitOf(step.Traversable, agent.Mode, agent.Profile.IsHeavy(agent.Mode));
            float speed = agent.Spawned ? agent.CurrentSpeed : 0f;
            string waiting = speed < VehicleFacts.Standing ? VehicleFacts.Waiting((int)agent.Waiting) : null;
            if (!agent.Spawned)
            {
                view.Row(IconKind.Wait, Translations.T("About to set off"));
            }
            else if (waiting != null)
            {
                view.Row(IconKind.Wait, Translations.T(waiting), Translations.T("Limit here: {0}", Kmh(limit)), FactTone.Warning);
            }
            else if (spot.Run != null && spot.Run.WaitingSince != BusService.NotWaiting && speed < VehicleFacts.Standing)
            {
                view.Row(IconKind.Wait, Translations.T("Held at a signal: the track ahead is taken"), null, FactTone.Warning);
            }
            else if (speed < VehicleFacts.Standing)
            {
                view.Row(IconKind.Wait, Translations.T("Standing in a queue"), Translations.T("Limit here: {0}", Kmh(limit)), FactTone.Warning);
            }
            else
            {
                view.Row(IconKind.Pace, Translations.T("{0}, limit {1}", Kmh(speed), Kmh(limit)),
                    Translations.T("Its speed now, and the limit where it is for a vehicle like it"), VehicleFacts.SpeedTone(speed, limit));
            }

            float left = RemainingMetres(sim, agent);
            double seconds = sim.Tick > agent.SpawnTick ? (sim.Tick - agent.SpawnTick) / (double)SimConstants.TicksPerSecond : 0.0;
            view.Row(IconKind.Ruler, Translations.T("{0} still to go", DisplayUnits.Length(left)),
                Translations.T("On its way for {0} min", DisplayUnits.Number(seconds / 60.0, "0")));
        }

        static string Kmh(float metresPerSecond) => DisplayUnits.Speed(metresPerSecond * 3.6);

        /// <summary>Metres from where it is to the end of its route.</summary>
        internal static float RemainingMetres(TrafficSim sim, TrafficAgent agent)
        {
            Route route = agent.Route;
            if (route == null || route.Steps.Count == 0)
            {
                return 0f;
            }

            float d = sim.CurrentDistance(agent);
            if (agent.OnLastStep)
            {
                return math.max(0f, route.EndOffset - d);
            }

            float left = sim.Network.LengthOf(agent.CurrentStep.Traversable) - d;
            for (int i = agent.Step + 1; i < route.Steps.Count - 1; i++)
            {
                left += sim.Network.LengthOf(route.Steps[i].Traversable);
            }

            return math.max(0f, left + route.EndOffset);
        }

        /// <summary>A line's vehicle: the line, the next stop and the terminus it heads for, the load, a trolleybus's battery.</summary>
        static void Transit(World world, in Spot spot, InspectView view)
        {
            BusService.Line line = spot.Line;
            BusService.Run run = spot.Run;
            if (line.Freight)
            {
                // A freight train (#207): the goods it carries, not a line's passengers.
                long kg = TransportSystem.Of(world)?.Buses?.FreightAboardKg(line, run) ?? 0;
                view.Section(IconKind.Freight, Translations.T("Freight train"));
                view.Row(IconKind.Box, Translations.T("{0} t of goods on board, room for {1} t", DisplayUnits.Number(kg / 1000.0, "0.#"), DisplayUnits.Number(RailFreight.TrainKg / 1000.0, "0.#")),
                    Translations.T("{0} container wagons; it runs between its yard in town and the railway out of the map", RailFreight.Wagons));
                return;
            }

            string label = string.IsNullOrEmpty(line.Def?.Label) ? line.Number.ToString(Translations.Culture) : line.Def.Label;
            view.Section(IconKind.BusLine, Translations.T("Line {0}", label));
            if (line.Operator != null)
            {
                view.Row(IconKind.Briefcase, Translations.T("Run by: {0}", Translations.T(line.Operator.Name)));
            }

            int count = line.Round.Count;
            if (!spot.InDepot && count > 0)
            {
                // Moving: the place after the one it left; standing: the place after this one.
                int next = VehicleFacts.NextPlace(run.At, count);
                int towards = VehicleFacts.Towards(next, count, line.Termini);
                int nextStop = StopNumber(line, next);
                if (run.FromDepot && spot.Agent != null)
                {
                    view.Row(IconKind.BusDepot, Translations.T("Out of the depot to stop {0}, empty", nextStop));
                }
                else if (nextStop > 0)
                {
                    view.Row(IconKind.BusStop, Translations.T("Next: stop {0}", nextStop),
                        towards >= 0 ? Translations.T("Towards stop {0}", StopNumber(line, towards)) : null);
                }
            }

            TransitVehicleType type = line.Type;
            int passengers = run.Load.Passengers;
            int seats = type?.Seats ?? 0;
            int capacity = type?.Capacity ?? 0;
            view.Row(IconKind.Residents, capacity > 0 ? Translations.T("{0} on board, room for {1}", passengers, capacity) : Translations.N(passengers, "{0} passenger on board", "{0} passengers on board"),
                Translations.T("{0} seats; the rest stand", seats), VehicleFacts.LoadTone(passengers, seats, capacity));

            if (run.Battery.HasBattery)
            {
                int permille = (int)((long)run.Battery.ChargeMetres * 1000 / run.Battery.RangeMetres);
                view.Row(IconKind.Battery, Translations.T("Battery {0}, {1} off the wires", DisplayUnits.Permille(permille), DisplayUnits.Length(run.Battery.ChargeMetres)),
                    Translations.T("It charges under the overhead wires and runs on the battery where there are none"), VehicleFacts.BatteryTone(permille));
            }

            if (!line.Powered)
            {
                view.Row(IconKind.Electric, Translations.T("No power on the line"), null, FactTone.Bad);
            }
        }

        static int StopNumber(BusService.Line line, int place) =>
            place < 0 || place >= line.Round.Count ? 0 : VehicleFacts.StopNumber(line.Round[place].Key, line.Def?.Outbound, line.Def?.Return);

        /// <summary>A delivery: the goods and their weight, and who they are for.</summary>
        static void Freight(World world, in Spot spot, InspectView view)
        {
            TrafficFreightCarrier freight = world.GetExistingSystemManaged<TrafficSystem>()?.Freight;
            if (freight == null || !freight.TryOnBoard(spot.Agent.Id, out TrafficFreightCarrier.OnBoard load))
            {
                return;
            }

            view.Section(IconKind.Freight, Translations.T("Delivery"));
            EconomyWorld economy = EconomySession.Current;
            string goods = Translations.T(VehicleFacts.Cargo(load.Cargo));
            if (economy != null && economy.TryGetShipment(load.Shipment, out Shipment shipment)
                && economy.Catalog?.Goods != null && shipment.Good >= 0 && shipment.Good < economy.Catalog.Goods.Count)
            {
                goods = Translations.T(economy.Catalog.Goods[shipment.Good].Name);
            }

            view.Row(IconKind.Box, Translations.T("{0}: {1} t", goods, DisplayUnits.Number(load.Load.MassKg / 1000.0, "0.#")),
                Translations.T("{0}, up to {1} t", Translations.T(VehicleFacts.Cargo(load.Cargo)), DisplayUnits.Number(Deliveries.PayloadKg(load.Load.Vehicle) / 1000.0, "0.#")));

            Firm firm = null;
            if (economy != null && load.ToFirm >= 0)
            {
                foreach (Firm f in economy.Firms)
                {
                    if (f.Id == load.ToFirm)
                    {
                        firm = f;
                        break;
                    }
                }
            }

            if (firm != null)
            {
                view.Row(IconKind.Briefcase, Translations.T("For: {0}", firm.Industry != null ? Translations.T(firm.Industry.Name) : Translations.T("a firm")));
            }
            else if (load.LinkId >= 0)
            {
                view.Row(IconKind.Export, Translations.T("Leaving the map: for a buyer outside the city"));
            }
        }

        /// <summary>A car: its parking where it goes, and an electric car's battery.</summary>
        static void Car(World world, in Spot spot, InspectView view)
        {
            ParkingTraffic parking = TransportSystem.Of(world)?.Parking;
            if (parking == null || !parking.TryCarTrip(spot.Agent.Id, out ParkingTraffic.CarTripView trip))
            {
                return;
            }

            view.Section(IconKind.SurfaceParking, Translations.T("Trip"));
            if (trip.ChargingStop)
            {
                view.Row(IconKind.Battery, Translations.T("Stopping to charge on the way"), null, FactTone.Warning);
            }

            view.Row(IconKind.SurfaceParking, trip.HasBay ? Translations.T("A parking space waits where it goes") : Translations.T("No parking space found where it goes"),
                trip.HasBay ? null : Translations.T("It will park in the street or circle for a space"), trip.HasBay ? FactTone.Normal : FactTone.Warning);

            if (trip.Car != null)
            {
                int permille = trip.Car.Permille;
                view.Row(IconKind.Battery, Translations.T("Battery {0}, {1} range", DisplayUnits.Permille(permille), DisplayUnits.Length(trip.Car.RangeMetres)),
                    Translations.T("Charge when it set off on this trip"), VehicleFacts.BatteryTone(permille));
                if (trip.Strands)
                {
                    view.Row(IconKind.Warning, Translations.T("Will run flat before it arrives"), null, FactTone.Bad);
                }
            }
        }

        /// <summary>The camera: follow it, or stop following it.</summary>
        static void FollowRow(InspectTarget target, VehicleKind kind, in Spot spot, InspectView view)
        {
            RtsCameraController camera = UnityEngine.Object.FindAnyObjectByType<RtsCameraController>();
            if (camera == null || spot.InDepot)
            {
                return;
            }

            bool following = camera.Target is VehicleCameraTarget followed && followed.Id == target.Id;
            VisualElement row = view.Row(IconKind.Follow, following ? Translations.T("The camera follows it") : Translations.T("Follow it with the camera"));
            long id = target.Id;
            string name = VehicleFacts.Name(kind);
            row.Add(following
                ? Ui.Button("Stop", camera.StopFollowing)
                : Ui.Button("Follow", () => camera.Follow(new VehicleCameraTarget(id, name))));
        }

        /// <summary>The model it is drawn as: a line's vehicle type, else the package model the traffic presenter picks for it.</summary>
        static string ModelName(World world, in Spot spot, VehicleKind kind)
        {
            if (spot.Line?.Type != null)
            {
                return Translations.T(spot.Line.Type.Name);
            }

            AgentProfile profile = spot.Profile;
            if (profile == null || spot.Agent == null)
            {
                return null;
            }

            CatalogAsset model = profile.AssetKey != null ? AssetCatalog.Current.Find(profile.AssetKey) : null;
            if (model == null)
            {
                CatalogAsset[] models = TrafficPresenter.ModelsFor(profile);
                if (kind == VehicleKind.ElectricCar)
                {
                    CatalogAsset[] electric = Array.FindAll(models, m => m.Definition.Spec != null && m.Definition.Spec.Primary == EnergySource.Battery);
                    if (electric.Length > 0) models = electric;
                }

                // As the traffic presenter picks it, so the panel names the model on screen.
                if (models.Length > 0) model = models[(int)(math.hash(new int2(spot.Agent.Id, 0x5EED)) % (uint)models.Length)];
            }

            return model != null && !string.IsNullOrEmpty(model.Definition.Name) ? Translations.T(model.Definition.Name) : null;
        }

        static IconKind IconOf(VehicleKind kind) => kind switch
        {
            VehicleKind.Bicycle => IconKind.Person,
            VehicleKind.Van or VehicleKind.Lorry or VehicleKind.ArticulatedLorry => IconKind.Freight,
            VehicleKind.Bus => IconKind.BusLine,
            VehicleKind.Trolleybus => IconKind.Electric,
            VehicleKind.Coach => IconKind.Coach,
            VehicleKind.Tram => IconKind.Tram,
            VehicleKind.Train => IconKind.Train,
            VehicleKind.ElectricCar => IconKind.Battery,
            _ => IconKind.Traffic,
        };
    }

    /// <summary>
    /// A vehicle the camera follows, found again every frame by its inspect
    /// target id (a traffic agent, or a line's run, which keeps its identity
    /// from stop to stop). Gone when its trip ends or it is back in the depot.
    /// </summary>
    public sealed class VehicleCameraTarget : ICameraTarget, ITrafficAgentTarget
    {
        public readonly long Id;
        readonly string m_Name;
        int m_Frame = -1;
        bool m_Valid;
        float3 m_Position;
        float3 m_Forward = new float3(0f, 0f, 1f);
        float m_Height = 1.6f;
        float m_Eyes = 1.2f;
        int m_Agent = -1;

        public VehicleCameraTarget(long id, string englishName)
        {
            Id = id;
            m_Name = englishName;
        }

        public string Name => m_Name;
        public CameraTargetKind Kind => CameraTargetKind.Vehicle;

        public bool IsValid
        {
            get
            {
                Refresh();
                return m_Valid;
            }
        }

        public float3 Position
        {
            get
            {
                Refresh();
                return m_Position;
            }
        }

        public float3 Forward
        {
            get
            {
                Refresh();
                return m_Forward;
            }
        }

        public float Height
        {
            get
            {
                Refresh();
                return m_Height;
            }
        }

        /// <summary>The traffic agent driving it now, or -1 while it stands at a stop (hidden in the Eyes view).</summary>
        public int TrafficAgent
        {
            get
            {
                Refresh();
                return m_Valid && m_Agent >= 0 ? m_Agent : -1;
            }
        }

        public float EyeHeight
        {
            get
            {
                Refresh();
                return m_Eyes;
            }
        }

        void Refresh()
        {
            if (m_Frame == Time.frameCount)
            {
                return;
            }

            m_Frame = Time.frameCount;
            World world = World.DefaultGameObjectInjectionWorld;
            VehicleInspector.Spot s = default;
            m_Valid = world != null && world.IsCreated && VehicleInspector.Locate(world, Id, out s) && !s.InDepot;
            if (!m_Valid)
            {
                return;
            }

            m_Agent = s.Agent != null ? s.Agent.Id : -1;
            m_Position = s.Centre;
            m_Forward = s.Forward;
            (_, float height) = VehicleInspector.SizeOf(s.Profile, s.Mode);
            m_Height = height;
            m_Eyes = s.Mode == TravelMode.Bike ? 1.6f : s.Mode == TravelMode.Car && height < 2f ? 1.2f : 2.3f;
        }
    }
}
