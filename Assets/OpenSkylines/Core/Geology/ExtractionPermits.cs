using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Core.Geology
{
    /// <summary>
    /// One environmental permit (issue #136): extraction premises of
    /// <see cref="Resource"/> (an industry's goods.lua <c>resource</c>:
    /// aggregates, clay, metal_ore, coal, salt, oil_gas, geothermal) may open
    /// with their centre inside the disc. Kept in saves, so the fields never change meaning.
    /// </summary>
    public sealed class ExtractionPermit
    {
        public int Id { get; internal set; }
        public string Resource { get; internal set; }
        public MapPoint Centre { get; internal set; }
        public int RadiusM { get; internal set; }

        /// <summary>The calendar day it was granted (the sim clock's day number).</summary>
        public long GrantedDay { get; internal set; }

        /// <summary>Given to a site already working when a save from before permits was loaded, not decided by politics.</summary>
        public bool Grandfathered { get; internal set; }

        /// <summary>Whether premises centred at <paramref name="at"/> lie inside the disc (integer arithmetic).</summary>
        public bool Contains(MapPoint at)
        {
            long dx = (long)at.X - Centre.X, dz = (long)at.Z - Centre.Z, r = RadiusM;
            return dx * dx + dz * dz <= r * r;
        }
    }

    /// <summary>
    /// The environmental permits of the open map (issue #136, docs/GEOLOGY.md
    /// "Environmental permits"): a quarry, clay pit, mine, oil and gas field or
    /// geothermal wells opens only on premises inside a permit for its
    /// resource, besides the deposit surveys must show
    /// (<see cref="ExtractionSites"/>). A permit is asked for by the player
    /// (<c>RequestExtractionPermitCommand</c>) and decided by politics under
    /// the ruleset's <c>environmental_permit</c> approvals
    /// (<see cref="Request"/>): public consultation, the neighbours'
    /// opposition, a vote and a possible court challenge. Revoking one stops
    /// new sites opening there; sites already working carry on. Forestry and
    /// fisheries need none. Deterministic (permits in id order, integer
    /// geometry); saved by <c>geology.permits</c>.
    /// </summary>
    public sealed class ExtractionPermits
    {
        /// <summary>1: the next id, then each permit.</summary>
        public const byte FormatVersion = 1;

        public const int MinRadiusM = 50;
        public const int MaxRadiusM = 3_000;
        public const int DefaultRadiusM = 300;

        /// <summary>How far beyond the permit's disc its neighbours feel it, metres (dust, noise, lorries).</summary>
        public const int NeighbourhoodM = 1_000;

        readonly SortedDictionary<int, ExtractionPermit> m_Permits = new SortedDictionary<int, ExtractionPermit>();
        int m_NextId = 1;

        /// <summary>Every permit, in id order.</summary>
        public IEnumerable<ExtractionPermit> All => m_Permits.Values;

        public int Count => m_Permits.Count;

        /// <summary>
        /// Read from a save from before permits: the sites working then are
        /// still to be given their permits (<see cref="Grandfather"/>), on the
        /// first tick, once the economy is loaded too.
        /// </summary>
        public bool GrandfatherPending { get; private set; }

        /// <summary>The book for a save from before permits (<see cref="GrandfatherPending"/>).</summary>
        public static ExtractionPermits FromOlderSave() => new ExtractionPermits { GrandfatherPending = true };

        /// <summary>Whether an industry's resource is dug or pumped from the ground and needs a permit (forest and fish do not).</summary>
        public static bool Needed(string resource) => ResourceDeposits.ForIndustryResource(resource).Length > 0;

        public static int ClampRadius(int radiusM) => Math.Max(MinRadiusM, Math.Min(MaxRadiusM, radiusM));

        /// <summary>Whether premises of <paramref name="resource"/> centred at <paramref name="at"/> may open: a resource that needs none, or a permit for it covers the place.</summary>
        public bool Covers(string resource, MapPoint at)
        {
            if (!Needed(resource)) return true;
            foreach (ExtractionPermit p in m_Permits.Values)
            {
                if (p.Resource == resource && p.Contains(at)) return true;
            }

            return false;
        }

        public ExtractionPermit Get(int id) => m_Permits.TryGetValue(id, out ExtractionPermit p) ? p : null;

        /// <summary>The lowest-id permit (of <paramref name="resource"/>, or any when null) whose disc holds <paramref name="at"/>, or null.</summary>
        public ExtractionPermit At(MapPoint at, string resource = null)
        {
            foreach (ExtractionPermit p in m_Permits.Values)
            {
                if ((resource == null || p.Resource == resource) && p.Contains(at)) return p;
            }

            return null;
        }

        /// <summary>Grants a permit; null for a resource that needs none.</summary>
        public ExtractionPermit Grant(string resource, MapPoint centre, int radiusM, long day, bool grandfathered = false)
        {
            if (!Needed(resource)) return null;
            var p = new ExtractionPermit
            {
                Id = m_NextId++,
                Resource = resource,
                Centre = centre,
                RadiusM = grandfathered ? Math.Max(1, radiusM) : ClampRadius(radiusM),
                GrantedDay = day,
                Grandfathered = grandfathered,
            };
            m_Permits[p.Id] = p;
            return p;
        }

        /// <summary>Revokes a permit; false when there was none with that id.</summary>
        public bool Revoke(int id) => m_Permits.Remove(id);

        /// <summary>
        /// Gives a permit to each extraction site working when a save from
        /// before permits was loaded and not yet covered, over its premises (a
        /// disc of <see cref="ExtractionReach.SiteRadius"/>), so it may move or
        /// reopen where it stands. Clears <see cref="GrandfatherPending"/>;
        /// returns how many it gave.
        /// </summary>
        public int Grandfather(IEnumerable<Firm> firms, long day)
        {
            var sites = new List<(string, MapPoint, int)>();
            if (firms != null)
            {
                foreach (Firm f in firms)
                {
                    if (f.State == FirmState.Active && f.Industry != null) sites.Add((f.Industry.Resource, f.Position, f.FloorAreaM2));
                }
            }

            return Grandfather(sites, day);
        }

        /// <summary><see cref="Grandfather(IEnumerable{Firm}, long)"/> over (resource, premises' centre, floor area) of each working site.</summary>
        public int Grandfather(IEnumerable<(string resource, MapPoint at, int floorAreaM2)> sites, long day)
        {
            GrandfatherPending = false;
            int given = 0;
            foreach ((string resource, MapPoint at, int area) in sites)
            {
                if (!Needed(resource) || Covers(resource, at)) continue;
                Grant(resource, at, (int)Math.Ceiling(ExtractionReach.SiteRadius(area)), day, grandfathered: true);
                given++;
            }

            return given;
        }

        /// <summary>Every resource that needs a permit, in the order the interface offers them.</summary>
        public static readonly IReadOnlyList<string> Resources = new[] { "aggregates", "clay", "metal_ore", "coal", "salt", "oil_gas", "geothermal" };

        /// <summary>The permit resource that digs or pumps a kind of deposit (a quarry for sand, limestone and building stone), or null.</summary>
        public static string ResourceFor(ResourceKind kind)
        {
            foreach (string resource in Resources)
            {
                if (Array.IndexOf(ResourceDeposits.ForIndustryResource(resource), kind) >= 0) return resource;
            }

            return null;
        }

        /// <summary>The headline posted when a permit is granted (issue #614).</summary>
        public static LocalText GrantedNotice(string resource) => new LocalText("Environmental permit granted for {0}", new LocalText(Label(resource)));

        /// <summary>
        /// The headline posted when politics refuses a permit (issue #614): a proposal for one voted down or
        /// annulled by a court. Null for every other proposal or outcome (withdrawing it is the player's own doing).
        /// </summary>
        public static LocalText? RefusedNotice(Proposal p)
        {
            if (p == null || p.Kind != Decisions.EnvironmentalPermit) return null;
            return p.Stage switch
            {
                ProposalStage.Rejected => new LocalText("Environmental permit refused: {0}", p.Title),
                ProposalStage.StruckDown => new LocalText("Environmental permit annulled by a court: {0}", p.Title),
                _ => null,
            };
        }

        /// <summary>The English name of what a resource's site is, marked for translation ("a quarry").</summary>
        public static string Label(string resource) => resource switch
        {
            "aggregates" => Translations.Mark("a quarry"),
            "clay" => Translations.Mark("a clay pit"),
            "metal_ore" => Translations.Mark("a metal mine"),
            "coal" => Translations.Mark("a coal mine"),
            "salt" => Translations.Mark("a salt mine"),
            "oil_gas" => Translations.Mark("an oil and gas field"),
            "geothermal" => Translations.Mark("geothermal wells"),
            _ => Translations.Mark("extraction"),
        };

        /// <summary>
        /// The proposal for a permit: kind <c>environmental_permit</c>, always
        /// contested (consultation where the ruleset has one, petitions from
        /// the neighbours, a court challenge once approved), at the disc, whose
        /// neighbours are those within its radius and
        /// <see cref="NeighbourhoodM"/> more. Jobs for the town; dust, noise,
        /// lorries and the risk of spills for the neighbours, by kind of site.
        /// <paramref name="payload"/> is the command to carry out once enacted.
        /// </summary>
        public static ProposalRequest Request(int sponsor, string resource, MapPoint centre, int radiusM, object payload)
        {
            radiusM = ClampRadius(radiusM);
            var city = new int[Topics.Count];
            var local = new int[Topics.Count];
            int environment;
            switch (resource)
            {
                case "aggregates":
                case "clay":
                    // An open pit: blasting, dust and lorries next door, the landscape dug away.
                    city[(int)Topic.Jobs] = 400;
                    city[(int)Topic.Pollution] = -200;
                    local[(int)Topic.Noise] = -2_000;
                    local[(int)Topic.Pollution] = -1_500;
                    local[(int)Topic.Jobs] = 500;
                    environment = -40;
                    break;
                case "oil_gas":
                    city[(int)Topic.Jobs] = 500;
                    city[(int)Topic.Pollution] = -500;
                    local[(int)Topic.Pollution] = -2_500;
                    local[(int)Topic.Safety] = -1_000;
                    local[(int)Topic.Noise] = -800;
                    local[(int)Topic.Jobs] = 400;
                    environment = -60;
                    break;
                case "geothermal":
                    city[(int)Topic.Jobs] = 200;
                    city[(int)Topic.Services] = 300;
                    local[(int)Topic.Noise] = -600;
                    local[(int)Topic.Safety] = -300;
                    environment = -10;
                    break;
                default:
                    // A mine: spoil heaps, tailings and subsidence above the galleries.
                    city[(int)Topic.Jobs] = 700;
                    city[(int)Topic.Pollution] = -400;
                    local[(int)Topic.Pollution] = -2_000;
                    local[(int)Topic.Noise] = -1_000;
                    local[(int)Topic.Safety] = -500;
                    local[(int)Topic.Jobs] = 600;
                    environment = -50;
                    break;
            }

            double hectares = Math.Round(Math.PI * radiusM * (double)radiusM / 10_000d, 1);
            return new ProposalRequest
            {
                Kind = Decisions.EnvironmentalPermit,
                Title = "An environmental permit for {0} over {1}",
                TitleArgs = new object[] { new LocalText(Label(resource)), LocalText.Area(hectares * 10_000) },
                HasLocation = true,
                Location = centre,
                RadiusM = radiusM + NeighbourhoodM,
                SponsorParty = sponsor,
                Stance = new Ideology(0, environment, 40, 0),
                CityImpactBp = city,
                LocalImpactBp = local,
                Contested = true,
                Payload = payload,
            };
        }

        public void Write(BinaryWriter w)
        {
            w.Write(FormatVersion);
            w.Write(m_NextId);
            w.Write(m_Permits.Count);
            foreach (ExtractionPermit p in m_Permits.Values)
            {
                w.Write(p.Id);
                w.Write(p.Resource ?? string.Empty);
                w.Write(p.Centre.X);
                w.Write(p.Centre.Z);
                w.Write(p.RadiusM);
                w.Write(p.GrantedDay);
                w.Write(p.Grandfathered);
            }
        }

        public static ExtractionPermits Read(BinaryReader r)
        {
            byte version = r.ReadByte();
            if (version > FormatVersion) throw new InvalidDataException("Environmental permits format " + version + " is newer than this game reads");
            var book = new ExtractionPermits { m_NextId = r.ReadInt32() };
            int n = r.ReadInt32();
            for (int k = 0; k < n; k++)
            {
                var p = new ExtractionPermit
                {
                    Id = r.ReadInt32(),
                    Resource = r.ReadString(),
                    Centre = new MapPoint(r.ReadInt32(), r.ReadInt32()),
                    RadiusM = r.ReadInt32(),
                    GrantedDay = r.ReadInt64(),
                    Grandfathered = r.ReadBoolean(),
                };
                book.m_Permits[p.Id] = p;
                if (p.Id >= book.m_NextId) book.m_NextId = p.Id + 1;
            }

            return book;
        }
    }
}
