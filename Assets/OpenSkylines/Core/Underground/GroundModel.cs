using System;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Underground
{
    /// <summary>
    /// How hard the ground is to dig, which is all the underground tools need
    /// from the geology: the dig method, its speed and its price follow from it.
    /// Richer material types (clay, sand, limestone, granite...) belong to the
    /// geology model, which maps each onto one of these.
    /// </summary>
    public enum DigClass : byte
    {
        /// <summary>Made ground, clay, sand, gravel: dug by machine, needs shoring.</summary>
        Soil,

        /// <summary>Marl, chalk, sandstone, weathered rock: a tunnel boring machine's best ground.</summary>
        SoftRock,

        /// <summary>Granite, basalt, hard limestone: drill and blast, or a slow hard-rock machine.</summary>
        HardRock,
    }

    /// <summary>
    /// What is under a point of the map, as the underground tools read it. The
    /// geology model implements this and sets <see cref="GroundModel.Current"/>
    /// when a map loads; until then <see cref="StandInGround"/> answers.
    /// Positions are map metres (x east, z north); depths are metres below the
    /// finished surface at that point. Must be deterministic: the same
    /// question gives the same answer on every machine.
    /// </summary>
    public interface IGroundModel
    {
        /// <summary>How hard the ground is at that depth below the surface (depth 0 is the surface).</summary>
        DigClass DigClassAt(float x, float z, float depthBelowSurface);

        /// <summary>Metres from the surface down to the water table; zero or less where it is at or above the surface (marsh, river bed, sea).</summary>
        float WaterTableDepth(float x, float z);
    }

    /// <summary>
    /// The ground until maps have subsurface layers: soil to 8 m, soft rock to
    /// 25 m, hard rock below, and the water table at mean sea level (the rule
    /// underground car parks already price by).
    /// </summary>
    public sealed class StandInGround : IGroundModel
    {
        public const float SoilDepth = 8f;
        public const float SoftRockDepth = 25f;

        readonly Func<float, float, float> m_Surface;

        /// <param name="surface">Height of the surface above mean sea level at a map point, or null for a map at sea level.</param>
        public StandInGround(Func<float, float, float> surface = null)
        {
            m_Surface = surface;
        }

        public DigClass DigClassAt(float x, float z, float depthBelowSurface) =>
            depthBelowSurface < SoilDepth ? DigClass.Soil : depthBelowSurface < SoftRockDepth ? DigClass.SoftRock : DigClass.HardRock;

        public float WaterTableDepth(float x, float z) => m_Surface == null ? 0f : m_Surface(x, z);
    }

    /// <summary>The ground model in force. Set by the map (and the geology model); never null.</summary>
    public static class GroundModel
    {
        static IGroundModel s_Current;
        static IGroundModel s_Fallback = new StandInGround();

        public static IGroundModel Current
        {
            get => s_Current ?? s_Fallback;
            set => s_Current = value;
        }

        /// <summary>True when a geology model, not the stand-in, answers.</summary>
        public static bool HasGeology => s_Current != null && !(s_Current is StandInGround);

        /// <summary>The stand-in used while no model is set, given the map's surface (the game sets it when a map opens).</summary>
        public static void SetStandInSurface(Func<float, float, float> surface)
        {
            s_Fallback = new StandInGround(surface);
        }

        public static string Name(DigClass c) => c switch
        {
            DigClass.Soil => Translations.Mark("Soil"),
            DigClass.SoftRock => Translations.Mark("Soft rock"),
            _ => Translations.Mark("Hard rock"),
        };
    }
}
