using System.Collections.Generic;
using System.Globalization;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Underground;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Underground;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The <c>tunnel</c> console command: the city's road tunnels, and the size
    /// of a bore for a road or a railway (see docs/COMMANDS.md and docs/TUNNELS.md).
    /// </summary>
    static class TunnelConsoleCommands
    {
        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "tunnel",
                Usage = "[road <lanes> [oneway] [tbm|box|blast] [one|twin] | rail <kind> <1|2> [overhead|third|none] [gauge] [tbm|box|blast] [one|twin] | rules"
                    + " | adr [A-E|auto] | close <days> [half] | fire [car|lorry|major]]",
                Help = "Lists the city's road tunnels, or sizes a tunnel's bores for a road or a railway by the tunnel rules. "
                    + "adr, close and fire act on the road tunnel where the camera looks: its dangerous-goods category, a closure for works, a fire.",
                Run = Run,
            });
        }

        static string Run(string[] args)
        {
            string word = args.Length > 0 ? args[0].ToLowerInvariant() : null;
            return word switch
            {
                null => List(),
                "road" => Road(args),
                "rail" => Rail(args),
                "rules" => RulesText(),
                "adr" => Adr(args),
                "close" => Close(args),
                "fire" => Fire(args),
                _ => Translations.T("Use: tunnel, tunnel road <lanes> [oneway] [tbm|box|blast] [one|twin], tunnel rail <kind> <1|2> [overhead|third|none] [gauge], tunnel rules, tunnel adr [A-E|auto], tunnel close <days> [half] or tunnel fire [car|lorry|major]."),
            };
        }

        /// <summary>Where the camera looks, on the ground.</summary>
        static float3 ViewCentre()
        {
            UnityEngine.Camera camera = UnityEngine.Camera.main;
            if (camera == null)
            {
                return float3.zero;
            }

            var ray = new UnityEngine.Ray(camera.transform.position, camera.transform.forward);
            if (Core.Terrain.MapSession.HasMap && Core.Terrain.MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit))
            {
                return new float3(hit.x, 0f, hit.z);
            }

            var ground = new UnityEngine.Plane(UnityEngine.Vector3.up, UnityEngine.Vector3.zero);
            return ground.Raycast(ray, out float distance) ? (float3)ray.GetPoint(distance) : new float3(camera.transform.position.x, 0f, camera.transform.position.z);
        }

        /// <summary>The road tunnel where the camera looks, or null.</summary>
        static TunnelOperationsSystem.Tunnel TunnelHere(out EntityManager em)
        {
            em = default;
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return null;
            }

            em = world.EntityManager;
            return TunnelOperationsSystem.FindRoadTunnel(em, ViewCentre(), 60f);
        }

        /// <summary>Shows or sets the dangerous-goods category of the road tunnel where the camera looks (issue #235).</summary>
        static string Adr(string[] args)
        {
            TunnelOperationsSystem.Tunnel tunnel = TunnelHere(out _);
            if (tunnel == null)
            {
                return Translations.T("Look at a road tunnel first.");
            }

            if (args.Length < 2)
            {
                TunnelAdr now = TunnelOperationsSystem.CategoryOf(tunnel);
                return Translations.T("Dangerous goods category {0} ({1}): {2}.", TunnelDangerousGoods.Letter(now),
                    tunnel.Built.Adr == TunnelAdr.Auto ? Translations.T("as the tunnel rules suggest") : Translations.T("set by the traffic office"),
                    Translations.T(TunnelDangerousGoods.Meaning(now)));
            }

            if (!TunnelDangerousGoods.TryParse(args[1], out TunnelAdr adr))
            {
                return Translations.T("Give a category A to E, or auto.");
            }

            CommandQueue.Enqueue(new SetTunnelDangerousGoodsCommand(tunnel.At, adr));
            return Translations.T("Dangerous goods category {0} asked for: {1}.", TunnelDangerousGoods.Letter(adr), Translations.T(TunnelDangerousGoods.Meaning(adr)));
        }

        /// <summary>Closes the road tunnel where the camera looks for works (issue #235).</summary>
        static string Close(string[] args)
        {
            if (args.Length < 2 || !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out int days) || days < 1 || days > CloseTunnelForWorksCommand.MaxDays)
            {
                return Translations.T("Give the days of works, 1 to {0}.", CloseTunnelForWorksCommand.MaxDays);
            }

            TunnelOperationsSystem.Tunnel tunnel = TunnelHere(out _);
            if (tunnel == null)
            {
                return Translations.T("Look at a road tunnel first.");
            }

            bool half = args.Length > 2 && args[2].ToLowerInvariant() == "half";
            CommandQueue.Enqueue(new CloseTunnelForWorksCommand(tunnel.At, days, half));
            return half ? Translations.T("Closing half the tunnel's lanes for {0} days of works.", days) : Translations.T("Closing the tunnel for {0} days of works.", days);
        }

        /// <summary>Sets off a fire in the road tunnel where the camera looks (issue #235): a scenario's or a tester's event.</summary>
        static string Fire(string[] args)
        {
            TunnelFireKind kind = (args.Length > 1 ? args[1].ToLowerInvariant() : "car") switch
            {
                "car" => TunnelFireKind.Car,
                "lorry" or "truck" => TunnelFireKind.Lorry,
                "major" => TunnelFireKind.Major,
                _ => TunnelFireKind.None,
            };
            if (kind == TunnelFireKind.None)
            {
                return Translations.T("Fires: car, lorry, major.");
            }

            TunnelOperationsSystem.Tunnel tunnel = TunnelHere(out _);
            if (tunnel == null)
            {
                return Translations.T("Look at a road tunnel first.");
            }

            CommandQueue.Enqueue(new StartTunnelFireCommand(tunnel.At, kind));
            return Translations.T("{0} in the tunnel.", Translations.T(TunnelFires.Name(kind)));
        }

        static bool Shape(string word, ref TunnelShape shape)
        {
            switch (word)
            {
                case "tbm" or "bore" or "round":
                    shape = TunnelShape.Circular;
                    return true;
                case "box" or "cut" or "immersed":
                    shape = TunnelShape.Box;
                    return true;
                case "blast" or "horseshoe":
                    shape = TunnelShape.Horseshoe;
                    return true;
                default:
                    return false;
            }
        }

        static bool Layout(string word, ref TunnelLayout layout)
        {
            switch (word)
            {
                case "one" or "single":
                    layout = TunnelLayout.SingleBore;
                    return true;
                case "twin" or "two":
                    layout = TunnelLayout.TwinBore;
                    return true;
                case "auto":
                    layout = TunnelLayout.Auto;
                    return true;
                default:
                    return false;
            }
        }

        static string Road(string[] args)
        {
            if (args.Length < 2 || !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out int lanes) || lanes < 1 || lanes > 8)
            {
                return Translations.T("Give the number of lanes, 1 to 8.");
            }

            var needs = new RoadTunnelNeeds { Lanes = lanes, LaneWidth = 3.5f, Clearance = RoadEngineering.MinClearance(Core.Roads.Lanes.RoadClass.Local) };
            TunnelShape shape = TunnelShape.Circular;
            TunnelLayout layout = TunnelLayout.Auto;
            for (int i = 2; i < args.Length; i++)
            {
                string w = args[i].ToLowerInvariant();
                if (w == "oneway" || w == "one-way")
                {
                    needs.OneWay = true;
                }
                else if (!Shape(w, ref shape) && !Layout(w, ref layout))
                {
                    return Translations.T("Unknown word '{0}'.", args[i]);
                }
            }

            return Describe(TunnelProfiles.Road(needs, shape, layout, 1000f, DigClass.Soil), shape);
        }

        static string Rail(string[] args)
        {
            if (args.Length < 3 || !RailKindExtensions.TryParse(args[1], out RailKind kind)
                || !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out int tracks) || tracks < 1 || tracks > 2)
            {
                return Translations.T("Give a kind of railway (light, metro, commuter, heavy, hs) and 1 or 2 tracks.");
            }

            Electrification e = kind == RailKind.Metro ? Electrification.ThirdRail : Electrification.Overhead;
            int gauge = 0;
            TunnelShape shape = TunnelShape.Circular;
            TunnelLayout layout = TunnelLayout.SingleBore;
            for (int i = 3; i < args.Length; i++)
            {
                string w = args[i].ToLowerInvariant();
                if (ElectrificationExtensions.TryParse(w, out Electrification parsed))
                {
                    e = parsed;
                }
                else if (RailRules.Current.TryParseGauge(w, out int mm))
                {
                    gauge = mm;
                }
                else if (!Shape(w, ref shape) && !Layout(w, ref layout))
                {
                    return Translations.T("Unknown word '{0}'.", args[i]);
                }
            }

            return Describe(TunnelProfiles.Rail(kind, tracks, e, gauge, shape, layout, 2000f, DigClass.Soil), shape);
        }

        static string Describe(in TunnelSection s, TunnelShape shape)
        {
            string size = shape == TunnelShape.Circular
                ? Translations.T("{0} inside, {1} dug", DisplayUnits.Length(s.InnerWidth), DisplayUnits.Length(s.OuterWidth))
                : Translations.T("{0} by {1} inside, {2} by {3} outside", DisplayUnits.Length(s.InnerWidth), DisplayUnits.Length(s.InnerHeight),
                    DisplayUnits.Length(s.OuterWidth), DisplayUnits.Length(s.OuterHeight));
            string bores = s.Bores >= 2
                ? Translations.T("Twin bores, {0} each, centres {1} apart, {2} wide in all.", s.PerBore, DisplayUnits.Length(s.BoreSpacing), DisplayUnits.Length(s.TotalWidth))
                : Translations.T("One bore, {0} in it.", s.PerBore);
            return size + ". " + bores + " " + Translations.T("Free area {0} m².", s.FreeArea.ToString("0", CultureInfo.InvariantCulture));
        }

        static string List()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return Translations.T("No city is open.");
            }

            EntityManager em = world.EntityManager;
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<RoadTunnel>());
            using NativeArray<Entity> segments = query.ToEntityArray(Allocator.Temp);
            if (segments.Length == 0)
            {
                return Translations.T("No road tunnels.");
            }

            var methods = new Dictionary<DigMethod, int>();
            float length = 0f, kw = 0f;
            long upkeep = 0;
            int dark = 0, building = 0;
            using EntityQuery clockQuery = em.CreateEntityQuery(ComponentType.ReadOnly<Core.SimClock>());
            long now = clockQuery.IsEmpty ? 0 : clockQuery.GetSingleton<Core.SimClock>().CalendarMs;
            var works = new List<string>();
            foreach (Entity e in segments)
            {
                RoadSegment s = em.GetComponentData<RoadSegment>(e);
                length += s.Length;
                RoadTunnel t = em.GetComponentData<RoadTunnel>(e);
                if (t.UnderConstruction)
                {
                    building++;
                    if (works.Count < 8)
                    {
                        works.Add(WorksText(em, e, t, now));
                    }
                }

                kw += t.LoadKw;
                upkeep += t.UpkeepPerYearCents;
                if (!TunnelPower.IsPowered(e)) dark++;
                methods.TryGetValue(t.Method, out int n);
                methods[t.Method] = n + 1;
            }

            var parts = new List<string>();
            foreach (KeyValuePair<DigMethod, int> m in methods)
            {
                parts.Add(Translations.T("{0}: {1}", Translations.T(DigPlanner.Name(m.Key)), m.Value));
            }

            parts.Sort(System.StringComparer.Ordinal);
            string text = Translations.T("{0} tunnelled road segments, {1} of road.", segments.Length, DisplayUnits.Length(length)) + " " + string.Join(", ", parts) + ". "
                + Translations.T("They draw {0} kW (lighting, fans, pumps, safety systems) and cost {1} a year to keep.", kw.ToString("0", CultureInfo.InvariantCulture), DisplayUnits.Money(upkeep / 100.0));
            if (dark > 0)
            {
                text += " " + Translations.T("{0} without power: dark, fans and pumps stopped.", dark);
            }

            if (building > 0)
            {
                text += " " + Translations.T("{0} under construction, closed to traffic:", building) + "\n" + string.Join("\n", works);
            }

            return text + Operations(em, now);
        }

        /// <summary>Each road tunnel's dangerous-goods category, closures and next maintenance; the fires so far (issue #235).</summary>
        static string Operations(EntityManager em, long now)
        {
            var lines = new List<string>();
            long today = Core.Calendar.GameCalendar.DayNumber(now);
            foreach (TunnelOperationsSystem.Tunnel t in TunnelOperationsSystem.Tunnels(em))
            {
                if (!t.Road || t.UnderConstruction || lines.Count >= 12) continue;
                RoadTunnel first = em.GetComponentData<RoadTunnel>(t.Segments[0]);
                string line = Translations.T("Tunnel of {0}: dangerous goods category {1}.", DisplayUnits.Length(t.Length), TunnelDangerousGoods.Letter(TunnelOperationsSystem.CategoryOf(t)));
                if (first.ClosedByFire)
                {
                    line += " " + Translations.T("Closed by a fire for {0} more hours.", ((first.ClosedUntilMs - now) / (double)Core.Calendar.GameCalendar.MsPerHour).ToString("0.#", CultureInfo.InvariantCulture));
                }
                else if (em.HasComponent<RoadWorks>(t.Segments[0]))
                {
                    RoadWorks w = em.GetComponentData<RoadWorks>(t.Segments[0]);
                    line += " " + (w.Kind == Core.Roads.RoadWorksKind.TunnelFireRepair
                        ? Translations.T("Closed for repairs after a fire, {0} days to go.", w.DaysLeft(now))
                        : Translations.T("Closed for works, {0} days to go.", w.DaysLeft(now)));
                }
                else if (first.NextMaintenanceDay > today)
                {
                    line += " " + Translations.T("Next maintenance in {0} days.", first.NextMaintenanceDay - today);
                }

                lines.Add(line);
            }

            int[] fires = TunnelOperationsSession.Fires;
            string text = lines.Count > 0 ? "\n" + string.Join("\n", lines) : string.Empty;
            if (fires[(int)TunnelFireKind.Car] + fires[(int)TunnelFireKind.Lorry] + fires[(int)TunnelFireKind.Major] > 0)
            {
                text += "\n" + Translations.T("Fires so far: {0} cars, {1} lorries, {2} major; repairs have cost {3}.", fires[(int)TunnelFireKind.Car],
                    fires[(int)TunnelFireKind.Lorry], fires[(int)TunnelFireKind.Major], DisplayUnits.Money(TunnelOperationsSession.RepairsPaidCents / 100.0));
            }

            return text;
        }

        /// <summary>One tunnel segment's works: phase, share done, what is dug and when it opens.</summary>
        static string WorksText(EntityManager em, Entity segment, in RoadTunnel t, long now)
        {
            TunnelConstructionState state = TunnelConstructionSystem.State(em, segment, now);
            string text = Translations.T("{0}, {1}: {2} done, {3} days to go.", Translations.T(DigPlanner.Name(t.Method)),
                Translations.T(TunnelConstruction.PhaseName(state.Phase)), DisplayUnits.Permille((int)math.round(state.Progress * 1000f)), state.DaysLeft);
            if (state.Phase == TunnelConstructionPhase.Digging)
            {
                text += " " + (TunnelConstruction.Faces(t.Method) == 2
                    ? Translations.T("{0} dug from both portals, {1} a day at each face.", DisplayUnits.Permille((int)math.round(state.Dug * 1000f)), DisplayUnits.Length(state.MetresPerDay))
                    : Translations.T("{0} dug from the start portal, {1} a day.", DisplayUnits.Permille((int)math.round(state.Dug * 1000f)), DisplayUnits.Length(state.MetresPerDay)));
            }

            if (TunnelConstruction.ClosesSurface(t.Method))
            {
                text += " " + Translations.T("The roads over it are closed while it is dug.");
            }

            return text;
        }

        static string RulesText()
        {
            TunnelRules r = TunnelRules.Current;
            return Translations.T("Road tunnels: grade up to {0}, two-way in one bore up to {1}, lit from {2}, jet fans from {3}, shafts beyond {4}, exits every {5}, speed {6} one-way and {7} two-way.",
                DisplayUnits.Permille((int)math.round(r.RoadMaxGrade * 1000f)), DisplayUnits.Length(r.SingleBoreTwoWayMaxLength),
                DisplayUnits.Length(r.LightingFrom), DisplayUnits.Length(r.MechanicalVentilationFrom), DisplayUnits.Length(r.VentilationShaftFrom),
                DisplayUnits.Length(r.EmergencyExitSpacing), DisplayUnits.Speed(r.OneWaySpeedLimitKmh), DisplayUnits.Speed(r.TwoWaySpeedLimitKmh));
        }
    }
}
