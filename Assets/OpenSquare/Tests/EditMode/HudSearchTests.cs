using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSquare.UI;

namespace OpenSquare.Tests
{
    /// <summary>The tool search's matching (issue #693).</summary>
    public class HudSearchTests
    {
        static HudSearchEntry Entry(string id, string name, string english = null, string group = null, string locked = null) =>
            new HudSearchEntry { Id = id, Name = name, EnglishName = english ?? name, Group = group, Locked = locked };

        static readonly List<HudSearchEntry> s_Entries = new List<HudSearchEntry>
        {
            Entry("road.bulldoze", "Bulldoze", group: "Roads"),
            Entry("road.preset.avenue", "Tree avenue", group: "Roads"),
            Entry("utility.pipe", "Water pipe", group: "Water"),
            Entry("utility.tower", "Water tower", group: "Water", locked: "Water tower (locked by the scenario)"),
            Entry("water", "Water", group: "Overlays"),
            Entry("statistics", "Statistics"),
            Entry("underwater", "Underwater cable"),
            Entry("sewage.pump", "Pumping station", group: "Sewage"),
        };

        static string[] Find(string query, int limit = 10) => HudSearch.Find(s_Entries, query, limit).Select(e => e.Id).ToArray();

        [Test]
        public void NothingTypedFindsNothing()
        {
            Assert.That(Find(""), Is.Empty);
            Assert.That(Find("  , "), Is.Empty);
            Assert.That(Find("zeppelin"), Is.Empty);
            Assert.That(HudSearch.Find(null, "road", 5), Is.Empty);
        }

        [Test]
        public void WholeNameThenItsStartThenAWordThenInsideAWordAndLockedLast()
        {
            Assert.That(Find("WATER"), Is.EqualTo(new[] { "water", "utility.pipe", "utility.tower", "underwater" }));
            Assert.That(Find("water", 2), Is.EqualTo(new[] { "water", "utility.pipe" }));
        }

        [Test]
        public void EveryWordMustBeFoundInTheNameGroupOrId()
        {
            Assert.That(Find("avenue tree"), Is.EqualTo(new[] { "road.preset.avenue" }));
            Assert.That(Find("sewage pump"), Is.EqualTo(new[] { "sewage.pump" }), "the group");
            Assert.That(Find("preset"), Is.EqualTo(new[] { "road.preset.avenue" }), "the id");
            Assert.That(Find("avenue water"), Is.Empty);
        }

        [Test]
        public void AccentsDoNotMatterAndEnglishIsFoundToo()
        {
            var entries = new List<HudSearchEntry> { Entry("a", "Estatísticas", "Statistics"), Entry("b", "Estrada rápida", "Expressway") };
            Assert.That(HudSearch.Find(entries, "estatisticas", 5).Single().Id, Is.EqualTo("a"));
            Assert.That(HudSearch.Find(entries, "RÁPIDA", 5).Single().Id, Is.EqualTo("b"));
            Assert.That(HudSearch.Find(entries, "expressway", 5).Single().Id, Is.EqualTo("b"));
        }

        [Test]
        public void TheStatesEntriesThisOfficeMayAskForAreChosenLikeTheToolbars()
        {
            // Issue #829: greyed as the state's, but taken up to draw and ask the state, so listed with what can be chosen.
            HudSearchEntry asked = Entry("road.preset.motorway", "Motorway", locked: "Motorway (the state's)");
            asked.AsksState = true;
            var entries = new List<HudSearchEntry>
            {
                Entry("road.preset.motorway_2", "Motorway", locked: "Motorway (locked by the scenario)"),
                asked,
            };
            Assert.That(asked.Choosable, Is.True);
            Assert.That(entries[0].Choosable, Is.False);
            Assert.That(Entry("x", "Free").Choosable, Is.True);
            Assert.That(HudSearch.Find(entries, "motorway", 5).Select(e => e.Id), Is.EqualTo(new[] { "road.preset.motorway", "road.preset.motorway_2" }));
        }
    }
}
