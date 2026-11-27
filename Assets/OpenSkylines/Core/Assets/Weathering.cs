using System;
using OpenSkylines.Core.Zoning;

namespace OpenSkylines.Core.Assets
{
    /// <summary>
    /// How worn a building looks (issue #389): how much grime and fading its
    /// surfaces show, whether its windows and shop front are boarded up, and
    /// whether its windows stay dark at night. Packed in 4 bits
    /// (<see cref="Index"/>) so views can group buildings that look alike.
    /// The default is as new.
    /// </summary>
    public readonly struct WearLook : IEquatable<WearLook>
    {
        /// <summary>Grime and fading, 0 (none) to <see cref="Weathering.GrimeSteps"/> - 1.</summary>
        public readonly byte Grime;

        /// <summary>Windows and shop fronts boarded up (an abandoned building that shows neglect).</summary>
        public readonly bool Boarded;

        /// <summary>Nobody inside: no window lights up at night.</summary>
        public readonly bool Dark;

        public WearLook(int grime, bool boarded, bool dark)
        {
            Grime = (byte)Math.Max(0, Math.Min(Weathering.GrimeSteps - 1, grime));
            Boarded = boarded;
            Dark = dark;
        }

        /// <summary>As new: nothing to change.</summary>
        public bool IsNone => Grime == 0 && !Boarded && !Dark;

        /// <summary>The look in 4 bits, 0 for as new: grime in bits 0-1, boarded bit 2, dark bit 3.</summary>
        public int Index => Grime | (Boarded ? 4 : 0) | (Dark ? 8 : 0);

        /// <summary>The look from its <see cref="Index"/>.</summary>
        public static WearLook FromIndex(int index) => new WearLook(index & 3, (index & 4) != 0, (index & 8) != 0);

        public bool Equals(WearLook other) => Index == other.Index;
        public override bool Equals(object obj) => obj is WearLook other && Equals(other);
        public override int GetHashCode() => Index;
        public override string ToString() => $"grime {Grime}{(Boarded ? ", boarded" : string.Empty)}{(Dark ? ", dark" : string.Empty)}";
    }

    /// <summary>
    /// Ageing, weathering and neglect on buildings (issue #389, docs/ASSETS.md
    /// "Degradation"): from a building's condition (<c>BuildingCondition</c>,
    /// <see cref="BuildingAgeing"/>) to the way it is drawn. Grime and faded
    /// paint grow as the condition falls through worn and derelict; an
    /// abandoned building's windows are dark and, when it shows neglect,
    /// boarded up. An asset's <c>[animation] degradation</c> list says which
    /// it shows (<see cref="AssetAnimation.Shows"/>): without <c>ageing</c> it
    /// stays clean, without <c>neglect</c> it is never boarded up; its windows
    /// still go dark when nobody is inside. Renovation makes the condition as
    /// new, so the look resets. Presentation only: read from simulation state,
    /// never from chance, so every player sees the same.
    /// </summary>
    public static class Weathering
    {
        public const string Ageing = "ageing";
        public const string Neglect = "neglect";

        /// <summary>Steps of grime, none included: few, so views draw few material variants.</summary>
        public const int GrimeSteps = 4;

        /// <summary>The grime colour surfaces drift towards: soot and dust, a dull grey-brown (linear 0 to 1).</summary>
        public static readonly (float r, float g, float b) GrimeColour = (0.30f, 0.28f, 0.24f);

        /// <summary>The colour of boards over windows: weathered plywood.</summary>
        public static readonly (float r, float g, float b) BoardColour = (0.42f, 0.34f, 0.24f);

        /// <summary>
        /// How a building looks at a condition (thousandths, 1000 as new) and
        /// whether it stands abandoned; <paramref name="animation"/> is the
        /// asset's animation keys, null for a building with none (shows all).
        /// </summary>
        public static WearLook For(int conditionPermille, bool abandoned, AssetAnimation animation = null)
        {
            bool ageing = animation == null || animation.Shows(Ageing);
            bool neglect = animation == null || animation.Shows(Neglect);
            int grime = ageing ? GrimeOf(conditionPermille) : 0;
            // Left to rot, it looks at least derelict.
            if (abandoned && neglect) grime = Math.Max(grime, 2);
            return new WearLook(grime, abandoned && neglect, abandoned);
        }

        /// <summary>Grime by condition: none while kept up, then a step at worn, derelict and near the bottom.</summary>
        public static int GrimeOf(int conditionPermille) =>
            conditionPermille >= BuildingAgeing.WornBelow ? 0
            : conditionPermille >= BuildingAgeing.DerelictBelow ? 1
            : conditionPermille >= BuildingAgeing.AbandonBelow ? 2
            : 3;

        /// <summary>How far a surface has gone towards grime at a step, 0 to 1.</summary>
        public static float GrimeAmount(int grime) => grime <= 0 ? 0f : grime == 1 ? 0.16f : grime == 2 ? 0.32f : 0.46f;

        /// <summary>
        /// A surface's colour weathered: faded (towards its own grey) and
        /// dirtied (towards <see cref="GrimeColour"/>) by the grime step.
        /// Colours are 0 to 1; a white tint over a texture darkens the texture.
        /// </summary>
        public static (float r, float g, float b) Weather(float r, float g, float b, int grime)
        {
            float a = GrimeAmount(grime);
            if (a <= 0f) return (r, g, b);
            float grey = 0.30f * r + 0.59f * g + 0.11f * b;
            float fade = a * 0.8f;
            r += (grey - r) * fade;
            g += (grey - g) * fade;
            b += (grey - b) * fade;
            return (r + (GrimeColour.r - r) * a, g + (GrimeColour.g - g) * a, b + (GrimeColour.b - b) * a);
        }

        /// <summary>How smooth (shiny) a weathered surface still is: dirt dulls it.</summary>
        public static float Smoothness(float smoothness, int grime) => smoothness * (1f - GrimeAmount(grime));
    }
}
