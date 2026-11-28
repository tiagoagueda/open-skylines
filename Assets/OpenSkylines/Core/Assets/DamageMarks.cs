using System;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Core.Assets
{
    /// <summary>What a fire left on a building's surfaces (issue #391).</summary>
    public enum FireMark : byte
    {
        /// <summary>No marks.</summary>
        None = 0,

        /// <summary>Soot and scorch: walls and roof blackened, until it is renovated.</summary>
        Scorched = 1,

        /// <summary>A burnt-out shell: charred black, its windows empty holes, until it is rebuilt.</summary>
        Shell = 2,
    }

    /// <summary>What a flood left on a building's walls (issue #391).</summary>
    public enum FloodMark : byte
    {
        /// <summary>No marks.</summary>
        None = 0,

        /// <summary>Water stands: the walls dark and wet up to the water line.</summary>
        Wet = 1,

        /// <summary>The water has gone: mud and stains up to a tide line, until the repair ends.</summary>
        Stained = 2,
    }

    /// <summary>
    /// How fire and flood show on a building (issue #391): the marks on its
    /// surfaces, whether it burns now (flames and smoke) and how high the
    /// flood reached on its walls. <see cref="MaterialIndex"/> is all that
    /// changes its materials, so views group buildings by it as they do by
    /// <see cref="WearLook.Index"/>; flames, smoke and flood bands are drawn
    /// over each building. The default shows nothing.
    /// </summary>
    public readonly struct DamageLook : IEquatable<DamageLook>
    {
        public readonly FireMark Fire;
        public readonly FloodMark Flood;

        /// <summary>On fire now: flames and smoke.</summary>
        public readonly bool Burning;

        /// <summary>How fierce the fire is, 0 to 100 (0 when not burning).</summary>
        public readonly byte IntensityPercent;

        /// <summary>How high the flood's mark reaches over the ground floor, metres (0 without one).</summary>
        public readonly float WaterLineM;

        public DamageLook(FireMark fire, FloodMark flood, bool burning, int intensityPercent, float waterLineM)
        {
            Fire = fire;
            Flood = flood;
            Burning = burning;
            IntensityPercent = (byte)Math.Max(0, Math.Min(100, burning ? intensityPercent : 0));
            WaterLineM = flood == FloodMark.None ? 0f : Math.Max(0f, waterLineM);
        }

        /// <summary>Nothing to draw.</summary>
        public bool IsNone => Fire == FireMark.None && Flood == FloodMark.None && !Burning;

        /// <summary>The fire marks in 2 bits, 0 for none: what changes the materials.</summary>
        public int MaterialIndex => (int)Fire;

        public bool Equals(DamageLook other) =>
            Fire == other.Fire && Flood == other.Flood && Burning == other.Burning && IntensityPercent == other.IntensityPercent && WaterLineM == other.WaterLineM;

        public override bool Equals(object obj) => obj is DamageLook other && Equals(other);
        public override int GetHashCode() => (int)Fire | ((int)Flood << 2) | (Burning ? 16 : 0) | (IntensityPercent << 5) ^ WaterLineM.GetHashCode();
        public override string ToString() => $"fire {Fire}{(Burning ? $" burning {IntensityPercent} %" : string.Empty)}, flood {Flood} {WaterLineM:0.00} m";
    }

    /// <summary>One flame tongue at a moment: where it stands over its point (metres), how wide and tall, how bright (0 to 1).</summary>
    public readonly struct Flame
    {
        public readonly float X, Y, Z;
        public readonly float Width, Height;
        public readonly float Brightness;

        public Flame(float x, float y, float z, float width, float height, float brightness)
        {
            X = x;
            Y = y;
            Z = z;
            Width = width;
            Height = height;
            Brightness = brightness;
        }
    }

    /// <summary>
    /// Fire and flood on buildings (issue #391, docs/ASSETS.md "Degradation"):
    /// from a building's fire record (<c>BuildingFire</c>, issue #288) and its
    /// flood damage record (<see cref="FloodDamageRecord"/>, issue #241) to
    /// the way it is drawn. While it burns, flames lick from its roof and
    /// dark smoke rises, fiercer with the fire; scorch marks stay once it is
    /// out, and a lost building is a charred shell; renovation or rebuilding
    /// clears them (the fire service drops the record). While a flood stands
    /// in it its walls are dark and wet up to the water line; once the water
    /// goes, mud and a tide line stay until the repair ends. An asset's
    /// <c>[animation] degradation</c> list says which marks it shows
    /// (<see cref="AssetAnimation.Shows"/>): without <c>fire</c> it is never
    /// scorched, without <c>flood</c> never stained; the flames and smoke of
    /// a fire burning now always show, since they are the event, not a mark.
    /// Presentation only: read from simulation state and the movement clock,
    /// never from chance, so every player sees the same.
    /// </summary>
    public static class DamageMarks
    {
        public const string Fire = "fire";
        public const string Flood = "flood";

        /// <summary>A burning building already looks scorched once the fire has done this much damage, percent.</summary>
        public const int ScorchedWhileBurningFrom = 25;

        /// <summary>Soot and char, the colour fire leaves (linear 0 to 1).</summary>
        public static readonly (float r, float g, float b) SootColour = (0.05f, 0.045f, 0.04f);

        /// <summary>Wet walls under standing water: dark, muddy.</summary>
        public static readonly (float r, float g, float b) WetColour = (0.17f, 0.15f, 0.11f);

        /// <summary>Dried mud and stains once the water has gone.</summary>
        public static readonly (float r, float g, float b) StainColour = (0.40f, 0.34f, 0.25f);

        /// <summary>The tide line at the top of the stains, where silt and debris lodged.</summary>
        public static readonly (float r, float g, float b) TideLineColour = (0.20f, 0.16f, 0.11f);

        /// <summary>How thick the tide line is, metres.</summary>
        public const float TideLineM = 0.09f;

        /// <summary>The lowest stain shown, metres: water under the doorstep still leaves a splash line.</summary>
        public const float LowestWaterLineM = 0.12f;

        /// <summary>
        /// How a building looks after fire and flood: its fire state, the fire's
        /// damage and intensity (percent), its flood record (default without
        /// one) at <paramref name="nowMs"/> of the calendar, and the asset's
        /// animation keys (null for a building with none: shows all).
        /// </summary>
        public static DamageLook For(FireState fire, int fireDamagePercent, int intensityPercent, in FloodDamageRecord flood, long nowMs,
            AssetAnimation animation = null)
        {
            bool showsFire = animation == null || animation.Shows(Fire);
            bool showsFlood = animation == null || animation.Shows(Flood);
            bool burning = fire == FireState.Burning;
            FireMark mark = showsFire ? MarkOf(fire, fireDamagePercent) : FireMark.None;
            FloodMark water = showsFlood ? MarkOf(flood, nowMs) : FloodMark.None;
            return new DamageLook(mark, water, burning, Math.Max(1, intensityPercent), water == FloodMark.None ? 0f : WaterLineM(flood.ChargedDepthMm));
        }

        /// <summary>
        /// Adds a disaster's damage (issue #360, <see cref="DamageRecord"/>,
        /// docs/design/DISASTERS.md "Damage") to a building's look, kept until
        /// it is repaired: fire among its causes scorches it, or leaves a shell
        /// once destroyed; water among them leaves mud and a tide line, higher
        /// the worse the damage, unless the building's own flood record
        /// already shows one. Marks only grow: the worse of the two shows.
        /// The asset's degradation list is honoured as in <see cref="For"/>.
        /// </summary>
        public static DamageLook WithDisaster(in DamageLook look, DisasterHazard cause, int severityPermille, AssetAnimation animation = null)
        {
            DamageState state = DamageRules.StateOf(severityPermille);
            if (state == DamageState.Intact) return look;
            FireMark fire = look.Fire;
            if ((cause & DisasterHazard.Fire) != 0 && (animation == null || animation.Shows(Fire)))
            {
                FireMark mark = state == DamageState.Destroyed ? FireMark.Shell : FireMark.Scorched;
                if (mark > fire) fire = mark;
            }

            FloodMark flood = look.Flood;
            float line = look.WaterLineM;
            if ((cause & DisasterHazard.Water) != 0 && flood == FloodMark.None && (animation == null || animation.Shows(Flood)))
            {
                flood = FloodMark.Stained;
                line = DisasterWaterLineM(severityPermille);
            }

            return new DamageLook(fire, flood, look.Burning, look.IntensityPercent, line);
        }

        /// <summary>
        /// The tide line a flood the damage model only knows by its severity
        /// left, metres over the ground floor: from 0.4 m for slight damage to
        /// 3 m (a storey under water) for a ruined building, after the depth
        /// curves of <see cref="FloodDamage"/> read backwards.
        /// </summary>
        public static float DisasterWaterLineM(int severityPermille) =>
            0.4f + 2.6f * Math.Max(0, Math.Min(1000, severityPermille)) / 1000f;

        /// <summary>The marks a fire leaves: a shell once lost, scorch once out (or while burning, once it has done enough).</summary>
        public static FireMark MarkOf(FireState fire, int damagePercent) => fire switch
        {
            FireState.BurntOut => FireMark.Shell,
            FireState.Damaged => FireMark.Scorched,
            FireState.Burning when damagePercent >= ScorchedWhileBurningFrom => FireMark.Scorched,
            _ => FireMark.None,
        };

        /// <summary>The marks a flood leaves: wet while water stands, stained while it is repaired, none after.</summary>
        public static FloodMark MarkOf(in FloodDamageRecord flood, long nowMs) =>
            !FloodDamage.Repairing(flood, nowMs) ? FloodMark.None : flood.Wet ? FloodMark.Wet : FloodMark.Stained;

        /// <summary>
        /// How high the flood's mark reaches on the walls over the ground
        /// floor, metres: the water inside (<paramref name="depthMm"/>) stood
        /// above the doorstep, so outside it reached the doorstep higher.
        /// </summary>
        public static float WaterLineM(int depthMm) =>
            depthMm <= 0 ? 0f : Math.Max(LowestWaterLineM, (depthMm + FloodDamage.DoorstepMm) / 1000f);

        /// <summary>A surface's colour after fire: blackened towards <see cref="SootColour"/>, a shell nearly all of it.</summary>
        public static (float r, float g, float b) Scorch(float r, float g, float b, FireMark mark)
        {
            float a = ScorchAmount(mark);
            if (a <= 0f) return (r, g, b);
            return (r + (SootColour.r - r) * a, g + (SootColour.g - g) * a, b + (SootColour.b - b) * a);
        }

        /// <summary>How far a surface has gone towards soot, 0 to 1.</summary>
        public static float ScorchAmount(FireMark mark) => mark == FireMark.Shell ? 0.88f : mark == FireMark.Scorched ? 0.55f : 0f;

        /// <summary>How smooth a scorched surface still is: soot is dull.</summary>
        public static float Smoothness(float smoothness, FireMark mark) => smoothness * (1f - ScorchAmount(mark));

        // ---- flames and smoke

        /// <summary>Dark smoke billowing from a burning building: thick, big, rising fast and lingering.</summary>
        public static readonly PlumeStyle FireSmoke = new PlumeStyle(10, 14f, 3.4f, 2.4f, 1.2f, 0.8f, 0.10f);

        /// <summary>Flame tongues from each point.</summary>
        public const int TonguesPerPoint = 3;

        /// <summary>How strong the smoke and flames are for a fire's intensity (percent), 0 to 1; a fire just lit still shows.</summary>
        public static float Strength(int intensityPercent) => intensityPercent <= 0 ? 0f : 0.3f + 0.7f * Math.Min(100, intensityPercent) / 100f;

        /// <summary>
        /// Points flames come out of on a roof of this size (half width and
        /// half depth, metres): one on a house, up to five on a big block,
        /// each given as fractions (-1 to 1) of the half sizes.
        /// </summary>
        public static int FirePoints(float halfWidth, float halfDepth) =>
            Math.Max(1, Math.Min(5, (int)(halfWidth * halfDepth * 4f / 250f) + 1));

        /// <summary>Where fire point <paramref name="index"/> of <paramref name="count"/> stands, as fractions of the roof's half sizes, fixed for the building's <paramref name="seed"/>.</summary>
        public static (float x, float y) FirePoint(int index, int count, float seed)
        {
            if (count <= 1) return (0f, 0f);
            // Spread round the middle, a little irregular so the blaze does not look laid out.
            float angle = (index + seed) * 6.2832f / count;
            float reach = 0.35f + 0.3f * Hash01(index, 7, seed);
            return (reach * MathF.Cos(angle), reach * MathF.Sin(angle));
        }

        /// <summary>
        /// Flame tongue <paramref name="index"/> of a point at
        /// <paramref name="seconds"/> of the movement clock, at a fire's
        /// intensity (percent): it flickers, leaps and dies back by itself,
        /// taller and brighter the fiercer the fire. Brightness 0 when it
        /// does not show.
        /// </summary>
        public static Flame FlameAt(int index, double seconds, float seed, int intensityPercent)
        {
            float strength = Strength(intensityPercent);
            if (strength <= 0f) return default;
            // Each tongue lives about a second, leaping up and dying back.
            const float life = 0.9f;
            double cycle = seconds / (life + 0.13f * index) + (index + seed) / TonguesPerPoint;
            float phase = (float)(cycle - Math.Floor(cycle));
            float size = 0.6f + 0.4f * Hash01(index, (long)Math.Floor(cycle), seed);
            float rise = MathF.Sin(phase * MathF.PI);
            float height = (1.5f + 5.5f * strength) * size * (0.55f + 0.45f * rise);
            float width = (0.9f + 2.2f * strength) * size * (1f - 0.3f * phase);
            float w = index * 2.39996f + seed * 6.2832f;
            float x = 0.6f * strength * MathF.Sin(w + (float)seconds * 1.7f);
            float z = 0.6f * strength * MathF.Cos(w * 1.3f + (float)seconds * 1.3f);
            float brightness = strength * (0.55f + 0.45f * rise) * (0.85f + 0.15f * MathF.Sin((float)seconds * 23f + w));
            return new Flame(x, height * 0.45f, z, width, height, Math.Max(0f, Math.Min(1f, brightness)));
        }

        static float Hash01(int index, long round, float seed)
        {
            unchecked
            {
                uint h = (uint)index * 0x27D4EB2Fu ^ (uint)round * 0x165667B1u ^ (uint)(seed * 16777216f) * 0x9E3779B1u;
                h ^= h >> 15;
                h *= 0x85EBCA77u;
                h ^= h >> 13;
                return (h & 0xFFFF) / 65536f;
            }
        }
    }
}
