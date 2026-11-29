using System;
using System.Globalization;

namespace OpenSkylines.Core.Notifications
{
    // Kept apart from NotificationFeed (which uses Unity.Mathematics) so Unity-free
    // code such as the advisors (Core/Advisors) can name areas and importances.

    /// <summary>
    /// A message's values as plain data, the same on every machine whatever
    /// its language (issue #513): what the timeline keeps with an entry's
    /// English message id (<c>Notification.MessageId</c>) and what plugin
    /// events carry as <c>arg1</c>, <c>arg2</c>...
    /// </summary>
    public static class NotificationMessage
    {
        /// <summary>At most this many values are kept (and saved).</summary>
        public const int MaxArgs = 16;

        /// <summary>
        /// Strings, booleans and doubles: a nested <see cref="Politics.LocalText"/>
        /// becomes its English text, any other value its invariant text, null empty.
        /// </summary>
        public static object[] PlainArgs(object[] args)
        {
            if (args == null || args.Length == 0) return Array.Empty<object>();
            var plain = new object[Math.Min(args.Length, MaxArgs)];
            for (int i = 0; i < plain.Length; i++)
            {
                switch (args[i])
                {
                    case null: plain[i] = string.Empty; break;
                    case string s: plain[i] = s; break;
                    case bool b: plain[i] = b; break;
                    case Politics.LocalText t: plain[i] = t.English; break;
                    case IConvertible c when IsNumber(c): plain[i] = Convert.ToDouble(c, CultureInfo.InvariantCulture); break;
                    case IFormattable f: plain[i] = f.ToString(null, CultureInfo.InvariantCulture); break;
                    default: plain[i] = args[i].ToString(); break;
                }
            }

            return plain;
        }

        static bool IsNumber(IConvertible c)
        {
            switch (c.GetTypeCode())
            {
                case TypeCode.SByte: case TypeCode.Byte: case TypeCode.Int16: case TypeCode.UInt16:
                case TypeCode.Int32: case TypeCode.UInt32: case TypeCode.Int64: case TypeCode.UInt64:
                case TypeCode.Single: case TypeCode.Double: case TypeCode.Decimal:
                    return true;
                default:
                    return false;
            }
        }
    }

    /// <summary>How much a notification matters. The timeline filters by a minimum importance.</summary>
    public enum Importance : byte
    {
        /// <summary>Background news and the citizen feed.</summary>
        Info,

        /// <summary>Worth a look: a milestone, a new month's figures.</summary>
        Notable,

        /// <summary>A problem is building up: an advisor's warning.</summary>
        Warning,

        /// <summary>Act now: a disaster, bankruptcy, an election lost.</summary>
        Critical,
    }

    /// <summary>
    /// What a new notification warns of, for the auto-pause rules
    /// (<see cref="PauseWatch"/>, issue #709). Only heard as it is posted:
    /// not saved with the timeline.
    /// </summary>
    public enum AlertKind : byte
    {
        None,
        DisasterWarning,
        Election,
        BankruptcyWarning,
    }

    /// <summary>The part of the city a notification is about, for filtering and for advisors.</summary>
    public enum NotificationArea : byte
    {
        General,
        Finance,
        Planning,
        Transport,
        Utilities,
        Services,
        Politics,
        Environment,
        Citizens,
    }
}
