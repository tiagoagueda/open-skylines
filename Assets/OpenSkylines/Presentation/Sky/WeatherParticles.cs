using OpenSkylines.Core.Sky;
using UnityEngine;

namespace OpenSkylines.Presentation.Sky
{
    /// <summary>
    /// Rain and snow around the camera: a box of falling streaks or flakes
    /// that follows the view, as dense as the precipitation rate, slanted by
    /// the wind, at real fall speeds (rain about 7 m/s, snow about 1 m/s).
    /// Only the air near the camera holds particles; farther off, the fog
    /// from the visibility does the work.
    /// </summary>
    public sealed class WeatherParticles : MonoBehaviour
    {
        const float BoxSize = 90f;
        const float BoxHeight = 50f;

        ParticleSystem m_Rain, m_Snow;
        Material m_RainMaterial, m_SnowMaterial;

        void Awake()
        {
            Shader shader = Resources.Load<Shader>("Shaders/Precipitation");
            m_RainMaterial = new Material(shader) { name = "Rain" };
            m_RainMaterial.SetFloat("_Streak", 1f);
            m_SnowMaterial = new Material(shader) { name = "Snow" };
            m_SnowMaterial.SetFloat("_Streak", 0f);
            m_Rain = Create("Rain", m_RainMaterial, true);
            m_Snow = Create("Snow", m_SnowMaterial, false);
        }

        void OnDestroy()
        {
            Destroy(m_RainMaterial);
            Destroy(m_SnowMaterial);
        }

        ParticleSystem Create(string name, Material material, bool rain)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            ParticleSystem.MainModule main = ps.main;
            main.loop = true;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startLifetime = rain ? 1.4f : 12f;
            main.startSpeed = 0f;
            main.startSize = rain ? 0.035f : 0.12f;
            main.startColor = rain ? new Color(0.75f, 0.8f, 0.88f, 0.45f) : new Color(1f, 1f, 1f, 0.9f);
            main.maxParticles = rain ? 12000 : 9000;
            main.gravityModifier = 0f;

            ParticleSystem.EmissionModule emission = ps.emission;
            emission.rateOverTime = 0f;

            ParticleSystem.ShapeModule shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(BoxSize, 1f, BoxSize);

            ParticleSystem.VelocityOverLifetimeModule velocity = ps.velocityOverLifetime;
            velocity.enabled = true;
            velocity.space = ParticleSystemSimulationSpace.World;
            velocity.x = 0f;
            velocity.y = rain ? -7f : -1.1f;
            velocity.z = 0f;

            if (!rain)
            {
                ParticleSystem.NoiseModule noise = ps.noise;
                noise.enabled = true;
                noise.strength = 0.6f;
                noise.frequency = 0.4f;
            }

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            if (rain)
            {
                renderer.renderMode = ParticleSystemRenderMode.Stretch;
                renderer.velocityScale = 0.06f;
                renderer.lengthScale = 1f;
            }
            else
            {
                renderer.renderMode = ParticleSystemRenderMode.Billboard;
            }

            return ps;
        }

        void LateUpdate()
        {
            Camera camera = Camera.main;
            if (camera == null || !WeatherReport.HasWeather)
            {
                Set(m_Rain, 0f, Vector3.zero, Vector3.zero);
                Set(m_Snow, 0f, Vector3.zero, Vector3.zero);
                return;
            }

            WeatherState w = SkyPresenter.ShownWeather;
            // The box sits a little ahead of the camera and above where it looks.
            Transform cam = camera.transform;
            Vector3 centre = cam.position + cam.forward * (BoxSize * 0.35f) + Vector3.up * (BoxHeight * 0.5f);

            // Wind blows the drops along with it: towards where it blows to.
            float to = (w.WindFrom + 180f) * Mathf.Deg2Rad;
            Vector3 wind = new Vector3(Mathf.Sin(to), 0f, Mathf.Cos(to)) * Mathf.Min(w.WindSpeed, 25f);

            float rate = w.PrecipitationRate;
            float rain = w.PrecipitationKind == PrecipitationKind.Rain ? rate : w.PrecipitationKind == PrecipitationKind.Sleet ? rate * 0.6f : 0f;
            float snow = w.PrecipitationKind == PrecipitationKind.Snow ? rate : w.PrecipitationKind == PrecipitationKind.Sleet ? rate * 0.4f : 0f;

            // Drops per second over the box: heavier rain, more drops (capped by the particle budget).
            Set(m_Rain, Mathf.Min(8000f, rain * 900f), centre, wind * 0.9f);
            Set(m_Snow, Mathf.Min(750f, snow * 350f), centre, wind * 0.5f);
        }

        static void Set(ParticleSystem ps, float perSecond, Vector3 centre, Vector3 wind)
        {
            if (ps == null)
            {
                return;
            }

            ParticleSystem.EmissionModule emission = ps.emission;
            emission.rateOverTime = perSecond;
            if (perSecond <= 0.01f)
            {
                if (ps.isEmitting)
                {
                    ps.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                }

                return;
            }

            ps.transform.position = centre;
            ParticleSystem.VelocityOverLifetimeModule velocity = ps.velocityOverLifetime;
            velocity.x = wind.x;
            velocity.z = wind.z;
            if (!ps.isPlaying)
            {
                ps.Play(true);
            }
        }
    }
}
