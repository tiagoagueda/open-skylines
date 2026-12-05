using System;
using System.IO;
using OpenSquare.Core;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Notifications;
using OpenSquare.Core.Politics;
using OpenSquare.Core.Services;
using OpenSquare.Core.Utilities;
using OpenSquare.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Commands
{
    /// <summary>
    /// The mayor asks the state for a public service the state runs (a
    /// hospital, a police station, a court; issue #579) at a place, offering
    /// to pay a share of its building cost. Granted at the state's quarterly
    /// review, the state builds it (<see cref="StateServiceCommand"/>), runs
    /// and pays for it, and the city pays its share. The AI mayor's office asks
    /// too (issued by <see cref="GovernanceActors.Ai"/> while the AI is mayor).
    /// </summary>
    public sealed class LobbyForServiceCommand : PoliticsCommand
    {
        public readonly string Service;
        public readonly float2 Position;
        public readonly float Yaw;

        /// <summary>The share of the cost the city offers to pay, in basis points.</summary>
        public readonly int CityShareBp;

        public LobbyForServiceCommand(string service, float2 position, float yaw = 0f, int cityShareBp = 0)
        {
            Service = service ?? string.Empty;
            Position = position;
            Yaw = yaw;
            CityShareBp = cityShareBp;
        }

        protected override string Act(PoliticsWorld w)
        {
            ServiceRegistry registry = ServiceRegistry.Current;
            ServiceType type = registry.Find(Service) ?? registry.ForAsset(Service);
            if (type == null)
            {
                return Translations.Mark("There is no such public service.");
            }

            if (!ServiceOwnership.StateRun(type.CategoryId))
            {
                return Translations.Mark("The city builds this service itself; only the state's are asked of the state.");
            }

            var spec = new LobbySpec
            {
                Kind = LobbyKind.Service,
                Title = new LocalText(type.Name),
                Target = type.CategoryId,
                CostCents = Math.Max(1, type.BuildCostCents),
                CityShareBp = CityShareBp,
                HasLocation = true,
                Location = new MapPoint((int)math.round(Position.x), (int)math.round(Position.y)),
                Payload = new StateServiceCommand(Service, Position, Yaw),
            };
            return w.RequestFromState(spec, Issuer == GovernanceActors.Ai, out string refusal) == null ? refusal : null;
        }
    }

    /// <summary>
    /// The state builds a public service it granted the city's request for
    /// (issue #579): the building, as the state's (its cost is the state's,
    /// it runs it). Only the rules (a granted request) or the state's office
    /// issue it. Kept in saved games while the request waits (payload <c>state.service</c>).
    /// </summary>
    public sealed class StateServiceCommand : ISimCommand, IGovernedCommand, IProposalPayload, IStateWork
    {
        [Net.NotSent] public int RequestId { get; set; }

        public readonly string Service;
        public readonly float2 Position;
        public readonly float Yaw;

        /// <summary>Why the state could not build it, in English, or null.</summary>
        public string Reason { get; private set; }

        public StateServiceCommand(string service, float2 position, float yaw)
        {
            Service = service ?? string.Empty;
            Position = position;
            Yaw = yaw;
        }

        public string Permission => Permissions.StateServices;

        public void Apply(EntityManager entityManager, ulong tick)
        {
            // As the state, whoever runs the service (the placement's "editor" hand), already granted: never put to the city's vote.
            var build = new PlaceServiceBuildingCommand(Service, Position, Yaw, true, approved: true);
            build.Apply(entityManager, tick);
            Reason = build.Placed != 0 ? null : build.Reason ?? Translations.Mark("The state could not build there.");
            if (Reason == null)
            {
                // What it really cost the state (issue #579): the building's own price list, as built.
                ServiceType type = ServiceRegistry.Current.Find(Service) ?? ServiceRegistry.Current.ForAsset(Service);
                StateWorks.Settle(RequestId, build.CostCents > 0 ? build.CostCents : type?.BuildCostCents ?? 0);
            }

            if (Reason != null)
            {
                using EntityQuery q = entityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
                long now = q.TryGetSingleton(out SimClock clock) ? clock.CalendarMs : 0;
                NotificationFeed.Post(now, NotificationArea.Politics, Importance.Warning, Translations.T("The state could not build the service it granted"),
                    Translations.T(Reason), source: "politics");
            }
        }

        public string PayloadId => "state.service";

        public void WritePayload(BinaryWriter o)
        {
            o.Write(Service);
            o.Write(Position.x);
            o.Write(Position.y);
            o.Write(Yaw);
        }

        [ProposalPayloadReader("state.service")]
        static StateServiceCommand ReadPayload(BinaryReader i)
        {
            string service = i.ReadString();
            var position = new float2(i.ReadSingle(), i.ReadSingle());
            return new StateServiceCommand(service, position, i.ReadSingle());
        }
    }
}

