using System;
using System.Collections.Generic;
using OpenSkylines.Commands;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Setup;
using OpenSkylines.Simulation.Disasters;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Repairs after disasters on the toolbar (issue #767): what the city still
    /// has to repair, by kind, and the choice of what goes first
    /// (<see cref="SetRepairPriorityCommand"/>).
    /// </summary>
    public static class RepairsHud
    {
        public const string ToolId = "city.repairs";

        /// <summary>How often an open panel reads the damage again, milliseconds.</summary>
        const int RefreshMs = 500;

        static PanelFrame s_Frame;

        /// <summary>Puts the panel on the toolbar of the city that has just opened.</summary>
        public static void Register()
        {
            s_Frame?.Close();
            s_Frame?.Root.RemoveFromHierarchy();
            s_Frame?.Dispose();
            var frame = new PanelFrame(ToolId, HudSlot.Manage, IconKind.Building, "Repairs");
            s_Frame = frame;

            frame.Body.Add(Ui.Text("REPAIR FIRST", "os-h3"));
            VisualElement first = Ui.Segmented(
                new List<(RepairPriority, string)>
                {
                    (RepairPriority.None, "Nothing first"), (RepairPriority.Roads, "Roads"), (RepairPriority.Lines, "Utility lines"),
                    (RepairPriority.PublicBuildings, "Public buildings"), (RepairPriority.CityHousing, "City housing"),
                },
                () => DisasterDamage.City.Priority,
                v => CommandQueue.Enqueue(new SetRepairPriorityCommand(v)));
            first.AddToClassList("os-wrap-items");
            frame.Body.Add(first);
            frame.Body.Add(Ui.Text("While there are repairs of the kind chosen, the crews work twice as fast on them and they are paid before the rest; the city's other repairs go at half speed. Owners repair their own buildings in their own time.", "os-note", "os-wrap"));

            frame.Body.Add(Ui.Text("STILL TO REPAIR", "os-h3"));
            var list = Ui.Box("os-col");
            frame.Body.Add(list);

            uint seen = 0;
            bool filled = false;
            void Refresh()
            {
                // The command applies a step after the click: the choice is read again.
                (first.userData as Action)?.Invoke();
                first.SetEnabled(GovernanceSession.LocalMay(Permissions.ServicesLevel));
                CityDamage city = DisasterDamage.City;
                if (filled && city.Revision == seen) return;
                filled = true;
                seen = city.Revision;
                Fill(list, city);
            }

            frame.Root.schedule.Execute(() =>
            {
                if (frame.IsOpen) Refresh();
            }).Every(RefreshMs);
            HudRegistry.Register(new HudPanel { Id = ToolId, Root = frame.Root });
            HudRegistry.Register(new HudTool
            {
                Id = ToolId, Group = "City", Order = 96, Name = "Repairs", Icon = IconKind.Building,
                IsActive = () => frame.IsOpen,
                Toggle = () =>
                {
                    if (frame.IsOpen)
                    {
                        frame.Close();
                    }
                    else
                    {
                        filled = false;
                        frame.Open();
                        Refresh();
                    }
                },
            });
        }

        static void Fill(VisualElement list, CityDamage city)
        {
            list.Clear();
            Row(list, city, RepairPriority.Roads, Translations.T("Roads"));
            Row(list, city, RepairPriority.Lines, Translations.T("Utility lines"));
            Row(list, city, RepairPriority.PublicBuildings, Translations.T("Public buildings"));
            Row(list, city, RepairPriority.CityHousing, Translations.T("City housing"));
            if (list.childCount == 0) list.Add(Ui.Text("The city has nothing to repair.", "os-note"));
        }

        static void Row(VisualElement list, CityDamage city, RepairPriority kind, string name)
        {
            RepairBacklog backlog = city.Outstanding(kind);
            if (backlog.Things == 0) return;
            var row = Ui.Box("os-col", "os-problem");
            row.Add(Ui.Raw(Translations.T("{0}: {1}", name, DisplayUnits.Count(backlog.Things)), "os-problem-title", "os-wrap"));
            row.Add(Ui.Raw(Translations.T("{0} out of use; {1} still to pay; up to {2} working days left.",
                DisplayUnits.Count(backlog.OutOfUse), MunicipalBudget.Money(backlog.CostLeftCents), DisplayUnits.Count(backlog.LongestDaysLeft)), "os-note", "os-wrap"));
            list.Add(row);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_Frame = null;
    }
}
