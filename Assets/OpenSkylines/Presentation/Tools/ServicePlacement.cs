using System;
using System.Collections.Generic;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Presentation.Tools
{
    /// <summary>
    /// The placement maths of the service building tool (issue #278,
    /// docs/design/SERVICES.md), Unity-free so they can be tested: the menu
    /// by category, which asset a type is drawn as, its footprint and
    /// entrance, and how steep its site is. <c>ServiceTool</c> checks a site
    /// with them.
    /// </summary>
    public static class ServicePlacement
    {
        /// <summary>
        /// The steepest site a service building takes, rise over run: as
        /// steep as shops build on (<c>SlopedSite.MaxSlopeByUse</c>), since a
        /// school or a clinic wants level floors and a step-free entrance.
        /// </summary>
        public const float MaxSlope = 0.20f;

        /// <summary>Footprint used for a type with no model in the loaded packages, metres.</summary>
        public const float StandInSize = 20f;

        /// <summary>The categories that have types, in registry order, each with its types in registration order.</summary>
        public static List<(ServiceCategory category, List<ServiceType> types)> Menu(ServiceRegistry registry)
        {
            var menu = new List<(ServiceCategory, List<ServiceType>)>();
            if (registry == null) return menu;
            foreach (ServiceCategory category in registry.Categories)
            {
                var types = new List<ServiceType>(registry.TypesOf(category.Id));
                if (types.Count > 0) menu.Add((category, types));
            }

            return menu;
        }

        /// <summary>
        /// The asset a type is put up as: the first of its assets that
        /// <paramref name="resolve"/> turns into a full id (the catalog has it
        /// and the calendar offers it), or null when none does.
        /// </summary>
        public static string AssetFor(ServiceType type, Func<string, string> resolve)
        {
            if (type == null || resolve == null) return null;
            foreach (string id in type.AssetIds)
            {
                string full = resolve(id);
                if (!string.IsNullOrEmpty(full)) return full;
            }

            return null;
        }

        /// <summary>How many it serves at once with the share of its staff at work (0 to 10 000).</summary>
        public static int EffectiveCapacity(ServiceType type, int staffingBp)
        {
            if (type == null) return 0;
            if (type.Demand == ServiceDemand.Graves) return type.Capacity; // graves stay, staff or not (issue #291)
            if (type.Demand == ServiceDemand.Evacuees) return type.Capacity; // a shelter's cots and roof, staff or not (issue #358)
            if (type.Waste != null && type.Waste.Kind == WasteFacilityKind.Landfill) return type.Capacity; // a landfill's tonnes in all (issue #284)
            int bp = Math.Max(0, Math.Min(10_000, staffingBp));
            return (int)((long)type.Capacity * bp / 10_000);
        }

        /// <summary>The radius within which a building serves at full strength: half its range (<see cref="StraightLineReach"/>).</summary>
        public static float FullStrengthRadius(ServiceType type) => type == null ? 0f : type.RangeMetres * 0.5f;

        /// <summary>
        /// The corners of a footprint <paramref name="width"/> across and
        /// <paramref name="depth"/> deep, centred on (x, z), its front turned
        /// to <paramref name="yawDegrees"/> clockwise from north (+Z): back
        /// left, back right, front right, front left.
        /// </summary>
        public static (float x, float z)[] Corners(float x, float z, float yawDegrees, float width, float depth)
        {
            Axes(yawDegrees, out float fx, out float fz, out float rx, out float rz);
            float hw = width * 0.5f, hd = depth * 0.5f;
            (float, float) P(float across, float along) => (x + rx * across + fx * along, z + rz * across + fz * along);
            return new[] { P(-hw, -hd), P(hw, -hd), P(hw, hd), P(-hw, hd) };
        }

        /// <summary>The middle of the front, where the entrance is.</summary>
        public static (float x, float z) Entrance(float x, float z, float yawDegrees, float depth)
        {
            Axes(yawDegrees, out float fx, out float fz, out _, out _);
            return (x + fx * depth * 0.5f, z + fz * depth * 0.5f);
        }

        /// <summary>The front (forward) and right-hand directions of a heading in degrees clockwise from north.</summary>
        public static void Axes(float yawDegrees, out float fx, out float fz, out float rx, out float rz)
        {
            double a = yawDegrees * Math.PI / 180.0;
            fx = (float)Math.Sin(a);
            fz = (float)Math.Cos(a);
            rx = fz;
            rz = -fx;
        }

        /// <summary>
        /// The steepest fall across a footprint, rise over run, from the
        /// ground at its corners (in <see cref="Corners"/> order): the
        /// gradients across and along it combined.
        /// </summary>
        public static float Slope(float backLeft, float backRight, float frontRight, float frontLeft, float width, float depth)
        {
            float across = width > 0.01f ? (backRight + frontRight - backLeft - frontLeft) * 0.5f / width : 0f;
            float along = depth > 0.01f ? (frontLeft + frontRight - backLeft - backRight) * 0.5f / depth : 0f;
            return (float)Math.Sqrt(across * across + along * along);
        }
    }
}
