using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Underground;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>Shared by the tunnel commands (issue #235).</summary>
    static class TunnelCommandRules
    {
        /// <summary>How far from a tunnel a command's point may be, metres.</summary>
        public const float Radius = 12f;

        public static long NowMs(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            return q.CalculateEntityCount() == 1 ? q.GetSingleton<SimClock>().CalendarMs : 0;
        }

        /// <summary>The road tunnel at a point, or null with the refusal (in English, for the UI to translate).</summary>
        public static TunnelOperationsSystem.Tunnel Find(EntityManager em, float3 point, out string refusal)
        {
            refusal = null;
            if (!MapSession.HasMap)
            {
                refusal = Translations.Mark("There is no map.");
                return null;
            }

            TunnelOperationsSystem.Tunnel tunnel = TunnelOperationsSystem.FindRoadTunnel(em, point, Radius);
            if (tunnel == null)
            {
                refusal = Translations.Mark("There is no road tunnel there.");
            }
            else if (tunnel.UnderConstruction)
            {
                refusal = Translations.Mark("The tunnel is still being built.");
                return null;
            }

            return tunnel;
        }
    }

    /// <summary>
    /// Sets the dangerous-goods category (ADR 1.9.5, issue #235, <see cref="TunnelDangerousGoods"/>)
    /// of the road tunnel nearest a point: A (anything) to E (no dangerous goods), or
    /// <see cref="TunnelAdr.Auto"/> to follow the tunnel rules. A traffic order of the
    /// municipality's traffic office, like a lorry ban; on the state's roads, the state's. The
    /// lanes are rebuilt with it on the next tick; vehicles already on their way keep their
    /// routes. Addressed by position so replays do not depend on entity ids.
    /// </summary>
    public sealed class SetTunnelDangerousGoodsCommand : ISimCommand, IWorldGovernedCommand
    {
        public readonly float3 Point;
        public readonly TunnelAdr Category;

        public bool Applied { get; private set; }

        /// <summary>Why the command did nothing, in English for the UI to translate; null when applied.</summary>
        public string Refusal { get; private set; }

        public SetTunnelDangerousGoodsCommand(float3 point, TunnelAdr category)
        {
            Point = point;
            Category = TunnelDangerousGoods.Clean(category);
        }

        /// <summary>The traffic office's (<see cref="Permissions.RoadsTraffic"/>); on a state road, the state's.</summary>
        public string PermissionIn(EntityManager em) => RoadCharges.PermissionAt(em, Point, TunnelCommandRules.Radius, Permissions.RoadsTraffic);

        public void Apply(EntityManager em, ulong tick)
        {
            Applied = false;
            TunnelOperationsSystem.Tunnel tunnel = TunnelCommandRules.Find(em, Point, out string refusal);
            Refusal = refusal;
            if (tunnel == null)
            {
                return;
            }

            if (TunnelOperationsSystem.SetCategory(em, tunnel, Category))
            {
                RoadNetworkEditor.Touch(em, em.GetComponentData<RoadSegment>(tunnel.Segments[0]).Start);
            }

            Applied = true;
        }
    }

    /// <summary>
    /// Closes the road tunnel nearest a point for works now (issue #235): maintenance, an
    /// inspection, a refit, for <see cref="Days"/>; all of it, or (<see cref="HalfAtATime"/>,
    /// tunnels with two or more lanes each way) half its lanes at a time. Works already under
    /// way there carry on to the later end. The roads department's (<c>roads.build</c>); on the
    /// state's roads, the state's. Routine closures are scheduled by themselves
    /// (<see cref="TunnelMaintenance"/>).
    /// </summary>
    public sealed class CloseTunnelForWorksCommand : ISimCommand, IWorldGovernedCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Range("Days", Days, 1, MaxDays);

        public const int MaxDays = 3_650;

        public readonly float3 Point;
        public readonly int Days;
        public readonly bool HalfAtATime;

        public bool Applied { get; private set; }

        /// <summary>Why the command did nothing, in English for the UI to translate; null when applied.</summary>
        public string Refusal { get; private set; }

        public CloseTunnelForWorksCommand(float3 point, int days, bool halfAtATime = false)
        {
            Point = point;
            Days = math.clamp(days, 1, MaxDays);
            HalfAtATime = halfAtATime;
        }

        public string PermissionIn(EntityManager em) => RoadCharges.PermissionAt(em, Point, TunnelCommandRules.Radius, Permissions.RoadsBuild);

        public void Apply(EntityManager em, ulong tick)
        {
            Applied = false;
            TunnelOperationsSystem.Tunnel tunnel = TunnelCommandRules.Find(em, Point, out string refusal);
            Refusal = refusal;
            if (tunnel == null)
            {
                return;
            }

            if (HalfAtATime && !tunnel.Twin)
            {
                Refusal = Translations.Mark("A tunnel with one lane each way cannot stay half open.");
                return;
            }

            if (!TunnelOperationsSystem.CloseForWorks(em, tunnel, Days, HalfAtATime))
            {
                Refusal = Translations.Mark("Works take no time here: the tunnel stays open.");
                return;
            }

            RoadNetworkEditor.Touch(em, em.GetComponentData<RoadSegment>(tunnel.Segments[0]).Start);
            Applied = true;
        }
    }

    /// <summary>
    /// A fire in the road tunnel nearest a point (issue #235, <see cref="TunnelFires"/>): a car's,
    /// a lorry's or a major one, as if it had broken out by itself. A scenario's or the console's
    /// event, like a flood: needs no office.
    /// </summary>
    public sealed class StartTunnelFireCommand : ISimCommand
    {
        public readonly float3 Point;
        public readonly TunnelFireKind Kind;

        public bool Applied { get; private set; }

        /// <summary>Why the command did nothing, in English for the UI to translate; null when applied.</summary>
        public string Refusal { get; private set; }

        public StartTunnelFireCommand(float3 point, TunnelFireKind kind)
        {
            Point = point;
            Kind = kind == TunnelFireKind.None || kind > TunnelFireKind.Major ? TunnelFireKind.Car : kind;
        }

        public void Apply(EntityManager em, ulong tick)
        {
            Applied = false;
            TunnelOperationsSystem.Tunnel tunnel = TunnelCommandRules.Find(em, Point, out string refusal);
            Refusal = refusal;
            if (tunnel == null)
            {
                return;
            }

            if (TunnelOperationsSystem.Ignite(em, tunnel, Kind, TunnelCommandRules.NowMs(em), TunnelRules.Current, EconomySession.Current?.Budget))
            {
                RoadNetworkEditor.Touch(em, em.GetComponentData<RoadSegment>(tunnel.Segments[0]).Start);
                Applied = true;
            }
        }
    }
}
