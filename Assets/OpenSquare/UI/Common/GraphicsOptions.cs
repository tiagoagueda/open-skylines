using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace OpenSquare.UI
{
    /// <summary>
    /// Puts the graphics settings in force: quality level, vertical sync,
    /// frame cap, and the render pipeline's scale, shadow distance and
    /// antialiasing.
    ///
    /// The pipeline values live in the project's URP asset. In the editor
    /// that asset is a project file, and changing it at play time would
    /// change the project, so there the pipeline values are left alone; a
    /// player build works on its own copy.
    /// </summary>
    public static class GraphicsOptions
    {
        public static readonly int[] FrameCaps = { 0, 30, 60, 120, 144 };
        public static readonly int[] MsaaSamples = { 1, 2, 4, 8 };
        public static readonly float[] ShadowDistances = { 500f, 1000f, 1500f, 3000f };

        /// <summary>Whether render scale, shadows and antialiasing can change here (a player build).</summary>
        public static bool CanChangePipeline => !Application.isEditor;

        public static void Apply(UserSettings s)
        {
            if (!string.IsNullOrEmpty(s.Quality))
            {
                int level = Array.IndexOf(QualitySettings.names, s.Quality);
                if (level >= 0 && level != QualitySettings.GetQualityLevel())
                {
                    QualitySettings.SetQualityLevel(level, true);
                }
            }

            QualitySettings.vSyncCount = s.VSync ? 1 : 0;
            Presentation.Sky.NightWork.Spotlight = s.NightSpotlight;
            Presentation.Sky.NightWork.LiftStrength = s.NightLift;
            Application.targetFrameRate = s.FrameRateCap > 0 ? s.FrameRateCap : -1;

            if (CanChangePipeline && GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp)
            {
                urp.renderScale = Mathf.Clamp(s.RenderScale, 0.5f, 2f);
                urp.shadowDistance = Mathf.Clamp(s.ShadowDistance, 100f, 5000f);
                urp.msaaSampleCount = Array.IndexOf(MsaaSamples, s.Msaa) >= 0 ? s.Msaa : 1;
            }
        }
    }
}
