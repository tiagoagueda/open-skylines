using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;

namespace OpenSkylines.Core.Terrain.Layers
{
    /// <summary>
    /// The kind of aerodrome a runway belongs to, which sets the size of the
    /// obstacle limitation surfaces round it (<see cref="ObstacleSurfaces.For"/>).
    /// After ICAO Annex 14, Table 4-1.
    /// </summary>
    public enum AerodromeClass : byte
    {
        /// <summary>A small airfield flown by sight (code 2, non-instrument): light aircraft.</summary>
        Airfield = 0,

        /// <summary>A regional airport with instrument approaches (code 3, non-precision).</summary>
        Regional = 1,

        /// <summary>A large airport with precision approaches (code 4, precision approach category I).</summary>
        International = 2,

        /// <summary>A helipad (issue #425; ICAO Annex 14 vol. II): its pad, and the approach and departure rising one in eight along its heading.</summary>
        Heliport = 3,
    }

    /// <summary>
    /// The obstacle limitation surfaces round a runway, simplified from ICAO
    /// Annex 14 (Table 4-1): heights are metres above the aerodrome's
    /// elevation, slopes rise per metre. Every number is a field so a mod or a
    /// ruleset could pass its own.
    /// </summary>
    public readonly struct ObstacleSurfaces
    {
        /// <summary>Half the runway strip's width: nothing stands in the strip.</summary>
        public readonly float StripHalfWidth;

        /// <summary>How far the strip, and the approach surface's inner edge, lie beyond each runway end.</summary>
        public readonly float StripEnd;

        /// <summary>The inner horizontal surface's height and its radius from the runway.</summary>
        public readonly float InnerHorizontalHeight, InnerHorizontalRadius;

        /// <summary>The conical surface: its slope outward from the inner horizontal, and how far it rises above it.</summary>
        public readonly float ConicalSlope, ConicalHeight;

        /// <summary>The approach surface: half its inner edge, how much it widens each side per metre out, and its length.</summary>
        public readonly float ApproachHalfWidth, ApproachDivergence, ApproachLength;

        /// <summary>The approach surface's first section (length and slope), its second slope, and the height where it levels off.</summary>
        public readonly float ApproachFirstLength, ApproachFirstSlope, ApproachSecondSlope, ApproachLevelHeight;

        /// <summary>The transitional surfaces' slope, up from the sides of the strip and the approach to the inner horizontal.</summary>
        public readonly float TransitionalSlope;

        /// <summary>
        /// The outer horizontal surface (issue #573; ICAO Doc 9137 part 6): its
        /// height and its radius from the runway, beyond the conical surface's
        /// top. A radius of 0 has none.
        /// </summary>
        public readonly float OuterHorizontalHeight, OuterHorizontalRadius;

        public ObstacleSurfaces(
            float stripHalfWidth, float stripEnd, float innerHorizontalHeight, float innerHorizontalRadius, float conicalSlope, float conicalHeight,
            float approachHalfWidth, float approachDivergence, float approachLength, float approachFirstLength, float approachFirstSlope,
            float approachSecondSlope, float approachLevelHeight, float transitionalSlope, float outerHorizontalHeight = 0f, float outerHorizontalRadius = 0f)
        {
            OuterHorizontalHeight = outerHorizontalHeight;
            OuterHorizontalRadius = Math.Max(0f, outerHorizontalRadius);
            StripHalfWidth = stripHalfWidth;
            StripEnd = stripEnd;
            InnerHorizontalHeight = innerHorizontalHeight;
            InnerHorizontalRadius = innerHorizontalRadius;
            ConicalSlope = conicalSlope;
            ConicalHeight = conicalHeight;
            ApproachHalfWidth = approachHalfWidth;
            ApproachDivergence = approachDivergence;
            ApproachLength = approachLength;
            ApproachFirstLength = approachFirstLength;
            ApproachFirstSlope = approachFirstSlope;
            ApproachSecondSlope = approachSecondSlope;
            ApproachLevelHeight = approachLevelHeight;
            TransitionalSlope = transitionalSlope;
        }

        /// <summary>How far from the runway's centre line any of these surfaces reaches (the approach's outer corners).</summary>
        public float Reach => Math.Max(Math.Max(
            ConicalEnd, OuterHorizontalRadius),
            (float)Math.Sqrt(Sq(StripEnd + ApproachLength) + Sq(ApproachHalfWidth + ApproachDivergence * ApproachLength)));

        /// <summary>How far from the runway the conical surface ends (the inner horizontal's radius with no conical surface).</summary>
        public float ConicalEnd => InnerHorizontalRadius + (ConicalSlope > 0f ? ConicalHeight / ConicalSlope : 0f);

        /// <summary>Height of the approach surface a distance out from its inner edge, above the aerodrome.</summary>
        public float ApproachHeight(float s)
        {
            if (s <= ApproachFirstLength) return s * ApproachFirstSlope;
            float h = ApproachFirstLength * ApproachFirstSlope;
            if (h >= ApproachLevelHeight) return h;
            return Math.Min(ApproachLevelHeight, h + (s - ApproachFirstLength) * ApproachSecondSlope);
        }

        /// <summary>The surfaces of an aerodrome class (ICAO Annex 14, Table 4-1, rounded).</summary>
        public static ObstacleSurfaces For(AerodromeClass kind) => kind switch
        {
            // Code 2, non-instrument: strip 80 m, inner horizontal 45 m out to 2.5 km, conical 5 % to 55 m above it,
            // approach from an 80 m edge widening 10 % a side at 4 % for 2.5 km, transitional 20 %.
            AerodromeClass.Airfield => new ObstacleSurfaces(40f, 60f, 45f, 2500f, 0.05f, 55f, 40f, 0.10f, 2500f, 2500f, 0.04f, 0.04f, 150f, 0.20f),
            // Code 3, non-precision: strip 280 m, inner horizontal out to 4 km, conical to 75 m, approach 3.33 % for 3 km then 2.5 %
            // up to 150 m, 15 km long, widening 15 % a side; transitional 14.3 %; an outer horizontal surface 150 m up out to 10 km.
            AerodromeClass.Regional => new ObstacleSurfaces(140f, 60f, 45f, 4000f, 0.05f, 75f, 140f, 0.15f, 15000f, 3000f, 0.0333f, 0.025f, 150f, 0.143f, 150f, 10000f),
            // A helipad (#425, #573): an 11 m pad each way, approach and departure from the pad's 22 m edge widening 15 % a side
            // at 12.5 % for 1 km (HelipadSpec.Obstructions), transitional 50 %, and (after ICAO Annex 14 vol. II's surfaces round
            // an instrument heliport, scaled to a city's pads) an inner horizontal surface 45 m up out to 300 m and a conical
            // surface rising 5 % for 55 m beyond it.
            AerodromeClass.Heliport => new ObstacleSurfaces(11f, 11f, 45f, 300f, 0.05f, 55f, 11f, 0.15f, 1000f, 1000f, 0.125f, 0.125f, 500f, 0.5f),
            // Code 4, precision category I: as code 3 with a 300 m inner edge, 2 % for the first 3 km and a 100 m conical surface;
            // the outer horizontal surface 150 m up out to 15 km.
            _ => new ObstacleSurfaces(140f, 60f, 45f, 4000f, 0.05f, 100f, 150f, 0.15f, 15000f, 3000f, 0.02f, 0.025f, 150f, 0.143f, 150f, 15000f),
        };

        static float Sq(float v) => v * v;
    }

