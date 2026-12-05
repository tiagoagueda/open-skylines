using System;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Transport;
using OpenSquare.Core.Utilities;
using OpenSquare.Presentation.Utilities;
using OpenSquare.Simulation.Transport;
using OpenSquare.Simulation.Utilities;
using Unity.Entities;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// The "To work, this needs" section of a selected card (issue #609): a
    /// row for each thing a type needs, ticked when it is there; a missing one
    /// has a button that takes the tool for it in hand.
    /// </summary>
    public static class NeedsChecklist
    {
        public static void Heading(InspectView view) => view.Section(IconKind.Check, Translations.T("To work, this needs"));

        /// <summary>One need, already translated; <paramref name="pick"/> takes its tool in hand, null when no tool builds it.</summary>
        public static void Item(InspectView view, string text, bool met, Action pick)
        {
            VisualElement row = view.Row(met ? IconKind.Check : IconKind.Warning, text,
                met ? Translations.T("In place.") : Translations.T("Missing."), met ? FactTone.Good : FactTone.Warning);
            if (!met && pick != null) row.Add(Ui.Button("Pick tool", pick));
        }

        /// <summary>A standing utility facility's checklist, from the lines joined to it and the last solve.</summary>
        public static void Facility(EntityManager em, Entity entity, in UtilityFacility facility, FacilityType type, InspectView view)
        {
            if (type.Needs.Length == 0) return;
            Heading(view);
            foreach (UtilityNeed need in type.Needs)
            {
                string tool = UtilityNeeds.Tool(type, need, UtilityCatalog.Lines, UtilityCatalog.Facilities);
                Item(view, UtilityNeeds.Text(type, need), UtilityNeedsState.Met(em, entity, facility, type, need),
                    tool == null ? (Action)null : () => Pick(tool));
            }
        }

        /// <summary>A standing depot's, stop's or station's checklist.</summary>
        public static void Transport(EntityManager em, Entity entity, in TransportFacility facility, TransportFacilityType type, InspectView view)
        {
            if (type?.Needs == null || type.Needs.Length == 0) return;
            Heading(view);
            foreach (string need in type.Needs)
            {
                // Electricity is built with the medium-voltage line tool; the rest are transport tools.
                string tool = TransportNeeds.ToolId(type, need) ?? UtilityNeeds.Tool(null, new UtilityNeed(FacilityNeed.Electricity),
                    UtilityCatalog.Lines, UtilityCatalog.Facilities);
                Item(view, TransportNeeds.Text(type, need), UtilityNeedsState.Met(em, entity, facility, type, need),
                    tool == null ? (Action)null : () => Pick(tool));
            }
        }

        /// <summary>Takes in hand the tool of a utility type, or the HUD tool with this id.</summary>
        public static void Pick(string id)
        {
            // A placed asset (an LNG jetty) is picked in the props tool (#829).
            if (OpenSquare.Core.Assets.AssetCatalog.Current.Find(id) != null)
            {
                UnityEngine.Object.FindAnyObjectByType<OpenSquare.Presentation.Tools.PropTool>()?.Pick(id);
                return;
            }

            if (UtilityCatalog.Line(id) != null || UtilityCatalog.Facility(id) != null)
            {
                UnityEngine.Object.FindAnyObjectByType<UtilityTool>()?.PickType(id);
                return;
            }

            foreach (HudTool tool in HudRegistry.Tools)
            {
                if (tool.Id != id) continue;
                if (!tool.IsActive()) tool.Toggle();
                return;
            }
        }
    }
}
