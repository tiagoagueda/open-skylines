using System.Collections.Generic;
using OpenSkylines.Core.Air;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Simulation.Transport;
using UnityEngine;

namespace OpenSkylines.Presentation.Transport
{
    /// <summary>
    /// Draws the planes (issue #220) where the air traffic has them
    /// (<see cref="AirTrafficSession.Traffic"/>): their models on the stands,
    /// taxiing, rolling, climbing out and coming in, nose up a little as they
    /// rotate and in the climb, banked in the turns. A plane whose model is not
    /// loaded yet is drawn as a grey stand-in of its size. Reads the
    /// simulation only.
    /// </summary>
    public sealed class AircraftView : MonoBehaviour
    {
        const int Batch = 1023;

        /// <summary>Nose up as it rotates over the last part of the take-off run, and in the climb, degrees.</summary>
        const float RotateDegrees = 8f, ClimbAttitudeDegrees = 3f;

        /// <summary>Most bank in a turn, degrees.</summary>
        const float MaxBankDegrees = 25f;

        readonly Matrix4x4[] m_Buffer = new Matrix4x4[Batch];
        readonly Dictionary<long, Airfield> m_ById = new Dictionary<long, Airfield>();
        int m_Version = -1;
        Mesh m_Cube;
        Material m_StandIn;

        void Awake()
        {
            m_Cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            m_StandIn = CityMaterials.Lit(new Color(0.86f, 0.87f, 0.9f), 0.4f);
        }

        void LateUpdate()
        {
            IReadOnlyList<Aircraft> planes = AirTrafficSession.Traffic.Aircraft;
            if (planes.Count == 0)
            {
                return;
            }

            if (m_Version != AirTrafficSession.Version)
            {
                m_Version = AirTrafficSession.Version;
                m_ById.Clear();
                foreach (Airfield f in AirTrafficSession.Airfields) m_ById[f.Id] = f;
            }

            int n = 0;
            foreach (Aircraft a in planes)
            {
                if (a.Type == null || !m_ById.TryGetValue(a.AirfieldId, out Airfield f))
                {
                    continue;
                }

                Matrix4x4 world = WorldOf(a, f);
                if (AssetModels.Draw(a.Type.Key, world))
                {
                    continue;
                }

                // A fuselage-and-wings stand-in until the model is loaded.
                m_Buffer[n++] = world * Matrix4x4.TRS(new Vector3(0f, 2.5f, 0f), Quaternion.identity, new Vector3(4f, 4f, (float)a.Type.Length));
                m_Buffer[n++] = world * Matrix4x4.TRS(new Vector3(0f, 2f, 0f), Quaternion.identity, new Vector3((float)a.Type.Wingspan, 0.6f, 5f));
                if (n >= Batch - 1)
                {
                    GraphicsGuard.RenderMeshInstanced(new RenderParams(m_StandIn), m_Cube, 0, m_Buffer, n);
                    n = 0;
                }
            }

            if (n > 0)
            {
                GraphicsGuard.RenderMeshInstanced(new RenderParams(m_StandIn), m_Cube, 0, m_Buffer, n);
            }
        }

        /// <summary>The plane's model matrix: its pose on the path, with the attitude of its phase.</summary>
        static Matrix4x4 WorldOf(Aircraft a, Airfield f)
        {
            FlightPose p = a.PoseOn(f);
            float pitch = (float)(p.Pitch * Mathf.Rad2Deg), bank = 0f;
            if (a.Phase == FlightPhase.TakeOffRoll && a.Path != null && a.Path.Length > 0)
            {
                // The nose comes up over the last tenth of the run.
                float t = Mathf.InverseLerp(0.9f, 1f, (float)(a.Agent.Distance / a.Path.Length));
                pitch = RotateDegrees * t;
            }
            else if (a.Phase == FlightPhase.Climb)
            {
                pitch += ClimbAttitudeDegrees;
            }

            if (a.Airborne && a.Path != null)
            {
                // Banked into the turn: the turn rate over a second ahead, as a coordinated turn (tan bank = v * rate / g).
                double v = System.Math.Max(1.0, a.Agent.Speed);
                FlightPose ahead = a.Path.Sample(a.Agent.Distance + v);
                double turn = ahead.Yaw - p.Yaw;
                while (turn > System.Math.PI) turn -= 2 * System.Math.PI;
                while (turn < -System.Math.PI) turn += 2 * System.Math.PI;
                bank = Mathf.Clamp((float)(System.Math.Atan(v * turn / 9.81) * Mathf.Rad2Deg), -MaxBankDegrees, MaxBankDegrees);
            }

            // Unity: +X rotation pitches the nose down; +Z rolls the right wing up (so a right turn is -Z).
            Quaternion rotation = Quaternion.Euler(-pitch, (float)(p.Yaw * Mathf.Rad2Deg), -bank);
            return Matrix4x4.TRS(new Vector3((float)p.X, (float)p.Y, (float)p.Z), rotation, Vector3.one);
        }
    }
}
