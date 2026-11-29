using NUnit.Framework;
using OpenSkylines.Presentation;
using OpenSkylines.Presentation.Cameras;

namespace OpenSkylines.Tests
{
    public sealed class CameraPreferencesTests
    {
        [SetUp]
        [TearDown]
        public void Defaults()
        {
            CameraPreferences.Reset();
            MotionComfort.Reduced = false;
        }

        [Test]
        public void SpeedsStayInRange()
        {
            CameraPreferences.PanSpeed = 0f;
            CameraPreferences.TurnSpeed = 100f;
            CameraPreferences.ZoomSpeed = float.NaN;
            Assert.That(CameraPreferences.PanSpeed, Is.EqualTo(CameraPreferences.MinSpeed));
            Assert.That(CameraPreferences.TurnSpeed, Is.EqualTo(CameraPreferences.MaxSpeed));
            Assert.That(CameraPreferences.ZoomSpeed, Is.EqualTo(1f));
        }

        [Test]
        public void SensitivityAndInvertChangeTheDrag()
        {
            // As the camera always did: right turns clockwise, up tilts towards the horizon.
            Assert.That(CameraPreferences.DragYaw(10f, 0.25f), Is.EqualTo(2.5f).Within(1e-5f));
            Assert.That(CameraPreferences.DragTilt(10f, 0.15f), Is.EqualTo(-1.5f).Within(1e-5f));
            CameraPreferences.TurnSpeed = 2f;
            CameraPreferences.InvertTurn = true;
            Assert.That(CameraPreferences.DragYaw(10f, 0.25f), Is.EqualTo(-5f).Within(1e-5f));
            Assert.That(CameraPreferences.DragTilt(10f, 0.15f), Is.EqualTo(-3f).Within(1e-5f));
            CameraPreferences.InvertTilt = true;
            Assert.That(CameraPreferences.DragTilt(10f, 0.15f), Is.EqualTo(3f).Within(1e-5f));
        }

        [Test]
        public void InvertZoomSwapsTheWheel()
        {
            Assert.That(CameraPreferences.WheelDirection(120f), Is.EqualTo(1f));
            Assert.That(CameraPreferences.WheelDirection(-0.5f), Is.EqualTo(-1f));
            Assert.That(CameraPreferences.WheelDirection(0f), Is.EqualTo(0f));
            CameraPreferences.InvertZoom = true;
            Assert.That(CameraPreferences.WheelDirection(120f), Is.EqualTo(-1f));
        }

        static bool Edge(float border = 8f, bool focused = true, bool photo = false, bool picking = false,
            bool shot = false, bool editor = false, bool inEditorToo = false) =>
            CameraPreferences.EdgeScrollAllowed(border, focused, photo, picking, shot, editor, inEditorToo);

        [Test]
        public void EdgeScrollingFollowsTheSetting()
        {
            Assert.That(Edge(), Is.True);
            CameraPreferences.EdgeScroll = false;
            Assert.That(Edge(), Is.False);
        }

        [Test]
        public void AScriptedScreenshotNeverEdgeScrolls()
        {
            CameraPreferences.EdgeScroll = true;
            Assert.That(Edge(shot: true), Is.False);
            Assert.That(Edge(shot: true, editor: true, inEditorToo: true), Is.False);
        }

        [Test]
        public void NoEdgeScrollingWhenAwayOrBusy()
        {
            Assert.That(Edge(border: 0f), Is.False);
            Assert.That(Edge(focused: false), Is.False);
            Assert.That(Edge(photo: true), Is.False);
            Assert.That(Edge(picking: true), Is.False);
            Assert.That(Edge(editor: true), Is.False);
            Assert.That(Edge(editor: true, inEditorToo: true), Is.True);
        }

        [Test]
        public void ReducedMotionTonesDownLightning()
        {
            Assert.That(MotionComfort.FlashStrength, Is.EqualTo(1f));
            Assert.That(MotionComfort.ShowsFlash(1f, 0.9f), Is.True, "every strike shows normally");
            float fade = MotionComfort.FlashFade;
            float chase = MotionComfort.ChaseTurnSharpness;

            MotionComfort.Reduced = true;
            Assert.That(MotionComfort.FlashStrength, Is.LessThan(0.25f));
            Assert.That(MotionComfort.FlashFade, Is.LessThan(fade), "a soft fade, not a strobe");
            Assert.That(MotionComfort.ShowsFlash(1f, float.NegativeInfinity), Is.True);
            Assert.That(MotionComfort.ShowsFlash(10f, 7f), Is.False);
            Assert.That(MotionComfort.ShowsFlash(14f, 7f), Is.True);
            Assert.That(MotionComfort.ChaseTurnSharpness, Is.LessThan(chase));
        }
    }
}
