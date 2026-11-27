using System.IO;
using OpenSkylines.Core.Saving;
using Unity.Mathematics;

namespace OpenSkylines.Presentation.Cameras
{
    /// <summary>
    /// The nine camera bookmarks travel with a saved game: each slot, empty or
    /// with its name and view. Read after the map, so the bookmarks are tied to
    /// the map the save opened. A save made before this section opens with the
    /// map's own bookmarks from this computer, as before.
    /// </summary>
    [SaveSection]
    public sealed class CameraBookmarksSaveSection : SaveSection
    {
        public override string Id => "camera.bookmarks";
        public override int Version => 1;
        public override int Order => 950;

        public override void Write(SaveWriter w)
        {
            BinaryWriter o = w.Out;
            o.Write(CameraBookmarks.Count);
            for (int slot = 1; slot <= CameraBookmarks.Count; slot++)
            {
                bool set = CameraBookmarks.TryGet(slot, out CameraView view);
                o.Write(set);
                if (!set)
                {
                    continue;
                }

                w.WriteNullable(CameraBookmarks.NameOf(slot));
                o.Write(view.Focus.x);
                o.Write(view.Focus.y);
                o.Write(view.Focus.z);
                o.Write(view.Yaw);
                o.Write(view.Distance);
                o.Write(view.Tilt);
            }
        }

        public override void Read(SaveReader r)
        {
            BinaryReader i = r.In;
            int count = i.ReadInt32();
            if (count < 0)
            {
                throw new InvalidDataException("The save's camera bookmarks have a negative count.");
            }

            var views = new CameraView?[CameraBookmarks.Count];
            var names = new string[CameraBookmarks.Count];
            for (int k = 0; k < count; k++)
            {
                if (!i.ReadBoolean())
                {
                    continue;
                }

                string name = r.ReadNullable();
                var view = new CameraView
                {
                    Focus = new float3(i.ReadSingle(), i.ReadSingle(), i.ReadSingle()),
                    Yaw = i.ReadSingle(),
                    Distance = i.ReadSingle(),
                    Tilt = i.ReadSingle(),
                };
                if (k < views.Length)
                {
                    views[k] = view;
                    names[k] = name;
                }
            }

            CameraBookmarks.LoadSaved(views, names);
        }

        public override void ReadMissing(SaveReader reader) => CameraBookmarks.LoadSaved(null, null);
    }
}
