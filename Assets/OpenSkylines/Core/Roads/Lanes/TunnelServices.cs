using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks;

namespace OpenSkylines.Core.Roads.Lanes
{
    /// <summary>
    /// What a road tunnel carries besides traffic: utility lines run through it
    /// in cable troughs under the walkways and pipes in the invert, as they do
    /// through real tunnels under rivers and hills. Each preset switches on a
    /// set of the road's utility lines (<see cref="RoadSupplements"/>) for the
    /// whole road; nothing is taken off. Part of the road tool's settings:
    /// append only.
    /// </summary>
    public enum TunnelServices : byte
    {
        /// <summary>Only the lines the road itself has.</summary>
        AsTheRoad,

        /// <summary>The tunnel's own supply and control network: low voltage and fibre.</summary>
        Own,

        /// <summary>A town's utility corridor: medium and low voltage, fibre and a water main.</summary>
        Utilities,

        /// <summary>An energy corridor: a 60 kV cable with medium voltage beside it, fibre, a gas main and district heating.</summary>
        Energy,

        /// <summary>Everything a corridor can take: 60 kV and medium voltage, fibre, water, gas, district heating.</summary>
        All,
    }

    /// <summary>The tunnel service presets: what each lays, its name and pictogram.</summary>
    public static class TunnelServicePresets
    {
        /// <summary>Power rating of the high-voltage cable a tunnel can carry (60 kV, units of 100 V).</summary>
        public const ushort HighVoltage = 600;

        public static readonly TunnelServices[] All = (TunnelServices[])System.Enum.GetValues(typeof(TunnelServices));

        /// <summary>The cross-section with the preset's lines laid as well (power lines replace the road's own).</summary>
        public static CrossSection Apply(CrossSection section, TunnelServices services)
        {
            CrossSection s = section.Clone();
            switch (services)
            {
                case TunnelServices.Own:
                    s = On(s, RoadSupplement.LowVoltage, RoadSupplement.Fibre);
                    break;
                case TunnelServices.Utilities:
                    s = On(s, RoadSupplement.MediumVoltage, RoadSupplement.LowVoltage, RoadSupplement.Fibre, RoadSupplement.WaterMain);
                    break;
                case TunnelServices.Energy:
                    s = On(s, RoadSupplement.Fibre, RoadSupplement.GasMain, RoadSupplement.DistrictHeating);
                    s = s.WithModule(UtilityKind.Power, true, HighVoltage).WithExtraPower(RoadSupplements.Module(RoadSupplement.MediumVoltage).rating);
                    break;
                case TunnelServices.All:
                    s = On(s, RoadSupplement.Fibre, RoadSupplement.WaterMain, RoadSupplement.GasMain, RoadSupplement.DistrictHeating);
                    s = s.WithModule(UtilityKind.Power, true, HighVoltage).WithExtraPower(RoadSupplements.Module(RoadSupplement.MediumVoltage).rating);
                    break;
            }

            return s;
        }

        static CrossSection On(CrossSection s, params RoadSupplement[] supplements)
        {
            foreach (RoadSupplement supplement in supplements)
            {
                s = RoadSupplements.Apply(s, supplement, true);
            }

            return s;
        }

        public static string Name(TunnelServices services) => services switch
        {
            TunnelServices.Own => Translations.T("Tunnel carries its own supply: low voltage and fibre"),
            TunnelServices.Utilities => Translations.T("Tunnel carries utilities: medium and low voltage, fibre, water main"),
            TunnelServices.Energy => Translations.T("Tunnel carries energy: 60 kV and medium voltage, fibre, gas, district heating"),
            TunnelServices.All => Translations.T("Tunnel carries everything: 60 kV and medium voltage, fibre, water, gas, district heating"),
            _ => Translations.T("Tunnel carries only the road's own lines"),
        };

        /// <summary>The Lucide pictogram of a preset.</summary>
        public static string Icon(TunnelServices services) => services switch
        {
            TunnelServices.Own => "lightbulb",
            TunnelServices.Utilities => "cable",
            TunnelServices.Energy => "zap",
            TunnelServices.All => "layers",
            _ => "circle-off",
        };

        public static TunnelServices Next(TunnelServices services) => (TunnelServices)(((int)services + 1) % All.Length);
    }
}
