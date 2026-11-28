using System.Collections.Generic;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// The rivers in the utility solve (issue #393): the weather moves them
    /// on (<see cref="RiverFlowSession"/>), producers with
    /// <see cref="OutputProfile.RiverFlow"/> read the flow at their own site,
    /// spills are diluted by the river they go into, and what intakes take
    /// and works and outfalls let out goes back into the rivers.
    /// </summary>
    public partial class UtilitySystem
    {
        /// <summary>Adds this solve's weather to the rivers: rain and melting snow, and the warmth.</summary>
        void AdvanceRivers(EntityManager em, long now, long elapsedMs, in WeatherSample weather)
        {
            double water = weather.RainMmPerHour;
            double rainOnWater = water, humidity = 0.7, wind = 3;
            if (!TestWeather.HasValue && m_Weather.TryGetSingleton(out WeatherNow w))
            {
                float rain = w.State.PrecipitationKind == PrecipitationKind.Snow ? 0f : math.max(0f, w.State.PrecipitationRate);
                float melt = w.State.SnowWater > 0f && w.State.Temperature > 0f ? math.min(w.State.SnowWater, 0.15f * w.State.Temperature) : 0f;
                water = rain + melt;
                rainOnWater = math.max(0f, w.State.PrecipitationRate);   // snow falling on a reservoir melts into it
                humidity = w.State.Humidity;
                wind = w.State.WindSpeed;
            }

            RiverFlowSession.AddWeather(em, now, elapsedMs, water, weather.TemperatureC);

            // Dams (issues #394, #395): building stages, the reservoirs' water account, what each chain lets out below.
            DamSession.Step(now, elapsedMs, new DamWeather(rainOnWater, weather.TemperatureC, humidity, wind), em);

            // River floods (issue #344): rivers over their banks once they have moved on, before the walls are checked against the water.
            RiverFloodSession.Step(now);

            // Waterworks (issue #38): high waters rise and fall with the tide; flood walls and levees overtopped or breached.
            // Coastal floods coming (issue #345): forecasts, warnings, gates closed, shelter; before the high waters move.
            OpenSkylines.Simulation.Disasters.CoastalFloodSession.Step(em, now);
            WaterworksSession.Step(now, elapsedMs);

            // Ponds left behind flood defences (#571): rain fills them, the sun and the ground take a little; storm pumps drain them (SolveDrainage).
            if (MapSession.HasMap) MapSession.Current.PlayWater.StepPonds(elapsedMs / 1000d, water);
        }

        /// <summary>Each river producer's share of its capacity from the river at its site, thousandths; producers with no river line near keep the stand-in season.</summary>
        static Dictionary<Entity, int> RiverPermilles(List<FacilityRef> facilities)
        {
            var result = new Dictionary<Entity, int>();
            if (RiverFlowSession.Current == null) return result;
            foreach (FacilityRef f in facilities)
            {
                if (f.Type.Role != FacilityRole.Producer || f.Type.Output != OutputProfile.RiverFlow) continue;
                if (RiverFlowSession.TryFlowAt(f.Data.Position.x, f.Data.Position.z, RiverIntakes.SiteReachM + f.Type.Size * 0.5f, out double m3s))
                {
                    result[f.Entity] = RiverIntakes.Permille(f.Type, m3s);
                }
            }

            return result;
        }

        /// <summary>
        /// What goes into and out of the rivers until the next solve: water
        /// intakes take what they gave (their output), sewage works let out
        /// what they treated and spilled, storm outfalls and basins what they
        /// released.
        /// </summary>
        static void SetRiverExchanges(List<FacilityRef> facilities, Dictionary<Entity, int> waterSource, long[] sourceOutput, DrainageOutcome drainage)
        {
            RiverFlow flow = RiverFlowSession.Current;
            if (flow == null) return;

            var exchanges = new List<RiverExchange>();
            foreach (FacilityRef f in facilities)
            {
                long mlPerS = 0;
                if (f.Type.Kind == UtilityKind.Water && f.Type.Output == OutputProfile.RiverFlow &&
                    waterSource.TryGetValue(f.Entity, out int si) && sourceOutput[si] > 0)
                {
                    mlPerS = -sourceOutput[si];
                }
                else if (drainage.Facilities.TryGetValue(f.Entity, out FacilityStatus st))
                {
                    if (f.Type.Kind == UtilityKind.Sewage && f.Type.Role == FacilityRole.Treatment) mlPerS = st.Output + st.Overflow;
                    else if (f.Type.Kind == UtilityKind.Storm && f.Type.Role == FacilityRole.Outfall && !drainage.OutfallsIntoPonds.Contains(f.Entity)) mlPerS = st.Output;   // into a pond (#571): not the river
                    else if (f.Type.Kind == UtilityKind.Storm && f.Type.Role == FacilityRole.Basin && st.ReleasedTo == BasinOutlet.Water) mlPerS = st.Released;
                }

                if (mlPerS == 0) continue;
                int reach = flow.ReachAt(f.Data.Position.x, f.Data.Position.z, RiverIntakes.SiteReachM + f.Type.Size * 0.5f);
                if (reach >= 0) exchanges.Add(new RiverExchange(reach, mlPerS / 1e6d));
            }

            // Canals (#571): what they take at their first point and give back at their last, storm water included.
            WaterworksSession.Current?.AddRiverExchanges((x, z) => flow.ReachAt(x, z, RiverIntakes.SiteReachM), exchanges);
            Zoning.IrrigationSession.AddRiverTakes(exchanges);   // irrigation intakes (#398)
            HydroSession.AddPumpExchanges(exchanges, flow);   // pumped storage lifts its water from the river at the dam (#396)
            RiverFloodSession.AddExchanges(exchanges);   // floods coming down from beyond the map (#344)
            RiverFlowSession.SetExchanges(exchanges);
        }

        /// <summary>The flow of the river a spill at a point goes into, m³/s; 0 (the pollution model's reference flow) where there is none.</summary>
        static float DilutionAt(float x, float z) =>
            RiverFlowSession.TryFlowAt(x, z, SurfaceWaterPollution.ReachM, out double m3s) ? (float)m3s : 0f;
    }
}
