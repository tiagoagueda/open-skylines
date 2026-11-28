using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using Unity.Entities;

namespace OpenSkylines.Simulation.Zoning
{
    /// <summary>
    /// Zoned buildings in saved games: each building with its plot, footprint,
    /// asset, uses and storeys; the building or demolition site on it with its
    /// timers; its firm premises (the site id the economy's firms refer to, and
    /// the firm in it); when its power, water and sewage outages began; and
    /// which of those networks ever reached it (version 2, <see cref="UtilityHookup"/>);
    /// the year it went up, for its style's era (version 3, <see cref="Building.BuiltYear"/>);
    /// for a redevelopment's demolition, the zone the bigger building goes up
    /// under and the floor area it replaces (version 4, <see cref="UnderDemolition.RedevelopZone"/>);
    /// its real outline when it is not a rectangle (version 5, <see cref="FootprintPoint"/>, issue #263);
    /// its condition, last renovation and whether it is abandoned (version 6, <see cref="BuildingCondition"/>, issue #269);
    /// its owner, since when, for what price, and the owner's account (version 7, <see cref="BuildingOwner"/>, issue #274).
    /// The registry's version and next site id come back too, so site ids stay
    /// unique and stable. Plots are derived from the buildings and rebuilt; the
    /// utility consumer is derived from the building and added again.
    /// </summary>
    [SaveSection]
    public sealed class BuildingSaveSection : SaveSection
    {
        public override string Id => "zoning.buildings";
        public override int Version => 7;

        /// <summary>After the economy (400), whose firms name these buildings' premises by site id.</summary>
        public override int Order => 410;

        public override ComponentType[] OwnedComponents => new[] { ComponentType.ReadOnly<Building>() };

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            using (EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<BuildingRegistry>()))
            {
                bool hasRegistry = query.TryGetSingleton(out BuildingRegistry registry);
                w.Out.Write(hasRegistry);
                if (hasRegistry)
                {
                    w.Out.Write(registry.Version);
                    w.Out.Write(registry.NextSiteId);
                }
            }

