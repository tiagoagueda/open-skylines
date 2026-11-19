// Stand-ins for UnityEngine attributes used by otherwise Unity-free files, so
// they compile as plain .NET. Only used by DotNet/; Unity never sees this file.
// Keep it to attributes and plain values; anything with real engine behaviour
// means the file is not Unity-free and should stay out of OpenSkylines.Pure.
using System;
using System.IO;

namespace UnityEngine
{
    public enum RuntimeInitializeLoadType
    {
        AfterSceneLoad,
        BeforeSceneLoad,
        AfterAssembliesLoaded,
        BeforeSplashScreen,
        SubsystemRegistration,
    }

    [AttributeUsage(AttributeTargets.Method)]
    public sealed class RuntimeInitializeOnLoadMethodAttribute : Attribute
    {
        public RuntimeInitializeOnLoadMethodAttribute() { }
        public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType loadType) { }
    }

    /// <summary>Paths under the temp folder, so path helpers have something to combine.</summary>
    public static class Application
    {
        public static string streamingAssetsPath => Path.Combine(Path.GetTempPath(), "OpenSkylines.Pure", "StreamingAssets");
        public static string persistentDataPath => Path.Combine(Path.GetTempPath(), "OpenSkylines.Pure", "PersistentData");
    }
}
