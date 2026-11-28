using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Zoning;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Lists the building under <see cref="Point"/> as heritage, or with
    /// <see cref="Listed"/> false lifts its listing (issue #277,
    /// <see cref="HeritageListing"/>). Free in the scenario editor and in god
    /// mode. In a game listing is a change to the urban plan (decision kind
    /// <c>land_use_plan_change</c>) and lifting a listing is decided like a
    /// heritage demolition (<c>heritage_demolition</c>): the command goes to
    /// politics as a proposal and its approved copy is carried out once
    /// enacted (<see cref="Proposed"/>). Refused, with <see cref="Reason"/>,
    /// where there is no building, one coming down, or one already so.
    /// Needs <c>planning.land_use_plan</c>.
    /// </summary>
    public sealed class SetHeritageListingCommand : ISimCommand, IProposalPayload, IIssuedCommand
    {
        /// <summary>Who issued it (set by ApplyCommandsSystem): its proposal, when it goes to politics, is their party's (issue #546).</summary>
        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        public readonly float2 Point;
        public readonly bool Listed;
        [Net.RulesOnly] public readonly bool Editor;

        /// <summary>Politics approved it (the copy carried out once enacted): no vote again.</summary>
        [Net.RulesOnly] public readonly bool Approved;

        /// <summary>The listing changed.</summary>
        public bool Changed { get; private set; }

        /// <summary>Politics took it as a proposal: nothing changes until it is approved.</summary>
        public bool Proposed { get; private set; }

        /// <summary>Why it was refused or is waiting (translatable, <see cref="Translations.Mark"/>), or null.</summary>
        public string Reason { get; private set; }

        public bool Done { get; private set; }

        public SetHeritageListingCommand(float2 point, bool listed) : this(point, listed, GameSession.IsScenarioEditor)
        {
        }

        public SetHeritageListingCommand(float2 point, bool listed, bool editor, bool approved = false)
        {
            Point = point;
            Listed = listed;
            Editor = editor;
            Approved = approved;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Done = true;
            Entity e = HeritageProtection.BuildingAt(entityManager, Point);
            bool has = e != Entity.Null;
            Reason = HeritageListing.ListingRefusal(has, has && entityManager.HasComponent<UnderDemolition>(e), HeritageProtection.IsListed(entityManager, e), Listed);
            if (Reason != null)
            {
                return;
            }

            Building b = entityManager.GetComponentData<Building>(e);
            if (!Editor && !Approved && !GameSetup.Current.Has(Cheats.GodModeGovernment))
            {
                var at = new MapPoint((int)math.round(b.Footprint.Centre.x), (int)math.round(b.Footprint.Centre.y));
                ProposalRequest request = Listed
                    ? HeritageListing.ListRequest(CommandSponsor.Of(this), b.BuiltYear, at, AsApproved())
                    : HeritageListing.DelistRequest(CommandSponsor.Of(this), b.BuiltYear, at, AsApproved());
                if (!PoliticsSession.Gate(request, out _))
                {
                    Proposed = true;
                    Reason = Listed
                        ? Translations.Mark("Proposed: the building is listed once it is approved.")
                        : Translations.Mark("Proposed: the listing is lifted once it is approved.");
                    return;
                }
            }

            int year = 0;
            using (EntityQuery q = entityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>()))
            {
                // The scenario editor's listings stand before the game begins: no year.
                if (!Editor && q.TryGetSingleton(out SimClock clock)) year = GameCalendar.YearOf(clock.CalendarMs);
            }

            Changed = HeritageProtection.SetListed(entityManager, e, Listed, year);
        }

        /// <summary>The copy politics carries out once it approves the change.</summary>
        public SetHeritageListingCommand AsApproved() => new SetHeritageListingCommand(Point, Listed, Editor, approved: true);

        // Kept in saved games while its proposal is open.
        public string PayloadId => "zoning.heritage_listing";

        public void WritePayload(System.IO.BinaryWriter o)
        {
            o.Write(Point.x);
            o.Write(Point.y);
            o.Write(Listed);
            o.Write(Editor);
        }

        [ProposalPayloadReader("zoning.heritage_listing")]
        static SetHeritageListingCommand ReadPayload(System.IO.BinaryReader i)
        {
            var point = new float2(i.ReadSingle(), i.ReadSingle());
            bool listed = i.ReadBoolean();
            return new SetHeritageListingCommand(point, listed, i.ReadBoolean(), approved: true);
        }
    }
}
