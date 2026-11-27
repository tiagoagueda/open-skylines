using Unity.Mathematics;

namespace OpenSkylines.Core.Zoning
{
    /// <summary>
    /// Generates a building for a plot from the zone's planning rules: the
    /// footprint inside the setbacks and site coverage, floors within the
    /// height limit and the floor area ratio, a mix of uses within the zone's
    /// shares, homes and jobs from the floor area, parking on the plot and in
    /// basements (always at least one basement level), and the build time.
    /// Everything at true scale, from a random stream, so the same plot and
    /// seed give the same building on every machine.
    /// </summary>
    public static class BuildingGenerator
    {
        // Storey heights, floor to floor, in metres.
        public const float HousingFloorHeight = 3.0f;
        public const float OfficeFloorHeight = 3.6f;
        public const float ShopFloorHeight = 4.5f;
        public const float IndustryFloorHeight = 7.0f;
        public const float FarmFloorHeight = 4.0f;
        public const float BasementLevelHeight = 3.0f;
        public const float GableRoofHeight = 2.8f;
        public const float ParapetHeight = 1.0f;

        /// <summary>Smallest width or depth of a building.</summary>
        public const float MinSide = 5f;

        /// <summary>Most basement levels a building digs.</summary>
        public const int MaxBasementLevels = 5;

        /// <summary>Ground per parking space: the space and its share of the aisle.</summary>
        public const float SurfaceParkingArea = 25f;
        public const float BasementParkingArea = 30f;

        /// <summary>Share of the free plot (outside the footprint and the front setback) that may be paved for parking.</summary>
        public const float PavableShare = 0.6f;

        /// <summary>Floor area per job, in square metres.</summary>
        public const float ShopAreaPerJob = 30f;
        public const float OfficeAreaPerJob = 15f;
        public const float IndustryAreaPerJob = 60f;
        public const float FarmAreaPerJob = 400f;

        /// <summary>Gross floor area per flat; a small building is one house.</summary>
        public const float FlatArea = 85f;
        public const float SingleHomeMaxArea = 300f;

