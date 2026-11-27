using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Core.Zoning
{
    public enum RoofKind : byte
    {
        /// <summary>Flat roof behind a parapet: blocks, offices, sheds.</summary>
        Flat = 0,
        /// <summary>Pitched roof with the ridge along the street: houses, farm buildings.</summary>
        Gable = 1,
    }

    /// <summary>
    /// A generated building at true scale: its plot and footprint, floors
    /// above and below ground, what its floors are used for, and what it
    /// provides. Part of the save format.
    /// </summary>
    public struct Building : IComponentData
    {
        public Rect2 Plot;
        public ulong PlotKey;

        /// <summary>The building's outline on the ground. Forward points to the street.</summary>
        public Rect2 Footprint;

        /// <summary>Height of the ground floor level, in world Y.</summary>
        public float GroundLevel;

        /// <summary>Zoning-layer value (zone index + 1) it was built under.</summary>
        public byte Zone;

        /// <summary>Floors above ground, ground floor included.</summary>
        public byte Floors;

        /// <summary>Levels below ground: at least one (storage, plant room), more for parking.</summary>
        public byte BasementLevels;

        public float GroundFloorHeight;
        public float UpperFloorHeight;
        public float BasementLevelHeight;
        public float RoofHeight;
        public RoofKind Roof;

        /// <summary>Floor area above ground by use, in square metres.</summary>
        public float HousingArea;
        public float ShopsArea;
        public float OfficesArea;
        public float IndustryArea;
        public float FarmingArea;

        /// <summary>Floor area below ground, in square metres.</summary>
        public float BasementArea;

        public int Homes;
        public int Jobs;

        /// <summary>Parking spaces the zone requires, and where the building provides them.</summary>
        public int ParkingRequired;
        public int ParkingSurface;
        public int ParkingUnderground;

        /// <summary>Picks colours and details; never changes the simulation.</summary>
        public uint StyleSeed;

        /// <summary>
        /// The calendar year construction started, which picks the era of its
        /// regional style (<see cref="BuildingStyles"/>); 0 when unknown (saves
        /// from before it was kept): the game's start year is used then.
        /// Presentation only.
        /// </summary>
        public short BuiltYear;

        /// <summary>Days construction takes, from the ruleset.</summary>
        public int BuildDays;

        /// <summary>
        /// The package model it was built from (<c>Core.Assets.AssetCatalog.KeyOf</c>
        /// its full id), or 0 for a generated building. The model faces the
        /// street: its +Z along <see cref="Rect2.Forward"/> of the footprint.
        /// </summary>
        public uint AssetKey;

        /// <summary>Ground to the top of the roof.</summary>
        public readonly float Height => GroundFloorHeight + (Floors - 1) * UpperFloorHeight + RoofHeight;

        /// <summary>Ground to the top of the highest floor's ceiling (the eaves or parapet base).</summary>
        public readonly float WallHeight => GroundFloorHeight + (Floors - 1) * UpperFloorHeight;

        /// <summary>Depth of the bottom of the lowest basement below ground level.</summary>
        public readonly float BasementDepth => BasementLevels * BasementLevelHeight;

        public readonly float FloorArea => HousingArea + ShopsArea + OfficesArea + IndustryArea + FarmingArea;

        public readonly float Area(BuildingUse use) => use switch
        {
            BuildingUse.Housing => HousingArea,
            BuildingUse.Shops => ShopsArea,
            BuildingUse.Offices => OfficesArea,
            BuildingUse.Industry => IndustryArea,
            _ => FarmingArea,
        };

        /// <summary>The use with the most floor area.</summary>
        public readonly BuildingUse MainUse
        {
            get
            {
                BuildingUse best = BuildingUse.Housing;
                for (int u = 1; u < ZoneRules.UseCount; u++)
                {
                    if (Area((BuildingUse)u) > Area(best)) best = (BuildingUse)u;
                }

                return best;
            }
        }

        /// <summary>The sizes its building or demolition site depends on (<see cref="SiteStages"/>).</summary>
        public readonly SiteShape SiteShape => new SiteShape
        {
            Width = Footprint.HalfSize.x * 2f,
            Depth = Footprint.HalfSize.y * 2f,
            WallHeight = WallHeight,
            Height = Height,
            Floors = Floors,
            BasementLevels = BasementLevels,
            BasementDepth = BasementDepth,
        };

        /// <summary>The use of the ground floor: shops or offices on the street when the building has them, otherwise its main use.</summary>
        public readonly BuildingUse GroundFloorUse => ShopsArea > 0f ? BuildingUse.Shops : OfficesArea > 0f && MainUse == BuildingUse.Housing ? BuildingUse.Offices : MainUse;
    }

    /// <summary>
    /// A building site: placed instantly, finished when the calendar reaches
    /// <see cref="EndMs"/>. Removed when the building is done.
    /// </summary>
    public struct UnderConstruction : IComponentData
    {
        public long StartMs;
        public long EndMs;

        /// <summary>How far along the work is, 0 to 1.</summary>
        public readonly float Progress(long calendarMs) =>
            EndMs <= StartMs ? 1f : math.saturate((float)((calendarMs - StartMs) / (double)(EndMs - StartMs)));
    }

    /// <summary>
    /// A building being taken down: started when the player demolished it,
    /// the entity (and its plot) goes when the calendar reaches
    /// <see cref="EndMs"/>. Nobody lives or works in it meanwhile.
    /// </summary>
    public struct UnderDemolition : IComponentData
    {
        public long StartMs;
        public long EndMs;

        /// <summary>Height standing when demolition started: the whole building, or the frame of a part-built site.</summary>
        public float StandingHeight;

        /// <summary>
        /// A redevelopment (issue #259): the zone (zoning-layer value) a bigger
        /// building goes up under on the same plot as soon as the site is
        /// clear, or 0 for a plain demolition that leaves the plot free.
        /// </summary>
        public byte RedevelopZone;

        /// <summary>Floor area of the building pulled down, m²: the new one should beat it.</summary>
        public float RedevelopFromFloorArea;

        /// <summary>How far along the work is, 0 to 1.</summary>
        public readonly float Progress(long calendarMs) =>
            EndMs <= StartMs ? 1f : math.saturate((float)((calendarMs - StartMs) / (double)(EndMs - StartMs)));
    }

    /// <summary>
    /// Singleton describing all buildings. <see cref="Version"/> changes when one
    /// is placed, finished or removed, so views and plots rebuild only then.
    /// </summary>
    public struct BuildingRegistry : IComponentData
    {
        public uint Version;

        /// <summary>Id the next firm site gets; ids are never reused.</summary>
        public int NextSiteId;
    }

    /// <summary>
    /// Premises in a building that a firm can use: the building's shops,
    /// offices, industry or farm floor area. Part of the save format.
    /// </summary>
    public struct FirmSiteSlot : IComponentData
    {
        public int Id;

        /// <summary>The firm using it, or -1.</summary>
        public int FirmId;
    }

    /// <summary>
    /// A finished building's state of repair (issue #269, <see cref="BuildingAgeing"/>):
    /// it wears with age and neglect, renovation makes it as new, and at the
    /// bottom it is abandoned (nobody lives or works in it). Added to every
    /// finished building by <c>BuildingAgeingSystem</c>; part of the save
    /// format. What the presentation reads (issue #389): <see cref="Percent"/>
    /// and <see cref="Abandoned"/>, or <see cref="Level"/>.
    /// </summary>
    public struct BuildingCondition : IComponentData
    {
        /// <summary>Condition, thousandths: 1000 as new, 0 falling down.</summary>
        public short ConditionPermille;

        /// <summary>The calendar year it was last renovated, or 0 when never: its age counts from <see cref="Building.BuiltYear"/> then.</summary>
        public short RenovatedYear;

        /// <summary>Empty and left to rot: offers no homes and no premises.</summary>
        public bool Abandoned;

        /// <summary>Condition from 0 to 100.</summary>
        public readonly int Percent => math.clamp(ConditionPermille / 10, 0, 100);

        public readonly ConditionLevel Level => BuildingAgeing.LevelOf(ConditionPermille, Abandoned);

        /// <summary>Whether a building is abandoned (false when it has no condition yet).</summary>
        public static bool IsAbandoned(EntityManager em, Entity e) =>
            em.HasComponent<BuildingCondition>(e) && em.GetComponentData<BuildingCondition>(e).Abandoned;
    }
}