    /// <summary>
    /// One runway's obstacle limitation surfaces (an airport cone): its two
    /// ends on the map, the aerodrome's elevation (world Y) and its class.
    /// An airport with several runways has one per runway, all with its
    /// <see cref="AirportId"/>.
    /// </summary>
    public readonly struct RunwayLimit
    {
        public readonly ulong AirportId;
        public readonly int Runway;
        public readonly AerodromeClass Class;
        public readonly float Elevation;
        public readonly float X0, Z0, X1, Z1;

        public RunwayLimit(ulong airportId, int runway, AerodromeClass kind, float elevation, float x0, float z0, float x1, float z1)
        {
            AirportId = airportId;
            Runway = runway;
            Class = kind;
            Elevation = elevation;
            X0 = x0;
            Z0 = z0;
            X1 = x1;
            Z1 = z1;
        }

        public ObstacleSurfaces Surfaces => ObstacleSurfaces.For(Class);

        /// <summary>The lowest of the runway's surfaces over a point (world Y), or positive infinity outside all of them.</summary>
        public float LimitAt(float x, float z)
        {
            ObstacleSurfaces o = Surfaces;
            float dx = X1 - X0, dz = Z1 - Z0;
            float length = (float)Math.Sqrt(dx * dx + dz * dz);
            float ux = length > 1e-3f ? dx / length : 1f, uz = length > 1e-3f ? dz / length : 0f;
            float px = x - X0, pz = z - Z0;
            float along = px * ux + pz * uz;
            float side = Math.Abs(px * -uz + pz * ux);
            float best = float.PositiveInfinity;

            // The strip: nothing above the runway's own level.
            if (along >= -o.StripEnd && along <= length + o.StripEnd)
            {
                if (side <= o.StripHalfWidth) return Elevation;
                // Transitional, up from the strip's sides.
                float t = (side - o.StripHalfWidth) * o.TransitionalSlope;
                if (t <= o.InnerHorizontalHeight) best = t;
            }

            // Inner horizontal and conical, by distance from the runway.
            float onLine = Math.Max(0f, Math.Min(length, along));
            float ex = px - ux * onLine, ez = pz - uz * onLine;
            float d = (float)Math.Sqrt(ex * ex + ez * ez);
            if (d <= o.InnerHorizontalRadius)
            {
                best = Math.Min(best, o.InnerHorizontalHeight);
            }
            else if (o.ConicalSlope > 0f && d <= o.ConicalEnd)
            {
                best = Math.Min(best, o.InnerHorizontalHeight + (d - o.InnerHorizontalRadius) * o.ConicalSlope);
            }
            else if (d <= o.OuterHorizontalRadius)
            {
                // The outer horizontal surface, past the conical surface's top (never below it).
                best = Math.Min(best, Math.Max(o.OuterHorizontalHeight, o.InnerHorizontalHeight + o.ConicalHeight));
            }

            // The approaches, out from both ends, and the transitional surfaces up from their sides.
            for (int end = 0; end < 2; end++)
            {
                float s = (end == 0 ? -along : along - length) - o.StripEnd;
                if (s < 0f || s > o.ApproachLength) continue;
                float half = o.ApproachHalfWidth + o.ApproachDivergence * s;
                float h = o.ApproachHeight(s);
                if (side <= half)
                {
                    best = Math.Min(best, h);
                }
                else
                {
                    float t = h + (side - half) * o.TransitionalSlope;
                    if (t <= o.InnerHorizontalHeight) best = Math.Min(best, t);
                }
            }

            return float.IsPositiveInfinity(best) ? best : Elevation + best;
        }

        /// <summary>The box (min x, min z, max x, max z) outside which no surface reaches.</summary>
        public LayerArea Bounds
        {
            get
            {
                float reach = Surfaces.Reach;
                return new LayerArea(Math.Min(X0, X1) - reach, Math.Min(Z0, Z1) - reach, Math.Max(X0, X1) + reach, Math.Max(Z0, Z1) + reach);
            }
        }
    }

