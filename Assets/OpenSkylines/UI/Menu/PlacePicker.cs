using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// A world map to pick a real place on: drag to pan, wheel to zoom, and
    /// draw the area of the new map as a rectangle (with the draw button
    /// on, or holding Shift). The area is a centre and a size in metres, the
    /// form <see cref="Core.Terrain.Import.RealMapBuilder"/> takes.
    ///
    /// Tiles come from <see cref="UserSettings.TileServer"/> (OpenStreetMap by
    /// default), cached on disk for a week as the tile usage policy asks.
    /// </summary>
    public sealed class PlacePicker : VisualElement
    {
        public const int MinZoom = 2;
        public const int MaxZoom = 17;
        public const float MinSide = 1_000f;
        const int MaxConcurrentDownloads = 4;
        const int MaxCachedTextures = 300;
        static readonly TimeSpan CacheLifetime = TimeSpan.FromDays(7);
        public const string UserAgent = "OpenSkylines/0.1 (city builder; place picker)";

        readonly VisualElement m_Tiles;
        readonly VisualElement m_Area;
        readonly Label m_AreaLabel;
        readonly Label m_Hint;
        readonly Button m_DrawButton;
        readonly Dictionary<string, Image> m_Visible = new Dictionary<string, Image>();
        readonly Stack<Image> m_Pool = new Stack<Image>();

        static readonly Dictionary<string, Texture2D> s_Textures = new Dictionary<string, Texture2D>();
        static readonly LinkedList<string> s_TextureOrder = new LinkedList<string>();
        static readonly HashSet<string> s_Loading = new HashSet<string>();
        static readonly HashSet<string> s_Failed = new HashSet<string>();
        static readonly Queue<(string key, int z, int x, int y)> s_Queue = new Queue<(string, int, int, int)>();
        static int s_Downloads;
        static event Action TileArrived;

        double m_Latitude = 38.72, m_Longitude = -9.14;
        int m_Zoom = 10;
        bool m_DrawMode;

        // Pointer state.
        bool m_Dragging;
        bool m_DrawingNow;
        Vector2 m_DragStart;
        double2 m_DragStartCentrePixel;
        double2 m_DrawStartLatLon;

        /// <summary>Centre of the area, degrees.</summary>
        public double AreaLatitude { get; private set; } = 38.72;
        public double AreaLongitude { get; private set; } = -9.14;

        /// <summary>Size of the area along east-west (width) and north-south (length), metres.</summary>
        public float AreaWidth { get; private set; } = 12_000f;
        public float AreaLength { get; private set; } = 8_000f;

        /// <summary>Raised when the player moves or redraws the area.</summary>
        public event Action AreaChanged;

        public PlacePicker()
        {
            AddToClassList("os-map-frame");
            focusable = true;

            m_Tiles = Ui.Box("os-map-tiles");
            m_Tiles.pickingMode = PickingMode.Ignore;
            Add(m_Tiles);

            m_Area = Ui.Box("os-map-area");
            m_Area.pickingMode = PickingMode.Ignore;
            m_AreaLabel = Ui.Raw(string.Empty, "os-map-area-label");
            m_Area.Add(m_AreaLabel);
            Add(m_Area);

            m_Hint = Ui.Text("Drag to move the map, wheel to zoom. Hold Shift and drag, or use the draw button, to draw the area.", "os-map-hint");
            m_Hint.pickingMode = PickingMode.Ignore;
            Add(m_Hint);

            var attribution = Ui.Raw("© OpenStreetMap contributors", "os-map-attribution"); // i18n-ignore: OpenStreetMap asks for this exact wording
            attribution.pickingMode = PickingMode.Ignore;
            Add(attribution);

            var tools = Ui.Box("os-map-tools");
            tools.Add(Ui.IconButton(IconKind.Plus, "Zoom in", () => SetZoom(m_Zoom + 1)));
            tools.Add(Ui.IconButton(IconKind.Minus, "Zoom out", () => SetZoom(m_Zoom - 1)));
            m_DrawButton = Ui.IconButton(IconKind.DrawArea, "Draw the area (or hold Shift and drag)", () =>
            {
                m_DrawMode = !m_DrawMode;
                m_DrawButton.EnableInClassList("os-on", m_DrawMode);
            });
            tools.Add(m_DrawButton);
            tools.Add(Ui.IconButton(IconKind.Globe, "Centre the map on the area", CentreOnArea));
            Add(tools);

            RegisterCallback<GeometryChangedEvent>(_ => Refresh());
            RegisterCallback<WheelEvent>(OnWheel);
            RegisterCallback<PointerDownEvent>(OnPointerDown);
            RegisterCallback<PointerMoveEvent>(OnPointerMove);
            RegisterCallback<PointerUpEvent>(OnPointerUp);
            RegisterCallback<AttachToPanelEvent>(_ => TileArrived += Refresh);
            RegisterCallback<DetachFromPanelEvent>(_ => TileArrived -= Refresh);
        }

        public int Zoom => m_Zoom;

        /// <summary>Sets the area without the player drawing it, clamped to the sizes the game supports.</summary>
        public void SetArea(double latitude, double longitude, float width, float length, bool centreView)
        {
            AreaLatitude = math.clamp(latitude, -WebMercator.MaxLatitude + 1, WebMercator.MaxLatitude - 1);
            AreaLongitude = Core.Terrain.Import.Longitudes.Wrap(longitude);
            AreaWidth = math.clamp(width, MinSide, MapDefinition.MaxSide);
            AreaLength = math.clamp(length, MinSide, MapDefinition.MaxSide);
            if (centreView)
            {
                CentreOnArea();
            }
            else
            {
                Refresh();
            }

            AreaChanged?.Invoke();
        }

        /// <summary>Moves the view to the area and picks a zoom that shows it whole.</summary>
        public void CentreOnArea()
        {
            m_Latitude = AreaLatitude;
            m_Longitude = AreaLongitude;
            float side = Mathf.Max(AreaWidth, AreaLength);
            float frame = Mathf.Max(200f, Mathf.Min(layout.width, layout.height) * 0.7f);
            if (float.IsNaN(frame)) frame = 400f;
            int zoom = MaxZoom;
            while (zoom > MinZoom && side / WebMercator.MetresPerPixel(m_Latitude, zoom) > frame)
            {
                zoom--;
            }

            m_Zoom = zoom;
            Refresh();
        }

        /// <summary>Moves the view (not the area) to a place, for search results.</summary>
        public void LookAt(double latitude, double longitude, int zoom)
        {
            m_Latitude = latitude;
            m_Longitude = Core.Terrain.Import.Longitudes.Wrap(longitude);
            m_Zoom = Mathf.Clamp(zoom, MinZoom, MaxZoom);
            Refresh();
        }

        void SetZoom(int zoom)
        {
            m_Zoom = Mathf.Clamp(zoom, MinZoom, MaxZoom);
            Refresh();
        }

        double2 CentrePixel => WebMercator.ToPixel(m_Latitude, m_Longitude, m_Zoom);

        double2 LocalToLatLon(Vector2 local)
        {
            double2 pixel = CentrePixel + new double2(local.x - layout.width * 0.5, local.y - layout.height * 0.5);
            return WebMercator.ToLatLon(pixel, m_Zoom);
        }

        Vector2 LatLonToLocal(double latitude, double longitude)
        {
            double2 d = WebMercator.ToPixel(latitude, longitude, m_Zoom) - CentrePixel;
            // The way round the globe that is nearer the view's centre (issue #531): an area at 179.9 seen from -179.9 is just east.
            double world = WebMercator.TileSize * math.pow(2.0, m_Zoom);
            d.x -= world * math.floor(d.x / world + 0.5);
            return new Vector2((float)(d.x + layout.width * 0.5), (float)(d.y + layout.height * 0.5));
        }

        void OnWheel(WheelEvent e)
        {
            // Zoom around the pointer: keep the point under it fixed.
            double2 before = LocalToLatLon(e.localMousePosition);
            int zoom = Mathf.Clamp(m_Zoom + (e.delta.y < 0 ? 1 : -1), MinZoom, MaxZoom);
            if (zoom != m_Zoom)
            {
                m_Zoom = zoom;
                double2 pixelUnder = WebMercator.ToPixel(before.x, before.y, m_Zoom);
                double2 centre = pixelUnder - new double2(e.localMousePosition.x - layout.width * 0.5, e.localMousePosition.y - layout.height * 0.5);
                double2 latLon = WebMercator.ToLatLon(centre, m_Zoom);
                m_Latitude = latLon.x;
                m_Longitude = latLon.y;
                Refresh();
            }

            e.StopPropagation();
        }

        void OnPointerDown(PointerDownEvent e)
        {
            if (e.button != 0)
            {
                return;
            }

            m_Dragging = true;
            m_DrawingNow = m_DrawMode || e.shiftKey;
            m_DragStart = e.localPosition;
            m_DragStartCentrePixel = CentrePixel;
            m_DrawStartLatLon = LocalToLatLon(e.localPosition);
            this.CapturePointer(e.pointerId);
            e.StopPropagation();
        }

        void OnPointerMove(PointerMoveEvent e)
        {
            if (!m_Dragging)
            {
                return;
            }

            if (m_DrawingNow)
            {
                UpdateDrawnArea(e.localPosition, false);
            }
            else
            {
                Vector2 delta = (Vector2)e.localPosition - m_DragStart;
                double2 latLon = WebMercator.ToLatLon(m_DragStartCentrePixel - new double2(delta.x, delta.y), m_Zoom);
                m_Latitude = math.clamp(latLon.x, -WebMercator.MaxLatitude, WebMercator.MaxLatitude);
                m_Longitude = latLon.y;
                Refresh();
            }
        }

        void OnPointerUp(PointerUpEvent e)
        {
            if (!m_Dragging)
            {
                return;
            }

            m_Dragging = false;
            this.ReleasePointer(e.pointerId);
            bool click = ((Vector2)e.localPosition - m_DragStart).sqrMagnitude < 16f;
            if (m_DrawingNow)
            {
                UpdateDrawnArea(e.localPosition, true);
            }
            else if (click)
            {
                // A click without dragging moves the area there, keeping its size.
                double2 latLon = LocalToLatLon(e.localPosition);
                SetArea(latLon.x, latLon.y, AreaWidth, AreaLength, false);
            }
        }

        void UpdateDrawnArea(Vector2 local, bool final)
        {
            double2 end = LocalToLatLon(local);
            WebMercator.RectangleToArea(m_DrawStartLatLon, end, out double lat, out double lon, out double width, out double length);
            if (width < 10 && length < 10)
            {
                return;
            }

            AreaLatitude = lat;
            AreaLongitude = lon;
            AreaWidth = (float)math.clamp(width, MinSide, MapDefinition.MaxSide);
            AreaLength = (float)math.clamp(length, MinSide, MapDefinition.MaxSide);
            Refresh();
            if (final)
            {
                AreaChanged?.Invoke();
            }
        }

        /// <summary>Lays out the visible tiles and the area rectangle.</summary>
        void Refresh()
        {
            float w = layout.width, h = layout.height;
            if (float.IsNaN(w) || float.IsNaN(h) || w <= 0f || h <= 0f)
            {
                return;
            }

            double2 centre = CentrePixel;
            int count = 1 << m_Zoom;
            int minX = (int)math.floor((centre.x - w * 0.5) / WebMercator.TileSize);
            int maxX = (int)math.floor((centre.x + w * 0.5) / WebMercator.TileSize);
            int minY = math.max(0, (int)math.floor((centre.y - h * 0.5) / WebMercator.TileSize));
            int maxY = math.min(count - 1, (int)math.floor((centre.y + h * 0.5) / WebMercator.TileSize));

            var wanted = new HashSet<string>();
            for (int ty = minY; ty <= maxY; ty++)
            {
                for (int tx = minX; tx <= maxX; tx++)
                {
                    int wrapped = ((tx % count) + count) % count;
                    string key = $"{m_Zoom}/{wrapped}/{ty}";
                    string slot = $"{key}@{tx}";
                    wanted.Add(slot);
                    if (!m_Visible.TryGetValue(slot, out Image image))
                    {
                        image = m_Pool.Count > 0 ? m_Pool.Pop() : new Image { pickingMode = PickingMode.Ignore, scaleMode = ScaleMode.StretchToFill };
                        image.style.position = Position.Absolute;
                        image.style.width = WebMercator.TileSize;
                        image.style.height = WebMercator.TileSize;
                        m_Tiles.Add(image);
                        m_Visible[slot] = image;
                    }

                    image.style.left = (float)(tx * WebMercator.TileSize - centre.x + w * 0.5);
                    image.style.top = (float)(ty * WebMercator.TileSize - centre.y + h * 0.5);
                    image.image = Texture(key, m_Zoom, wrapped, ty);
                }
            }

            var stale = new List<string>();
            foreach (KeyValuePair<string, Image> pair in m_Visible)
            {
                if (!wanted.Contains(pair.Key))
                {
                    stale.Add(pair.Key);
                }
            }

            foreach (string slot in stale)
            {
                Image image = m_Visible[slot];
                image.image = null;
                image.RemoveFromHierarchy();
                m_Pool.Push(image);
                m_Visible.Remove(slot);
            }

            WebMercator.AreaToRectangle(AreaLatitude, AreaLongitude, AreaWidth, AreaLength, out double2 sw, out double2 ne);
            Vector2 a = LatLonToLocal(ne.x, sw.y);
            Vector2 b = LatLonToLocal(sw.x, ne.y);
            m_Area.style.left = a.x;
            m_Area.style.top = a.y;
            m_Area.style.width = Mathf.Max(2f, b.x - a.x);
            m_Area.style.height = Mathf.Max(2f, b.y - a.y);
            m_AreaLabel.text = $"{DisplayUnits.Length(AreaWidth)} × {DisplayUnits.Length(AreaLength)}";
        }

        // ---------- Tiles ----------

        static string CacheFolder => Path.Combine(Application.persistentDataPath, "Cache", "tiles");

        static Texture2D Texture(string key, int z, int x, int y)
        {
            if (s_Textures.TryGetValue(key, out Texture2D texture))
            {
                s_TextureOrder.Remove(key);
                s_TextureOrder.AddLast(key);
                return texture;
            }

            if (s_Failed.Contains(key) || s_Loading.Contains(key))
            {
                return null;
            }

            string file = Path.Combine(CacheFolder, z.ToString(), x.ToString(), y + ".png");
            if (File.Exists(file) && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < CacheLifetime)
            {
                try
                {
                    Texture2D cached = Store(key, File.ReadAllBytes(file));
                    if (cached != null)
                    {
                        return cached;
                    }

                    // A cached tile that does not decode would be re-read on every refresh
                    // and stay blank for the whole cache lifetime: drop it and fetch it again.
                    File.Delete(file);
                }
                catch (Exception)
                {
                    // Fall through to download a fresh copy.
                }
            }

            s_Loading.Add(key);
            s_Queue.Enqueue((key, z, x, y));
            Pump();
            return null;
        }

        static Texture2D Store(string key, byte[] png)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "Map tile " + key };
            if (!texture.LoadImage(png, true))
            {
                UnityEngine.Object.Destroy(texture);
                return null;
            }

            s_Textures[key] = texture;
            s_TextureOrder.AddLast(key);
            while (s_TextureOrder.Count > MaxCachedTextures)
            {
                string oldest = s_TextureOrder.First.Value;
                s_TextureOrder.RemoveFirst();
                if (s_Textures.TryGetValue(oldest, out Texture2D old))
                {
                    UnityEngine.Object.Destroy(old);
                    s_Textures.Remove(oldest);
                }
            }

            return texture;
        }

        static void Pump()
        {
            while (s_Downloads < MaxConcurrentDownloads && s_Queue.Count > 0)
            {
                (string key, int z, int x, int y) = s_Queue.Dequeue();
                string url = UserSettings.Current.TileServer
                    .Replace("{z}", z.ToString()).Replace("{x}", x.ToString()).Replace("{y}", y.ToString());
                UnityWebRequest request = UnityWebRequest.Get(url);
                request.SetRequestHeader("User-Agent", UserAgent);
                request.timeout = 20;
                s_Downloads++;
                request.SendWebRequest().completed += _ =>
                {
                    s_Downloads--;
                    s_Loading.Remove(key);
                    if (request.result == UnityWebRequest.Result.Success)
                    {
                        byte[] data = request.downloadHandler.data;
                        if (data == null || Store(key, data) == null)
                        {
                            // Not an image (an error page, a cut-off answer): neither cached nor asked for again this session.
                            s_Failed.Add(key);
                        }
                        else
                        {
                            try
                            {
                                string file = Path.Combine(CacheFolder, z.ToString(), x.ToString(), y + ".png");
                                Directory.CreateDirectory(Path.GetDirectoryName(file));
                                File.WriteAllBytes(file, data);
                            }
                            catch (Exception)
                            {
                                // The cache is a nicety; showing the tile matters more.
                            }

                            TileArrived?.Invoke();
                        }
                    }
                    else
                    {
                        s_Failed.Add(key);
                    }

                    request.Dispose();
                    Pump();
                };
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Textures.Clear();
            s_TextureOrder.Clear();
            s_Loading.Clear();
            s_Failed.Clear();
            s_Queue.Clear();
            s_Downloads = 0;
            TileArrived = null;
        }

        /// <summary>Text for a place's area, for the side panel.</summary>
        public string Describe() => Translations.T("{0} × {1}, {2}",
            DisplayUnits.Length(AreaWidth), DisplayUnits.Length(AreaLength), DisplayUnits.Area((double)AreaWidth * AreaLength));
    }
}
