using System.Collections.Generic;
using OpenSkylines.Commands;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Presentation.Cameras;
using OpenSkylines.Simulation.Traffic;
using Unity.Entities;
using UnityEngine;

namespace OpenSkylines.Presentation.Traffic
{
    /// <summary>
    /// Makes the traffic's detail area follow this player's cameras when the traffic is
    /// in <see cref="DetailMode.Views"/>: every enabled game camera (the main one, photo
    /// mode, a follow window) gives one rectangle, the ground it sees
    /// (<see cref="DetailViews.Snap"/>), and when they change they are sent as a
    /// <see cref="SetTrafficViewCommand"/>. The simulation never reads a camera, so the
    /// detailed lanes are the same on every machine and in replays; in multiplayer each
    /// player sends their own and traffic is detailed in all of them.
    /// </summary>
    public sealed class TrafficDetailFollower : MonoBehaviour
    {
        /// <summary>How often the cameras are looked at.</summary>
        const float CheckSeconds = 0.5f;

        /// <summary>A sent view the simulation has not taken (paused, a new traffic after the demo) is sent again after this long.</summary>
        const float ResendSeconds = 5f;

        static TrafficDetailFollower s_Instance;

        readonly List<DetailRect> m_Rects = new();
        readonly float[] m_Xs = new float[5];
        readonly float[] m_Zs = new float[5];
        DetailRect[] m_LastSent;
        float m_NextCheck;
        float m_LastSentAt = float.NegativeInfinity;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Create()
        {
            if (s_Instance != null || !Application.isPlaying)
            {
                return;
            }

            var go = new GameObject("Traffic Detail Follower");
            DontDestroyOnLoad(go);
            s_Instance = go.AddComponent<TrafficDetailFollower>();
        }

        void Update()
        {
            if (Time.unscaledTime < m_NextCheck)
            {
                return;
            }

            m_NextCheck = Time.unscaledTime + CheckSeconds;
            TrafficSim sim = TrafficSystem.Of(World.DefaultGameObjectInjectionWorld);
            if (sim == null || sim.Detail != DetailMode.Views)
            {
                return;
            }

            DetailRect[] wanted = Gather();
            IReadOnlyList<DetailRect> held = sim.Views.Of(GovernanceSession.LocalPlayer);
            bool changed = !Same(wanted, m_LastSent);
            bool stale = !Same(wanted, held) && Time.unscaledTime - m_LastSentAt >= ResendSeconds;
            if (changed || stale)
            {
                CommandQueue.Enqueue(new SetTrafficViewCommand(wanted));
                m_LastSent = wanted;
                m_LastSentAt = Time.unscaledTime;
            }
        }

        /// <summary>One rectangle per enabled game camera, in a fixed order so the same views give the same command.</summary>
        DetailRect[] Gather()
        {
            m_Rects.Clear();
            foreach (Camera camera in Camera.allCameras)
            {
                if (camera.cameraType != CameraType.Game)
                {
                    continue;
                }

                var rts = camera.GetComponent<RtsCameraController>();
                float ground = rts != null ? rts.Focus.y : 0f;
                var plane = new Plane(Vector3.up, new Vector3(0f, ground, 0f));
                Vector3 focus = Hit(camera, plane, new Vector3(0.5f, 0.5f, 0f));
                m_Xs[0] = focus.x;
                m_Zs[0] = focus.z;
                int i = 1;
                for (int corner = 0; corner < 4; corner++)
                {
                    Vector3 p = Hit(camera, plane, new Vector3(corner & 1, corner >> 1, 0f));
                    m_Xs[i] = p.x;
                    m_Zs[i] = p.z;
                    i++;
                }

                DetailRect rect = DetailViews.Snap(m_Xs, m_Zs, focus.x, focus.z);
                if (!m_Rects.Contains(rect))
                {
                    m_Rects.Add(rect);
                }
            }

            m_Rects.Sort((a, b) =>
            {
                int c = a.MinX.CompareTo(b.MinX);
                if (c == 0) c = a.MinZ.CompareTo(b.MinZ);
                if (c == 0) c = a.MaxX.CompareTo(b.MaxX);
                return c != 0 ? c : a.MaxZ.CompareTo(b.MaxZ);
            });
            if (m_Rects.Count > DetailViews.MaxRectsPerViewer)
            {
                m_Rects.RemoveRange(DetailViews.MaxRectsPerViewer, m_Rects.Count - DetailViews.MaxRectsPerViewer);
            }

            return m_Rects.ToArray();
        }

        /// <summary>Where a viewport point's ray meets the ground; looking above the horizon, as far as a view reaches.</summary>
        static Vector3 Hit(Camera camera, Plane ground, Vector3 viewport)
        {
            Ray ray = camera.ViewportPointToRay(viewport);
            if (ground.Raycast(ray, out float distance) && distance <= DetailViews.MaxReach * 2f)
            {
                return ray.GetPoint(distance);
            }

            Vector3 flat = new Vector3(ray.direction.x, 0f, ray.direction.z);
            flat = flat.sqrMagnitude > 1e-6f ? flat.normalized : Vector3.zero;
            return ray.origin + flat * DetailViews.MaxReach;
        }

        static bool Same(IReadOnlyList<DetailRect> a, IReadOnlyList<DetailRect> b)
        {
            if (a == null || b == null)
            {
                return a == b || (a?.Count ?? 0) == 0 && (b?.Count ?? 0) == 0;
            }

            if (a.Count != b.Count)
            {
                return false;
            }

            for (int i = 0; i < a.Count; i++)
            {
                if (!a[i].Equals(b[i]))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
