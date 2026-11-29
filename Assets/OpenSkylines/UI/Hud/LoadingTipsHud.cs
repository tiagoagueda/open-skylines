using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Cameras;
using OpenSkylines.Scripting;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The loading tips on screen (issue #646, <see cref="LoadingTips"/>): a
    /// line that changes while a real place's map is built, and a card at the
    /// bottom of a new game's city as it opens, which goes by itself once
    /// every tip has had its turn, or at its cross.
    /// </summary>
    public sealed class LoadingTipsHud : MonoBehaviour
    {
        /// <summary>The new game's tips, taken by its city when it opens; null for none (a loaded game).</summary>
        public static List<string> Next;

        List<string> m_Tips;
        VisualElement m_Card;
        Label m_Text;
        float m_Opened;
        int m_Skipped;
        int m_Showing = -1;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (Next == null || FindAnyObjectByType<RtsCameraController>() == null) return;
            List<string> tips = Next;
            Next = null;
            if (tips.Count == 0 || Application.isBatchMode) return;
            new GameObject("Loading tips").AddComponent<LoadingTipsHud>().m_Tips = tips;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Next = null;

        /// <summary>What a ruleset's data gives the tips; null without one.</summary>
        public static TipRuleset FactsOf(Ruleset rules) => rules == null ? null : new TipRuleset
        {
            Name = rules.Name,
            Description = rules.Description,
            ElectionTermYears = rules.Elections?.TermYears ?? 0,
            TaxNeedsAssembly = rules.ApprovalFor("tax_rate").By == ApproverKind.Body,
            StateOwnsHeavyRail = rules.NetworkOwner("rail", "heavy") == GovernmentLevel.State,
            StateOwnsPowerGrid = rules.NetworkOwner("power", "transmission") == GovernmentLevel.State,
            DebtMultipleMilli = rules.Debt?.RevenueMultipleMilli ?? 0,
        };

        /// <summary>The tips for a new game that is about to open on <paramref name="map"/>.</summary>
        public static List<string> ForGame(GameSetup setup, TerrainMap map, bool scenario, bool outsideRoad) => LoadingTips.For(new TipChoices
        {
            Map = map.Definition.IsGeographic ? TipMap.RealPlace : map.Source is ProceduralHeightSource ? TipMap.Generated : TipMap.SavedMap,
            Setup = setup,
            Scenario = scenario,
            OutsideRoad = outsideRoad,
            Ruleset = FactsOf(Rules.Current),
        });

        /// <summary>
        /// A line of tips that changes by itself, for a wait before the game's
        /// packages are loaded (a real place being built): the map's and the
        /// settings' tips only.
        /// </summary>
        public static VisualElement WhileBuilding(GameSetup setup)
        {
            List<string> tips = LoadingTips.For(new TipChoices
            {
                Map = TipMap.RealPlace,
                Setup = setup,
                Scenario = setup.Mode == GameMode.Scenario,
            });
            var line = Ui.Raw(tips.Count > 0 ? tips[0] : string.Empty, "os-note", "os-wrap");
            float started = Time.unscaledTime;
            line.schedule.Execute(() =>
            {
                int at = LoadingTips.IndexAt(Time.unscaledTime - started, tips.Count);
                if (at >= 0) line.text = tips[at];
            }).Every(500);
            return line;
        }

        void Start()
        {
            VisualElement root = Ui.CreateDocument(gameObject, HudLayers.Windows);
            Tooltips.Enable(root);
            m_Card = Ui.Box("os-panel", "os-loading-tips", "os-row");
            m_Card.Add(new Icon(IconKind.Info).Classes("os-lead-sm"));
            m_Text = Ui.Raw(string.Empty, "os-wrap", "os-grow");
            m_Card.Add(m_Text);
            m_Card.Add(Ui.IconButton(IconKind.Next, "Next tip", () => m_Skipped++, "os-quiet"));
            m_Card.Add(Ui.IconButton(IconKind.Close, "Close the tips", () => Destroy(gameObject), "os-quiet"));
            root.Add(m_Card);
        }

        void Update()
        {
            if (m_Text == null) return;
            // The first frame of a city is slow: the tips' clock starts with the first frame drawn after it.
            if (m_Opened <= 0f) m_Opened = Time.unscaledTime;
            float seconds = Time.unscaledTime - m_Opened + m_Skipped * LoadingTips.SecondsEach;
            if (seconds >= m_Tips.Count * LoadingTips.SecondsEach)
            {
                Destroy(gameObject);
                return;
            }

            int at = LoadingTips.IndexAt(seconds, m_Tips.Count);
            if (at == m_Showing) return;
            m_Showing = at;
            m_Text.text = Translations.T("Tip {0} of {1}: {2}", at + 1, m_Tips.Count, m_Tips[at]);
        }
    }
}
