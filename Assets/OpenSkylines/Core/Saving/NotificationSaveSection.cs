using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Notifications;
using Unity.Mathematics;

namespace OpenSkylines.Core.Saving
{
    /// <summary>
    /// The notification timeline: its last <see cref="Kept"/> entries and the
    /// id counter. Texts are translated when they are posted, so an entry is
    /// saved as it reads (title, body) with its time, area, importance, place
    /// and advisor. Output only: nothing in the simulation reads it back.
    /// A save made before this section opens with an empty timeline.
    /// Version 2 (issue #513) adds each entry's language-free message: its
    /// English id and values (<see cref="Notification.MessageId"/>); a
    /// version 1 entry has none. Version 3 (issue #679) adds the snoozed
    /// alerts after the entries (<see cref="NotificationSnoozes.Write"/>);
    /// older saves have none.
    /// </summary>
    [SaveSection]
    public sealed class NotificationSaveSection : SaveSection
    {
        /// <summary>How many of the newest entries a save keeps.</summary>
        public const int Kept = 200;

        public override string Id => "core.notifications";
        public override int Version => 3;
        public override int Order => 900;

        public override void Write(SaveWriter w)
        {
            IReadOnlyList<Notification> items = NotificationFeed.Items;
            int first = math.max(0, items.Count - Kept);
            BinaryWriter o = w.Out;
            o.Write(NotificationFeed.NextId);
            o.Write(items.Count - first);
            for (int k = first; k < items.Count; k++)
            {
                Notification n = items[k];
                o.Write(n.Id);
                o.Write(n.CalendarMs);
                o.Write((byte)n.Area);
                o.Write((byte)n.Importance);
                o.Write(n.Title);
                o.Write(n.Body);
                o.Write(n.Location.x);
                o.Write(n.Location.y);
                o.Write(n.Location.z);
                o.Write(n.Source);
                o.Write(n.MessageId);
                WriteArgs(o, n.MessageArgs);
            }

            NotificationFeed.Snoozes.Write(o);
        }

        static void WriteArgs(BinaryWriter o, object[] args)
        {
            int count = math.min(args.Length, NotificationMessage.MaxArgs);
            o.Write((byte)count);
            for (int k = 0; k < count; k++)
            {
                switch (args[k])
                {
                    case bool b:
                        o.Write((byte)2);
                        o.Write(b);
                        break;
                    case double d:
                        o.Write((byte)1);
                        o.Write(d);
                        break;
                    default:
                        o.Write((byte)0);
                        o.Write(args[k] as string ?? string.Empty);
                        break;
                }
            }
        }

        static object[] ReadArgs(BinaryReader i)
        {
            int count = i.ReadByte();
            if (count > NotificationMessage.MaxArgs)
            {
                throw new InvalidDataException($"A timeline entry has {count} message values (at most {NotificationMessage.MaxArgs}).");
            }

            var args = new object[count];
            for (int k = 0; k < count; k++)
            {
                byte kind = i.ReadByte();
                switch (kind)
                {
                    case 0: args[k] = i.ReadString(); break;
                    case 1: args[k] = i.ReadDouble(); break;
                    case 2: args[k] = i.ReadBoolean(); break;
                    default: throw new InvalidDataException($"A timeline entry has a message value of unknown kind {kind}.");
                }
            }

            return args;
        }

        public override void Read(SaveReader r)
        {
            BinaryReader i = r.In;
            long nextId = i.ReadInt64();
            int count = i.ReadInt32();
            if (count < 0)
            {
                throw new InvalidDataException("The save's timeline has a negative number of entries.");
            }

            var items = new List<Notification>(math.min(count, Kept));
            for (int k = 0; k < count; k++)
            {
                long id = i.ReadInt64();
                long calendarMs = i.ReadInt64();
                var area = (NotificationArea)i.ReadByte();
                var importance = (Importance)i.ReadByte();
                string title = i.ReadString();
                string body = i.ReadString();
                var location = new float3(i.ReadSingle(), i.ReadSingle(), i.ReadSingle());
                string source = i.ReadString();
                string messageId = r.Version >= 2 ? i.ReadString() : null;
                object[] messageArgs = r.Version >= 2 ? ReadArgs(i) : null;
                items.Add(new Notification(id, calendarMs, area, importance, title, body, location, source, messageId, messageArgs));
            }

            NotificationFeed.Restore(items, nextId);
            if (r.Version >= 3) NotificationFeed.Snoozes.Read(i);
        }

        public override void ReadMissing(SaveReader reader) => NotificationFeed.Restore(new List<Notification>(), 1);
    }
}
