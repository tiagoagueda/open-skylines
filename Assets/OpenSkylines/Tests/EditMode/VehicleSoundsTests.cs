using System;
using NUnit.Framework;
using OpenSkylines.Presentation.Audio;

namespace OpenSkylines.Tests
{
    /// <summary>Vehicle sounds: how loud and high each is heard, which get a voice, and the synthesised loops.</summary>
    public class VehicleSoundsTests
    {
        static HeardVehicle Heard(int id, float volume) => new HeardVehicle { Id = id, Kind = VehicleSoundKind.Car, Volume = volume, Pitch = 1f };

        [Test]
        public void KindsFollowModeRoleAndLength()
        {
            Assert.That(VehicleSoundRules.KindOf(false, false, false, false, null, 4.5f, 7.5f), Is.EqualTo(VehicleSoundKind.Car));
            Assert.That(VehicleSoundRules.KindOf(false, false, false, false, null, 10f, 7.5f), Is.EqualTo(VehicleSoundKind.Truck));
            Assert.That(VehicleSoundRules.KindOf(true, false, false, false, null, 12f, 7.5f), Is.EqualTo(VehicleSoundKind.Bus));
            Assert.That(VehicleSoundRules.KindOf(true, false, false, false, "trolleybus", 12f, 7.5f), Is.EqualTo(VehicleSoundKind.Tram));
            Assert.That(VehicleSoundRules.KindOf(false, true, false, false, "tram", 30f, 7.5f), Is.EqualTo(VehicleSoundKind.Tram));
            Assert.That(VehicleSoundRules.KindOf(false, false, true, false, "train", 100f, 7.5f), Is.EqualTo(VehicleSoundKind.Train));
            Assert.That(VehicleSoundRules.KindOf(false, false, false, true, null, 1.8f, 7.5f), Is.Null, "bicycles are quiet");
        }

        [Test]
        public void SoundIdsAreCitySounds()
        {
            foreach (VehicleSoundKind kind in Enum.GetValues(typeof(VehicleSoundKind)))
            {
                string id = VehicleSoundRules.SoundId(kind);
                Assert.That(id, Does.StartWith("vehicle."));
                Assert.That(VehicleSoundRules.Range(kind), Is.LessThanOrEqualTo(VehicleSoundRules.MaxRange));
            }

            Assert.That(Enum.GetValues(typeof(VehicleSoundKind)).Length, Is.EqualTo(VehicleSoundRules.Kinds));
        }

        [Test]
        public void FasterIsLouderAndHigher()
        {
            foreach (VehicleSoundKind kind in Enum.GetValues(typeof(VehicleSoundKind)))
            {
                Assert.That(VehicleSoundRules.Level(kind, 0f), Is.GreaterThan(0f), $"{kind} idles");
                Assert.That(VehicleSoundRules.Level(kind, 10f), Is.GreaterThan(VehicleSoundRules.Level(kind, 0f)), kind.ToString());
                Assert.That(VehicleSoundRules.Pitch(kind, 10f), Is.GreaterThan(VehicleSoundRules.Pitch(kind, 0f)), kind.ToString());
                Assert.That(VehicleSoundRules.Pitch(kind, 1000f), Is.LessThan(2f), "pitch is capped");
            }

            Assert.That(VehicleSoundRules.Level(VehicleSoundKind.Truck, 10f), Is.GreaterThan(VehicleSoundRules.Level(VehicleSoundKind.Car, 10f)));
            Assert.That(VehicleSoundRules.Level(VehicleSoundKind.Train, 20f), Is.GreaterThan(VehicleSoundRules.Level(VehicleSoundKind.Truck, 20f)));
        }

        [Test]
        public void FartherIsQuieterAndSilentPastTheRange()
        {
            var car = VehicleSoundKind.Car;
            Assert.That(VehicleSoundRules.Attenuation(car, 0f), Is.EqualTo(1f).Within(0.01f));
            Assert.That(VehicleSoundRules.Attenuation(car, 50f), Is.LessThan(VehicleSoundRules.Attenuation(car, 20f)));
            Assert.That(VehicleSoundRules.Attenuation(car, VehicleSoundRules.Range(car)), Is.EqualTo(0f));
            Assert.That(VehicleSoundRules.Attenuation(VehicleSoundKind.Train, 200f), Is.GreaterThan(0f), "trains carry farther");
        }

        [Test]
        public void PanFollowsTheSide()
        {
            // Listener facing +z: right is +x.
            Assert.That(VehicleSoundRules.Pan(30f, 0f, 1f, 0f, 30f), Is.GreaterThan(0.5f));
            Assert.That(VehicleSoundRules.Pan(-30f, 0f, 1f, 0f, 30f), Is.LessThan(-0.5f));
            Assert.That(VehicleSoundRules.Pan(0f, 30f, 1f, 0f, 30f), Is.EqualTo(0f).Within(1e-5f), "ahead");
            Assert.That(Math.Abs(VehicleSoundRules.Pan(5f, 0f, 1f, 0f, 100f)), Is.LessThan(0.1f), "overhead is in the middle");
        }

