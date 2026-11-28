using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Sets the opening rules of the movable bridge nearest a point (#39,
    /// <see cref="OpeningRules"/>): on request or to a timetable, bans (rush
    /// hours), the least time shut between openings, the longest open, and
    /// whether trains and emergency vehicles hold an opening back. A traffic
    /// order of the traffic office. Addressed by position so replays do not
    /// depend on numbering.
    /// </summary>
    public sealed class SetMovableBridgeRulesCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Given("Rules", Rules);

        /// <summary>How near the bridge's middle the point must be, metres.</summary>
        public const float SnapRadius = 150f;

        public readonly float3 Point;
        public readonly OpeningRules Rules;

        public bool Applied { get; private set; }

        /// <summary>Why the command did nothing, in English for the UI to translate; null when applied.</summary>
        public string Refusal { get; private set; }

        public SetMovableBridgeRulesCommand(float3 point, OpeningRules rules)
        {
            Point = point;
            Rules = (rules ?? OpeningRules.Default()).Clean();
        }

        public void Apply(EntityManager em, ulong tick)
        {
            Applied = false;
            Refusal = null;
            MovableBridge b = Find(Point, out string refusal);
            if (b == null)
            {
                Refusal = refusal;
                return;
            }

            Applied = MovableBridgeSession.Bridges.SetRules(b.Id, Rules);
        }

        /// <summary>The movable bridge nearest a point, or null with the reason.</summary>
        public static MovableBridge Find(float3 point, out string refusal)
        {
            refusal = null;
            if (!MapSession.HasMap)
            {
                refusal = Translations.Mark("There is no map.");
                return null;
            }

            MovableBridge b = MovableBridgeSession.Bridges.Nearest(point.x, point.z, SnapRadius);
            if (b == null) refusal = Translations.Mark("There is no movable bridge there.");
            return b;
        }
    }

    /// <summary>
    /// Opens the movable bridge nearest a point once, as the bridge-keeper would
    /// for a boat (#39): it lowers its barriers, opens when its span is clear and
    /// its rules allow, stays open for <see cref="MovableBridge.ManualOpenSeconds"/>
    /// (longer while boats pass) and shuts. A traffic order of the traffic office.
    /// </summary>
    public sealed class OpenMovableBridgeCommand : ISimCommand
    {
        public readonly float3 Point;

        public bool Applied { get; private set; }

        /// <summary>Why the command did nothing, in English for the UI to translate; null when applied.</summary>
        public string Refusal { get; private set; }

        public OpenMovableBridgeCommand(float3 point) => Point = point;

        public void Apply(EntityManager em, ulong tick)
        {
            Applied = false;
            MovableBridge b = SetMovableBridgeRulesCommand.Find(Point, out string refusal);
            Refusal = refusal;
            if (b != null) Applied = MovableBridgeSession.Bridges.OpenOnce(b.Id);
        }
    }
}