    /// <summary>
    /// A protected view (issue #119): from a viewpoint at <see cref="EyeElevation"/>
    /// to a landmark at <see cref="TargetElevation"/> (the lowest part of it
    /// that must stay in sight), nothing may rise above the sight line
    /// between them inside a corridor that widens from
    /// <see cref="EyeHalfWidth"/> at the viewpoint to <see cref="TargetHalfWidth"/>
    /// at the landmark. Like London's protected vistas, it limits only the
    /// foreground. Elevations are world Y.
    /// </summary>
    public readonly struct ProtectedView
    {
        public readonly int Id;
        public readonly string Name;
        public readonly float EyeX, EyeZ, EyeElevation;
        public readonly float TargetX, TargetZ, TargetElevation;
        public readonly float EyeHalfWidth, TargetHalfWidth;

        public ProtectedView(int id, string name, float eyeX, float eyeZ, float eyeElevation, float targetX, float targetZ, float targetElevation,
            float eyeHalfWidth, float targetHalfWidth)
        {
            Id = id;
            Name = name ?? string.Empty;
            EyeX = eyeX;
            EyeZ = eyeZ;
            EyeElevation = eyeElevation;
            TargetX = targetX;
            TargetZ = targetZ;
            TargetElevation = targetElevation;
            EyeHalfWidth = Math.Max(0f, eyeHalfWidth);
            TargetHalfWidth = Math.Max(0f, targetHalfWidth);
        }

        public float Length
        {
            get
            {
                float dx = TargetX - EyeX, dz = TargetZ - EyeZ;
                return (float)Math.Sqrt(dx * dx + dz * dz);
            }
        }

        /// <summary>The sight line's height over a point inside the corridor (world Y), or positive infinity outside it.</summary>
        public float LimitAt(float x, float z)
        {
            float length = Length;
            if (length < 1e-3f) return float.PositiveInfinity;
            float ux = (TargetX - EyeX) / length, uz = (TargetZ - EyeZ) / length;
            float px = x - EyeX, pz = z - EyeZ;
            float along = px * ux + pz * uz;
            if (along < 0f || along > length) return float.PositiveInfinity;
            float f = along / length;
            float side = Math.Abs(px * -uz + pz * ux);
            if (side > EyeHalfWidth + (TargetHalfWidth - EyeHalfWidth) * f) return float.PositiveInfinity;
            return EyeElevation + (TargetElevation - EyeElevation) * f;
        }

        public LayerArea Bounds
        {
            get
            {
                float w = Math.Max(EyeHalfWidth, TargetHalfWidth);
                return new LayerArea(Math.Min(EyeX, TargetX) - w, Math.Min(EyeZ, TargetZ) - w, Math.Max(EyeX, TargetX) + w, Math.Max(EyeZ, TargetZ) + w);
            }
        }
    }

    /// <summary>
    /// The map's height limits (issue #119; docs/design/LAYERS.md "Height
    /// limits"): the airport cones round runways (<see cref="RunwayLimit"/>,
    /// set by the airports through <see cref="SetAirport"/> and
    /// <see cref="RemoveAirport"/>) and the protected views the city declares
    /// (<see cref="ProtectedView"/>). What is stored, and saved in
    /// <c>core.height-limits</c>, is the surfaces themselves; the number layer
    /// <see cref="HeightLimits.LayerName"/> (32 m cells, world Y of the lowest
    /// surface, <see cref="HeightLimits.NoLimit"/> where there is none) is
    /// worked out from them whenever they change, for the map mode and for
    /// anything that wants a field. Growth and placement read the surfaces
    /// exactly (<see cref="LimitAt"/>, <see cref="LowestOver"/>), not the cells.
    ///
    /// Plain C#, main thread only, deterministic: surfaces are kept in id
    /// order and the layer takes the lowest at each cell, so the order they
    /// were set in does not matter.
    /// </summary>
    public sealed class HeightLimitSet
    {
        /// <summary>Layout written by <see cref="Write"/>; <see cref="Read"/> reads it and every older one.</summary>
        public const int FormatVersion = 1;

