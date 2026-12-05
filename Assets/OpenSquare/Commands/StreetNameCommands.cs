using OpenSquare.Core.Localization;
using OpenSquare.Core.Politics;
using OpenSquare.Core.Roads;
using OpenSquare.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Commands
{
    /// <summary>
    /// Renames a street (issues #566, #627): every segment of the street
    /// (<see cref="RoadStreet"/>) of the road nearest a point, or of
    /// <see cref="Street"/> when given, which must be that road's. The name is
    /// cleaned (<see cref="StreetNames.Clean"/>: control characters dropped, at
    /// most <see cref="StreetNames.MaxChars"/> characters); every street has
    /// one, so an empty name is refused. The municipality's roads office
    /// decides (<see cref="Permissions.RoadsBuild"/>, through politics as road
    /// edits are); a state road's name is the state's. Addressed by position
    /// so replays do not depend on entity ids.
    /// </summary>
    public sealed class RenameStreetCommand : ISimCommand, IWorldGovernedCommand, IValidatedCommand
    {
        /// <summary>Longest name a command may carry before it is cleaned, characters (a peer's copy is checked again).</summary>
        public const int MaxSentChars = 256;

        public readonly float3 Point;
        public readonly string Name;

        /// <summary>The street renamed; 0 for whichever the road at <see cref="Point"/> is on.</summary>
        public readonly uint Street;

        public bool Applied { get; private set; }

        /// <summary>Segments renamed.</summary>
        public int Renamed { get; private set; }

        /// <summary>Why it did nothing (translatable, <see cref="Translations.Mark"/>), or null.</summary>
        public string Reason { get; private set; }

        public RenameStreetCommand(float3 point, string name, uint street = 0)
        {
            Point = point;
            Name = StreetNames.Clean(name);
            Street = street;
        }

        public string Validate() => CommandLimits.First(
            Name != null && Name.Length <= MaxSentChars ? null : "Name is too long",
            Name == StreetNames.Clean(Name) ? null : "Name has characters a street name may not",
            CommandLimits.Range("Point.x", Point.x, -1e6f, 1e6f), CommandLimits.Range("Point.z", Point.z, -1e6f, 1e6f));

        public string PermissionIn(EntityManager em) => RoadCharges.PermissionAt(em, Point, RoadSpec.SnapRadius, Permissions.RoadsBuild);

        public void Apply(EntityManager em, ulong tick)
        {
            Applied = false;
            Renamed = 0;
            Reason = null;
            Entity segment = RoadNetworkEditor.FindSegment(em, Point, RoadSpec.SnapRadius, out _);
            if (segment == Entity.Null)
            {
                Reason = Translations.Mark("There is no road there.");
                return;
            }

            if (string.IsNullOrEmpty(Name))
            {
                Reason = Translations.Mark("A street needs a name.");
                return;
            }

            uint street = StreetEditor.StreetOf(em, segment);
            if (Street != 0 && Street != street)
            {
                Reason = Translations.Mark("That road is no longer on the street.");
                return;
            }

            // A segment not given its street yet (built this tick), or a railway: only it.
            if (street == 0) Renamed = StreetNameEditor.Set(em, segment, Name) ? 1 : 0;
            else Renamed = StreetEditor.Rename(em, street, Name);

            Applied = Renamed > 0;
            if (!Applied) Reason = Translations.Mark("The road already has that name.");
        }
    }

    /// <summary>
    /// Joins two streets that meet (issue #627): the street of the road at
    /// <see cref="Other"/> becomes part of the street of the road at
    /// <see cref="Point"/>, and takes its name. Who may rename streets may join them.
    /// </summary>
    public sealed class JoinStreetsCommand : ISimCommand, IWorldGovernedCommand, IValidatedCommand
    {
        public readonly float3 Point;
        public readonly float3 Other;

        public bool Applied { get; private set; }

        /// <summary>Segments that changed street.</summary>
        public int Moved { get; private set; }

        /// <summary>Why it did nothing (translatable, <see cref="Translations.Mark"/>), or null.</summary>
        public string Reason { get; private set; }

        public JoinStreetsCommand(float3 point, float3 other)
        {
            Point = point;
            Other = other;
        }

        public string Validate() => CommandLimits.First(
            CommandLimits.Range("Point.x", Point.x, -1e6f, 1e6f), CommandLimits.Range("Point.z", Point.z, -1e6f, 1e6f),
            CommandLimits.Range("Other.x", Other.x, -1e6f, 1e6f), CommandLimits.Range("Other.z", Other.z, -1e6f, 1e6f));

        public string PermissionIn(EntityManager em) => RoadCharges.PermissionAt(em, Point, RoadSpec.SnapRadius, Permissions.RoadsBuild);

        public void Apply(EntityManager em, ulong tick)
        {
            Applied = false;
            Moved = 0;
            Reason = null;
            uint street = StreetEditor.StreetOf(em, RoadNetworkEditor.FindSegment(em, Point, RoadSpec.SnapRadius, out _));
            uint other = StreetEditor.StreetOf(em, RoadNetworkEditor.FindSegment(em, Other, RoadSpec.SnapRadius, out _));
            if (street == 0 || other == 0)
            {
                Reason = Translations.Mark("There is no street there.");
                return;
            }

            if (street == other)
            {
                Reason = Translations.Mark("They are already one street.");
                return;
            }

            Moved = StreetEditor.Join(em, street, other);
            Applied = Moved > 0;
            if (!Applied) Reason = Translations.Mark("The two streets do not meet.");
        }
    }

    /// <summary>
    /// Splits a street in two at a node (issue #627): the road at
    /// <see cref="Side"/> and the rest of its street on that side of the node
    /// at <see cref="Node"/> become a new street, with a new name. Who may
    /// rename streets may split them.
    /// </summary>
    public sealed class SplitStreetCommand : ISimCommand, IWorldGovernedCommand, IValidatedCommand
    {
        /// <summary>How near the node the point must be, metres.</summary>
        public const float NodeRadius = RoadSpec.SnapRadius;

        public readonly float3 Node;
        public readonly float3 Side;

        public bool Applied { get; private set; }

        /// <summary>The new street's id, 0 when it did nothing.</summary>
        public uint NewStreet { get; private set; }

        /// <summary>Why it did nothing (translatable, <see cref="Translations.Mark"/>), or null.</summary>
        public string Reason { get; private set; }

        public SplitStreetCommand(float3 node, float3 side)
        {
            Node = node;
            Side = side;
        }

        public string Validate() => CommandLimits.First(
            CommandLimits.Range("Node.x", Node.x, -1e6f, 1e6f), CommandLimits.Range("Node.z", Node.z, -1e6f, 1e6f),
            CommandLimits.Range("Side.x", Side.x, -1e6f, 1e6f), CommandLimits.Range("Side.z", Side.z, -1e6f, 1e6f));

        public string PermissionIn(EntityManager em) => RoadCharges.PermissionAt(em, Side, RoadSpec.SnapRadius, Permissions.RoadsBuild);

        public void Apply(EntityManager em, ulong tick)
        {
            Applied = false;
            NewStreet = 0;
            Reason = null;
            Entity segment = RoadNetworkEditor.FindSegment(em, Side, RoadSpec.SnapRadius, out _);
            if (segment == Entity.Null || StreetEditor.StreetOf(em, segment) == 0)
            {
                Reason = Translations.Mark("There is no street there.");
                return;
            }

            Entity node = RoadNetworkEditor.FindNode(em, Node, NodeRadius);
            RoadSegment data = em.GetComponentData<RoadSegment>(segment);
            if (node == Entity.Null || (node != data.Start && node != data.End))
            {
                Reason = Translations.Mark("Pick a junction or bend at an end of the road.");
                return;
            }

            NewStreet = StreetEditor.Split(em, segment, node);
            Applied = NewStreet != 0;
            if (!Applied) Reason = Translations.Mark("The street does not go on past that point.");
        }
    }
}
