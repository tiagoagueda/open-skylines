using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace OpenSquare.Presentation.Rendering
{
    /// <summary>
    /// The main camera's depth texture, which light volumes read (the street
    /// lamps' pools, the cursor spotlight). It costs a little, so the camera
    /// asks for it only while one of them is drawn: each says whether it
    /// needs it, and the last to let go turns it off.
    /// </summary>
    public static class SceneDepth
    {
        static readonly HashSet<object> s_Users = new HashSet<object>();
        static Camera s_Camera;

        public static void Use(object user, bool on)
        {
            if (on) s_Users.Add(user);
            else s_Users.Remove(user);

            Camera wanted = s_Users.Count > 0 ? Camera.main : null;
            if (wanted == s_Camera)
            {
                return;
            }

            // The renderer copies the depth after opaques (OpenSquare_URP_Renderer), so volumes drawn with the transparents can read it.
            if (s_Camera != null)
            {
                s_Camera.GetUniversalAdditionalCameraData().requiresDepthOption = CameraOverrideOption.UsePipelineSettings;
            }

            if (wanted != null)
            {
                wanted.GetUniversalAdditionalCameraData().requiresDepthOption = CameraOverrideOption.On;
            }

            s_Camera = wanted;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Users.Clear();
            s_Camera = null;
        }
    }
}
