using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Setup;
using OpenSkylines.Presentation.Cameras;
using OpenSkylines.Presentation.Tools;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// What an extra section of the lane editor is given each time the panel is
    /// redrawn (see <see cref="LaneEditorHud.RegisterSection"/>).
    /// </summary>
    public sealed class LaneEditorContext
    {
        /// <summary>The road being edited (the road tool's chosen road). Read it; change it only through <see cref="Edit"/>.</summary>
        public CrossSection Section;

        /// <summary>Index of the strip selected in the lane strip, left to right; -1 when none is.</summary>
        public int Selected;

        /// <summary>
        /// Changes the road: the result is tidied and checked, and becomes the
        /// chosen road only when valid (the panel says so otherwise).
        /// </summary>
        public Action<Func<CrossSection, CrossSection>> Edit;

        /// <summary>Selects a strip (-1: none) and redraws the panel.</summary>
        public Action<int> Select;
    }

    /// <summary>A block of the lane editor added by another system, under the selected strip's rows.</summary>
    public sealed class LaneEditorSection
    {
        public string Id;

        /// <summary>Lower first.</summary>
        public int Order;

        /// <summary>Builds the block; null shows nothing this time.</summary>
        public Func<LaneEditorContext, VisualElement> Build;
    }

    /// <summary>
    /// A road's strips side by side, left to right looking the way it was drawn,
    /// each as wide as it is (relative to the others), with its pictogram, its
    /// direction and its width. Used by the lane editor; any panel that shows a
    /// road's lanes (a junction's arms, for example) can use it too.
    /// </summary>
    public static class LaneStrip
    {
        /// <summary>
        /// The strip of <paramref name="section"/>. <paramref name="selected"/> is lit;
        /// <paramref name="clicked"/> gets the index of a strip clicked (null: not clickable).
        /// </summary>
        public static VisualElement Build(CrossSection section, int selected, Action<int> clicked)
        {
            var strip = Ui.Box("os-row", "os-lane-strip");
            for (int i = 0; i < section.Lanes.Count; i++)
            {
                LaneSpec lane = section.Lanes[i];
                int index = i;
                var cell = new Button(clicked == null ? null : () => clicked(index));
                cell.AddToClassList("os-lane-cell");
                cell.AddToClassList("os-lane-" + LaneStripChoices.Look(lane.Type).ToString().ToLowerInvariant());
                cell.style.flexGrow = Mathf.Max(0.1f, lane.Width);
                cell.Add(new Icon(LaneStripChoices.Icon(lane.Type)));
                if (LaneStripChoices.Directed(lane.Type))
                {
                    cell.Add(new Icon(LaneStripChoices.DirectionIcon(lane.Direction)).Classes("os-lane-arrow"));
                }

                cell.Add(Ui.Raw(DisplayUnits.StripWidth(lane.Width), "os-lane-width"));
                Ui.LocaliseTooltip(cell, LaneStripChoices.Name(lane.Type));
                cell.SetSelected(i == selected);
                cell.pickingMode = clicked == null ? PickingMode.Ignore : PickingMode.Position;
                strip.Add(cell);
            }

            return strip;
        }
    }

    /// <summary>
    /// The lane editor (issue #159): the chosen road's strips as a lane strip
    /// with pictograms; click one to retype it, turn it round, widen or narrow
    /// it, repave it, mark its turns, move it, add a strip beside it or remove
    /// it. It edits the road tool's chosen road (<see cref="RoadTool.Section"/>),
    /// as the rest of the roads menu does: new roads are built with it, and the
    /// upgrade tool (U) rebuilds a built road with it through
    /// <c>SetCrossSectionCommand</c>, so permissions, costs and phased roadworks
    /// apply as for any rebuild. The pick button (or Ctrl+click with the upgrade
    /// tool) takes a built road's lanes to start from.
    ///
    /// Opened from the roads menu; shown while the road tool draws or upgrades.
    /// Other systems add blocks under the selected strip's rows with
    /// <see cref="RegisterSection"/>, and <see cref="LaneStrip"/> draws a road's
    /// lanes anywhere else.
    /// </summary>
    public sealed class LaneEditorHud : MonoBehaviour
    {
        static readonly List<LaneEditorSection> s_Sections = new List<LaneEditorSection>();
        static bool s_SectionsChanged;

        /// <summary>Whether the player has the lane editor open (it shows while the road tool draws or upgrades).</summary>
        public static bool Open { get; set; }

        /// <summary>Adds or replaces (same id) a block of the lane editor.</summary>
        public static void RegisterSection(LaneEditorSection section)
        {
            s_Sections.RemoveAll(s => s.Id == section.Id);
            s_Sections.Add(section);
            s_Sections.Sort((a, b) => a.Order.CompareTo(b.Order));
            s_SectionsChanged = true;
        }

        /// <summary>Removes a block of the lane editor.</summary>
        public static void UnregisterSection(string id)
        {
            if (s_Sections.RemoveAll(s => s.Id == id) > 0) s_SectionsChanged = true;
        }

        /// <summary>The roads menu's button that opens and closes the lane editor.</summary>
        public static void RegisterOptions(RoadTool road)
        {
            HudRegistry.Register(new HudMenuOption
            {
                Id = "road.lanes", Group = "Roads", Row = "street", Order = 399,
                Name = "Lane editor: add, remove and change single lanes of the chosen road", LucideIcon = "rows-3",
                IsSelected = () => Open,
                Select = () =>
                {
                    Open = !Open;
                    if (Open && road != null && !Shows(road.CurrentMode)) road.SetMode(RoadTool.Mode.StraightRoad);
                },
            });
        }

        /// <summary>The road tool's modes the editor shows in: drawing and upgrading roads.</summary>
        static bool Shows(RoadTool.Mode mode) =>
            mode == RoadTool.Mode.StraightRoad || mode == RoadTool.Mode.CurvedRoad || mode == RoadTool.Mode.Upgrade || mode == RoadTool.Mode.Grid;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Sections.Clear();
            s_SectionsChanged = false;
            Open = false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            InstallInActiveScene();
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => InstallInActiveScene();

        static void InstallInActiveScene()
        {
            if (FindAnyObjectByType<RtsCameraController>() == null || FindAnyObjectByType<LaneEditorHud>() != null)
            {
                return;
            }

            new GameObject("Lane Editor UI").AddComponent<LaneEditorHud>();
        }

        VisualElement m_Root;
        VisualElement m_Body;
        RoadTool m_Tool;
        CrossSection m_Shown;
        bool m_ShownPicking;
        RoadTool.Mode m_ShownMode;
        int m_Selected = -1;
        bool m_Dirty = true;

        /// <summary>Why the last change was refused, in English; null when it was not.</summary>
        string m_Refusal;

        void Start()
        {
            m_Tool = FindAnyObjectByType<RoadTool>();
            m_Root = Ui.Box("os-panel", "os-lane-editor", "os-col", "os-hidden");
            m_Body = Ui.Box("os-col");
            m_Root.Add(m_Body);
            HudRegistry.Register(new HudPanel { Id = "lanes", Root = m_Root });
            RoadTool.LanesPicked += OnLanesPicked;
            Translations.Changed += MarkDirty;
        }

        void OnDestroy()
        {
            RoadTool.LanesPicked -= OnLanesPicked;
            Translations.Changed -= MarkDirty;
        }

        void MarkDirty() => m_Dirty = true;

        void OnLanesPicked()
        {
            Open = true;
            m_Selected = -1;
            m_Refusal = null;
            m_Dirty = true;
        }

        void Update()
        {
            if (m_Root == null)
            {
                return;
            }

            if (m_Tool == null)
            {
                m_Tool = FindAnyObjectByType<RoadTool>();
            }

            bool shown = Open && m_Tool != null && Shows(m_Tool.CurrentMode);
            m_Root.SetShown(shown);
            if (!shown)
            {
                return;
            }

            CrossSection section = RoadTool.Section;
            if (m_Dirty || s_SectionsChanged || !ReferenceEquals(section, m_Shown) ||
                m_ShownPicking != RoadTool.PickingLanes || m_ShownMode != m_Tool.CurrentMode)
            {
                Refresh(section);
            }
        }

        void Refresh(CrossSection section)
        {
            m_Dirty = false;
            s_SectionsChanged = false;
            m_Shown = section;
            m_ShownPicking = RoadTool.PickingLanes;
            m_ShownMode = m_Tool.CurrentMode;
            if (m_Selected >= section.Lanes.Count)
            {
                m_Selected = section.Lanes.Count - 1;
            }

            m_Body.Clear();
            m_Body.Add(Header(section));
            m_Body.Add(LaneStrip.Build(section, m_Selected, i =>
            {
                m_Selected = i == m_Selected ? -1 : i;
                m_Refusal = null;
                m_Dirty = true;
            }));

            if (m_Selected < 0)
            {
                m_Body.Add(Ui.Text("Left to right, looking the way the road is drawn. Click a strip to change it.", "os-note"));
            }
            else
            {
                LaneRows(section, m_Selected);
            }

            var context = new LaneEditorContext
            {
                Section = section,
                Selected = m_Selected,
                Edit = change => Edit(change),
                Select = i =>
                {
                    m_Selected = i;
                    m_Dirty = true;
                },
            };
            foreach (LaneEditorSection extra in s_Sections.ToArray())
            {
                VisualElement block = extra.Build?.Invoke(context);
                if (block != null)
                {
                    m_Body.Add(block);
                }
            }

            if (m_Refusal != null)
            {
                m_Body.Add(Ui.Raw(Translations.T(m_Refusal), "os-note", "os-lane-refusal"));
            }

            m_Body.Add(Ui.Text("New roads get these lanes. The upgrade tool (U) rebuilds a road with them, priced and phased like any rebuild.", "os-note"));
        }

        VisualElement Header(CrossSection section)
        {
            var header = Ui.Box("os-row", "os-lane-header");
            header.Add(new Icon("rows-3").Classes("os-lead"));
            string name = !string.IsNullOrEmpty(section.Name) ? Translations.T(section.Name) : Translations.T("Custom road");
            header.Add(Ui.Raw(Translations.T("{0}, {1} wide", name, DisplayUnits.StripWidth(section.TotalWidth)), "os-lane-title"));
            header.Add(Ui.Box("os-grow"));

            header.Add(LaneButton("crosshair", Translations.Mark("Take a built road's lanes: click it next (or Ctrl+click it with the upgrade tool)"),
                RoadTool.PickingLanes, true, () =>
                {
                    bool picking = !RoadTool.PickingLanes;
                    if (m_Tool.CurrentMode != RoadTool.Mode.Upgrade) m_Tool.SetMode(RoadTool.Mode.Upgrade);
                    RoadTool.PickingLanes = picking;
                }));

            Button upgrade = Ui.IconButton(IconKind.RoadUpgrade, "Rebuild built roads with these lanes: the upgrade tool (U)", () =>
            {
                RoadTool.PickingLanes = false;
                m_Tool.SetMode(RoadTool.Mode.Upgrade);
            });
            upgrade.SetSelected(m_Tool.CurrentMode == RoadTool.Mode.Upgrade && !RoadTool.PickingLanes);
            header.Add(upgrade);

            CrossSection preset = string.IsNullOrEmpty(section.Id) ? null : RoadPresets.Get(section.Id, GameSetup.Current.TrafficSides);
            header.Add(LaneButton("undo-2", Translations.Mark("Back to the preset, as it comes"), false, preset != null, () =>
            {
                m_Selected = -1;
                Edit(_ => preset);
            }));
            header.Add(Ui.IconButton(IconKind.Close, "Close", () =>
            {
                Open = false;
                RoadTool.PickingLanes = false;
            }));
            return header;
        }

        /// <summary>The rows that change the selected strip.</summary>
        void LaneRows(CrossSection section, int at)
        {
            LaneSpec lane = section.Lanes[at];

            // What it is.
            var types = Ui.Box("os-row", "os-lane-row");
            foreach (LaneType type in LaneStripChoices.Palette)
            {
                types.Add(LaneButton(LaneStripChoices.Icon(type), LaneStripChoices.Name(type), lane.Type == type, true,
                    () => Edit(s => s.SetLaneType(at, type))));
            }

            m_Body.Add(types);

            // Which way it runs, and its width.
            var shape = Ui.Box("os-row", "os-lane-row");
            IReadOnlyList<LaneDirection> directions = LaneStripChoices.Directions(lane.Type);
            if (directions.Count > 1)
            {
                foreach (LaneDirection direction in directions)
                {
                    shape.Add(LaneButton(LaneStripChoices.DirectionIcon(direction), LaneStripChoices.DirectionName(direction),
                        lane.Direction == direction, true, () => Edit(s => s.SetDirection(at, direction))));
                }

                shape.Add(Ui.Box("os-lane-gap"));
            }

            float narrower = LaneStripChoices.StepWidth(lane.Type, lane.Width, false);
            float wider = LaneStripChoices.StepWidth(lane.Type, lane.Width, true);
            Button less = Ui.IconButton(IconKind.Minus, "Narrower", () => Edit(s => s.SetWidth(at, narrower)));
            less.SetEnabled(narrower < lane.Width - 1e-3f);
            shape.Add(less);
            shape.Add(Ui.Raw(DisplayUnits.StripWidth(lane.Width), "os-lane-value"));
            Button more = Ui.IconButton(IconKind.Plus, "Wider", () => Edit(s => s.SetWidth(at, wider)));
            more.SetEnabled(wider > lane.Width + 1e-3f);
            shape.Add(more);
            m_Body.Add(shape);

            // What it is paved with.
            var surfaces = Ui.Box("os-row", "os-lane-row");
            foreach (Surface surface in LaneStripChoices.Surfaces(lane.Type))
            {
                surfaces.Add(LaneButton(LaneStripChoices.SurfaceIcon(surface), LaneStripChoices.SurfaceName(surface),
                    lane.Surface == surface, true, () => Edit(s => s.SetSurface(at, surface))));
            }

            m_Body.Add(surfaces);

            // Turn markings, for lanes vehicles drive along.
            if (LaneStripChoices.HasTurns(lane.Type))
            {
                var turns = Ui.Box("os-row", "os-lane-row");
                turns.Add(LaneButton(LaneStripChoices.TurnIcon(TurnMask.None), LaneStripChoices.TurnName(TurnMask.None),
                    lane.Turns == TurnMask.None, true, () => Edit(s => s.SetTurns(at, TurnMask.None))));
                foreach (TurnMask turn in LaneStripChoices.Turns)
                {
                    turns.Add(LaneButton(LaneStripChoices.TurnIcon(turn), LaneStripChoices.TurnName(turn),
                        (lane.Turns & turn) != 0, true, () => Edit(s => s.ToggleTurn(at, turn))));
                }

                m_Body.Add(turns);
            }

            // Where it is: move it, add a strip beside it, remove it.
            int count = section.Lanes.Count;
            var arrange = Ui.Box("os-row", "os-lane-row");
            arrange.Add(LaneButton("chevron-left", Translations.Mark("Move it left"), false, at > 0,
                () => Edit(s => s.MoveLane(at, -1), at - 1)));
            arrange.Add(LaneButton("chevron-right", Translations.Mark("Move it right"), false, at < count - 1,
                () => Edit(s => s.MoveLane(at, 1), at + 1)));
            arrange.Add(Ui.Box("os-lane-gap"));
            LaneType like = LaneStripChoices.Offered(lane.Type) ? lane.Type : LaneType.Driving;
            arrange.Add(LaneButton("arrow-down-left", Translations.Mark("Add a strip like it on its left"), false, true,
                () => Edit(s => s.InsertLane(at, like), at)));
            arrange.Add(LaneButton("arrow-up-right", Translations.Mark("Add a strip like it on its right"), false, true,
                () => Edit(s => s.InsertLane(at + 1, like), at + 1)));
            arrange.Add(Ui.Box("os-lane-gap"));
            arrange.Add(LaneButton("trash-2", Translations.Mark("Remove it"), false, count > 1,
                () => Edit(s => s.RemoveLane(at), Math.Min(at, count - 2))));
            m_Body.Add(arrange);
        }

        /// <summary>
        /// Applies a change to the chosen road: tidied (wires and lines that no
        /// longer fit), and taken only when the road stays valid.
        /// </summary>
        void Edit(Func<CrossSection, CrossSection> change, int select = int.MinValue)
        {
            CrossSection next = change(RoadTool.Section)?.Tidy();
            m_Dirty = true;
            if (next == null || next.Validate().Count > 0)
            {
                m_Refusal = Translations.Mark("That change would leave the road unusable, so it was not made.");
                return;
            }

            m_Refusal = null;
            RoadTool.Section = next;
            if (select != int.MinValue)
            {
                m_Selected = select;
            }
        }

        static Button LaneButton(string icon, [Localised] string name, bool selected, bool enabled, Action clicked)
        {
            var button = new Button(clicked);
            button.AddToClassList("os-icon-button");
            button.Add(new Icon(icon));
            Ui.LocaliseTooltip(button, name);
            button.SetSelected(selected);
            button.SetEnabled(enabled);
            return button;
        }
    }
}
