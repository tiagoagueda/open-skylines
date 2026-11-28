using System;
using System.Collections.Generic;
using System.Reflection;

namespace OpenSkylines.Commands.Net
{
    /// <summary>
    /// The wire format of player commands, for lockstep (docs/ARCHITECTURE.md,
    /// "Commands on the wire"): <see cref="Encode"/> turns an
    /// <see cref="ISimCommand"/> into bytes, <see cref="Decode"/> turns bytes a
    /// peer sent back into a command, refusing anything malformed, unknown or
    /// too big with a <see cref="CommandCodecException"/>.
    ///
    /// Every command class in the game's assemblies (OpenSkylines.*, not tests
    /// or editor code) travels with no work: its instance fields are sent,
    /// except Entity values, [NonSerialized] or [NotSent] fields, backing
    /// fields of auto-properties with a non-public setter (results), and
    /// [RulesOnly] fields: flags only the rules, a script or the scenario
    /// editor may set (Approved, Editor, InScenarioEditor, Scripted, Context,
    /// Authority, CapacityOverride; issue #499), which a decoded command has
    /// at their peer value whatever the sender put there. Decoding refuses
    /// NaN and infinities in a command's own numbers (unless
    /// [AllowNonFinite]) and a command whose
    /// <see cref="IValidatedCommand.Validate"/> finds it out of bounds, since
    /// no constructor runs (issue #500). A trusted C#
    /// plugin's commands are added with <see cref="Register"/>; Lua plugins
    /// issue the game's own commands and need nothing.
    ///
    /// An <see cref="IIssuedCommand"/>'s Issuer is [NotSent]: the frame's
    /// issuer is what counts, and <see cref="ApplyCommandsSystem"/> sets it
    /// for every issuer but the rules, so the bytes of a sent command and of
    /// its applied copy stay the same.
    /// </summary>
    public static class CommandCodec
    {
        public const byte Format = WireCodec.Format;

        static readonly object s_Lock = new object();
        static WireCodec s_Codec;
        static readonly List<Type> s_Registered = new List<Type>();

        static WireCodec Codec
        {
            get
            {
                lock (s_Lock)
                {
                    if (s_Codec == null)
                    {
                        var schema = new WireSchema(typeof(ISimCommand), IsEntity);
                        foreach (Assembly a in GameAssemblies())
                        {
                            schema.AddAssembly(a);
                        }

                        CheckBuild(schema); // before plugins' commands, which the build did not have

                        foreach (Type t in s_Registered)
                        {
                            schema.Register(t);
                        }

                        s_Codec = new WireCodec(schema, new WireLimits { FiniteNumbersOnly = true });
                    }

                    return s_Codec;
                }
            }
        }

        /// <summary>The bytes of a command; the same command always gives the same bytes.</summary>
        public static byte[] Encode(ISimCommand command)
        {
            WireCodec codec = Codec;
            ThrowIfStripped();
            string problem = command == null ? null : CommandLimits.Problem(command);
            if (problem != null)
            {
                throw new CommandCodecException($"{command.GetType().Name} is out of bounds: {problem}.");
            }

            return codec.Encode(command);
        }

        /// <summary>The command a peer's bytes describe. Throws <see cref="CommandCodecException"/> on anything malformed, unknown or too big.</summary>
        public static ISimCommand Decode(byte[] data)
        {
            WireCodec codec = Codec;
            ThrowIfStripped();
            object decoded = codec.Decode(data);
            ISimCommand command = decoded as ISimCommand ?? throw new CommandCodecException("The bytes are not a command.");

            // No constructor ran: the command's own limits are checked here instead (issue #500).
            string problem = CommandLimits.Problem(command);
            if (problem != null)
            {
                throw new CommandCodecException($"{command.GetType().Name} is out of bounds: {problem}.");
            }

            return command;
        }

