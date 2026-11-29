using System.Collections.Generic;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Transit;
using OpenSkylines.Simulation.Transport;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Auto-replace of worn vehicles in the lines panel's fleet view (issue
    /// #719): for each type the city's company owns, keep its worn vehicles,
    /// or replace them with a model that fits (the same one new, or another).
    /// The rule is the fleet's, so it holds on every line of that company.
    /// </summary>
    public sealed partial class LinesPanel
    {
        int m_ShownRenewals = 17;

        /// <summary>Whether the auto-replace rules changed while the fleet view shows.</summary>
        bool RenewalsChanged()
        {
            if (!m_ShowFleet) return false;
            int hash = 17;
            TransportSystem transport = Transport();
            if (transport != null)
            {
                foreach (KeyValuePair<string, string> rule in transport.Fleet.Renewals)
                {
                    hash = hash * 31 + rule.Key.GetHashCode();
                    hash = hash * 31 + rule.Value.GetHashCode();
                }
            }

            if (hash == m_ShownRenewals) return false;
            m_ShownRenewals = hash;
            return true;
        }

        /// <summary>Rows for the rules of types the company owns none of any more, so they can still be seen and changed.</summary>
        void BuildOtherRenewals(TransportSystem transport, ICollection<string> owned, long? today)
        {
            foreach (KeyValuePair<string, string> rule in transport.Fleet.Renewals)
            {
                TransitVehicleType from = TransitVehicleCatalog.Type(rule.Key);
                if (from != null && !owned.Contains(rule.Key)) BuildRenewal(transport, from, today);
            }
        }

        /// <summary>What replaces one type's worn vehicles: keep them, or a model.</summary>
        void BuildRenewal(TransportSystem transport, TransitVehicleType from, long? today)
        {
            string fromId = from.Id;
            string chosen = transport.Fleet.RenewalOf(fromId);
            var row = Ui.Box("os-row", "os-lines-section");
            row.style.flexWrap = Wrap.Wrap;
            var worn = Ui.Box("os-row", "os-lines-stat");
            worn.Add(new Icon(IconKind.LineLoop).Classes("os-lead-sm"));
            worn.Add(Ui.Raw(DisplayUnits.Height(from.LengthMetres), "os-vehicle-card-small"));
            worn.tooltip = Translations.T("Worn {0} (past their service life, or in poor condition): what replaces them, on every line of the city's company", Translations.T(from.Name));
            row.Add(worn);
            row.Add(Toggle(IconKind.Ban, "Keep worn vehicles: no automatic replacement", chosen == null,
                () => CommandQueue.Enqueue(new SetFleetRenewalCommand(fromId, null))));

            foreach (TransitVehicleType to in TransitVehicleCatalog.Types)
            {
                bool on = to.Id == chosen;
                // The chosen model stays listed once off the market (nothing is replaced until another is chosen).
                if (!TransportEditor.MixFits(from, to) || (!on && !OnSale(to, today))) continue;

                string toId = to.Id;
                var button = new Button(() => CommandQueue.Enqueue(new SetFleetRenewalCommand(fromId, toId)));
                button.AddToClassList("os-row");
                button.EnableInClassList("os-on", on);
                button.Add(new Icon(ModeIcon(to)).Classes("os-icon-sm"));
                if (to.IsElectric) button.Add(new Icon(IconKind.Electric).Classes("os-icon-sm"));
                button.Add(Ui.Raw(DisplayUnits.StripWidth(to.LengthMetres), "os-vehicle-card-small"));
                button.tooltip = Translations.T("Replace worn {0} with a new {1}, {2} places each", Translations.T(from.Name), Translations.T(to.Name), to.Capacity);
                row.Add(button);
            }

            m_Detail.Add(row);
        }
    }
}
