using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Fishing;
using OpenSkylines.Core.Shipping;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Presentation.Terrain;
using OpenSkylines.Simulation.Shipping;
using OpenSkylines.Simulation.Zoning;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Transport
{
    /// <summary>
    /// Draws the fishing fleets' trawlers (issue #218, <see cref="FishingTrips"/>):
    /// moored at the landing place, steaming out to the grounds when the
    /// fleet opens, trawling, and back by closing time; in on days off, in an
    /// outage and in gales. Boats follow the waterway network's route for a
    /// trawler (#214), so they go round headlands. Each fleet's day is worked
    /// out once a game day (where it lands, where each boat fishes, its
    /// course), or again when the weather, the fleets or the network change.
    /// Reads the simulation only.
    /// </summary>
    public sealed class FishingFleetView : MonoBehaviour
    {
        const string TrawlerId = "core.europe-vehicles/fishing-trawler";

        /// <summary>Most boats drawn for one fleet.</summary>
        const int MaxBoatsDrawn = 12;

        // Each fleet's boats' trips today.
        readonly List<FishingTrip[]> m_Fleets = new();
        long m_Day = long.MinValue;
        int m_SeaWork = -1;
        int m_FirmCount = -1;
        uint m_NetworkRevision;
        WaterwayNetwork m_Network;

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            EconomyWorld economy = EconomySession.Current;
            if (world == null || !world.IsCreated || economy == null || !MapSession.HasMap) return;

            using EntityQuery clockQuery = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            if (!clockQuery.TryGetSingleton(out SimClock clock)) return;

            FishingGrounds grounds = FishingSession.Current;
            if (grounds == null) return;

            // A fleet's day changes with the day, the weather and the fleets themselves.
            int seaWork = economy.WeatherSeaWorkPermille;
            int firms = economy.Firms.Count;
            WaterwayNetwork network = ShippingSession.Network;
            uint networkRevision = network?.Revision ?? 0u;
            if (clock.DayNumber != m_Day || seaWork != m_SeaWork || firms != m_FirmCount || network != m_Network || networkRevision != m_NetworkRevision)
            {
                Plan(economy, grounds, network, clock.DayNumber, seaWork);
                m_Day = clock.DayNumber;
                m_SeaWork = seaWork;
                m_FirmCount = firms;
                m_Network = network;
                m_NetworkRevision = networkRevision;
            }

            TerrainMap map = MapSession.Current;
            float sea = TideClock.SeaLevelNow(map.Definition);
            double minute = clock.MsOfDay / 60_000.0;
            foreach (FishingTrip[] trips in m_Fleets)
            {
                for (int b = 0; b < trips.Length; b++)
                {
                    BoatPosition at = FishingTrips.At(trips[b], b, minute);
                    var xz = new float2(at.X, at.Z);
                    float surface = map.WaterSurfaceAt(xz);
                    float y = float.IsNaN(surface) || map.Definition.IsTidal(surface) ? sea : surface;
                    AssetModels.Draw(TrawlerId, new Vector3(at.X, y, at.Z), AssetModels.YawOf(new float2(at.HeadingX, at.HeadingZ)));
                }
            }
        }

        void Plan(EconomyWorld economy, FishingGrounds grounds, WaterwayNetwork network, long day, int seaWork)
        {
            m_Fleets.Clear();
            IFishingHarbours harbours = FishingSession.Harbours;
            int dayOfWeek = OpeningHours.DayOfWeek(day);
            foreach (Firm f in economy.Firms)
            {
                if (f.State != FirmState.Active || f.Industry?.Resource != FishingGrounds.Resource) continue;
                if (!grounds.TryLanding(harbours, f.Position.X, f.Position.Z, f.FloorAreaM2, out float lx, out float lz)) continue;
                int boats = Mathf.Min(MaxBoatsDrawn, FishingTrips.BoatsFor(f.Workers));
                if (boats == 0) continue;
                int sailing = f.WorkPermille > 0 ? FishingTrips.BoatsAtSea(boats, seaWork) : 0;
                OpeningHours hours = f.Hours;
                var trips = new FishingTrip[boats];
                for (int b = 0; b < boats; b++)
                {
                    float sx = lx, sz = lz;
                    bool goes = b < sailing && grounds.TryFishingSpot(lx, lz, FishingGrounds.ReachMetres, b, out sx, out sz);
                    // Out and back along the waterway network for a trawler (#214), round the headlands.
                    trips[b] = goes
                        ? FishingTrips.Plan(hours, dayOfWeek, true, b, FishingTrips.Course(network, ShippingSession.Traffic, lx, lz, sx, sz))
                        : FishingTrips.Plan(hours, dayOfWeek, false, b, lx, lz, lx, lz);
                }

                m_Fleets.Add(trips);
            }
        }
    }
}
