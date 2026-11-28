using System;
using System.Collections.Generic;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Core.Services
{
    /// <summary>What a service building's capacity counts, and so which households it serves.</summary>
    public enum ServiceDemand : byte
    {
        /// <summary>Everyone living there (a clinic, a park, a police station).</summary>
        Residents,

        /// <summary>One per household (a post office counter, waste collection).</summary>
        Households,

        /// <summary>Children at school (a primary or secondary school).</summary>
        Pupils,

        /// <summary>Students at university or college.</summary>
        Students,

        /// <summary>Infants in day care (issue #292).</summary>
        Infants,

        /// <summary>Pupils of basic education, 6 to 14 (a primary school, issue #292).</summary>
        PrimaryPupils,

        /// <summary>Pupils of upper secondary, 15 to 17 (a secondary school, issue #292).</summary>
        SecondaryPupils,

        /// <summary>
        /// Court cases heard a month (a courthouse, issue #286): city-wide,
        /// no home is a client, so coverage never assigns it; the justice
        /// system (<see cref="JusticeLedger"/>) uses its capacity.
        /// </summary>
        Cases,

        /// <summary>Prison places (a prison, issue #286): city-wide like <see cref="Cases"/>.</summary>
        Inmates,

        /// <summary>Graves (a cemetery, issue #291): city-wide, filled for good by the deathcare system (<see cref="DeathcareLedger"/>).</summary>
        Graves,

        /// <summary>Cremations a month (a crematorium, issue #291): city-wide like <see cref="Graves"/>.</summary>
        Cremations,

        /// <summary>
        /// Items of mail sorted a month (a sorting centre, issue #296): city-wide
        /// like <see cref="Cases"/>; the post (<see cref="PostalRules"/>) uses its capacity.
        /// </summary>
        Mail,

        /// <summary>
        /// Tonnes of waste (a waste facility, issue #284): city-wide like
        /// <see cref="Cases"/>; a landfill's capacity is tonnes in all, the
        /// others' tonnes a day (<see cref="ServiceType.Waste"/>, <see cref="WasteFacilities"/>).
        /// </summary>
        Waste,

        /// <summary>
        /// People taken in when an area is evacuated (an emergency shelter,
        /// issue #358): city-wide like <see cref="Cases"/>, no home is a
        /// client; the evacuation (<c>Core.People.EvacuationLedger</c>) fills its places.
        /// </summary>
        Evacuees,
    }

    /// <summary>
    /// How a service's catchment is measured over the networks (issue #280,
    /// <see cref="TravelTimeReach"/>): by walking along footways or by driving
    /// along the roads.
    /// </summary>
    public enum ServiceTravel : byte
    {
        /// <summary>Walking for pupils' schools, driving for everything else.</summary>
        Auto,
        Walk,
        Drive,
    }

    /// <summary>
    /// The effects a service type can have on the homes it serves. The ones
    /// named here are read by the people simulation through
    /// <c>ICityLife</c> (see docs/design/SERVICES.md); any other key is kept
    /// too and can be read with <see cref="ServiceCoverageMap.Score"/>, so a
    /// later service (fire, waste, post) brings its own effect without
    /// changing the framework.
    /// </summary>
    public static class ServiceEffects
    {
        /// <summary>Adds to quality of life (0 to 100 points), and so to satisfaction.</summary>
        public const string Quality = "quality";

        /// <summary>Healthcare access (0 to 100): moves people's health over the years.</summary>
        public const string Healthcare = "healthcare";

        /// <summary>A school place for pupils.</summary>
        public const string School = "school";

        /// <summary>A university place for students.</summary>
        public const string University = "university";

        /// <summary>Somewhere to go out: households' leisure trips go there.</summary>
        public const string Leisure = "leisure";

        /// <summary>A place of worship within reach: religious people are happier.</summary>
        public const string Worship = "worship";

        /// <summary>
        /// Not a points effect on homes: the per cent of the building's own
        /// grounds (its asset's footprint) that is vegetated, counted into the
        /// map's green space layer (issue #115, <c>GreenCover.ServiceSource</c>).
        /// Parks declare it (issue #294).
        /// </summary>
        public const string GreenSpace = "green-space";

        /// <summary>Keys are lower case letters, digits, '_' and '-', up to 32 characters.</summary>
        public static bool IsValidKey(string key)
        {
            if (string.IsNullOrEmpty(key) || key.Length > 32) return false;
            foreach (char c in key)
            {
                if (!(c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '_' || c == '-')) return false;
            }

            return true;
        }
    }

    /// <summary>One effect of a service type: its key (<see cref="ServiceEffects"/>) and strength, 0 to 100 points, at full staff and close by.</summary>
    public readonly struct ServiceEffect
    {
        public readonly string Key;
        public readonly int Points;

        public ServiceEffect(string key, int points)
        {
            Key = key;
            Points = points;
        }
    }

    /// <summary>
    /// A family of services (health, education, police...). A home is served
    /// by at most one building of each category: the nearest one with room.
    /// Upkeep is booked per category, as the budget's monthly cost
    /// <c>services.&lt;id&gt;</c>, which the budget's services department pays.
    /// </summary>
    public sealed class ServiceCategory
    {
        public readonly string Id;

        /// <summary>English, as the budget and the UI show it (translated when shown).</summary>
        public readonly string Name;

        /// <summary>A Lucide icon name for the menus, or empty.</summary>
        public readonly string Icon;

        public ServiceCategory(string id, string name, string icon = "")
        {
            Id = id ?? throw new ArgumentNullException(nameof(id));
            Name = string.IsNullOrEmpty(name) ? id : name;
            Icon = icon ?? string.Empty;
        }

        /// <summary>The budget's monthly cost id for the category's upkeep.</summary>
        public string CostId => Departments.Services + "." + Id;
    }

    /// <summary>
    /// One kind of service building, as data: what it holds, who works there,
    /// what it costs, how far it reaches and what it does for the homes it
    /// serves. Packages declare them (<see cref="ServiceContentReader"/>) or
    /// C# code registers them (<see cref="ServiceRegistry.Register(ServiceType)"/>).
    /// </summary>
    public sealed class ServiceType
    {
        /// <summary>Unique, "category.name" by convention ("health.clinic"). Saved games refer to it.</summary>
        public string Id = string.Empty;

        /// <summary>English, translated when shown.</summary>
        public string Name = string.Empty;

        public string CategoryId = string.Empty;

        /// <summary>The assets that are this service when placed: full ids ("package/asset") or bare asset ids.</summary>
        public List<string> AssetIds = new List<string>();

        public ServiceDemand Demand = ServiceDemand.Residents;

        /// <summary>How many it serves at once, counted as <see cref="Demand"/> says, at full staff.</summary>
        public int Capacity;

        /// <summary>Workers it needs to run at full capacity.</summary>
        public int Staff;

        /// <summary>Running cost a month, in cents, at full staff: wages, energy, supplies, repairs.</summary>
        public long UpkeepCentsPerMonth;

        /// <summary>
        /// Its staff by skill level (basic, skilled, professional, expert;
        /// <c>Core.Economy.SkillLevel</c>), in thousandths adding up to 1000:
        /// the posts it fills from the labour market (issue #299, <see cref="ServiceStaffing"/>).
        /// </summary>
        public int[] StaffSkillsMilli = (int[])ServiceStaffing.DefaultSkillsMilli.Clone();

        /// <summary>
        /// Share of <see cref="UpkeepCentsPerMonth"/> that is staff wages, 0 to
        /// 10 000: the city pays the rest as running costs and, instead of this
        /// share, the wages of the staff it actually hired (<see cref="ServiceStaffing.RunningCostCents"/>).
        /// </summary>
        public int StaffShareBp = ServiceStaffing.DefaultStaffShareBp;

        /// <summary>Cost to build, in cents (for the placement tool, issue #278).</summary>
        public long BuildCostCents;

        /// <summary>
        /// How far it reaches, in metres: the straight-line catchment where
        /// there are no networks, and the default travel time budget
        /// (<see cref="TravelBudgetSeconds"/>) where there are.
        /// </summary>
        public int RangeMetres = 1000;

        /// <summary>Walk or drive over the networks (issue #280); <see cref="ServiceTravel.Auto"/> picks by <see cref="Demand"/>.</summary>
        public ServiceTravel Travel = ServiceTravel.Auto;

        /// <summary>Its catchment in travel time, in seconds; 0 derives it from <see cref="RangeMetres"/>.</summary>
        public int TravelSeconds;

        /// <summary><see cref="Travel"/> with <see cref="ServiceTravel.Auto"/> resolved: walking to school, driving otherwise.</summary>
        public ServiceTravel TravelMode => Travel != ServiceTravel.Auto ? Travel
            : Demand == ServiceDemand.Pupils || Demand == ServiceDemand.PrimaryPupils || Demand == ServiceDemand.SecondaryPupils || Demand == ServiceDemand.Infants
                ? ServiceTravel.Walk : ServiceTravel.Drive;

        /// <summary>
        /// The catchment in seconds: <see cref="TravelSeconds"/>, or the time
        /// to cover the range along a typical street network at the mode's
        /// reference speed (<see cref="TravelTimeReach.BudgetSecondsFor"/>).
        /// </summary>
        public int TravelBudgetSeconds => TravelSeconds > 0 ? TravelSeconds : TravelTimeReach.BudgetSecondsFor(RangeMetres, TravelMode);

        public List<ServiceEffect> Effects = new List<ServiceEffect>();

        /// <summary>The vehicles each of its buildings keeps, sent out by the dispatcher (issue #281); null for none.</summary>
        public ServiceVehicles Vehicles;

        /// <summary>
        /// Hospital beds at full staff (issue #289, <see cref="HealthCare"/>); 0 for none.
        /// Separate from <see cref="Capacity"/>, which counts the residents in its catchment.
        /// </summary>
        public int Beds;

        /// <summary>
        /// People each of its open buildings takes in when an area is
        /// evacuated (issue #358): a school or a sports hall opened as an
        /// emergency shelter; 0 for none. An emergency shelter's own type
        /// (<see cref="ServiceDemand.Evacuees"/>) counts its <see cref="Capacity"/>.
        /// </summary>
        public int Shelter;

        /// <summary>The events its buildings hold (sports venues, issue #295: <see cref="SportsEvents"/>); empty for none.</summary>
        public List<SportsEventSpec> Events = new List<SportsEventSpec>();

        /// <summary>What it does with waste (a landfill, recycling, composting, a transfer station, issue #284: <see cref="WasteFacilities"/>); null for none.</summary>
        public WasteFacilitySpec Waste;

        /// <summary>What draws visitors from beyond the neighbours to its buildings (a museum, a park, a beach, issue #308: <see cref="AttractionSpec"/>); null for none.</summary>
        public AttractionSpec Attraction;

        /// <summary>The cruise ships' berths of its buildings (a cruise terminal, issue #217: <see cref="CruiseBerthSpec"/>); null for none.</summary>
        public CruiseBerthSpec Cruise;

        /// <summary>What its buildings do to warn of disasters (sensors, sirens, a civil protection centre, issue #357: <see cref="WarningSpec"/>); null for none.</summary>
        public WarningSpec Warning;

        /// <summary>The package that declared it, for messages; empty for code.</summary>
        public string Package = string.Empty;

        /// <summary>Points of an effect at full staff and close by; 0 when it has none.</summary>
        public int PointsOf(string effectKey)
        {
            int points = 0;
            foreach (ServiceEffect e in Effects)
            {
                if (e.Key == effectKey) points += e.Points;
            }

            return Math.Min(100, points);
        }

        public bool Has(string effectKey) => PointsOf(effectKey) > 0;

        /// <summary>FNV-1a of <see cref="Id"/>: a compact key for components. Saves write the id itself.</summary>
        public uint Key => KeyOf(Id);

        public static uint KeyOf(string id)
        {
            uint h = 2166136261u;
            foreach (char c in id ?? string.Empty)
            {
                h = (h ^ c) * 16777619u;
            }

            return h == 0 ? 1u : h;
        }

        /// <summary>Null when the type is sound, else why not (for content authors, not translated).</summary>
        public string Check(ServiceRegistry registry)
        {
            if (!IsValidId(Id)) return $"service id '{Id}' must be lower case letters, digits, '.', '_' or '-'";
            if (registry != null && registry.FindCategory(CategoryId) == null) return $"service '{Id}': no category '{CategoryId}'";
            if (Capacity < 0) return $"service '{Id}': capacity must not be negative";
            if (Beds < 0) return $"service '{Id}': beds must not be negative";
            if (Shelter < 0) return $"service '{Id}': shelter places must not be negative";
            if (Staff < 0) return $"service '{Id}': staff must not be negative";
            if (UpkeepCentsPerMonth < 0 || BuildCostCents < 0) return $"service '{Id}': costs must not be negative";
            string staffing = ServiceStaffing.Check(this);
            if (staffing != null) return staffing;
            if (RangeMetres <= 0 || RangeMetres > 100_000) return $"service '{Id}': range must be 1 m to 100 km";
            string vehicles = Vehicles?.Check(Id);
            if (vehicles != null) return vehicles;
            string waste = Waste?.Check(Id);
            if (waste != null) return waste;
            string attraction = Attraction?.Check($"service '{Id}'");
            if (attraction != null) return attraction;
            string cruise = Cruise?.Check($"service '{Id}'");
            if (cruise != null) return cruise;
            string warning = Warning?.Check($"service '{Id}'");
            if (warning != null) return warning;
            foreach (SportsEventSpec ev in Events)
            {
                string bad = ev == null ? $"service '{Id}': an event is missing" : ev.Check(Id);
                if (bad != null) return bad;
            }
            if (TravelSeconds < 0 || TravelSeconds > 4 * 3600) return $"service '{Id}': minutes must be 0 to 240";
            foreach (ServiceEffect e in Effects)
            {
                if (!ServiceEffects.IsValidKey(e.Key)) return $"service '{Id}': effect '{e.Key}' is not a valid name";
                if (e.Points < 0 || e.Points > 100) return $"service '{Id}': effect '{e.Key}' must be 0 to 100 points";
            }

            return null;
        }

        public static bool IsValidId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 64) return false;
            foreach (char c in id)
            {
                if (!(c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '_' || c == '-' || c == '.')) return false;
            }

            return true;
        }
    }

    /// <summary>
    /// Every service category and type of the running game: the one place
    /// services are added to. Filled when a game starts from the packages'
    /// <c>services</c> files, in load order (a later package replaces a type
    /// or category with the same id); C# mods may add more with
    /// <see cref="Register(ServiceType)"/> before the city opens. Content, not
    /// state: saves refer to types by id.
    /// </summary>
    public sealed class ServiceRegistry
    {
        /// <summary>The running game's registry. Empty until a game loads its packages.</summary>
        public static ServiceRegistry Current = new ServiceRegistry();

        readonly List<ServiceCategory> m_Categories = new List<ServiceCategory>();
        readonly List<ServiceType> m_Types = new List<ServiceType>();
        readonly Dictionary<string, ServiceType> m_ById = new Dictionary<string, ServiceType>(StringComparer.Ordinal);
        readonly Dictionary<uint, ServiceType> m_ByKey = new Dictionary<uint, ServiceType>();
        readonly Dictionary<string, ServiceType> m_ByAsset = new Dictionary<string, ServiceType>(StringComparer.Ordinal);

        /// <summary>Changes whenever something is registered.</summary>
        public int Version { get; private set; }

        /// <summary>In registration order; that order decides which category is served first.</summary>
        public IReadOnlyList<ServiceCategory> Categories => m_Categories;

        /// <summary>In registration order.</summary>
        public IReadOnlyList<ServiceType> Types => m_Types;

        public void Register(ServiceCategory category)
        {
            if (category == null) throw new ArgumentNullException(nameof(category));
            if (!ServiceType.IsValidId(category.Id)) throw new ArgumentException($"service category id '{category.Id}' must be lower case letters, digits, '.', '_' or '-'");
            int i = CategoryIndex(category.Id);
            if (i >= 0) m_Categories[i] = category;
            else m_Categories.Add(category);
            Version++;
        }

        /// <summary>Adds a type, or replaces the one with its id. Throws <see cref="ArgumentException"/> when it is not sound.</summary>
        public void Register(ServiceType type)
        {
            if (type == null) throw new ArgumentNullException(nameof(type));
            string error = type.Check(this);
            if (error != null) throw new ArgumentException(error);
            if (m_ByKey.TryGetValue(type.Key, out ServiceType clash) && clash.Id != type.Id)
                throw new ArgumentException($"service ids '{type.Id}' and '{clash.Id}' have the same key; rename one");

            if (m_ById.TryGetValue(type.Id, out ServiceType old))
            {
                m_Types[m_Types.IndexOf(old)] = type;
                foreach (string a in old.AssetIds) m_ByAsset.Remove(a);
            }
            else
            {
                m_Types.Add(type);
            }

            m_ById[type.Id] = type;
            m_ByKey[type.Key] = type;
            foreach (string a in type.AssetIds) m_ByAsset[a] = type;
            Version++;
        }

        public ServiceType Find(string id) => id != null && m_ById.TryGetValue(id, out ServiceType t) ? t : null;

        public ServiceType Find(uint key) => m_ByKey.TryGetValue(key, out ServiceType t) ? t : null;

        public ServiceCategory FindCategory(string id)
        {
            int i = CategoryIndex(id);
            return i >= 0 ? m_Categories[i] : null;
        }

        public int CategoryIndex(string id)
        {
            for (int i = 0; i < m_Categories.Count; i++)
            {
                if (m_Categories[i].Id == id) return i;
            }

            return -1;
        }

        /// <summary>The service an asset is when placed ("package/asset", or a type listing the bare asset id), or null.</summary>
        public ServiceType ForAsset(string fullAssetId)
        {
            if (string.IsNullOrEmpty(fullAssetId)) return null;
            if (m_ByAsset.TryGetValue(fullAssetId, out ServiceType t)) return t;
            int slash = fullAssetId.LastIndexOf('/');
            return slash >= 0 && m_ByAsset.TryGetValue(fullAssetId.Substring(slash + 1), out t) ? t : null;
        }

        /// <summary>The types of a category, in registration order.</summary>
        public IEnumerable<ServiceType> TypesOf(string categoryId)
        {
            foreach (ServiceType t in m_Types)
            {
                if (t.CategoryId == categoryId) yield return t;
            }
        }
    }
}
