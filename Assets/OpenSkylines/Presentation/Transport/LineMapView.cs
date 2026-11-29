using System.Collections.Generic;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transit;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Utilities;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Transport
{
    /// <summary>
    /// The lines overlay: every transit line (bus, trolleybus, tram, train)
    /// drawn over the city in its colour along the streets and track its
    /// vehicles take, with a disc at each stop; and the fare zones' rings in
    /// force (#567), whose numbers the HUD writes in each zone (<see cref="ZoneLabels"/>). The HUD puts a pictogram over
    /// each stop and picks a line by clicking near it (<see cref="Pick"/>).
    /// Reads the simulation only; paths are planned again when the lines or
    /// the roads change.
    /// </summary>
    public sealed class LineMapView : MonoBehaviour
    {
        /// <summary>Whether the overlay is on.</summary>
        public static bool Shown { get; set; }

        /// <summary>A line as drawn.</summary>
        public sealed class DrawnLine
        {
            public int Number;
            public int Colour;
            public TransitMode Mode;

            /// <summary>The name the player gave it (issue #721), empty for none.</summary>
            public string Name = string.Empty;
            public readonly List<float3> Path = new List<float3>();
            public readonly List<(float x, float z)> Ground = new List<(float x, float z)>();
            public readonly List<float3> Stops = new List<float3>();
        }

        static readonly List<DrawnLine> s_Lines = new List<DrawnLine>();

        /// <summary>The lines drawn now, by number (empty while the overlay is off).</summary>
        public static IReadOnlyList<DrawnLine> Lines => s_Lines;

        static readonly List<(float3 at, int zone)> s_ZoneLabels = new List<(float3, int)>();

        /// <summary>Where the fare zones' numbers go on the map (#567), while the overlay is on and the fares have zones.</summary>
        public static IReadOnlyList<(float3 at, int zone)> ZoneLabels => s_ZoneLabels;

        const float RibbonHeight = 1.5f, HalfWidth = 2.2f, StopRadius = 4.5f, ZoneHalfWidth = 3f;

        Mesh m_Mesh;
        uint m_Version = uint.MaxValue;
        FareZones m_Zones;
        readonly List<BusService.Line> m_Running = new List<BusService.Line>();
        Material[] m_Materials;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Shown = false;
            s_Lines.Clear();
            s_ZoneLabels.Clear();
        }

        void Awake()
        {
            m_Mesh = new Mesh { name = "Transit lines" };
            m_Mesh.MarkDynamic();
        }

        void OnDestroy()
        {
            if (m_Mesh != null) Destroy(m_Mesh);
            s_Lines.Clear();
        }

        /// <summary>The number of the line drawn nearest a point on the ground, within reach; 0 for none.</summary>
        public static int Pick(float3 ground, float reach = 12f)
        {
            var candidates = new List<(int, IReadOnlyList<(float x, float z)>)>(s_Lines.Count);
            foreach (DrawnLine line in s_Lines) candidates.Add((line.Number, line.Ground));
            return LinePicking.Nearest(candidates, ground.x, ground.z, reach);
        }

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (!Shown || world == null || !world.IsCreated)
            {
                if (s_Lines.Count > 0) s_Lines.Clear();
                s_ZoneLabels.Clear();
                m_Version = uint.MaxValue;
                return;
            }

            EntityManager em = world.EntityManager;
            BusService service = TransportSystem.Of(world)?.Buses;
            uint version = TransportEditor.Version(em);
            FareZones zones = ZonesInForce(em);
            if (version != m_Version || Changed(service) || !SameZones(zones, m_Zones))
            {
                m_Version = version;
                m_Zones = zones?.Clone();
                Rebuild(em, service);
            }

            if (m_Materials == null)
            {
                return;
            }

            for (int i = 0; i < m_Materials.Length; i++)
            {
                if (i < m_Mesh.subMeshCount && m_Mesh.GetSubMesh(i).indexCount > 0)
                {
                    var rp = new RenderParams(m_Materials[i]) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
                    Graphics.RenderMesh(rp, m_Mesh, i, Matrix4x4.identity);
                }
            }
        }

        /// <summary>The fare zones in force (the player's over the ruleset's, <see cref="FareState"/>), or null for one zone.</summary>
        static FareZones ZonesInForce(EntityManager em)
        {
            FareRules rules = TransitRules.Current?.Fares;
            FareZones zones = rules == null ? null : FareState.Effective(em, rules)?.Zones;
            return zones != null && zones.Rings.Count > 0 ? zones : null;
        }

        static bool SameZones(FareZones a, FareZones b)
        {
            if (a == null || b == null) return a == b;
            if (a.CentreX != b.CentreX || a.CentreZ != b.CentreZ || a.Rings.Count != b.Rings.Count) return false;
            for (int i = 0; i < a.Rings.Count; i++)
            {
                if (a.Rings[i] != b.Rings[i]) return false;
            }

            return true;
        }

        /// <summary>Whether the service rebuilt its lines (after a road change) since they were drawn.</summary>
        bool Changed(BusService service)
        {
            IReadOnlyList<BusService.Line> now = service?.Lines;
            int count = now?.Count ?? 0;
            if (count != m_Running.Count) return true;
            for (int i = 0; i < count; i++)
            {
                if (!ReferenceEquals(now[i], m_Running[i])) return true;
            }

            return false;
        }

        void Rebuild(EntityManager em, BusService service)
        {
            s_Lines.Clear();
            m_Running.Clear();
            if (service != null) m_Running.AddRange(service.Lines);

            List<(Entity e, BusLine line)> lines = TransportEditor.Lines(em);
            lines.Sort((a, b) => a.line.Number.CompareTo(b.line.Number));
            foreach ((Entity e, BusLine line) in lines)
            {
                var drawn = new DrawnLine { Number = line.Number, Colour = line.ColourRgb, Mode = line.Mode, Name = TransitLineNames.Get(em, e) };
                foreach (BusLineStop s in em.GetBuffer<BusLineStop>(e, true))
                {
                    if (em.Exists(s.Stop) && em.HasComponent<TransportFacility>(s.Stop))
                    {
                        drawn.Stops.Add(em.GetComponentData<TransportFacility>(s.Stop).Position);
                    }
                }

                BusService.Line running = service?.LineByNumber(line.Number);
                if (running != null && running.Round.Count > 0)
                {
                    drawn.Path.AddRange(service.RoutePath(running));
                }
                else
                {
                    // Not running (yet): straight from stop to stop, round the loop or there and back.
                    drawn.Path.AddRange(drawn.Stops);
                    if (line.Shape == (byte)LineShape.Loop && drawn.Stops.Count > 2) drawn.Path.Add(drawn.Stops[0]);
                }

                foreach (float3 p in drawn.Path) drawn.Ground.Add((p.x, p.z));
                s_Lines.Add(drawn);
            }

            // Bucket 0: the white rim of each stop; then each line's colour; last, the fare zones' rings (#567).
            int zoneBucket = 1 + s_Lines.Count;
            var builder = new UtilityMeshBuilder(zoneBucket + 1);
            m_Materials = new Material[zoneBucket + 1];
            m_Materials[0] = CityMaterials.Unlit(Color.white);
            m_Materials[zoneBucket] = CityMaterials.Unlit(new Color(0.35f, 0.35f, 0.4f));
            s_ZoneLabels.Clear();
            if (m_Zones != null)
            {
                for (int ring = 0; ring < m_Zones.Rings.Count; ring++)
                {
                    List<(float x, float z)> outline = m_Zones.Outline(ring);
                    for (int k = 0; k + 1 < outline.Count; k++)
                    {
                        var a = new float3(outline[k].x, MapSession.GroundHeight(outline[k].x, outline[k].z), outline[k].z);
                        var b = new float3(outline[k + 1].x, MapSession.GroundHeight(outline[k + 1].x, outline[k + 1].z), outline[k + 1].z);
                        builder.AddRibbon(zoneBucket, a, b, ZoneHalfWidth, RibbonHeight - 0.2f);
                    }
                }

                foreach ((float x, float z, int zone) in m_Zones.LabelPoints())
                {
                    s_ZoneLabels.Add((new float3(x, MapSession.GroundHeight(x, z), z), zone));
                }
            }

            for (int i = 0; i < s_Lines.Count; i++)
            {
                DrawnLine line = s_Lines[i];
                (float r, float g, float b) = LineColours.Rgb(line.Colour);
                m_Materials[1 + i] = CityMaterials.Unlit(new Color(r, g, b));

                // A little higher for each line, so lines sharing a street do not flicker.
                float lift = RibbonHeight + 0.03f * i;
                for (int k = 0; k + 1 < line.Path.Count; k++)
                {
                    float3 a = line.Path[k], b2 = line.Path[k + 1];
                    float groundA = MapSession.GroundHeight(a.x, a.z), groundB = MapSession.GroundHeight(b2.x, b2.z);
                    if (a.y > groundA + 2f && b2.y > groundB + 2f)
                    {
                        // On a bridge or viaduct: along the deck, not the ground under it.
                        builder.AddSpan(1 + i, a + new float3(0f, lift, 0f), b2 + new float3(0f, lift, 0f), HalfWidth, false);
                    }
                    else
                    {
                        builder.AddRibbon(1 + i, a, b2, HalfWidth, lift);
                    }
                }

                foreach (float3 stop in line.Stops)
                {
                    builder.AddDisc(0, stop, StopRadius, lift + 0.05f);
                    builder.AddDisc(1 + i, stop, StopRadius * 0.6f, lift + 0.1f);
                }
            }

            builder.ToMesh(m_Mesh);
        }
    }
}
