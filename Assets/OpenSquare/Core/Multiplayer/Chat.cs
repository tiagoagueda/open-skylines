using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Politics;

namespace OpenSquare.Core.Multiplayer
{
    /// <summary>
    /// What a chat text may be (issue #805, docs/MULTIPLAYER.md "Chat"). Text
    /// from another machine is untrusted: it is cleaned on the way out and
    /// again on the way in, whatever the sender did.
    /// </summary>
    public static class ChatText
    {
        /// <summary>A message is at most this many UTF-16 units.</summary>
        public const int MaxChars = 200;

        /// <summary>No UTF-16 unit takes more than 3 bytes of UTF-8.</summary>
        public const int MaxBytes = MaxChars * 3;

        /// <summary>Combining marks in a row at most: more only piles ink over the lines around.</summary>
        public const int MaxMarks = 8;

        /// <summary>
        /// One line of at most <paramref name="maxChars"/>: no control
        /// characters, no bidirectional or other invisible format characters
        /// (the two joiners some scripts and emoji need are kept), no unpaired
        /// surrogates, runs of spaces and line breaks made one space, trimmed.
        /// Null when nothing to read is left.
        /// </summary>
        public static string Clean(string raw, int maxChars = MaxChars)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            var b = new StringBuilder();
            bool space = false, readable = false;
            int marks = 0;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                int length = 1;
                if (char.IsSurrogate(c))
                {
                    if (!char.IsHighSurrogate(c) || i + 1 >= raw.Length || !char.IsLowSurrogate(raw[i + 1])) continue;
                    length = 2;
                }

                int code = length == 2 ? char.ConvertToUtf32(c, raw[i + 1]) : c;
                UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(raw, i);
                i += length - 1;
                if (length == 1 && char.IsWhiteSpace(c))
                {
                    space = true;
                    continue;
                }

                if (Refused(code, category)) continue;
                bool joiner = code == 0x200C || code == 0x200D;
                bool mark = category == UnicodeCategory.NonSpacingMark || category == UnicodeCategory.EnclosingMark;
                if (mark && ++marks > MaxMarks) continue;
                if (!mark && !joiner) marks = 0;
                int gap = space && b.Length > 0 ? 1 : 0;
                if (b.Length + gap + length > maxChars) break;
                if (gap == 1) b.Append(' ');
                space = false;
                b.Append(raw, i - length + 1, length);
                readable |= !mark && !joiner;
            }

