using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace OpenSkylines.Presentation
{
    /// <summary>
    /// Instanced drawing that does nothing where the player has no GPU: a
    /// dedicated server or a test player run with <c>-batchmode -nographics</c>
    /// (docs/MULTIPLAYER.md "Running a game"). There Unity throws "Instancing is
    /// not supported" on every <see cref="Graphics.RenderMeshInstanced{T}(in RenderParams, Mesh, int, T[], int, int)"/>,
    /// once per presenter per frame, which floods the log and slows the
    /// simulation down. Views call these instead; with a GPU they are the same calls.
    /// </summary>
    public static class GraphicsGuard
    {
        static int s_CanInstance = -1;

        /// <summary>Whether instanced drawing works here (a graphics device that supports it).</summary>
        public static bool CanInstance
        {
            get
            {
                if (s_CanInstance < 0)
                {
                    s_CanInstance = SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null && SystemInfo.supportsInstancing ? 1 : 0;
                }

                return s_CanInstance == 1;
            }
        }

        public static void RenderMeshInstanced<T>(in RenderParams rparams, Mesh mesh, int submeshIndex, T[] instanceData, int instanceCount = -1, int startInstance = 0)
            where T : unmanaged
        {
            if (CanInstance)
            {
                Graphics.RenderMeshInstanced(rparams, mesh, submeshIndex, instanceData, instanceCount, startInstance);
            }
        }

        public static void RenderMeshInstanced<T>(in RenderParams rparams, Mesh mesh, int submeshIndex, List<T> instanceData, int instanceCount = -1, int startInstance = 0)
            where T : unmanaged
        {
            if (CanInstance)
            {
                Graphics.RenderMeshInstanced(rparams, mesh, submeshIndex, instanceData, instanceCount, startInstance);
            }
        }
    }
}
