using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Singleton for car parks, depots, stops and bus lines as a whole.
    /// <see cref="Version"/> changes on every edit, so traffic knows to
    /// rebuild the parking supply and the bus runs.
    /// </summary>
    public struct TransportNetworks : IComponentData
    {
        public uint Version;

        /// <summary>Number the next bus line gets (1, 2, 3...).</summary>
        public int NextLineNumber;
    }

    /// <summary>A placed car park, bus depot or bus stop.</summary>
    public struct TransportFacility : IComponentData
    {
        /// <summary>Type id from <see cref="TransportCatalog"/>.</summary>
        public FixedString64Bytes Type;

        /// <summary>Centre of the footprint, on the ground.</summary>
        public float3 Position;

        /// <summary>Rotation about the vertical, radians; the front (the entrance) faces the rotated +Z.</summary>
        public float Yaw;

        /// <summary>Car parks: levels as built (basement levels for an underground car park).</summary>
        public byte Levels;

        /// <summary>What it cost to build, cents (0 when the editor placed it).</summary>
        public long CostCents;

        public readonly float2 Forward => new float2(math.sin(Yaw), math.cos(Yaw));

        /// <summary>The footprint on the map.</summary>
        public readonly Rect2 Footprint(TransportFacilityType type) =>
            new Rect2(Position.xz, Forward, new float2(type.Width, type.Depth) * 0.5f);

        /// <summary>Where vehicles and people go in and out: the middle of the front edge.</summary>
        public readonly float2 Entrance(TransportFacilityType type) => Position.xz + Forward * (type.Depth * 0.5f);
    }

    /// <summary>
    /// A bus line: buses leave a depot and run round its stops in order, from
    /// the last stop back to the first, as a loop (list the stops on both
    /// sides of the street for a line that runs there and back). The player
    /// sets how many buses run; timetables, fares and passengers come later.
    /// </summary>
    public struct BusLine : IComponentData
    {
        /// <summary>Shown to the player: line 1, line 2...</summary>
        public int Number;

        public Entity Depot;

        /// <summary>Buses the line runs, at most what its depot has free.</summary>
        public int Buses;
    }

    /// <summary>The stops of a <see cref="BusLine"/>, in order.</summary>
    [InternalBufferCapacity(8)]
    public struct BusLineStop : IBufferElementData
    {
        public Entity Stop;
    }
}