        /// <summary>
        /// The building for a plot, or false when the zone allows none there
        /// (too small after setbacks, height or floor area ratio too low).
        /// <paramref name="full"/> builds every storey the rules allow (a
        /// redevelopment, issue #259) instead of 60 to 100 % of them.
        /// </summary>
        public static bool TryGenerate(in Plot plot, ZoneRules zone, ConstructionRules construction, ref Random random, out Building building, bool full = false)
        {
            building = default;
            if (zone == null || !zone.AllowsBuildings)
            {
                return false;
            }

            float plotArea = plot.Area.Area;
            float buildableWidth = plot.Frontage - 2f * zone.SideSetback;
            float buildableDepth = plot.Depth - zone.FrontSetback - zone.RearSetback;
            if (buildableWidth < MinSide || buildableDepth < MinSide)
            {
                return false;
            }

            // Uses first: they decide floor heights and how deep the building is.
            float4 shares = PickShares(zone, ref random, out float farmingShare);
            float housing = shares.x, shopsShare = shares.y, officesShare = shares.z, industryShare = shares.w;
            BuildingUse main = zone.MainUse;
            bool industrial = main == BuildingUse.Industry || main == BuildingUse.Farming;

            // Footprint: buildings are only so deep (daylight), unless they are sheds.
            float typicalDepth = industrial ? buildableDepth : main == BuildingUse.Housing ? random.NextFloat(9f, 14f) : random.NextFloat(14f, 22f);
            float depth = math.min(buildableDepth, math.max(MinSide, typicalDepth));
            bool attached = zone.SideSetback < 0.5f;
            float width = attached ? buildableWidth : buildableWidth * random.NextFloat(0.75f, 1f);
            float maxFootprint = zone.MaxSiteCoverage * plotArea;
            if (width * depth > maxFootprint)
            {
                depth = math.max(MinSide, maxFootprint / width);
                if (width * depth > maxFootprint) width = math.max(MinSide, maxFootprint / depth);
                if (width * depth > maxFootprint + 0.01f) return false;
            }

            width = math.floor(width * 2f) * 0.5f;
            depth = math.floor(depth * 2f) * 0.5f;

            // Storeys. A tall shop front only when shops fill at least half the ground floor.
            float upperHeight = industryShare > 0.5f ? IndustryFloorHeight * 0.75f
                : officesShare > housing ? OfficeFloorHeight : HousingFloorHeight;
            float plainGround = industryShare > 0.5f ? IndustryFloorHeight
                : farmingShare > 0.5f ? FarmFloorHeight
                : officesShare > 0.5f ? OfficeFloorHeight : HousingFloorHeight;
            float maxFloorArea = zone.MaxFloorAreaRatio * plotArea;
            int roughFloors = math.max(1, FloorsUnder(zone.MaxHeight, plainGround, upperHeight, out _, main));
            bool shopFront = shopsShare > 0f && shopsShare * roughFloors >= 0.5f;
            float groundHeight = shopFront ? math.max(ShopFloorHeight, plainGround) : plainGround;

            int floorsByHeight = FloorsUnder(zone.MaxHeight, groundHeight, upperHeight, out RoofKind roof, main);
            int floorsByArea = (int)math.floor(maxFloorArea / (width * depth));
            if (floorsByArea < 1)
            {
                // One storey on a smaller footprint, if the floor area ratio allows a usable one.
                float area = maxFloorArea;
                if (area < MinSide * MinSide) return false;
                depth = math.min(depth, math.max(MinSide, math.floor(math.sqrt(area) * 2f) * 0.5f));
                width = math.min(width, math.floor(area / depth * 2f) * 0.5f);
                if (width < MinSide) return false;
                floorsByArea = 1;
            }

            int maxFloors = math.min(floorsByHeight, floorsByArea);
            if (maxFloors < 1) return false;
            if (industryShare > 0.5f) maxFloors = math.min(maxFloors, 2);
            if (farmingShare > 0.5f) maxFloors = math.min(maxFloors, 2);

            // Developers build close to what the rules allow, with some variety.
            // The number is drawn either way, so a redevelopment's building differs from a first one only in its storeys.
            int floors = math.clamp(random.NextInt((int)math.ceil(maxFloors * 0.6f), maxFloors + 1), 1, maxFloors);
            if (full) floors = maxFloors;
            if (floors > 3 && roof == RoofKind.Gable) roof = RoofKind.Flat;

            var footprint = new Rect2(
                plot.FrontMiddle - plot.Area.Forward * (zone.FrontSetback + depth * 0.5f),
                plot.Area.Forward,
                new float2(width * 0.5f, depth * 0.5f));
            if (!attached)
            {
                // Detached buildings sit anywhere across the buildable width.
                float slack = (buildableWidth - width) * 0.5f;
                footprint.Centre += plot.Area.Right * random.NextFloat(-slack, slack);
            }

            // Parking, and fewer floors if it cannot be provided.
            for (; floors >= 1; floors--)
            {
                building = Fill(plot, zone, construction, footprint, floors, groundHeight, upperHeight, roof,
                    housing, shopsShare, officesShare, industryShare, farmingShare, plotArea);
                if (building.ParkingSurface + building.ParkingUnderground >= building.ParkingRequired)
                {
                    building.StyleSeed = random.NextUInt();
                    return true;
                }
            }

            building = default;
            return false;
        }

        /// <summary>Smallest width and depth for an L; the cut leaves wings at least <see cref="MinSide"/> wide.</summary>
        public const float MinLWidth = 12f, MinLDepth = 10f;

        /// <summary>Smallest block that may go round a courtyard, and how deep its wings are.</summary>
        public const float MinCourtyardWidth = 32f, MinCourtyardDepth = 28f, CourtyardWing = 12f;

