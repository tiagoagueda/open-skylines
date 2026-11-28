using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Underground;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Transport;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Underground
{
    /// <summary>
    /// How an underground car park or station was kept dry below the water
    /// table, as its builder chose (issue #572, <see cref="GroundMitigation"/>).
    /// Only on works built with a choice other than <see cref="GroundMitigation.Auto"/>;
    /// none means Auto. Saved by <see cref="GroundMitigationSaveSection"/>.
    /// </summary>
    public struct GroundMitigationChoice : IComponentData
    {
        public GroundMitigation Value;
    }

    /// <summary>
    /// The mitigation of the city's underground works and what it costs (issue
    /// #572): the wet depth of a dig from the groundwater field, the premium on
    /// its price, and whether a car park stands flooded (closed to parking).
    /// </summary>
    public static class UndergroundMitigation
    {
        /// <summary>How a work was kept dry: its <see cref="GroundMitigationChoice"/>, or Auto.</summary>
        public static GroundMitigation Of(EntityManager em, Entity e) =>
            e != Entity.Null && em.Exists(e) && em.HasComponent<GroundMitigationChoice>(e) ? em.GetComponentData<GroundMitigationChoice>(e).Value : GroundMitigation.Auto;

        /// <summary>Records the choice on a work just built (nothing for Auto, or a value the game does not know).</summary>
        public static void Set(EntityManager em, Entity e, GroundMitigation m)
        {
            if (e == Entity.Null || !GroundMitigations.IsKnown(m) || m == GroundMitigation.Auto)
            {
                return;
            }

            if (em.HasComponent<GroundMitigationChoice>(e)) em.SetComponentData(e, new GroundMitigationChoice { Value = m });
            else em.AddComponentData(e, new GroundMitigationChoice { Value = m });
        }

        /// <summary>Every work's choice, by entity index (for the groundwater works, whose sites know their owners by index).</summary>
        public static Dictionary<int, GroundMitigation> ByIndex(EntityManager em)
        {
            var result = new Dictionary<int, GroundMitigation>();
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<GroundMitigationChoice>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<GroundMitigationChoice> choices = query.ToComponentDataArray<GroundMitigationChoice>(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                result[entities[i].Index] = choices[i].Value;
            }

            return result;
        }

        /// <summary>How far a dig to <paramref name="bottomY"/> at (x, z) goes below the water table (millimetres, 0 above it), and how permeable the ground is there (mm a day).</summary>
        public static void WetDig(float x, float z, float bottomY, out long wetDepthMm, out int conductivityMmPerDay)
        {
            wetDepthMm = 0;
            conductivityMmPerDay = 0;
            GroundwaterField field = Utilities.GroundwaterSession.Field;
            if (field == null)
            {
                return;
            }

            long table = field.TableMm(field.CellOf(x, z));
            wetDepthMm = math.max(0L, table - (long)math.round(bottomY * 1000f));
            if (wetDepthMm > 0)
            {
                conductivityMmPerDay = Utilities.GroundwaterWorksSession.Geology.ConductivityMmPerDay(x, z, table / 1000f, bottomY);
            }
        }

        /// <summary>A work's price with its mitigation's premium where its dig to <paramref name="bottomY"/> goes below the table, cents.</summary>
        public static long WithPremium(long buildCents, GroundMitigation m, float x, float z, float bottomY)
        {
            WetDig(x, z, bottomY, out long wet, out int k);
            return GroundMitigations.WithPremium(buildCents, m, wet, k);
        }

        /// <summary>Where the dig of a car park or underground station goes down to, absolute metres, or NaN for a facility that digs nothing.</summary>
        public static float BottomOf(EntityManager em, TransportFacilityType type, float3 position, int levels)
        {
            if (type == null)
            {
                return float.NaN;
            }

            if (type.IsUndergroundStation)
            {
                if (UndergroundStationEditor.Snap(em, type, position, out UndergroundStationEditor.Plan plan))
                {
                    List<UndergroundVolume> volumes = UndergroundStationEditor.Volumes(-1, plan);
                    return volumes.Count > 0 ? volumes[0].Bottom : float.NaN;
                }

                return float.NaN;
            }

            return type.IsUnderground ? position.y - type.DepthBelowGround(levels) : float.NaN;
        }

        /// <summary>
        /// Whether an underground car park stands flooded now (groundwater
        /// rose in it with its pumps stopped): it is closed to parking until it
        /// is pumped dry (issue #572).
        /// </summary>
        public static bool CarParkFlooded(in TransportFacility f)
        {
            TransportFacilityType type = TransportCatalog.Type(f.Type.ToString());
            if (type == null || !type.IsUnderground)
            {
                return false;
            }

            UndergroundVolume v = UndergroundIndex.CarPark(-1, type, f.Position, f.Forward, f.Levels);
            ulong key = GroundwaterWorks.KeyOf(v.Kind, (v.A.X + v.B.X) * 0.5f, (v.A.Z + v.B.Z) * 0.5f, v.Bottom);
            return Utilities.GroundwaterWorksSession.Works.StateOf(key) == WorksWaterState.Flooded;
        }
    }

    /// <summary>
    /// The mitigation chosen for underground car parks and stations (issue
    /// #572): for each one built with a choice, its persistent id and the
    /// choice's byte. After the transport facilities and the stations; a save
    /// without it (from before) has every one as Auto.
    /// </summary>
    [SaveSection]
    public sealed class GroundMitigationSaveSection : SaveSection
    {
        public override string Id => "underground.mitigations";
        public override int Version => 1;

        /// <summary>After the transport facilities (160) and the underground stations.</summary>
        public override int Order => 168;

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            List<Entity> works = w.Owned(ComponentType.ReadOnly<GroundMitigationChoice>());
            w.Out.Write(works.Count);
            foreach (Entity e in works)
            {
                w.WriteEntity(e);
                w.Out.Write((byte)em.GetComponentData<GroundMitigationChoice>(e).Value);
            }
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            int count = r.ReadCount(9, 1_000_000, "the works' mitigations");
            for (int i = 0; i < count; i++)
            {
                Entity e = r.ReadEntity();
                var m = (GroundMitigation)r.In.ReadByte();
                if (e != Entity.Null && em.Exists(e))
                {
                    UndergroundMitigation.Set(em, e, GroundMitigations.IsKnown(m) ? m : GroundMitigation.Auto);
                }
            }
        }
    }
}
