using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Audio;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Audio;

namespace OpenSkylines.Tests
{
    public class AudioTests
    {
        static ModPackage Package(string id, string audioToml, params string[] files)
        {
            var contents = files.ToDictionary(f => f, _ => "not really audio");
            contents[AudioCatalog.FileName] = audioToml;
            return ModPackage.FromMemory($"id = \"{id}\"\nversion = \"1.0.0\"\n", contents);
        }

        // ------------------------------------------------------------------ mixer

        [Test]
        public void TheMixerHasAGroupAndAVolumeForEveryChannel()
        {
            AudioMixer mixer = Resources.Load<AudioMixer>(GameAudio.MixerResource);
            Assert.That(mixer, Is.Not.Null, "Resources/Audio/GameMixer.mixer");
            Assert.That(mixer.FindMatchingGroups("Master/World/Effects"), Has.Length.EqualTo(1));
            Assert.That(mixer.FindMatchingGroups("Master/World/Ambience"), Has.Length.EqualTo(1));
            Assert.That(mixer.FindMatchingGroups("Master/Interface"), Has.Length.EqualTo(1));
            Assert.That(mixer.FindMatchingGroups("Master/Music"), Has.Length.EqualTo(1));
            foreach (string parameter in new[] { "MasterVolume", "EffectsVolume", "AmbienceVolume", "InterfaceVolume", "MusicVolume", "WorldLowpass" })
            {
                Assert.That(mixer.GetFloat(parameter, out _), Is.True, $"exposed parameter {parameter}");
            }
        }

        [Test]
        public void VolumesBecomeDecibels()
        {
            Assert.That(AudioMath.LinearToDecibels(1f), Is.EqualTo(0f).Within(1e-4f));
            Assert.That(AudioMath.LinearToDecibels(0.5f), Is.EqualTo(-6.02f).Within(0.01f));
            Assert.That(AudioMath.LinearToDecibels(0f), Is.EqualTo(AudioMath.SilentDecibels));
            Assert.That(AudioMath.DecibelsToLinear(AudioMath.LinearToDecibels(0.3f)), Is.EqualTo(0.3f).Within(1e-4f));
            Assert.That(AudioMath.MuffleCutoff(0f, 22000f, 700f), Is.EqualTo(22000f).Within(1f));
            Assert.That(AudioMath.MuffleCutoff(1f, 22000f, 700f), Is.EqualTo(700f).Within(1f));
            // Halfway in pitch, not in hertz.
            Assert.That(AudioMath.MuffleCutoff(0.5f, 22000f, 700f), Is.EqualTo(Mathf.Sqrt(22000f * 700f)).Within(1f));
        }

        // ------------------------------------------------------------------ catalog

