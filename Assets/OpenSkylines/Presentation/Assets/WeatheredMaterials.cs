using System.Collections.Generic;
using OpenSkylines.Core.Assets;
using UnityEngine;

namespace OpenSkylines.Presentation.Assets
{
    /// <summary>
    /// Weathered copies of materials (issue #389, <see cref="Weathering"/>):
    /// for each material and wear look, one copy with its colour faded and
    /// dirtied and its shine dulled; window glass and shop fronts of a boarded
    /// building get boards instead. Made on first use and kept, so buildings
    /// that look alike still draw in one instanced batch. Used by
    /// <see cref="AssetModels.Draw(uint, in Matrix4x4, in ModelPose, WearLook)"/>
    /// for package models and by the building view for its own meshes.
    /// Presentation only.
    /// </summary>
    public static class WeatheredMaterials
    {
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int SmoothnessId = Shader.PropertyToID("_Smoothness");
        static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

        static readonly Dictionary<(Material, int, bool), Material> s_Cache = new Dictionary<(Material, int, bool), Material>();
        static readonly Dictionary<(Material, int), Material> s_Scorched = new Dictionary<(Material, int), Material>();
        static Material s_Boards;

        /// <summary>A package model's material worn to <paramref name="look"/>: glass is known by its name (<see cref="LitWindows.IsWindowMaterial"/>).</summary>
        public static Material ForModel(Material source, WearLook look) =>
            source == null ? null : For(source, look, LitWindows.IsWindowMaterial(source.name));

        /// <summary>
        /// A material worn to <paramref name="look"/>: the same one as new;
        /// boards for <paramref name="glass"/> (windows, shop fronts) when
        /// boarded; else a weathered copy.
        /// </summary>
        public static Material For(Material source, WearLook look, bool glass)
        {
            if (source == null || look.IsNone) return source;
            if (glass && look.Boarded) return Boards();
            // Lamps and signs glow by their own colour, kept up by AssetModels: leave them be unless nobody is inside.
            bool emissive = source.IsKeywordEnabled("_EMISSION");
            if (emissive && !look.Dark) return source;
            if (look.Grime == 0 && !emissive) return source;
            var key = (source, look.Grime, look.Dark && emissive);
            if (s_Cache.TryGetValue(key, out Material worn) && worn != null) return worn;
            worn = new Material(source) { name = source.name + " (worn " + look.Grime + ")", enableInstancing = true };
            if (source.HasProperty(BaseColorId))
            {
                Color c = source.GetColor(BaseColorId);
                (float r, float g, float b) = Weathering.Weather(c.r, c.g, c.b, look.Grime);
                worn.SetColor(BaseColorId, new Color(r, g, b, c.a));
            }

            if (source.HasProperty(SmoothnessId)) worn.SetFloat(SmoothnessId, Weathering.Smoothness(source.GetFloat(SmoothnessId), look.Grime));
            if (emissive)
            {
                // Abandoned: its lamps and signs are out.
                worn.DisableKeyword("_EMISSION");
                worn.SetColor(EmissionColorId, Color.black);
            }

            s_Cache[key] = worn;
            return worn;
        }

        /// <summary>A package model's material worn to <paramref name="look"/> and marked by fire (issue #391).</summary>
        public static Material ForModel(Material source, WearLook look, FireMark fire) =>
            source == null ? null : For(source, look, fire, LitWindows.IsWindowMaterial(source.name));

        /// <summary>
        /// A material worn to <paramref name="look"/> and then marked by fire
        /// (issue #391, <see cref="DamageMarks"/>): blackened by soot, dull; a
        /// burnt-out shell's glass charred black, empty window holes, and its
        /// lamps and signs out. Without fire marks, as <see cref="For(Material, WearLook, bool)"/>.
        /// </summary>
        public static Material For(Material source, WearLook look, FireMark fire, bool glass)
        {
            Material worn = For(source, look, glass);
            if (worn == null || fire == FireMark.None) return worn;
            var key = (worn, (int)fire);
            if (s_Scorched.TryGetValue(key, out Material marked) && marked != null) return marked;
            marked = new Material(worn) { name = worn.name + (fire == FireMark.Shell ? " (burnt out)" : " (scorched)"), enableInstancing = true };
            if (worn.HasProperty(BaseColorId))
            {
                Color c = worn.GetColor(BaseColorId);
                (float r, float g, float b) = glass && fire == FireMark.Shell ? DamageMarks.SootColour : DamageMarks.Scorch(c.r, c.g, c.b, fire);
                marked.SetColor(BaseColorId, new Color(r, g, b, c.a));
            }

            if (worn.HasProperty(SmoothnessId)) marked.SetFloat(SmoothnessId, DamageMarks.Smoothness(worn.GetFloat(SmoothnessId), fire));
            if (fire == FireMark.Shell && marked.IsKeywordEnabled("_EMISSION"))
            {
                marked.DisableKeyword("_EMISSION");
                marked.SetColor(EmissionColorId, Color.black);
            }

            s_Scorched[key] = marked;
            return marked;
        }

        /// <summary>The boards over an abandoned building's windows.</summary>
        static Material Boards()
        {
            if (s_Boards != null) return s_Boards;
            Shader lit = Shader.Find("Universal Render Pipeline/Lit");
            if (lit == null) return null;
            (float r, float g, float b) = Weathering.BoardColour;
            s_Boards = new Material(lit) { name = "Boarded windows", enableInstancing = true };
            s_Boards.SetColor(BaseColorId, new Color(r, g, b));
            s_Boards.SetFloat(SmoothnessId, 0.05f);
            return s_Boards;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Cache.Clear();
            s_Scorched.Clear();
            s_Boards = null;
        }
    }
}
