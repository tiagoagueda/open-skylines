using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Transport
{
    /// <summary>
    /// Draws the passenger helicopters flying their shuttle lines (issue #425,
    /// <see cref="HeliShuttleSystem"/>): every flight of a line's timetable in
    /// the air now (<see cref="HeliFlights.InAir"/>), on the straight line
    /// between its pads, climbing off one and coming down onto the other,
    /// nosed down a little in cruise, its rotors turning with the movement
    /// clock. The model is the line's craft (<see cref="HelicopterServiceType.VehicleAsset"/>);
    /// nothing is drawn without it. Charter lines fly no timetable and are
    /// not drawn. Reads the simulation only.
    /// </summary>
    public sealed class HeliShuttleView : MonoBehaviour
    {
        /// <summary>How far a shuttle noses down in cruise, degrees.</summary>
        const float CruisePitch = 6f;

        readonly List<HeliInAir> m_InAir = new List<HeliInAir>();
        Dictionary<long, HeliPad> m_Pads = new Dictionary<long, HeliPad>();
        float m_NextPads;
        World m_World;
        EntityQuery m_Clock;

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated || !MapSession.HasMap) return;
            HeliShuttleSystem system = HeliShuttleSystem.Of(world);
            if (system == null || system.Lines.Count == 0) return;
            EntityManager em = world.EntityManager;
            if (world != m_World)
            {
                m_World = world;
                m_Clock = em.CreateEntityQuery(typeof(SimClock));
                m_NextPads = 0f;
            }

            if (!m_Clock.TryGetSingleton(out SimClock clock)) return;
            // The pads move only when assets are placed or airports built: looked up again once a second.
            if (Time.unscaledTime >= m_NextPads)
            {
                m_NextPads = Time.unscaledTime + 1f;
                m_Pads = system.Pads(em, out _);
            }

            long ms = clock.CalendarMs - GameCalendar.FloorDiv(clock.CalendarMs, GameCalendar.MsPerDay) * GameCalendar.MsPerDay;
            double minute = ms / 60_000.0;
            ModelPose pose = ModelPose.Standing(clock);
            AssetCatalog catalog = AssetCatalog.Current;
            foreach (HeliLine line in system.Lines.Lines)
            {
                if (!line.Flying || !m_Pads.TryGetValue(line.FromPad, out HeliPad from) || !m_Pads.TryGetValue(line.ToPad, out HeliPad to)) continue;
                HelicopterServiceType type = TransportContent.Current.Helicopters.Find(line.TypeId);
                CatalogAsset model = type != null ? catalog?.Find(type.VehicleAsset) : null;
                if (model == null) continue;
                m_InAir.Clear();
                // Along its route (#425): round the dense town by a corridor, or higher over it.
                HeliRoute route = line.Route != null && line.Route.Ok && line.Route.Points.Count >= 2 ? line.Route : null;
                HeliFlights.InAir(type, line.FlightKm(from, to), minute, m_InAir, route?.ExtraMinutes ?? 0f);
                float liftScale = route != null ? route.CruiseM / HeliFlights.CruiseHeightM : 1f;
                foreach (HeliInAir f in m_InAir)
                {
                    HeliPad a = f.Outbound ? from : to, b = f.Outbound ? to : from;
                    float ya = MapSession.GroundHeight(a.X, a.Z) + a.HeightM, yb = MapSession.GroundHeight(b.X, b.Z) + b.HeightM;
                    float s = (float)f.Share;
                    float lift = f.Lift * liftScale;
                    var at = new Vector3(math.lerp(a.X, b.X, s), math.lerp(ya, yb, s) + lift, math.lerp(a.Z, b.Z, s));
                    float yaw = math.degrees(math.atan2(b.X - a.X, b.Z - a.Z));
                    if (route != null)
                    {
                        (float rx, float rz, float heading) = route.At(f.Outbound ? s : 1.0 - s);
                        at.x = rx;
                        at.z = rz;
                        yaw = math.degrees(heading) + (f.Outbound ? 0f : 180f);
                    }

                    // Never through the ground between the pads.
                    at.y = math.max(at.y, MapSession.GroundHeight(at.x, at.z) + lift * 0.5f);
                    float pitch = CruisePitch * math.saturate(f.Lift / HeliFlights.CruiseHeightM);
                    AssetModels.Draw(model.Key, Matrix4x4.TRS(at, Quaternion.Euler(pitch, yaw, 0f), Vector3.one), pose);
                }
            }
        }
    }
}
