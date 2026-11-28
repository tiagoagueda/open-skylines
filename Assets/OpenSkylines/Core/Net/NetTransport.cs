using System;
using System.Globalization;

namespace OpenSkylines.Core.Net
{
    public enum NetConnectionState : byte
    {
        /// <summary>Dialling: frames sent now wait until the connection opens.</summary>
        Connecting,
        Open,

        /// <summary>Closed, by either side or by an error (<see cref="INetConnection.CloseReason"/>). Frames already received can still be read.</summary>
        Closed,
    }

    /// <summary>
    /// One connection to another machine, carrying whole frames (see
    /// <see cref="NetFrames"/>). Pollable from the game's main thread: sending
    /// only queues, receiving only dequeues; the work happens on background
    /// threads (TCP) or nowhere (loopback).
    /// </summary>
    public interface INetConnection : IDisposable
    {
        NetConnectionState State { get; }

        /// <summary>The other side's host as this side sees it (an IP address for TCP), to tell others where to reach it.</summary>
        string RemoteHost { get; }

        /// <summary>Why it closed; null while open.</summary>
        string CloseReason { get; }

        /// <summary>
        /// Grows whenever anything arrives from the other side, keepalives
        /// included: a transport keeps an idle link alive on its own (TCP: a
        /// keepalive frame after a second of quiet, from its writer thread),
        /// so this keeps growing while the other process and the network are
        /// alive, even when the other game's main thread is busy. The session
        /// judges liveness by it (docs/MULTIPLAYER.md, "Liveness").
        /// </summary>
        long Activity { get; }

        /// <summary>Queues one frame. Throws when it is empty or too big; ignored once closed.</summary>
        void Send(byte[] payload);

        bool TryReceive(out byte[] payload);

        /// <summary>Closes after the frames already queued are sent. Dispose closes at once.</summary>
        void Close();
    }

    /// <summary>Where incoming connections arrive.</summary>
    public interface INetListener : IDisposable
    {
        /// <summary>The port others dial (the real one when 0 was asked for).</summary>
        int Port { get; }

        bool TryAccept(out INetConnection connection);
    }

    /// <summary>Opens connections to addresses "host:port".</summary>
    public interface INetDialer
    {
        /// <summary>A connection, at first in <see cref="NetConnectionState.Connecting"/>; it closes with a reason when the address cannot be reached.</summary>
        INetConnection Dial(string address);
    }

    public static class NetAddress
    {
        /// <summary>The default port of a game (TCP), when the player does not choose another.</summary>
        public const int DefaultPort = 47625;

        public static string Join(string host, int port) =>
            host.IndexOf(':') >= 0 && !host.StartsWith("[", StringComparison.Ordinal)
                ? "[" + host + "]:" + port.ToString(CultureInfo.InvariantCulture)
                : host + ":" + port.ToString(CultureInfo.InvariantCulture);

        /// <summary>Splits "host:port", "[v6]:port" or a bare host (default port).</summary>
        public static bool TryParse(string address, out string host, out int port)
        {
            host = null;
            port = DefaultPort;
            if (string.IsNullOrWhiteSpace(address) || address.Length > 300)
            {
                return false;
            }

            address = address.Trim();
            string portText = null;
            if (address.StartsWith("[", StringComparison.Ordinal))
            {
                int close = address.IndexOf(']');
                if (close < 0)
                {
                    return false;
                }

                host = address.Substring(1, close - 1);
                if (close + 1 < address.Length)
                {
                    if (address[close + 1] != ':')
                    {
                        return false;
                    }

                    portText = address.Substring(close + 2);
                }
            }
            else
            {
                int colon = address.LastIndexOf(':');
                if (colon >= 0 && address.IndexOf(':') == colon)
                {
                    host = address.Substring(0, colon);
                    portText = address.Substring(colon + 1);
                }
                else
                {
                    host = address;
                }
            }

            if (portText != null && (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535))
            {
                return false;
            }

            return host.Length > 0;
        }
    }
}
