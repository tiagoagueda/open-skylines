using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace OpenSkylines.Presentation.Audio
{
    /// <summary>
    /// Linux: MPRIS 2 over the D-Bus session bus, which Firefox, Chromium,
    /// Spotify, Rhythmbox, VLC and most players speak (on X11 and Wayland, and
    /// from Flatpak and Snap). Calls <c>libdbus-1</c>, present on every desktop
    /// Linux, through P/Invoke; no native shim. Follows the player that plays,
    /// or the one that played last (<see cref="SystemMediaRules.PickPlayer"/>).
    /// </summary>
    public sealed class MprisMediaSession : IExternalMediaSession
    {
        const string Prefix = "org.mpris.MediaPlayer2.";
        const string ObjectPath = "/org/mpris/MediaPlayer2";
        const string PlayerInterface = "org.mpris.MediaPlayer2.Player";
        const string RootInterface = "org.mpris.MediaPlayer2";
        const string PropertiesInterface = "org.freedesktop.DBus.Properties";
        const int TimeoutMs = 400;

        readonly Dictionary<string, long> m_LastPlaying = new Dictionary<string, long>(StringComparer.Ordinal);
        readonly Dictionary<string, string> m_Identities = new Dictionary<string, string>(StringComparer.Ordinal);
        IntPtr m_Connection;
        string m_Current;
        long m_Polls;

        public MprisMediaSession()
        {
            IntPtr error = NewError();
            try
            {
                m_Connection = dbus_bus_get_private(BusSession, error);
                if (m_Connection == IntPtr.Zero)
                {
                    Problem = "No D-Bus session bus (" + ErrorMessage(error) + ").";
                    return;
                }

                // libdbus would otherwise end the whole game if the bus goes away.
                dbus_connection_set_exit_on_disconnect(m_Connection, 0);
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException)
            {
                Problem = "libdbus-1 is not installed (" + e.Message + ").";
                m_Connection = IntPtr.Zero;
            }
            finally
            {
                FreeError(error);
            }
        }

        public string Name => "MPRIS (D-Bus)";

        public bool IsAvailable => m_Connection != IntPtr.Zero;

        public bool KnowsWhatIsPlaying => true;

        public string Problem { get; }

        public ExternalMediaInfo Poll()
        {
            if (m_Connection == IntPtr.Zero) return ExternalMediaInfo.Nothing;
            m_Polls++;
            var names = new List<string>();
            foreach (string name in ListNames())
            {
                if (name.StartsWith(Prefix, StringComparison.Ordinal)) names.Add(name);
            }

            if (names.Count == 0)
            {
                m_Current = null;
                return ExternalMediaInfo.Nothing;
            }

            var states = new List<(ExternalPlayback, long)>();
            var details = new List<(string title, string artist)>();
            foreach (string name in names)
            {
                (ExternalPlayback playback, string title, string artist) = ReadPlayer(name);
                if (playback == ExternalPlayback.Playing) m_LastPlaying[name] = m_Polls;
                m_LastPlaying.TryGetValue(name, out long last);
                states.Add((playback, last));
                details.Add((title, artist));
            }

            int pick = SystemMediaRules.PickPlayer(states);
            m_Current = names[pick];
            return new ExternalMediaInfo(states[pick].Item1 == ExternalPlayback.None ? ExternalPlayback.Stopped : states[pick].Item1,
                details[pick].title, details[pick].artist, Identity(m_Current));
        }

        public void PlayPause() => Command("PlayPause");

        public void Next() => Command("Next");

        public void Previous() => Command("Previous");

        void Command(string method)
        {
            if (m_Connection == IntPtr.Zero) return;
            if (m_Current == null) Poll();
            if (m_Current == null) return;
            IntPtr reply = Call(m_Current, ObjectPath, PlayerInterface, method);
            if (reply != IntPtr.Zero) dbus_message_unref(reply);
        }

        public void Dispose()
        {
            if (m_Connection == IntPtr.Zero) return;
            dbus_connection_close(m_Connection);
            dbus_connection_unref(m_Connection);
            m_Connection = IntPtr.Zero;
        }

        // ------------------------------------------------------------------ MPRIS

        List<string> ListNames()
        {
            var names = new List<string>();
            IntPtr reply = Call("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "ListNames");
            if (reply == IntPtr.Zero) return names;
            IntPtr iter = NewIter(), items = NewIter();
            try
            {
                if (dbus_message_iter_init(reply, iter) != 0 && dbus_message_iter_get_arg_type(iter) == TypeArray)
                {
                    dbus_message_iter_recurse(iter, items);
                    while (dbus_message_iter_get_arg_type(items) == TypeString)
                    {
                        names.Add(ReadString(items));
                        dbus_message_iter_next(items);
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(iter);
                Marshal.FreeHGlobal(items);
                dbus_message_unref(reply);
            }

            return names;
        }

        (ExternalPlayback, string, string) ReadPlayer(string name)
        {
            ExternalPlayback playback = ExternalPlayback.None;
            string title = null, artist = null;
            IntPtr reply = Call(name, ObjectPath, PropertiesInterface, "GetAll", PlayerInterface);
            if (reply == IntPtr.Zero) return (playback, title, artist);
            IntPtr iter = NewIter();
            try
            {
                if (dbus_message_iter_init(reply, iter) != 0)
                {
                    ReadDictionary(iter, (key, value) =>
                    {
                        if (key == "PlaybackStatus" && dbus_message_iter_get_arg_type(value) == TypeString)
                        {
                            playback = SystemMediaRules.FromMpris(ReadString(value));
                        }
                        else if (key == "Metadata")
                        {
                            ReadDictionary(value, (field, data) =>
                            {
                                if (field == "xesam:title") title = ReadStringOrFirst(data);
                                else if (field == "xesam:artist") artist = ReadStringOrFirst(data, ", ");
                            });
                        }
                    });
                }
            }
            finally
            {
                Marshal.FreeHGlobal(iter);
                dbus_message_unref(reply);
            }

            return (playback, title, artist);
        }

        string Identity(string name)
        {
            if (m_Identities.TryGetValue(name, out string known)) return known;
            string identity = null;
            IntPtr reply = Call(name, ObjectPath, PropertiesInterface, "Get", RootInterface, "Identity");
            if (reply != IntPtr.Zero)
            {
                IntPtr iter = NewIter(), variant = NewIter();
                try
                {
                    if (dbus_message_iter_init(reply, iter) != 0 && dbus_message_iter_get_arg_type(iter) == TypeVariant)
                    {
                        dbus_message_iter_recurse(iter, variant);
                        if (dbus_message_iter_get_arg_type(variant) == TypeString) identity = ReadString(variant);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(iter);
                    Marshal.FreeHGlobal(variant);
                    dbus_message_unref(reply);
                }
            }

            // Without an identity, the bus name says it: org.mpris.MediaPlayer2.firefox.instance_1_42 is Firefox.
            if (identity == null)
            {
                string rest = name.Substring(Prefix.Length);
                int dot = rest.IndexOf('.');
                identity = ExternalMediaInfo.FriendlyAppName(dot > 0 ? rest.Substring(0, dot) : rest);
            }

            m_Identities[name] = identity;
            return identity;
        }

        /// <summary>
        /// Walks an a{sv} at <paramref name="iter"/> (or inside the variant
        /// there), calling <paramref name="entry"/> with each key and an
        /// iterator on the value inside its variant.
        /// </summary>
        static void ReadDictionary(IntPtr iter, Action<string, IntPtr> entry)
        {
            IntPtr inner = NewIter(), array = NewIter(), pair = NewIter(), value = NewIter();
            try
            {
                IntPtr at = iter;
                if (dbus_message_iter_get_arg_type(at) == TypeVariant)
                {
                    dbus_message_iter_recurse(at, inner);
                    at = inner;
                }

                if (dbus_message_iter_get_arg_type(at) != TypeArray) return;
                dbus_message_iter_recurse(at, array);
                while (dbus_message_iter_get_arg_type(array) == TypeDictEntry)
                {
                    dbus_message_iter_recurse(array, pair);
                    if (dbus_message_iter_get_arg_type(pair) == TypeString)
                    {
                        string key = ReadString(pair);
                        dbus_message_iter_next(pair);
                        if (dbus_message_iter_get_arg_type(pair) == TypeVariant)
                        {
                            dbus_message_iter_recurse(pair, value);
                            entry(key, value);
                        }
                    }

                    dbus_message_iter_next(array);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(inner);
                Marshal.FreeHGlobal(array);
                Marshal.FreeHGlobal(pair);
                Marshal.FreeHGlobal(value);
            }
        }

        /// <summary>A string, or the strings of an array of them joined (xesam:artist is a list).</summary>
        static string ReadStringOrFirst(IntPtr iter, string separator = null)
        {
            int type = dbus_message_iter_get_arg_type(iter);
            if (type == TypeString) return ReadString(iter);
            if (type != TypeArray) return null;
            IntPtr items = NewIter();
            try
            {
                dbus_message_iter_recurse(iter, items);
                var parts = new List<string>();
                while (dbus_message_iter_get_arg_type(items) == TypeString)
                {
                    parts.Add(ReadString(items));
                    if (separator == null) break;
                    dbus_message_iter_next(items);
                }

                return parts.Count == 0 ? null : string.Join(separator ?? string.Empty, parts);
            }
            finally
            {
                Marshal.FreeHGlobal(items);
            }
        }

        // ------------------------------------------------------------------ libdbus

        const string Lib = "libdbus-1.so.3";
        const int BusSession = 0;
        const int TypeArray = 'a', TypeString = 's', TypeVariant = 'v', TypeDictEntry = 'e';

        // DBusError is 32 bytes and DBusMessageIter 72 on 64-bit Linux; leave room.
        const int ErrorSize = 64, IterSize = 128;

        [DllImport(Lib)] static extern void dbus_error_init(IntPtr error);
        [DllImport(Lib)] static extern uint dbus_error_is_set(IntPtr error);
        [DllImport(Lib)] static extern void dbus_error_free(IntPtr error);
        [DllImport(Lib)] static extern IntPtr dbus_bus_get_private(int type, IntPtr error);
        [DllImport(Lib)] static extern void dbus_connection_set_exit_on_disconnect(IntPtr connection, uint exit);
        [DllImport(Lib)] static extern void dbus_connection_close(IntPtr connection);
        [DllImport(Lib)] static extern void dbus_connection_unref(IntPtr connection);
        [DllImport(Lib)] static extern IntPtr dbus_message_new_method_call(IntPtr destination, IntPtr path, IntPtr iface, IntPtr method);
        [DllImport(Lib)] static extern IntPtr dbus_connection_send_with_reply_and_block(IntPtr connection, IntPtr message, int timeoutMs, IntPtr error);
        [DllImport(Lib)] static extern void dbus_message_unref(IntPtr message);
        [DllImport(Lib)] static extern void dbus_message_iter_init_append(IntPtr message, IntPtr iter);
        [DllImport(Lib)] static extern uint dbus_message_iter_append_basic(IntPtr iter, int type, ref IntPtr value);
        [DllImport(Lib)] static extern uint dbus_message_iter_init(IntPtr message, IntPtr iter);
        [DllImport(Lib)] static extern int dbus_message_iter_get_arg_type(IntPtr iter);
        [DllImport(Lib)] static extern void dbus_message_iter_recurse(IntPtr iter, IntPtr sub);
        [DllImport(Lib)] static extern uint dbus_message_iter_next(IntPtr iter);
        [DllImport(Lib)] static extern void dbus_message_iter_get_basic(IntPtr iter, out IntPtr value);

        /// <summary>Calls a method with string arguments and waits for the reply (to unref), or zero if it failed.</summary>
        IntPtr Call(string destination, string path, string iface, string method, params string[] args)
        {
            var strings = new List<IntPtr>();
            IntPtr Utf8(string s)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(s);
                IntPtr p = Marshal.AllocHGlobal(bytes.Length + 1);
                Marshal.Copy(bytes, 0, p, bytes.Length);
                Marshal.WriteByte(p, bytes.Length, 0);
                strings.Add(p);
                return p;
            }

            IntPtr message = IntPtr.Zero, error = NewError(), iter = NewIter();
            try
            {
                message = dbus_message_new_method_call(Utf8(destination), Utf8(path), Utf8(iface), Utf8(method));
                if (message == IntPtr.Zero) return IntPtr.Zero;
                dbus_message_iter_init_append(message, iter);
                foreach (string arg in args)
                {
                    IntPtr value = Utf8(arg);
                    dbus_message_iter_append_basic(iter, TypeString, ref value);
                }

                IntPtr reply = dbus_connection_send_with_reply_and_block(m_Connection, message, TimeoutMs, error);
                return dbus_error_is_set(error) != 0 ? IntPtr.Zero : reply;
            }
            finally
            {
                if (message != IntPtr.Zero) dbus_message_unref(message);
                FreeError(error);
                Marshal.FreeHGlobal(iter);
                foreach (IntPtr p in strings) Marshal.FreeHGlobal(p);
            }
        }

        static string ReadString(IntPtr iter)
        {
            dbus_message_iter_get_basic(iter, out IntPtr p);
            if (p == IntPtr.Zero) return null;
            int length = 0;
            while (Marshal.ReadByte(p, length) != 0) length++;
            var bytes = new byte[length];
            Marshal.Copy(p, bytes, 0, length);
            return Encoding.UTF8.GetString(bytes);
        }

        static IntPtr NewIter()
        {
            IntPtr p = Marshal.AllocHGlobal(IterSize);
            for (int i = 0; i < IterSize; i += 8) Marshal.WriteInt64(p, i, 0);
            return p;
        }

        static IntPtr NewError()
        {
            IntPtr p = Marshal.AllocHGlobal(ErrorSize);
            for (int i = 0; i < ErrorSize; i += 8) Marshal.WriteInt64(p, i, 0);
            try
            {
                dbus_error_init(p);
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException)
            {
                // Zeroed is what dbus_error_init would leave; the caller finds out the library is missing.
            }

            return p;
        }

        static string ErrorMessage(IntPtr error)
        {
            IntPtr message = Marshal.ReadIntPtr(error, IntPtr.Size);
            return message == IntPtr.Zero ? "unknown error" : Marshal.PtrToStringAnsi(message);
        }

        static void FreeError(IntPtr error)
        {
            try
            {
                if (dbus_error_is_set(error) != 0) dbus_error_free(error);
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException)
            {
                // Nothing was set.
            }

            Marshal.FreeHGlobal(error);
        }
    }
}
