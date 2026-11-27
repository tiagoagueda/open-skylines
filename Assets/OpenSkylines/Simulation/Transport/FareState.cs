using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// The fares the player set (see <see cref="FarePolicy"/>), on the
    /// <see cref="TransportNetworks"/> singleton; absent until they set any.
    /// Saved with the transport network (<see cref="TransportSaveSection"/>).
    /// </summary>
    public struct FareSettings : IComponentData
    {
        public bool Custom;
        public long SingleCents;
        public long MonthlyPassCents;
        public long PerZoneCents;
        public float2 ZoneCentre;

        /// <summary>Changes on every edit, so readers know to rebuild their fares.</summary>
        public uint Version;
    }

    /// <summary>A fare zone ring on the <see cref="TransportNetworks"/> singleton: its outer radius, metres, innermost first.</summary>
    [InternalBufferCapacity(0)]
    public struct FareZoneRing : IBufferElementData
    {
        public float Radius;
    }

    /// <summary>Reads and writes the player's fares; called by the fare command and the systems that charge fares.</summary>
    public static class FareState
    {
        static Entity Networks(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<TransportNetworks>());
            return q.TryGetSingletonEntity<TransportNetworks>(out Entity e) ? e : Entity.Null;
        }

        /// <summary>The player's fares, or null when they set none.</summary>
        public static FarePolicy Policy(EntityManager em)
        {
            Entity e = Networks(em);
            if (e == Entity.Null || !em.HasComponent<FareSettings>(e))
            {
                return null;
            }

            FareSettings s = em.GetComponentData<FareSettings>(e);
            var p = new FarePolicy { Custom = s.Custom, SingleCents = s.SingleCents, MonthlyPassCents = s.MonthlyPassCents, PerZoneCents = s.PerZoneCents };
            if (em.HasBuffer<FareZoneRing>(e))
            {
                DynamicBuffer<FareZoneRing> rings = em.GetBuffer<FareZoneRing>(e, true);
                if (rings.Length > 0)
                {
                    p.Zones = new FareZones { CentreX = s.ZoneCentre.x, CentreZ = s.ZoneCentre.y };
                    foreach (FareZoneRing r in rings)
                    {
                        p.Zones.Rings.Add(r.Radius);
                    }
                }
            }

            return p;
        }

        /// <summary>The version of the player's fares; 0 before any.</summary>
        public static uint Version(EntityManager em)
        {
            Entity e = Networks(em);
            return e != Entity.Null && em.HasComponent<FareSettings>(e) ? em.GetComponentData<FareSettings>(e).Version : 0u;
        }

        /// <summary>The fares in force: the ruleset's, with the player's over them.</summary>
        public static FareRules Effective(EntityManager em, FareRules ruleset)
        {
            FarePolicy p = Policy(em);
            return p == null ? ruleset : p.Apply(ruleset);
        }

        /// <summary>Back to the ruleset's fares and no zones (a loaded game that set none).</summary>
        public static void Clear(EntityManager em)
        {
            Entity e = Networks(em);
            if (e == Entity.Null)
            {
                return;
            }

            if (em.HasComponent<FareSettings>(e))
            {
                em.RemoveComponent<FareSettings>(e);
            }

            if (em.HasBuffer<FareZoneRing>(e))
            {
                em.RemoveComponent<FareZoneRing>(e);
            }
        }

        /// <summary>Stores the player's fares (checked by the caller).</summary>
        public static void Set(EntityManager em, FarePolicy p)
        {
            Entity e = TransportEditor.GetOrCreateNetworks(em);
            uint version = em.HasComponent<FareSettings>(e) ? em.GetComponentData<FareSettings>(e).Version : 0u;
            var s = new FareSettings
            {
                Custom = p.Custom,
                SingleCents = p.SingleCents,
                MonthlyPassCents = p.MonthlyPassCents,
                PerZoneCents = p.PerZoneCents,
                ZoneCentre = p.Zones == null ? float2.zero : new float2(p.Zones.CentreX, p.Zones.CentreZ),
                Version = version + 1,
            };
            if (em.HasComponent<FareSettings>(e))
            {
                em.SetComponentData(e, s);
            }
            else
            {
                em.AddComponentData(e, s);
            }

            DynamicBuffer<FareZoneRing> rings = em.HasBuffer<FareZoneRing>(e) ? em.GetBuffer<FareZoneRing>(e) : em.AddBuffer<FareZoneRing>(e);
            rings.Clear();
            if (p.Zones != null)
            {
                foreach (float r in p.Zones.Rings)
                {
                    rings.Add(new FareZoneRing { Radius = r });
                }
            }
        }

        /// <summary>
        /// Why the player may not set fares (English, marked for translation),
        /// or null: whoever runs the buses by the ruleset's
        /// <c>networks.transit</c> sets them. The scenario editor always may.
        /// </summary>
        public static string OwnerReason(bool editor) => editor ? null : TransportEditor.OwnerReason(TransportRules.Current.BusOwner);
    }
}
