using System.Collections.Generic;
using System.Globalization;
using System.Text;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;
using OpenSkylines.Presentation.Underground;
using OpenSkylines.Simulation.Underground;
using Unity.Entities;
using Vector3 = System.Numerics.Vector3;

namespace OpenSkylines.UI
{
    /// <summary>The <c>underground</c> console command: the underground view, what lies below ground, and trial digs (see docs/COMMANDS.md).</summary>
    static class UndergroundConsoleCommands
    {
        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "underground",
                Usage = "[xray | slice [depth] | off | dig <x1> <z1> <x2> <z2> <depth> [width] [height]]",
                Help = "Shows what lies below ground, switches the underground view (see-through, or cut away to a depth), or prices a trial dig with each method and checks it against what is there.",
                Run = Run,
            });
        }

        static string Run(string[] args)
        {
            string word = args.Length > 0 ? args[0].ToLowerInvariant() : null;
            switch (word)
            {
                case null:
                    return Summary();
                case "xray":
                    UndergroundView.SetMode(UndergroundViewMode.XRay);
                    return Translations.T(UndergroundSlice.Name(UndergroundViewMode.XRay));
                case "off":
                    UndergroundView.SetMode(UndergroundViewMode.Off);
                    return Translations.T(UndergroundSlice.Name(UndergroundViewMode.Off));
                case "slice":
                    if (args.Length > 1 && float.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float depth))
                    {
                        UndergroundView.SetSlice(depth);
                    }
                    else
                    {
                        UndergroundView.SetMode(UndergroundViewMode.Slice);
                    }

                    return Translations.T("Ground cut away to {0} below the surface.", DisplayUnits.Length(UndergroundView.SliceDepth));
                case "dig":
                    return Dig(args);
                default:
                    return Translations.T("Use: underground, underground xray, underground slice [depth], underground off or underground dig x1 z1 x2 z2 depth [width] [height].");
            }
        }

        static bool TryWorld(out EntityManager em)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            em = world != null && world.IsCreated ? world.EntityManager : default;
            return world != null && world.IsCreated;
        }

        static string Summary()
        {
            if (!TryWorld(out EntityManager em))
            {
                return Translations.T("No city is open.");
            }

            List<UndergroundVolume> volumes = UndergroundIndex.Collect(em);
            var count = new int[(int)UndergroundKind.Gallery + 1];
            float deepest = 0f;
            foreach (UndergroundVolume v in volumes)
            {
                count[(int)v.Kind]++;
                float mx = (v.A.X + v.B.X) * 0.5f, mz = (v.A.Z + v.B.Z) * 0.5f;
                deepest = System.Math.Max(deepest, MapSession.GroundHeight(mx, mz) - v.Bottom);
            }

            var sb = new StringBuilder();
            sb.AppendLine(Translations.T("Below ground: {0} pieces of utility line, {1} basements, {2} underground car parks, {3} pieces of tunnel. Deepest {4}.",
                count[(int)UndergroundKind.UtilityLine], count[(int)UndergroundKind.Foundation], count[(int)UndergroundKind.CarPark],
                count[(int)UndergroundKind.Tunnel], DisplayUnits.Length(deepest)));
            sb.Append(GroundModel.HasGeology
                ? Translations.T("Ground from the map's geology.")
                : Translations.T("No geology yet: soil to 8 m, soft rock to 25 m, hard rock below, water table at sea level."));
            return sb.ToString();
        }

        static string Dig(string[] args)
        {
            if (!TryWorld(out EntityManager em) || !MapSession.HasMap)
            {
                return Translations.T("No city is open.");
            }

            var n = new float[7] { 0f, 0f, 0f, 0f, 0f, 10f, 7f };
            int given = 0;
            for (int i = 1; i < args.Length && given < n.Length; i++, given++)
            {
                if (!float.TryParse(args[i], NumberStyles.Float, CultureInfo.InvariantCulture, out n[given]))
                {
                    return Translations.T("Not a number: {0}", args[i]);
                }
            }

            if (given < 5)
            {
                return Translations.T("Use: underground dig x1 z1 x2 z2 depth [width] [height] (map metres; depth of the floor below the surface).");
            }

            float width = n[5], height = n[6];
            float Surface(float x, float z) => MapSession.GroundHeight(x, z);
            var a = new Vector3(n[0], Surface(n[0], n[1]) - n[4] + height * 0.5f, n[1]);
            var b = new Vector3(n[2], Surface(n[2], n[3]) - n[4] + height * 0.5f, n[3]);
            DigPlan plan = DigPlanner.Plan(new[] { a, b }, width, height, GroundModel.Current, Surface);

            var sb = new StringBuilder();
            sb.AppendLine(Translations.T("{0} long, mostly {1}, {2} below the water table, cover {3} to {4}.",
                DisplayUnits.Length(plan.Length), Translations.T(GroundModel.Name(plan.MainGround)).ToLowerInvariant(),
                DisplayUnits.Length(plan.LengthBelowWaterTable), DisplayUnits.Length(plan.MinCover), DisplayUnits.Length(plan.MaxCover)));
            foreach (DigEstimate e in plan.Estimates)
            {
                string name = Translations.T(DigPlanner.Name(e.Method));
                string mark = plan.Recommended == e.Method ? " ★" : "";
                sb.AppendLine(e.Feasible
                    ? Translations.T("{0}{1}: {2}, {3} days.", name, mark, DisplayUnits.Money(e.CostCents / 100.0),
                        ConstructionSpeeds.Days(e.Days, GameSetup.Current.ConstructionSpeed))
                    : Translations.T("{0}: no. {1}", name, Translations.T(e.Reason)));
            }

            var volume = new[] { new UndergroundVolume(new UndergroundOwner(UndergroundKind.Tunnel, -1), a, b, width * 0.5f, height * 0.5f) };
            List<UndergroundVolume> existing = UndergroundIndex.Collect(em);
            List<Clash> clashes = ClashCheck.Find(volume, existing);
            if (clashes.Count == 0)
            {
                sb.Append(Translations.T("Nothing in the way."));
                return sb.ToString();
            }

            ClashResolution r = ClashCheck.Resolve(volume, existing, Surface, 1f);
            sb.Append(Translations.T("Runs into {0} things below ground.", clashes.Count));
            if (!float.IsNaN(r.Deeper)) sb.Append(" " + Translations.T("{0} deeper clears them.", DisplayUnits.Length(r.Deeper)));
            if (!float.IsNaN(r.Shallower)) sb.Append(" " + Translations.T("{0} shallower clears them.", DisplayUnits.Length(r.Shallower)));
            if (r.CanRelocate) sb.Append(" " + Translations.T("Moving the lines in the way costs {0}.", DisplayUnits.Money(r.RelocateCents / 100.0)));
            return sb.ToString();
        }
    }
}
