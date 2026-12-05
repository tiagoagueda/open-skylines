using System;
using System.IO;
using OpenSquare.Core;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Notifications;
using OpenSquare.Core.Politics;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Roads.Bridges;
using OpenSquare.Core.Roads.Lanes;
using OpenSquare.Core.Setup;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Commands
{
    // Lobbying the state (issue #325): the mayor asks the state for its roads,
    // railways and co-funding; the national government decides each quarter
    // out of its budget for the municipality (Core/Politics/Lobbying.cs).

    /// <summary>
    /// The mayor asks the state to build a road or railway of the state's
    /// (a trunk road, a motorway, a main line) along a curve the player drew,
    /// offering to pay a share of it. Granted, the state builds it
    /// (<see cref="StateWorksCommand"/>) and the city pays its share.
    /// </summary>
    public sealed class LobbyForWorksCommand : PoliticsCommand
    {
        public readonly Bezier3 Curve;
        public readonly CrossSection Section;
        public readonly RoadVerticalMode Vertical;
        public readonly RoadShape Shape;

        /// <summary>What the works are expected to cost (the tool's plan), in cents.</summary>
        public readonly long EstimateCents;

        /// <summary>The share of the cost the city offers to pay, in basis points.</summary>
        public readonly int CityShareBp;

        public LobbyForWorksCommand(Bezier3 curve, CrossSection section, RoadVerticalMode vertical, RoadShape shape, long estimateCents, int cityShareBp = 0)
        {
            Curve = curve;
            Section = section?.Clone();
            Vertical = vertical;
            Shape = shape;
            EstimateCents = estimateCents;
            CityShareBp = cityShareBp;
        }

        protected override string Act(PoliticsWorld w)
        {
            if (Section == null || !RoadCosts.IsState(Section))
            {
                return Translations.Mark("Only the state's roads and railways are asked of the state.");
            }

            Bezier3 flat = Curve;
            flat.A.y = flat.B.y = flat.C.y = flat.D.y = 0f;
            long cost = EstimateCents > 0 ? EstimateCents : OpenSquare.Simulation.Utilities.UtilityEditor.RoadBuildCost(Section, flat, flat.Length()).Total;
            long metres = (long)Math.Round(flat.Length() / 10.0) * 10;
            float3 middle = Curve.Position(0.5f);
            var spec = new LobbySpec
            {
                Kind = LobbyKind.Works,
                Title = new LocalText("{0}, {1}", new LocalText(Section.Name ?? Section.Id ?? "road"), LocalText.Length(metres)),
                Target = Section.Id,
                CostCents = Math.Max(1, cost),
                CityShareBp = CityShareBp,
                HasLocation = true,
                Location = new MapPoint((int)Math.Round(middle.x), (int)Math.Round(middle.z)),
                Payload = new StateWorksCommand(Curve, Section, Vertical, Shape),
            };
            return w.RequestFromState(spec, out string refusal) == null ? refusal : null;
        }
    }

    /// <summary>The mayor asks the state to co-fund the city's projects of one kind (a project tag), the city paying at least 15 % of the whole.</summary>
    public sealed class LobbyForFundingCommand : PoliticsCommand
    {
        public readonly string Tag;
        public readonly long AmountCents;
        public readonly int CityShareBp;

        public LobbyForFundingCommand(string tag, long amountCents, int cityShareBp)
        {
            Tag = tag;
            AmountCents = amountCents;
            CityShareBp = cityShareBp;
        }

        protected override string Act(PoliticsWorld w)
        {
            if (Tag == null || !System.Linq.Enumerable.Contains(PoliticsWorld.FundingTags, Tag))
            {
                return Translations.Mark("The state does not co-fund that.");
            }

            var spec = new LobbySpec
            {
                Kind = LobbyKind.Funding,
                Title = new LocalText(PoliticsWorld.FundingName(Tag)),
                Target = Tag,
                CostCents = AmountCents,
                CityShareBp = CityShareBp,
            };
            return w.RequestFromState(spec, out string refusal) == null ? refusal : null;
        }
    }

    /// <summary>The mayor meets the government about a waiting request, paid from the party's funds.</summary>
    public sealed class LobbyMeetingCommand : PoliticsCommand
    {
        public readonly int RequestId;

        public LobbyMeetingCommand(int requestId) => RequestId = requestId;

        protected override string Act(PoliticsWorld w) => w.MeetAboutLobby(RequestId, out string refusal) ? null : refusal;
    }

    /// <summary>The mayor takes back a request to the state that is still waiting.</summary>
    public sealed class WithdrawLobbyCommand : PoliticsCommand
    {
        public readonly int RequestId;

        public WithdrawLobbyCommand(int requestId) => RequestId = requestId;

        protected override string Act(PoliticsWorld w) => w.WithdrawLobby(RequestId) ? null : Translations.Mark("The state has already answered.");
    }

    /// <summary>
    /// The state builds a road or railway it granted the city's request for:
    /// a <see cref="BuildRoadCommand"/> issued by the rules, paid by the state
    /// (its spending is totalled in <see cref="GameSession.StateRoadSpent"/>).
    /// Kept in saved games while the request waits (payload <c>state.works</c>).
    /// </summary>
    public sealed class StateWorksCommand : ISimCommand, IGovernedCommand, IProposalPayload, IStateWork
    {
        /// <summary>The granted request (issue #579), to settle what the works really cost; 0 for none.</summary>
        [Net.NotSent] public int RequestId { get; set; }

        public readonly Bezier3 Curve;
        public readonly CrossSection Section;
        public readonly RoadVerticalMode Vertical;
        public readonly RoadShape Shape;

        /// <summary>Why the state could not build it, in English, or null.</summary>
        public string Reason { get; private set; }

        public StateWorksCommand(Bezier3 curve, CrossSection section, RoadVerticalMode vertical, RoadShape shape)
        {
            Curve = curve;
            Section = section?.Clone();
            Vertical = vertical;
            Shape = shape;
        }

        /// <summary>The state's own: only the rules (a granted request) or the state's office issue it.</summary>
        public string Permission => RoadCosts.StatePermission(Section);

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (Section == null)
            {
                Reason = Translations.Mark("The road type asked for is gone.");
                return;
            }

            long startMs = Now(entityManager);
            var build = new BuildRoadCommand(Curve, GameSession.TerraformContext, Section, Vertical, shape: Shape) { Issuer = GovernanceActors.Rules };
            build.Apply(entityManager, tick);
            Reason = build.SegmentsCreated > 0 ? null : build.Reason ?? Translations.Mark("The works could not be built there.");
            if (Reason == null)
            {
                // The state pays what the works really cost (issue #579); they are under way for their days (issue #829).
                StateWorks.Settle(RequestId, build.CostCents, WorksDays(entityManager, startMs));
            }

            if (Reason != null)
            {
                using EntityQuery q = entityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
                long now = q.TryGetSingleton(out SimClock clock) ? clock.CalendarMs : 0;
                NotificationFeed.Post(now, NotificationArea.Politics, Importance.Warning, Translations.T("The state could not build {0}", Translations.T(Section.Name ?? Section.Id ?? "road")),
                    Translations.T(Reason), source: "politics");
            }
        }

        static long Now(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            return q.TryGetSingleton(out SimClock clock) ? clock.CalendarMs : 0;
        }

        /// <summary>
        /// The days until the construction works started at <paramref name="startMs"/> (the road just laid) end, or 0
        /// when none were started (built at once: the scenario editor, instant construction).
        /// </summary>
        static int WorksDays(EntityManager em, long startMs)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<OpenSquare.Simulation.Roads.RoadWorks>());
            using Unity.Collections.NativeArray<OpenSquare.Simulation.Roads.RoadWorks> works =
                q.ToComponentDataArray<OpenSquare.Simulation.Roads.RoadWorks>(Unity.Collections.Allocator.Temp);
            long end = startMs;
            foreach (OpenSquare.Simulation.Roads.RoadWorks w in works)
            {
                if (w.Kind == RoadWorksKind.Construction && w.StartMs == startMs && w.EndMs > end) end = w.EndMs;
            }

            return end <= startMs ? 0 : (int)((end - startMs + OpenSquare.Core.Calendar.GameCalendar.MsPerDay - 1) / OpenSquare.Core.Calendar.GameCalendar.MsPerDay);
        }

        public string PayloadId => "state.works";

        public void WritePayload(BinaryWriter o)
        {
            foreach (float3 p in new[] { Curve.A, Curve.B, Curve.C, Curve.D })
            {
                o.Write(p.x);
                o.Write(p.y);
                o.Write(p.z);
            }

            o.Write(Section?.Id ?? string.Empty);
            o.Write((byte)Vertical);
            o.Write((int)Shape.Bridge);
            o.Write(Shape.StartElevation);
            o.Write(Shape.EndElevation);
            o.Write(Shape.Walls);   // retaining walls instead of slopes (#571); payloads saved before read without it
        }

        /// <summary>Reads it back: the preset by its id (an edited preset comes back as the preset).</summary>
        [ProposalPayloadReader("state.works")]
        static StateWorksCommand ReadPayload(BinaryReader i)
        {
            var points = new float3[4];
            for (int k = 0; k < 4; k++)
            {
                points[k] = new float3(i.ReadSingle(), i.ReadSingle(), i.ReadSingle());
            }

            string presetId = i.ReadString();
            var vertical = (RoadVerticalMode)i.ReadByte();
            var shape = new RoadShape { Bridge = (BridgeStyle)i.ReadInt32(), StartElevation = i.ReadSingle(), EndElevation = i.ReadSingle() };
            if (i.BaseStream.Position < i.BaseStream.Length) shape.Walls = i.ReadBoolean();   // #571
            CrossSection section = string.IsNullOrEmpty(presetId) ? null : RoadPresets.Get(presetId, GameSetup.Current.TrafficSides);
            return new StateWorksCommand(new Bezier3(points[0], points[1], points[2], points[3]), section, vertical, shape);
        }
    }
}
