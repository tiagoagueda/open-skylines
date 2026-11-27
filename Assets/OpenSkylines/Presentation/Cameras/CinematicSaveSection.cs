using OpenSkylines.Core.Saving;

namespace OpenSkylines.Presentation.Cameras
{
    /// <summary>
    /// The cinematic camera's path travels with a saved game: whether it loops,
    /// the way back when it does, and each keyframe with its time and view
    /// (<see cref="Core.Cameras.CinematicPath.Write"/>, which carries its own
    /// layout version). A save made before this section opens with no path.
    /// </summary>
    [SaveSection]
    public sealed class CinematicSaveSection : SaveSection
    {
        public override string Id => "camera.cinematic";
        public override int Version => 1;
        public override int Order => 951;

        public override void Write(SaveWriter w) => CinematicCamera.Path.Write(w.Out);

        public override void Read(SaveReader r)
        {
            CinematicCamera.Path.Read(r.In);
            CinematicCamera.LoadedFromSave();
        }

        public override void ReadMissing(SaveReader reader)
        {
            CinematicCamera.Path.Clear();
            CinematicCamera.Path.Loop = false;
            CinematicCamera.LoadedFromSave();
        }
    }
}