        [Test]
        public void LaterPackagesReplaceSoundsAndAddMusic()
        {
            ModPackage core = Package("core.audio", @"
[sounds]
""ui.click"" = [""a.ogg"", ""b.ogg""]
""ambience.sea"" = ""sea.ogg""
[gain]
""ui.click"" = 0.5
[music]
""m/one.ogg"" = ""One""
[commands]
BuildRoadCommand = ""city.road.build""
", "a.ogg", "b.ogg", "sea.ogg", "m/one.ogg");
            ModPackage mod = Package("someone.sounds", @"
[sounds]
""ui.click"" = ""click.wav""
""ambience.sea"" = []
[music]
""two.mp3"" = ""Two""
", "click.wav", "two.mp3");

            var errors = new List<string>();
            AudioCatalog catalog = AudioCatalog.Build(new[] { core, mod }, errors);
            Assert.That(errors, Is.Empty);
            Assert.That(catalog.TryGet("ui.click", out SoundDefinition click));
            Assert.That(click.Variants.Single().Path, Is.EqualTo("click.wav"));
            Assert.That(click.From, Is.EqualTo("someone.sounds"));
            Assert.That(click.Gain, Is.EqualTo(1f), "a replaced sound starts again from gain 1");
            Assert.That(catalog.TryGet("ambience.sea", out _), Is.False, "an empty list silences a sound");
            Assert.That(catalog.Music.Select(m => m.Title), Is.EqualTo(new[] { "One", "Two" }));
            Assert.That(catalog.Music[0].Key, Is.EqualTo("core.audio:m/one.ogg"));
            Assert.That(catalog.CommandSounds["BuildRoadCommand"], Is.EqualTo("city.road.build"));
        }

        [Test]
        public void APlaylistCanReplaceTheMusicBeforeIt()
        {
            ModPackage core = Package("core.audio", "[music]\n\"one.ogg\" = \"One\"\n", "one.ogg");
            ModPackage mod = Package("someone.soundtrack", "[playlist]\nreplace = true\n[music]\n\"x.ogg\" = \"X\"\n", "x.ogg");
            AudioCatalog catalog = AudioCatalog.Build(new[] { core, mod });
            Assert.That(catalog.Music.Select(m => m.Title), Is.EqualTo(new[] { "X" }));
        }

        [Test]
        public void ProblemsAreReportedAndSkipOnlyTheirEntry()
        {
            ModPackage bad = Package("someone.broken", @"
[sounds]
""ui.click"" = ""missing.ogg""
""ui.hover"" = ""notes.txt""
""ui.open"" = ""../escape.ogg""
""ui.close"" = 3
""ui.select"" = ""ok.ogg""
[gain]
""ui.select"" = 5
[extra]
x = 1
", "notes.txt", "ok.ogg");
            var errors = new List<string>();
            AudioCatalog catalog = AudioCatalog.Build(new[] { bad }, errors);
            Assert.That(catalog.TryGet("ui.select", out SoundDefinition select));
            Assert.That(select.Gain, Is.EqualTo(1f));
            Assert.That(catalog.TryGet("ui.click", out _), Is.False);
            Assert.That(errors.Count, Is.EqualTo(6), string.Join("\n", errors));
            Assert.That(errors.Any(e => e.Contains("missing.ogg")));
            Assert.That(errors.Any(e => e.Contains("[extra]") || e.Contains("'extra'")));
        }

        [Test]
        public void SoundsPlayOnTheChannelTheirNameSays()
        {
            Assert.That(AudioCatalog.ChannelOf("ui.click"), Is.EqualTo(AudioChannel.Interface));
            Assert.That(AudioCatalog.ChannelOf("ambience.sea"), Is.EqualTo(AudioChannel.Ambience));
            Assert.That(AudioCatalog.ChannelOf("city.bulldoze"), Is.EqualTo(AudioChannel.Effects));
            Assert.That(AmbiencePlayer.ChannelOf(AmbienceLayer.Traffic), Is.EqualTo(AudioChannel.Effects));
            Assert.That(AmbiencePlayer.ChannelOf(AmbienceLayer.Birds), Is.EqualTo(AudioChannel.Ambience));
        }

        [Test]
        public void TheBaseAudioPackageIsComplete()
        {
            string folder = Path.Combine(ModPaths.BasePackagesFolder, "core.audio");
            using ModPackage core = ModPackage.Open(folder);
            var errors = new List<string>();
            AudioCatalog catalog = AudioCatalog.Build(new[] { core }, errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            foreach (AmbienceLayer layer in Enum.GetValues(typeof(AmbienceLayer)))
            {
                Assert.That(catalog.TryGet(AmbiencePlayer.SoundId(layer), out _), $"no loop for {layer}");
            }

            foreach (string id in new[] { "ui.click", "ui.hover", "ui.toggle.on", "ui.toggle.off", "ui.slider", "ui.select", "ui.open", "ui.close",
                         "ui.error", "ui.notify.info", "ui.notify.notable", "ui.notify.warning", "ui.notify.critical", "ui.achievement",
                         AlertSoundRules.Siren, AlertSoundRules.CrossingBell, AlertSoundRules.Horn })
            {
                Assert.That(catalog.TryGet(id, out _), $"no sound {id}");
            }

            foreach (string id in catalog.CommandSounds.Values)
            {
                Assert.That(catalog.TryGet(id, out _), $"a command plays the unknown sound {id}");
            }

            Assert.That(catalog.Music, Is.Not.Empty);
            Assert.That(File.Exists(Path.Combine(folder, "CREDITS.md")), "every audio package credits its files");
        }

        // ------------------------------------------------------------------ music

        [Test]
        public void ShuffledMusicPlaysEveryIncludedTrackBeforeRepeating()
        {
            var queue = new MusicQueue();
            queue.Reset(6, -1);
            bool[] included = { true, true, false, true, true, true };
            var random = new System.Random(4);
            var played = new List<int>();
            for (int i = 0; i < 10; i++)
            {
                int next = queue.Next(included, true, random);
                queue.Played(next);
                played.Add(next);
            }

            Assert.That(played.Take(5).OrderBy(i => i), Is.EqualTo(new[] { 0, 1, 3, 4, 5 }));
            Assert.That(played.Skip(5).OrderBy(i => i), Is.EqualTo(new[] { 0, 1, 3, 4, 5 }));
            Assert.That(played[5], Is.Not.EqualTo(played[4]), "a new round does not start with the track just played");
            Assert.That(played, Has.No.Member(2));
        }

        [Test]
        public void MusicInOrderSkipsLeftOutTracksAndGoesBack()
        {
            var queue = new MusicQueue();
            queue.Reset(4, -1);
            bool[] included = { true, false, true, true };
            var order = new List<int>();
            for (int i = 0; i < 4; i++)
            {
                int next = queue.Next(included, false, null);
                queue.Played(next);
                order.Add(next);
            }

            Assert.That(order, Is.EqualTo(new[] { 0, 2, 3, 0 }));
            Assert.That(queue.Previous(included), Is.EqualTo(3));
            queue.StepBack();
            queue.Played(3);
            Assert.That(queue.Previous(included), Is.EqualTo(2));
            Assert.That(queue.Next(new bool[4], false, null), Is.EqualTo(-1));
        }

        // ------------------------------------------------------------------ ambience

        sealed class Fixed : IAmbienceSource
        {
            readonly Func<float2, int> m_Layer;
            public Fixed(Func<float2, int> layer) => m_Layer = layer;

            public void Listen(float2 xz, in AmbienceContext context, float[] levels)
            {
                int layer = m_Layer(xz);
                if (layer >= 0) levels[layer] += 1f;
            }
        }

        static TerrainMap FlatMap(float height) => new TerrainMap(MapDefinition.Create(4096f, 4096f, 8f), new FlatHeightSource(height));

        [Test]
        public void TheSeaIsHeardOnTheSideItIsOn()
        {
            using TerrainMap map = FlatMap(10f);
            var listener = new AmbienceListener();
            var seaToTheEast = new Fixed(xz => xz.x > 0 ? (int)AmbienceLayer.Sea : -1);
            var context = new AmbienceContext(map, 12f);

            listener.Listen(new[] { seaToTheEast }, context, new float3(0, 10, 0), 0f, 200f);
            Assert.That(listener.Volume[(int)AmbienceLayer.Sea], Is.GreaterThan(0.3f));
            Assert.That(listener.Pan[(int)AmbienceLayer.Sea], Is.GreaterThan(0.3f), "looking north, east is on the right");

            listener.Listen(new[] { seaToTheEast }, context, new float3(0, 10, 0), 180f, 200f);
            Assert.That(listener.Pan[(int)AmbienceLayer.Sea], Is.LessThan(-0.3f), "looking south, east is on the left");
        }

        [Test]
        public void ZoomingOutFadesTheCrowdAndRaisesTheWind()
        {
            using TerrainMap map = FlatMap(10f);
            var listener = new AmbienceListener();
            var crowd = new Fixed(_ => (int)AmbienceLayer.Crowd);
            var context = new AmbienceContext(map, 12f);

            listener.Listen(new[] { crowd }, context, new float3(0, 10, 0), 0f, 80f);
            float crowdNear = listener.Volume[(int)AmbienceLayer.Crowd], windNear = listener.Volume[(int)AmbienceLayer.Wind];
            listener.Listen(new[] { crowd }, context, new float3(0, 10, 0), 0f, 2500f);
            Assert.That(listener.Volume[(int)AmbienceLayer.Crowd], Is.LessThan(crowdNear * 0.3f));
            Assert.That(listener.Volume[(int)AmbienceLayer.Wind], Is.GreaterThan(windNear + 0.3f));
        }

        [Test]
        public void TheMapsSeaAndPlanAreHeard()
        {
            using TerrainMap sea = FlatMap(-5f);
            var listener = new AmbienceListener();
            listener.Listen(new IAmbienceSource[] { TerrainAmbience.Instance, LandUseAmbience.Instance }, new AmbienceContext(sea, 12f), new float3(0, -5, 0), 0f, 150f);
            Assert.That(listener.Volume[(int)AmbienceLayer.Sea], Is.GreaterThan(0.5f));
            Assert.That(listener.Volume[(int)AmbienceLayer.Birds], Is.EqualTo(0f), "no birds singing on open water");

            using TerrainMap land = FlatMap(30f);
            listener.Listen(new IAmbienceSource[] { TerrainAmbience.Instance, LandUseAmbience.Instance }, new AmbienceContext(land, 12f), new float3(0, 30, 0), 0f, 150f);
            Assert.That(listener.Volume[(int)AmbienceLayer.Sea], Is.EqualTo(0f));
            Assert.That(listener.Volume[(int)AmbienceLayer.Birds], Is.GreaterThan(0.3f), "unplanned land is nature");
            listener.Listen(new IAmbienceSource[] { TerrainAmbience.Instance, LandUseAmbience.Instance }, new AmbienceContext(land, 1f), new float3(0, 30, 0), 0f, 150f);
            Assert.That(listener.Volume[(int)AmbienceLayer.Birds], Is.EqualTo(0f), "birds sleep at night");
            Assert.That(listener.Volume[(int)AmbienceLayer.Insects], Is.GreaterThan(0.3f));
        }

        [Test]
        public void RainAndWindFollowTheWeather()
        {
            using TerrainMap land = FlatMap(30f);
            var listener = new AmbienceListener();
            IAmbienceSource[] sources = { TerrainAmbience.Instance, LandUseAmbience.Instance };
            listener.Listen(sources, new AmbienceContext(land, 12f, 0f, 1f), new float3(0, 30, 0), 0f, 150f);
            float dryBirds = listener.Volume[(int)AmbienceLayer.Birds], calmWind = listener.Volume[(int)AmbienceLayer.Wind];
            Assert.That(listener.Volume[(int)AmbienceLayer.Rain], Is.EqualTo(0f));

            listener.Listen(sources, new AmbienceContext(land, 12f, 10f, 18f), new float3(0, 30, 0), 0f, 150f);
            Assert.That(listener.Volume[(int)AmbienceLayer.Rain], Is.GreaterThan(0.7f));
            Assert.That(listener.Volume[(int)AmbienceLayer.Birds], Is.LessThan(dryBirds * 0.5f), "birds hide in the rain");
            Assert.That(listener.Volume[(int)AmbienceLayer.Wind], Is.GreaterThan(calmWind + 0.3f), "a gale is loud");
        }

        [Test]
        public void NoMapNoAmbience()
        {
            var listener = new AmbienceListener();
            listener.Listen(new[] { new Fixed(_ => 0) }, default, float3.zero, 0f, 100f);
            Assert.That(listener.Volume.All(v => v == 0f));
        }

        [Test]
        public void TheCrowdAndTheTrafficAreTheRealOnes()
        {
            Assert.That(AmbienceSources.Activity, Is.SameAs(AmbienceSources.Agents), "no stand-in");
            using TerrainMap land = FlatMap(30f);
            var listener = new AmbienceListener();
            IAmbienceSource[] sources = { ActivityAmbience.Instance };
            var context = new AmbienceContext(land, 12f);
            ActivityGrid grid = AmbienceSources.Agents.Grid;
            try
            {
                grid.Clear();
                listener.Listen(sources, context, new float3(0, 30, 0), 0f, 80f);
                Assert.That(listener.Volume[(int)AmbienceLayer.Crowd], Is.EqualTo(0f), "an empty street is silent");
                Assert.That(listener.Volume[(int)AmbienceLayer.Traffic], Is.EqualTo(0f));

                for (int x = -40; x <= 40; x += 8)
                {
                    grid.AddPeople(x, 0f, 1f);
                    grid.AddVehicles(x, 8f, 1f);
                }

                listener.Listen(sources, context, new float3(0, 30, 0), 0f, 80f);
                Assert.That(listener.Volume[(int)AmbienceLayer.Crowd], Is.GreaterThan(0.2f));
                Assert.That(listener.Volume[(int)AmbienceLayer.Traffic], Is.GreaterThan(0.2f));
            }
            finally
            {
                grid.Clear();
            }
        }

        [Test]
        public void RoadsAndTheHourAreKnown()
        {
            var grid = new RoadDensityGrid();
            var line = new List<float3>();
            for (int i = 0; i <= 40; i++) line.Add(new float3(i * 10f, 0f, 5f));
            grid.Rebuild(new[] { line }, 7);
            Assert.That(grid.Version, Is.EqualTo(7u));
            Assert.That(grid.Density(new float2(200f, 5f)), Is.GreaterThan(0.2f));
            Assert.That(grid.Density(new float2(200f, 600f)), Is.EqualTo(0f));

            Assert.That(new AmbienceContext(null, 3f).Daylight, Is.EqualTo(0f));
            Assert.That(new AmbienceContext(null, 13f).Daylight, Is.EqualTo(1f));
        }
    }
}