namespace OpenSquare.Commands
{
    /// <summary>A state work a granted request builds (issue #579): it is told the request, to settle what it really cost.</summary>
    public interface IStateWork
    {
        /// <summary>The lobbying request granted for it, 0 when none (the state's office built it of its own).</summary>
        int RequestId { get; set; }
    }

    /// <summary>
    /// The state's real spending on granted works (issue #579): its share comes off its budget, the city pays (or gets
    /// back) its share of the difference. Works that take <paramref name="worksDays"/> show as under way until then (issue #829).
    /// </summary>
    public static class StateWorks
    {
        public static void Settle(int requestId, long spentCents, int worksDays = 0)
        {
            PoliticsWorld w = PoliticsSession.Current;
            if (requestId <= 0 || w == null)
            {
                return;
            }

            long city = w.SettleStateCost(requestId, spentCents, worksDays);
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget == null || city == 0) return;
            if (city > 0) budget.Pay("cofunding:state_works", city);
            else budget.Receive("cofunding:state_works", -city);
        }
    }

    /// <summary>
    /// The mayor asks the state for a line of the grid the ruleset gives the
    /// state (a transmission line, issue #579) between two points, offering
    /// to pay a share of it. Granted, the state builds it
    /// (<see cref="StateGridCommand"/>) and the city pays its share.
    /// </summary>
    public sealed class LobbyForGridCommand : PoliticsCommand
    {
        public readonly string Type;
        public readonly float3 From;
        public readonly float3 To;
        public readonly int CityShareBp;

        public LobbyForGridCommand(string type, float3 from, float3 to, int cityShareBp = 0)
        {
            Type = type ?? string.Empty;
            From = from;
            To = to;
            CityShareBp = cityShareBp;
        }

        protected override string Act(PoliticsWorld w)
        {
            LineType line = UtilityCatalog.Line(Type);
            if (line == null || !Transmission.StateBuilds(UtilityRules.Current, line))
            {
                return Translations.Mark("Only the state's lines are asked of the state.");
            }

            float3 middle = (From + To) * 0.5f;
            var spec = new LobbySpec
            {
                Kind = LobbyKind.Grid,
                Title = line.TitleText,
                Target = line.Id,
                CostCents = Math.Max(1, UtilityEditor.LineCostCents(line, From, To)),
                CityShareBp = CityShareBp,
                HasLocation = true,
                Location = new MapPoint((int)math.round(middle.x), (int)math.round(middle.z)),
                Payload = new StateGridCommand(Type, From, To),
            };
            return w.RequestFromState(spec, Issuer == GovernanceActors.Ai, out string refusal) == null ? refusal : null;
        }
    }

    /// <summary>The state builds a line of its grid it granted the city's request for (issue #579), as the state's. Payload <c>state.grid</c> while the request waits.</summary>
    public sealed class StateGridCommand : ISimCommand, IGovernedCommand, IProposalPayload, IStateWork
    {
        public readonly string Type;
        public readonly float3 From;
        public readonly float3 To;

        [Net.NotSent] public int RequestId { get; set; }

        public string Reason { get; private set; }

        public StateGridCommand(string type, float3 from, float3 to)
        {
            Type = type ?? string.Empty;
            From = from;
            To = to;
        }

        public string Permission => Permissions.StateGrid;

        public void Apply(EntityManager entityManager, ulong tick)
        {
            var build = new BuildUtilityLineCommand(Type, From, To, false) { AsState = true };
            build.Apply(entityManager, tick);
            Reason = build.Built != Entity.Null ? null : build.Reason ?? Translations.Mark("The state could not build the line there.");
            if (Reason == null)
            {
                LineType line = UtilityCatalog.Line(Type);
                StateWorks.Settle(RequestId, line == null ? 0 : UtilityEditor.LineCostCents(line, From, To));
            }
        }

        public string PayloadId => "state.grid";

        public void WritePayload(BinaryWriter o)
        {
            o.Write(Type);
            o.Write(From.x); o.Write(From.y); o.Write(From.z);
            o.Write(To.x); o.Write(To.y); o.Write(To.z);
        }

        [ProposalPayloadReader("state.grid")]
        static StateGridCommand ReadPayload(BinaryReader i)
        {
            string type = i.ReadString();
            var from = new float3(i.ReadSingle(), i.ReadSingle(), i.ReadSingle());
            return new StateGridCommand(type, from, new float3(i.ReadSingle(), i.ReadSingle(), i.ReadSingle()));
        }
    }

    /// <summary>
    /// The mayor asks the state for a station of the grid the ruleset gives
    /// the state (a substation or another facility of its power or gas layers,
    /// issue #608) at a place, offering to pay a share of it. Granted, the
    /// state builds it (<see cref="StateFacilityCommand"/>) and the city pays
    /// its share. A request for the grid, like a line's.
    /// </summary>
    public sealed class LobbyForGridFacilityCommand : PoliticsCommand, IValidatedCommand
    {
        public readonly string Type;
        public readonly float3 Position;
        public readonly float Yaw;
        public readonly int CityShareBp;

        public LobbyForGridFacilityCommand(string type, float3 position, float yaw = 0f, int cityShareBp = 0)
        {
            Type = type ?? string.Empty;
            Position = position;
            Yaw = yaw;
            CityShareBp = cityShareBp;
        }

        public string Validate()
        {
            if (!math.all(math.isfinite(Position)) || !math.isfinite(Yaw)) return "the place must be finite";
            return CityShareBp < 0 || CityShareBp > 10_000 ? "the city's share is out of range" : null;
        }

        protected override string Act(PoliticsWorld w)
        {
            FacilityType facility = UtilityCatalog.Facility(Type);
            // A solar site is drawn, not placed: it has no one spot to ask for.
            if (facility == null || facility.SolarSite || !Transmission.StateBuilds(UtilityRules.Current, facility))
            {
                return Translations.Mark("Only the state's stations are asked of the state.");
            }

            var spec = new LobbySpec
            {
                Kind = LobbyKind.Grid,
                Title = facility.TitleText,
                Target = facility.Id,
                CostCents = Math.Max(1, facility.CostCents),
                CityShareBp = CityShareBp,
                HasLocation = true,
                Location = new MapPoint((int)math.round(Position.x), (int)math.round(Position.z)),
                Payload = new StateFacilityCommand(Type, Position, Yaw),
            };
            return w.RequestFromState(spec, Issuer == GovernanceActors.Ai, out string refusal) == null ? refusal : null;
        }
    }

    /// <summary>The state builds a station of its grid it granted the city's request for (issue #608), as the state's. Payload <c>state.facility</c> while the request waits.</summary>
    public sealed class StateFacilityCommand : ISimCommand, IGovernedCommand, IProposalPayload, IStateWork, IValidatedCommand
    {
        public readonly string Type;
        public readonly float3 Position;
        public readonly float Yaw;

        [Net.NotSent] public int RequestId { get; set; }

        public string Reason { get; private set; }

        public StateFacilityCommand(string type, float3 position, float yaw)
        {
            Type = type ?? string.Empty;
            Position = position;
            Yaw = yaw;
        }

        public string Validate() => math.all(math.isfinite(Position)) && math.isfinite(Yaw) ? null : "the place must be finite";

        public string Permission => Permissions.StateGrid;

        public void Apply(EntityManager entityManager, ulong tick)
        {
            // Already granted: never put to the city's vote.
            var build = new PlaceUtilityFacilityCommand(Type, Position, Yaw, false, approved: true) { AsState = true };
            build.Apply(entityManager, tick);
            if (build.Placed != Entity.Null)
            {
                Reason = null;
                StateWorks.Settle(RequestId, UtilityCatalog.Facility(Type)?.CostCents ?? 0);
                return;
            }

            Reason = build.Reason ?? Translations.Mark("The state could not build there.");
            using EntityQuery q = entityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            long now = q.TryGetSingleton(out SimClock clock) ? clock.CalendarMs : 0;
            NotificationFeed.Post(now, NotificationArea.Politics, Importance.Warning, Translations.T("The state could not build the station it granted"),
                Translations.T(Reason), source: "politics");
        }

        public string PayloadId => "state.facility";

        public void WritePayload(BinaryWriter o)
        {
            o.Write(Type);
            o.Write(Position.x); o.Write(Position.y); o.Write(Position.z);
            o.Write(Yaw);
        }

        [ProposalPayloadReader("state.facility")]
        static StateFacilityCommand ReadPayload(BinaryReader i)
        {
            string type = i.ReadString();
            var position = new float3(i.ReadSingle(), i.ReadSingle(), i.ReadSingle());
            return new StateFacilityCommand(type, position, i.ReadSingle());
        }
    }

    /// <summary>The mayor objects to a project the state announced in the municipality (issue #579): weighed when its notice runs out.</summary>
    public sealed class ObjectToStateProjectCommand : PoliticsCommand
    {
        public readonly int RequestId;

        public ObjectToStateProjectCommand(int requestId) => RequestId = requestId;

        protected override string Act(PoliticsWorld w) => w.ObjectToStateProject(RequestId, out string refusal) ? null : refusal;
    }
}
