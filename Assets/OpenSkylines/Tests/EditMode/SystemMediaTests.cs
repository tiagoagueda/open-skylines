using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Presentation.Audio;

namespace OpenSkylines.Tests
{
    /// <summary>The decisions behind controlling other apps' music; the system calls themselves need a desktop.</summary>
    public class SystemMediaTests
    {
        // ------------------------------------------------------------------ where the controls point

        [Test]
        public void GameMusicNeverControlsTheSystem()
        {
            Assert.That(SystemMediaRules.ControlsSystem(MusicSource.Game, true, true, ExternalPlayback.Playing, false), Is.False);
        }

        [Test]
        public void SystemMediaControlsTheSystemWheneverThereIsAnIntegration()
        {
            Assert.That(SystemMediaRules.ControlsSystem(MusicSource.System, true, true, ExternalPlayback.None, false), Is.True);
            Assert.That(SystemMediaRules.ControlsSystem(MusicSource.System, true, false, ExternalPlayback.None, false), Is.True, "media keys");
            Assert.That(SystemMediaRules.ControlsSystem(MusicSource.System, false, false, ExternalPlayback.None, false), Is.False, "falls back to the game's music");
        }

        [Test]
        public void AutomaticFollowsTheOtherAppOnlyWhileItPlays()
        {
            Assert.That(SystemMediaRules.ControlsSystem(MusicSource.Automatic, true, true, ExternalPlayback.Playing, false), Is.True);
            Assert.That(SystemMediaRules.ControlsSystem(MusicSource.Automatic, true, true, ExternalPlayback.Paused, false), Is.False);
            Assert.That(SystemMediaRules.ControlsSystem(MusicSource.Automatic, true, true, ExternalPlayback.Stopped, false), Is.False);
            Assert.That(SystemMediaRules.ControlsSystem(MusicSource.Automatic, true, true, ExternalPlayback.None, false), Is.False);
        }

        [Test]
        public void AutomaticStaysOnTheOtherAppWhenPausedFromTheGame()
        {
            Assert.That(SystemMediaRules.ControlsSystem(MusicSource.Automatic, true, true, ExternalPlayback.Paused, true), Is.True);
            Assert.That(SystemMediaRules.ControlsSystem(MusicSource.Automatic, true, true, ExternalPlayback.None, true), Is.False, "the app closed");
        }

        [Test]
        public void AutomaticWithMediaKeysOnlyPlaysTheGamesMusic()
        {
            Assert.That(SystemMediaRules.ControlsSystem(MusicSource.Automatic, true, false, ExternalPlayback.None, false), Is.False);
        }

        // ------------------------------------------------------------------ which MPRIS player

        [Test]
        public void ThePlayerThatPlaysWins()
        {
            var players = new List<(ExternalPlayback, long)>
            {
                (ExternalPlayback.Paused, 3),
                (ExternalPlayback.Playing, 9),
                (ExternalPlayback.Stopped, 0),
            };
            Assert.That(SystemMediaRules.PickPlayer(players), Is.EqualTo(1));
        }

        [Test]
        public void WithNothingPlayingTheLastToPlayWins()
        {
            var players = new List<(ExternalPlayback, long)>
            {
                (ExternalPlayback.Paused, 0),
                (ExternalPlayback.Paused, 4),
                (ExternalPlayback.Stopped, 7),
            };
            Assert.That(SystemMediaRules.PickPlayer(players), Is.EqualTo(2));
        }

        [Test]
        public void APausedPlayerBeatsAStoppedOneThatNeverPlayed()
        {
            var players = new List<(ExternalPlayback, long)> { (ExternalPlayback.Stopped, 0), (ExternalPlayback.Paused, 0) };
            Assert.That(SystemMediaRules.PickPlayer(players), Is.EqualTo(1));
            Assert.That(SystemMediaRules.PickPlayer(new List<(ExternalPlayback, long)>()), Is.EqualTo(-1));
        }

        [Test]
        public void SystemStatesAreRead()
        {
            Assert.That(SystemMediaRules.FromMpris("Playing"), Is.EqualTo(ExternalPlayback.Playing));
            Assert.That(SystemMediaRules.FromMpris("Paused"), Is.EqualTo(ExternalPlayback.Paused));
            Assert.That(SystemMediaRules.FromMpris("Stopped"), Is.EqualTo(ExternalPlayback.Stopped));
            Assert.That(SystemMediaRules.FromMpris("Bogus"), Is.EqualTo(ExternalPlayback.None));
            Assert.That(SystemMediaRules.FromWindows(4), Is.EqualTo(ExternalPlayback.Playing));
            Assert.That(SystemMediaRules.FromWindows(2), Is.EqualTo(ExternalPlayback.Playing), "changing track");
            Assert.That(SystemMediaRules.FromWindows(5), Is.EqualTo(ExternalPlayback.Paused));
            Assert.That(SystemMediaRules.FromWindows(3), Is.EqualTo(ExternalPlayback.Stopped));
            Assert.That(SystemMediaRules.FromWindows(0), Is.EqualTo(ExternalPlayback.None));
        }

        // ------------------------------------------------------------------ names

        [TestCase("Spotify.exe", "Spotify")]
        [TestCase(@"C:\Program Files\foobar2000\foobar2000.exe", "Foobar2000")]
        [TestCase("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Spotify")]
        [TestCase("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", "ZuneMusic")]
        [TestCase("AppleInc.AppleMusicWin_nzyj5cx40ttqa!App", "AppleMusicWin")]
        [TestCase("308046B0AF4A39CB", "Firefox")]
        [TestCase("MSEdge", "Microsoft Edge")]
        [TestCase("Chrome", "Google Chrome")]
        [TestCase("vlc", "Vlc")]
        [TestCase("  ", null)]
        [TestCase(null, null)]
        public void AppNamesAreReadable(string id, string expected)
        {
            Assert.That(ExternalMediaInfo.FriendlyAppName(id), Is.EqualTo(expected));
        }

        [Test]
        public void TheTrackJoinsTitleAndArtist()
        {
            Assert.That(new ExternalMediaInfo(ExternalPlayback.Playing, "Song", "Band", "App").Track, Is.EqualTo("Song – Band"));
            Assert.That(new ExternalMediaInfo(ExternalPlayback.Playing, "Song", " ", null).Track, Is.EqualTo("Song"));
            Assert.That(new ExternalMediaInfo(ExternalPlayback.Playing, "", "Band", null).Track, Is.EqualTo("Band"));
            Assert.That(ExternalMediaInfo.Nothing.Track, Is.Null);
            Assert.That(ExternalMediaInfo.Nothing.HasSession, Is.False);
        }

        [Test]
        public void InfoComparesByValue()
        {
            var a = new ExternalMediaInfo(ExternalPlayback.Paused, "Song", "Band", "App");
            Assert.That(a, Is.EqualTo(new ExternalMediaInfo(ExternalPlayback.Paused, "Song", "Band", "App")));
            Assert.That(a, Is.Not.EqualTo(new ExternalMediaInfo(ExternalPlayback.Playing, "Song", "Band", "App")));
        }
    }
}
