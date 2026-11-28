using System;
using OpenSkylines.Core.Sky;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace OpenSkylines.Presentation.Sky
{
    /// <summary>
    /// What the procedural skybox does not draw: the stars, the moon's disc
    /// and the shadows of broken cloud.
    ///
    /// The stars are a fixed random field (<see cref="NightSky.GenerateStars"/>)
    /// turned for the map's latitude and the sidereal time, coming out as
    /// twilight ends. The moon is drawn where <see cref="Astronomy.Moon"/>
    /// puts it, lit on the sun's side, so its phase and tilt are right. Cloud
    /// shadows are the main light's cookie: a tiling <see cref="CloudLayer"/>
    /// cut to the weather's cloud cover, drifting with the wind, so every URP
    /// Lit surface (buildings, props) and the terrain get them. The same
    /// layer hides stars and moon where it covers the sky.
    ///
    /// Everything follows what <see cref="SkyPresenter"/> shows
    /// (<see cref="SkyPresenter.Sky"/> and <see cref="SkyPresenter.ShownWeather"/>),
    /// so photo mode's time, date and weather preview move them too. Runs
    /// after the sky presenter so it sees this frame's sky and light.
    /// </summary>
    [DefaultExecutionOrder(100)]
    public sealed class SkyLayersPresenter : MonoBehaviour
    {
        const int StarCount = 3000;

        /// <summary>The moon's drawn radius: about three times the real 0.26°, as games draw it, so it reads on screen.</summary>
        const float MoonRadiusDegrees = 0.75f;

        /// <summary>One tile of the cloud layer, metres; it repeats beyond.</summary>
        const float CloudTileMetres = 6000f;

        const int CloudTexels = 128;

        static readonly int CloudTexId = Shader.PropertyToID("_OsCloudTex");
        static readonly int CloudMapId = Shader.PropertyToID("_OsCloudMap");
        static readonly int CloudActiveId = Shader.PropertyToID("_OsCloudActive");
        static readonly int StarRotationId = Shader.PropertyToID("_StarRotation");
        static readonly int FadeId = Shader.PropertyToID("_Fade");
        static readonly int MoonDirId = Shader.PropertyToID("_MoonDir");
        static readonly int MoonSunId = Shader.PropertyToID("_MoonSun");
        static readonly int MoonParamsId = Shader.PropertyToID("_MoonParams");

        GameObject m_Stars, m_Moon;
        Mesh m_StarMesh, m_MoonMesh;
        Material m_StarMaterial, m_MoonMaterial;

        CloudLayer m_Layer;
        Texture2D m_CloudTexture;
        Color32[] m_Pixels;
        float m_BuiltCover = -1f;
        // Downwind distance the clouds have moved, metres (X east, Z north).
        double m_DriftX, m_DriftZ;
        Light m_CookieLight;

        void Awake()
        {
            Shader starShader = Resources.Load<Shader>("Shaders/Stars");
            Shader moonShader = Resources.Load<Shader>("Shaders/Moon");
            if (starShader != null)
            {
                m_StarMaterial = new Material(starShader) { name = "Stars" };
                m_StarMesh = BuildStarMesh();
                m_Stars = CreateLayer("Stars", m_StarMesh, m_StarMaterial);
            }

            if (moonShader != null)
            {
                m_MoonMaterial = new Material(moonShader) { name = "Moon" };
                m_MoonMesh = BuildQuad();
                m_Moon = CreateLayer("Moon", m_MoonMesh, m_MoonMaterial);
            }

            m_Layer = new CloudLayer(CloudTexels);
            m_Pixels = new Color32[CloudTexels * CloudTexels];
            m_CloudTexture = new Texture2D(CloudTexels, CloudTexels, TextureFormat.RGBA32, false, true)
            {
                name = "Cloud layer",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear,
            };
        }

        void OnDestroy()
        {
            Shader.SetGlobalFloat(CloudActiveId, 0f);
            RemoveCookie();
            Destroy(m_Stars);
            Destroy(m_Moon);
            Destroy(m_StarMesh);
            Destroy(m_MoonMesh);
            Destroy(m_StarMaterial);
            Destroy(m_MoonMaterial);
            Destroy(m_CloudTexture);
        }

        GameObject CreateLayer(string name, Mesh mesh, Material material)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            go.SetActive(false);
            return go;
        }

        /// <summary>One quad per star; every corner holds the star's equatorial direction, the UV says which corner.</summary>
        static Mesh BuildStarMesh()
        {
            Star[] stars = NightSky.GenerateStars(StarCount);
            var vertices = new Vector3[stars.Length * 4];
            var uvs = new Vector2[vertices.Length];
            var colours = new Color32[vertices.Length];
            var indices = new int[stars.Length * 6];
            Color blue = new Color(0.72f, 0.82f, 1f), white = Color.white, orange = new Color(1f, 0.8f, 0.58f);
            for (int i = 0; i < stars.Length; i++)
            {
                Star s = stars[i];
                Color tint = s.Colour < 0f ? Color.Lerp(white, blue, -s.Colour) : Color.Lerp(white, orange, s.Colour);
                tint.a = NightSky.StarBrightness(s.Magnitude);
                var dir = new Vector3(s.X, s.Y, s.Z);
                int v = i * 4;
                for (int c = 0; c < 4; c++)
                {
                    vertices[v + c] = dir;
                    colours[v + c] = tint;
                }

                uvs[v] = new Vector2(-1f, -1f);
                uvs[v + 1] = new Vector2(1f, -1f);
                uvs[v + 2] = new Vector2(1f, 1f);
                uvs[v + 3] = new Vector2(-1f, 1f);
                int t = i * 6;
                indices[t] = v;
                indices[t + 1] = v + 1;
                indices[t + 2] = v + 2;
                indices[t + 3] = v;
                indices[t + 4] = v + 2;
                indices[t + 5] = v + 3;
            }

            var mesh = new Mesh { name = "Stars" };
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uvs);
            mesh.SetColors(colours);
            mesh.SetTriangles(indices, 0, false);
            // Drawn around the camera by the shader: never cull it.
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 1e6f);
            return mesh;
        }

        static Mesh BuildQuad()
        {
            var mesh = new Mesh { name = "Moon" };
            mesh.SetVertices(new[] { Vector3.zero, Vector3.zero, Vector3.zero, Vector3.zero });
            mesh.SetUVs(0, new[] { new Vector2(-1f, -1f), new Vector2(1f, -1f), new Vector2(1f, 1f), new Vector2(-1f, 1f) });
            mesh.SetTriangles(new[] { 0, 1, 2, 0, 2, 3 }, 0, false);
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 1e6f);
            return mesh;
        }

        void LateUpdate()
        {
            Camera camera = Camera.main;
            SkyNow sky = SkyPresenter.Sky;
            if (camera == null || sky.UtcMs == 0)
            {
                // No city sky yet (menu, loading): nothing to draw.
                SetActive(m_Stars, false);
                SetActive(m_Moon, false);
                Shader.SetGlobalFloat(CloudActiveId, 0f);
                RemoveCookie();
                return;
            }

            WeatherState weather = SkyPresenter.ShownWeather;
            float cover = Mathf.Clamp01(weather.CloudCover);
            Vector3 at = camera.transform.position;
            UpdateClouds(weather, cover);
            UpdateStars(sky, weather, at);
            UpdateMoon(sky, weather, at);
        }

        // ---------- Cloud layer and shadows ----------

        void UpdateClouds(in WeatherState weather, float cover)
        {
            (double dx, double dz) = CloudLayer.Drift(weather.WindFrom, weather.WindSpeed, Time.unscaledDeltaTime);
            m_DriftX += dx;
            m_DriftZ += dz;

            bool extreme = cover <= 0f || cover >= 1f;
            if (Mathf.Abs(cover - m_BuiltCover) > 0.01f || (extreme && cover != m_BuiltCover))
            {
                BuildCloudTexture(cover);
            }

            Shader.SetGlobalTexture(CloudTexId, m_CloudTexture);
            Shader.SetGlobalVector(CloudMapId, new Vector4(1f / CloudTileMetres,
                (float)Repeat(m_DriftX, CloudTileMetres), (float)Repeat(m_DriftZ, CloudTileMetres), cover));
            Shader.SetGlobalFloat(CloudActiveId, 1f);

            // Shadows only under broken cloud: a clear sky has none and an overcast one is evenly dim.
            Light light = RenderSettings.sun;
            if (m_CookieLight != null && m_CookieLight != light)
            {
                RemoveCookie();
            }

            if (light == null || cover < 0.03f || cover > 0.97f)
            {
                RemoveCookie();
                return;
            }

            light.cookie = m_CloudTexture;
            m_CookieLight = light;
            UniversalAdditionalLightData data = light.GetUniversalAdditionalLightData();
            // The cookie lies across the light's beam, but the clouds are a level layer and their
            // shadows fall on level ground the same shape, only moved. A light at elevation e
            // stretches its cookie along the ground by 1 / sin(e) towards and away from it (the
            // light has no roll, so its right axis is level and its up axis tilts), which drew
            // long streaks under a winter sun (issue #589): shrink the tile along up by sin(e).
            float sinElevation = Mathf.Max(0.05f, -light.transform.forward.y);
            float tileUp = CloudTileMetres * sinElevation;
            data.lightCookieSize = new Vector2(CloudTileMetres, tileUp);
            // Move it by the drift seen along the light's own axes (up's level part is sin(e) long,
            // which is the same shrink).
            Vector3 right = light.transform.right, up = light.transform.up;
            double ox = m_DriftX * right.x + m_DriftZ * right.z;
            double oy = m_DriftX * up.x + m_DriftZ * up.z;
            data.lightCookieOffset = new Vector2((float)Repeat(ox, CloudTileMetres), (float)Repeat(oy, tileUp));
        }

        void BuildCloudTexture(float cover)
        {
            float threshold = m_Layer.Threshold(cover);
            int size = m_Layer.Size;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float density = m_Layer.DensityAt(x, y, threshold);
                    byte light = (byte)(CloudLayer.ShadowTransmission(density, cover) * 255f + 0.5f);
                    m_Pixels[y * size + x] = new Color32(light, light, light, (byte)(density * 255f + 0.5f));
                }
            }

            m_CloudTexture.SetPixels32(m_Pixels);
            m_CloudTexture.Apply(false);
            m_BuiltCover = cover;
        }

        void RemoveCookie()
        {
            if (m_CookieLight != null && m_CookieLight.cookie == m_CloudTexture)
            {
                m_CookieLight.cookie = null;
            }

            m_CookieLight = null;
        }

        static double Repeat(double value, double length) => value - Math.Floor(value / length) * length;

        // ---------- Stars ----------

        void UpdateStars(in SkyNow sky, in WeatherState weather, Vector3 at)
        {
            if (m_Stars == null)
            {
                return;
            }

            float fade = NightSky.StarVisibility(sky.Sun.ElevationDegrees, weather.Visibility);
            SetActive(m_Stars, fade > 0.001f);
            if (fade <= 0.001f)
            {
                return;
            }

            double latitude = SkySession.Latitude, longitude = SkySession.Longitude;
            if (double.IsNaN(latitude) || double.IsNaN(longitude))
            {
                latitude = ClimateCatalog.DefaultLatitude;
                longitude = ClimateCatalog.DefaultLongitude;
            }

            SkyMatrix m = NightSky.EquatorialToWorld(latitude, NightSky.LocalSiderealDegrees(sky.UtcMs, longitude));
            Matrix4x4 rotation = Matrix4x4.identity;
            rotation.m00 = (float)m.M00; rotation.m01 = (float)m.M01; rotation.m02 = (float)m.M02;
            rotation.m10 = (float)m.M10; rotation.m11 = (float)m.M11; rotation.m12 = (float)m.M12;
            rotation.m20 = (float)m.M20; rotation.m21 = (float)m.M21; rotation.m22 = (float)m.M22;
            m_StarMaterial.SetMatrix(StarRotationId, rotation);
            m_StarMaterial.SetFloat(FadeId, fade);
            m_Stars.transform.position = at;
        }

        // ---------- Moon ----------

        void UpdateMoon(in SkyNow sky, in WeatherState weather, Vector3 at)
        {
            if (m_Moon == null)
            {
                return;
            }

            MoonState moon = sky.Moon;
            float elevation = (float)moon.Position.ElevationDegrees;
            float daylight = (float)sky.Daylight;
            // Pale by day, bright by night; gone below the horizon and in fog.
            float opacity = Mathf.InverseLerp(-1f, 1.5f, elevation)
                            * Mathf.InverseLerp(500f, 5000f, weather.Visibility)
                            * Mathf.Lerp(1f, 0.55f, daylight);
            SetActive(m_Moon, opacity > 0.001f);
            if (opacity <= 0.001f)
            {
                return;
            }

            (double sx, double sy, double sz) = NightSky.MoonSunInDiscFrame(moon.Position, sky.Sun);
            var dir = new Vector3((float)moon.Position.DirX, (float)moon.Position.DirY, (float)moon.Position.DirZ);
            m_MoonMaterial.SetVector(MoonDirId, dir.normalized);
            m_MoonMaterial.SetVector(MoonSunId, new Vector4((float)sx, (float)sy, (float)sz, 0f));
            m_MoonMaterial.SetVector(MoonParamsId, new Vector4(
                Mathf.Tan(MoonRadiusDegrees * Mathf.Deg2Rad),
                opacity,
                // Earthshine: faint. At 0.06 the dark side of a crescent stood out brighter than the
                // evening sky around it in a player build (issue #589).
                0.025f * (1f - daylight),
                Mathf.Lerp(1.15f, 0.9f, daylight)));
            m_Moon.transform.position = at;
        }

        static void SetActive(GameObject go, bool active)
        {
            if (go != null && go.activeSelf != active)
            {
                go.SetActive(active);
            }
        }
    }
}
