using OpenSquare.Commands;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Transit;
using OpenSquare.Simulation.Transport;
using Unity.Entities;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// The lines panel's robotaxi view (issue #592, from #423): each robotaxi
    /// service's service area (the whole municipality, or its km²) and the
    /// rides refused for starting or ending outside it, as the <c>robotaxi</c>
    /// console command lists them, and a button giving a service the whole
    /// municipality again (<see cref="SetServiceAreaCommand"/>). The areas
    /// are drawn with the robotaxi tools in the buses menu.
    /// </summary>
    public sealed partial class LinesPanel
    {
        bool m_ShowRobotaxi;
        int m_ShownRobotaxi;

        void ToggleRobotaxi()
        {
            m_ShowRobotaxi = !m_ShowRobotaxi;
            if (m_ShowRobotaxi)
            {
                m_ShowFares = false;
                m_ShowFleet = false;
            }

            m_ShownVersion = uint.MaxValue;
        }

        static OnDemandMobility Mobility()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            return OnDemandSystem.Of(world)?.Mobility;
        }

        /// <summary>True while the robotaxi view shows and an area or its refused rides changed since it was drawn.</summary>
        bool RobotaxiChanged()
        {
            if (!m_ShowRobotaxi) return false;
            int hash = 17;
            OnDemandMobility mobility = Mobility();
            if (mobility != null)
            {
                foreach (MobilityServiceType t in MobilityCatalog.Types)
                {
                    if (t == null || t.Kind != MobilityKind.Robotaxi) continue;
                    ServiceArea area = mobility.Area(t.Id);
                    hash = hash * 31 + (area == null ? -1 : area.Count);
                    hash = hash * 31 + (int)(area?.Version ?? 0);
                    hash = hash * 31 + (int)(mobility.Service(t.Id)?.Stats.OutsideArea ?? 0);
                }
            }

            if (hash == m_ShownRobotaxi) return false;
            m_ShownRobotaxi = hash;
            return true;
        }

        void BuildRobotaxi()
        {
            m_Detail.Add(SectionTitle(IconKind.DrawArea, "Robotaxi service areas: where each service takes rides; draw them with the robotaxi tools in the buses menu"));
            OnDemandMobility mobility = Mobility();
            if (mobility == null) return;
            int count = 0;
            foreach (MobilityServiceType t in MobilityCatalog.Types)
            {
                if (t == null || t.Kind != MobilityKind.Robotaxi) continue;
                count++;
                ServiceArea area = mobility.Area(t.Id);
                long refused = mobility.Service(t.Id)?.Stats.OutsideArea ?? 0;
                var row = Ui.Box("os-row", "os-lines-section");
                row.Add(new Icon(IconKind.Transport).Classes("os-lead-sm"));
                row.Add(Ui.Raw(Translations.T(t.Name), "os-grow"));
                row.Add(Ui.Raw(area == null
                    ? Translations.T("the whole municipality")
                    : Translations.T("{0}, {1} rides refused outside it", DisplayUnits.Area(area.SquareKm * 1_000_000d), DisplayUnits.Count(refused)), "os-note"));
                if (area != null)
                {
                    string id = t.Id;
                    row.Add(Ui.Button("Whole municipality",
                        () => CommandQueue.Enqueue(new SetServiceAreaCommand(id, ServiceAreaEdit.WholeMunicipality, null))));
                }

                m_Detail.Add(row);
            }

            if (count == 0) m_Detail.Add(Ui.Text("There is no robotaxi service in the loaded content.", "os-note"));
        }
    }
}