        /// <summary>
        /// Footprints that aren't rectangles (issue #263): turns a generated
        /// building's rectangle into an L (a back corner cut away: a yard, a
        /// rear wing) or, on a deep plot for a block of three or more floors, a
        /// perimeter block round a courtyard back to the rear setback (within
        /// the zone's site coverage and floor area ratio), and scales its floor
        /// areas, homes, jobs, parking and build time to the outline's area.
        /// Decided from the building's style
        /// seed, so the random stream and everything drawn after it stay as
        /// they were. Sheds, farm buildings and package models stay
        /// rectangles; so does a building that would lose too much floor area
        /// (below <paramref name="minFloorArea"/>) or could no longer park its
        /// cars. The footprint becomes the outline's bounding rectangle. Returns the
        /// outline, or null when the building stays a rectangle (unchanged).
        /// </summary>
        public static FootprintOutline Shape(ref Building building, in Plot plot, ZoneRules zone, ConstructionRules construction, float minFloorArea = 0f)
        {
            if (zone == null || building.AssetKey != 0) return null;
            BuildingUse main = building.MainUse;
            if (main == BuildingUse.Industry || main == BuildingUse.Farming) return null;

            Rect2 f = building.Footprint;
            float width = f.HalfSize.x * 2f, depth = f.HalfSize.y * 2f;
            uint h = Mix(building.StyleSeed ^ 0x263u);
            float Unit(int shift) => ((h >> shift) & 0xFFu) / 255f;
            FootprintOutline outline = null;
            Rect2 shaped = f;
            float plotArea = plot.Area.Area;
            float buildableDepth = plot.Depth - zone.FrontSetback - zone.RearSetback;
            if (width >= MinCourtyardWidth && buildableDepth >= MinCourtyardDepth && building.Floors >= 3 && Unit(0) < 0.7f)
            {
                // A perimeter block: wings as deep as the building was, round a yard, back to the rear setback.
                float wing = math.clamp(depth * 0.5f, 6f, CourtyardWing);
                var block = new Rect2(plot.FrontMiddle - plot.Area.Forward * (zone.FrontSetback + buildableDepth * 0.5f), f.Forward,
                    new float2(f.HalfSize.x, buildableDepth * 0.5f));
                block.Centre += f.Right * math.dot(f.Centre - block.Centre, f.Right);
                FootprintOutline yard = FootprintOutline.Courtyard(block.Centre.x, block.Centre.y, block.Forward.x, block.Forward.y,
                    block.HalfSize.x, block.HalfSize.y, block.HalfSize.x - wing, block.HalfSize.y - wing);
                if (yard != null && yard.HasHoles && yard.Area <= zone.MaxSiteCoverage * plotArea &&
                    building.FloorArea * yard.Area / math.max(1f, f.Area) <= zone.MaxFloorAreaRatio * plotArea)
                {
                    outline = yard;
                    shaped = block;
                }
            }

            if (outline == null && width >= MinLWidth && depth >= MinLDepth && Unit(8) < 0.35f)
            {
                float cutWidth = math.min(width - MinSide, math.floor(width * (0.35f + 0.15f * Unit(16)) * 2f) * 0.5f);
                float cutDepth = math.min(depth - MinSide, math.floor(depth * (0.35f + 0.2f * Unit(24)) * 2f) * 0.5f);
                if (cutWidth >= 3f && cutDepth >= 3f)
                {
                    outline = FootprintOutline.LShape(f.Centre.x, f.Centre.y, f.Forward.x, f.Forward.y, f.HalfSize.x, f.HalfSize.y,
                        cutWidth, cutDepth, (h & 0x80000000u) != 0);
                }
            }

            if (outline == null) return null;
            float share = outline.Area / math.max(1f, f.Area);
            Building b = building;
            b.Footprint = shaped;
            b.HousingArea *= share;
            b.ShopsArea *= share;
            b.OfficesArea *= share;
            b.IndustryArea *= share;
            b.FarmingArea *= share;
            if (b.FloorArea < minFloorArea) return null;
            b.Homes = b.HousingArea <= 0f ? 0 : b.HousingArea <= SingleHomeMaxArea ? 1 : (int)math.floor(b.HousingArea / FlatArea);
            b.Jobs = (int)math.round(b.ShopsArea / ShopAreaPerJob + b.OfficesArea / OfficeAreaPerJob +
                                     b.IndustryArea / IndustryAreaPerJob + b.FarmingArea / FarmAreaPerJob);
            Parking(ref b, plot, zone, construction, plotArea, 1, outline.Area);
            if (b.ParkingSurface + b.ParkingUnderground < b.ParkingRequired) return null;
            building = b;
            return outline;
        }

