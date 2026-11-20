using System.IO;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Sky;
using Unity.Entities;

namespace OpenSkylines.Simulation.Sky
{
    /// <summary>
    /// Saves the weather: the <see cref="WeatherNow"/> singleton (this hour,
    /// the day's plan, snow on the ground, forced weather) and the game's
    /// climate-change setting, so a loaded city has the same weather from the
    /// next hour on as the one that was saved. The sun and the moon need
    /// nothing: they follow the clock.
    /// </summary>
    [SaveSection]
    public sealed class WeatherSaveSection : SaveSection
    {
        public override string Id => "sky.weather";
        public override int Version => 1;
        public override int Order => 30;

        public override void Write(SaveWriter w)
        {
            BinaryWriter o = w.Out;
            o.Write(GameSetup.Current.ClimateChange);
            using EntityQuery query = w.EntityManager.CreateEntityQuery(typeof(WeatherNow));
            bool has = query.TryGetSingleton(out WeatherNow now);
            o.Write(has);
            if (!has)
            {
                return;
            }

            WeatherState s = now.State;
            o.Write(s.HourNumber);
            o.Write(s.Temperature);
            o.Write(s.CloudCover);
            o.Write(s.PrecipitationRate);
            o.Write((byte)s.PrecipitationKind);
            o.Write(s.Visibility);
            o.Write(s.WindSpeed);
            o.Write(s.WindGust);
            o.Write(s.WindFrom);
            o.Write(s.Humidity);
            o.Write(s.LightningStrikes);
            o.Write(s.SnowWater);
            o.Write(s.GroundWetness);
            o.Write(s.RecentPrecipitation);
            o.Write((byte)s.Condition);
            o.Write(s.Warming);
            o.Write(s.DayNumber);
            o.Write(s.DayWet);
            o.Write(s.DayStorm);
            o.Write(s.DayFog);
            o.Write(s.RainStartHour);
            o.Write(s.RainHours);
            o.Write(s.DayAmount);
            o.Write(s.DayTemperatureAnomaly);
            o.Write(s.DayWindFactor);
            o.Write(s.DayCloudBase);
            o.Write(s.DayWindFrom);
            o.Write((byte)s.Override);
            o.Write(s.OverrideUntilHour);
        }

        public override void Read(SaveReader r)
        {
            BinaryReader i = r.In;
            GameSetup.Current.ClimateChange = i.ReadBoolean();
            if (!i.ReadBoolean())
            {
                return;
            }

            var s = new WeatherState
            {
                HourNumber = i.ReadInt64(),
                Temperature = i.ReadSingle(),
                CloudCover = i.ReadSingle(),
                PrecipitationRate = i.ReadSingle(),
                PrecipitationKind = (PrecipitationKind)i.ReadByte(),
                Visibility = i.ReadSingle(),
                WindSpeed = i.ReadSingle(),
                WindGust = i.ReadSingle(),
                WindFrom = i.ReadSingle(),
                Humidity = i.ReadSingle(),
                LightningStrikes = i.ReadInt32(),
                SnowWater = i.ReadSingle(),
                GroundWetness = i.ReadSingle(),
                RecentPrecipitation = i.ReadSingle(),
                Condition = (WeatherCondition)i.ReadByte(),
                Warming = i.ReadSingle(),
                DayNumber = i.ReadInt64(),
                DayWet = i.ReadBoolean(),
                DayStorm = i.ReadBoolean(),
                DayFog = i.ReadBoolean(),
                RainStartHour = i.ReadByte(),
                RainHours = i.ReadByte(),
                DayAmount = i.ReadSingle(),
                DayTemperatureAnomaly = i.ReadSingle(),
                DayWindFactor = i.ReadSingle(),
                DayCloudBase = i.ReadSingle(),
                DayWindFrom = i.ReadSingle(),
                Override = (WeatherOverride)i.ReadByte(),
                OverrideUntilHour = i.ReadInt64(),
            };

            // The map is open by now (it reads first): resolve the session's place and climate for it.
            Climate climate = SkySession.Climate;
            EntityManager em = r.EntityManager;
            using EntityQuery query = em.CreateEntityQuery(typeof(WeatherNow));
            if (!query.TryGetSingletonEntity<WeatherNow>(out Entity entity))
            {
                entity = em.CreateEntity(typeof(WeatherNow));
                em.SetName(entity, "WeatherNow");
            }

            em.SetComponentData(entity, new WeatherNow { State = s, SessionVersion = SkySession.Version });
            WeatherReport.Publish(s, climate);
        }

        /// <summary>A save from before the weather: the weather system starts it afresh from the clock.</summary>
        public override void ReadMissing(SaveReader r)
        {
            GameSetup.Current.ClimateChange = false;
        }
    }
}
