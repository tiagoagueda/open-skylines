using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Declares a protected view (issue #119, <see cref="ProtectedView"/>):
    /// from a viewpoint (eyes <see cref="HeightLimits.EyeHeight"/> above the
    /// ground there) to a landmark, of which the part from
    /// <see cref="TargetHeight"/> above its ground up must stay in sight.
    /// Nothing new may then rise above the sight line in a corridor widening
    /// from <see cref="HeightLimits.DefaultEyeHalfWidth"/> at the viewpoint to
    /// <see cref="TargetHalfWidth"/> at the landmark. What stands already
    /// stays. Refused off the map, or with the two points under 50 m apart.
    /// </summary>
    public sealed class ProtectViewCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.First(CommandLimits.Given("Name", Name), CommandLimits.Range("TargetHeight", TargetHeight, 0f, float.MaxValue), CommandLimits.Range("TargetHalfWidth", TargetHalfWidth, HeightLimits.DefaultEyeHalfWidth, MaxHalfWidth));

        /// <summary>The shortest view worth protecting, metres.</summary>
        public const float MinLength = 50f;

        /// <summary>The widest a view's corridor may be at the landmark (half), metres.</summary>
        public const float MaxHalfWidth = 500f;

        public readonly string Name;
        public readonly float2 Eye, Target;
        public readonly float TargetHeight, TargetHalfWidth;

        /// <summary>The new view's id; 0 when refused.</summary>
        public int ViewId { get; private set; }

        /// <summary>Why it was refused (translatable, <see cref="Translations.Mark"/>), or null.</summary>
        public string Reason { get; private set; }

        public ProtectViewCommand(string name, float2 eye, float2 target, float targetHeight, float targetHalfWidth)
        {
            Name = name ?? string.Empty;
            Eye = math.round(eye * 100f) / 100f;
            Target = math.round(target * 100f) / 100f;
            TargetHeight = math.max(0f, targetHeight);
            TargetHalfWidth = math.clamp(targetHalfWidth, HeightLimits.DefaultEyeHalfWidth, MaxHalfWidth);
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!MapSession.HasMap || !MapSession.Current.Definition.Contains(Eye) || !MapSession.Current.Definition.Contains(Target))
            {
                Reason = Translations.Mark("That is off the map.");
                return;
            }

            if (math.distance(Eye, Target) < MinLength)
            {
                Reason = Translations.Mark("The viewpoint is too close to what it looks at.");
                return;
            }

            TerrainMap map = MapSession.Current;
            float eye = map.HeightAt(Eye) + HeightLimits.EyeHeight;
            float target = map.HeightAt(Target) + TargetHeight;
            ViewId = map.HeightLimits.AddView(Name, Eye.x, Eye.y, eye, Target.x, Target.y, target, HeightLimits.DefaultEyeHalfWidth, TargetHalfWidth);
        }
    }

    /// <summary>Lifts a protected view (issue #119). Refused, with <see cref="Reason"/>, when there is none with that id.</summary>
    public sealed class RemoveProtectedViewCommand : ISimCommand
    {
        public readonly int ViewId;

        public bool Removed { get; private set; }

        /// <summary>Why it was refused (translatable, <see cref="Translations.Mark"/>), or null.</summary>
        public string Reason { get; private set; }

        public RemoveProtectedViewCommand(int viewId)
        {
            ViewId = viewId;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Removed = MapSession.HasMap && MapSession.Current.HeightLimits.RemoveView(ViewId);
            if (!Removed) Reason = Translations.Mark("There is no such protected view.");
        }
    }
}