            List<Entity> buildings = w.Owned(ComponentType.ReadOnly<Building>());
            w.Out.Write(buildings.Count);
            foreach (Entity e in buildings)
            {
                w.WriteOwned(e);
                WriteBuilding(w, em.GetComponentData<Building>(e));

                bool building = em.HasComponent<UnderConstruction>(e);
                w.Out.Write(building);
                if (building)
                {
                    UnderConstruction site = em.GetComponentData<UnderConstruction>(e);
                    w.Out.Write(site.StartMs);
                    w.Out.Write(site.EndMs);
                }

                bool demolishing = em.HasComponent<UnderDemolition>(e);
                w.Out.Write(demolishing);
                if (demolishing)
                {
                    UnderDemolition work = em.GetComponentData<UnderDemolition>(e);
                    w.Out.Write(work.StartMs);
                    w.Out.Write(work.EndMs);
                    w.Out.Write(work.StandingHeight);
                    w.Out.Write(work.RedevelopZone);
                    w.Out.Write(work.RedevelopFromFloorArea);
                }

                bool premises = em.HasComponent<FirmSiteSlot>(e);
                w.Out.Write(premises);
                if (premises)
                {
                    FirmSiteSlot slot = em.GetComponentData<FirmSiteSlot>(e);
                    w.Out.Write(slot.Id);
                    w.Out.Write(slot.FirmId);
                }

                // Only the outage start times carry over: the rest of the service is the next solve's.
                bool served = em.HasComponent<UtilityService>(e);
                w.Out.Write(served);
                if (served)
                {
                    UtilityService s = em.GetComponentData<UtilityService>(e);
                    w.Out.Write(s.PowerOutageSinceMs);
                    w.Out.Write(s.WaterOutageSinceMs);
                    w.Out.Write(s.SewageOutageSinceMs);
                }

                // Which networks ever reached it, and which it was warned of (Missing is the next solve's).
                bool hooked = em.HasComponent<UtilityHookup>(e);
                w.Out.Write(hooked);
                if (hooked)
                {
                    HookupState h = em.GetComponentData<UtilityHookup>(e).State;
                    w.Out.Write((byte)h.Ever);
                    w.Out.Write((byte)h.Warned);
                    w.Out.Write(h.Seen);
                    w.Out.Write(h.SinceMs);
                }

                // Its real outline when not a rectangle (version 5, issue #263): the points in ring order.
                if (em.HasBuffer<FootprintPoint>(e))
                {
                    DynamicBuffer<FootprintPoint> outline = em.GetBuffer<FootprintPoint>(e, true);
                    w.Out.Write(outline.Length);
                    for (int k = 0; k < outline.Length; k++)
                    {
                        w.Write(outline[k].Position);
                        w.Out.Write(outline[k].Ring);
                        w.Out.Write(outline[k].Hole);
                    }
                }
                else w.Out.Write(0);

                // Its state of repair (version 6, issue #269); a building not yet looked at has none.
                bool kept = em.HasComponent<BuildingCondition>(e);
                w.Out.Write(kept);
                if (kept)
                {
                    BuildingCondition c = em.GetComponentData<BuildingCondition>(e);
                    w.Out.Write(c.ConditionPermille);
                    w.Out.Write(c.RenovatedYear);
                    w.Out.Write(c.Abandoned);
                }

                // Its owner (version 7, issue #274); a building not yet looked at has none.
                bool owned = em.HasComponent<BuildingOwner>(e);
                w.Out.Write(owned);
                if (owned)
                {
                    BuildingOwner o = em.GetComponentData<BuildingOwner>(e);
                    w.Out.Write((byte)o.Kind);
                    w.Out.Write(o.OwnerId);
                    w.Out.Write(o.SinceDay);
                    w.Out.Write(o.PriceCents);
                    w.Out.Write(o.BalanceCents);
                    w.Out.Write(o.RentCents);
                    w.Out.Write(o.PremisesRentCents);
                    w.Out.Write(o.CostsCents);
                }
            }
        }

        static void WriteBuilding(SaveWriter w, in Building b)
        {
            WriteRect(w, b.Plot);
            w.Out.Write(b.PlotKey);
            WriteRect(w, b.Footprint);
            w.Out.Write(b.GroundLevel);
            w.Out.Write(b.Zone);
            w.Out.Write(b.Floors);
            w.Out.Write(b.BasementLevels);
            w.Out.Write(b.GroundFloorHeight);
            w.Out.Write(b.UpperFloorHeight);
            w.Out.Write(b.BasementLevelHeight);
            w.Out.Write(b.RoofHeight);
            w.Out.Write((byte)b.Roof);
            w.Out.Write(b.HousingArea);
            w.Out.Write(b.ShopsArea);
            w.Out.Write(b.OfficesArea);
            w.Out.Write(b.IndustryArea);
            w.Out.Write(b.FarmingArea);
            w.Out.Write(b.BasementArea);
            w.Out.Write(b.Homes);
            w.Out.Write(b.Jobs);
            w.Out.Write(b.ParkingRequired);
            w.Out.Write(b.ParkingSurface);
            w.Out.Write(b.ParkingUnderground);
            w.Out.Write(b.StyleSeed);
            w.Out.Write(b.BuildDays);
            w.Out.Write(b.AssetKey);
            w.Out.Write(b.BuiltYear);
        }

        static Building ReadBuilding(SaveReader r) => new Building
        {
            Plot = ReadRect(r),
            PlotKey = r.In.ReadUInt64(),
            Footprint = ReadRect(r),
            GroundLevel = r.In.ReadSingle(),
            Zone = r.In.ReadByte(),
            Floors = r.In.ReadByte(),
            BasementLevels = r.In.ReadByte(),
            GroundFloorHeight = r.In.ReadSingle(),
            UpperFloorHeight = r.In.ReadSingle(),
            BasementLevelHeight = r.In.ReadSingle(),
            RoofHeight = r.In.ReadSingle(),
            Roof = (RoofKind)r.In.ReadByte(),
            HousingArea = r.In.ReadSingle(),
            ShopsArea = r.In.ReadSingle(),
            OfficesArea = r.In.ReadSingle(),
            IndustryArea = r.In.ReadSingle(),
            FarmingArea = r.In.ReadSingle(),
            BasementArea = r.In.ReadSingle(),
            Homes = r.In.ReadInt32(),
            Jobs = r.In.ReadInt32(),
            ParkingRequired = r.In.ReadInt32(),
            ParkingSurface = r.In.ReadInt32(),
            ParkingUnderground = r.In.ReadInt32(),
            StyleSeed = r.In.ReadUInt32(),
            BuildDays = r.In.ReadInt32(),
            AssetKey = r.In.ReadUInt32(),
        };

        static void WriteRect(SaveWriter w, in Rect2 rect)
        {
            w.Write(rect.Centre);
            w.Write(rect.Forward);
            w.Write(rect.HalfSize);
        }

        // Fields set directly, not through the constructor, which would normalise Forward again.
        static Rect2 ReadRect(SaveReader r) => new Rect2 { Centre = r.ReadFloat2(), Forward = r.ReadFloat2(), HalfSize = r.ReadFloat2() };

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            if (r.In.ReadBoolean())
            {
                var registry = new BuildingRegistry { Version = r.In.ReadUInt32(), NextSiteId = r.In.ReadInt32() };
                using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadWrite<BuildingRegistry>());
                if (!query.TryGetSingletonEntity<BuildingRegistry>(out Entity singleton))
                {
                    singleton = em.CreateEntity(typeof(BuildingRegistry));
                    em.SetName(singleton, "BuildingRegistry");
                }

                em.SetComponentData(singleton, registry);
            }

            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Entity e = r.ReadEntity();
                Building read = ReadBuilding(r);
                // Version 2 and older saves have no build year: 0, styled by the game's start year.
                if (r.Version >= 3) read.BuiltYear = r.In.ReadInt16();
                em.AddComponentData(e, read);

                if (r.In.ReadBoolean())
                {
                    em.AddComponentData(e, new UnderConstruction { StartMs = r.In.ReadInt64(), EndMs = r.In.ReadInt64() });
                }

                if (r.In.ReadBoolean())
                {
                    var work = new UnderDemolition
                    {
                        StartMs = r.In.ReadInt64(),
                        EndMs = r.In.ReadInt64(),
                        StandingHeight = r.In.ReadSingle(),
                    };

                    // Version 3 and older saves have no redevelopments: every demolition leaves its plot free.
                    if (r.Version >= 4)
                    {
                        work.RedevelopZone = r.In.ReadByte();
                        work.RedevelopFromFloorArea = r.In.ReadSingle();
                    }

                    em.AddComponentData(e, work);
                }

                if (r.In.ReadBoolean())
                {
                    em.AddComponentData(e, new FirmSiteSlot { Id = r.In.ReadInt32(), FirmId = r.In.ReadInt32() });
                }

                if (r.In.ReadBoolean())
                {
                    em.AddComponentData(e, new UtilityService
                    {
                        PowerOutageSinceMs = r.In.ReadInt64(),
                        WaterOutageSinceMs = r.In.ReadInt64(),
                        SewageOutageSinceMs = r.In.ReadInt64(),
                    });
                }

                // Version 1 saves have none: the building is looked at afresh after the load.
                if (r.Version >= 2 && r.In.ReadBoolean())
                {
                    var state = new HookupState
                    {
                        Ever = (HookupNetworks)r.In.ReadByte(),
                        Warned = (HookupNetworks)r.In.ReadByte(),
                        Seen = r.In.ReadBoolean(),
                        SinceMs = r.In.ReadInt64(),
                    };
                    em.AddComponentData(e, new UtilityHookup { State = state });
                }

                // Version 4 and older saves have no outlines: every building is its footprint rectangle.
                if (r.Version >= 5)
                {
                    int points = r.ReadCount(8 + 2 + 1, 65536, "a building outline");
                    if (points > 0)
                    {
                        var outline = new FootprintPoint[points];
                        for (int k = 0; k < points; k++)
                        {
                            outline[k] = new FootprintPoint { Position = r.ReadFloat2(), Ring = r.In.ReadUInt16(), Hole = r.In.ReadBoolean() };
                        }

                        BuildingOutlines.Attach(em, e, BuildingOutlines.FromPoints(outline));
                    }
                }

                // Version 5 and older saves have no conditions: the ageing system gives each one from its age.
                if (r.Version >= 6 && r.In.ReadBoolean())
                {
                    em.AddComponentData(e, new BuildingCondition
                    {
                        ConditionPermille = r.In.ReadInt16(),
                        RenovatedYear = r.In.ReadInt16(),
                        Abandoned = r.In.ReadBoolean(),
                    });
                }

                // Version 6 and older saves have no owners: the ownership system gives each one from what it is.
                if (r.Version >= 7 && r.In.ReadBoolean())
                {
                    em.AddComponentData(e, new BuildingOwner
                    {
                        Kind = (OwnerKind)r.In.ReadByte(),
                        OwnerId = r.In.ReadInt32(),
                        SinceDay = r.In.ReadInt32(),
                        PriceCents = r.In.ReadInt64(),
                        BalanceCents = r.In.ReadInt64(),
                        RentCents = r.In.ReadInt64(),
                        PremisesRentCents = r.In.ReadInt64(),
                        CostsCents = r.In.ReadInt64(),
                    });
                }
            }
        }
    }
}
