using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The sorting orders of the game's UI documents, lowest drawn first
    /// (issue #454): the HUD, the windows that have a document of their own
    /// (statistics, budget and economy), then the modal layer, so the pause
    /// menu and its backdrop are always over every panel; multiplayer
    /// notices and the console stay above even that.
    /// </summary>
    public static class HudLayers
    {
        public const int Hud = 0;
        public const int Windows = 1;
        public const int Camera = 10;
        public const int Modal = 80;
        public const int Notices = 90;
        public const int Console = 100;
    }

    /// <summary>
    /// The HUD layout (issue #454; docs/UI.md, "Slots"): the screen's regions
    /// as named <see cref="HudSlot"/>s, each showing one thing at a time. A
    /// panel asks for its slot when it opens (<see cref="Open"/>) and says
    /// when it closes (<see cref="Closed"/>); what held the slot closes, or
    /// steps aside while pinned (<see cref="HudSlotBook"/>).
    /// <see cref="Place"/> positions an element in a slot through
    /// <c>.os-slot-*</c> in Common.uss instead of its own anchor. Esc closes
    /// the newest frame before it reaches the pause menu
    /// (<see cref="CloseNewest"/>, called by the HUD). The pause menu lives in
    /// the modal layer (<see cref="ModalRoot"/>), a document over all others.
    /// </summary>
    public static class HudLayout
    {
        static HudSlotBook s_Book = new HudSlotBook();
        static VisualElement s_Modal;

        /// <summary>Who holds the slots now.</summary>
        public static HudSlotBook Book => s_Book;

        /// <summary>Raised when a slot's occupant changes or a pin is set.</summary>
        public static event Action Changed
        {
            add => s_Book.Changed += value;
            remove => s_Book.Changed -= value;
        }

        /// <summary>The USS class that puts an element in a slot: os-slot-selected, os-slot-manage...</summary>
        public static string ClassOf(HudSlot slot) => "os-slot-" + slot.ToString().ToLowerInvariant();

        /// <summary>Positions <paramref name="element"/> in a slot (its USS class; any earlier slot's is removed).</summary>
        public static void Place(VisualElement element, HudSlot slot)
        {
            if (element == null) return;
            foreach (HudSlot s in (HudSlot[])Enum.GetValues(typeof(HudSlot)))
            {
                element.EnableInClassList(ClassOf(s), s == slot);
            }

            element.AddToClassList("os-slot");
        }

        /// <summary>
        /// A panel shows <paramref name="id"/> in <paramref name="slot"/>:
        /// <paramref name="close"/> is how the layout closes it (when
        /// something else takes the slot, or Esc); <paramref name="setShown"/>,
        /// when given, lets a pinned panel step aside and come back.
        /// </summary>
        public static void Open(HudSlot slot, string id, Action close, Action<bool> setShown = null) => s_Book.Open(slot, id, close, setShown);

        /// <summary>A panel closed itself.</summary>
        public static void Closed(string id) => s_Book.Closed(id);

        public static string Occupant(HudSlot slot) => s_Book.Occupant(slot);

        public static bool IsPinned(string id) => s_Book.IsPinned(id);

        public static void SetPinned(string id, bool pinned) => s_Book.SetPinned(id, pinned);

        /// <summary>Esc: closes the newest unpinned frame; false when none is open.</summary>
        public static bool CloseNewest() => s_Book.CloseNewest();

        /// <summary>Closes the slot's occupant unless pinned.</summary>
        public static bool CloseUnpinned(HudSlot slot) => s_Book.CloseUnpinned(slot);

        /// <summary>
        /// The modal layer: a UI document drawn over every other panel
        /// (<see cref="HudLayers.Modal"/>), made on first use and gone with its
        /// scene. The pause menu and its pages go here, so no window's document
        /// covers its backdrop.
        ///
        /// Its GameObject has no parent on purpose (issue #597): a UIDocument
        /// under another one is nested in that document's root, where its
        /// sorting order counts only among that root's children and it shares
        /// the root's height with its siblings (the dialog sat low, behind the
        /// toolbar).
        /// </summary>
        public static VisualElement ModalRoot()
        {
            if (s_Modal != null && s_Modal.panel != null) return s_Modal;
            var go = new GameObject("Modal layer");
            s_Modal = Ui.CreateDocument(go, HudLayers.Modal);
            s_Modal.AddToClassList("os-fill"); // the whole screen, so a backdrop centres on it
            Tooltips.Enable(s_Modal);
            return s_Modal;
        }

        /// <summary>Whether a screen position (origin bottom left) is over something in the modal layer: tools leave such clicks alone.</summary>
        public static bool IsPointerOverModal(Vector2 screen) => s_Modal != null && Ui.IsPointerOver(s_Modal, screen);

        // A new scene: the panels that held the slots are gone (the pins are kept, by name).
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnSceneLoaded;
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += OnSceneLoaded;
        }

        static void OnSceneLoaded(UnityEngine.SceneManagement.Scene scene, UnityEngine.SceneManagement.LoadSceneMode mode)
        {
            if (mode == UnityEngine.SceneManagement.LoadSceneMode.Single) s_Book.Clear();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Book = new HudSlotBook();
            s_Modal = null;
        }
    }
}
