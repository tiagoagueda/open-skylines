// Lane types follow the lane model of A/B Street and osm2streets
// (https://github.com/a-b-street/osm2streets), Copyright the A/B Street
// contributors, licensed under the Apache License, Version 2.0 (see
// Assets/ThirdParty/ABStreet/LICENSE.txt). Changed: translated from Rust to C#,
// with surfaces and vehicle masks added for OpenSkylines. The rest of this file
// is MIT, as is OpenSkylines.

using System;

namespace OpenSkylines.Core.Roads.Lanes
{
    /// <summary>What a strip across a road is for. Part of the save format: append only.</summary>
    public enum LaneType : byte
    {
        /// <summary>General traffic: cars, vans, lorries, buses, bikes.</summary>
        Driving,
        /// <summary>Kerbside parking, parallel to the road.</summary>
        Parking,
        /// <summary>For people walking. Walkable both ways whatever its direction.</summary>
        Sidewalk,
        /// <summary>A paved edge on rural roads and motorways; people may walk on it.</summary>
        Shoulder,
        /// <summary>A painted or separated cycle lane.</summary>
        Biking,
        /// <summary>For buses (and taxis where the rules allow) only.</summary>
        Bus,
        /// <summary>The painted middle lane both directions use to wait for a turn.</summary>
        SharedLeftTurn,
        /// <summary>Closed for roadworks.</summary>
        Construction,
        /// <summary>Kerb, bollards or a painted buffer between other strips.</summary>
        Buffer,
        /// <summary>A raised median, often planted. Nothing moves on it.</summary>
        Median,
        /// <summary>Tram or light-rail track in the road.</summary>
        LightRail,
        /// <summary>A street-tree and verge strip.</summary>
        Planting,
        /// <summary>
        /// Railway track on ballast: main-line, commuter, high-speed or metro
        /// trains of the section's gauge (<see cref="CrossSection.TrackGaugeMm"/>).
        /// A segment of only these (and cess) is part of the rail network.
        /// </summary>
        Rail,
    }

    /// <summary>
    /// Direction of a lane relative to its segment. Forward runs from the segment's
    /// Start node to its End node.
    /// </summary>
    public enum LaneDirection : byte
    {
        Forward,
        Backward,
        /// <summary>Both ways (sidewalks, shared turn lanes) or no traffic (buffers, medians).</summary>
        Both,
    }

    /// <summary>Kinds of road user. A lane or a turn carries a mask of the ones allowed on it.</summary>
    [Flags]
    public enum VehicleMask : byte
    {
        None = 0,
        Car = 1 << 0,
        Bus = 1 << 1,
        Lorry = 1 << 2,
        Bike = 1 << 3,
        Pedestrian = 1 << 4,
        Tram = 1 << 5,
        Taxi = 1 << 6,
        /// <summary>Trains: main-line, commuter, high-speed and metro, on railway track.</summary>
        Train = 1 << 7,
        RoadVehicles = Car | Bus | Lorry | Bike | Taxi,
    }

    /// <summary>
    /// Movements a lane allows at the junction it leads into, like OSM's
    /// turn:lanes. None means no marking: every movement the junction offers.
    /// </summary>
    [Flags]
    public enum TurnMask : byte
    {
        None = 0,
        Straight = 1 << 0,
        Left = 1 << 1,
        Right = 1 << 2,
        UTurn = 1 << 3,
        SlightLeft = 1 << 4,
        SlightRight = 1 << 5,
    }

    /// <summary>
    /// Lane changes a lane forbids, like OSM's change:lanes (issue #566): sides
    /// as its drivers see them (a solid line on that side). None: changes
    /// either way, as the road allows. Part of the save format.
    /// </summary>
    [Flags]
    public enum LaneChangeBan : byte
    {
        None = 0,

        /// <summary>No change into the lane on the drivers' left (<c>not_left</c>).</summary>
        Left = 1 << 0,

        /// <summary>No change into the lane on the drivers' right (<c>not_right</c>).</summary>
        Right = 1 << 1,

        /// <summary>No change either way (<c>no</c>).</summary>
        Both = Left | Right,
    }

    /// <summary>What a lane, sidewalk or strip is paved with. Part of the save format: append only.</summary>
    public enum Surface : byte
    {
        Asphalt,
        Concrete,
        /// <summary>Granite or basalt setts (cobblestones).</summary>
        Setts,
        /// <summary>Portuguese pavement: small limestone and basalt cubes in patterns. Sidewalks and squares.</summary>
        Calcada,
        Gravel,
        Dirt,
        /// <summary>Concrete or clay block pavers.</summary>
        Pavers,
        /// <summary>Grass or planting; nothing drives on it.</summary>
        Grass,
        /// <summary>Crushed stone under railway track (and tram track off the street).</summary>
        Ballast,
    }

