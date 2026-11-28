using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Adds a deck to the bridge or tunnel of the segment nearest a point
    /// (issue #34): a railway beside a road on one wider deck or in a second
    /// cell of its tunnel, or a second level under or over it (a double-deck
    /// bridge). The deck is a road or railway of its own, with its own ends;
    /// <see cref="RoadNetworkEditor.AddToStructure"/> checks and prices it,
    /// and the deck's owner pays. Addressed by position so replays do not
    /// depend on entity ids.
    /// </summary>
    public sealed class AddStructureDeckCommand : ISimCommand, IWorldGovernedCommand, IIssuedCommand
    {
        public readonly float3 Point;
        public readonly CrossSection Section;
        public readonly StructureLevel Level;

        /// <summary>Beside: on the left of the structure's own deck (looking along it), rather than the right.</summary>
        public readonly bool Left;

        [Net.RulesOnly(TerraformContext.Game)] public readonly TerraformContext Context;

        /// <summary>What was built, or why not.</summary>
        public RoadNetworkEditor.ShareOutcome Outcome { get; private set; }

        public string Reason { get; private set; }

        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        public string PermissionIn(EntityManager em) =>
            RoadCharges.PermissionAt(em, Point, RoadSpec.SnapRadius, Permissions.RoadsBuild, Section);

        public AddStructureDeckCommand(float3 point, CrossSection section, StructureLevel level, bool left = false)
            : this(point, section, level, left, GameSession.TerraformContext)
        {
        }

        public AddStructureDeckCommand(float3 point, CrossSection section, StructureLevel level, bool left, TerraformContext context)
        {
            Point = point;
            Section = section?.Clone();
            Level = level;
            Left = left;
            Context = context;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Entity host = RoadNetworkEditor.FindSegment(entityManager, Point, RoadSpec.SnapRadius, out _);
            if (host == Entity.Null || Section == null)
            {
                Outcome = new RoadNetworkEditor.ShareOutcome { Problem = ShareProblem.NotAStructure };
                Reason = RoadCharges.Refuse(entityManager, Issuer, Why(ShareProblem.NotAStructure));
                return;
            }

            TransportOwner owner = RoadCosts.OwnerOf(Section);
            bool free = Context == TerraformContext.ScenarioEditor;
            long paving = 0;
            if (!free)
            {
                // The deck's own paving, track and fittings, as for any road of its length.
                RoadSegment data = entityManager.GetComponentData<RoadSegment>(host);
                paving = RoadCosts.Build(Section, data.Length).Total;
                if (!RoadCharges.CanAfford(owner, paving))
                {
                    Reason = RoadCharges.Refuse(entityManager, Issuer, Translations.Mark("The city cannot afford this deck."));
                    return;
                }
            }

            Outcome = RoadNetworkEditor.AddToStructure(entityManager, host, Section, Level, Left, Context);
            if (!Outcome.Built)
            {
                Reason = Why(Outcome.Problem) is string why ? RoadCharges.Refuse(entityManager, Issuer, why) : null;
                return;
            }

            if (!free)
            {
                paving = RoadCosts.Build(Section, Outcome.Length).Total;
                RoadCharges.Pay(owner, paving, Section);
                RoadCharges.PayStructures(owner, Outcome.Cost, Section);
            }
        }

        /// <summary>Why a deck could not be added, in English (translated when shown).</summary>
        public static string Why(ShareProblem problem) => problem switch
        {
            ShareProblem.NotAStructure => Translations.Mark("There is no bridge or tunnel there to carry it."),
            ShareProblem.TooSteep => Translations.Mark("The structure is too steep for what it would carry."),
            ShareProblem.TooTight => Translations.Mark("The structure curves too tightly for what it would carry."),
            ShareProblem.CannotCarryDeck => Translations.Mark("This structure cannot carry a deck there."),
            ShareProblem.NoRoomBelow => Translations.Mark("There is no room for a deck under this bridge."),
            ShareProblem.TooLow => Translations.Mark("The deck would pass too low over what is under it."),
            ShareProblem.Taken => Translations.Mark("The structure already carries a deck there."),
            ShareProblem.BadSection => Translations.Mark("That cross-section cannot be built."),
            _ => null,
        };
    }
}
