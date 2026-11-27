using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Tests
{
    /// <summary>The [animation] and [animation-points] keys of asset.toml: read, written back, checked, and the values that drive them.</summary>
    public class AssetAnimationTests
    {
        const string Head = @"id = ""works""
name = ""Works""
type = ""industrial""
zones = [""industrial""]
model = ""model.glb""
width_m = 20.0
depth_m = 10.0
height_m = 30.0
storeys = 2
";

        const string Animated = Head + @"
[animation]
living = [""smoke:chimney"", ""steam:vent:hours"", ""water:basin""]
parts = [""vane:wind"", ""shutter:hours"", ""crane.boom:use""]
degradation = [""fire"", ""ageing""]

[animation-points]
chimney = [4.0, 29.5, -3.0]
vent = [-2, 12, 1.5]
basin = [0.0, 0.5, 4.0]
";

        [Test]
        public void KeysAreRead()
        {
            AssetAnimation a = AssetDefinition.Parse(Animated).Animation;
            Assert.That(a, Is.Not.Null);
            Assert.That(a.Living.Select(e => e.ToString()), Is.EqualTo(new[] { "smoke:chimney", "steam:vent:hours", "water:basin" }));
            Assert.That(a.Living[0].Driver, Is.EqualTo(AnimationDriver.Use), "smoke while in use by default");
            Assert.That(a.Living[1].Driver, Is.EqualTo(AnimationDriver.Hours));
            Assert.That(a.Living[2].Driver, Is.EqualTo(AnimationDriver.Hours), "a fountain runs in opening hours by default");
            Assert.That(a.Parts.Select(p => (p.Node, p.Driver)), Is.EqualTo(new[]
            {
                ("vane", AnimationDriver.Wind), ("shutter", AnimationDriver.Hours), ("crane.boom", AnimationDriver.Use),
            }));
            Assert.That(a.Degradation, Is.EqualTo(new[] { "fire", "ageing" }));
            Assert.That(a.Shows("fire"), Is.True);
            Assert.That(a.Shows("flood"), Is.False);
            Assert.That(a.TryGetPoint("vent", out AnimationPoint vent), Is.True);
            Assert.That((vent.X, vent.Y, vent.Z), Is.EqualTo((-2.0, 12.0, 1.5)), "whole numbers read as metres too");
        }

        [Test]
        public void NoKeysNoAnimation()
        {
            AssetDefinition d = AssetDefinition.Parse(Head);
            Assert.That(d.Animation, Is.Null);
            Assert.That(d.ToToml(), Does.Not.Contain("[animation"));
        }

        [Test]
        public void WrittenKeysReadBackTheSame()
        {
            AssetDefinition d = AssetDefinition.Parse(Animated);
            string toml = d.ToToml();
            AssetDefinition again = AssetDefinition.Parse(toml);
            Assert.That(again.ToToml(), Is.EqualTo(toml));
            Assert.That(again.Animation.Living.Select(e => e.ToString()), Is.EqualTo(d.Animation.Living.Select(e => e.ToString())));
            Assert.That(again.Animation.Parts.Select(p => p.ToString()), Is.EqualTo(d.Animation.Parts.Select(p => p.ToString())));
            Assert.That(again.Animation.Points.Select(p => p.ToString()), Is.EqualTo(d.Animation.Points.OrderBy(p => p.Name, System.StringComparer.Ordinal).Select(p => p.ToString())));
            Assert.That(toml, Does.Contain("smoke:chimney\""), "a default driver is not written out");
        }

        [Test]
        public void NoDegradationIsNotAllDegradation()
        {
            AssetAnimation none = AssetDefinition.Parse(Head + "\n[animation]\ndegradation = []\n").Animation;
            Assert.That(none.Degradation, Is.Empty);
            Assert.That(none.Shows("fire"), Is.False);
            AssetDefinition again = AssetDefinition.Parse(AssetDefinition.Parse(Head + "\n[animation]\ndegradation = []\n").ToToml());
            Assert.That(again.Animation.Degradation, Is.Empty, "written back as an empty list");

            AssetAnimation all = AssetDefinition.Parse(Head + "\n[animation]\nliving = [\"smoke:c\"]\n[animation-points]\nc = [0, 1, 0]\n").Animation;
            Assert.That(all.Degradation, Is.Null);
            Assert.That(all.Shows("flood"), Is.True);
        }

        [Test]
        public void MalformedEntriesAreRefused()
        {
            Assert.Throws<ModException>(() => AssetDefinition.Parse(Head + "\n[animation]\nliving = [\"smoke\"]\n"));
            Assert.Throws<ModException>(() => AssetDefinition.Parse(Head + "\n[animation]\nliving = [\"smoke:a:b:c\"]\n"));
            Assert.Throws<ModException>(() => AssetDefinition.Parse(Head + "\n[animation]\nparts = [\"vane\"]\n"));
            Assert.Throws<ModException>(() => AssetDefinition.Parse(Head + "\n[animation]\nparts = [\"vane:\"]\n"));
            Assert.Throws<ModException>(() => AssetDefinition.Parse(Head + "\n[animation]\nliving = 3\n"));
            Assert.Throws<ModException>(() => AssetDefinition.Parse(Head + "\n[animation-points]\nchimney = [1, 2]\n"));
            Assert.Throws<ModException>(() => AssetDefinition.Parse(Head + "\n[animation-points]\nchimney = \"top\"\n"));
        }

        [Test]
        public void UnknownNamesLoadButAreChecked()
        {
            // A package made for a newer game still loads; the checks say what this game will not draw.
            AssetDefinition d = AssetDefinition.Parse(Head + "\n[animation]\nliving = [\"sparks:c:tide\", \"smoke:missing\"]\nparts = [\"vane:tide\", \"vane:wind\"]\ndegradation = [\"rust\"]\n[animation-points]\nc = [0.0, 10.0, 0.0]\nfar = [100.0, 1.0, 0.0]\n");
            Assert.That(d.Animation.Living[0].Driver, Is.EqualTo(AnimationDriver.Unknown));
            Assert.That(d.Animation.Parts[0].Driver, Is.EqualTo(AnimationDriver.Unknown));
            Assert.That(AssetDefinition.Parse(d.ToToml()).Animation.Living[0].ToString(), Is.EqualTo("sparks:c:tide"), "kept as written");

            List<CheckResult> r = AssetChecks.Run(d, null).Where(c => c.Code == "animation").ToList();
            Assert.That(r.Count(c => c.Severity == CheckSeverity.Error), Is.EqualTo(1), "smoke from a point that is not there");
            Assert.That(r, Has.Some.Matches<CheckResult>(c => c.Message.Contains("sparks")));
            Assert.That(r, Has.Some.Matches<CheckResult>(c => c.Message.Contains("tide")));
            Assert.That(r, Has.Some.Matches<CheckResult>(c => c.Message.Contains("rust")));
            Assert.That(r, Has.Some.Matches<CheckResult>(c => c.Message.Contains("more than once")));
            Assert.That(r, Has.Some.Matches<CheckResult>(c => c.Message.Contains("'far'") && c.Severity == CheckSeverity.Warning), "outside the model");
            Assert.That(r, Has.Some.Matches<CheckResult>(c => c.Message.Contains("'far'") && c.Severity == CheckSeverity.Info), "nothing comes from it");
        }

        [Test]
        public void AWellMadeAnimationPassesItsChecks()
        {
            AssetDefinition d = AssetDefinition.Parse(Animated);
            Assert.That(AssetChecks.Run(d, null).Where(c => c.Code == "animation"), Is.Empty);
        }

        [Test]
        public void NodesMatchLikeMovingParts()
        {
            Assert.That(AssetAnimation.NodeMatches("vane", "vane"), Is.True);
            Assert.That(AssetAnimation.NodeMatches("Vane.001", "vane"), Is.True, "Blender's duplicates");
            Assert.That(AssetAnimation.NodeMatches("vane_left", "vane"), Is.True);
            Assert.That(AssetAnimation.NodeMatches("vanes", "vane"), Is.False);
            AssetAnimation a = AssetDefinition.Parse(Animated).Animation;
            Assert.That(a.TryGetPart("shutter.002", out AnimatedPart p) && p.Driver == AnimationDriver.Hours, Is.True);
            Assert.That(a.TryGetPart("roof", out _), Is.False);
        }

        [Test]
        public void EditorLinesParse()
        {
            Assert.That(AssetAnimation.TryParsePoint("chimney-1 = 22.52, 38.6, -12", out AnimationPoint p), Is.True);
            Assert.That((p.Name, p.X, p.Y, p.Z), Is.EqualTo(("chimney-1", 22.52, 38.6, -12.0)));
            Assert.That(AssetAnimation.TryParsePoint(p.ToString(), out AnimationPoint q) && q.ToString() == p.ToString(), Is.True, "a line reads back");
            Assert.That(AssetAnimation.TryParsePoint("top 1 2 3", out _), Is.True);
            Assert.That(AssetAnimation.TryParsePoint("top = 1, 2", out _), Is.False);
            Assert.That(AssetAnimation.TryParsePoint("my top = 1, 2, 3", out _), Is.False);
            Assert.That(AssetAnimation.TryParsePart("door+y:hours", out AnimatedPart part, out _) && part.Node == "door+y", Is.True);
            Assert.That(AssetAnimation.TryParseEffect("smoke:c:use", out AnimationEffect e, out _) && e.Driver == AnimationDriver.Use, Is.True);
        }

        [Test]
        public void TheEditorTextRoundTrips()
        {
            AssetAnimation a = AssetDefinition.Parse(Animated).Animation;
            var b = new AssetAnimation();
            Assert.That(b.TrySetLiving(a.LivingText + "\n\n"), Is.True);
            Assert.That(b.TrySetParts(a.PartsText), Is.True);
            Assert.That(b.TrySetPoints(a.PointsText), Is.True);
            b.SetDegradation(a.DegradationText);
            Assert.That((b.LivingText, b.PartsText, b.PointsText, b.DegradationText), Is.EqualTo((a.LivingText, a.PartsText, a.PointsText, a.DegradationText)));

            Assert.That(b.TrySetLiving("smoke"), Is.False, "a half-typed line");
            Assert.That(b.LivingText, Is.EqualTo(a.LivingText), "keeps the last good list");
            Assert.That(b.TrySetPoints("a = 1, 2, 3\na = 4, 5, 6"), Is.False, "a name twice");

            b.SetDegradation("none");
            Assert.That(b.Degradation, Is.Empty);
            b.SetDegradation("  ");
            Assert.That(b.Degradation, Is.Null);
            Assert.That(new AssetAnimation().IsEmpty, Is.True);
        }

        [Test]
        public void InputsFollowTheCalendar()
        {
            long noon = GameCalendar.ToMilliseconds(2026, 7, 2, 12);
            AnimationInputs i = AnimationInputs.At(noon, 100);
            Assert.That(i.Value(AnimationDriver.Time), Is.EqualTo(0.5f).Within(1e-4));
            Assert.That(i.Value(AnimationDriver.Hours), Is.EqualTo(1f), "open at noon");
            Assert.That(i.Value(AnimationDriver.Season), Is.EqualTo(0.5f).Within(0.01), "2 July is half way through the year");
            Assert.That(i.Value(AnimationDriver.Clock), Is.EqualTo(1f));
            Assert.That(i.Value(AnimationDriver.Use), Is.EqualTo(1f), "in use until buildings have occupancy");
            Assert.That(i.Value(AnimationDriver.Wind), Is.EqualTo(0f), "calm until the weather has wind");
            Assert.That(i.Value(AnimationDriver.Unknown), Is.EqualTo(0f));
            Assert.That(i.Seconds, Is.EqualTo(100));

            AnimationInputs night = AnimationInputs.At(GameCalendar.ToMilliseconds(2026, 1, 1, 3), 0, wind: 2f, use: -1f);
            Assert.That(night.Value(AnimationDriver.Hours), Is.EqualTo(0f), "shut at 3:00");
            Assert.That(night.Value(AnimationDriver.Season), Is.EqualTo(0f).Within(0.001));
            Assert.That(night.Wind, Is.EqualTo(1f), "clamped");
            Assert.That(night.Use, Is.EqualTo(0f), "clamped");
            Assert.That(night.WithUse(0.25f).Use, Is.EqualTo(0.25f));
            Assert.That(night.WithWind(0.5f).Wind, Is.EqualTo(0.5f));

            Assert.That(AnimationInputs.YearFraction(GameCalendar.ToMilliseconds(2026, 1, 1), southernHemisphere: true), Is.EqualTo(0.5f).Within(0.001), "the south's year is half a year on");
        }

        [Test]
        public void TheWorkplacesChimneysRead()
        {
            string path = null;
            for (string d = Path.GetFullPath(TestContext.CurrentContext.TestDirectory); d != null && path == null; d = Path.GetDirectoryName(d))
            {
                string candidate = Path.Combine(d, "Assets", "StreamingAssets", "Packages", "core.europe-workplaces", "assets", "factory-chimneys", "asset.toml");
                if (File.Exists(candidate)) path = candidate;
            }

            if (path == null)
            {
                Assert.Ignore("core.europe-workplaces not found");
            }

            AssetDefinition a = AssetDefinition.Parse(File.ReadAllText(path));
            Assert.That(a.Animation.Living.All(e => e.Effect == "smoke" && a.Animation.TryGetPoint(e.Point, out _)), Is.True);
            Assert.That(AssetChecks.Run(a, null).Where(c => c.Code == "animation" && c.Severity != CheckSeverity.Info), Is.Empty);
        }
    }
}
