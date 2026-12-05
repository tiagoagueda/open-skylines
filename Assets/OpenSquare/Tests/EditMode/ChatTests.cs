using System.Linq;
using NUnit.Framework;
using OpenSquare.Core.Multiplayer;
using OpenSquare.Core.Politics;

namespace OpenSquare.Tests
{
    /// <summary>The chat's pure parts (docs/MULTIPLAYER.md, "Chat"): cleaning untrusted text, its bytes, and the roles shown. Sessions: <c>LobbySessionTests</c>.</summary>
    public class ChatTests
    {
        // Invisible characters are written as four-digit \x escapes, so the source shows them.
        [TestCase("  a \t b\r\n c  ", "a b c")]
        [TestCase("a\x0000b\x001Bc\x009Fd", "abcd")]
        [TestCase("\x202Eevil\x202C \x2066x\x2069 \x200Ey\x200F \x061Cz", "evil x y z")]
        [TestCase("a\x200Bb\xFEFFc\x00ADd\x3164e", "abcde")]
        [TestCase("a\x2028b\x2029c", "a b c")]
        [TestCase("tag\U000E0041s", "tags")]
        [TestCase("\x0645\x06CC\x200C\x062E\x0648", "\x0645\x06CC\x200C\x062E\x0648")]
        [TestCase("ok \U0001F600", "ok \U0001F600")]
        [TestCase("<b>x</b>", "<b>x</b>")]
        public void TextIsCleaned(string raw, string expected)
        {
            Assert.That(ChatText.Clean(raw), Is.EqualTo(expected));
        }

        [Test]
        public void UnpairedSurrogatesGo()
        {
            // Not a TestCase: an attribute's text is stored as UTF-8, which cannot hold them.
            string raw = "a" + (char)0xD800 + "b" + (char)0xDC00 + "c" + (char)0xD800;
            Assert.That(ChatText.Clean(raw), Is.EqualTo("abc"));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase(" \n ")]
        [TestCase("\x202E\x200B\x0007")]
        [TestCase("\x200D\x200C")]
        [TestCase("\x0301\x0301")]
        public void NothingToReadIsNothing(string raw)
        {
            Assert.That(ChatText.Clean(raw), Is.Null);
        }

        [Test]
        public void LengthAndStackedMarksAreBounded()
        {
            Assert.That(ChatText.Clean(new string('x', 5000)).Length, Is.EqualTo(ChatText.MaxChars));

            // A surrogate pair is never cut in half.
            string cut = ChatText.Clean(new string('x', ChatText.MaxChars - 1) + "\U0001F600");
            Assert.That(cut, Is.EqualTo(new string('x', ChatText.MaxChars - 1)));
            const char acute = (char)0x0301;
            Assert.That(ChatText.Clean("e" + new string(acute, 100) + "f"), Is.EqualTo("e" + new string(acute, ChatText.MaxMarks) + "f"));
        }

        [Test]
        public void TheBytesAreStrict()
        {
            byte[] data = ChatWire.Write("olá");
            Assert.That(data[0], Is.EqualTo((byte)LobbyEnvelopeKind.Chat));
            Assert.That(ChatWire.TryRead(data, out string text), Is.True);
            Assert.That(text, Is.EqualTo("olá"));
            Assert.That(ChatWire.TryRead(ChatWire.Write(new string((char)0x20AC, ChatText.MaxChars)), out _), Is.True);

            Assert.That(ChatWire.TryRead(null, out _), Is.False);
            Assert.That(ChatWire.TryRead(new byte[] { 7 }, out _), Is.False);
            Assert.That(ChatWire.TryRead(data.Concat(new byte[] { 0 }).ToArray(), out _), Is.False, "trailing bytes");
            Assert.That(ChatWire.TryRead(data.Take(data.Length - 1).ToArray(), out _), Is.False, "truncated");
            Assert.That(ChatWire.TryRead(new byte[] { 7, 2, 0, 0xC3, 0x28 }, out _), Is.False, "not UTF-8");
            var big = new byte[3 + ChatText.MaxBytes + 1];
            big[0] = 7;
            big[1] = unchecked((byte)(big.Length - 3));
            big[2] = (byte)((big.Length - 3) >> 8);
            Assert.That(ChatWire.TryRead(big, out _), Is.False, "too long");

            // The lobby's own reader does not take it for one of its messages.
            Assert.That(LobbyEnvelope.TryRead(data, out _, out _, out _), Is.False);
        }