        readonly NumberLayerSet m_Layers;
        readonly List<RunwayLimit> m_Runways = new List<RunwayLimit>();
        readonly List<ProtectedView> m_Views = new List<ProtectedView>();
        uint m_RoomBuiltFrom = uint.MaxValue;
        uint m_RoomGround = uint.MaxValue;

        /// <summary>The id the next protected view gets.</summary>
        public int NextViewId { get; private set; } = 1;

        /// <summary>Bumped whenever a surface is added, changed or removed.</summary>
        public uint Revision { get; private set; }

        /// <summary>Raised after the surfaces change (the layer is already rebuilt).</summary>
        public event Action Changed;

        /// <summary>Height limits over a map's number layers (null: no layer, the surfaces only, as in tests).</summary>
        public HeightLimitSet(NumberLayerSet layers)
        {
            m_Layers = layers;
        }

        public IReadOnlyList<RunwayLimit> Runways => m_Runways;
        public IReadOnlyList<ProtectedView> Views => m_Views;
        public bool IsEmpty => m_Runways.Count == 0 && m_Views.Count == 0;

        /// <summary>The layer of limits (null with no number layers); empty while there are no surfaces.</summary>
        public NumberLayer Layer => m_Layers == null ? null : HeightLimits.Layer(m_Layers);

        // ---- Airports (issue #219 calls these) --------------------------------------

        /// <summary>
        /// Sets an airport's cones: one runway's surfaces (replacing that
        /// runway if the airport already has it). The airport's code calls it
        /// when a runway is built or changes; <paramref name="elevation"/> is
        /// the aerodrome's elevation (world Y), the ends the runway's
        /// thresholds on the map.
        /// </summary>
        public void SetRunway(ulong airportId, int runway, AerodromeClass kind, float elevation, float x0, float z0, float x1, float z1)
        {
            var limit = new RunwayLimit(airportId, runway, kind, elevation, x0, z0, x1, z1);
            int at = m_Runways.FindIndex(r => r.AirportId == airportId && r.Runway == runway);
            if (at >= 0) m_Runways[at] = limit;
            else m_Runways.Add(limit);
            m_Runways.Sort(CompareRunways);
            Updated();
        }

        /// <summary>
        /// Replaces all of an airport's runways at once (each (x0, z0, x1, z1),
        /// numbered in order); none removes it.
        /// </summary>
        public void SetAirport(ulong airportId, AerodromeClass kind, float elevation, IReadOnlyList<(float x0, float z0, float x1, float z1)> runways)
        {
            m_Runways.RemoveAll(r => r.AirportId == airportId);
            if (runways != null)
            {
                for (int i = 0; i < runways.Count; i++)
                {
                    m_Runways.Add(new RunwayLimit(airportId, i, kind, elevation, runways[i].x0, runways[i].z0, runways[i].x1, runways[i].z1));
                }
            }

            m_Runways.Sort(CompareRunways);
            Updated();
        }

        /// <summary>Lifts an airport's cones (it closed or was demolished). Returns whether it had any.</summary>
        public bool RemoveAirport(ulong airportId)
        {
            if (m_Runways.RemoveAll(r => r.AirportId == airportId) == 0) return false;
            Updated();
            return true;
        }

        // ---- Protected views ---------------------------------------------------------

        /// <summary>Declares a protected view; returns its id.</summary>
        public int AddView(string name, float eyeX, float eyeZ, float eyeElevation, float targetX, float targetZ, float targetElevation,
            float eyeHalfWidth, float targetHalfWidth)
        {
            int id = NextViewId++;
            m_Views.Add(new ProtectedView(id, name, eyeX, eyeZ, eyeElevation, targetX, targetZ, targetElevation, eyeHalfWidth, targetHalfWidth));
            Updated();
            return id;
        }

        /// <summary>Lifts a protected view. Returns whether there was one with that id.</summary>
        public bool RemoveView(int id)
        {
            if (m_Views.RemoveAll(v => v.Id == id) == 0) return false;
            Updated();
            return true;
        }

        public bool TryGetView(int id, out ProtectedView view)
        {
            foreach (ProtectedView v in m_Views)
            {
                if (v.Id != id) continue;
                view = v;
                return true;
            }

            view = default;
            return false;
        }

        /// <summary>Drops every surface (a new game, a save without the section).</summary>
        public void Clear()
        {
            m_Runways.Clear();
            m_Views.Clear();
            NextViewId = 1;
            Updated();
        }