        [Test]
        public void TheLoudestGetTheVoices()
        {
            var mixer = new VehicleVoiceMixer(2);
            mixer.Offer(Heard(1, 0.1f));
            mixer.Offer(Heard(2, 0.5f));
            mixer.Offer(Heard(3, 0.3f));
            mixer.Offer(Heard(4, 0.0001f));
            mixer.Assign();
            Assert.That(new[] { mixer.Slot(0).Id, mixer.Slot(1).Id }, Is.EquivalentTo(new[] { 2, 3 }));
        }

        [Test]
        public void AVoiceStaysWithItsVehicleWhileNearlyAsLoud()
        {
            var mixer = new VehicleVoiceMixer(1);
            mixer.Offer(Heard(1, 0.5f));
            mixer.Assign();
            Assert.That(mixer.Slot(0).Id, Is.EqualTo(1));

            // Another is a little louder: the voice stays.
            mixer.Offer(Heard(1, 0.45f));
            mixer.Offer(Heard(2, 0.5f));
            mixer.Assign();
            Assert.That(mixer.Slot(0).Id, Is.EqualTo(1));
            Assert.That(mixer.Slot(0).Volume, Is.EqualTo(0.45f), "with its new level");

            // Much louder: it moves.
            mixer.Offer(Heard(1, 0.2f));
            mixer.Offer(Heard(2, 0.5f));
            mixer.Assign();
            Assert.That(mixer.Slot(0).Id, Is.EqualTo(2));

            // Gone: silent.
            mixer.Assign();
            Assert.That(mixer.Slot(0).Id, Is.EqualTo(-1));
        }

        [Test]
        public void KeptVoicesStayInTheirSlots()
        {
            var mixer = new VehicleVoiceMixer(3);
            mixer.Offer(Heard(1, 0.3f));
            mixer.Offer(Heard(2, 0.2f));
            mixer.Assign();
            int slotOf2 = mixer.Slot(0).Id == 2 ? 0 : mixer.Slot(1).Id == 2 ? 1 : 2;
            mixer.Offer(Heard(5, 0.9f));
            mixer.Offer(Heard(2, 0.25f));
            mixer.Offer(Heard(1, 0.3f));
            mixer.Assign();
            Assert.That(mixer.Slot(slotOf2).Id, Is.EqualTo(2));
            Assert.That(new[] { mixer.Slot(0).Id, mixer.Slot(1).Id, mixer.Slot(2).Id }, Is.EquivalentTo(new[] { 1, 2, 5 }));
        }

        [Test]
        public void TheOrderOfferedDoesNotMatter()
        {
            var a = new VehicleVoiceMixer(2);
            var b = new VehicleVoiceMixer(2);
            for (int i = 0; i < 6; i++) a.Offer(Heard(i, 0.2f));
            for (int i = 5; i >= 0; i--) b.Offer(Heard(i, 0.2f));
            a.Assign();
            b.Assign();
            Assert.That(new[] { a.Slot(0).Id, a.Slot(1).Id }, Is.EqualTo(new[] { b.Slot(0).Id, b.Slot(1).Id }));
        }

        [Test]
        public void SynthesisedLoopsAreDeterministicBoundedAndSeamless()
        {
            foreach (VehicleSoundKind kind in Enum.GetValues(typeof(VehicleSoundKind)))
            {
                float[] samples = VehicleSynth.Render(kind);
                Assert.That(samples.Length, Is.EqualTo((int)(VehicleSynth.SampleRate * VehicleSynth.Seconds)));
                Assert.That(VehicleSynth.Render(kind), Is.EqualTo(samples), $"{kind} is the same every time");

                float peak = 0f, step = 0f, rms = 0f;
                for (int i = 0; i < samples.Length; i++)
                {
                    Assert.That(float.IsNaN(samples[i]), Is.False);
                    peak = Math.Max(peak, Math.Abs(samples[i]));
                    rms += samples[i] * samples[i];
                    if (i > 0) step = Math.Max(step, Math.Abs(samples[i] - samples[i - 1]));
                }

                rms = (float)Math.Sqrt(rms / samples.Length);
                Assert.That(peak, Is.LessThanOrEqualTo(0.9001f), kind.ToString());
                Assert.That(rms, Is.GreaterThan(0.05f), $"{kind} is not silent");
                // The jump from the last sample back to the first is no bigger than any step inside the loop.
                float seam = Math.Abs(samples[0] - samples[samples.Length - 1]);
                Assert.That(seam, Is.LessThanOrEqualTo(step), $"{kind} loops without a click");
            }
        }
    }
}
