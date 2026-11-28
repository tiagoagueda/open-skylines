using UnityEngine;

namespace OpenSkylines.Commands.Multiplayer
{
    /// <summary>Calls <see cref="MultiplayerRuntime"/> once a frame and when the game quits. Made by the runtime, kept across scenes.</summary>
    public sealed class MultiplayerDriver : MonoBehaviour
    {
        void Update() => MultiplayerRuntime.Update();

        void OnApplicationQuit() => MultiplayerRuntime.Quitting();
    }
}
