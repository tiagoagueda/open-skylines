using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using Unity.Entities;

namespace OpenSkylines.Tests
{
    /// <summary>Renaming the city (issue #626): the command, hostile text, and the name in the saved setup. Unity only.</summary>
    public class CityNameCommandTests
    {
        GameSetup m_Before;
        World m_World;

        [SetUp]
        public void SetUp()
        {
            m_Before = GameSetup.Current;
            GameSetup.Current = new GameSetup();
            m_World = new World("City name test");
        }

        [TearDown]
        public void TearDown()
        {
            m_World.Dispose();
            GameSetup.Current = m_Before;
        }

        [Test]
        public void TheCommandRenamesTheCityWithCleanedText()
        {
            var command = new SetCityNameCommand("  Vila\n Nova‮ do   Carvalhal ");
            Assert.That(command.Validate(), Is.Null);
            command.Apply(m_World.EntityManager, 1);
            Assert.That(command.Applied, Is.True);
            Assert.That(GameSetup.Current.CityName, Is.EqualTo("Vila Nova do Carvalhal"));
        }

        [Test]
        public void ANameThatCleansToNothingIsRefused()
        {
            GameSetup.Current.CityName = "Aldeia Nova";
            var command = new SetCityNameCommand("\u0007 ​");
            command.Apply(m_World.EntityManager, 1);
            Assert.That(command.Applied, Is.False);
            Assert.That(command.Reason, Is.Not.Null);
            Assert.That(GameSetup.Current.CityName, Is.EqualTo("Aldeia Nova"));
        }

        [Test]
        public void TheNameIsSavedWithTheGame()
        {
            GameSetup.Current.CityName = "Souto do Freixial";
            var sections = new SaveSection[] { new GameSaveSection() };
            var warnings = new List<string>();
            var chunks = WorldSaver.Capture(m_World.EntityManager, sections, warnings);

            GameSetup.Current = new GameSetup();
            WorldSaver.Restore(m_World.EntityManager, chunks, sections, warnings);
            Assert.That(GameSetup.Current.CityName, Is.EqualTo("Souto do Freixial"));
        }
    }
}
