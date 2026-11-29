using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Audio
{
    /// <summary>
    /// Cranes and drills at the building and demolition sites near the camera
    /// (issue #794; the rules are <see cref="SiteSoundRules"/>). A package
    /// gives <c>site.crane</c> or <c>site.drill</c> a file of its own or
    /// silences it with an empty list; without one the loop is synthesised
    /// (<see cref="SiteSynth"/>). Reads the buildings only.
    /// </summary>
    public sealed partial class AlertSoundPlayer
    {
        readonly LoopVoices m_Cranes = new LoopVoices(SiteSoundRules.CraneVoices);
        readonly LoopVoices m_Drills = new LoopVoices(SiteSoundRules.DrillVoices);
        World m_SiteWorld;
        EntityQuery m_BuildingSites, m_DemolitionSites, m_SiteClock;

        static readonly AudioClip[] s_SiteClips = new AudioClip[2];

        static AudioClip SiteClip(string id)
        {
            SiteSoundKind kind = id == SiteSoundRules.Crane ? SiteSoundKind.Crane : SiteSoundKind.Drill;
            ref AudioClip clip = ref s_SiteClips[(int)kind];
            if (clip == null)
            {
                float[] samples = SiteSynth.Render(kind);
                clip = AudioClip.Create(id + " (synthesised)", samples.Length, 1, SiteSynth.SampleRate, false);
                clip.SetData(samples, 0);
                clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
            }

            return clip;
        }

        void LookAtSites(World world, float3 at, float2 right)
        {
            if (m_SiteWorld != world)
            {
                m_SiteWorld = world;
                EntityManager em = world.EntityManager;
                m_BuildingSites = em.CreateEntityQuery(ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<UnderConstruction>());
                m_DemolitionSites = em.CreateEntityQuery(ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<UnderDemolition>());
                m_SiteClock = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            }

            if (m_SiteClock.TryGetSingleton(out SimClock clock) && SiteSoundRules.Working(clock.MsOfDay / (float)GameCalendar.MsPerHour))
            {
                OfferSites(m_BuildingSites, false, clock.CalendarMs, at, right);
                OfferSites(m_DemolitionSites, true, clock.CalendarMs, at, right);
            }

            Hand(m_Cranes, _ => SiteSoundRules.Crane);
            Hand(m_Drills, _ => SiteSoundRules.Drill);
        }

        void OfferSites(EntityQuery query, bool demolition, long calendarMs, float3 at, float2 right)
        {
            if (query.IsEmptyIgnoreFilter) return;
            float reach = math.max(SiteSoundRules.CraneRange, SiteSoundRules.DrillRange);
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            double now = Time.unscaledTimeAsDouble;
            for (int i = 0; i < buildings.Length; i++)
            {
                Building b = buildings[i];
                var position = new float3(b.Footprint.Centre.x, b.GroundLevel, b.Footprint.Centre.y);
                if (math.distancesq(position, at) > reach * reach) continue;

                SiteLook look;
                if (demolition)
                {
                    UnderDemolition work = m_SiteWorld.EntityManager.GetComponentData<UnderDemolition>(entities[i]);
                    look = SiteStages.Demolition(b.SiteShape, work.Progress(calendarMs), work.StandingHeight);
                }
                else
                {
                    look = SiteStages.Construction(b.SiteShape, m_SiteWorld.EntityManager.GetComponentData<UnderConstruction>(entities[i]).Progress(calendarMs));
                }

                int site = entities[i].Index;
                if (SiteSoundRules.HasCrane(look) && SiteSoundRules.InBurst(SiteSoundKind.Crane, site, now) &&
                    Hear(site, position, at, right, SiteSoundRules.CraneLoudness, SiteSoundRules.CraneNear, SiteSoundRules.CraneRange, out HeardVehicle crane))
                {
                    m_Cranes.Mixer.Offer(crane);
                }

                float drilling = SiteSoundRules.Drilling(look);
                if (drilling > 0f && SiteSoundRules.InBurst(SiteSoundKind.Drill, site, now) &&
                    Hear(site, position, at, right, SiteSoundRules.DrillLoudness * drilling, SiteSoundRules.DrillNear, SiteSoundRules.DrillRange, out HeardVehicle drill))
                {
                    m_Drills.Mixer.Offer(drill);
                }
            }
        }
    }
}