        // ---- Reading -----------------------------------------------------------------

        /// <summary>The height limit over a point, world Y: the lowest surface there, or positive infinity where none reaches.</summary>
        public float LimitAt(float x, float z)
        {
            float low = float.PositiveInfinity;
            foreach (RunwayLimit r in m_Runways)
            {
                if (Inside(r.Bounds, x, z)) low = Math.Min(low, r.LimitAt(x, z));
            }

            foreach (ProtectedView v in m_Views)
            {
                if (Inside(v.Bounds, x, z)) low = Math.Min(low, v.LimitAt(x, z));
            }

            return low;
        }

        /// <summary>What sets the limit over a point: an airport, a protected view, or nothing.</summary>
        public HeightLimitSource SourceAt(float x, float z)
        {
            float airport = float.PositiveInfinity, view = float.PositiveInfinity;
            foreach (RunwayLimit r in m_Runways)
            {
                if (Inside(r.Bounds, x, z)) airport = Math.Min(airport, r.LimitAt(x, z));
            }

            foreach (ProtectedView v in m_Views)
            {
                if (Inside(v.Bounds, x, z)) view = Math.Min(view, v.LimitAt(x, z));
            }

            if (float.IsPositiveInfinity(airport) && float.IsPositiveInfinity(view)) return HeightLimitSource.None;
            return view < airport ? HeightLimitSource.ProtectedView : HeightLimitSource.Airport;
        }

        /// <summary>
        /// The lowest limit over an oriented rectangle (a footprint: its centre,
        /// the direction it faces, and its half sizes across and along that
        /// direction), world Y; positive infinity where no surface reaches it.
        /// The surfaces are read at the corners and every
        /// <see cref="HeightLimits.SampleStep"/> metres between.
        /// </summary>
        public float LowestOver(float centreX, float centreZ, float forwardX, float forwardZ, float halfAcross, float halfAlong)
        {
            if (IsEmpty) return float.PositiveInfinity;
            float n = (float)Math.Sqrt(forwardX * forwardX + forwardZ * forwardZ);
            if (n < 1e-6f)
            {
                forwardX = 0f;
                forwardZ = 1f;
            }
            else
            {
                forwardX /= n;
                forwardZ /= n;
            }

            float rightX = forwardZ, rightZ = -forwardX;
            halfAcross = Math.Max(0f, halfAcross);
            halfAlong = Math.Max(0f, halfAlong);
            float reachX = Math.Abs(rightX) * halfAcross + Math.Abs(forwardX) * halfAlong;
            float reachZ = Math.Abs(rightZ) * halfAcross + Math.Abs(forwardZ) * halfAlong;
            var box = new LayerArea(centreX - reachX, centreZ - reachZ, centreX + reachX, centreZ + reachZ);
            bool any = false;
            foreach (RunwayLimit r in m_Runways) any |= Overlaps(r.Bounds, box);
            foreach (ProtectedView v in m_Views) any |= Overlaps(v.Bounds, box);
            if (!any) return float.PositiveInfinity;

            int nA = Math.Min(64, Math.Max(1, (int)Math.Ceiling(2f * halfAcross / HeightLimits.SampleStep)));
            int nL = Math.Min(64, Math.Max(1, (int)Math.Ceiling(2f * halfAlong / HeightLimits.SampleStep)));
            float low = float.PositiveInfinity;
            for (int b = 0; b <= nL; b++)
            {
                float l = -halfAlong + 2f * halfAlong * b / nL;
                for (int a = 0; a <= nA; a++)
                {
                    float c = -halfAcross + 2f * halfAcross * a / nA;
                    low = Math.Min(low, LimitAt(centreX + rightX * c + forwardX * l, centreZ + rightZ * c + forwardZ * l));
                }
            }

            return low;
        }

        /// <summary>
        /// Where a structure along a line goes highest over the limits (issue
        /// #573: a viaduct, a bridge's towers, an overhead line's pylons and
        /// wires). <paramref name="points"/> are its centre line's points (x,
        /// z) and <paramref name="tops"/> the world Y of its top at each; it is
        /// <paramref name="halfWidth"/> wide each side. Each stretch between
        /// two points is checked as a rectangle (<see cref="LowestOver"/>)
        /// against the higher of its two tops. Returns how far over the
        /// limit the worst stretch reaches (0 when everything keeps under),
        /// with that stretch's limit and where its middle is.
        /// </summary>
        public float WorstExcessAlong(IReadOnlyList<(float x, float z)> points, IReadOnlyList<float> tops, float halfWidth,
            out float limit, out float atX, out float atZ)
        {
            limit = float.PositiveInfinity;
            atX = atZ = 0f;
            if (IsEmpty || points == null || tops == null) return 0f;
            int n = Math.Min(points.Count, tops.Count);
            float worst = 0f;
            // One point alone is a stretch of no length; otherwise every pair of neighbours.
            for (int k = n == 1 ? 0 : 1; k < n; k++)
            {
                int a = n == 1 ? 0 : k - 1;
                (float x0, float z0) = points[a];
                (float x1, float z1) = points[k];
                float top = Math.Max(tops[a], tops[k]);
                float cx = (x0 + x1) * 0.5f, cz = (z0 + z1) * 0.5f;
                float dx = x1 - x0, dz = z1 - z0;
                float half = (float)Math.Sqrt(dx * dx + dz * dz) * 0.5f;
                float here = LowestOver(cx, cz, half > 1e-4f ? dx : 0f, half > 1e-4f ? dz : 1f, halfWidth, half);
                float over = top - here;
                if (over > HeightLimits.Tolerance && over > worst)
                {
                    worst = over;
                    limit = here;
                    atX = cx;
                    atZ = cz;
                }
            }

            return worst;
        }