            return readable ? b.ToString() : null;
        }

        static bool Refused(int code, UnicodeCategory category)
        {
            if (code == 0x200C || code == 0x200D) return false;

            // The bidirectional controls by number too: older Unicode tables (Unity's Mono) may not know them all.
            if (code == 0x061C || code == 0x200E || code == 0x200F || (code >= 0x202A && code <= 0x202E) || (code >= 0x2060 && code <= 0x206F)) return true;

            // Letters and symbols that show nothing.
            if (code == 0x115F || code == 0x1160 || code == 0x3164 || code == 0xFFA0 || code == 0x2800) return true;

            // Noncharacters.
            if ((code >= 0xFDD0 && code <= 0xFDEF) || (code & 0xFFFE) == 0xFFFE) return true;

            return category == UnicodeCategory.Control || category == UnicodeCategory.Format
                   || category == UnicodeCategory.LineSeparator || category == UnicodeCategory.ParagraphSeparator;
        }
    }

    /// <summary>
    /// A chat message's bytes, carried in the session's lobby messages: the
    /// kind byte <see cref="LobbyEnvelopeKind.Chat"/>, a 16-bit length and
    /// that much strict UTF-8, nothing after. Who sent it is not in the
    /// bytes: the session says, from the connection.
    /// </summary>
    public static class ChatWire
    {
        const int Header = 3;
        static readonly UTF8Encoding s_Strict = new UTF8Encoding(false, true);

        public static byte[] Write(string cleaned)
        {
            byte[] text = s_Strict.GetBytes(cleaned ?? string.Empty);
            if (text.Length > ChatText.MaxBytes) throw new ArgumentException("a chat message too long", nameof(cleaned));
            var data = new byte[Header + text.Length];
            data[0] = (byte)LobbyEnvelopeKind.Chat;
            data[1] = (byte)text.Length;
            data[2] = (byte)(text.Length >> 8);
            Buffer.BlockCopy(text, 0, data, Header, text.Length);
            return data;
        }

        /// <summary>False (never throws) for anything but one message within bounds. The text is not cleaned yet.</summary>
        public static bool TryRead(byte[] data, out string text)
        {
            text = null;
            if (data == null || data.Length < Header || data.Length > Header + ChatText.MaxBytes || data[0] != (byte)LobbyEnvelopeKind.Chat) return false;
            if ((data[1] | data[2] << 8) != data.Length - Header) return false;
            try
            {
                text = s_Strict.GetString(data, Header, data.Length - Header);
                return true;
            }
            catch (ArgumentException)
            {
                return false;   // not UTF-8
            }
        }
    }

    /// <summary>One line of chat as this machine shows it: the sender's name and role when it arrived.</summary>
    public sealed class ChatMessage
    {
        public int Player { get; }
        public string Name { get; }
        public string Role { get; }
        public string Text { get; }

        /// <summary>Said by this machine's player.</summary>
        public bool Own { get; }

        public ChatMessage(int player, string name, string role, string text, bool own)
        {
            Player = player;
            Name = name ?? string.Empty;
            Role = role ?? string.Empty;
            Text = text ?? string.Empty;
            Own = own;
        }

        /// <summary>"Name (role): text". Show it as plain text, never as rich text.</summary>
        public string Line => Translations.T("{0}: {1}", Translations.T("{0} ({1})", Name, Role), Text);
    }

    /// <summary>
    /// The chat of the running session on this machine. Never part of the
    /// simulation: nothing here is a command, is saved or is hashed.
    /// </summary>
    public sealed class ChatLog
    {
        public const int MaxMessages = 100;

        readonly List<ChatMessage> m_Messages = new List<ChatMessage>();

        /// <summary>The last <see cref="MaxMessages"/>, oldest first.</summary>
        public IReadOnlyList<ChatMessage> Messages => m_Messages;

        /// <summary>Every message ever added (it goes on counting once old ones are forgotten).</summary>
        public long Total { get; private set; }

        public event Action<ChatMessage> Added;

        readonly HashSet<int> m_Muted = new HashSet<int>();

        /// <summary>The players whose lines this machine does not show (issue #805). Local to this machine: they still play, and nothing is sent.</summary>
        public IEnumerable<int> Muted => m_Muted;

        public bool IsMuted(int player) => m_Muted.Contains(player);

        /// <summary>Hides a player's lines here, or shows them again. Nothing is sent to anyone.</summary>
        public void SetMuted(int player, bool muted)
        {
            if (muted) m_Muted.Add(player);
            else m_Muted.Remove(player);
        }

        internal void Add(ChatMessage message)
        {
            if (!message.Own && m_Muted.Contains(message.Player)) return;
            if (m_Messages.Count >= MaxMessages) m_Messages.RemoveAt(0);
            m_Messages.Add(message);
            Total++;
            Added?.Invoke(message);
        }
    }

    /// <summary>
    /// The typed commands that mute a player here (issue #805): "/mute Name"
    /// and "/unmute Name", the name as the lobby shows it, without case
    /// mattering. Nothing is sent: a mute is this machine's own.
    /// </summary>
    public static class ChatMute
    {
        /// <summary>True when <paramref name="text"/> is one of the two commands; <paramref name="name"/> is what follows, trimmed (may be empty).</summary>
        public static bool TryParse(string text, out bool muted, out string name)
        {
            muted = false;
            name = null;
            string t = (text ?? string.Empty).Trim();
            if (!t.StartsWith("/", StringComparison.Ordinal)) return false;
            int space = t.IndexOf(' ');
            string command = space < 0 ? t.Substring(1) : t.Substring(1, space - 1);
            if (string.Equals(command, "mute", StringComparison.OrdinalIgnoreCase)) muted = true;
            else if (string.Equals(command, "unmute", StringComparison.OrdinalIgnoreCase)) muted = false;
            else return false;
            name = space < 0 ? string.Empty : t.Substring(space + 1).Trim();
            return true;
        }

        /// <summary>The player of the lobby with that name (case ignored), or null.</summary>
        public static LobbyPlayer Find(LobbyState lobby, string name)
        {
            if (lobby == null || string.IsNullOrEmpty(name)) return null;
            return lobby.Players.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>A player's role in words, from what this machine holds: nothing a sender says counts.</summary>
    public static class ChatRoles
    {
        /// <summary>
        /// With <paramref name="government"/> (the one the player belongs to,
        /// once the game runs): the offices they hold, the head's first.
        /// Before that: their seat in the lobby. "Watching" with neither.
        /// <paramref name="definition"/> names the lobby seat's office.
        /// </summary>
        public static string Of(int player, LobbyState lobby, GovernanceState government, GovernanceDefinition definition)
        {
            if (government != null)
            {
                List<string> offices = government.OfficesOf(player)
                    .OrderBy(o => o.Id == government.Definition.HeadOffice ? 0 : 1)
                    .Select(o => o.Name).ToList();
                return offices.Count > 0 ? string.Join(", ", offices) : Translations.T("Watching");
            }

            LobbySeat seat = lobby?.SeatOf(player);
            if (seat == null) return Translations.T("Watching");
            string office = seat.IsHead
                ? definition?.Office(definition.HeadOffice)?.Name ?? Translations.T("Mayor")
                : definition?.Office(seat.Office)?.Name ?? seat.Office;
            if (seat.Municipality == LobbyState.GovernedMunicipality) return office;
            string where = ChatText.Clean(lobby.Municipality(seat.Municipality)?.Name, LobbyState.MaxMunicipalityNameChars)
                           ?? Translations.T("Neighbour {0}", seat.Municipality - 1);
            return Translations.T("{0}, {1}", office, where);
        }
    }
}
