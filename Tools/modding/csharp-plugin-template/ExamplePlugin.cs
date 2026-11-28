using System.Collections.Generic;
using OpenSkylines.Scripting;
using Unity.Entities;

namespace Example
{
    /// <summary>
    /// A trusted C# plugin: created and loaded when a game starts or a save
    /// opens, unloaded when the game's packages are replaced. What it adds
    /// with the context (systems) and to the Lua API (queries, commands) is
    /// removed again when it unloads. Keep it deterministic: no wall clock,
    /// no unseeded randomness, state that matters in the world, changes
    /// through commands (context.Issue).
    /// </summary>
    public sealed class ExamplePlugin : ITrustedPlugin
    {
        public void OnLoad(TrustedPluginContext context)
        {
            // Lua plugins can call game.query("someone.example-plugin.hello").
            // Name queries and commands under your package id; the game's own cannot be replaced.
            ScriptQueries.Register(context.PackageId + ".hello", q => new Dictionary<string, object>
            {
                ["greeting"] = "hello from C#",
                ["tick"] = (double)ExampleSystem.Ticks,
            });

            context.AddSystem<ExampleSystem>(); // runs in the simulation tick until unloaded
            context.Log("loaded");
        }

        public void OnUnload()
        {
            ExampleSystem.Ticks = 0;
        }
    }

    /// <summary>A system in the simulation tick. Late-loaded assemblies are not scanned by Unity: add systems with the context.</summary>
    [DisableAutoCreation]
    public partial class ExampleSystem : SystemBase
    {
        /// <summary>Ticks seen. Only an example: real state that matters belongs in the world, saved.</summary>
        public static long Ticks;

        protected override void OnUpdate() => Ticks++;
    }
}