        [Test]
        public void AMutedPlayersLinesAreNotKeptHereUntilTheyAreHeardAgain()
        {
            var log = new ChatLog();
            log.Add(new ChatMessage(1, "Bea", "Watching", "hi", false));
            log.SetMuted(1, true);
            Assert.That(log.IsMuted(1), Is.True);
            log.Add(new ChatMessage(1, "Bea", "Watching", "hidden", false));
            log.Add(new ChatMessage(2, "Ana", "Mayor", "shown", false));
            log.Add(new ChatMessage(1, "Bea", "Watching", "my own", true));
            Assert.That(log.Messages.Select(m => m.Text), Is.EqualTo(new[] { "hi", "shown", "my own" }));
            Assert.That(log.Total, Is.EqualTo(3), "what is hidden is not counted either");

            log.SetMuted(1, false);
            log.Add(new ChatMessage(1, "Bea", "Watching", "back", false));
            Assert.That(log.Messages.Last().Text, Is.EqualTo("back"));
            Assert.That(log.IsMuted(1), Is.False);
        }

        [Test]
        public void TheMuteCommandsAreParsedAndNothingElseIsAndNamesAreFound()
        {
            Assert.That(ChatMute.TryParse("/mute Bea", out bool muted, out string who), Is.True);
            Assert.That(muted, Is.True);
            Assert.That(who, Is.EqualTo("Bea"));

            Assert.That(ChatMute.TryParse("  /UNMUTE  Ana Maria ", out muted, out who), Is.True);
            Assert.That(muted, Is.False);
            Assert.That(who, Is.EqualTo("Ana Maria"));

            Assert.That(ChatMute.TryParse("/mute", out muted, out who), Is.True);
            Assert.That(who, Is.Empty, "no name typed");

            Assert.That(ChatMute.TryParse("/muted Bea", out _, out _), Is.False);
            Assert.That(ChatMute.TryParse("say /mute Bea", out _, out _), Is.False);
            Assert.That(ChatMute.TryParse("hello", out _, out _), Is.False);
            Assert.That(ChatMute.TryParse(null, out _, out _), Is.False);

            LobbyState lobby = LobbyState.Create(LobbySessionKind.Mesh, "Ana", new[] { (LobbyState.GovernedMunicipality, "") });
            Assert.That(ChatMute.Find(lobby, "ANA").Number, Is.EqualTo(0), "case ignored");
            Assert.That(ChatMute.Find(lobby, "Bea"), Is.Null);
            Assert.That(ChatMute.Find(lobby, ""), Is.Null);
        }

        [Test]
        public void RolesComeFromTheLobbyThenTheGovernment()
        {
            LobbyState lobby = LobbyState.Create(LobbySessionKind.Mesh, "Ana", new[] { (LobbyState.GovernedMunicipality, "") });
            GovernanceDefinition d = GovernanceDefaults.Minimal();
            string head = d.Office(d.HeadOffice).Name;
            Assert.That(ChatRoles.Of(0, lobby, null, d), Is.EqualTo(head));
            Assert.That(ChatRoles.Of(1, lobby, null, d), Is.EqualTo("Watching"));
            Assert.That(ChatRoles.Of(0, lobby, null, null), Is.EqualTo("Mayor"));

            var government = new GovernanceState(d, VacancyPolicy.Ai);
            Assert.That(government.Seat(d.HeadOffice, 1), Is.True);
            Assert.That(ChatRoles.Of(1, lobby, government, d), Is.EqualTo(head));
            Assert.That(ChatRoles.Of(0, lobby, government, d), Is.EqualTo("Watching"), "the running game wins over the lobby's seats");
        }
    }
}
