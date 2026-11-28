using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Roads.Osm;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Import;
using OpenSkylines.Core.Transit;
using OpenSkylines.Simulation;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Imports the existing city at the start of a new game on a real place
    /// (issue #151, <see cref="GameSetup.ImportExistingCity"/>): the streets
    /// (<see cref="ImportStreetsCommand"/>), then the buildings
    /// (<see cref="ImportOsmBuildingsCommand"/>), then the census population
    /// moving into their homes (<see cref="SettleCensusCommand"/>), then the
    /// real public transport lines (<see cref="ImportTransitLinesCommand"/>,
    /// issue #186) from the map's GTFS feeds or OpenStreetMap routes. The real
    /// landmarks are queued before it by <see cref="GameFlow"/>, so they are
    /// applied first and buildings standing on them are left out.
    ///
    /// A big city is tens of thousands of street pieces and hundreds of
    /// thousands of buildings, so nothing is done in one go: the map's files
    /// are read off the main thread, then the work is fed to the simulation in
    /// batches, one when the command queue is empty, so each tick applies at
    /// most one; the batch grows while frames stay quick and shrinks when they
    /// do not (street building slows down as the network grows: every street
    /// still searches the whole road network, issue #143). A panel at the top
    /// shows the stage and the progress; while the game is paused it waits.
    /// Each batch is an ordinary command, kept in the command log with its
    /// tick, so a replay applies the same ones. Saving during the import keeps
    /// what is built so far; the rest is not resumed on load.
    /// </summary>
    public sealed class CityImport : MonoBehaviour
    {
        /// <summary>Street pieces per batch: first, least and most.</summary>
        public const int FirstStreetBatch = 100, MinStreetBatch = 10, MaxStreetBatch = 2000;

        /// <summary>Buildings per batch: first, least and most.</summary>
        public const int FirstBuildingBatch = 2000, MinBuildingBatch = 200, MaxBuildingBatch = 50_000;

        /// <summary>A frame slower than this halves the next batch; one quicker than <see cref="FastFrame"/> grows it by half.</summary>
        public const float SlowFrame = 0.1f, FastFrame = 0.04f;

        /// <summary>How long the panel stays up after the import is done, seconds.</summary>
        const float DoneShownFor = 6f;

        static CityImport s_Running;

        /// <summary>The import going on, or null.</summary>
        public static CityImport Running => s_Running;

        public CityImportProgress Progress { get; } = new CityImportProgress();

        enum Phase
        {
            Reading,
            Streets,
            Buildings,
            Population,
            Lines,
            Done,
        }

        Phase m_Phase = Phase.Reading;
        Task<OsmStreetNetwork> m_ReadStreets;
        Task<List<OsmBuilding>> m_ReadBuildings;
        Task<List<RealLine>> m_ReadLines;
        List<RealLine> m_Lines = new List<RealLine>();

        /// <summary>Real lines per batch: each places stops and depots and finds paths, so a few at a time.</summary>
        public const int LineBatch = 10;
        IReadOnlyList<OsmStreetPiece> m_Pieces = Array.Empty<OsmStreetPiece>();
        List<OsmBuilding> m_Buildings = new List<OsmBuilding>();
        int m_Next;
        int m_StreetBatch = FirstStreetBatch, m_BuildingBatch = FirstBuildingBatch;
        bool m_SawCity;
        float m_DoneAt;
        readonly List<string> m_Problems = new List<string>();

        // The batch the simulation has not applied yet, and its size.
        object m_InFlight;
        int m_InFlightUnits;

        // Totals for the closing notification.
        int m_StreetsBuilt, m_StreetsRefused, m_Segments, m_BuildingsPlaced, m_Households, m_People, m_LinesOpened, m_LinesRefused, m_SystemLinks;

        VisualElement m_Root;
        Label m_Title, m_Line;
        ProgressBar m_Bar;

        /// <summary>
        /// Starts importing the open map's existing city; called by
        /// <see cref="GameFlow.StartGame"/> once the map is open, before the city
        /// scene loads. False (and nothing done) when the map is not a real place
        /// in a folder.
        /// </summary>
        public static bool Begin()
        {
            Stop();
            if (!MapSession.HasMap || !MapSession.Current.Definition.IsGeographic || string.IsNullOrEmpty(MapSession.Folder)) return false;
            var host = new GameObject("City import");
            DontDestroyOnLoad(host);
            s_Running = host.AddComponent<CityImport>();
            s_Running.StartReading(MapSession.Folder, MapSession.Current.Definition, GameSetup.Current.TrafficSides.Road);
            return true;
        }

        /// <summary>Stops an import going on (leaving the city, starting another game).</summary>
        public static void Stop()
        {
            if (s_Running != null) Destroy(s_Running.gameObject);
            s_Running = null;
        }

        void StartReading(string folder, MapDefinition map, TrafficSide side)
        {
            // Plain files and pure code: off the main thread, so the city opens while they are read.
            m_ReadStreets = Task.Run(() => ImportStreetsCommand.LoadForMap(folder, map, side));
            m_ReadBuildings = Task.Run(() => OsmBuildings.Load(folder));
            m_ReadLines = Task.Run(() => ImportTransitLinesCommand.LoadForMap(folder, map));
        }

        void OnDestroy()
        {
            if (s_Running == this) s_Running = null;
        }

        void Update()
        {
            // The city scene loads the frame after the game starts; leaving it for the menu ends the import.
            if (!GameFlow.InMenu) m_SawCity = true;
            else if (m_SawCity || !MapSession.HasMap)
            {
                Destroy(gameObject);
                return;
            }

            if (m_Phase == Phase.Reading && m_ReadStreets.IsCompleted && m_ReadBuildings.IsCompleted && m_ReadLines.IsCompleted) FinishReading();
            if (!m_SawCity) return; // nothing goes to the simulation before the city is there

            if (m_Root == null) BuildPanel();
            switch (m_Phase)
            {
                case Phase.Streets:
                    if (Applied()) NextStreets();
                    break;
                case Phase.Buildings:
                    if (Applied()) NextBuildings();
                    break;
                case Phase.Population:
                    if (Applied()) Settle();
                    break;
                case Phase.Lines:
                    if (Applied()) NextLines();
                    break;
                case Phase.Done:
                    if (Time.unscaledTime - m_DoneAt > DoneShownFor) Destroy(gameObject);
                    break;
            }

            RefreshPanel();
        }

        void FinishReading()
        {
            OsmStreetNetwork streets = Read(m_ReadStreets, out string streetsError);
            m_Buildings = Read(m_ReadBuildings, out string buildingsError) ?? new List<OsmBuilding>();
            m_Pieces = streets?.Pieces ?? (IReadOnlyList<OsmStreetPiece>)Array.Empty<OsmStreetPiece>();
            if (streetsError != null) m_Problems.Add(Translations.T("Could not read the map's streets: {0}", streetsError));
            else if (streets == null) m_Problems.Add(Translations.T("This map has no streets: it was made before they were downloaded. Build the place again to import them."));
            if (buildingsError != null) m_Problems.Add(Translations.T("Could not read the map's buildings: {0}", buildingsError));
            else if (m_Buildings.Count == 0) m_Problems.Add(Translations.T("This map has no buildings: it was made before they were downloaded. Build the place again to import them."));

            Progress.Plan(CityImportProgress.Stage.Streets, m_Pieces.Count, CityImportProgress.StreetPieceWeight);
            Progress.Plan(CityImportProgress.Stage.Buildings, m_Buildings.Count, CityImportProgress.BuildingWeight);
            Progress.Plan(CityImportProgress.Stage.Population, 1, CityImportProgress.PopulationWeight(m_Buildings.Count));
            m_Lines = Read(m_ReadLines, out string linesError) ?? new List<RealLine>();
            if (linesError != null) m_Problems.Add(Translations.T("Could not read the map's public transport lines: {0}", linesError));
            m_ReadStreets = null;
            m_ReadBuildings = null;
            m_ReadLines = null;
            m_Next = 0;
            m_Phase = Phase.Streets;
        }

        static T Read<T>(Task<T> task, out string error) where T : class
        {
            error = null;
            if (task.Exception == null) return task.Result;
            error = task.Exception.GetBaseException().Message;
            Debug.LogWarning($"OpenSkylines: the existing city could not be read from the map: {error}");
            return null;
        }

        /// <summary>
        /// True when nothing of ours is waiting for the simulation, and nothing
        /// else either (the landmarks, a player's command): the next batch can go.
        /// Counts the batch just applied and fits the next one's size to how long
        /// the frame that applied it took.
        /// </summary>
        bool Applied()
        {
            if (CommandQueue.PendingCount > 0) return false;
            if (m_InFlight == null) return true;

            float frame = Time.unscaledDeltaTime;
            switch (m_InFlight)
            {
                case ImportStreetsCommand streets:
                    m_StreetsBuilt += streets.Built;
                    m_StreetsRefused += streets.Refused;
                    m_SystemLinks += streets.SystemLinks;
                    m_Segments += streets.Segments;
                    Progress.Advance(CityImportProgress.Stage.Streets, m_InFlightUnits);
                    m_StreetBatch = Fit(m_StreetBatch, frame, MinStreetBatch, MaxStreetBatch);
                    break;
                case ImportOsmBuildingsCommand buildings:
                    m_BuildingsPlaced += buildings.Placed;
                    Progress.Advance(CityImportProgress.Stage.Buildings, m_InFlightUnits);
                    m_BuildingBatch = Fit(m_BuildingBatch, frame, MinBuildingBatch, MaxBuildingBatch);
                    break;
                case ImportTransitLinesCommand lines:
                    m_LinesOpened += lines.Opened;
                    m_LinesRefused += lines.Refused;
                    break;
                case SettleCensusCommand census:
                    m_Households += census.HouseholdsSettled;
                    m_People += census.PeopleSettled;
                    Progress.Finish(CityImportProgress.Stage.Population);
                    break;
            }

            m_InFlight = null;
            m_InFlightUnits = 0;
            return true;
        }

        static int Fit(int batch, float frameSeconds, int min, int max)
        {
            if (frameSeconds > SlowFrame) batch /= 2;
            else if (frameSeconds < FastFrame) batch += batch / 2;
            return Mathf.Clamp(batch, min, max);
        }

        void Send(ISimCommand command, int units)
        {
            m_InFlight = command;
            m_InFlightUnits = units;
            CommandQueue.EnqueueFromRules(command); // the existing city: rules, never refused (state roads included)
        }

        void NextStreets()
        {
            int count = OsmStreetNetwork.NextBatch(m_Pieces, m_Next, m_StreetBatch);
            if (count == 0)
            {
                Progress.Finish(CityImportProgress.Stage.Streets);
                m_Next = 0;
                m_Phase = Phase.Buildings;
                NextBuildings();
                return;
            }

            var batch = new List<OsmStreetPiece>(count);
            for (int i = 0; i < count; i++) batch.Add(m_Pieces[m_Next + i]);
            m_Next += count;
            Send(new ImportStreetsCommand(batch), count);
        }

        void NextBuildings()
        {
            int count = Math.Min(m_BuildingBatch, m_Buildings.Count - m_Next);
            if (count <= 0)
            {
                Progress.Finish(CityImportProgress.Stage.Buildings);
                m_Buildings = new List<OsmBuilding>(); // let it go: it can be big
                m_Phase = Phase.Population;
                return;
            }

            List<OsmBuilding> batch = m_Buildings.GetRange(m_Next, count);
            m_Next += count;
            Send(new ImportOsmBuildingsCommand(batch), count);
        }

        void Settle()
        {
            if (Progress.Done(CityImportProgress.Stage.Population) > 0 || m_BuildingsPlaced == 0)
            {
                // Done, or no homes to move into.
                Progress.Finish(CityImportProgress.Stage.Population);
                Finish();
                return;
            }

            CensusProfile census = SettleCensusCommand.ForOpenMap();
            if (census == null)
            {
                Progress.Finish(CityImportProgress.Stage.Population);
                Finish();
                return;
            }

            Send(new SettleCensusCommand(census), 1);
        }

        void NextLines()
        {
            int count = Math.Min(LineBatch, m_Lines.Count - m_Next);
            if (count <= 0)
            {
                m_Lines = new List<RealLine>();
                Finish();
                return;
            }

            List<RealLine> batch = m_Lines.GetRange(m_Next, count);
            m_Next += count;
            Send(new ImportTransitLinesCommand(batch), count);
        }

        void Finish()
        {
            if (m_Phase == Phase.Population && m_Lines.Count > 0)
            {
                // The population is in; the real lines go last, on the streets and tracks now built.
                m_Phase = Phase.Lines;
                m_Next = 0;
                NextLines();
                return;
            }

            m_Phase = Phase.Done;
            m_DoneAt = Time.unscaledTime;
            long now = AssetCalendar.Now() ?? GameSetup.Current.StartCalendarMs;
            string body = Translations.T("{0} streets built ({1} road segments), {2} refused; {3} buildings; {4} households, {5} people.",
                m_StreetsBuilt, m_Segments, m_StreetsRefused, m_BuildingsPlaced, m_Households, m_People);
            if (m_SystemLinks > 0)
            {
                // Links between rail systems the track tool would refuse (#433), kept as the map has them.
                body += " " + Translations.T("{0} links between rail systems kept as mapped.", m_SystemLinks);
            }

            if (m_LinesOpened + m_LinesRefused > 0)
            {
                body += " " + Translations.T("{0} public transport lines opened, {1} could not run.", m_LinesOpened, m_LinesRefused);
            }

            if (m_Problems.Count > 0) body += " " + string.Join(" ", m_Problems);
            NotificationFeed.Post(now, NotificationArea.Planning, Importance.Notable, Translations.T("The existing city is imported"), body, source: "import");
            Debug.Log($"OpenSkylines: city import done: {m_StreetsBuilt} streets ({m_Segments} segments, {m_StreetsRefused} refused, {m_SystemLinks} rail system links), " +
                      $"{m_BuildingsPlaced} buildings, {m_Households} households, {m_People} people");
        }

        // ---------- Panel ----------

        void BuildPanel()
        {
            m_Root = Ui.CreateDocument(gameObject, sortingOrder: 5);
            var panel = Ui.Box("os-panel");
            panel.pickingMode = PickingMode.Ignore;
            panel.style.position = Position.Absolute;
            panel.style.top = 64;
            panel.style.left = new Length(50, LengthUnit.Percent);
            panel.style.marginLeft = -210;
            panel.style.width = 420;
            m_Title = Ui.Text("Importing the existing city", "os-h3");
            m_Bar = new ProgressBar { lowValue = 0f, highValue = 1f };
            m_Bar.AddToClassList("os-build-progress");
            m_Line = Ui.Raw(string.Empty, "os-dim", "os-small");
            m_Line.AddToClassList("os-wrap");
            panel.Add(m_Title);
            panel.Add(m_Bar);
            panel.Add(m_Line);
            m_Root.Add(panel);
        }

        void RefreshPanel()
        {
            if (m_Root == null) return;
            float fraction = m_Phase == Phase.Done ? 1f : Progress.Fraction;
            m_Bar.value = fraction;
            m_Bar.title = $"{fraction * 100f:0}%";
            string line = m_Phase switch
            {
                Phase.Reading => Translations.T("Reading the streets and buildings…"),
                Phase.Streets => Translations.T("Building the streets: {0} of {1}",
                    Progress.Done(CityImportProgress.Stage.Streets), Progress.Total(CityImportProgress.Stage.Streets)),
                Phase.Buildings => Translations.T("Standing the buildings: {0} of {1}",
                    Progress.Done(CityImportProgress.Stage.Buildings), Progress.Total(CityImportProgress.Stage.Buildings)),
                Phase.Population => Translations.T("Moving the census population into their homes…"),
                Phase.Lines => Translations.T("Opening the public transport lines: {0} of {1}", m_Next, m_Lines.Count),
                _ => Translations.T("Done: {0} streets, {1} buildings, {2} people.", m_StreetsBuilt, m_BuildingsPlaced, m_People),
            };
            if (m_Phase != Phase.Done && GameSpeed.Paused) line += " " + Translations.T("Paused: the import goes on when time runs.");
            m_Line.text = line;
        }
    }
}
