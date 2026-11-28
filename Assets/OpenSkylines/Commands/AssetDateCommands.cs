using System;
using System.Collections.Generic;
using OpenSkylines.Core.Assets;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Sets what a policy (or the scenario) says about asset dates during
    /// play, replacing what that source said before: a ban on diesel buses
    /// (<c>"core.europe-vehicles/city-bus = never"</c>), keeping a model in
    /// production (<c>"... = always"</c>). Lines read <c>"package/asset = value"</c>
    /// (docs/ASSETS.md "Overriding dates"). Only the saved sources, policy and
    /// scenario, can be set this way: the cheat's, the packages' and the
    /// achievements' follow the game's setup. The whole command is refused,
    /// changing nothing, when a line is malformed or not allowed for its
    /// source (<see cref="Reason"/>).
    /// </summary>
    public sealed class SetAssetDateOverridesCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.First(CommandLimits.Given("SourceId", SourceId), CommandLimits.Given("Lines", Lines), CommandLimits.Count("Lines", Lines, 100_000));

        public readonly AssetDateSource Source;
        public readonly string SourceId;
        public readonly IReadOnlyList<string> Lines;

        /// <summary>Why it was refused, or null when it applied.</summary>
        public string Reason { get; private set; }

        public SetAssetDateOverridesCommand(AssetDateSource source, string sourceId, IReadOnlyList<string> lines)
        {
            Source = source;
            SourceId = sourceId ?? throw new ArgumentNullException(nameof(sourceId));
            Lines = lines ?? Array.Empty<string>();
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!AssetDateOverrides.IsSaved(Source))
            {
                Reason = $"{Source} overrides follow the game's setup and packages; they are not set by command";
                return;
            }

            var errors = new List<string>();
            List<AssetDateOverride> overrides = AssetDateOverrides.ReadLines(Source, SourceId, Lines, errors);
            if (errors.Count > 0)
            {
                Reason = errors[0];
                return;
            }

            AssetDateOverrides.Game.Set(Source, SourceId, overrides);
            Reason = null;
        }
    }

    /// <summary>Drops what a policy (or the scenario) says about asset dates: a ban is lifted. Nothing happens when it said nothing.</summary>
    public sealed class RemoveAssetDateOverridesCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Given("SourceId", SourceId);

        public readonly AssetDateSource Source;
        public readonly string SourceId;

        public RemoveAssetDateOverridesCommand(AssetDateSource source, string sourceId)
        {
            Source = source;
            SourceId = sourceId ?? throw new ArgumentNullException(nameof(sourceId));
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (AssetDateOverrides.IsSaved(Source))
            {
                AssetDateOverrides.Game.Remove(Source, SourceId);
            }
        }
    }
}