        /// <summary>
        /// <see cref="WorstExcessAlong"/> for a structure whose top runs
        /// straight from point to point (issue #573: a cable car's rope from
        /// support to support, a monorail's beam with its trains, a
        /// footbridge): <paramref name="line"/> holds each point (x, z) with
        /// the world Y of the top there, and every stretch is cut into pieces
        /// at most <see cref="HeightLimits.LineStep"/> long with the top
        /// between its ends' tops, so a long span is not held to its higher
        /// end all the way.
        /// </summary>
        public float WorstExcessAlongLine(IReadOnlyList<(float x, float z, float top)> line, float halfWidth,
            out float limit, out float atX, out float atZ)
        {
            limit = float.PositiveInfinity;
            atX = atZ = 0f;
            if (IsEmpty || line == null || line.Count == 0) return 0f;
            var points = new List<(float x, float z)>();
            var tops = new List<float>();
            points.Add((line[0].x, line[0].z));
            tops.Add(line[0].top);
            for (int k = 1; k < line.Count; k++)
            {
                (float x0, float z0, float t0) = line[k - 1];
                (float x1, float z1, float t1) = line[k];
                float dx = x1 - x0, dz = z1 - z0;
                float length = (float)Math.Sqrt(dx * dx + dz * dz);
                int pieces = Math.Max(1, Math.Min(HeightLimits.MaxLinePieces, (int)Math.Ceiling(length / HeightLimits.LineStep)));
                for (int p = 1; p <= pieces; p++)
                {
                    float f = p / (float)pieces;
                    points.Add((x0 + dx * f, z0 + dz * f));
                    tops.Add(t0 + (t1 - t0) * f);
                }
            }

            return WorstExcessAlong(points, tops, halfWidth, out limit, out atX, out atZ);
        }

        /// <summary>
        /// Why a structure along <paramref name="line"/> (<see cref="WorstExcessAlongLine"/>)
        /// may not be built under the limits (translated, with the same
        /// wording and by how much as a building, <see cref="HeightLimits.Refusal"/>),
        /// or null when it keeps under them.
        /// </summary>
        public string RefusalAlongLine(IReadOnlyList<(float x, float z, float top)> line, float halfWidth)
        {
            float over = WorstExcessAlongLine(line, halfWidth, out float limit, out float x, out float z);
            return over <= 0f ? null : HeightLimits.Refusal(limit, limit + over, 0f, SourceAt(x, z));
        }

        // ---- The layers ----------------------------------------------------------------

        /// <summary>Rebuilds the layer from the surfaces: every cell their boxes cover gets the lowest of them, the rest no limit.</summary>
        public void Rebuild()
        {
            NumberLayer layer = Layer;
            if (layer == null) return;
            layer.Clear();
            foreach (RunwayLimit r in m_Runways) Draw(layer, r.Bounds, r.LimitAt);
            foreach (ProtectedView v in m_Views) Draw(layer, v.Bounds, v.LimitAt);
            layer.Flush();
        }

        static void Draw(NumberLayer layer, LayerArea box, Func<float, float, float> limitAt)
        {
            layer.CellOf(box.MinX, box.MinZ, out int i0, out int j0);
            layer.CellOf(box.MaxX, box.MaxZ, out int i1, out int j1);
            for (int j = j0; j <= j1; j++)
            {
                float z = layer.CellZ(j);
                for (int i = i0; i <= i1; i++)
                {
                    float v = limitAt(layer.CellX(i), z);
                    if (v < layer.Get(i, j)) layer.Set(i, j, v);
                }
            }
        }

