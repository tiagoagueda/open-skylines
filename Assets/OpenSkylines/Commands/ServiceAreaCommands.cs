using System.Collections.Generic;
using OpenSkylines.Core.Transit;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Changes a robotaxi service's service area (issue #423; docs/TRANSIT.md
    /// "On-demand mobility"): back to the whole municipality, a drawn polygon
    /// added (<see cref="Points"/> its corners), or a brush's circle painted or
    /// erased (<see cref="Points"/>[0] its middle, <see cref="Radius"/>). Rides
    /// starting or ending outside the area are refused. Refused, with
    /// <see cref="Reason"/>, for a type that is not a robotaxi service. Permission
    /// <c>transport.lines</c>; the transport tools' robotaxi area tools send it.
    /// </summary>
    public sealed class SetServiceAreaCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>Furthest from the origin a point may be, metres.</summary>
        public const float MaxCoordinate = 1_000_000f;

        public readonly string Type;
        public readonly ServiceAreaEdit Edit;
        public readonly float2[] Points;
        public readonly float Radius;

        /// <summary>Cells changed when applied; <see cref="Reason"/> says why not when refused.</summary>
        public int Changed { get; private set; } = -1;
        public string Reason { get; private set; }

        public SetServiceAreaCommand(string type, ServiceAreaEdit edit, float2[] points, float radius = 0f)
        {
            Type = type;
            Edit = edit;
            Points = points;
            Radius = radius;
        }

        public string Validate()
        {
            string problem = CommandLimits.First(CommandLimits.Given("Type", Type), CommandLimits.Count("Points", Points, OnDemandMobility.MaxAreaCorners),
                Edit > ServiceAreaEdit.Erase ? $"Edit {(int)Edit} is not a kind of change" : null,
                Edit == ServiceAreaEdit.AddPolygon && (Points == null || Points.Length < 3) ? "a polygon needs three corners" : null,
                (Edit == ServiceAreaEdit.Paint || Edit == ServiceAreaEdit.Erase)
                    ? CommandLimits.First(Points == null || Points.Length < 1 ? "a brush needs its middle" : null,
                        CommandLimits.Range("Radius", Radius, OnDemandMobility.MinBrushMetres, OnDemandMobility.MaxBrushMetres))
                    : null);
            if (problem != null || Points == null) return problem;
            foreach (float2 p in Points)
            {
                problem = CommandLimits.First(CommandLimits.Range("X", p.x, -MaxCoordinate, MaxCoordinate), CommandLimits.Range("Z", p.y, -MaxCoordinate, MaxCoordinate));
                if (problem != null) return problem;
            }

            return null;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            OnDemandSystem system = OnDemandSystem.Of(entityManager.World);
            if (system == null)
            {
                Reason = Core.Localization.Translations.Mark("There is no such on-demand service.");
                Changed = 0;
                return;
            }

            var points = new List<(float x, float z)>();
            if (Points != null)
            {
                foreach (float2 p in Points) points.Add((p.x, p.y));
            }

            Changed = system.Mobility.EditArea(Type, Edit, points, Radius, MobilityCatalog.Types, out string reason);
            Reason = reason;
        }
    }
}
