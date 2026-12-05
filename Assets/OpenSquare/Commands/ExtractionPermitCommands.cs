using OpenSquare.Core;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Geology;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Notifications;
using OpenSquare.Core.Politics;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Terrain;
using OpenSquare.Simulation.Economy;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Commands
{
    /// <summary>
    /// Asks for an environmental permit (issue #136, <see cref="ExtractionPermits"/>):
    /// extraction premises of <see cref="Resource"/> (aggregates, clay,
    /// metal_ore, coal, salt, oil_gas, geothermal) may then open with their
    /// centre inside the disc. It goes through politics first, under the
    /// ruleset's <c>environmental_permit</c> approvals, as a contested project
    /// with the neighbours' opposition (<see cref="ExtractionPermits.Request"/>),
    /// and is granted from its approved copy once enacted. In the scenario
    /// editor it is granted at once. Refused, with <see cref="Reason"/>, for a
    /// resource not dug from the ground or off the map. Needs
    /// <c>planning.land_use_plan</c>: what may be dug where is a planning matter.
    /// </summary>
    public sealed class RequestExtractionPermitCommand : ISimCommand, IProposalPayload, IValidatedCommand, IIssuedCommand
    {
        /// <summary>Who issued it (set by ApplyCommandsSystem): its proposal, when it goes to politics, is their party's (issue #546).</summary>
        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => RadiusM == ExtractionPermits.ClampRadius(RadiusM) ? null : "RadiusM is out of range";

        public readonly string Resource;
        public readonly float2 Centre;
        public readonly int RadiusM;

        /// <summary>Made in the scenario editor (granted at once), captured when made so replays agree.</summary>
        [Net.RulesOnly] public readonly bool Editor;

        /// <summary>Politics approved it (the copy carried out once enacted): no vote again.</summary>
        [Net.RulesOnly] public readonly bool Approved;

        /// <summary>Politics took it as a proposal: no permit until it is approved.</summary>
        public bool Proposed { get; private set; }

        /// <summary>The permit granted, or null.</summary>
        public ExtractionPermit Permit { get; private set; }

        /// <summary>Why it was refused or is waiting (translatable, <see cref="Translations.Mark"/>), or null.</summary>
        public string Reason { get; private set; }

        public RequestExtractionPermitCommand(string resource, float2 centre, int radiusM = ExtractionPermits.DefaultRadiusM)
            : this(resource, centre, radiusM, GameSession.IsScenarioEditor)
        {
        }

        public RequestExtractionPermitCommand(string resource, float2 centre, int radiusM, bool editor, bool approved = false)
        {
            Resource = resource;
            Centre = math.round(centre);
            RadiusM = ExtractionPermits.ClampRadius(radiusM);
            Editor = editor;
            Approved = approved;
        }

        MapPoint At => new MapPoint((int)Centre.x, (int)Centre.y);

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!ExtractionPermits.Needed(Resource))
            {
                Reason = Translations.Mark("Only quarries, clay pits, mines, oil and gas fields and geothermal wells need an environmental permit.");
                return;
            }

            if (!MapSession.HasMap)
            {
                Reason = Translations.Mark("That is off the map.");
                return;
            }

            float2 min = MapSession.Current.Definition.Min, max = MapSession.Current.Definition.Max;
            if (Centre.x < min.x || Centre.y < min.y || Centre.x > max.x || Centre.y > max.y)
            {
                Reason = Translations.Mark("That is off the map.");
                return;
            }

            if (!Editor && !Approved && !GameSetup.Current.Has(Cheats.GodModeGovernment))
            {
                ProposalRequest request = ExtractionPermits.Request(CommandSponsor.Of(this), Resource, At, RadiusM, AsApproved());
                if (!PoliticsSession.Gate(request, out _))
                {
                    Proposed = true;
                    Reason = Translations.Mark("Proposed: the environmental permit is granted once it is approved.");
                    return;
                }
            }

            Permit = ExtractionPermitSession.Current.Grant(Resource, At, RadiusM, Today(entityManager));
            if (Editor) return;

            // The player hears of it, however long politics took (issue #614). Output only: nothing reads the timeline back.
            float ground = MapSession.Current.HeightAt(Centre);
            NotificationFeed.Post(NowMs(entityManager), NotificationArea.Politics, Importance.Notable, ExtractionPermits.GrantedNotice(Resource),
                location: new float3(Centre.x, ground, Centre.y), source: "politics");
        }

        static long NowMs(EntityManager entityManager)
        {
            using EntityQuery query = entityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            return query.TryGetSingleton(out SimClock clock) ? clock.CalendarMs : 0;
        }

        /// <summary>The copy politics carries out once it approves the permit.</summary>
        public RequestExtractionPermitCommand AsApproved() => new RequestExtractionPermitCommand(Resource, Centre, RadiusM, Editor, approved: true);

        // Kept in saved games while its proposal is open.
        public string PayloadId => "geology.extraction_permit";

        public void WritePayload(System.IO.BinaryWriter o)
        {
            o.Write(Resource ?? string.Empty);
            o.Write(Centre.x);
            o.Write(Centre.y);
            o.Write(RadiusM);
            o.Write(Editor);
        }

        [ProposalPayloadReader("geology.extraction_permit")]
        static RequestExtractionPermitCommand ReadPayload(System.IO.BinaryReader i)
        {
            string resource = i.ReadString();
            var centre = new float2(i.ReadSingle(), i.ReadSingle());
            int radius = i.ReadInt32();
            return new RequestExtractionPermitCommand(resource, centre, radius, i.ReadBoolean(), approved: true);
        }

        static long Today(EntityManager entityManager)
        {
            using EntityQuery query = entityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            return query.TryGetSingleton(out SimClock clock) ? clock.DayNumber : 0;
        }
    }

    /// <summary>
    /// Revokes the environmental permit <see cref="Id"/> (issue #136), or,
    /// with no id, the lowest-numbered one whose disc holds
    /// <see cref="Point"/>. No new extraction site opens there afterwards;
    /// the sites already working carry on until they close. The mayor's
    /// decision; needs <c>planning.land_use_plan</c>.
    /// </summary>
    public sealed class RevokeExtractionPermitCommand : ISimCommand
    {
        public readonly int Id;
        public readonly float2 Point;

        /// <summary>The permit revoked, or 0.</summary>
        public int Revoked { get; private set; }

        public string Reason { get; private set; }

        public RevokeExtractionPermitCommand(int id)
        {
            Id = id;
        }

        public RevokeExtractionPermitCommand(float2 point)
        {
            Point = math.round(point);
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            ExtractionPermits permits = ExtractionPermitSession.Current;
            ExtractionPermit p = Id != 0 ? permits.Get(Id) : permits.At(new MapPoint((int)Point.x, (int)Point.y));
            if (p == null || !permits.Revoke(p.Id))
            {
                Reason = Translations.Mark("No environmental permit there.");
                return;
            }

            Revoked = p.Id;
        }
    }
}