        static uint Mix(uint x)
        {
            x ^= x >> 16;
            x *= 0x7FEB352Du;
            x ^= x >> 15;
            x *= 0x846CA68Bu;
            x ^= x >> 16;
            return x;
        }

        static Building Fill(in Plot plot, ZoneRules zone, ConstructionRules construction, Rect2 footprint, int floors,
            float groundHeight, float upperHeight, RoofKind roof,
            float housing, float shops, float offices, float industry, float farming, float plotArea)
        {
            float footprintArea = footprint.Area;
            float floorArea = footprintArea * floors;

            // A secondary use too small to be worth having (a few square metres) goes to the main use.
            MergeSmallUses(zone, floorArea, ref housing, ref shops, ref offices, ref industry, ref farming);
            var b = new Building
            {
                Plot = plot.Area,
                PlotKey = plot.Key,
                Footprint = footprint,
                Zone = plot.Zone,
                Floors = (byte)floors,
                GroundFloorHeight = groundHeight,
                UpperFloorHeight = upperHeight,
                BasementLevelHeight = BasementLevelHeight,
                Roof = roof,
                RoofHeight = roof == RoofKind.Gable ? GableRoofHeight : ParapetHeight,
                HousingArea = floorArea * housing,
                ShopsArea = floorArea * shops,
                OfficesArea = floorArea * offices,
                IndustryArea = floorArea * industry,
                FarmingArea = floorArea * farming,
            };

            b.Homes = b.HousingArea <= 0f ? 0 : b.HousingArea <= SingleHomeMaxArea ? 1 : (int)math.floor(b.HousingArea / FlatArea);
            b.Jobs = (int)math.round(b.ShopsArea / ShopAreaPerJob + b.OfficesArea / OfficeAreaPerJob +
                                     b.IndustryArea / IndustryAreaPerJob + b.FarmingArea / FarmAreaPerJob);

            Parking(ref b, plot, zone, construction, plotArea, 1);
            return b;
        }

        /// <summary>
        /// Parking the zone asks of a building with these homes and floor areas:
        /// on the plot where it may be paved, the rest in basements (at least
        /// <paramref name="minBasementLevels"/>, at most <see cref="MaxBasementLevels"/>);
        /// then the basement area and the build time. The caller checks whether
        /// <c>ParkingSurface + ParkingUnderground</c> reaches <c>ParkingRequired</c>.
        /// </summary>
        public static void Parking(ref Building b, in Plot plot, ZoneRules zone, ConstructionRules construction, float plotArea, int minBasementLevels,
            float footprintArea = 0f)
        {
            // The footprint rectangle's area, unless the building's outline (issue #263) covers less.
            if (footprintArea <= 0f) footprintArea = b.Footprint.Area;
            b.ParkingRequired = (int)math.ceil(
                zone.ParkingPerHome * b.Homes +
                (zone.ParkingPer100m2Housing * b.HousingArea + zone.ParkingPer100m2Shops * b.ShopsArea + zone.ParkingPer100m2Offices * b.OfficesArea +
                 zone.ParkingPer100m2Industry * b.IndustryArea) / 100f - 0.001f);

            float pavable = math.max(0f, plotArea - footprintArea - zone.FrontSetback * plot.Frontage) * PavableShare;
            b.ParkingSurface = math.min(b.ParkingRequired, (int)math.floor(pavable / SurfaceParkingArea));
            int underground = b.ParkingRequired - b.ParkingSurface;
            int perLevel = (int)math.floor(footprintArea * 0.85f / BasementParkingArea);
            int levels = underground <= 0 ? 1 : perLevel <= 0 ? MaxBasementLevels + 1 : (int)math.ceil(underground / (float)perLevel);
            levels = math.max(math.max(1, minBasementLevels), levels);
            if (levels > MaxBasementLevels)
            {
                b.BasementLevels = (byte)math.max(MaxBasementLevels, math.min(minBasementLevels, 255));
                b.ParkingUnderground = perLevel * MaxBasementLevels;
            }
            else
            {
                b.BasementLevels = (byte)levels;
                b.ParkingUnderground = underground > 0 ? underground : 0;
            }

            b.BasementArea = footprintArea * b.BasementLevels;
            b.BuildDays = construction.Days(b.Floors, b.BasementLevels, b.FloorArea + b.BasementArea);
        }

