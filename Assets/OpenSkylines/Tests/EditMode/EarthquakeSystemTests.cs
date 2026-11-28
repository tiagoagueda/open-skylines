using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation;
using OpenSkylines.Simulation.Disasters;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// An earthquake's damage in the world (issue #346, <see cref="EarthquakeSystem"/>):
    /// old buildings give way where new ones stand, through the shared damage
    /// model, and the same quake does the same damage every time.
    /// </summary>
    public class EarthquakeSystemTests
    {
        World m_World;

        [SetUp]
        public void SetUp()
        {
            MapSession.Open(new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new ProceduralHeightSource(ProceduralSettings.Default(3))), "Quake");
            DisasterDamage.Reset();
            m_World = new World("Earthquake test");
            m_World.CreateSystem<SimClockSystem>();
        }

        [TearDown]
        public void TearDown()
        {
            m_World.Dispose();
            DisasterDamage.Reset();
            MapSession.Close();
        }

        static Entity House(EntityManager em, float x, short builtYear)
        {
            Entity e = em.CreateEntity(typeof(Building));
            PersistentIds.Assign(em, e);
            em.SetComponentData(e, new Building
            {
                Plot = new Rect2(new float2(x, 0f), new float2(0f, -1f), new float2(6f, 6f)),
                Footprint = new Rect2(new float2(x, 0f), new float2(0f, -1f), new float2(5f, 5f)),
                Floors = 2,
                GroundFloorHeight = 3f,
                UpperFloorHeight = 3f,
                HousingArea = 160f,
                Homes = 2,
                BuiltYear = builtYear,
            });
            return e;
        }

        static EarthquakeStrike Strike(double magnitude) => new EarthquakeStrike
        {
            Quake = new Earthquake { Id = 1, X = 0, Z = 0, DepthKm = 8, Magnitude = magnitude, Site = (x, z) => SiteResponse.Rock },
            NowMs = GameCalendar.ToMilliseconds(2030, 6, 1),
        };

        [Test]
        public void OldBuildingsFallWhereNewOnesStand()
        {
            EntityManager em = m_World.EntityManager;
            var old = new Entity[60];
            var modern = new Entity[60];
            for (int i = 0; i < old.Length; i++)
            {
                old[i] = House(em, i * 12f, 1900);
                modern[i] = House(em, i * 12f + 6f, 2025);
            }

            EarthquakeLosses losses = EarthquakeSystem.Apply(em, Strike(7.0));
            Assert.That(losses, Is.Not.Null);
            Assert.That(losses.PeakPgaG, Is.GreaterThan(0.2));
            Assert.That(losses.Damaged, Is.GreaterThan(0));

            int oldOut = 0, newOut = 0;
            foreach (Entity e in old) oldOut += DisasterDamage.StateOf(em, e) >= DamageState.Unusable ? 1 : 0;
            foreach (Entity e in modern) newOut += DisasterDamage.StateOf(em, e) >= DamageState.Unusable ? 1 : 0;
            Assert.That(oldOut, Is.GreaterThan(newOut), "unreinforced masonry falls first");
            Assert.That(oldOut, Is.GreaterThan(0));
            Assert.That(losses.Toll.Damaged + losses.Toll.Destroyed, Is.GreaterThan(0), "the damage model's toll");

            foreach (Entity e in old)
            {
                if (DisasterDamage.StateOf(em, e) >= DamageState.Unusable)
                {
                    Assert.That(em.GetComponentData<BuildingCondition>(e).Abandoned, Is.True, "an unsafe building is emptied");
                    break;
                }
            }
        }

        [Test]
        public void TheSameQuakeDoesTheSameDamage()
        {
            EntityManager em = m_World.EntityManager;
            var houses = new Entity[40];
            for (int i = 0; i < houses.Length; i++) houses[i] = House(em, i * 12f, 1950);
            EarthquakeLosses first = EarthquakeSystem.Apply(em, Strike(6.5));
            var states = new DamageState[houses.Length];
            for (int i = 0; i < houses.Length; i++) states[i] = DisasterDamage.StateOf(em, houses[i]);

            // Undo it all and shake again.
            DisasterDamage.Reset();
            foreach (Entity e in houses) em.RemoveComponent<BuildingCondition>(e);
            EarthquakeLosses again = EarthquakeSystem.Apply(em, Strike(6.5));
            Assert.That(again.Damaged, Is.EqualTo(first.Damaged));
            for (int i = 0; i < houses.Length; i++) Assert.That(DisasterDamage.StateOf(em, houses[i]), Is.EqualTo(states[i]));
        }

        [Test]
        public void ASmallFarQuakeDoesNothing()
        {
            EntityManager em = m_World.EntityManager;
            Entity house = House(em, 0f, 1900);
            EarthquakeStrike s = Strike(4.0);
            s.Quake.X = 80_000;
            EarthquakeLosses losses = EarthquakeSystem.Apply(em, s);
            Assert.That(losses.Damaged, Is.EqualTo(0));
            Assert.That(DisasterDamage.StateOf(em, house), Is.EqualTo(DamageState.Intact));
        }
    }
}
