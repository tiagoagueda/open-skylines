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
        public void BeamPumpsNodDayAndNightEachAtItsOwnPhase()
        {
            Assert.That(ModelMotion.FromNodeName("beam-pump"), Is.EqualTo(PartMotion.BeamPump));
            Assert.That(ModelMotion.FromNodeName("Beam-Pump.002"), Is.EqualTo(PartMotion.BeamPump));
            Assert.That(ModelMotion.FromNodeName("pump-crank"), Is.EqualTo(PartMotion.PumpCrank));
            Assert.That(ModelMotion.FromNodeName("pump-crank_left"), Is.EqualTo(PartMotion.PumpCrank));
            Assert.That(ModelMotion.FromNodeName("beam"), Is.EqualTo(PartMotion.None));
            Assert.That(AssetAnimation.TryParsePart("beam-pump:clock", out AnimatedPart part, out _), Is.True);
            Assert.That(part.Node, Is.EqualTo("beam-pump"));
            Assert.That(part.Driver, Is.EqualTo(AnimationDriver.Clock), "they pump day and night, not in opening hours");

            double stroke = 60.0 / ModelMotion.PumpStrokesPerMinute;
            Assert.That(stroke, Is.InRange(6.0, 10.0), "a real beam pump's slow stroke, seconds");
            Assert.That(ModelMotion.PumpBeamDegrees, Is.InRange(15f, 20f));
            Assert.That(ModelMotion.PumpDegrees(PartMotion.BeamPump, 0), Is.EqualTo(0f).Within(1e-4f), "level at the start of a stroke");
            Assert.That(ModelMotion.PumpDegrees(PartMotion.BeamPump, stroke / 4), Is.EqualTo(ModelMotion.PumpBeamDegrees).Within(1e-3f), "the head up a quarter stroke on");
            Assert.That(ModelMotion.PumpDegrees(PartMotion.BeamPump, stroke * 3 / 4), Is.EqualTo(-ModelMotion.PumpBeamDegrees).Within(1e-3f), "and down three quarters on");
            Assert.That(ModelMotion.PumpDegrees(PartMotion.BeamPump, stroke * 10000 + stroke / 4), Is.EqualTo(ModelMotion.PumpBeamDegrees).Within(0.05f), "hours later, still in time");

            // The cranks turn once a stroke; pointing up from the shaft (cos of the angle) when the beam's +Z end is up (-sin of the beam).
            Assert.That(ModelMotion.PumpDegrees(PartMotion.PumpCrank, 0), Is.EqualTo(90f).Within(1e-3f), "level towards +Z when the beam is level");
            for (int i = 0; i < 16; i++)
            {
                double t = stroke * i / 16;
                double crankUp = Math.Cos(ModelMotion.PumpDegrees(PartMotion.PumpCrank, t) * Math.PI / 180);
                double backEndUp = -Math.Sin(ModelMotion.PumpDegrees(PartMotion.BeamPump, t) * Math.PI / 180) / Math.Sin(ModelMotion.PumpBeamDegrees * Math.PI / 180);
                Assert.That(crankUp, Is.EqualTo(backEndUp).Within(0.05), $"the counterweights rise as the head goes down ({i}/16 of a stroke)");
                Assert.That(ModelMotion.PumpDegrees(PartMotion.PumpCrank, t), Is.InRange(0f, 360f));
            }

            // Night or day, the same: TurnDegrees ignores the opening.
            Assert.That(ModelMotion.TurnDegrees(PartMotion.BeamPump, stroke / 4, 0f), Is.EqualTo(ModelMotion.PumpBeamDegrees).Within(1e-3f), "nodding at night");

            // Pumps side by side do not nod in step; a pump's beam and cranks share its X and so its phase.
            double a = ModelMotion.PumpPhase(-16f), b = ModelMotion.PumpPhase(0f), c = ModelMotion.PumpPhase(16f);
            Assert.That(a, Is.InRange(0.0, 1.0));
            Assert.That(Math.Abs(a - b) > 0.02 && Math.Abs(b - c) > 0.02 && Math.Abs(a - c) > 0.02, Is.True, $"phases {a}, {b}, {c}");
            Assert.That(ModelMotion.PumpPhase(16.00002f), Is.EqualTo(c), "float noise in a node's matrix keeps the phase");
            Assert.That(ModelMotion.PumpDegrees(PartMotion.BeamPump, stroke / 4, 0.5), Is.EqualTo(-ModelMotion.PumpBeamDegrees).Within(1e-3f), "half a stroke out of step");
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
