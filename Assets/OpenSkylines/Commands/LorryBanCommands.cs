using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// A heavy-traffic ban on the road segment nearest a point (issue #167, <see cref="LorryBans"/>):
    /// no through lorries (<see cref="LorryBan.ExceptAccess"/>), no lorries at all
    /// (<see cref="LorryBan.All"/>), or (<see cref="LorryBan.None"/>) lifted. A traffic order of
    /// the municipality's traffic office, as turn bans are; on the state's roads, the state's.
    /// A whole district's ban is the <c>lorry_ban</c> policy, enacted through politics. The lanes
    /// are rebuilt with it on the next tick; lorries already on their way keep their routes.
    /// Addressed by position so replays do not depend on entity ids.
    /// </summary>
    public sealed class SetRoadLorryBanCommand : ISimCommand, IWorldGovernedCommand
    {
        public readonly float3 Point;
        public readonly LorryBan Ban;

        public bool Applied { get; private set; }

        /// <summary>Why the command did nothing, in English for the UI to translate; null when applied.</summary>
        public string Refusal { get; private set; }

        public SetRoadLorryBanCommand(float3 point, LorryBan ban)
        {
            Point = point;
            Ban = LorryBans.Clean(ban);
        }

        /// <summary>The traffic office's (<see cref="Permissions.RoadsTraffic"/>); on a state road, the state's.</summary>
        public string PermissionIn(EntityManager em) => RoadCharges.PermissionAt(em, Point, RoadSpec.SnapRadius, Permissions.RoadsTraffic);

        public void Apply(EntityManager em, ulong tick)
        {
            Applied = false;
            Refusal = null;
            if (!MapSession.HasMap)
            {
                Refusal = Translations.Mark("There is no map.");
                return;
            }

            Entity segment = RoadNetworkEditor.FindSegment(em, Point, RoadSpec.SnapRadius, out _);
            if (segment == Entity.Null)
            {
                Refusal = Translations.Mark("There is no road there.");
                return;
            }

            CrossSection section = SegmentCrossSection.Read(em, segment);
            if (!CarriesLorries(section))
            {
                Refusal = Translations.Mark("No lorries drive on this road.");
                return;
            }

            MapSession.Current.LorryBans.SetRoad(LaneNetworkSystem.SegmentKey(em, segment), Ban);
            Applied = true;
        }

        /// <summary>Whether any lane of a cross-section is one lorries may drive on (a footway or a railway has none).</summary>
        public static bool CarriesLorries(CrossSection section)
        {
            if (section?.Lanes == null) return false;
            foreach (LaneSpec lane in section.Lanes)
            {
                if ((lane.Type.Allowed() & VehicleMask.Lorry) != 0) return true;
            }

            return false;
        }
    }
}