    /// <summary>How a surface behaves. Values are real-world rules of thumb, tunable by rulesets later.</summary>
    public readonly struct SurfaceInfo
    {
        /// <summary>Fraction of the speed limit a car comfortably drives at on this surface.</summary>
        public readonly float SpeedFactor;
        /// <summary>Tyre grip in the dry and the wet, as a friction coefficient.</summary>
        public readonly float DryGrip;
        public readonly float WetGrip;
        /// <summary>Rolling noise relative to asphalt, in dB.</summary>
        public readonly float NoiseDb;
        /// <summary>Wear per vehicle relative to asphalt (1).</summary>
        public readonly float WearRate;
        /// <summary>Build and yearly upkeep cost per square metre, in the game's currency units (euros).</summary>
        public readonly float BuildCostPerM2;
        public readonly float UpkeepPerM2;
        /// <summary>Whether wheeled vehicles can use it at all.</summary>
        public readonly bool Drivable;

        public SurfaceInfo(float speedFactor, float dryGrip, float wetGrip, float noiseDb, float wearRate,
            float buildCostPerM2, float upkeepPerM2, bool drivable)
        {
            SpeedFactor = speedFactor;
            DryGrip = dryGrip;
            WetGrip = wetGrip;
            NoiseDb = noiseDb;
            WearRate = wearRate;
            BuildCostPerM2 = buildCostPerM2;
            UpkeepPerM2 = upkeepPerM2;
            Drivable = drivable;
        }

        public static SurfaceInfo Of(Surface surface) => surface switch
        {
            Surface.Asphalt => new SurfaceInfo(1.00f, 0.80f, 0.55f, 0f, 1.0f, 45f, 1.2f, true),
            Surface.Concrete => new SurfaceInfo(1.00f, 0.80f, 0.60f, 2f, 0.6f, 70f, 0.8f, true),
            Surface.Setts => new SurfaceInfo(0.70f, 0.65f, 0.40f, 6f, 0.4f, 120f, 1.0f, true),
            Surface.Calcada => new SurfaceInfo(0.50f, 0.60f, 0.30f, 4f, 1.5f, 90f, 2.5f, true),
            Surface.Gravel => new SurfaceInfo(0.60f, 0.55f, 0.45f, 5f, 3.0f, 12f, 1.5f, true),
            Surface.Dirt => new SurfaceInfo(0.45f, 0.50f, 0.25f, 3f, 5.0f, 4f, 1.0f, true),
            Surface.Pavers => new SurfaceInfo(0.85f, 0.70f, 0.50f, 3f, 0.8f, 60f, 1.0f, true),
            Surface.Grass => new SurfaceInfo(0.30f, 0.45f, 0.20f, 0f, 8.0f, 8f, 0.6f, false),
            Surface.Ballast => new SurfaceInfo(0.20f, 0.40f, 0.30f, 4f, 2.0f, 35f, 1.5f, false),
            _ => new SurfaceInfo(1f, 0.8f, 0.55f, 0f, 1f, 45f, 1.2f, true),
        };
    }

    public static class LaneTypes
    {
        /// <summary>Whether vehicles travel along this lane (A/B Street's is_for_moving_vehicles).</summary>
        public static bool IsForMovingVehicles(this LaneType type) =>
            type == LaneType.Driving || type == LaneType.Biking || type == LaneType.Bus || type == LaneType.LightRail || type == LaneType.Rail;

        /// <summary>Track for rail vehicles: tram or railway.</summary>
        public static bool IsTrack(this LaneType type) => type == LaneType.LightRail || type == LaneType.Rail;

        /// <summary>Whether people walk on it.</summary>
        public static bool IsWalkable(this LaneType type) => type == LaneType.Sidewalk || type == LaneType.Shoulder;

        /// <summary>Who may travel along a lane of this type. Rulesets may widen bus lanes to taxis and bikes later.</summary>
        public static VehicleMask Allowed(this LaneType type) => type switch
        {
            LaneType.Driving => VehicleMask.RoadVehicles,
            LaneType.Bus => VehicleMask.Bus | VehicleMask.Taxi,
            LaneType.Biking => VehicleMask.Bike,
            LaneType.LightRail => VehicleMask.Tram,
            LaneType.Rail => VehicleMask.Train,
            LaneType.Sidewalk => VehicleMask.Pedestrian,
            LaneType.Shoulder => VehicleMask.Pedestrian | VehicleMask.Bike,
            LaneType.SharedLeftTurn => VehicleMask.RoadVehicles,
            _ => VehicleMask.None,
        };

        /// <summary>A sensible width for a new lane of this type, in metres.</summary>
        public static float DefaultWidth(this LaneType type) => type switch
        {
            LaneType.Driving => 3.5f,
            LaneType.Parking => 2.2f,
            LaneType.Sidewalk => 2.5f,
            LaneType.Shoulder => 1.5f,
            LaneType.Biking => 1.6f,
            LaneType.Bus => 3.5f,
            LaneType.SharedLeftTurn => 3.0f,
            LaneType.Construction => 3.5f,
            LaneType.Buffer => 0.5f,
            LaneType.Median => 2.0f,
            LaneType.LightRail => 3.2f,
            LaneType.Planting => 1.5f,
            LaneType.Rail => 4.5f,
            _ => 3f,
        };

        /// <summary>The narrowest a lane of this type may be made, in metres.</summary>
        public static float MinWidth(this LaneType type) => type switch
        {
            LaneType.Driving => 2.75f,
            LaneType.Parking => 1.8f,
            LaneType.Sidewalk => 1.2f,
            LaneType.Shoulder => 0.5f,
            LaneType.Biking => 1.0f,
            LaneType.Bus => 3.0f,
            LaneType.SharedLeftTurn => 2.5f,
            LaneType.Buffer => 0.1f,
            LaneType.Median => 0.3f,
            LaneType.LightRail => 2.6f,
            LaneType.Planting => 0.8f,
            LaneType.Rail => 3.4f,
            _ => 0.5f,
        };

        /// <summary>The surface a new lane of this type gets by default.</summary>
        public static Surface DefaultSurface(this LaneType type) => type switch
        {
            LaneType.Sidewalk => Surface.Pavers,
            LaneType.Median => Surface.Grass,
            LaneType.Planting => Surface.Grass,
            LaneType.Buffer => Surface.Concrete,
            LaneType.Rail => Surface.Ballast,
            _ => Surface.Asphalt,
        };
    }
}
