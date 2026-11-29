using System.Collections.Generic;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.People
{
    /// <summary>Saves the city's viewpoints (issue #790). A save from before has none.</summary>
    [SaveSection]
    public sealed class ViewpointSaveSection : SaveSection
    {
        public const string SectionId = "people.viewpoints";

        public override string Id => SectionId;
        public override int Version => Viewpoints.Layout;

        public override void Write(SaveWriter w) => ViewpointSession.Current.Write(w.Out);

        public override void Read(SaveReader r) => ViewpointSession.Current.Read(r.In);

        public override void ReadMissing(SaveReader reader) => ViewpointSession.Current.Clear();
    }

    /// <summary>Which viewpoints people can get to: those with a street near enough.</summary>
    public static class ViewpointStreets
    {
        public static bool HasStreet(EntityManager em, in Viewpoint v) =>
            RoadNetworkEditor.FindSegment(em, new float3(v.X, v.Y, v.Z), Viewpoints.StreetReachMetres, out _) != Entity.Null;

        /// <summary>The viewpoints with a street, in the order they were marked; null when there are none.</summary>
        public static List<Viewpoint> Reachable(EntityManager em)
        {
            List<Viewpoint> reachable = null;
            foreach (Viewpoint v in ViewpointSession.Current.All)
            {
                if (HasStreet(em, v)) (reachable ??= new List<Viewpoint>()).Add(v);
            }

            return reachable;
        }
    }
}
