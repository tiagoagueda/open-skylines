using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The frame every panel shares (issue #455; docs/UI.md, "Panel frame"):
    /// a picture and a title (with a line under it), a row of tools, a pin
    /// that keeps it open while playing, close, the co-op line saying whose
    /// decisions these are (<see cref="Core.Politics.CoopRoles.PanelNote"/>),
    /// then tabs (<see cref="Ui.TabView{T}"/>) and the body. The frame lives
    /// in a <see cref="HudSlot"/>: <see cref="Open"/> takes the slot (closing
    /// what was there, or setting it aside while pinned) and
    /// <see cref="Close"/> gives it back, so Esc closes it before the pause
    /// menu (<see cref="HudLayout.CloseNewest"/>).
    /// <code>
    /// var frame = new PanelFrame("statistics", HudSlot.Manage, IconKind.Statistics, "Statistics");
    /// frame.SetTabs(tabs, Tab.Population, (tab, page) => Fill(tab, page));
    /// HudRegistry.Register(new HudPanel { Id = "statistics", Root = frame.Root });
    /// frame.Open();
    /// </code>
    /// </summary>
    public sealed class PanelFrame
    {
        public readonly string Id;
        public readonly HudSlot Slot;

        readonly Icon m_Icon;
        readonly Image m_Image;
        readonly Label m_Title;
        readonly Label m_Subtitle;
        readonly Label m_RoleNote;
        readonly Button m_Pin;
        readonly VisualElement m_Content;

        /// <summary>The whole frame, to host (a <see cref="HudPanel"/>) and style.</summary>
        public VisualElement Root { get; }

        /// <summary>The header's row of tools, before the pin and close: back and forward, a filter.</summary>
        public VisualElement Tools { get; }

        /// <summary>The line under the header (the selected card's trail); empty and hidden unless used.</summary>
        public VisualElement Under { get; }

        /// <summary>Where the panel's content goes: inside the scroll view, or the frame's own box without one.</summary>
        public VisualElement Body { get; }

        /// <summary>The scroll view round <see cref="Body"/>, or null when the frame was made without one.</summary>
        public ScrollView Scroll { get; }

        /// <summary>The tabs set by <see cref="SetTabs{T}"/>, or null.</summary>
        public TabView Tabs { get; private set; }

        public bool IsOpen { get; private set; }

        public bool IsPinned => HudLayout.IsPinned(Id);

        /// <summary>Raised when it closes, by its button, Esc or another panel taking the slot.</summary>
        public event Action Closed;

        /// <summary>
        /// A frame for the panel <paramref name="id"/> in <paramref name="slot"/>,
        /// hidden until <see cref="Open"/>. <paramref name="englishTitle"/> is
        /// translated (and again on a language change); a panel whose title
        /// changes sets it with <see cref="SetTitle"/>.
        /// </summary>
        public PanelFrame(string id, HudSlot slot, IconKind icon, [Localised] string englishTitle = null, bool pinnable = true, bool scroll = true)
        {
            Id = id ?? throw new ArgumentNullException(nameof(id));
            Slot = slot;
            Root = Ui.Box("os-panel", "os-frame", "os-col", "os-hidden");
            HudLayout.Place(Root, slot);

            var header = Ui.Box("os-row", "os-frame-header");
            var picture = Ui.Box("os-frame-picture");
            m_Icon = new Icon(icon).Classes("os-frame-icon");
            picture.Add(m_Icon);
            m_Image = new Image { scaleMode = ScaleMode.ScaleAndCrop };
            m_Image.AddToClassList("os-frame-image");
            m_Image.SetShown(false);
            picture.Add(m_Image);
            header.Add(picture);

            var titles = Ui.Box("os-col", "os-grow", "os-frame-titles");
            m_Title = englishTitle != null ? Ui.Text(englishTitle, "os-frame-title") : Ui.Raw(string.Empty, "os-frame-title");
            m_Subtitle = Ui.Raw(string.Empty, "os-note", "os-frame-subtitle");
            m_Subtitle.SetShown(false);
            titles.Add(m_Title);
            titles.Add(m_Subtitle);
            header.Add(titles);

            Tools = Ui.Box("os-row", "os-frame-tools");
            header.Add(Tools);
            if (pinnable)
            {
                m_Pin = Ui.IconButton(IconKind.Bookmark, "Pin: keep it open while playing", TogglePin, "os-frame-button", "os-frame-pin");
                header.Add(m_Pin);
            }

            header.Add(Ui.IconButton(IconKind.Close, "Close", Close, "os-frame-button", "os-frame-close"));
            Root.Add(header);

            Under = Ui.Box("os-row", "os-frame-under", "os-wrap-items");
            Under.SetShown(false);
            Root.Add(Under);

            m_RoleNote = Ui.Raw(string.Empty, "os-dim", "os-wrap", "os-frame-role");
            m_RoleNote.SetShown(false);
            Root.Add(m_RoleNote);

            if (scroll)
            {
                Scroll = new ScrollView(ScrollViewMode.Vertical);
                Scroll.AddToClassList("os-grow");
                Scroll.AddToClassList("os-frame-scroll");
                Root.Add(Scroll);
                Body = Scroll.contentContainer;
            }
            else
            {
                Body = Ui.Box("os-col", "os-grow", "os-frame-body");
                Root.Add(Body);
            }

            m_Content = Body;
            HudLayout.Changed += ShowPin;
            ShowPin();
        }

        /// <summary>The title (already translated), a pictogram, and the line under it (hidden when empty).</summary>
        public void SetTitle(IconKind icon, string title, string subtitle = null)
        {
            m_Icon.Kind = icon;
            m_Title.text = title ?? string.Empty;
            m_Subtitle.text = subtitle ?? string.Empty;
            m_Subtitle.SetShown(!string.IsNullOrEmpty(subtitle));
        }

        /// <summary>
        /// A rendered picture of the thing in place of the pictogram (the
        /// thumbnail service's, issue #466); null goes back to the pictogram.
        /// </summary>
        public void SetPicture(Texture texture)
        {
            m_Image.image = texture;
            m_Image.SetShown(texture != null);
            m_Icon.SetShown(texture == null);
        }

        /// <summary>
        /// The co-op line for the panel of tool or panel <paramref name="toolId"/>
        /// (<see cref="Core.Politics.CoopRoles.GrantsOfTool"/>): shown when its
        /// decisions are another role's, hidden otherwise and outside co-op.
        /// Null hides it.
        /// </summary>
        public void SetRoleNote(string toolId)
        {
            string note = toolId == null ? null
                : Core.Politics.CoopRoles.PanelNote(Core.Politics.GovernanceSession.Local, Core.Politics.GovernanceSession.LocalPlayer, toolId);
            m_RoleNote.text = note ?? string.Empty;
            m_RoleNote.SetShown(!string.IsNullOrEmpty(note));
        }

        /// <summary>
        /// Puts tabs in the body (<see cref="Ui.TabView{T}"/>: the open tab's
        /// page built by <paramref name="fill"/>), replacing what was there.
        /// </summary>
        public TabView SetTabs<T>([Localised] IReadOnlyList<(T value, string english)> tabs, T selected, Action<T, VisualElement> fill, Action<T> opened = null)
        {
            m_Content.Clear();
            Tabs = Ui.TabView(tabs, selected, fill, opened);
            m_Content.Add(Tabs);
            return Tabs;
        }

        /// <summary>Removes the tabs (and everything else in the body).</summary>
        public void ClearBody()
        {
            m_Content.Clear();
            Tabs = null;
        }

        /// <summary>Shows the frame in its slot: what held the slot closes, or steps aside while pinned.</summary>
        public void Open()
        {
            Root.SetShown(true);
            bool was = IsOpen;
            IsOpen = true;
            HudLayout.Open(Slot, Id, Close, shown => Root.SetShown(shown));
            if (!was) UiSounds.Play("ui.open");
        }

        /// <summary>Hides the frame and gives its slot back.</summary>
        public void Close()
        {
            if (!IsOpen)
            {
                Root.SetShown(false);
                return;
            }

            IsOpen = false;
            Root.SetShown(false);
            HudLayout.Closed(Id);
            UiSounds.Play("ui.close");
            Closed?.Invoke();
        }

        /// <summary>Stops listening to the layout (the owner is destroyed).</summary>
        public void Dispose() => HudLayout.Changed -= ShowPin;

        void TogglePin() => HudLayout.SetPinned(Id, !IsPinned);

        void ShowPin() => m_Pin?.EnableInClassList("os-on", IsPinned);
    }
}