        /// <summary>
        /// The map mode's layer (<see cref="HeightLimits.RoomLayerName"/>): how
        /// much the limit takes off <see cref="HeightLimits.RoomShown"/>
        /// metres above the ground at each cell, so 0 (drawn clear) where
        /// there is no limit or the limit is that high or more, and
        /// <see cref="HeightLimits.RoomShown"/> where nothing may rise at all.
        /// Worked out from <see cref="Layer"/> and the ground
        /// (<paramref name="groundAt"/>, world Y), only on the tiles that hold
        /// a limit; redone only when the limits or <paramref name="groundRevision"/>
        /// change. Null with no number layers.
        /// </summary>
        public NumberLayer RoomLayer(Func<float, float, float> groundAt, uint groundRevision)
        {
            if (m_Layers == null || groundAt == null) return null;
            NumberLayer room = HeightLimits.Room(m_Layers);
            NumberLayer limits = Layer;
            if (m_RoomBuiltFrom == limits.Revision && m_RoomGround == groundRevision) return room;
            room.Clear();
            for (int tj = 0; tj < limits.TilesZ; tj++)
            {
                for (int ti = 0; ti < limits.TilesX; ti++)
                {
                    if (!limits.HasTile(ti, tj)) continue;
                    int iEnd = Math.Min(limits.CellsX, (ti + 1) * NumberLayer.TileSize);
                    int jEnd = Math.Min(limits.CellsZ, (tj + 1) * NumberLayer.TileSize);
                    for (int j = tj * NumberLayer.TileSize; j < jEnd; j++)
                    {
                        float z = limits.CellZ(j);
                        for (int i = ti * NumberLayer.TileSize; i < iEnd; i++)
                        {
                            float limit = limits.Get(i, j);
                            if (limit >= HeightLimits.NoLimit) continue;
                            float x = limits.CellX(i);
                            float left = Math.Max(0f, Math.Min(HeightLimits.RoomShown, limit - groundAt(x, z)));
                            room.Set(i, j, HeightLimits.RoomShown - left);
                        }
                    }
                }
            }

            room.Flush();
            m_RoomBuiltFrom = limits.Revision;
            m_RoomGround = groundRevision;
            return room;
        }

        void Updated()
        {
            Revision++;
            Rebuild();
            Changed?.Invoke();
        }

        static bool Inside(in LayerArea a, float x, float z) => x >= a.MinX && x <= a.MaxX && z >= a.MinZ && z <= a.MaxZ;

        static bool Overlaps(in LayerArea a, in LayerArea b) => a.MinX <= b.MaxX && b.MinX <= a.MaxX && a.MinZ <= b.MaxZ && b.MinZ <= a.MaxZ;

        static int CompareRunways(RunwayLimit a, RunwayLimit b)
        {
            int c = a.AirportId.CompareTo(b.AirportId);
            return c != 0 ? c : a.Runway.CompareTo(b.Runway);
        }

        // ---- Saving ------------------------------------------------------------------

        /// <summary>
        /// Writes the surfaces: format, next view id, the runways (airport,
        /// runway, class, elevation, ends) in airport and runway order, then
        /// the views (id, name, eye, target, half widths) in id order.
        /// </summary>
        public void Write(BinaryWriter w)
        {
            w.Write(FormatVersion);
            w.Write(NextViewId);
            w.Write(m_Runways.Count);
            foreach (RunwayLimit r in m_Runways)
            {
                w.Write(r.AirportId);
                w.Write(r.Runway);
                w.Write((byte)r.Class);
                w.Write(r.Elevation);
                w.Write(r.X0);
                w.Write(r.Z0);
                w.Write(r.X1);
                w.Write(r.Z1);
            }

            w.Write(m_Views.Count);
            foreach (ProtectedView v in m_Views)
            {
                w.Write(v.Id);
                w.Write(v.Name);
                w.Write(v.EyeX);
                w.Write(v.EyeZ);
                w.Write(v.EyeElevation);
                w.Write(v.TargetX);
                w.Write(v.TargetZ);
                w.Write(v.TargetElevation);
                w.Write(v.EyeHalfWidth);
                w.Write(v.TargetHalfWidth);
            }
        }

        /// <summary>Reads what <see cref="Write"/> wrote, replacing every surface, and rebuilds the layer.</summary>
        public void Read(BinaryReader r)
        {
            int format = r.ReadInt32();
            if (format < 1 || format > FormatVersion) throw new InvalidDataException($"Unknown height limits format {format}.");
            m_Runways.Clear();
            m_Views.Clear();
            NextViewId = Math.Max(1, r.ReadInt32());
            int runways = r.ReadInt32();
            for (int i = 0; i < runways; i++)
            {
                ulong airport = r.ReadUInt64();
                int runway = r.ReadInt32();
                var kind = (AerodromeClass)r.ReadByte();
                float elevation = r.ReadSingle();
                float x0 = r.ReadSingle(), z0 = r.ReadSingle(), x1 = r.ReadSingle(), z1 = r.ReadSingle();
                m_Runways.Add(new RunwayLimit(airport, runway, kind, elevation, x0, z0, x1, z1));
            }

            int views = r.ReadInt32();
            for (int i = 0; i < views; i++)
            {
                int id = r.ReadInt32();
                string name = r.ReadString();
                float ex = r.ReadSingle(), ez = r.ReadSingle(), ey = r.ReadSingle();
                float tx = r.ReadSingle(), tz = r.ReadSingle(), ty = r.ReadSingle();
                float ew = r.ReadSingle(), tw = r.ReadSingle();
                m_Views.Add(new ProtectedView(id, name, ex, ez, ey, tx, tz, ty, ew, tw));
                NextViewId = Math.Max(NextViewId, id + 1);
            }

            m_Runways.Sort(CompareRunways);
            m_Views.Sort((a, b) => a.Id.CompareTo(b.Id));
            Updated();
        }
    }