        /// <summary>Smallest floor area a secondary use gets; less and it goes to the main use.</summary>
        public const float MinUseArea = 20f;

        static void MergeSmallUses(ZoneRules zone, float floorArea, ref float housing, ref float shops, ref float offices, ref float industry, ref float farming)
        {
            var share = new[] { housing, shops, offices, industry, farming };
            int main = (int)zone.MainUse;
            float mainMax = zone.Uses[0].MaxMilli / 1000f;
            for (int u = 0; u < share.Length; u++)
            {
                if (u == main || share[u] <= 0f || share[u] * floorArea >= MinUseArea) continue;
                UseShare? rule = zone.Share((BuildingUse)u);
                if (rule.HasValue && rule.Value.MinMilli > 0) continue;
                if (share[main] + share[u] > mainMax + 1e-6f) continue;
                share[main] += share[u];
                share[u] = 0f;
            }

            housing = share[0];
            shops = share[1];
            offices = share[2];
            industry = share[3];
            farming = share[4];
        }

        /// <summary>Most floors under a height limit, roof included; picks the roof.</summary>
        static int FloorsUnder(float maxHeight, float ground, float upper, out RoofKind roof, BuildingUse main)
        {
            roof = main == BuildingUse.Housing || main == BuildingUse.Farming ? RoofKind.Gable : RoofKind.Flat;
            float roofHeight = roof == RoofKind.Gable ? GableRoofHeight : ParapetHeight;
            if (ground + roofHeight > maxHeight)
            {
                roof = RoofKind.Flat;
                roofHeight = ParapetHeight;
                if (ground + roofHeight > maxHeight) return 0;
            }

            int floors = 1 + (int)math.floor((maxHeight - ground - roofHeight) / upper + 1e-4f);
            if (floors > 3 && roof == RoofKind.Gable)
            {
                // Taller buildings get flat roofs, which may leave room for one more floor.
                roof = RoofKind.Flat;
                floors = 1 + (int)math.floor((maxHeight - ground - ParapetHeight) / upper + 1e-4f);
            }

            return floors;
        }

        /// <summary>
        /// Shares of floor area for housing, shops, offices and industry (x, y, z, w) and farming:
        /// every use gets its minimum, some others get a random part of what they may take,
        /// and the main use gets the rest (within its maximum).
        /// </summary>
        static float4 PickShares(ZoneRules zone, ref Random random, out float farming)
        {
            var share = new float[ZoneRules.UseCount];
            int remaining = 1000;
            foreach (UseShare s in zone.Uses)
            {
                share[(int)s.Use] = s.MinMilli;
                remaining -= s.MinMilli;
            }

            BuildingUse main = zone.MainUse;
            for (int k = 1; k < zone.Uses.Length && remaining > 0; k++)
            {
                UseShare s = zone.Uses[k];
                int room = math.min(s.MaxMilli - s.MinMilli, remaining);
                if (room <= 0 || random.NextFloat() >= 0.5f) continue;
                int extra = random.NextInt(1, room + 1);
                share[(int)s.Use] += extra;
                remaining -= extra;
            }

            // The main use takes the rest, up to its maximum; anything left over goes to the others in order.
            UseShare mainShare = zone.Uses[0];
            int toMain = math.min(remaining, mainShare.MaxMilli - (int)share[(int)main]);
            share[(int)main] += toMain;
            remaining -= toMain;
            for (int k = 1; k < zone.Uses.Length && remaining > 0; k++)
            {
                UseShare s = zone.Uses[k];
                int room = math.min(s.MaxMilli - (int)share[(int)s.Use], remaining);
                share[(int)s.Use] += room;
                remaining -= room;
            }

            farming = share[(int)BuildingUse.Farming] / 1000f;
            return new float4(share[0], share[1], share[2], share[3]) / 1000f;
        }
    }
}
