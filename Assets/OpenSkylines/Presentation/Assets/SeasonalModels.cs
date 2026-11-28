using System;
using System.Collections.Generic;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Sky;
using OpenSkylines.Presentation.Sky;
using UnityEngine;

namespace OpenSkylines.Presentation.Assets
{
    /// <summary>
    /// Seasonal looks for the models <see cref="AssetModels"/> draws (#387,
    /// docs/ASSETS.md "Seasonal looks"): an asset with seasonal variants
    /// (season, variant_of) is drawn as its look for the day of the year shown
    /// by the sky, the map's hemisphere and climate (<see cref="SeasonalLooks"/>),
    /// each tree a few days early or late by where it stands; and snow lies
    /// on the upward faces of buildings, props and trees while the weather
    /// has snow lying or they stand above the snow line, drawn over them by
    /// the SnowCover shader. Presentation only: reads the sky view and the
    /// catalog, never the simulation, so photo mode's day of the year and
    /// weather show here too.
    /// </summary>
    public static class SeasonalModels
    {
        static readonly int SkyActiveId = Shader.PropertyToID("_OsSkyActive");
        static readonly int SnowCoverId = Shader.PropertyToID("_OsSnowCover");
        static readonly int SnowLineId = Shader.PropertyToID("_OsSnowLine");

        /// <summary>Above this snow line (metres) no roof is high enough to reach it, so the snow is not drawn at all.</summary>
        const float HighestRoof = 2500f;

        static int s_Frame = -1;
        static bool s_Active, s_Tropical, s_SnowShows;
        static float s_YearFraction;
        static int s_Shift;
        static Climate s_Climate;
        static Material s_Snow;
        static bool s_SnowTried;

        /// <summary>
        /// The asset to draw for <paramref name="key"/> standing at
        /// <paramref name="world"/>: its look for the season when it has
        /// seasonal variants and that look's model is loaded (it starts loading
        /// otherwise, and the asset is drawn as it is meanwhile); the key itself
        /// otherwise, and whenever the sky does not run (the asset editor, the menu).
        /// </summary>
        public static uint Pick(uint key, in Matrix4x4 world)
        {
            SeasonalVariants seasons = AssetCatalog.Current.Seasons;
            if (seasons == null || !seasons.HasLooks(key)) return key;
            Refresh();
            if (!s_Active) return key;
            Season look = SeasonalLooks.LookOn(s_YearFraction, s_Shift, SeasonalLooks.StaggerDays(world.m03, world.m23), s_Tropical);
            uint shown = seasons.Pick(key, look);
            return shown == key || AssetModels.TryGet(shown, out _) ? shown : key;
        }

        /// <summary>Whether the snow overlay is drawn this frame: the sky runs and snow lies, or the snow line is low enough to reach a roof.</summary>
        public static bool SnowShows
        {
            get
            {
                Refresh();
                return s_SnowShows;
            }
        }

        /// <summary>The snow overlay material while <see cref="SnowShows"/>, for views that draw their own meshes (zoned buildings' roofs); null otherwise.</summary>
        public static Material SnowNow => SnowShows ? SnowMaterial() : null;

        /// <summary>Whether a material is the snow overlay (drawn without shadows, and only while <see cref="SnowShows"/>).</summary>
        public static bool IsSnow(Material material) => material != null && ReferenceEquals(material, s_Snow);

        /// <summary>
        /// Adds the snow overlay to a model just loaded: each part with an
        /// opaque lit material gets the same submesh again with the snow
        /// material, moving as it does. Vehicles and people (models with limbs)
        /// get none: snow does not stay on what moves about.
        /// </summary>
        internal static void AddSnowParts(AssetModel model)
        {
            if (model == null || model.Asset.Definition.Type == BuildingType.Vehicle) return;
            List<AssetModel.Part> parts = model.m_Parts;
            for (int i = 0; i < parts.Count; i++)
            {
                if (HasLimbs(parts[i].Motion)) return;
            }

            Material snow = null;
            for (int i = 0, count = parts.Count; i < count; i++)
            {
                AssetModel.Part p = parts[i];
                if (!Holds(p.Material)) continue;
                if (snow == null) snow = SnowMaterial();
                if (snow == null) return;
                // The same motion and driver, so the snow moves with what it lies on (a swaying crown, a gate).
                parts.Add(new AssetModel.Part(p.Mesh, p.SubMesh, snow, p.Local, p.Motion, p.Amount, p.Node, p.Driver, p.OuterNode, p.OuterPivot));
            }
        }

        static bool HasLimbs(PartMotion motion) => motion == PartMotion.LegLeft || motion == PartMotion.LegRight
            || motion == PartMotion.ArmLeft || motion == PartMotion.ArmRight || motion == PartMotion.PedalLeft || motion == PartMotion.PedalRight;

        /// <summary>Whether snow can lie on a surface of this material: the game's opaque lit materials, but not glass, water or lamps.</summary>
        static bool Holds(Material m)
        {
            if (m == null || m.shader == null || m.shader.name != "Universal Render Pipeline/Lit" || m.IsKeywordEnabled("_ALPHATEST_ON")) return false;
            string name = m.name ?? string.Empty;
            if (LitWindows.IsWindowMaterial(name) || name.StartsWith("light_", StringComparison.Ordinal) || name.StartsWith("beacon_", StringComparison.Ordinal)) return false;
            return name.IndexOf("glass", StringComparison.OrdinalIgnoreCase) < 0 && name.IndexOf("water", StringComparison.OrdinalIgnoreCase) < 0;
        }

        static Material SnowMaterial()
        {
            if (s_Snow != null || s_SnowTried) return s_Snow;
            s_SnowTried = true;
            Shader shader = Resources.Load<Shader>("Shaders/SnowCover");
            if (shader == null) return null;
            s_Snow = new Material(shader) { name = "Snow cover", enableInstancing = true };
            return s_Snow;
        }

        /// <summary>The day of the year, hemisphere and climate shown, once a frame.</summary>
        static void Refresh()
        {
            if (s_Frame == Time.frameCount) return;
            s_Frame = Time.frameCount;
            s_Active = Shader.GetGlobalFloat(SkyActiveId) > 0.5f;
            s_SnowShows = s_Active && (Shader.GetGlobalFloat(SnowCoverId) > 0.005f || Shader.GetGlobalFloat(SnowLineId) < HighestRoof);
            if (!s_Active) return;

            // The sky shows photo mode's day while it is open, so the trees do too.
            s_YearFraction = AnimationInputs.YearFraction(SkyPresenter.Sky.LocalMs, SkySession.Latitude < 0);
            Climate climate = SkySession.Climate;
            if (!ReferenceEquals(climate, s_Climate))
            {
                s_Climate = climate;
                float coldest = float.NaN;
                if (climate?.MeanTemperature != null && climate.MeanTemperature.Length > 0)
                {
                    coldest = float.MaxValue;
                    foreach (float t in climate.MeanTemperature) coldest = Mathf.Min(coldest, t);
                }

                s_Shift = SeasonalLooks.ClimateShiftDays(coldest);
                s_Tropical = !float.IsNaN(coldest) && coldest >= SeasonalLooks.TropicalColdestMonth;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Frame = -1;
            s_Climate = null;
            s_Snow = null;
            s_SnowTried = false;
        }
    }
}
