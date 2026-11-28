using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Makes a multimodal hub (issue #195) of the stops, stations, coach
    /// terminals, car parks, people mover stations, taxi ranks and bike share
    /// stations within <see cref="Radius"/> metres of a point that are in no
    /// hub yet. Refused, with <see cref="Reason"/>, without a stop there or
    /// anything to group it with. Free: it is signs and timetables.
    /// </summary>
    public sealed class GroupHubCommand : ISimCommand, IGovernedCommand
    {
        public readonly string Name;
        public readonly float3 Point;
        public readonly float Radius;

        /// <summary>The new hub's id, or 0.</summary>
        public int Hub { get; private set; }
        public string Reason { get; private set; }

        public string Permission => Permissions.TransportFacilities;

        public GroupHubCommand(string name, float3 point, float radius = TransitHubs.GroupMetres)
        {
            Name = name;
            Point = point;
            Radius = radius;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            TransitHubSystem system = TransitHubSystem.Of(entityManager.World);
            if (system == null)
            {
                Reason = Translations.Mark("There is no public transport here.");
                return;
            }

            TransitHub hub = system.Hubs.Group(Name, Point.x, Point.z, Radius, TransitHubSystem.Candidates(entityManager), out string reason);
            Reason = reason;
            Hub = hub?.Id ?? 0;
        }
    }

    /// <summary>
    /// Places a hub as a unit: each of its facilities (a station, a bus
    /// interchange, tram stops, a car park...) as <see cref="PlaceTransportFacilityCommand"/>
    /// would, paid for together, then groups them, with the taxi ranks and bike
    /// share stations around them that are in no hub yet, under one name.
    /// Refused as a whole when the city cannot afford it all; a part the
    /// ground refuses is left out (<see cref="Reason"/> says why) and the rest
    /// still make the hub.
    /// </summary>
    public sealed class PlaceHubCommand : ISimCommand, IGovernedCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.First(CommandLimits.Given("Parts", Parts), CommandLimits.Count("Parts", Parts, 256));

        public readonly struct Part
        {
            public readonly string Type;
            public readonly float3 Position;
            public readonly float Yaw;
            public readonly int Levels;

            public Part(string type, float3 position, float yaw = 0f, int levels = 0)
            {
                Type = type;
                Position = position;
                Yaw = yaw;
                Levels = levels;
            }
        }

        public readonly string Name;
        public readonly IReadOnlyList<Part> Parts;
        [Net.RulesOnly] public readonly bool Editor;

        public int Hub { get; private set; }
        public readonly List<Entity> Placed = new List<Entity>();
        public string Reason { get; private set; }
        public long CostCents { get; private set; }

        public string Permission => Permissions.TransportFacilities;

        public PlaceHubCommand(string name, IReadOnlyList<Part> parts)
            : this(name, parts, GameSession.IsScenarioEditor)
        {
        }

        public PlaceHubCommand(string name, IReadOnlyList<Part> parts, bool editor)
        {
            Name = name;
            Parts = parts ?? new Part[0];
            Editor = editor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            TransitHubSystem system = TransitHubSystem.Of(entityManager.World);
            if (system == null || Parts.Count == 0)
            {
                Reason = Translations.Mark("There is no public transport here.");
                return;
            }

            if (!Editor)
            {
                long estimate = 0;
                foreach (Part p in Parts)
                {
                    TransportFacilityType type = TransportCatalog.Type(p.Type);
                    if (type != null) estimate += TransportEditor.CostCents(entityManager, type, p.Position, p.Yaw, p.Levels);
                }

                MunicipalBudget budget = EconomySession.Current?.Budget;
                if (budget != null && !budget.CanAfford(estimate))
                {
                    Reason = Translations.Mark("The city cannot afford it.");
                    return;
                }
            }

            var members = new List<HubMember>();
            float3 centre = float3.zero;
            foreach (Part p in Parts)
            {
                var place = new PlaceTransportFacilityCommand(p.Type, p.Position, p.Yaw, p.Levels, Editor);
                place.Apply(entityManager, tick);
                CostCents += place.CostCents;
                if (place.Placed == Entity.Null)
                {
                    Reason ??= place.Reason;
                    continue;
                }

                Placed.Add(place.Placed);
                HubMember? m = TransitHubSystem.MemberOf(entityManager, place.Placed);
                if (m.HasValue)
                {
                    members.Add(m.Value);
                    centre += new float3(m.Value.X, 0f, m.Value.Z);
                }
            }

            if (members.Count == 0)
            {
                Reason ??= Translations.Mark("A hub needs a stop or station.");
                return;
            }

            // The ranks and docks already standing around it join it.
            centre /= members.Count;
            foreach (HubMember m in TransitHubs.Near(TransitHubSystem.Candidates(entityManager), centre.x, centre.z, TransitHubs.GroupMetres))
            {
                if (m.Kind != HubMemberKind.Stop && system.Hubs.HubOf(m.Kind, m.Key) == null) members.Add(m);
            }

            TransitHub hub = system.Hubs.Create(Name, members, out string reason);
            Hub = hub?.Id ?? 0;
            Reason ??= reason;
        }
    }

    /// <summary>Renames a hub (an empty name for the default one).</summary>
    public sealed class RenameHubCommand : ISimCommand, IGovernedCommand
    {
        public readonly int Hub;
        public readonly string Name;

        public bool Done { get; private set; }

        public string Permission => Permissions.TransportFacilities;

        public RenameHubCommand(int hub, string name)
        {
            Hub = hub;
            Name = name;
        }

        public void Apply(EntityManager entityManager, ulong tick) => Done = TransitHubSystem.Of(entityManager.World)?.Hubs.Rename(Hub, Name) ?? false;
    }

    /// <summary>Breaks a hub up: its stops, stations and the rest stay, each on its own again.</summary>
    public sealed class RemoveHubCommand : ISimCommand, IGovernedCommand
    {
        public readonly int Hub;

        public bool Done { get; private set; }

        public string Permission => Permissions.TransportRemove;

        public RemoveHubCommand(int hub) => Hub = hub;

        public void Apply(EntityManager entityManager, ulong tick) => Done = TransitHubSystem.Of(entityManager.World)?.Hubs.Remove(Hub) ?? false;
    }

    /// <summary>
    /// Adds the stop, station, rank or dock nearest a point (within
    /// <see cref="Radius"/>) to a hub, or with <see cref="Hub"/> 0 takes it out
    /// of the hub it is in. Addressed by position so replays do not depend on
    /// entity ids.
    /// </summary>
    public sealed class SetHubMemberCommand : ISimCommand, IGovernedCommand
    {
        public readonly int Hub;
        public readonly float3 Point;
        public readonly float Radius;

        public string Reason { get; private set; }

        public string Permission => Permissions.TransportFacilities;

        public SetHubMemberCommand(int hub, float3 point, float radius = 15f)
        {
            Hub = hub;
            Point = point;
            Radius = radius;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            TransitHubs hubs = TransitHubSystem.Of(entityManager.World)?.Hubs;
            List<HubMember> near = hubs == null ? null : TransitHubs.Near(TransitHubSystem.Candidates(entityManager), Point.x, Point.z, Radius);
            if (near == null || near.Count == 0)
            {
                Reason = Translations.Mark("There is no stop, station, rank or dock there.");
                return;
            }

            HubMember m = near[0];
            if (Hub == 0)
            {
                Reason = hubs.Leave(m.Kind, m.Key) ? null : Translations.Mark("It is in no hub.");
                return;
            }

            Reason = hubs.Join(Hub, m);
        }
    }
}
