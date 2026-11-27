namespace OpenSkylines.Presentation.Traffic
{
    /// <summary>
    /// A camera target that is drawn as a traffic agent (a car, a bus, a
    /// pedestrian). While the camera looks through its eyes
    /// (<see cref="Cameras.FollowView.Eyes"/>), <see cref="TrafficPresenter"/>
    /// leaves that agent out, so its own body does not fill the view.
    /// </summary>
    public interface ITrafficAgentTarget
    {
        /// <summary>The traffic agent drawn for it now, or -1 (a bus standing at a stop, gone).</summary>
        int TrafficAgent { get; }
    }
}
