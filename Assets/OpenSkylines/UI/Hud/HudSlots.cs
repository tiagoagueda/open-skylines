using System;
using System.Collections.Generic;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The regions of the screen the HUD layout owns (issue #454; the HUD
    /// design's "The screen"): each shows one thing at a time.
    /// </summary>
    public enum HudSlot
    {
        /// <summary>The bar along the top: city, money, people, clock.</summary>
        Status,

        /// <summary>Left, under the status bar: the card of what was clicked.</summary>
        Selected,

        /// <summary>Right, under the status bar: one manager panel (statistics, notifications, finances...).</summary>
        Manage,

        /// <summary>Bottom right: the map mode's legend.</summary>
        Lens,

        /// <summary>Along the bottom: the build dock.</summary>
        Dock,

        /// <summary>Top centre, under the status bar: short notices.</summary>
        Toasts,

        /// <summary>Bottom left: the tutorial or the objectives.</summary>
        Tutorial,

        /// <summary>Over everything, with a backdrop: the pause menu and dialogs.</summary>
        Modal,
    }

    /// <summary>
    /// Who holds each <see cref="HudSlot"/> (issue #454), Unity-free so it is
    /// tested in .NET (<c>HudSlotsTests</c>); <see cref="HudLayout"/> keeps the
    /// game's one. Opening something in a held slot closes what was there,
    /// unless that is pinned (issue #455): a pinned panel is set aside
    /// (hidden, still open) and comes back when the newcomer closes. Esc
    /// closes the newest unpinned frame first (<see cref="CloseNewest"/>).
    /// </summary>
    public sealed class HudSlotBook
    {
        sealed class Entry
        {
            public string Id;
            public HudSlot Slot;
            public Action Close;
            public Action<bool> SetShown;
            public bool Pinned;
            public long Opened;
        }

        readonly Dictionary<HudSlot, Entry> m_Shown = new Dictionary<HudSlot, Entry>();
        readonly Dictionary<HudSlot, Entry> m_Aside = new Dictionary<HudSlot, Entry>();
        readonly HashSet<string> m_Pinned = new HashSet<string>();
        long m_Clock;

        /// <summary>Raised when what a slot shows changes (opened, closed, pinned, set aside).</summary>
        public event Action Changed;

        /// <summary>The id of what a slot shows, or null.</summary>
        public string Occupant(HudSlot slot) => m_Shown.TryGetValue(slot, out Entry e) ? e.Id : null;

        /// <summary>The id of the pinned panel set aside in a slot, or null.</summary>
        public string SetAside(HudSlot slot) => m_Aside.TryGetValue(slot, out Entry e) ? e.Id : null;

        /// <summary>Whether the panel is pinned (kept while others come and go).</summary>
        public bool IsPinned(string id) => id != null && m_Pinned.Contains(id);

        /// <summary>Whether the panel is shown in its slot now.</summary>
        public bool IsShown(string id)
        {
            foreach (Entry e in m_Shown.Values)
            {
                if (e.Id == id) return true;
            }

            return false;
        }

        /// <summary>
        /// The owner shows <paramref name="id"/> in <paramref name="slot"/>.
        /// What held the slot is closed (<paramref name="close"/> of its own
        /// owner) or, pinned and able to hide (<paramref name="setShown"/>),
        /// set aside. Opening what is already shown changes nothing; opening
        /// the panel set aside brings it back.
        /// </summary>
        public void Open(HudSlot slot, string id, Action close, Action<bool> setShown = null)
        {
            if (id == null) throw new ArgumentNullException(nameof(id));
            Forget(id, exceptIn: slot);
            if (m_Shown.TryGetValue(slot, out Entry held) && held.Id == id)
            {
                held.Close = close ?? held.Close;
                held.SetShown = setShown ?? held.SetShown;
                return;
            }

            if (m_Aside.TryGetValue(slot, out Entry aside) && aside.Id == id) m_Aside.Remove(slot);
            var entry = new Entry { Id = id, Slot = slot, Close = close, SetShown = setShown, Pinned = m_Pinned.Contains(id), Opened = ++m_Clock };
            m_Shown[slot] = entry;
            if (held != null)
            {
                if (held.Pinned && held.SetShown != null)
                {
                    // A pinned panel steps aside; one set aside before it closes for good.
                    if (m_Aside.TryGetValue(slot, out Entry older)) { m_Aside.Remove(slot); older.Close?.Invoke(); }
                    m_Aside[slot] = held;
                    held.SetShown(false);
                }
                else
                {
                    held.Close?.Invoke();
                }
            }

            Changed?.Invoke();
        }

        /// <summary>
        /// The owner closed <paramref name="id"/> (its close button, its
        /// toolbar button, or the close this book asked for). A pinned panel
        /// set aside in that slot comes back.
        /// </summary>
        public void Closed(string id)
        {
            if (id == null) return;
            foreach (KeyValuePair<HudSlot, Entry> pair in new List<KeyValuePair<HudSlot, Entry>>(m_Aside))
            {
                if (pair.Value.Id == id)
                {
                    m_Aside.Remove(pair.Key);
                    Changed?.Invoke();
                    return;
                }
            }

            foreach (KeyValuePair<HudSlot, Entry> pair in new List<KeyValuePair<HudSlot, Entry>>(m_Shown))
            {
                if (pair.Value.Id != id) continue;
                m_Shown.Remove(pair.Key);
                if (m_Aside.TryGetValue(pair.Key, out Entry back))
                {
                    m_Aside.Remove(pair.Key);
                    back.Opened = ++m_Clock;
                    m_Shown[pair.Key] = back;
                    back.SetShown?.Invoke(true);
                }

                Changed?.Invoke();
                return;
            }
        }

        /// <summary>Pins or unpins a panel; remembered by id, so a panel pinned once stays pinned when it opens again.</summary>
        public void SetPinned(string id, bool pinned)
        {
            if (id == null) return;
            if (pinned) m_Pinned.Add(id);
            else m_Pinned.Remove(id);
            foreach (Entry e in m_Shown.Values)
            {
                if (e.Id == id) e.Pinned = pinned;
            }

            foreach (Entry e in m_Aside.Values)
            {
                if (e.Id == id) e.Pinned = pinned;
            }

            Changed?.Invoke();
        }

        /// <summary>
        /// Esc: closes the newest frame shown that has a close and is not
        /// pinned (the modal slot is the pause menu's own and is left alone).
        /// False when there is none, so Esc goes on to the pause menu.
        /// </summary>
        public bool CloseNewest()
        {
            Entry newest = null;
            foreach (Entry e in m_Shown.Values)
            {
                if (e.Slot == HudSlot.Modal || e.Close == null || e.Pinned) continue;
                if (newest == null || e.Opened > newest.Opened) newest = e;
            }

            if (newest == null) return false;
            m_Shown.Remove(newest.Slot);
            Action close = newest.Close;
            if (m_Aside.TryGetValue(newest.Slot, out Entry back))
            {
                m_Aside.Remove(newest.Slot);
                back.Opened = ++m_Clock;
                m_Shown[newest.Slot] = back;
                back.SetShown?.Invoke(true);
            }

            close();
            Changed?.Invoke();
            return true;
        }

        /// <summary>Closes what a slot shows unless it is pinned (a click on nothing closes the selected card); true when it closed something.</summary>
        public bool CloseUnpinned(HudSlot slot)
        {
            if (!m_Shown.TryGetValue(slot, out Entry e) || e.Pinned || e.Close == null) return false;
            Closed(e.Id);
            e.Close();
            return true;
        }

        /// <summary>Forgets every slot without closing anything (a city ends).</summary>
        public void Clear()
        {
            m_Shown.Clear();
            m_Aside.Clear();
            Changed?.Invoke();
        }

        // A panel moved to another slot leaves its old one.
        void Forget(string id, HudSlot exceptIn)
        {
            foreach (KeyValuePair<HudSlot, Entry> pair in new List<KeyValuePair<HudSlot, Entry>>(m_Shown))
            {
                if (pair.Key != exceptIn && pair.Value.Id == id) m_Shown.Remove(pair.Key);
            }

            foreach (KeyValuePair<HudSlot, Entry> pair in new List<KeyValuePair<HudSlot, Entry>>(m_Aside))
            {
                if (pair.Key != exceptIn && pair.Value.Id == id) m_Aside.Remove(pair.Key);
            }
        }
    }
}