    /// <summary>What sets a height limit (<see cref="HeightLimitSet.SourceAt"/>).</summary>
    public enum HeightLimitSource : byte
    {
        None = 0,
        Airport = 1,
        ProtectedView = 2,
    }

    /// <summary>The height limits layer's settings and the rules every builder applies (issue #119).</summary>
    public static class HeightLimits
    {
        /// <summary>The worked-out layer of limits (world Y).</summary>
        public const string LayerName = "height-limits";

        /// <summary>The map mode's layer: how much the limit takes off <see cref="RoomShown"/> above the ground.</summary>
        public const string RoomLayerName = "height-limit-room";

        /// <summary>Cell size asked for, metres: the surfaces are smooth.</summary>
        public const float CellMetres = 32f;

        /// <summary>The value of a cell no surface reaches (world Y; nothing on any map is this high).</summary>
        public const float NoLimit = 100_000f;

        /// <summary>The lowest a limit can be (world Y).</summary>
        public const float Lowest = -10_000f;

        /// <summary>The map mode shows limits up to this many metres above the ground; higher ones are left clear.</summary>
        public const float RoomShown = 150f;

        /// <summary>How far apart a footprint's limits are read, metres.</summary>
        public const float SampleStep = 4f;

        /// <summary>How far over a limit a building may reach (rounding), metres.</summary>
        public const float Tolerance = 0.05f;

        /// <summary>Longest piece a line of structure is read in (<see cref="HeightLimitSet.WorstExcessAlongLine"/>), metres.</summary>
        public const float LineStep = 10f;

        /// <summary>Most pieces one stretch of a line is cut into (a stretch longer than this many steps gets longer pieces).</summary>
        public const int MaxLinePieces = 1024;

        /// <summary>A viewer's eye above the ground at a viewpoint, metres.</summary>
        public const float EyeHeight = 1.6f;

        /// <summary>Half a protected view's width at the viewpoint, metres (the corridor widens to the landmark's own half width).</summary>
        public const float DefaultEyeHalfWidth = 5f;

        /// <summary>The map's layer of limits, made empty if there is none. Same settings every time.</summary>
        public static NumberLayer Layer(NumberLayerSet layers) =>
            layers.GetOrCreateMetres(LayerName, NumberLayerKind.Derived, CellMetres, baseline: NoLimit, min: Lowest, max: NoLimit, negligible: 0f);

        /// <summary>The map mode's layer, made empty if there is none.</summary>
        public static NumberLayer Room(NumberLayerSet layers) =>
            layers.GetOrCreateMetres(RoomLayerName, NumberLayerKind.Derived, CellMetres, baseline: 0f, min: 0f, max: RoomShown);

        /// <summary>The map mode's colours: clear where the limit is <see cref="RoomShown"/> or more above the ground, pale blue to deep red where nothing may rise.</summary>
        public static NumberRamp Ramp() => NumberRamp.Of(
            0.5f,
            (0.5f, 0xDCE9F5),
            (RoomShown - 60f, 0x8FB8DE),
            (RoomShown - 20f, 0xE3A04F),
            (RoomShown - 8f, 0xC8452C),
            (RoomShown, 0x6E1414));

        /// <summary>The height left above the ground for a value of the map mode's layer, metres.</summary>
        public static float RoomOf(float roomLayerValue) => RoomShown - roomLayerValue;

        /// <summary>
        /// How tall something standing at <paramref name="baseHeight"/> (world
        /// Y) may be under a limit; positive infinity with no limit, 0 when the
        /// limit is at or below its base.
        /// </summary>
        public static float Headroom(float limit, float baseHeight) =>
            float.IsPositiveInfinity(limit) ? float.PositiveInfinity : Math.Max(0f, limit - baseHeight);

        /// <summary>Whether something <paramref name="height"/> tall on <paramref name="baseHeight"/> keeps under the limit.</summary>
        public static bool Fits(float limit, float baseHeight, float height) =>
            float.IsPositiveInfinity(limit) || baseHeight + height <= limit + Tolerance;

        /// <summary>The player's reason something that tall may not stand there (translated, saying by how much), or null when it fits.</summary>
        public static string Refusal(float limit, float baseHeight, float height, HeightLimitSource source)
        {
            if (Fits(limit, baseHeight, height)) return null;
            string over = DisplayUnits.Height(baseHeight + height - limit);
            return source switch
            {
                HeightLimitSource.ProtectedView => Translations.T("It would block a protected view: {0} too tall.", over),
                HeightLimitSource.Airport => Translations.T("Above the airport's height limit: {0} too tall.", over),
                _ => Translations.T("Above the height limit here: {0} too tall.", over),
            };
        }
    }
}
