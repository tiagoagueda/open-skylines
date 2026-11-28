using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Roads;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Names (or, with an empty name, unnames) the road segment nearest a point
    /// (issue #566, <see cref="RoadName"/>), and with <see cref="WholeStreet"/>
    /// every segment joined to it end to end that had its old name. The name is
    /// cleaned (<see cref="StreetNames.Clean"/>: control characters dropped, at
    /// most <see cref="StreetNames.MaxChars"/> characters). The municipality's
    /// roads office decides (<see cref="Permissions.RoadsBuild"/>, through
    /// politics as road edits are); a state road's name is the state's.
    /// Addressed by position so replays do not depend on entity ids.
    /// </summary>
    public sealed class RenameStreetCommand : ISimCommand, IWorldGovernedCommand, IValidatedCommand
    {
        /// <summary>Longest name a command may carry before it is cleaned, characters (a peer's copy is checked again).</summary>
        public const int MaxSentChars = 256;

        public readonly float3 Point;
        public readonly string Name;
        public readonly bool WholeStreet;

        public bool Applied { get; private set; }

        /// <summary>Segments renamed.</summary>
        public int Renamed { get; private set; }

        /// <summary>Why it did nothing (translatable, <see cref="Translations.Mark"/>), or null.</summary>
        public string Reason { get; private set; }

        public RenameStreetCommand(float3 point, string name, bool wholeStreet = true)
        {
            Point = point;
            Name = StreetNames.Clean(name);
            WholeStreet = wholeStreet;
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
            Entity segment = RoadNetworkEditor.FindSegment(em, Point, RoadSpec.SnapRadius, out _);
            if (segment == Entity.Null)
            {
                Reason = Translations.Mark("There is no road there.");
                return;
            }

            string old = StreetNameEditor.Get(em, segment);
            if (StreetNameEditor.Set(em, segment, Name)) Renamed++;
            if (WholeStreet && old.Length > 0)
            {
                // The street goes on through bends and junctions while its segments have the old name.
                var seen = new System.Collections.Generic.HashSet<Entity> { segment };
                var next = new System.Collections.Generic.Queue<Entity>();
                next.Enqueue(segment);
                while (next.Count > 0 && seen.Count < 10_000)
                {
                    RoadSegment s = em.GetComponentData<RoadSegment>(next.Dequeue());
                    foreach (Entity node in new[] { s.Start, s.End })
                    {
                        if (!em.HasBuffer<NodeSegment>(node)) continue;
                        // Copied first: naming a segment adds or removes a component, which moves the buffers.
                        var arms = new System.Collections.Generic.List<Entity>();
                        foreach (NodeSegment n in em.GetBuffer<NodeSegment>(node, isReadOnly: true)) arms.Add(n.Segment);
                        foreach (Entity arm in arms)
                        {
                            if (!seen.Add(arm) || StreetNameEditor.Get(em, arm) != old) continue;
                            if (StreetNameEditor.Set(em, arm, Name)) Renamed++;
                            next.Enqueue(arm);
                        }
                    }
                }
            }

            Applied = Renamed > 0;
            if (!Applied) Reason = Translations.Mark("The road already has that name.");
        }
    }
}
