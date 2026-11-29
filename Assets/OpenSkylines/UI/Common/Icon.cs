using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>The pictograms of the game UI. Most are Lucide icons; the game speeds are drawn here.</summary>
    public enum IconKind
    {
        None,
        Play,
        Pause,
        Speed1,
        Speed2,
        Speed3,
        Road,
        CurvedRoad,
        Bulldoze,
        Raise,
        Lower,
        Flatten,
        Smooth,
        Restore,
        LandUse,
        Layers,
        Bell,
        Menu,
        Close,
        Search,
        Plus,
        Minus,
        DrawArea,
        Globe,
        Dice,
        Folder,
        Mountain,
        Money,
        Residents,
        Calendar,
        Pace,
        Settings,
        Sound,
        Music,
        Display,
        Console,
        Traffic,
        Zoning,
        Utilities,
        Geology,
        Resources,
        LandValue,
        Pollution,
        Health,
        Opinion,
        Politics,
        Environment,
        Info,
        Finance,
        Transport,
        Home,
        Building,
        Notable,
        Warning,
        Critical,
        Sun,
        Moon,
        CloudSun,
        CloudMoon,
        Cloud,
        Fog,
        Drizzle,
        Rain,
        Sleet,
        Snow,
        Storm,
        Wind,
        Temperature,
        Vote,
        Megaphone,
        Gavel,
        Handshake,
        ThumbsUp,
        ThumbsDown,
        Proposal,
        Petition,
        Party,
        Mayor,
        Trust,
        Jobs,
        Check,
        Seat,
        Previous,
        Next,
        Camera,
        Follow,
        Eye,
        EyeOff,
        SwitchView,
        Screenshot,
        Aperture,
        Focus,
        FieldOfView,
        Exposure,
        Clock,
        Weather,
        Bookmark,
        Economy,
        Tax,
        Loan,
        Grant,
        Income,
        Expense,
        Import,
        Export,
        Shop,
        Freight,
        Savings,
        Baby,
        Died,
        Arrivals,
        Departures,
        Work,
        JobSeeking,
        Pupil,
        Graduate,
        Retired,
        Religious,
        Infant,
        Statistics,
        PowerLine,
        Cable,
        /// <summary>Gas mains and city gates.</summary>
        Gas,
        /// <summary>District heating.</summary>
        DistrictHeat,
        /// <summary>Fibre and the internet.</summary>
        Fibre,
        /// <summary>Television transmitters and mobile phone masts.</summary>
        RadioTower,
        /// <summary>Satellite dishes (television and broadband from space).</summary>
        SatelliteDish,
        /// <summary>Telephone lines and exchanges.</summary>
        Phone,
        /// <summary>Television: cable television networks.</summary>
        Television,
        RoadModule,
        Transformer,
        Connection,
        Water,
        WaterSource,
        Tank,
        Pump,
        Sewage,
        Treatment,
        StormDrain,
        Outfall,
        Groundwater,
        Remove,
        Flats,
        MixedUse,
        Warehouse,
        Factory,
        Farm,
        Trees,
        Paint,
        Construction,
        Demolish,
        FolderOpen,
        Package,
        PackageNew,
        AssetImport,
        Ruler,
        Save,
        CheckCircle,
        Briefcase,
        Ticket,
        Tractor,
        Hospital,
        Train,
        Person,
        ResetView,
        Grid,
        Measure,
        Link,
        Ban,
        Tag,
        GameVersion,
        Trophy,
        Box,
        RoadFollowTerrain,
        RoadAdaptTerrain,
        RoadElevated,
        SurfaceParking,
        ParkingGarage,
        UndergroundParking,
        BusDepot,
        BusStop,
        BusShelter,
        BusLine,
        Underground,
        RoadTunnel,
        RoadUpgrade,
        Junction,
        TramDepot,
        Parallel,
        Roundabout,
        Tram,
        Coach,
        Battery,
        Electric,
        LineLoop,
        LineTwoWay,
        Wait,
        MoveUp,
        MoveDown,
        Earlier,
        Later,
        CopyDay,
        Split,
        Join,
        Weekday,
        Saturday,
        Sunday,
        TimetableFrequent,
        TimetableUrban,
        TimetableSuburban,
        TimetableRural,
        SystemMedia,
        Automatic,
        Team,
        Appoint,
        Dismiss,
        Resign,
        Delegate,
        RunByGame,
        Vacant,
        /// <summary>Named districts of the municipality.</summary>
        District,
        /// <summary>Run until something needs the player (#635).</summary>
        RunUntil,
    }

    /// <summary>
    /// A pictogram, drawn as vectors in the element's text colour so it
    /// follows the button's state (hover, on) and stays crisp at any size.
    /// Lucide shapes come from <see cref="LucideIcons"/> (ISC licence).
    /// </summary>
    [UxmlElement]
    public partial class Icon : VisualElement
    {
        /// <summary>The Lucide icon behind each kind; kinds not listed are drawn by hand.</summary>
        public static readonly Dictionary<IconKind, string> Lucide = new Dictionary<IconKind, string>
        {
            [IconKind.Play] = "play",
            [IconKind.Pause] = "pause",
            [IconKind.Road] = "route",
            [IconKind.CurvedRoad] = "spline",
            [IconKind.Bulldoze] = "eraser",
            [IconKind.Raise] = "arrow-up-from-line",
            [IconKind.Lower] = "arrow-down-to-line",
            [IconKind.Flatten] = "equal",
            [IconKind.Smooth] = "waves",
            [IconKind.Restore] = "undo-2",
            [IconKind.LandUse] = "map",
            [IconKind.Layers] = "layers",
            [IconKind.Bell] = "bell",
            [IconKind.Menu] = "menu",
            [IconKind.Close] = "x",
            [IconKind.Search] = "search",
            [IconKind.Plus] = "plus",
            [IconKind.Minus] = "minus",
            [IconKind.DrawArea] = "square-dashed",
            [IconKind.Globe] = "globe",
            [IconKind.Dice] = "dices",
            [IconKind.Folder] = "folder",
            [IconKind.Mountain] = "mountain",
            [IconKind.Money] = "coins",
            [IconKind.Residents] = "users",
            [IconKind.Calendar] = "calendar",
            [IconKind.Pace] = "gauge",
            [IconKind.Settings] = "settings",
            [IconKind.Sound] = "volume-2",
            [IconKind.Music] = "music",
            [IconKind.Display] = "monitor",
            [IconKind.Console] = "terminal",
            [IconKind.Traffic] = "car",
            [IconKind.Zoning] = "layout-grid",
            [IconKind.Utilities] = "zap",
            [IconKind.Geology] = "gem",
            [IconKind.Resources] = "pickaxe",
            [IconKind.LandValue] = "wallet",
            [IconKind.Pollution] = "factory",
            [IconKind.Health] = "heart-pulse",
            [IconKind.Opinion] = "message-circle",
            [IconKind.Politics] = "landmark",
            [IconKind.Environment] = "leaf",
            [IconKind.Info] = "info",
            [IconKind.Finance] = "coins",
            [IconKind.Transport] = "bus",
            [IconKind.Home] = "house",
            [IconKind.Building] = "building-2",
            [IconKind.Notable] = "circle-alert",
            [IconKind.Warning] = "triangle-alert",
            [IconKind.Critical] = "octagon-alert",
            [IconKind.Sun] = "sun",
            [IconKind.Moon] = "moon",
            [IconKind.CloudSun] = "cloud-sun",
            [IconKind.CloudMoon] = "cloud-moon",
            [IconKind.Cloud] = "cloud",
            [IconKind.Fog] = "cloud-fog",
            [IconKind.Drizzle] = "cloud-drizzle",
            [IconKind.Rain] = "cloud-rain",
            [IconKind.Sleet] = "cloud-hail",
            [IconKind.Snow] = "cloud-snow",
            [IconKind.Storm] = "cloud-lightning",
            [IconKind.Wind] = "wind",
            [IconKind.Temperature] = "thermometer",
            [IconKind.Vote] = "vote",
            [IconKind.Megaphone] = "megaphone",
            [IconKind.Gavel] = "gavel",
            [IconKind.Handshake] = "handshake",
            [IconKind.ThumbsUp] = "thumbs-up",
            [IconKind.ThumbsDown] = "thumbs-down",
            [IconKind.Proposal] = "scroll-text",
            [IconKind.Petition] = "pen-line",
            [IconKind.Party] = "flag",
            [IconKind.Mayor] = "crown",
            [IconKind.Trust] = "shield-check",
            [IconKind.Jobs] = "briefcase",
            [IconKind.Check] = "check",
            [IconKind.Seat] = "circle-dot",
            [IconKind.Previous] = "skip-back",
            [IconKind.Next] = "skip-forward",
            [IconKind.Camera] = "camera",
            [IconKind.Follow] = "crosshair",
            [IconKind.Eye] = "eye",
            [IconKind.EyeOff] = "eye-off",
            [IconKind.SwitchView] = "switch-camera",
            [IconKind.Screenshot] = "image-down",
            [IconKind.Aperture] = "aperture",
            [IconKind.Focus] = "focus",
            [IconKind.FieldOfView] = "zoom-in",
            [IconKind.Exposure] = "sun-medium",
            [IconKind.Clock] = "clock",
            [IconKind.Weather] = "cloud-sun",
            [IconKind.Bookmark] = "bookmark",
            [IconKind.Economy] = "chart-column",
            [IconKind.Tax] = "percent",
            [IconKind.Loan] = "hand-coins",
            [IconKind.Grant] = "award",
            [IconKind.Income] = "trending-up",
            [IconKind.Expense] = "trending-down",
            [IconKind.Import] = "arrow-down-left",
            [IconKind.Export] = "arrow-up-right",
            [IconKind.Freight] = "truck",
            [IconKind.Savings] = "piggy-bank",
            [IconKind.Baby] = "baby",
            [IconKind.Died] = "flower-2",
            [IconKind.Arrivals] = "plane-landing",
            [IconKind.Departures] = "plane-takeoff",
            [IconKind.Work] = "briefcase",
            [IconKind.JobSeeking] = "user-search",
            [IconKind.Pupil] = "backpack",
            [IconKind.Graduate] = "graduation-cap",
            [IconKind.Retired] = "armchair",
            [IconKind.Religious] = "hand-heart",
            [IconKind.Infant] = "blocks",
            [IconKind.Statistics] = "chart-no-axes-column",
            [IconKind.PowerLine] = "utility-pole",
            [IconKind.Cable] = "cable",
            [IconKind.Gas] = "flame",
            [IconKind.DistrictHeat] = "heater",
            [IconKind.Fibre] = "globe",
            [IconKind.RadioTower] = "radio-tower",
            [IconKind.SatelliteDish] = "satellite-dish",
            [IconKind.Phone] = "phone",
            [IconKind.Television] = "tv",
            [IconKind.RoadModule] = "rows-3",
            [IconKind.Transformer] = "plug-zap",
            [IconKind.Connection] = "plug",
            [IconKind.Water] = "droplet",
            [IconKind.WaterSource] = "droplets",
            [IconKind.Tank] = "cylinder",
            [IconKind.Pump] = "chevrons-up",
            [IconKind.Sewage] = "waves",
            [IconKind.Treatment] = "flask-conical",
            [IconKind.StormDrain] = "cloud-rain",
            [IconKind.Outfall] = "arrow-down-to-line",
            [IconKind.Groundwater] = "layers",
            [IconKind.Remove] = "trash-2",
            [IconKind.Flats] = "building",
            [IconKind.MixedUse] = "blocks",
            [IconKind.Shop] = "store",
            [IconKind.Warehouse] = "warehouse",
            [IconKind.Factory] = "factory",
            [IconKind.Farm] = "tractor",
            [IconKind.Trees] = "trees",
            [IconKind.Paint] = "paintbrush",
            [IconKind.Construction] = "construction",
            [IconKind.Demolish] = "trash-2",
            [IconKind.FolderOpen] = "folder-open",
            [IconKind.Package] = "package",
            [IconKind.PackageNew] = "package-plus",
            [IconKind.AssetImport] = "file-up",
            [IconKind.Ruler] = "ruler",
            [IconKind.Save] = "save",
            [IconKind.CheckCircle] = "circle-check",
            [IconKind.Briefcase] = "briefcase",
            [IconKind.Ticket] = "ticket",
            [IconKind.Tractor] = "tractor",
            [IconKind.Hospital] = "hospital",
            [IconKind.Train] = "train-front",
            [IconKind.Person] = "user",
            [IconKind.ResetView] = "rotate-ccw",
            [IconKind.Grid] = "grid-3x3",
            [IconKind.Measure] = "scan",
            [IconKind.Link] = "link",
            [IconKind.Ban] = "ban",
            [IconKind.Tag] = "tag",
            [IconKind.GameVersion] = "gamepad-2",
            [IconKind.Trophy] = "trophy",
            [IconKind.Box] = "box",
            [IconKind.RoadFollowTerrain] = "mountain",
            [IconKind.RoadAdaptTerrain] = "shovel",
            [IconKind.RoadElevated] = "construction",
            [IconKind.SurfaceParking] = "square-parking",
            [IconKind.ParkingGarage] = "car",
            [IconKind.UndergroundParking] = "circle-parking",
            [IconKind.Underground] = "scan",
            [IconKind.RoadTunnel] = "pickaxe",
            [IconKind.BusDepot] = "warehouse",
            [IconKind.BusStop] = "signpost",
            [IconKind.BusShelter] = "bus-front",
            [IconKind.BusLine] = "waypoints",
            [IconKind.RoadUpgrade] = "arrow-big-up",
            [IconKind.Junction] = "signpost",
            [IconKind.TramDepot] = "tram-front",
            [IconKind.Parallel] = "rows-3",
            [IconKind.Roundabout] = "refresh-ccw-dot",
            [IconKind.Tram] = "tram-front",
            [IconKind.Coach] = "bus",
            [IconKind.Battery] = "battery-charging",
            [IconKind.Electric] = "zap",
            [IconKind.LineLoop] = "repeat",
            [IconKind.LineTwoWay] = "arrow-left-right",
            [IconKind.Wait] = "hourglass",
            [IconKind.MoveUp] = "chevron-up",
            [IconKind.MoveDown] = "chevron-down",
            [IconKind.Earlier] = "chevron-left",
            [IconKind.Later] = "chevron-right",
            [IconKind.CopyDay] = "copy",
            [IconKind.Split] = "scissors",
            [IconKind.Join] = "merge",
            [IconKind.Weekday] = "briefcase",
            [IconKind.Saturday] = "shopping-bag",
            [IconKind.Sunday] = "sun",
            [IconKind.TimetableFrequent] = "rabbit",
            [IconKind.TimetableUrban] = "building-2",
            [IconKind.TimetableSuburban] = "house",
            [IconKind.TimetableRural] = "tractor",
            [IconKind.SystemMedia] = "headphones",
            [IconKind.Automatic] = "sparkles",
            [IconKind.Team] = "network",
            [IconKind.Appoint] = "user-plus",
            [IconKind.Dismiss] = "user-x",
            [IconKind.Resign] = "log-out",
            [IconKind.Delegate] = "key-round",
            [IconKind.RunByGame] = "bot",
            [IconKind.Vacant] = "circle-dashed",
            [IconKind.District] = "map-pinned",
            [IconKind.RunUntil] = "timer",
        };

        /// <summary>A Lucide icon by name instead of a kind (content such as goods names its own icon).</summary>
        string m_LucideName;

        public Icon(string lucideName) : this(IconKind.None)
        {
            m_LucideName = lucideName;
        }

        /// <summary>The Lucide icon's name when made from one, else null.</summary>
        public string LucideName
        {
            get => m_LucideName;
            set
            {
                m_LucideName = value;
                MarkDirtyRepaint();
            }
        }

        IconKind m_Kind;

        [UxmlAttribute]
        public IconKind Kind
        {
            get => m_Kind;
            set
            {
                m_Kind = value;
                MarkDirtyRepaint();
            }
        }

        public Icon() : this(IconKind.None)
        {
        }

        public Icon(IconKind kind)
        {
            m_Kind = kind;
            // Size comes from the stylesheet (.os-icon, 20 px, and the rules for icons in buttons,
            // stats and so on). Setting it here would override every one of those rules.
            AddToClassList("os-icon");
            pickingMode = PickingMode.Ignore;
            generateVisualContent += Draw;
            RegisterCallback<CustomStyleResolvedEvent>(_ => MarkDirtyRepaint());
        }

        void Draw(MeshGenerationContext context)
        {
            Rect r = contentRect;
            if (r.width <= 0f || r.height <= 0f || m_Kind == IconKind.None && m_LucideName == null)
            {
                return;
            }

            Color colour = resolvedStyle.color;
            if (m_LucideName != null)
            {
                // Unknown names (a mod's icon this build lacks) fall back to a package.
                if (!LucideIcons.Shapes.TryGetValue(m_LucideName, out string own) && !GameIcons.Shapes.TryGetValue(m_LucideName, out own))
                {
                    LucideIcons.Shapes.TryGetValue("package", out own);
                }

                if (own != null) SvgShapes.Draw(context.painter2D, SvgShapes.Parse(own), r, colour);
                return;
            }

            if (Lucide.TryGetValue(m_Kind, out string name) && LucideIcons.Shapes.TryGetValue(name, out string markup))
            {
                SvgShapes.Draw(context.painter2D, SvgShapes.Parse(markup), r, colour);
                return;
            }

            // Game speeds: one, two or three play triangles side by side.
            int count = m_Kind switch
            {
                IconKind.Speed1 => 1,
                IconKind.Speed2 => 2,
                IconKind.Speed3 => 3,
                _ => 0,
            };
            Painter2D p = context.painter2D;
            p.fillColor = colour;
            float s = Mathf.Min(r.width, r.height);
            float w = s * (count == 1 ? 0.5f : count == 2 ? 0.4f : 0.3f);
            float total = w * count;
            float x0 = r.x + (r.width - total) * 0.5f;
            float top = r.y + (r.height - s) * 0.5f + s * 0.22f, bottom = top + s * 0.56f;
            for (int i = 0; i < count; i++)
            {
                float x = x0 + i * w;
                p.BeginPath();
                p.MoveTo(new Vector2(x, top));
                p.LineTo(new Vector2(x + w, (top + bottom) * 0.5f));
                p.LineTo(new Vector2(x, bottom));
                p.ClosePath();
                p.Fill();
            }
        }
    }
}
