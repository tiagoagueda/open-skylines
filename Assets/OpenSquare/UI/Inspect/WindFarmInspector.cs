using System;
using OpenSquare.Commands;
using OpenSquare.Core.Air;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Sky;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Utilities;
using OpenSquare.Simulation.Utilities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// Inspects a wind farm (issue #246): a click on a turbine shows its wind
    /// at the hub, what the turbines upwind take of it, its site's exposure,
    /// what it gives now and the farm it is cabled to; a click on a farm
    /// substation shows the whole farm (turbines, output now against the wind
    /// and their rating, whether it reaches the grid). Both show what they
    /// cost and their upkeep, and a button to pull them down. Everything
    /// comes from the last power solve (<see cref="UtilityStatus.WindTurbines"/>,
    /// <see cref="UtilityStatus.WindFarms"/>); nothing of its own is kept.
    /// </summary>
    public sealed class WindFarmInspector : IInspector
    {
        public static readonly WindFarmInspector Instance = new WindFarmInspector();

        /// <summary>Half the width of a turbine's tower, metres, for picking.</summary>
        const float TowerHalfWidth = 4f;

        /// <summary>Half the depth of a turbine's rotor and nacelle along the wind, metres, for picking.</summary>
        const float RotorHalfDepth = 6f;

        /// <summary>Height of a farm substation's yard and buildings, metres, for picking.</summary>
        const float SubstationHeight = 10f;

        public bool TryPick(EntityManager em, Ray ray, float groundDistance, out InspectTarget target, out float distance)
        {
            target = default;
            distance = float.MaxValue;
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityFacility>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<UtilityFacility> facilities = query.ToComponentDataArray<UtilityFacility>(Allocator.Temp);
            Vector3 o = ray.origin, d = ray.direction;
            bool groundHit = !float.IsInfinity(groundDistance) && groundDistance > 0f;
            Vector3 groundPoint = groundHit ? ray.GetPoint(groundDistance) : Vector3.zero;
            float ground = groundHit ? groundDistance : float.MaxValue;

            // The rotors face the wind the turbines were last solved with.
            double windFrom = UtilityStatus.Wind.WindFrom * Math.PI / 180.0;
            float wx = (float)Math.Sin(windFrom), wz = (float)Math.Cos(windFrom);
            bool found = false;
            for (int i = 0; i < facilities.Length; i++)
            {
                UtilityFacility f = facilities[i];
                FacilityType type = UtilityCatalog.Facility(f.Type.ToString());
                float t = InspectMaths.Miss;
                if (WindFarms.IsTurbine(type))
                {
                    float y0 = BaseHeight(f.Position, type);
                    float hub = y0 + type.HubHeightM, r = type.RotorDiameterM * 0.5f;
                    float tower = InspectMaths.RayBox(o.x, o.y, o.z, d.x, d.y, d.z, f.Position.x, f.Position.z, 0f, 1f,
                        TowerHalfWidth, TowerHalfWidth, y0, hub);
                    float rotor = InspectMaths.RayBox(o.x, o.y, o.z, d.x, d.y, d.z, f.Position.x, f.Position.z, wx, wz,
                        r, RotorHalfDepth, hub - r, hub + r);
                    t = Nearest(tower, rotor);
                }
                else if (WindFarms.IsSubstation(type))
                {
                    float y0 = f.Position.y, half = Math.Max(1f, type.Size * 0.5f);
                    float fx = math.sin(f.Yaw), fz = math.cos(f.Yaw);
                    t = InspectMaths.RayBox(o.x, o.y, o.z, d.x, d.y, d.z, f.Position.x, f.Position.z, fx, fz, half, half, y0, y0 + SubstationHeight);
                    if (t == InspectMaths.Miss && groundHit && math.distance(new float2(groundPoint.x, groundPoint.z), f.Position.xz) <= half)
                    {
                        t = groundDistance;
                    }
                }
                else
                {
                    continue;
                }

                if (!InspectMaths.InFrontOfGround(t, ground) || t >= distance)
                {
                    continue;
                }

                distance = t;
                target = new InspectTarget(entities[i]);
                found = true;
            }

            return found;
        }

        public bool Exists(EntityManager em, in InspectTarget target) =>
            em.Exists(target.Entity) && em.HasComponent<UtilityFacility>(target.Entity);

        public void Fill(EntityManager em, in InspectTarget target, InspectView view)
        {
            UtilityFacility facility = em.GetComponentData<UtilityFacility>(target.Entity);
            FacilityType type = UtilityCatalog.Facility(facility.Type.ToString());
            if (type == null)
            {
                return;
            }

            if (WindFarms.IsTurbine(type))
            {
                FillTurbine(target.Entity, type, view);
            }
            else
            {
                FillSubstation(target.Entity, type, view);
            }

            UtilityFacilityInspector.SinglePointRows(target.Entity, view);
            NeedsChecklist.Facility(em, target.Entity, facility, type, view);

            long upkeepCents = Difficulty.Upkeep(type.CostCents * UtilityCosts.UpkeepBp(type) / 10_000);
            view.Row(IconKind.Money, Translations.T("Built for {0}; upkeep {1} a year", DisplayUnits.Money(type.CostCents / 100.0), DisplayUnits.Money(upkeepCents / 100.0)));

            float3 at = facility.Position;
            PullDownRow(em, at, view);
        }

        /// <summary>The "pull it down" row of a facility, or why it is not the town's to pull down (issue #818).</summary>
        internal static void PullDownRow(EntityManager em, float3 at, InspectView view)
        {
            bool asState = Core.Politics.GovernanceSession.LocalMay(Core.Politics.Permissions.StateGrid);
            if (UtilityEditor.CheckRemove(em, at, 2f, Core.GameSession.IsScenarioEditor, asState) is string states)
            {
                view.Row(IconKind.Warning, Translations.T(states), null, FactTone.Warning);
                return;
            }

            VisualElement remove = view.Row(IconKind.Bulldoze, Translations.T("Pull it down"));
            remove.Add(Ui.Button("Pull down", () => CommandQueue.Enqueue(new RemoveUtilityCommand(at, 2f) { AsState = asState })));
        }

        static void FillTurbine(Entity e, FacilityType type, InspectView view)
        {
            bool offshore = WindFarms.IsOffshore(type);
            view.Title(IconKind.Wind, Translations.T(type.Name),
                Translations.T("Hub {0} up, rotor {1} across", DisplayUnits.Height(type.HubHeightM), DisplayUnits.Length(type.RotorDiameterM)));

            UtilityStatus.Facilities.TryGetValue(e, out FacilityStatus status);
            bool solved = UtilityStatus.WindTurbines.TryGetValue(e, out WindTurbineStatus turbine);
            view.Row(IconKind.PowerLine, Translations.T("Now: {0}, of {1} in this wind", Megawatts(status.Output), Megawatts(status.Available)),
                Translations.T("Rated {0}. The power solver takes what the grid needs, up to what the wind at the hub gives.", Megawatts(type.Capacity)));
            if (!solved)
            {
                view.Note(Translations.T("Not yet solved: its wind shows after the next power solve."));
                return;
            }

            WindTurbineReading reading = turbine.Reading;
            view.Row(IconKind.Wind, Translations.T("Wind at the hub: {0}, from the {1}", Speed(reading.Speed), WindFrom(UtilityStatus.Wind.WindFrom)),
                Translations.T("The hour's mean wind at the height of its hub: nothing below {0}, full output from {1}, stopped from {2}.",
                    Speed(WindField.CutInSpeed), Speed(WindField.RatedSpeed), Speed(WindField.CutOutSpeed)));
            if (reading.WakePermille < 1000)
            {
                view.Row(IconKind.Wind, Translations.T("The turbines upwind take {0} % of its wind", DisplayUnits.Number((1000 - reading.WakePermille) / 10.0, "0.#")),
                    Translations.T("Each turbine leaves a wake of slower air downwind; space them further apart along the wind to lose less."), FactTone.Warning);
            }

            if (offshore)
            {
                view.Row(IconKind.Water, Translations.T("At sea: the wind blows a fifth stronger than on land"));
            }
            else
            {
                float exposure = WindFarms.Exposure(turbine.ReliefMetres);
                int change = (int)Math.Round((exposure - 1f) * 100f);
                if (change > 0)
                {
                    view.Row(IconKind.Mountain, Translations.T("Stands {0} above the ground round it: {1} % more wind", DisplayUnits.Height(turbine.ReliefMetres), change),
                        Translations.T("Measured against the mean of the ground within {0}.", DisplayUnits.Length(WindFarms.ReliefRadius)));
                }
                else if (change < 0)
                {
                    view.Row(IconKind.Mountain, Translations.T("Stands {0} below the ground round it: {1} % less wind", DisplayUnits.Height(-turbine.ReliefMetres), -change),
                        Translations.T("Measured against the mean of the ground within {0}.", DisplayUnits.Length(WindFarms.ReliefRadius)), FactTone.Warning);
                }
            }

            float speed = reading.Speed;
            if (speed >= WindField.CutOutSpeed)
            {
                view.Row(IconKind.Warning, Translations.T("Stopped: the wind is too strong."), null, FactTone.Warning);
            }
            else if (speed < WindField.CutInSpeed)
            {
                view.Row(IconKind.Wind, Translations.T("Too little wind to turn."));
            }

            if (turbine.Farm == Entity.Null)
            {
                view.Row(IconKind.Warning, Translations.T("Not cabled to a wind farm substation: draw a 30 kV array cable to one."), null, FactTone.Warning);
                return;
            }

            UtilityStatus.WindFarms.TryGetValue(turbine.Farm, out WindFarmSummary farm);
            view.Row(IconKind.Transformer, Translations.T("In a wind farm of {0} turbines: {1} now of {2}", farm.Turbines, Megawatts(farm.OutputWatts), Megawatts(farm.RatedWatts)));
            if (status.Available > 0 && status.Output <= 0)
            {
                view.Row(IconKind.Warning, Translations.T("It gives nothing to the grid: its farm's substation is not joined to a line, or nothing needs the power."), null, FactTone.Warning);
            }
        }

        static void FillSubstation(Entity e, FacilityType type, InspectView view)
        {
            UtilityStatus.WindFarms.TryGetValue(e, out WindFarmSummary farm);
            view.Title(IconKind.Transformer, Translations.T(type.Name), Translations.T("Wind farm of {0} turbines", farm.Turbines));

            view.Row(IconKind.PowerLine, Translations.T("Now: {0}, of {1} in this wind", Megawatts(farm.OutputWatts), Megawatts(farm.AvailableWatts)),
                Translations.T("Rated {0}. The power solver takes what the grid needs, up to what the wind at the hub gives.", Megawatts(farm.RatedWatts)));
            if (farm.RatedWatts > 0)
            {
                view.Row(IconKind.Wind, Translations.T("The wind lets the farm give {0} % of its rating now", DisplayUnits.Number(100.0 * farm.AvailableWatts / farm.RatedWatts, "0")),
                    Translations.T("Wind: {0}, from the {1}, measured {2} above the ground.", Speed(UtilityStatus.Wind.WindSpeed), WindFrom(UtilityStatus.Wind.WindFrom), DisplayUnits.Height(10)));
            }

            if (farm.RatedWatts > type.Capacity)
            {
                view.Row(IconKind.Warning, Translations.T("Its turbines together are rated above its {0}: build another substation, or fewer turbines.", Megawatts(type.Capacity)),
                    null, FactTone.Warning);
            }

            UtilityStatus.Facilities.TryGetValue(e, out FacilityStatus status);
            if (status.Tripped)
            {
                view.Row(IconKind.Warning, Translations.T("Tripped: more passed through it than it can carry."), null, FactTone.Warning);
            }

            if (farm.Turbines == 0)
            {
                view.Row(IconKind.Warning, Translations.T("No turbines are cabled to it yet: draw 30 kV array cables from the turbines to it."), null, FactTone.Warning);
            }
            else if (farm.AvailableWatts > 0 && farm.OutputWatts <= 0)
            {
                view.Row(IconKind.Warning, Translations.T("It gives nothing to the grid: join it to a {0} line, or nothing needs the power.", Kilovolts(type.Rating)), null, FactTone.Warning);
            }

            view.Note(Translations.T("Turbines are cabled to its 30 kV side; its other side takes a {0} line to the grid.", Kilovolts(type.Rating)));
        }

        /// <summary>Where a turbine's model starts: the ground, or the sea's surface offshore (as the utility view draws it).</summary>
        static float BaseHeight(float3 at, FacilityType type)
        {
            float y = MapSession.HasMap ? MapSession.GroundHeight(at.x, at.z) : at.y;
            if (WindFarms.IsOffshore(type) && MapSession.HasMap && MapSession.Current.IsWater(at.xz))
            {
                y = math.max(y, MapSession.Current.WaterSurfaceAt(at.xz));
            }

            return y;
        }

        static float Nearest(float a, float b)
        {
            if (a == InspectMaths.Miss) return b;
            if (b == InspectMaths.Miss) return a;
            return Math.Min(a, b);
        }

        static string Megawatts(long watts) => DisplayUnits.Number(watts / 1_000_000.0, "0.0") + " MW";

        static string Kilovolts(ushort rating) => DisplayUnits.Number(rating / 10.0, "0") + " kV";

        static string Speed(float metresPerSecond) => DisplayUnits.Speed(metresPerSecond * 3.6);

        /// <summary>The direction the wind comes from, to the nearest of eight points.</summary>
        static string WindFrom(float degrees)
        {
            switch (AirPollution.CompassPoint(degrees) / 2 % 8)
            {
                case 0: return Translations.T("north");
                case 1: return Translations.T("north-east");
                case 2: return Translations.T("east");
                case 3: return Translations.T("south-east");
                case 4: return Translations.T("south");
                case 5: return Translations.T("south-west");
                case 6: return Translations.T("west");
                default: return Translations.T("north-west");
            }
        }
    }
}
