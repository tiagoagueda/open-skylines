using System;
using System.Collections.Generic;
using System.Linq;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Politics;
using OpenSquare.Core.Rules;
using OpenSquare.Presentation.Tools;
using Unity.Entities;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// The tool search (issue #693; Ctrl+F or the magnifier on the toolbar):
    /// type to find any toolbar tool or panel button, submenu option (road
    /// presets among them), map mode, or a panel with no button of its own,
    /// all read from <see cref="HudRegistry"/>. Up, Down and Enter choose, Esc
    /// closes. What a scenario, an achievement or the player's office locks is
    /// listed greyed with the reason and cannot be chosen, but for the state's
    /// own entries that this office may ask the state for (issue #829): they
    /// are taken up as on the toolbar. The matching is <see cref="HudSearch"/>.
    /// </summary>
    public sealed class ToolSearchBox
    {
        const int Limit = 10;

        /// <summary>A panel with no toolbar button of its own, given by the HUD.</summary>
        public readonly struct Window
        {
            public readonly string Id;
            public readonly string EnglishName;
            public readonly IconKind Icon;
            public readonly Action Open;

            public Window(string id, [Localised] string englishName, IconKind icon, Action open)
            {
                Id = id;
                EnglishName = englishName;
                Icon = icon;
                Open = open;
            }
        }

        readonly TextField m_Field;
        readonly VisualElement m_Results;
        readonly Action<string> m_OpenMenu;
        readonly IReadOnlyList<Window> m_Windows;
        readonly List<(HudSearchEntry entry, VisualElement row)> m_Rows = new List<(HudSearchEntry, VisualElement)>();
        int m_Picked;
        int m_ClosedFrame = -10;

        public VisualElement Root { get; }

        public bool IsOpen { get; private set; }

        /// <summary>Closed on this frame or the last: the Esc that closed it must not also reach the HUD.</summary>
        public bool JustClosed => Time.frameCount - m_ClosedFrame <= 1;

        /// <param name="openMenu">Opens a toolbar group's submenu.</param>
        public ToolSearchBox(Action<string> openMenu, IReadOnlyList<Window> windows)
        {
            m_OpenMenu = openMenu;
            m_Windows = windows;
            Root = Ui.Box("os-panel", "os-search", "os-col", "os-hidden");
            var top = Ui.Box("os-row");
            top.Add(new Icon(IconKind.Search).Classes("os-lead"));
            m_Field = new TextField();
            m_Field.AddToClassList("os-grow");
            m_Field.RegisterValueChangedCallback(e => Show(e.newValue));
            m_Field.RegisterCallback<KeyDownEvent>(OnKey, TrickleDown.TrickleDown);
            top.Add(m_Field);
            top.Add(Ui.IconButton(IconKind.Close, "Close", Close, "os-quiet"));
            Root.Add(top);
            m_Results = Ui.Box("os-col");
            Root.Add(m_Results);
        }

        public void Toggle()
        {
            if (IsOpen) Close();
            else Open();
        }

        public void Open()
        {
            IsOpen = true;
            Root.SetShown(true);
            Root.BringToFront();
            m_Field.SetValueWithoutNotify(string.Empty);
            Show(string.Empty);
            m_Field.schedule.Execute(() => m_Field.Focus());
        }

        public void Close()
        {
            if (!IsOpen) return;
            IsOpen = false;
            m_ClosedFrame = Time.frameCount;
            m_Field.Blur();
            ToolCoordinator.TextInputActive = false;
            Root.SetShown(false);
        }

        void OnKey(KeyDownEvent e)
        {
            switch (e.keyCode)
            {
                case KeyCode.Escape:
                    Close();
                    break;
                case KeyCode.Return:
                case KeyCode.KeypadEnter:
                    if (m_Picked < m_Rows.Count) Choose(m_Rows[m_Picked].entry);
                    break;
                case KeyCode.UpArrow:
                    Pick(m_Picked - 1);
                    break;
                case KeyCode.DownArrow:
                    Pick(m_Picked + 1);
                    break;
                default:
                    return;
            }

            e.StopPropagation();
        }

        void Pick(int index)
        {
            m_Picked = m_Rows.Count == 0 ? 0 : (index + m_Rows.Count) % m_Rows.Count;
            for (int i = 0; i < m_Rows.Count; i++) m_Rows[i].row.EnableInClassList("os-on", i == m_Picked);
        }

        void Show(string query)
        {
            m_Results.Clear();
            m_Rows.Clear();
            if (string.IsNullOrWhiteSpace(query))
            {
                m_Results.Add(Ui.Text("Type the name of a tool, an option, a map mode or a panel.", "os-note"));
                m_Results.Add(Ui.Text("Right-click a tool or an option on the toolbar to pin it to the favourites bar.", "os-note"));
                return;
            }

            List<HudSearchEntry> found = HudSearch.Find(Entries(), query, Limit);
            if (found.Count == 0)
            {
                m_Results.Add(Ui.Text("Nothing found.", "os-note"));
                return;
            }

            foreach (HudSearchEntry entry in found)
            {
                HudSearchEntry chosen = entry;
                var row = new Button(() => Choose(chosen));
                row.AddToClassList("os-search-row");
                row.EnableInClassList("os-locked", entry.Locked != null);
                row.Add(IconOf(entry).Classes("os-icon-md", "os-lead-sm"));
                row.Add(Ui.Raw(entry.Name, "os-grow", "os-shrink"));
                string side = entry.Locked ?? entry.Group;
                if (!string.IsNullOrEmpty(side)) row.Add(Ui.Raw(side, "os-note", "os-search-side"));
                row.tooltip = entry.Locked ?? entry.Name;
                if (entry.AsksState) row.tooltip += "\n" + Translations.T("Click to draw it and ask the state to build it.");
                m_Results.Add(row);
                m_Rows.Add((entry, row));
            }

            Pick(0);
        }

        void Choose(HudSearchEntry entry)
        {
            if (!entry.Choosable) return;
            Close();
            switch (entry.Target)
            {
                case HudTool tool:
                    // Never toggles off what is already on.
                    if (!tool.IsActive()) tool.Toggle();
                    break;
                case HudMenuOption option:
                    if (HudRegistry.MenuOf(option.Group) != null) m_OpenMenu?.Invoke(option.Group);
                    if (option.IsSelected == null || !option.IsSelected()) option.Select?.Invoke();
                    break;
                case HudOverlay overlay:
                    if (!overlay.IsShown()) InspectPanel.ShowLens(overlay);
                    break;
                case Window window:
                    window.Open?.Invoke();
                    break;
            }
        }

        static Icon IconOf(HudSearchEntry entry) => entry.Target switch
        {
            HudTool t => string.IsNullOrEmpty(t.LucideIcon) ? new Icon(t.Icon) : new Icon(t.LucideIcon),
            HudMenuOption o => string.IsNullOrEmpty(o.LucideIcon) ? new Icon(o.Icon) : new Icon(o.LucideIcon),
            HudOverlay v => new Icon(v.Icon),
            Window w => new Icon(w.Icon),
            _ => new Icon(IconKind.Search),
        };

        /// <summary>Everything that can be found now, with what locks it now.</summary>
        List<HudSearchEntry> Entries()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            bool open = world != null && world.IsCreated;
            bool Unlocked(string feature) => string.IsNullOrEmpty(feature) || !open || RulesStateAccess.IsUnlocked(world.EntityManager, feature);
            // The toolbar's own rule (#602, HudAvailability), so the search greys what the toolbar does.
            string Why(string translatedName, string feature, string toolId, string permission, string refusal = null)
            {
                permission ??= ToolPermissions.For(toolId);
                return HudAvailability.Of(false, Unlocked(feature), refusal, GovernanceSession.LocalMay(permission), permission) switch
                {
                    HudBlock.None => null,
                    HudBlock.Locked => Hud.LockedBecause(translatedName, Scripting.GameAchievements.WhyLocked(world.EntityManager, feature)),
                    HudBlock.Refused => Translations.T("{0} ({1})", translatedName, Translations.T(refusal)),
                    HudBlock.States => Translations.T("{0} (the state's)", translatedName),
                    _ => Hud.NotYoursTool(translatedName, toolId),
                };
            }

            string GroupName(string group)
            {
                HudMenu menu = HudRegistry.MenuOf(group);
                return menu == null ? null : Translations.T(menu.Name);
            }

            var entries = new List<HudSearchEntry>();
            foreach (HudTool tool in HudRegistry.Tools)
            {
                string name = Translations.T(tool.Name);
                entries.Add(new HudSearchEntry
                {
                    Kind = HudSearchKind.Tool, Id = tool.Id, Name = name, EnglishName = tool.Name, Group = GroupName(tool.Group),
                    Locked = Why(name, tool.Feature, tool.Id, null, tool.Refusal?.Invoke()), Target = tool,
                });
            }

            // Read-outs (no Select) are not choices.
            foreach (HudMenuOption option in HudRegistry.Options.Where(o => o.Select != null))
            {
                string name = option.Title(); // a named variant's, its numbers filled in (#601)
                string locked = option.LockedWhy != null
                    ? Hud.LockedBecause(name, option.LockedWhy())
                    : Why(name, option.Feature, option.Id, option.Permission?.Invoke(), option.Refusal?.Invoke());
                entries.Add(new HudSearchEntry
                {
                    Kind = HudSearchKind.Option, Id = option.Id, Name = name, EnglishName = option.Name, Group = GroupName(option.Group),
                    Locked = locked,
                    // The toolbar's rule (#608): the state's entry is still taken up to ask for it, never one a lock holds.
                    AsksState = locked != null && option.LockedWhy == null && Unlocked(option.Feature) && option.AsksState != null && option.AsksState(),
                    Target = option,
                });
            }

            foreach (HudOverlay overlay in HudRegistry.Overlays)
            {
                string name = Translations.T(overlay.Name);
                entries.Add(new HudSearchEntry
                {
                    Kind = HudSearchKind.Overlay, Id = overlay.Id, Name = name, EnglishName = overlay.Name, Group = Translations.T("Overlays"),
                    Locked = overlay.Available ? null : Translations.T(overlay.Coming), Target = overlay,
                });
            }

            foreach (Window window in m_Windows)
            {
                entries.Add(new HudSearchEntry
                {
                    Kind = HudSearchKind.Panel, Id = window.Id, Name = Translations.T(window.EnglishName), EnglishName = window.EnglishName, Target = window,
                });
            }

            return entries;
        }
    }
}
