using System.Collections.Generic;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Politics;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Underground;
using OpenSquare.Presentation.Cameras;
using OpenSquare.Presentation.Underground;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// A marker over each place something was asked of the state, and over
    /// each project the state announced (issue #829): an icon for how it
    /// stands (<see cref="PoliticsWorld.Progress"/>), its name and standing on
    /// mouse-over, and a click opens its card (<see cref="StateRequestInspector"/>).
    /// The requests marked are those the card can still be opened for
    /// (<see cref="PoliticsWorld.MarkedRequests"/>), at most
    /// <see cref="MaxMarkers"/>, the nearest to the camera. Only reads politics.
    /// </summary>
    public sealed class StateRequestMarkers : MonoBehaviour
    {
        const string PanelId = "markers.state-requests";
        const int MaxMarkers = 24;
        const float MaxDistance = 4000f;
        const float PickSeconds = 0.5f;

        sealed class Marker
        {
            public VisualElement Root, Disc;
            public Icon Icon;
            public float3 At;
            public int RequestId;
        }

        readonly List<Marker> m_Markers = new List<Marker>();
        readonly List<(float distance, LobbyRequest request)> m_Near = new List<(float, LobbyRequest)>();
        VisualElement m_Layer;
        HudPanel m_Panel;
        float m_NextPick;
        int m_Shown;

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
            if (FindAnyObjectByType<RtsCameraController>() == null || FindAnyObjectByType<StateRequestMarkers>() != null)
            {
                return;
            }

            new GameObject("State request markers").AddComponent<StateRequestMarkers>();
        }

        void Start()
        {
            m_Layer = Ui.Box("os-fill");
            m_Layer.pickingMode = PickingMode.Ignore;
            // Under the toolbar and the panels.
            m_Layer.RegisterCallback<AttachToPanelEvent>(_ => m_Layer.schedule.Execute(() => m_Layer.SendToBack()));
            m_Panel = new HudPanel { Id = PanelId, Root = m_Layer };
            HudRegistry.Register(m_Panel);
            HudRegistry.Changed += RegisterIfCleared;
        }

        void OnDestroy() => HudRegistry.Changed -= RegisterIfCleared;

        // The HUD clears its registry when a city ends; put the layer back for the next one.
        void RegisterIfCleared()
        {
            foreach (HudPanel p in HudRegistry.Panels)
            {
                if (p.Id == PanelId) return;
            }

            HudRegistry.Register(m_Panel);
        }

        void LateUpdate()
        {
            if (m_Layer == null) return;
            Camera camera = Camera.main;
            PoliticsWorld politics = PoliticsSession.Current;
            bool shown = camera != null && politics != null && MapSession.HasMap
                && !PhotoModeControls.IsOpen && UndergroundView.Mode == UndergroundViewMode.Off;
            m_Layer.SetShown(shown);
            if (!shown || m_Layer.panel == null) return;

            if (Time.unscaledTime >= m_NextPick)
            {
                m_NextPick = Time.unscaledTime + PickSeconds;
                Pick(politics, camera);
            }

            for (int i = 0; i < m_Shown; i++) Move(m_Markers[i].Root, m_Markers[i].At, camera);
        }

        void Pick(PoliticsWorld politics, Camera camera)
        {
            m_Near.Clear();
            float3 eye = camera.transform.position;
            foreach (LobbyRequest r in politics.MarkedRequests())
            {
                var at = new float3(r.Location.X, MapSession.GroundHeight(r.Location.X, r.Location.Z) + 8f, r.Location.Z);
                float distance = math.distance(at, eye);
                if (distance <= MaxDistance) m_Near.Add((distance, r));
            }

            m_Near.Sort((a, b) => a.distance.CompareTo(b.distance));
            int count = math.min(m_Near.Count, MaxMarkers);
            for (int k = 0; k < count; k++)
            {
                LobbyRequest r = m_Near[k].request;
                if (k == m_Markers.Count) m_Markers.Add(NewMarker());
                Marker marker = m_Markers[k];
                LobbyProgress progress = PoliticsWorld.Progress(r);
                marker.RequestId = r.Id;
                marker.At = new float3(r.Location.X, MapSession.GroundHeight(r.Location.X, r.Location.Z) + 8f, r.Location.Z);
                marker.Icon.Kind = IconOf(progress);
                marker.Disc.EnableInClassList("os-marker-urgent", progress == LobbyProgress.Refused);
                // Worded afresh each time: the language may have changed.
                marker.Disc.tooltip = r.Title.ToString() + "\n" + Translations.T(PoliticsWorld.LobbyStatus(r));
                marker.Root.SetShown(true);
            }

            for (int k = count; k < m_Markers.Count; k++) m_Markers[k].Root.SetShown(false);
            m_Shown = count;
        }

        /// <summary>The icon of how a request stands: asked, accepted, building, built, refused; the state's own plan.</summary>
        static IconKind IconOf(LobbyProgress progress) => progress switch
        {
            LobbyProgress.Asked => IconKind.Politics,
            LobbyProgress.Accepted => IconKind.Check,
            LobbyProgress.Building => IconKind.Construction,
            LobbyProgress.Built => IconKind.CheckCircle,
            LobbyProgress.Refused => IconKind.Ban,
            LobbyProgress.Objected => IconKind.ThumbsDown,
            _ => IconKind.Megaphone,
        };

        Marker NewMarker()
        {
            var marker = new Marker { Root = Ui.Box("os-marker"), Disc = Ui.Box("os-marker-badge"), Icon = new Icon(IconKind.Politics).Classes("os-icon-md") };
            marker.Root.usageHints = UsageHints.DynamicTransform;
            marker.Root.pickingMode = PickingMode.Ignore;
            marker.Disc.Add(marker.Icon);
            marker.Icon.pickingMode = PickingMode.Ignore;
            marker.Disc.RegisterCallback<ClickEvent>(_ => StateRequestInspector.Open(marker.RequestId));
            marker.Root.Add(marker.Disc);
            m_Layer.Add(marker.Root);
            return marker;
        }

        void Move(VisualElement element, float3 at, Camera camera)
        {
            bool inFront = camera.WorldToViewportPoint(at).z > 0f;
            element.style.visibility = inFront ? Visibility.Visible : Visibility.Hidden;
            if (!inFront) return;
            Vector2 local = m_Layer.WorldToLocal(RuntimePanelUtils.CameraTransformWorldToPanel(m_Layer.panel, at, camera));
            element.style.translate = new Translate(local.x, local.y);
        }
    }
}
