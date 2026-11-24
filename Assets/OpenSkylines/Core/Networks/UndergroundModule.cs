using Unity.Entities;

namespace OpenSkylines.Core.Networks
{
    /// <summary>
    /// One utility line laid under a road or track as part of its cross-section:
    /// a water main, a power cable, a sewer. It runs the whole length of the
    /// segment it belongs to and, at a node, joins modules of the same
    /// <see cref="Kind"/> on the other segments that meet there.
    ///
    /// The road owns the cross-section and writes these (roads thread,
    /// <c>SetCrossSectionCommand</c>); the utility networks only read them.
    /// </summary>
    public struct UndergroundModule
    {
        public UtilityKind Kind;

        /// <summary>
        /// Size of the line. Water: inner pipe diameter in millimetres (100,
        /// 150, 200...). Power: line voltage in units of 100 V (4 = 400 V low
        /// voltage, 150 = 15 kV medium voltage). Sewers and storm drains: inner
        /// pipe diameter in millimetres (200, 300...). Other kinds define theirs
        /// when they arrive.
        /// </summary>
        public ushort Rating;

        /// <summary>
        /// Metres from the road's centre line, positive to the right looking from
        /// the segment's Start to its End. Splits keep the direction; reversing a
        /// segment negates it.
        /// </summary>
        public float Offset;

        /// <summary>Metres from the finished surface down to the top of the pipe or duct.</summary>
        public float Depth;

        public UndergroundModule(UtilityKind kind, ushort rating, float offset, float depth)
        {
            Kind = kind;
            Rating = rating;
            Offset = offset;
            Depth = depth;
        }

        /// <summary>A module at the usual place for its kind (see <see cref="UndergroundModuleDefaults"/>).</summary>
        public static UndergroundModule Standard(UtilityKind kind, ushort rating) =>
            new UndergroundModule(kind, rating, UndergroundModuleDefaults.Offset(kind), UndergroundModuleDefaults.Depth(kind));

        public override string ToString() => $"{Kind} {Rating} at {Offset:0.0} m, {Depth:0.0} m deep";
    }

    /// <summary>The underground modules of one road segment, in no particular order.</summary>
    [InternalBufferCapacity(2)]
    public struct SegmentUndergroundModule : IBufferElementData
    {
        public UndergroundModule Module;

        public SegmentUndergroundModule(UndergroundModule module)
        {
            Module = module;
        }
    }

    /// <summary>
    /// Where each kind is usually laid under a street, and how much room it
    /// needs around it for the clash checks of underground works. Values follow
    /// common European practice for a street with pavements: shallow services
    /// under the pavements, the sewer deep in the middle.
    /// </summary>
    public static class UndergroundModuleDefaults
    {
        /// <summary>Usual offset from the centre line, in metres (a 12 m street, pavements 2.5 m wide).</summary>
        public static float Offset(UtilityKind kind) => kind switch
        {
            UtilityKind.Water => 4.5f,      // under the right pavement
            UtilityKind.Power => -4.5f,     // under the left pavement
            UtilityKind.Fibre => -5.2f,     // beside power, in its own duct
            UtilityKind.Copper => -5.8f,    // telephone cables beside the fibre
            UtilityKind.Coax => 5.8f,       // cable television beside the gas, on the other pavement
            UtilityKind.Gas => 5.2f,        // beside water, apart from power
            UtilityKind.Heating => 2.5f,
            UtilityKind.Sewage => 0f,       // under the carriageway's centre
            UtilityKind.Storm => -1.6f,     // beside the sewer, towards the left kerb's gullies
            _ => 0f,
        };

        /// <summary>Usual depth to the top of the line, in metres.</summary>
        public static float Depth(UtilityKind kind) => kind switch
        {
            UtilityKind.Water => 1.0f,      // below frost and traffic load
            UtilityKind.Power => 0.8f,      // low and medium voltage cables
            UtilityKind.Fibre => 0.6f,
            UtilityKind.Copper => 0.6f,
            UtilityKind.Coax => 0.6f,
            UtilityKind.Gas => 0.8f,
            UtilityKind.Heating => 1.0f,
            UtilityKind.Sewage => 2.5f,     // deep, so house drains fall into it
            UtilityKind.Storm => 1.6f,      // shallower than the sewer, deeper than the gullies
            _ => 1f,
        };

        /// <summary>Radius of the clearance envelope around the line, in metres: the line plus working room.</summary>
        public static float Clearance(UtilityKind kind) => kind switch
        {
            UtilityKind.Sewage => 0.8f,
            UtilityKind.Storm => 0.8f,
            UtilityKind.Heating => 0.6f,
            UtilityKind.Water => 0.4f,
            UtilityKind.Gas => 0.4f,
            UtilityKind.Power => 0.3f,
            UtilityKind.Fibre => 0.2f,
            UtilityKind.Copper => 0.2f,
            UtilityKind.Coax => 0.2f,
            _ => 0.3f,
        };
    }
}
