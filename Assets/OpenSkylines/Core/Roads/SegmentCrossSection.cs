using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Roads.Lanes;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Core.Roads
{
    /// <summary>
    /// What kind of road a segment is. Its strips are in its <see cref="SegmentLane"/>
    /// buffer and its utility lines in its <see cref="SegmentUndergroundModule"/>
    /// buffer. Part of the save format.
    /// </summary>
    public struct RoadCrossSectionInfo : IComponentData
    {
        /// <summary>Preset the road was built from, such as "core.local-street".</summary>
        public FixedString64Bytes PresetId;

        public RoadClass Class;

        /// <summary>Speed limit in m/s.</summary>
        public float SpeedLimit;

        /// <summary>Half the total width (the centre line is the middle of the road), in metres. Cached from the lanes.</summary>
        public float HalfWidth;

        /// <summary>Wires over the road for trolleybuses or trams (saved by the core.junctions section).</summary>
        public OverheadWires Overhead;

        /// <summary>Layout and reserved bays of the parking strips (saved by the core.junctions section).</summary>
        public OpenSkylines.Core.Transport.KerbParking Kerb;

        /// <summary>Gauge of its tram track, millimetres; 0 for standard gauge (saved by the core.junctions section).</summary>
        public ushort TrackGaugeMm;

        /// <summary>Noise walls along its edges and their height in metres, 0 for the default (saved by the core.junctions section).</summary>
        public NoiseWallSides NoiseWalls;
        public float NoiseWallHeight;
    }

    /// <summary>One strip of a segment's cross-section, left to right looking from Start to End.</summary>
    [InternalBufferCapacity(6)]
    public struct SegmentLane : IBufferElementData
    {
        public LaneSpec Lane;
    }

    /// <summary>Outline of the junction at a node on XZ, counter-clockwise, from the widths of the roads that meet.</summary>
    [InternalBufferCapacity(8)]
    public struct JunctionOutline : IBufferElementData
    {
        public float2 Point;
    }

    /// <summary>Reads and writes a segment's cross-section as one <see cref="CrossSection"/>.</summary>
    public static class SegmentCrossSection
    {
        /// <summary>The segment's cross-section, or the default preset for a segment saved before roads had lanes.</summary>
        public static CrossSection Read(EntityManager em, Entity segment)
        {
            if (!em.HasComponent<RoadCrossSectionInfo>(segment) || !em.HasBuffer<SegmentLane>(segment))
            {
                return RoadPresets.Get(RoadPresets.Default);
            }

            RoadCrossSectionInfo info = em.GetComponentData<RoadCrossSectionInfo>(segment);
            var section = new CrossSection
            {
                Id = info.PresetId.ToString(),
                Class = info.Class,
                SpeedLimit = info.SpeedLimit,
                Overhead = info.Overhead,
                Kerb = info.Kerb,
                TrackGaugeMm = info.TrackGaugeMm,
                NoiseWalls = info.NoiseWalls,
                NoiseWallHeight = info.NoiseWallHeight,
            };

            DynamicBuffer<SegmentLane> lanes = em.GetBuffer<SegmentLane>(segment, isReadOnly: true);
            for (int i = 0; i < lanes.Length; i++)
            {
                section.Lanes.Add(lanes[i].Lane);
            }

            if (em.HasBuffer<SegmentUndergroundModule>(segment))
            {
                DynamicBuffer<SegmentUndergroundModule> modules = em.GetBuffer<SegmentUndergroundModule>(segment, isReadOnly: true);
                for (int i = 0; i < modules.Length; i++)
                {
                    section.Modules.Add(modules[i].Module);
                }
            }

            CrossSection preset = string.IsNullOrEmpty(section.Id) ? null : RoadPresets.Get(section.Id);
            section.Name = preset?.Name ?? section.Id;
            return section;
        }

        /// <summary>Half the segment's width in metres (the original 6 m for a segment with no cross-section).</summary>
        public static float HalfWidth(EntityManager em, Entity segment) =>
            em.HasComponent<RoadCrossSectionInfo>(segment)
                ? em.GetComponentData<RoadCrossSectionInfo>(segment).HalfWidth
                : RoadSpec.HalfWidth;

        /// <summary>Writes the cross-section onto the segment. The caller bumps the network version.</summary>
        public static void Write(EntityManager em, Entity segment, CrossSection section)
        {
            var info = new RoadCrossSectionInfo
            {
                PresetId = new FixedString64Bytes(section.Id ?? string.Empty),
                Class = section.Class,
                SpeedLimit = section.SpeedLimit,
                HalfWidth = section.HalfWidth,
                Overhead = section.Overhead,
                Kerb = section.Kerb,
                TrackGaugeMm = (ushort)System.Math.Max(0, System.Math.Min(ushort.MaxValue, section.TrackGaugeMm)),
                NoiseWalls = section.NoiseWalls,
                NoiseWallHeight = section.NoiseWalls == NoiseWallSides.None ? 0f : section.NoiseWallHeight,
            };

            if (em.HasComponent<RoadCrossSectionInfo>(segment))
            {
                em.SetComponentData(segment, info);
            }
            else
            {
                em.AddComponentData(segment, info);
            }

            DynamicBuffer<SegmentLane> lanes = em.HasBuffer<SegmentLane>(segment)
                ? em.GetBuffer<SegmentLane>(segment)
                : em.AddBuffer<SegmentLane>(segment);
            lanes.Clear();
            foreach (LaneSpec lane in section.Lanes)
            {
                lanes.Add(new SegmentLane { Lane = lane });
            }

            // Utilities read this buffer; keep it present (even empty) on every road segment.
            DynamicBuffer<SegmentUndergroundModule> modules = em.HasBuffer<SegmentUndergroundModule>(segment)
                ? em.GetBuffer<SegmentUndergroundModule>(segment)
                : em.AddBuffer<SegmentUndergroundModule>(segment);
            modules.Clear();
            foreach (UndergroundModule module in section.Modules)
            {
                modules.Add(new SegmentUndergroundModule(module));
            }
        }
    }
}
