using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Parking for the two map modes (issue #732; <see cref="ParkingLens"/>):
    /// the parking supply as it is now and every finished building's door,
    /// gathered on demand (at most every <see cref="RefreshSeconds"/> of real
    /// time), never in the tick, and never saved.
    /// </summary>
    public static class ParkingLensSession
    {
        /// <summary>Real seconds a built view is used before it is built again.</summary>
        public const float RefreshSeconds = 5f;

        static ParkingLens s_Lens;
        static ParkingSupply s_For;
        static float s_BuiltAt = float.MinValue;

        /// <summary>
        /// The parking view of the city, built again when older than
        /// <see cref="RefreshSeconds"/> or when the supply was rebuilt; null in
        /// a world without transport.
        /// </summary>
        public static ParkingLens Current(EntityManager em)
        {
            ParkingSupply supply = TransportSystem.Of(em.World)?.Parking.Supply;
            if (supply == null) return null;
            if (s_Lens == null || s_For != supply || Time.realtimeSinceStartup - s_BuiltAt >= RefreshSeconds)
            {
                s_Lens = new ParkingLens(supply, Doors(em), ParkingTraffic.MaxWalkMetres);
                s_For = supply;
                s_BuiltAt = Time.realtimeSinceStartup;
            }

            return s_Lens;
        }

        /// <summary>Forgets the built view, so the next <see cref="Current"/> builds it again.</summary>
        public static void Invalidate() => s_Lens = null;

        /// <summary>
        /// Every finished building people live or work in, by persistent id: its
        /// door is the middle of its footprint, where trips to it end.
        /// </summary>
        public static List<ParkingDoor> Doors(EntityManager em)
        {
            var doors = new List<ParkingDoor>();
            using EntityQuery query = em.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PersistentId>() },
                None = new[] { ComponentType.ReadOnly<UnderConstruction>(), ComponentType.ReadOnly<UnderDemolition>() },
            });
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            for (int i = 0; i < buildings.Length; i++)
            {
                Building b = buildings[i];
                if (b.Homes <= 0 && b.Jobs <= 0) continue;
                float2 at = b.Footprint.Centre;
                doors.Add(new ParkingDoor(at.x, at.y, ids[i].Value));
            }

            doors.Sort((a, b) => a.Building.CompareTo(b.Building));
            return doors;
        }

        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Lens = null;
            s_For = null;
            s_BuiltAt = float.MinValue;
        }
    }
}
