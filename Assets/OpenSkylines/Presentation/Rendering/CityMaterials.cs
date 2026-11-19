using System.Collections.Generic;
using UnityEngine;

namespace OpenSkylines.Presentation.Rendering
{
    /// <summary>
    /// Flat-colour materials made at runtime, until there is an art pass. Lit
    /// materials use URP/Lit (the shader the ground material already ships, so
    /// player builds include it); overlays use URP/Unlit.
    /// </summary>
    public static class CityMaterials
    {
        static readonly Dictionary<(Color, bool), Material> s_Cache = new Dictionary<(Color, bool), Material>();

        public static Material Lit(Color color, float smoothness = 0.1f) => Get(color, unlit: false, smoothness);

        public static Material Unlit(Color color) => Get(color, unlit: true, 0f);

        static Material Get(Color color, bool unlit, float smoothness)
        {
            if (s_Cache.TryGetValue((color, unlit), out Material cached) && cached != null)
            {
                return cached;
            }

            Shader shader = Shader.Find(unlit ? "Universal Render Pipeline/Unlit" : "Universal Render Pipeline/Lit");
            if (shader == null)
            {
                shader = Shader.Find("Universal Render Pipeline/Lit");
            }

            var material = new Material(shader) { name = (unlit ? "Unlit " : "Lit ") + ColorUtility.ToHtmlStringRGB(color) };
            material.SetColor("_BaseColor", color);
            if (!unlit)
            {
                material.SetFloat("_Smoothness", smoothness);
            }

            material.enableInstancing = true;
            s_Cache[(color, unlit)] = material;
            return material;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_Cache.Clear();
    }
}
