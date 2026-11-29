using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Roads;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Marks a viewpoint (issue #790, <see cref="Viewpoints"/>): the place and
    /// the camera's view of it. Planning's decision, as districts are
    /// (<c>planning.districts</c>).
    /// </summary>
    public sealed class AddViewpointCommand : ISimCommand, IPlacedCommand, IValidatedCommand
    {
        /// <summary>Longest name a command may carry before it is cleaned, characters (a peer's copy is checked again).</summary>
        public const int MaxSentChars = 256;

        /// <summary>Farthest the camera may stand from a viewpoint, metres.</summary>
        public const float MaxViewDistance = 100_000f;

        public readonly float3 Point;
        public readonly string Name;
        public readonly float Yaw;
        public readonly float Distance;
        public readonly float Tilt;

        /// <summary>The new viewpoint's number, 0 when refused.</summary>
        public int Created { get; private set; }

        /// <summary>Why it did nothing (translatable, <see cref="Translations.Mark"/>), or null.</summary>
        public string Reason { get; private set; }

        public AddViewpointCommand(float3 point, string name, float yaw, float distance, float tilt)
        {
            Point = point;
            Name = StreetNames.Clean(name);
            Yaw = math.isfinite(yaw) ? math.fmod(yaw, 360f) : 0f;
            Distance = math.clamp(distance, 0f, MaxViewDistance);
            Tilt = math.clamp(tilt, -180f, 180f);
        }

        public string Validate() => CommandLimits.First(
            Name != null && Name.Length <= MaxSentChars ? null : "Name is too long",
            Name == StreetNames.Clean(Name) ? null : "Name has characters a viewpoint's name may not",
            CommandLimits.Range("Point.x", Point.x, -1e6f, 1e6f), CommandLimits.Range("Point.y", Point.y, -1e6f, 1e6f),
            CommandLimits.Range("Point.z", Point.z, -1e6f, 1e6f), CommandLimits.Range("Yaw", Yaw, -360f, 360f),
            CommandLimits.Range("Distance", Distance, 0f, MaxViewDistance), CommandLimits.Range("Tilt", Tilt, -180f, 180f));

        public IEnumerable<float2> PlacesIn(EntityManager em)
        {
            yield return Point.xz;
        }

        public void Apply(EntityManager em, ulong tick)
        {
            Reason = null;
            Created = ViewpointSession.Current.Add(new Viewpoint
            {
                Name = Name, X = Point.x, Y = Point.y, Z = Point.z, Yaw = Yaw, Distance = Distance, Tilt = Tilt,
            });
            if (Created == 0) Reason = Translations.Mark("The city has as many viewpoints as it can keep.");
        }
    }

    /// <summary>Removes a viewpoint.</summary>
    public sealed class RemoveViewpointCommand : ISimCommand, IPlacedCommand
    {
        public readonly int Id;

        public bool Applied { get; private set; }

        public RemoveViewpointCommand(int id)
        {
            Id = id;
        }

        public IEnumerable<float2> PlacesIn(EntityManager em)
        {
            if (ViewpointSession.Current.TryGet(Id, out Viewpoint v)) yield return new float2(v.X, v.Z);
        }

        public void Apply(EntityManager em, ulong tick) => Applied = ViewpointSession.Current.Remove(Id);
    }
}
