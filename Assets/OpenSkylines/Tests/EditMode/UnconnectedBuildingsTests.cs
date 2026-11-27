using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Buildings never connected to a network the city has are found, shown and warned of once.</summary>
    public class UnconnectedBuildingsTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2027, 4, 14, 12);

        World m_World;
        UnconnectedBuildingSystem m_System;
        Entity m_Clock;
        EntityManager Em => m_World.EntityManager;

        [SetUp]
        public void SetUp()
        {
            m_World = new World("Unconnected Test World");
            m_Clock = Em.CreateEntity(typeof(SimClock));
            At(Start);
            m_System = m_World.CreateSystemManaged<UnconnectedBuildingSystem>();
            NotificationFeed.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            m_World.Dispose();
            NotificationFeed.Clear();
        }

        void At(long ms) => Em.SetComponentData(m_Clock, SimClock.Create(7, ms));

        Entity Building(float3 at, PowerService power, WaterService water, DrainService sewage)
        {
            Entity e = Em.CreateEntity();
            Em.AddComponentData(e, new Building());
            Em.AddComponentData(e, new UtilityConsumer { Position = at });
            Em.AddComponentData(e, new UtilityService { Power = power, Water = water, Sewage = sewage });
            Em.AddComponentData(e, new UtilityHookup());
            return e;
        }

        static int Warnings() => NotificationFeed.Items.Count(n => n.Area == NotificationArea.Utilities && n.Importance == Importance.Warning);

        [Test]
        public void ABuildingNoNetworkReachedIsWarnedOfOnceAfterTheGracePeriod()
        {
            Building(new float3(0, 0, 0), PowerService.On, WaterService.Ok, DrainService.Ok);
            Entity off = Building(new float3(500, 0, 0), PowerService.NotConnected, WaterService.Ok, DrainService.NotConnected);
            m_System.CheckNow();
            Assert.That(Em.GetComponentData<UtilityHookup>(off).Missing, Is.EqualTo(HookupNetworks.None), "new: the next solve may connect it");
            Assert.That(Warnings(), Is.Zero);

            At(Start + Hookup.GraceMs);
            m_System.CheckNow();
            Assert.That(Em.GetComponentData<UtilityHookup>(off).Missing, Is.EqualTo(HookupNetworks.Power | HookupNetworks.Sewage));
            Assert.That(UnconnectedBuildingSystem.Count, Is.EqualTo(1));
            Assert.That(Warnings(), Is.EqualTo(1));
            Notification n = NotificationFeed.Items.Last();
            Assert.That(n.HasLocation, Is.True, "a place to jump to");
            Assert.That(n.Location.x, Is.EqualTo(500f));

            At(Start + Hookup.GraceMs + 2 * GameCalendar.MsPerDay);
            m_System.CheckNow();
            Assert.That(Warnings(), Is.EqualTo(1), "each building once");
            Assert.That(Em.GetComponentData<UtilityHookup>(off).Missing, Is.Not.EqualTo(HookupNetworks.None), "still on the map");
        }

        [Test]
        public void AnOutageIsNotANeverConnectedBuilding()
        {
            Building(new float3(0, 0, 0), PowerService.On, WaterService.Ok, DrainService.Ok);
            Entity cut = Building(new float3(100, 0, 0), PowerService.On, WaterService.Ok, DrainService.Ok);
            m_System.CheckNow();

            // Its line goes: dark, dry and nowhere to drain.
            Em.SetComponentData(cut, new UtilityService());
            At(Start + GameCalendar.MsPerDay);
            m_System.CheckNow();
            Assert.That(Em.GetComponentData<UtilityHookup>(cut).Missing, Is.EqualTo(HookupNetworks.None));
            Assert.That(Warnings(), Is.Zero);
        }

        [Test]
        public void ATownWithoutSewersIsNotNagged()
        {
            Entity a = Building(new float3(0, 0, 0), PowerService.On, WaterService.NotConnected, DrainService.NotConnected);
            Building(new float3(100, 0, 0), PowerService.On, WaterService.NotConnected, DrainService.NotConnected);
            At(Start);
            m_System.CheckNow();
            At(Start + GameCalendar.MsPerDay);
            m_System.CheckNow();
            Assert.That(UnconnectedBuildingSystem.Applicable, Is.EqualTo(HookupNetworks.Power));
            Assert.That(Em.GetComponentData<UtilityHookup>(a).Missing, Is.EqualTo(HookupNetworks.None));
            Assert.That(Warnings(), Is.Zero);
        }
    }
}
