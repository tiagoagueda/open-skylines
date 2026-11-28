using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Services;

namespace OpenSkylines.UI
{
    /// <summary>
    /// What the service building inspector says (issue #278,
    /// docs/design/SERVICES.md), Unity-free so it can be tested. Texts are
    /// English marked for translation; the panel translates them. The
    /// placement maths are <c>Presentation.Tools.ServicePlacement</c>.
    /// </summary>
    public static class ServiceFacts
    {
        /// <summary>The clients line with its two numbers ({0} served, {1} room), by what the type counts.</summary>
        public static string ClientsLine(ServiceDemand demand) => demand switch
        {
            ServiceDemand.Households => Translations.Mark("{0} of {1} households served"),
            ServiceDemand.Pupils or ServiceDemand.PrimaryPupils or ServiceDemand.SecondaryPupils => Translations.Mark("{0} of {1} pupils"),
            ServiceDemand.Infants => Translations.Mark("{0} of {1} children in day care"),
            ServiceDemand.Students => Translations.Mark("{0} of {1} students"),
            ServiceDemand.Cases => Translations.Mark("{0} of {1} cases heard last month"),
            ServiceDemand.Inmates => Translations.Mark("{0} prisoners in {1} places"),
            ServiceDemand.Mail => Translations.Mark("{0} of {1} items of mail sorted a month"),
            ServiceDemand.Graves => Translations.Mark("{0} of {1} graves taken"),
            ServiceDemand.Cremations => Translations.Mark("{0} of {1} cremations this month"),
            ServiceDemand.Waste => Translations.Mark("{0} of {1} tonnes of waste"),
            ServiceDemand.Evacuees => Translations.Mark("{0} of {1} places taken by evacuees"),
            _ => Translations.Mark("{0} of {1} residents served"),
        };

        /// <summary>How full it is: closed serves nobody, full turns the next homes away.</summary>
        public static FactTone ClientsTone(int load, int room, bool open)
        {
            if (!open) return FactTone.Normal;
            if (room <= 0) return FactTone.Bad;
            if (load >= room) return FactTone.Warning;
            return FactTone.Good;
        }

        /// <summary>Open or closed, and whether its staff are all at work.</summary>
        public static Fact Status(bool open, int staffingBp)
        {
            if (!open) return new Fact(Translations.Mark("Closed: it serves nobody and costs nothing"), FactTone.Warning);
            if (staffingBp <= 0) return new Fact(Translations.Mark("Open, but nobody works there: the services budget pays no staff"), FactTone.Bad);
            if (staffingBp < 10_000) return new Fact(Translations.Mark("Open, short of staff: the services budget is cut"), FactTone.Warning);
            return new Fact(Translations.Mark("Open and fully staffed"), FactTone.Good);
        }

        /// <summary>A service effect's name; an effect only a later service knows is shown by its key.</summary>
        public static string EffectName(string key) => key switch
        {
            ServiceEffects.Quality => Translations.Mark("Quality of life"),
            ServiceEffects.Healthcare => Translations.Mark("Healthcare"),
            ServiceEffects.School => Translations.Mark("School places"),
            ServiceEffects.University => Translations.Mark("University places"),
            ServiceEffects.Leisure => Translations.Mark("Somewhere to go out"),
            ServiceEffects.Worship => Translations.Mark("A place of worship"),
            "safety" => Translations.Mark("Safety"),
            _ => key,
        };
    }
}
