using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Presentation.Tools;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The box above the toolbar while the level tool is on (issue #699): the
    /// height to take the ground to, typed in the player's units. What is
    /// typed counts as it is typed; text that is not a number sets none.
    /// </summary>
    public sealed class LevelHeightBox
    {
        readonly TerraformTool m_Tool;
        readonly TextField m_Field;
        readonly Label m_Symbol;
        UnitSystem m_Units;
        bool m_Shown;

        public VisualElement Root { get; }

        public LevelHeightBox(TerraformTool tool)
        {
            m_Tool = tool;
            Root = Ui.Box("os-panel", "os-row", "os-level-height", "os-hidden");
            Root.Add(Ui.Text("Level the ground to", "os-lead-sm"));
            m_Field = new TextField { maxLength = 9 };
            m_Field.AddToClassList("os-level-field");
            m_Field.RegisterValueChangedCallback(e => Read(e.newValue));
            m_Field.RegisterCallback<KeyDownEvent>(e =>
            {
                // Done typing: the keys go back to the game.
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter || e.keyCode == KeyCode.Escape) m_Field.Blur();
            }, TrickleDown.TrickleDown);
            Root.Add(m_Field);
            m_Symbol = Ui.Raw(string.Empty);
            Root.Add(m_Symbol);
            ShowValue();
        }

        void Read(string text)
        {
            bool read = DisplayUnits.TryParseHeight(text, out double metres) && metres >= -1000 && metres <= 10000;
            m_Tool.LevelHeight = read ? (float)metres : (float?)null;
            m_Field.EnableInClassList("os-econ-bad", !read && !string.IsNullOrWhiteSpace(text));
        }

        void ShowValue()
        {
            m_Units = DisplayUnits.System;
            m_Symbol.text = DisplayUnits.HeightSymbol();
            m_Field.SetValueWithoutNotify(m_Tool.LevelHeight is float h ? DisplayUnits.HeightEntry(h) : string.Empty);
        }

        /// <summary>Shown while the level tool is on; called every frame.</summary>
        public void Refresh()
        {
            bool shown = m_Tool != null && m_Tool.IsActive && m_Tool.Mode == TerraformTool.GroundMode.Level;
            if (m_Units != DisplayUnits.System) ShowValue();
            if (shown == m_Shown) return;
            m_Shown = shown;
            Root.SetShown(shown);
            if (!shown && m_Field.focusController?.focusedElement != null) m_Field.Blur();
        }
    }
}
