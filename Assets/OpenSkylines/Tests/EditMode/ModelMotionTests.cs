using System;
using NUnit.Framework;
using OpenSkylines.Core.Assets;

namespace OpenSkylines.Tests
{
    /// <summary>Moving parts of models: which nodes move, how far wheels turn and when doors open.</summary>
    public class ModelMotionTests
    {
        [Test]
        public void NodesAreRecognisedByName()
        {
            Assert.That(ModelMotion.FromNodeName("wheel"), Is.EqualTo(PartMotion.Wheel));
            Assert.That(ModelMotion.FromNodeName("Wheel.001"), Is.EqualTo(PartMotion.Wheel), "Blender's duplicates");
            Assert.That(ModelMotion.FromNodeName("wheel_front_left"), Is.EqualTo(PartMotion.Wheel));
            Assert.That(ModelMotion.FromNodeName("door+z"), Is.EqualTo(PartMotion.DoorPlusZ));
            Assert.That(ModelMotion.FromNodeName("door-z.2"), Is.EqualTo(PartMotion.DoorMinusZ));
            Assert.That(ModelMotion.FromNodeName("wheelhouse"), Is.EqualTo(PartMotion.None), "a word that only starts like it");
            Assert.That(ModelMotion.FromNodeName("body"), Is.EqualTo(PartMotion.None));
            Assert.That(ModelMotion.FromNodeName(null), Is.EqualTo(PartMotion.None));
            Assert.That(ModelMotion.FromNodeName("leg-l"), Is.EqualTo(PartMotion.LegLeft));
            Assert.That(ModelMotion.FromNodeName("Leg-R.001"), Is.EqualTo(PartMotion.LegRight));
            Assert.That(ModelMotion.FromNodeName("arm-l"), Is.EqualTo(PartMotion.ArmLeft));
            Assert.That(ModelMotion.FromNodeName("arm-r"), Is.EqualTo(PartMotion.ArmRight));
            Assert.That(ModelMotion.FromNodeName("pedal-l"), Is.EqualTo(PartMotion.PedalLeft));
            Assert.That(ModelMotion.FromNodeName("pedal-r"), Is.EqualTo(PartMotion.PedalRight));
            Assert.That(ModelMotion.FromNodeName("legend"), Is.EqualTo(PartMotion.None));
        }

