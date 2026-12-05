using System.Collections.Generic;
using OpenSquare.Commands;
using OpenSquare.Core.Localization;
using OpenSquare.Core.People;
using OpenSquare.Core.Politics;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Terrain;
using OpenSquare.Presentation.Cameras;
using OpenSquare.Presentation.Tools;
using OpenSquare.Simulation.People;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// Evacuations on the toolbar (issue #615): the <see cref="EvacuationTool"/>
    /// in the City group, its panel with what the drawn circle would move and
    /// the button that orders it, the orders in force each with Go to and Lift,
    /// and while it is on, each shelter's free places over it.
    /// </summary>
    public static class EvacuationHud
    {
        public const string ToolId = "city.evacuation";
        const string LabelsId = "evacuation-shelters";

        static PanelFrame s_Frame;
        static VisualElement s_Labels;
        static readonly List<(Label label, Vector3 at)> s_Shelters = new List<(Label, Vector3)>();

        public static void Register(EvacuationTool tool)
        {
            // Registered again (a new HUD or language): the old panel leaves the screen.
            s_Frame?.Close();
            s_Frame?.Root.RemoveFromHierarchy();
            s_Frame?.Dispose();
            s_Frame = null;
            s_Labels?.RemoveFromHierarchy();
            s_Labels = null;
            s_Shelters.Clear();
            if (tool == null) return;

            HudRegistry.Register(new HudTool
            {
                Id = ToolId, Group = "City", Order = 95, Name = "Evacuation", Icon = IconKind.Residents, LucideIcon = "siren",
                IsActive = () => tool != null && tool.Active,
                Toggle = () => tool.SetActive(!tool.Active),
                Hint = () => tool.Hint(),
            });

            var frame = new PanelFrame("evacuation", HudSlot.Selected, IconKind.Residents, "Evacuation", pinnable: false);
            s_Frame = frame;

            Label summary = Ui.Raw(string.Empty, "os-note", "os-wrap");
            frame.Body.Add(summary);
            VisualElement hours = Ui.Segmented(new List<(int, string)> { (0, "Until lifted"), (24, "One day"), (72, "Three days") },
                () => tool.Hours, v => tool.Hours = v);
            frame.Body.Add(hours);
            var buttons = Ui.Box("os-row");
            Button order = Ui.Button("Evacuate", tool.Confirm, "os-primary");
            order.name = "evacuation.order"; // named for scripted runs (#619)
            buttons.Add(order);
            Button cancel = Ui.Button("Cancel", tool.Clear);
            cancel.name = "evacuation.cancel";
            buttons.Add(cancel);
            frame.Body.Add(buttons);

            frame.Body.Add(Ui.Text("ORDERS IN FORCE", "os-h3"));
            var orders = Ui.Box("os-col");
            frame.Body.Add(orders);

            EvacuationLedger listed = null;
            int listedVersion = -1;

            void Show()
            {
                bool may = GovernanceSession.LocalMay(Permissions.ServicesLevel);
                summary.text = Summary(tool);
                hours.SetShown(tool.Waiting);
                buttons.SetShown(tool.Waiting);
                order.SetEnabled(may && tool.Preview.People > 0);
                // Rebuilt only when an order changes, so a button is not replaced while it is being clicked.
                EvacuationLedger ledger = EvacuationSystem.Of(World.DefaultGameObjectInjectionWorld);
                int version = ledger?.Version ?? -1;
                if (ledger != listed || version != listedVersion)
                {
                    listed = ledger;
                    listedVersion = version;
                    ListOrders(orders, ledger);
                }

                orders.SetEnabled(may);
                ShowShelters(tool);
            }

            bool shown = false;
            void Follow()
            {
                if (tool == null || s_Frame != frame) return;
                if (tool.Active == shown) return;
                shown = tool.Active;
                if (shown)
                {
                    listedVersion = -1;
                    Show();
                    frame.Open();
                }
                else
                {
                    frame.Close();
                    ShowShelters(tool);
                }
            }

            // Closed by its button, or by another panel taking the slot: the tool goes with it.
            frame.Closed += () =>
            {
                shown = false;
                if (tool == null) return;
                tool.SetActive(false);
                ShowShelters(tool);
            };
            tool.Changed += () =>
            {
                if (s_Frame == frame && tool.Active) Show();
            };
            frame.Root.schedule.Execute(Follow).Every(150);
            HudRegistry.Register(new HudPanel { Id = "evacuation", Root = frame.Root });

            var labels = Ui.Box("os-district-labels");
            labels.pickingMode = PickingMode.Ignore;
            labels.style.position = Position.Absolute;
            labels.style.left = labels.style.top = labels.style.right = labels.style.bottom = 0;
            // Under the toolbar and the panels.
            labels.RegisterCallback<AttachToPanelEvent>(_ => labels.schedule.Execute(() => labels.SendToBack()));
            labels.schedule.Execute(PlaceLabels).Every(0);
            s_Labels = labels;
            HudRegistry.Register(new HudPanel { Id = LabelsId, Root = labels });
        }

        static string Summary(EvacuationTool tool)
        {
            if (!tool.Waiting) return Translations.T("Drag a circle on the map to see who it would move. The shelters are marked: green ones take people in.");
            EvacuationPreview p = tool.Preview;
            var lines = new List<string>
            {
                p.People > 0
                    ? Translations.T("{0} people in {1} households live there; about {2} would leave.",
                        DisplayUnits.Count(p.People), DisplayUnits.Count(p.Households), DisplayUnits.Count(p.ExpectedToLeave))
                    : Translations.T("Nobody new lives in this area."),
                Translations.T("Shelters out of danger: {0}, with {1} places free. Those without a place go to family or out of town.",
                    DisplayUnits.Count(p.Shelters), DisplayUnits.Count(p.FreePlaces)),
            };
            if (p.AlreadyOrdered > 0) lines.Add(Translations.T("{0} more people there are already under an order.", DisplayUnits.Count(p.AlreadyOrdered)));
            if (p.SheltersInDanger > 0) lines.Add(Translations.T("Shelters in a danger area, not used: {0}.", DisplayUnits.Count(p.SheltersInDanger)));
            return string.Join("\n", lines);
        }

        static void ListOrders(VisualElement list, EvacuationLedger ledger)
        {
            list.Clear();
            if (ledger != null)
            {
                foreach (EvacuationZone zone in ledger.Zones)
                {
                    if (zone.InForce) list.Add(Order(zone));
                }
            }

            if (list.childCount == 0) list.Add(Ui.Text("No evacuation is ordered.", "os-note"));
        }

        static VisualElement Order(EvacuationZone zone)
        {
            var row = Ui.Box("os-col", "os-problem");
            string why = string.IsNullOrEmpty(zone.Reason) ? Translations.T("Evacuation") : Translations.T(zone.Reason);
            row.Add(Ui.Raw(why, "os-problem-title", "os-wrap"));
            row.Add(Ui.Raw(Translations.T("{0} people told to leave; {1} stayed. Lifting sends the rest home.",
                DisplayUnits.Count(zone.People), DisplayUnits.Count(zone.Stayed)), "os-note", "os-wrap"));
            var actions = Ui.Box("os-row", "os-wrap-items");
            (float x, float z) = zone.Centre;
            Button goTo = Ui.Button("Go to", () => Object.FindAnyObjectByType<RtsCameraController>()?.JumpTo(new float3(x, MapSession.GroundHeight(x, z), z)), "os-frame-action");
            goTo.name = "evacuation.goto";
            actions.Add(goTo);
            int id = zone.Id;
            Button lift = Ui.Button("Lift", () => CommandQueue.Enqueue(new LiftEvacuationCommand(id)), "os-frame-action");
            lift.name = "evacuation.lift";
            actions.Add(lift);
            row.Add(actions);
            return row;
        }

        static void ShowShelters(EvacuationTool tool)
        {
            if (s_Labels == null || tool == null) return;
            int used = 0;
            if (tool.Active)
            {
                foreach (ShelterMark mark in tool.Shelters)
                {
                    if (used == s_Shelters.Count)
                    {
                        Label label = Ui.Raw(string.Empty, "os-district-label");
                        label.pickingMode = PickingMode.Ignore;
                        label.style.position = Position.Absolute;
                        s_Labels.Add(label);
                        s_Shelters.Add((label, default));
                    }

                    Label shown = s_Shelters[used].label;
                    shown.text = mark.Usable
                        ? Translations.T("Shelter: {0} of {1} places free", DisplayUnits.Count(mark.Free), DisplayUnits.Count(mark.Places))
                        : Translations.T("Shelter in danger");
                    shown.style.borderBottomColor = mark.Usable ? new Color(0.15f, 0.8f, 0.3f) : new Color(0.9f, 0.15f, 0.1f);
                    s_Shelters[used] = (shown, new Vector3(mark.X, MapSession.GroundHeight(mark.X, mark.Z) + 55f, mark.Z));
                    used++;
                }
            }

            while (s_Shelters.Count > used)
            {
                s_Shelters[s_Shelters.Count - 1].label.RemoveFromHierarchy();
                s_Shelters.RemoveAt(s_Shelters.Count - 1);
            }
        }

        static void PlaceLabels()
        {
            Camera camera = Camera.main;
            if (camera == null || s_Labels?.panel == null) return;
            foreach ((Label label, Vector3 at) in s_Shelters)
            {
                Vector3 viewport = camera.WorldToViewportPoint(at);
                bool visible = viewport.z > 0f && viewport.x > -0.05f && viewport.x < 1.05f && viewport.y > -0.05f && viewport.y < 1.05f;
                label.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
                if (!visible) continue;
                Vector2 local = s_Labels.WorldToLocal(RuntimePanelUtils.CameraTransformWorldToPanel(s_Labels.panel, at, camera));
                float width = label.resolvedStyle.width, height = label.resolvedStyle.height;
                label.style.left = local.x - (float.IsNaN(width) ? 0f : width * 0.5f);
                label.style.top = local.y - (float.IsNaN(height) ? 0f : height * 0.5f);
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Frame = null;
            s_Labels = null;
            s_Shelters.Clear();
        }
    }
}