        /// <summary>
        /// Lets a trusted C# plugin's command type travel. Call it on every
        /// machine when the plugin loads; the classes its fields reach in the
        /// plugin's assembly may then travel inside it.
        /// </summary>
        public static void Register(Type commandType)
        {
            if (commandType == null)
            {
                throw new ArgumentNullException(nameof(commandType));
            }

            if (!typeof(ISimCommand).IsAssignableFrom(commandType))
            {
                throw new ArgumentException($"{commandType} is not an ISimCommand.", nameof(commandType));
            }

            lock (s_Lock)
            {
                if (s_Registered.Contains(commandType))
                {
                    return;
                }

                s_Registered.Add(commandType);
                s_Codec?.Schema.Register(commandType);
            }
        }

        /// <summary>The whitelist and layouts, for tests and the lobby's comparison (<see cref="WireSchema.Fingerprint"/>).</summary>
        public static WireSchema Schema => Codec.Schema;

        public static WireLimits Limits => Codec.Limits;

        /// <summary>The name a command type travels by.</summary>
        public static string NameOf(Type type) => WireSchema.NameOf(type);

        static bool IsEntity(Type t) => t.FullName == "Unity.Entities.Entity";

        // ---- player builds: did code stripping take what the reflection needs? ----

        /// <summary>
        /// The file a player build gets in StreamingAssets with the editor's
        /// <see cref="WireSchema.Manifest"/> (CommandSchemaBuildStep). A player
        /// compares it with its own at the codec's first use.
        /// </summary>
        public const string ManifestFileName = "command-schema.txt";

        static string s_ManifestPath;
        static string s_Stripped;

        /// <summary>Why this player cannot send commands (its commands differ from the build's), or null.</summary>
        public static string BuildProblem
        {
            get
            {
                lock (s_Lock)
                {
                    _ = Codec;
                    return s_Stripped;
                }
            }
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void CaptureManifestPath()
        {
            // Read here, on the main thread; the codec may first be used elsewhere.
            s_ManifestPath = UnityEngine.Application.isEditor ? null : System.IO.Path.Combine(UnityEngine.Application.streamingAssetsPath, ManifestFileName);
        }

        /// <summary>The manifest of the game's own commands, without any plugin's: what a build writes.</summary>
        public static string GameManifest()
        {
            var schema = new WireSchema(typeof(ISimCommand), IsEntity);
            foreach (Assembly a in GameAssemblies())
            {
                schema.AddAssembly(a);
            }

            return schema.Manifest();
        }

        static void CheckBuild(WireSchema schema)
        {
            s_Stripped = null;
            if (s_ManifestPath == null)
            {
                return; // the editor, which is what the manifest is made from
            }

            if (!System.IO.File.Exists(s_ManifestPath))
            {
                UnityEngine.Debug.LogError($"OpenSkylines: {ManifestFileName} is missing from StreamingAssets; this player cannot check that code stripping left its commands whole.");
                return;
            }

            List<string> problems = WireSchema.CompareManifests(System.IO.File.ReadAllText(s_ManifestPath), schema.Manifest());
            if (problems.Count > 0)
            {
                s_Stripped = $"This build's commands are not the ones it was built with (code stripping removed types or fields?), so it cannot play multiplayer: {string.Join("; ", problems)}.";
                UnityEngine.Debug.LogError("OpenSkylines: " + s_Stripped);
            }
        }

        static void ThrowIfStripped()
        {
            string problem = s_Stripped;
            if (problem != null)
            {
                throw new CommandCodecException(problem);
            }
        }

        /// <summary>
        /// Whether an assembly is the game's own: OpenSkylines.*, but not the
        /// tests or the Unity editor extensions (OpenSkylines.Editor; the
        /// in-game asset editor, OpenSkylines.AssetEditor, is the game's).
        /// </summary>
        public static bool IsGameAssembly(string name) =>
            name != null && name.StartsWith("OpenSkylines.", StringComparison.Ordinal)
            && name != "OpenSkylines.Editor" && !name.StartsWith("OpenSkylines.Tests", StringComparison.Ordinal);

        static IEnumerable<Assembly> GameAssemblies()
        {
            yield return typeof(ISimCommand).Assembly;
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (a.IsDynamic || !IsGameAssembly(a.GetName().Name))
                {
                    continue;
                }

                yield return a;
            }
        }
    }
}