        [Test]
        public void LimbsSwingInStepWithTheDistanceWalked()
        {
            float stride = ModelMotion.StrideMetres;
            Assert.That(ModelMotion.SwingDegrees(PartMotion.LegLeft, 0, 1f), Is.EqualTo(0f).Within(1e-4f), "feet together at the start");
            Assert.That(ModelMotion.SwingDegrees(PartMotion.LegLeft, stride / 4, 1f), Is.EqualTo(ModelMotion.LegSwingDegrees).Within(1e-3f), "full swing a quarter stride on");
            Assert.That(ModelMotion.SwingDegrees(PartMotion.LegRight, stride / 4, 1f), Is.EqualTo(-ModelMotion.LegSwingDegrees).Within(1e-3f), "the other leg the other way");
            Assert.That(ModelMotion.SwingDegrees(PartMotion.ArmLeft, stride / 4, 1f), Is.EqualTo(-ModelMotion.ArmSwingDegrees).Within(1e-3f), "each arm against the leg on its side");
            Assert.That(ModelMotion.SwingDegrees(PartMotion.ArmRight, stride / 4, 1f), Is.EqualTo(ModelMotion.ArmSwingDegrees).Within(1e-3f));
            Assert.That(ModelMotion.SwingDegrees(PartMotion.LegLeft, stride * 1000 + stride / 4, 1f), Is.EqualTo(ModelMotion.LegSwingDegrees).Within(0.05f), "far along, still in step");
            Assert.That(ModelMotion.SwingDegrees(PartMotion.LegLeft, stride / 4, 0.5f), Is.EqualTo(ModelMotion.LegSwingDegrees / 2).Within(1e-3f), "a slow walk swings less");
            Assert.That(ModelMotion.SwingDegrees(PartMotion.LegLeft, stride / 4, 0f), Is.EqualTo(0f), "standing still");
            Assert.That(ModelMotion.SwingDegrees(PartMotion.PedalLeft, ModelMotion.PedalStrokeMetres / 4, 1f), Is.EqualTo(ModelMotion.PedalSwingDegrees).Within(1e-3f), "a cyclist's legs follow the pedals");
            Assert.That(ModelMotion.SwingDegrees(PartMotion.Wheel, 1, 1f), Is.EqualTo(0f), "wheels turn, they do not swing");

            Assert.That(ModelMotion.Gait(0f), Is.EqualTo(0f));
            Assert.That(ModelMotion.Gait(ModelMotion.FullGaitSpeed / 2), Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(ModelMotion.Gait(5f), Is.EqualTo(1f), "a cyclist at speed");
        }

        [Test]
        public void AWheelTurnsOnceForEachCircumferenceRolled()
        {
            const float r = 0.5f;
            double circumference = 2 * Math.PI * r;
            Assert.That(ModelMotion.WheelAngle(0, r), Is.EqualTo(0f));
            Assert.That(ModelMotion.WheelAngle(circumference / 4, r), Is.EqualTo((float)(Math.PI / 2)).Within(1e-4f), "a quarter turn");
            Assert.That(ModelMotion.WheelAngle(circumference * 1000 + circumference / 2, r), Is.EqualTo((float)Math.PI).Within(1e-3f), "far along, still exact");
            Assert.That(ModelMotion.WheelAngle(5, 0f), Is.EqualTo(0f), "no radius, no turning");
        }

        [Test]
        public void DoorsOpenAfterStoppingAndAreShutBeforeLeaving()
        {
            const int tps = 30;
            ulong arrived = 1000, leaves = arrived + 20 * tps;
            Assert.That(ModelMotion.DoorOpening(arrived - 1, arrived, leaves, tps), Is.EqualTo(0f), "still moving");
            Assert.That(ModelMotion.DoorOpening(arrived, arrived, leaves, tps), Is.EqualTo(0f), "just stopped");
            Assert.That(ModelMotion.DoorOpening(arrived + 18, arrived, leaves, tps), Is.EqualTo(0.4f).Within(0.01f), "opening: 0.6 s of 1.5 s");
            Assert.That(ModelMotion.DoorOpening(arrived + 10 * tps, arrived, leaves, tps), Is.EqualTo(1f), "open while people get on");
            Assert.That(ModelMotion.DoorOpening(leaves - 15, arrived, leaves, tps), Is.EqualTo(1f / 3f).Within(0.01f), "closing");
            Assert.That(ModelMotion.DoorOpening(leaves, arrived, leaves, tps), Is.EqualTo(0f), "shut as it leaves");

            ulong brief = arrived + 2 * tps;
            Assert.That(ModelMotion.DoorOpening(arrived + tps, arrived, brief, tps), Is.EqualTo(1f / ModelMotion.DoorSeconds).Within(0.01f), "a short stop opens them part way");
        }

        [Test]
        public void ParkPartsMoveWithTheClockAndRestAtNight()
        {
            Assert.That(ModelMotion.FromNodeName("door+y"), Is.EqualTo(PartMotion.DoorPlusY));
            Assert.That(ModelMotion.FromNodeName("swing_2"), Is.EqualTo(PartMotion.Swing));
            Assert.That(ModelMotion.FromNodeName("spin"), Is.EqualTo(PartMotion.Spin));
            Assert.That(ModelMotion.FromNodeName("gate-left"), Is.EqualTo(PartMotion.GateLeft));
            Assert.That(ModelMotion.FromNodeName("gate-right"), Is.EqualTo(PartMotion.GateRight));
            Assert.That(ModelMotion.FromNodeName("rotor"), Is.EqualTo(PartMotion.Rotor));

            const long hour = 3_600_000, day = 24 * hour;
            Assert.That(ModelMotion.PlaceOpen(3 * day + 12 * hour), Is.EqualTo(1f), "open at noon");
            Assert.That(ModelMotion.PlaceOpen(3 * day + 23 * hour), Is.EqualTo(0f), "shut at night");
            Assert.That(ModelMotion.PlaceOpen(3 * day + 7 * hour + 30_000), Is.EqualTo(0.5f).Within(0.01f), "gates half way, half a minute after opening");
            Assert.That(ModelMotion.PlaceOpen(-day + 12 * hour), Is.EqualTo(1f), "before the epoch too");

            float quarter = ModelMotion.SwingPeriod / 4f;
            Assert.That(ModelMotion.TurnDegrees(PartMotion.Swing, quarter, 1f), Is.EqualTo(ModelMotion.SwingDegreesMax).Within(0.01f), "a swing at the top of its arc");
            Assert.That(ModelMotion.TurnDegrees(PartMotion.Swing, quarter, 0f), Is.EqualTo(0f), "and still when the park is shut");
            Assert.That(ModelMotion.TurnDegrees(PartMotion.Spin, ModelMotion.SpinSeconds / 2, 1f), Is.EqualTo(180f).Within(0.01f));
            Assert.That(ModelMotion.TurnDegrees(PartMotion.Spin, ModelMotion.SpinSeconds / 2, 0f), Is.EqualTo(0f));
            Assert.That(ModelMotion.TurnDegrees(PartMotion.Rotor, 60.0 / ModelMotion.RotorRpm / 4, 0f), Is.EqualTo(90f).Within(0.01f), "sails turn day and night");
            Assert.That(ModelMotion.TurnDegrees(PartMotion.GateLeft, 0, 1f), Is.EqualTo(90f));
            Assert.That(ModelMotion.TurnDegrees(PartMotion.GateRight, 0, 1f), Is.EqualTo(-90f), "the other leaf the other way");
        }

        [Test]
        public void DoorsOpenTowardsTheStopOnTheirSide()
        {
            // Facing north (+Z): a stop to the east is on the right, one to the west on the left.
            Assert.That(ModelMotion.SideOf(0, 0, 0, 1, 3, 1), Is.EqualTo(1));
            Assert.That(ModelMotion.SideOf(0, 0, 0, 1, -3, 1), Is.EqualTo(-1));
            // Facing east (+X): its right is south.
            Assert.That(ModelMotion.SideOf(0, 0, 1, 0, 2, -3), Is.EqualTo(1));
            Assert.That(ModelMotion.SideOf(0, 0, 0, 1, 0, 5), Is.EqualTo(0), "straight ahead is neither side");
        }

        [Test]
        public void ATrainOpensOnItsPlatformAwayFromTheOtherTrack()
        {
            // Northbound on the west track of a double line: the other track is to the east, so the platform is west.
            Assert.That(ModelMotion.PlatformSide(0, 0, 0, 1, true, 4.2f, 0), Is.EqualTo(-1));
            // Southbound on the east track: the other track is west of it, its right; the platform is on its left, the east.
            Assert.That(ModelMotion.PlatformSide(4.2f, 0, 0, -1, true, 0, 0), Is.EqualTo(-1));
            // A single track with platforms on either hand opens both sides.
            Assert.That(ModelMotion.PlatformSide(0, 0, 0, 1, false, 0, 0), Is.EqualTo(0));
        }
    }
}
