using System;
using System.Globalization;
using System.Linq;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>The <c>geology</c> console command: what lies under a point, and repainting units in the scenario editor (see docs/COMMANDS.md).</summary>
    static class GeologyConsole
    {
        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "geology",
                Usage = "[<x> <z>] | units | paint <unit> <x> <z> [radius] | strata <scale|natural> <x> <z> [radius] | water <depth|natural> <x> <z> [radius]",
                Help = "Shows the ground under where the camera looks (or a map point): layers, water table, wells, deposits and foundations; lists the geology units; or, in the scenario editor, repaints one, scales the strata depths or sets the water table depth (metres).",
                Run = Run,
            });
        }

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        static string Run(string[] args)
        {
            if (MapGeology.Current == null)
            {
                return Translations.T("No map is open.");
            }

            if (args.Length > 0 && args[0].Equals("units", StringComparison.OrdinalIgnoreCase))
            {
                return string.Join("\n", GeologyUnits.All.Select(u =>
                    $"{Id(u)}: {Translations.T(GeologyUnits.Label(u))} · " +
                    string.Join(", ", GeologyUnits.Get(u).Strata.Select(s => Translations.T(GroundMaterials.Label(s.Material)))) ));
            }

            if (args.Length > 0 && args[0].Equals("paint", StringComparison.OrdinalIgnoreCase))
            {
                return Paint(args);
            }

            if (args.Length > 0 && (args[0].Equals("strata", StringComparison.OrdinalIgnoreCase) || args[0].Equals("water", StringComparison.OrdinalIgnoreCase)))
            {
                return SetOverride(args);
            }

            float2 at;
            if (args.Length >= 2)
            {
                if (!float.TryParse(args[0], NumberStyles.Float, Inv, out float x) || !float.TryParse(args[1], NumberStyles.Float, Inv, out float z))
                {
                    return "Usage: geology [<x> <z>] | units | paint <unit> <x> <z> [radius]";
                }

                at = new float2(x, z);
            }
            else
            {
                at = ViewCentre();
            }

            return Describe(MapGeology.Current.ColumnAt(at.x, at.y));
        }

        static string Id(GeologyUnit unit) => GeologyBrush.Id(unit);

        static string Paint(string[] args)
        {
            if (args.Length < 4)
            {
                return "Usage: geology paint <unit> <x> <z> [radius]";
            }

            if (!GeologyBrush.TryParse(args[1], out GeologyUnit unit))
            {
                return Translations.T("Unknown unit {0}. Try 'geology units'.", args[1]);
            }

            if (!float.TryParse(args[2], NumberStyles.Float, Inv, out float x) || !float.TryParse(args[3], NumberStyles.Float, Inv, out float z))
            {
                return "Usage: geology paint <unit> <x> <z> [radius]";
            }

            float radius = GeologyBrush.DefaultRadius;
            if (args.Length > 4 && !float.TryParse(args[4], NumberStyles.Float, Inv, out radius))
            {
                return "Usage: geology paint <unit> <x> <z> [radius]";
            }

            if (!Core.GameSession.IsScenarioEditor)
            {
                return Translations.T("Geology can only be changed in the scenario editor.");
            }

            CommandQueue.Enqueue(new PaintGeologyCommand(new float2(x, z), radius, unit));
            return Translations.T("Painting {0} within {1} m of {2}, {3}.", Translations.T(GeologyUnits.Label(unit)), radius.ToString("0", Inv), x.ToString("0", Inv), z.ToString("0", Inv));
        }

        /// <summary><c>geology strata 1.5 x z [radius]</c> or <c>geology water 4 x z [radius]</c>; "natural" puts back the unit's own.</summary>
        static string SetOverride(string[] args)
        {
            bool strata = args[0].Equals("strata", StringComparison.OrdinalIgnoreCase);
            string usage = strata ? "Usage: geology strata <scale|natural> <x> <z> [radius]" : "Usage: geology water <depth|natural> <x> <z> [radius]";
            if (args.Length < 4)
            {
                return usage;
            }

            byte code;
            if (args[1].Equals("natural", StringComparison.OrdinalIgnoreCase))
            {
                code = GeologyOverrides.Natural;
            }
            else if (float.TryParse(args[1], NumberStyles.Float, Inv, out float value) && value >= 0f && (!strata || value > 0f))
            {
                code = strata ? GeologyOverrides.StrataCode(value) : GeologyOverrides.WaterTableCode(value);
            }
            else
            {
                return usage;
            }

            float radius = GeologyBrush.DefaultRadius;
            if (!float.TryParse(args[2], NumberStyles.Float, Inv, out float x) || !float.TryParse(args[3], NumberStyles.Float, Inv, out float z)
                || (args.Length > 4 && !float.TryParse(args[4], NumberStyles.Float, Inv, out radius)))
            {
                return usage;
            }

            if (!Core.GameSession.IsScenarioEditor)
            {
                return Translations.T("Geology can only be changed in the scenario editor.");
            }

            GeologyEdit edit = strata ? GeologyEdit.Strata : GeologyEdit.WaterTable;
            CommandQueue.Enqueue(new PaintGeologyOverrideCommand(edit, new float2(x, z), radius, code));
            string r = radius.ToString("0", Inv), sx = x.ToString("0", Inv), sz = z.ToString("0", Inv);
            if (code == GeologyOverrides.Natural)
            {
                return strata
                    ? Translations.T("Putting back the unit's own strata depths within {0} m of {1}, {2}.", r, sx, sz)
                    : Translations.T("Putting back the unit's own water table within {0} m of {1}, {2}.", r, sx, sz);
            }

            string what = strata ? GeologyOverrides.StrataScale(code).ToString("0.##", Inv) + "x" : M(GeologyOverrides.WaterTableDepth(code)) + " m";
            return strata
                ? Translations.T("Setting the strata depths to {0} within {1} m of {2}, {3}.", what, r, sx, sz)
                : Translations.T("Setting the water table to {0} down within {1} m of {2}, {3}.", what, r, sx, sz);
        }

        static string M(float v) => v.ToString("0.0", Inv);

        static string Describe(GroundColumn c)
        {
            var sb = new StringBuilder();
            sb.Append(Translations.T("{0} at {1}, {2}: ground {3} m above the sea, water table {4} m down, {5} ‰ of rain recharges it.",
                Translations.T(GeologyUnits.Label(c.Unit)), c.X.ToString("0", Inv), c.Z.ToString("0", Inv), M(c.SurfaceY), M(c.WaterTableDepth), c.RechargePermille));
            foreach (Stratum s in c.Strata)
            {
                string bottom = s.BottomY <= GroundColumn.DeepY ? Translations.T("and below") : M(c.SurfaceY - s.BottomY) + " m";
                sb.Append('\n').Append("  ").Append(M(c.SurfaceY - s.TopY)).Append(" - ").Append(bottom).Append(": ")
                    .Append(Translations.T(GroundMaterials.Label(s.Material)))
                    .Append(" (").Append(Core.Underground.GroundModel.Name(s.Props.Hardness)).Append(')');
            }

            sb.Append('\n').Append(Translations.T("A well 50 m deep: {0} m³ a day. Digging 0-10 m costs {1} % of the ordinary price.",
                c.WellYieldM3PerDay(50f), (Excavation.GroundFactorBp(c, 0f, 10f) / 100.0).ToString("0", Inv)));

            FoundationDesign f = Excavation.Foundation(c, 30f, 1);
            sb.Append('\n').Append(Translations.T("A 30 m building needs {0} foundations, {1} m deep.", Translations.T(Excavation.Label(f.Kind)), M(f.Depth)));

            foreach (Deposit d in c.Deposits)
            {
                sb.Append('\n').Append(Translations.T("Deposit: {0}, {1} to {2} m down, grade {3} ‰.",
                    Translations.T(GeologyUnits.Label(d.Kind)), M(c.OriginalSurfaceY - d.TopY), M(c.OriginalSurfaceY - d.BottomY), d.GradePermille));
            }

            return sb.ToString();
        }

        /// <summary>Where the camera looks, on the terrain.</summary>
        static float2 ViewCentre()
        {
            Camera camera = Camera.main;
            if (camera == null)
            {
                return float2.zero;
            }

            var ray = new Ray(camera.transform.position, camera.transform.forward);
            if (MapSession.HasMap && MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit))
            {
                return hit.xz;
            }

            return new float2(camera.transform.position.x, camera.transform.position.z);
        }
    }
}
