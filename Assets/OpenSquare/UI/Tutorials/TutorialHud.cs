using System;
using System.Collections.Generic;
using OpenSquare.Commands;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Networks;
using OpenSquare.Core.Politics;
using OpenSquare.Core.Tutorials;
using OpenSquare.Core.Utilities;
using OpenSquare.Core.Zoning;
using OpenSquare.Presentation.Cameras;
using OpenSquare.Scripting;
using OpenSquare.Simulation.Utilities;
using Unity.Entities;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// Which tutorial the next city starts with, and the one being played.
    /// Set by the new-game page (<see cref="Next"/>); the city's
    /// <see cref="TutorialHud"/> takes it. Local to this computer: a tutorial
    /// never changes the simulation and is not saved with the city; the
    /// player's progress is in <see cref="TutorialProfile"/>.
    /// </summary>
    public static class TutorialSession
    {
        /// <summary>The tutorial the next city opened from the new-game page plays; null for none.</summary>
        public static Tutorial Next { get; set; }

        /// <summary>The tutorial being played in the city; null when none is.</summary>
        public static TutorialRun Active { get; internal set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Next = null;
            Active = null;
        }
    }

    /// <summary>
    /// The tutorial panel in the city: the step's text, Next on the steps
    /// the player reads, Skip, Restart and End, and the HUD controls the
    /// step names lit up (<see cref="HudRegistry.Highlight"/>). It counts
    /// what the player does from the applied commands
    /// (<see cref="CommandQueue.History"/>) and checks the step's condition
    /// twice a second against those counts and the city's statistics. Reads
    /// only; never changes the simulation. See docs/TUTORIALS.md.
    /// </summary>
    public sealed class TutorialHud : MonoBehaviour
    {
        const float CheckEverySeconds = 0.5f;
        public const string PanelId = "tutorial";

        VisualElement m_Root;
        Label m_Count;
        Label m_Title;
        Label m_Text;
        Label m_Waiting;
        Button m_Next;
        Button m_Skip;
        Button m_Restart;
        Button m_End;
        TutorialRun m_Run;
        int m_HistoryCursor;
        float m_NextCheck;
        bool m_Dirty = true;
        bool m_Closed;
        readonly List<VisualElement> m_LitPanels = new List<VisualElement>();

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
            if (FindAnyObjectByType<RtsCameraController>() == null || FindAnyObjectByType<TutorialHud>() != null)
            {
                return;
            }

            new GameObject("Tutorial UI").AddComponent<TutorialHud>();
        }

        void Start()
        {
            m_Root = Ui.Box("os-panel", "os-tutorial", "os-col", "os-hidden");
            var header = Ui.Box("os-row");
            header.Add(new Icon(Tutorial.DefaultIcon).Classes("os-lead"));
            m_Title = Ui.Raw(string.Empty, "os-tutorial-title", "os-grow");
            header.Add(m_Title);
            m_Count = Ui.Raw(string.Empty, "os-tiny", "os-faint");
            header.Add(m_Count);
            m_Root.Add(header);

            m_Text = Ui.Raw(string.Empty, "os-tutorial-text");
            m_Root.Add(m_Text);
            m_Waiting = Ui.Text("This step moves on by itself once it is done.", "os-tiny", "os-faint");
            m_Root.Add(m_Waiting);

            m_Next = Ui.Button("Next", () => m_Run?.Next(), "os-primary");
            m_Skip = Ui.Button("Skip step", () => m_Run?.Next(), "os-quiet");
            m_Restart = Ui.Button("Restart", () => m_Run?.Restart(), "os-quiet");
            m_End = Ui.Button("End tutorial", EndOrClose, "os-quiet");
            m_Root.Add(Ui.Box("os-row", "os-tutorial-buttons").With(m_Restart, m_End, Ui.Box("os-grow"), m_Skip, m_Next));
            HudRegistry.Register(new HudPanel { Id = PanelId, Root = m_Root });

            if (TutorialSession.Next != null)
            {
                Begin(new TutorialRun(TutorialSession.Next));
                TutorialSession.Next = null;
            }

            Translations.Changed += MarkDirty;
        }

        void OnDestroy()
        {
            Translations.Changed -= MarkDirty;
            if (m_Run != null)
            {
                m_Run.Changed -= OnChanged;
            }

            if (TutorialSession.Active == m_Run)
            {
                TutorialSession.Active = null;
            }

            HudRegistry.Highlight = null;
        }

        void MarkDirty() => m_Dirty = true;

        void Begin(TutorialRun run)
        {
            m_Run = run;
            m_Closed = false;
            TutorialSession.Active = run;
            // What the player did before the tutorial began does not count.
            m_HistoryCursor = CommandQueue.History.Count;
            run.Changed += OnChanged;
            HudRegistry.Highlight = IsLit;
            OnChanged(run);
        }

        void OnChanged(TutorialRun run)
        {
            m_Dirty = true;
            TutorialProfile profile = TutorialProfile.Local;
            profile.Record(run, DateTime.UtcNow);
            try
            {
                profile.Save();
            }
            catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning("OpenSquare: could not save tutorial progress: " + e.Message);
            }
        }

        void EndOrClose()
        {
            if (m_Run == null)
            {
                return;
            }

            if (m_Run.Running)
            {
                m_Run.Abandon();
            }

            m_Closed = true;
            m_Dirty = true;
        }

        /// <summary>True when the showing step lights up the HUD element with this id.</summary>
        bool IsLit(string hudId) =>
            m_Run != null && m_Run.Running && !m_Closed && TutorialHighlight.Any(m_Run.Current, hudId, ZoneGroupOf);

        static string ZoneGroupOf(string zoneId) => ZoneCatalog.Find(zoneId)?.Group;

        void Update()
        {
            if (m_Root == null || m_Run == null)
            {
                return;
            }

            if (m_Run.Running)
            {
                CountCommands();
                foreach (HudTool tool in HudRegistry.Tools)
                {
                    if (tool.IsActive())
                    {
                        m_Run.ToolTurnedOn(tool.Id);
                    }
                }

                if (Time.unscaledTime >= m_NextCheck)
                {
                    m_NextCheck = Time.unscaledTime + CheckEverySeconds;
                    m_Run.Check(ReadStat);
                }
            }

            LightPanels();
            if (m_Dirty)
            {
                m_Dirty = false;
                Refresh();
            }
        }

        void Refresh()
        {
            bool shown = !m_Closed && (m_Run.Running || m_Run.Finished);
            m_Root.SetShown(shown);
            if (!shown)
            {
                return;
            }

            int total = m_Run.Tutorial.Steps.Count;
            if (m_Run.Finished)
            {
                m_Title.text = Translations.T(m_Run.Tutorial.Name);
                m_Count.text = string.Empty;
                m_Text.text = Translations.T("Tutorial finished. Carry on with your city, or start another tutorial from the main menu.");
                m_Waiting.SetShown(false);
                m_Next.SetShown(false);
                m_Skip.SetShown(false);
                m_Restart.SetShown(true);
                m_End.text = Translations.T("Close");
                return;
            }

            TutorialStep step = m_Run.Current;
            string package = m_Run.Tutorial.PackageId; // its own translations first (#821)
            m_Title.text = Translations.TP(package, string.IsNullOrEmpty(step.Title) ? m_Run.Tutorial.Name : step.Title);
            m_Count.text = Translations.T("{0} of {1}", m_Run.StepIndex + 1, total);
            m_Text.text = Translations.TP(package, step.Text);
            m_Waiting.SetShown(!step.Manual);
            m_Next.SetShown(step.Manual);
            m_Skip.SetShown(!step.Manual);
            m_Restart.SetShown(m_Run.StepIndex > 0);
            m_End.text = Translations.T("End tutorial");
        }

        /// <summary>Lights the panels the step names (the toolbar's buttons are lit by the HUD).</summary>
        void LightPanels()
        {
            foreach (VisualElement lit in m_LitPanels)
            {
                lit.RemoveFromClassList("os-highlight");
            }

            m_LitPanels.Clear();
            foreach (HudPanel panel in HudRegistry.Panels)
            {
                if (panel.Root != null && panel.Id != PanelId && IsLit(panel.Id))
                {
                    panel.Root.AddToClassList("os-highlight");
                    m_LitPanels.Add(panel.Root);
                }
            }
        }

        /// <summary>Counts what the player did, from the commands applied since the last frame.</summary>
        void CountCommands()
        {
            IReadOnlyList<CommandQueue.Entry> history = CommandQueue.History;
            if (m_HistoryCursor > history.Count)
            {
                // The log was cleared (a new game or a load): start again from its end.
                m_HistoryCursor = history.Count;
                return;
            }

            for (m_HistoryCursor = System.Math.Max(m_HistoryCursor, CommandQueue.HistoryStart); m_HistoryCursor < history.Count; m_HistoryCursor++)
            {
                CommandQueue.Entry entry = history[m_HistoryCursor];
                if (entry.Issuer == GovernanceActors.Rules)
                {
                    continue;
                }

                Count(entry.Command);
            }
        }

        void Count(ISimCommand command)
        {
            switch (command)
            {
                case BuildRoadCommand road:
                    if (road.SegmentsCreated > 0)
                    {
                        m_Run.Count(TutorialStats.RoadsBuilt);
                        CountRoadLines(road.Section?.Modules);
                    }

                    break;
                case BuildRoundaboutCommand roundabout:
                    if (roundabout.Built) m_Run.Count(TutorialStats.RoadsBuilt);
                    break;
                case BuildRoadGridCommand grid:
                    if (grid.SegmentsCreated > 0) m_Run.Count(TutorialStats.RoadsBuilt);
                    break;
                case PaintZoneCommand zone when zone.ZoneId != null && zone.CellsChanged > 0:
                    CountZoned(zone.ZoneId, zone.CellsChanged);
                    break;
                case ZoneAreaCommand area when area.ZoneId != null && area.CellsChanged > 0: // rectangle, strip or fill (#687)
                    CountZoned(area.ZoneId, area.CellsChanged);
                    break;

                case PlaceUtilityFacilityCommand facility when facility.Placed != Entity.Null:
                    CountUtility(UtilityCatalog.Facility(facility.Type)?.Kind, TutorialStats.PowerFacilities, TutorialStats.WaterFacilities);
                    break;
                case BuildUtilityLineCommand line when line.Built != Entity.Null:
                    CountUtility(UtilityCatalog.Line(line.Type)?.Kind, TutorialStats.PowerLines, TutorialStats.WaterMains);
                    break;
                case LayRoadUtilityCommand module when module.Add && module.Changed:
                    CountUtility(module.Kind, TutorialStats.PowerLines, TutorialStats.WaterMains);
                    break;
            }
        }

        void CountZoned(string zoneId, int cells)
        {
            m_Run.Count(TutorialStats.ZoneCellsPainted, cells);
            string group = ZoneGroupOf(zoneId);
            if (TutorialStats.ZoneGivesHomes(group)) m_Run.Count(TutorialStats.HomeZoneCells, cells);
            if (TutorialStats.ZoneGivesJobs(group)) m_Run.Count(TutorialStats.JobZoneCells, cells);
        }

        /// <summary>A street laid with its lines already under it counts as laying them (issue #638), once for each utility.</summary>
        void CountRoadLines(System.Collections.Generic.IEnumerable<Core.Networks.UndergroundModule> modules)
        {
            if (modules == null) return;
            bool power = false, water = false;
            foreach (Core.Networks.UndergroundModule m in modules)
            {
                power |= m.Kind == Core.Networks.UtilityKind.Power;
                water |= m.Kind == Core.Networks.UtilityKind.Water;
            }

            if (power) m_Run.Count(TutorialStats.PowerLines);
            if (water) m_Run.Count(TutorialStats.WaterMains);
        }

        void CountUtility(UtilityKind? kind, string power, string water)
        {
            if (kind == UtilityKind.Power) m_Run.Count(power);
            else if (kind == UtilityKind.Water) m_Run.Count(water);
        }

        /// <summary>A statistic for a step's condition: the city now, or null when nothing measures it.</summary>
        static double? ReadStat(string name)
        {
            switch (name)
            {
                case TutorialStats.PoweredBuildings:
                    return UtilityStatus.Power.Ok;
                case TutorialStats.WateredBuildings:
                    return UtilityStatus.Water.Ok;
            }

            return RuleStats.Has(name) ? RuleStats.ReadForScript(name) : (double?)null;
        }
    }
}
