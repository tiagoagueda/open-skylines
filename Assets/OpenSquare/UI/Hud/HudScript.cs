using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using OpenSquare.Commands;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Transport;
using OpenSquare.Core.Utilities;
using OpenSquare.Presentation.Cameras;
using OpenSquare.Presentation.Debugging;
using OpenSquare.Presentation.Terrain;
using OpenSquare.Simulation.Transport;
using OpenSquare.Simulation.Utilities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// Developer switch <c>-osuiscript file</c> (issue #619): plays a script of
    /// HUD actions in a player, the way a person would. Buttons are found by
    /// name (a tool's or option's id) and clicked with the same event a click
    /// sends, so their lock and "ask the state" rules apply; on the map, a
    /// virtual mouse and keyboard feed the Input System, so the tools read
    /// them exactly as they read a real mouse. The console is never opened.
    ///
    /// Each step and its outcome (done, refused with the reason shown at the
    /// cursor, greyed, missing) is written to a report, by default the script's
    /// path with ".report.txt"; <c>-osuireport file</c> chooses another. The
    /// script's language is in docs/UI.md, "Scripted HUD runs".
    /// </summary>
    public sealed class HudScript : MonoBehaviour
    {
        string m_Path;
        string m_ReportPath;
        readonly StringBuilder m_Report = new StringBuilder();
        readonly List<string> m_Refusals = new List<string>();
        Mouse m_Mouse;
        Keyboard m_Keyboard;
        Vector2 m_Pointer;
        float3 m_Origin;
        float m_Yaw = 20f;
        float m_Distance = 400f;
        int m_Failures;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            string path = DevCommandLine.Value("-osuiscript");
            if (path == null)
            {
                return;
            }

            var go = new GameObject("HudScript");
            DontDestroyOnLoad(go);
            HudScript script = go.AddComponent<HudScript>();
            script.m_Path = path;
            script.m_ReportPath = DevCommandLine.Value("-osuireport") ?? Path.ChangeExtension(path, ".report.txt");
        }

        IEnumerator Start()
        {
            // A run must go on when the window is not in front, and the virtual devices must stay enabled then.
            Application.runInBackground = true;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            m_Mouse = InputSystem.AddDevice<Mouse>("HudScriptMouse");
            m_Keyboard = InputSystem.AddDevice<Keyboard>("HudScriptKeyboard");
            SentCommands.RefusalRaised += OnRefusal;

            string[] lines;
            try
            {
                lines = File.ReadAllLines(m_Path);
            }
            catch (Exception e)
            {
                Debug.LogError($"OpenSquare: HUD script {m_Path} cannot be read: {e.Message}");
                Application.Quit(2);
                yield break;
            }

            Log($"# HUD script {m_Path}, {DateTime.Now:yyyy-MM-dd HH:mm}");
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal))
                {
                    continue;
                }

                if (line.StartsWith("note ", StringComparison.Ordinal))
                {
                    Log("");
                    Log("## " + line.Substring(5));
                    continue;
                }

                m_Refusals.Clear();
                var outcome = new Outcome();
                IEnumerator step = null;
                try
                {
                    step = Step(Split(line), outcome);
                }
                catch (Exception e)
                {
                    outcome.Fail("bad step: " + e.Message);
                }

                if (step != null)
                {
                    yield return RunGuarded(step, outcome);
                }

                // Refusals arrive when the command applies, a few frames on.
                for (int f = 0; f < 10 && !outcome.Quit; f++) yield return null;
                string refusals = m_Refusals.Count > 0 ? " | refused: " + string.Join(" / ", m_Refusals.Distinct()) : string.Empty;
                if (m_Refusals.Count > 0 && outcome.Status == "ok") outcome.Status = "REFUSED";
                if (outcome.Status != "ok") m_Failures++;
                Log($"{i + 1,4} {outcome.Status,-8} {line}{(outcome.Detail != null ? " | " + outcome.Detail : string.Empty)}{refusals}");
                if (outcome.Quit)
                {
                    break;
                }
            }

            Log("");
            Log($"# {m_Failures} step(s) not ok");
            Debug.Log($"OpenSquare: HUD script done, {m_Failures} step(s) not ok, report {m_ReportPath}");
            SentCommands.RefusalRaised -= OnRefusal;
            yield return new WaitForSecondsRealtime(1f);
            Application.Quit(m_Failures == 0 ? 0 : 1);
        }

        void OnRefusal(string why) => m_Refusals.Add(why);

        void Log(string line)
        {
            m_Report.AppendLine(line);
            try
            {
                File.WriteAllText(m_ReportPath, m_Report.ToString());
            }
            catch (IOException)
            {
                // The report is rewritten at the next step.
            }
        }

        sealed class Outcome
        {
            public string Status = "ok";
            public string Detail;
            public bool Quit;

            public void Fail(string why, string status = "FAIL")
            {
                Status = status;
                Detail = why;
            }
        }

        /// <summary>Runs a step's coroutine, turning an exception into a failed step instead of stopping the run.</summary>
        static IEnumerator RunGuarded(IEnumerator step, Outcome outcome)
        {
            var stack = new Stack<IEnumerator>();
            stack.Push(step);
            while (stack.Count > 0)
            {
                object current;
                try
                {
                    if (!stack.Peek().MoveNext())
                    {
                        stack.Pop();
                        continue;
                    }

                    current = stack.Peek().Current;
                }
                catch (Exception e)
                {
                    outcome.Fail(e.GetType().Name + ": " + e.Message);
                    yield break;
                }

                if (current is IEnumerator nested) stack.Push(nested);
                else yield return current;
            }
        }

        static string[] Split(string line)
        {
            // Words, or "quoted text" as one.
            var words = new List<string>();
            var word = new StringBuilder();
            bool quoted = false;
            foreach (char c in line)
            {
                if (c == '"') { quoted = !quoted; continue; }
                if (char.IsWhiteSpace(c) && !quoted)
                {
                    if (word.Length > 0) { words.Add(word.ToString()); word.Clear(); }
                    continue;
                }

                word.Append(c);
            }

            if (word.Length > 0) words.Add(word.ToString());
            return words.ToArray();
        }

        static float F(string s) => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

        IEnumerator Step(string[] w, Outcome outcome)
        {
            switch (w[0])
            {
                case "wait":
                    return Wait(F(w[1]));
                case "waitcity":
                    return WaitCity(outcome);
                case "wait-people":
                    return WaitPeople(int.Parse(w[1], CultureInfo.InvariantCulture), w.Length > 2 ? F(w[2]) : 300f, outcome);
                case "press":
                    return Press(w[1], outcome);
                case "tool":
                    return Tool(w[1], outcome);
                case "option":
                    return Option(w[1], outcome);
                case "camera":
                {
                    int at = 1;
                    float3 focus = Point(w, ref at);
                    return Camera(focus, w.Length > at ? F(w[at]) : m_Distance, w.Length > at + 1 ? F(w[at + 1]) : m_Yaw);
                }
                case "click":
                case "rclick":
                {
                    int at = 1;
                    return Click(Point(w, ref at), outcome, w[0] == "rclick");
                }
                case "drag":
                {
                    int at = 1;
                    float3 from = Point(w, ref at);
                    return Drag(from, Point(w, ref at), outcome);
                }
                case "key":
                    return Key(w[1], outcome);
                case "set":
                    Set(w[1], string.Join(" ", w.Skip(2)), outcome);
                    return null;
                case "expect-works":
                    ExpectWorks(w[1], outcome);
                    return null;
                case "expect-count":
                    ExpectCount(w[1], int.Parse(w[2], CultureInfo.InvariantCulture), outcome);
                    return null;
                case "expect-tool":
                    ExpectTool(w[1], outcome);
                    return null;
                case "expect-permits":
                    ExpectPermits(w[1], int.Parse(w[2], CultureInfo.InvariantCulture), outcome);
                    return null;
                case "expect-firms":
                    ExpectFirms(w[1], int.Parse(w[2], CultureInfo.InvariantCulture), outcome);
                    return null;
                case "expect-evacuations":
                    ExpectEvacuations(int.Parse(w[1], CultureInfo.InvariantCulture), outcome);
                    return null;
                case "expect-served":
                    ExpectServed(w[1], w.Length > 2 ? int.Parse(w[2], CultureInfo.InvariantCulture) : 1, outcome);
                    return null;
                case "heights":
                    Heights(F(w[1]), F(w[2]), F(w[3]), F(w[4]), F(w[5]), w[6], outcome);
                    return null;
                case "dump":
                    Dump(w[1], outcome);
                    return null;
                case "shot":
                    return Shot(w[1], outcome);
                case "quit":
                    outcome.Quit = true;
                    return null;
                default:
                    outcome.Fail("unknown step");
                    return null;
            }
        }

        static IEnumerator Wait(float seconds)
        {
            yield return new WaitForSecondsRealtime(seconds);
        }

        /// <summary>Waits (real time, up to <paramref name="seconds"/>) until the city has at least <paramref name="n"/> residents.</summary>
        static IEnumerator WaitPeople(int n, float seconds, Outcome outcome)
        {
            float until = Time.realtimeSinceStartup + seconds;
            int residents = 0;
            while (Time.realtimeSinceStartup < until)
            {
                residents = Residents();
                if (residents >= n)
                {
                    outcome.Detail = $"{residents} residents";
                    yield break;
                }

                yield return new WaitForSecondsRealtime(1f);
            }

            outcome.Fail($"{residents} residents after {seconds:0} s, expected at least {n}");
        }

        static int Residents()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return 0;
            using EntityQuery q = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<Simulation.People.PeopleSingleton>());
            return q.TryGetSingletonEntity<Simulation.People.PeopleSingleton>(out Entity e)
                ? world.EntityManager.GetComponentData<Core.People.PopulationStats>(e).Residents
                : 0;
        }

        IEnumerator WaitCity(Outcome outcome)
        {
            float until = Time.realtimeSinceStartup + 600f;
            while (Time.realtimeSinceStartup < until)
            {
                World world = World.DefaultGameObjectInjectionWorld;
                if (MapSession.Current != null && world != null && world.IsCreated && HudRegistry.Tools.Count > 0 &&
                    FindAnyObjectByType<Hud>() != null)
                {
                    yield return new WaitForSecondsRealtime(2f);
                    m_Origin = MapBootstrap.StartPoint;
                    s_Origin = m_Origin;
                    outcome.Detail = $"start point {m_Origin.x:0},{m_Origin.z:0}";
                    yield break;
                }

                yield return new WaitForSecondsRealtime(0.5f);
            }

            outcome.Fail("the city did not open within 10 minutes");
        }

        // ---------- The interface ----------

        /// <summary>The element with this name on any shown document, the first that is on screen.</summary>
        static VisualElement Find(string name)
        {
            foreach (UIDocument doc in FindObjectsByType<UIDocument>(FindObjectsSortMode.None))
            {
                VisualElement root = doc.rootVisualElement;
                if (root == null) continue;
                foreach (VisualElement e in root.Query<VisualElement>(name).ToList())
                {
                    if (Shown(e)) return e;
                }
            }

            return null;
        }

        /// <summary>Types a value into a named field, as a player would: a whole number, a number or text.</summary>
        static void Set(string name, string value, Outcome outcome)
        {
            switch (Find(name))
            {
                case null:
                    outcome.Fail("no such field shown");
                    break;
                case IntegerField f:
                    f.value = int.Parse(value, CultureInfo.InvariantCulture);
                    outcome.Detail = f.value.ToString(CultureInfo.InvariantCulture);
                    break;
                case FloatField f:
                    f.value = float.Parse(value, CultureInfo.InvariantCulture);
                    outcome.Detail = f.value.ToString(CultureInfo.InvariantCulture);
                    break;
                case TextField f:
                    f.value = value;
                    outcome.Detail = f.value;
                    break;
                case DropdownField f:
                    // A choice by its place in the list (0 is the first), as a player picks a row.
                    f.index = int.Parse(value, CultureInfo.InvariantCulture);
                    outcome.Detail = f.value;
                    break;
                default:
                    outcome.Fail("not a field that takes typing");
                    break;
            }
        }

        static bool Shown(VisualElement e)
        {
            if (e.panel == null) return false;
            for (VisualElement p = e; p != null; p = p.parent)
            {
                if (p.resolvedStyle.display == DisplayStyle.None || p.resolvedStyle.visibility == Visibility.Hidden || p.ClassListContains("os-hidden"))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Clicks an element as a pointer would: the same submit event, so its own rules (locks) decide.</summary>
        static void Submit(VisualElement e)
        {
            if (e is Button || e is Toggle)
            {
                using NavigationSubmitEvent submit = NavigationSubmitEvent.GetPooled();
                submit.target = e;
                e.SendEvent(submit);
                return;
            }

            // Cards and other boxes listen for a click.
            using ClickEvent click = ClickEvent.GetPooled();
            click.target = e;
            e.SendEvent(click);
        }

        static string Greyed(VisualElement e) =>
            e.ClassListContains("os-locked") || !e.enabledInHierarchy ? "greyed" + (string.IsNullOrEmpty(e.tooltip) ? string.Empty : ": " + e.tooltip.Replace('\n', ' ')) : null;

        IEnumerator Press(string target, Outcome outcome)
        {
            // name or name#n: the n-th button (from 0) inside the named element, for a segmented row.
            string name = target;
            int index = -1;
            int hash = target.LastIndexOf('#');
            if (hash > 0)
            {
                name = target.Substring(0, hash);
                index = int.Parse(target.Substring(hash + 1), CultureInfo.InvariantCulture);
            }

            VisualElement e = Find(name);
            if (e != null && index >= 0)
            {
                List<Button> buttons = e.Query<Button>().ToList();
                e = index < buttons.Count ? buttons[index] : null;
            }

            if (e == null)
            {
                outcome.Fail("not on screen", "MISSING");
                yield break;
            }

            string greyed = Greyed(e);
            Submit(e);
            yield return null;
            yield return null;
            if (greyed != null) outcome.Detail = greyed;
        }

        IEnumerator Tool(string id, Outcome outcome)
        {
            HudTool tool = HudRegistry.Tools.FirstOrDefault(t => t.Id == id);
            if (tool == null)
            {
                outcome.Fail("no such tool in the HUD", "MISSING");
                yield break;
            }

            VisualElement e = Find(id);
            if (e == null && HudRegistry.MenuOf(tool.Group) != null)
            {
                // Its group's menu holds it: open the menu first, as a person would.
                yield return OpenMenu(tool.Group);
                e = Find(id);
            }

            if (e == null)
            {
                outcome.Fail("its button is not on screen", "MISSING");
                yield break;
            }

            string greyed = Greyed(e);
            if (!tool.IsActive()) Submit(e);
            yield return null;
            yield return null;
            if (!tool.IsActive())
            {
                outcome.Fail(greyed ?? "the button did not turn the tool on");
                yield break;
            }

            outcome.Detail = Hint();
        }

        IEnumerator Option(string id, Outcome outcome)
        {
            HudMenuOption option = HudRegistry.Options.FirstOrDefault(o => o.Id == id);
            if (option == null)
            {
                outcome.Fail("no such option in the HUD", "MISSING");
                yield break;
            }

            VisualElement e = Find(id);
            if (e == null && HudRegistry.MenuOf(option.Group) != null)
            {
                yield return OpenMenu(option.Group);
                e = Find(id);
            }

            if (e == null)
            {
                outcome.Fail(option.Shown != null && !option.Shown() ? "hidden now" : "its button is not on screen", "MISSING");
                yield break;
            }

            string greyed = Greyed(e);
            Submit(e);
            yield return null;
            yield return null;
            if (option.IsSelected != null && !option.IsSelected())
            {
                outcome.Fail(greyed ?? "not selected after the click");
                yield break;
            }

            outcome.Detail = greyed != null ? greyed + "; " + Hint() : Hint();
        }

        static IEnumerator OpenMenu(string group)
        {
            VisualElement menu = Find("menu." + group);
            if (menu != null)
            {
                Submit(menu);
                yield return null;
                yield return null;
            }
        }

        /// <summary>The hint of the tool in hand: what it will do, or why it cannot.</summary>
        static string Hint()
        {
            HudTool active = HudRegistry.Tools.FirstOrDefault(t => t.IsActive());
            string hint = active?.Hint?.Invoke();
            return string.IsNullOrEmpty(hint) ? null : "hint: " + hint.Replace('\n', ' ');
        }

        // ---------- The map ----------

        /// <summary>
        /// Ground heights above sea level over a rectangle, every <paramref name="step"/> metres, to a file:
        /// for writing scripts (where a slope or water is), not a player's action.
        /// </summary>
        void Heights(float x0, float z0, float x1, float z1, float step, string file, Outcome outcome)
        {
            float sea = MapSession.Current?.Definition.SeaLevel ?? 0f;
            var text = new StringBuilder("# x z height-above-sea, metres from the start point\n");
            int rows = 0;
            for (float z = z0; z <= z1 + 0.01f; z += step)
            {
                for (float x = x0; x <= x1 + 0.01f; x += step)
                {
                    float h = Ground(new float2(x, z)).y - sea;
                    text.Append(FormattableString.Invariant($"{x:0} {z:0} {h:0.0}\n"));
                }

                rows++;
            }

            File.WriteAllText(file, text.ToString());
            outcome.Detail = $"{rows} rows to {file}";
        }

        float3 Ground(float2 offset)
        {
            float x = m_Origin.x + offset.x, z = m_Origin.z + offset.y;
            return new float3(x, MapSession.GroundHeight(x, z), z);
        }

        /// <summary>
        /// A point of a step, from word <paramref name="at"/> on: "x z" in metres from the start point,
        /// or "@type" for the newest utility or transport facility of that type, "@type:A" / "@type:B"
        /// for its first or second point (a transformer's high and low side), as a player sees them on screen.
        /// </summary>
        float3 Point(string[] w, ref int at)
        {
            if (w[at].StartsWith("@", StringComparison.Ordinal))
            {
                return Facility(w[at++].Substring(1));
            }

            float3 p = Ground(new float2(F(w[at]), F(w[at + 1])));
            at += 2;
            return p;
        }

        static float3 Facility(string spec)
        {
            // @mid:first~second, halfway between two points: the middle of the street a script drew between them.
            if (spec.StartsWith("mid:", StringComparison.Ordinal))
            {
                string[] ends = spec.Substring(4).Split('~');
                if (ends.Length != 2) throw new InvalidOperationException("@mid needs two points: @mid:first~second");
                return (Facility(ends[0]) + Facility(ends[1])) * 0.5f;
            }

            // @deposit:resource, the nearest rich ground for that industry resource (aggregates, clay...):
            // where a player who read the resources map would look.
            if (spec.StartsWith("deposit:", StringComparison.Ordinal)) return Deposit(spec.Substring(8));

            // @node:type, the road junction or end nearest that facility: where a player starts a street off it.
            if (spec.StartsWith("node:", StringComparison.Ordinal))
            {
                float3 near = Facility(spec.Substring(5));
                EntityManager world = World.DefaultGameObjectInjectionWorld.EntityManager;
                using EntityQuery q = world.CreateEntityQuery(ComponentType.ReadOnly<Core.Roads.RoadNode>());
                using NativeArray<Core.Roads.RoadNode> nodes = q.ToComponentDataArray<Core.Roads.RoadNode>(Allocator.Temp);
                if (nodes.Length == 0) throw new InvalidOperationException("no road junction on the map");
                float3 best = nodes[0].Position;
                foreach (Core.Roads.RoadNode n in nodes)
                {
                    if (math.distancesq(n.Position.xz, near.xz) < math.distancesq(best.xz, near.xz)) best = n.Position;
                }

                return best;
            }

            string side = null;
            int colon = spec.LastIndexOf(':');
            if (colon > 0)
            {
                side = spec.Substring(colon + 1);
                spec = spec.Substring(0, colon);
            }

            EntityManager em = World.DefaultGameObjectInjectionWorld.EntityManager;
            Entity newest = Entity.Null;
            float3 position = default;
            Entity a = Entity.Null, b = Entity.Null;
            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityFacility>()))
            using (NativeArray<Entity> all = q.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in all)
                {
                    UtilityFacility f = em.GetComponentData<UtilityFacility>(e);
                    if (f.Type.ToString() != spec || (newest != Entity.Null && e.Index < newest.Index)) continue;
                    newest = e;
                    position = f.Position;
                    a = f.PointA;
                    b = f.PointB;
                }
            }

            if (newest == Entity.Null)
            {
                using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<TransportFacility>());
                using NativeArray<Entity> all = q.ToEntityArray(Allocator.Temp);
                foreach (Entity e in all)
                {
                    TransportFacility f = em.GetComponentData<TransportFacility>(e);
                    if (f.Type.ToString() != spec || (newest != Entity.Null && e.Index < newest.Index)) continue;
                    newest = e;
                    position = f.Position;
                }
            }

            if (newest == Entity.Null) throw new InvalidOperationException($"no {spec} built");
            Entity point = side == "A" ? a : side == "B" ? b : Entity.Null;
            if (side != null && (point == Entity.Null || !em.HasComponent<UtilityPoint>(point))) throw new InvalidOperationException($"{spec} has no point {side}");
            return point != Entity.Null ? em.GetComponentData<UtilityPoint>(point).Position : position;
        }

        IEnumerator Camera(float3 focus, float distance, float yaw)
        {
            m_Distance = distance;
            m_Yaw = yaw;
            FindAnyObjectByType<RtsCameraController>()?.SetView(focus, yaw, distance);
            yield return null;
            yield return null;
            yield return null;
        }

        static bool Reachable(float3 world, out Vector2 screen) =>
            ToScreen(world, out screen) && !Presentation.Tools.ToolCoordinator.IsOverPanel(screen);

        static bool ToScreen(float3 world, out Vector2 screen)
        {
            screen = default;
            UnityEngine.Camera cam = UnityEngine.Camera.main;
            if (cam == null) return false;
            Vector3 p = cam.WorldToScreenPoint(world);
            screen = new Vector2(p.x, p.y);
            return p.z > 0f && p.x >= 0f && p.y >= 0f && p.x < Screen.width && p.y < Screen.height;
        }

        void Pointer(Vector2 position, bool left, bool right)
        {
            m_Pointer = position;
            m_Mouse.MakeCurrent();
            var state = new MouseState { position = position };
            state = state.WithButton(UnityEngine.InputSystem.LowLevel.MouseButton.Left, left).WithButton(UnityEngine.InputSystem.LowLevel.MouseButton.Right, right);
            InputSystem.QueueStateEvent(m_Mouse, state);
        }

        IEnumerator Click(float3 at, Outcome outcome, bool right)
        {
            if (!Reachable(at, out Vector2 screen))
            {
                // As a player would: bring the point to the middle of the screen and look again.
                yield return Camera(at, m_Distance, m_Yaw);
                if (!Reachable(at, out screen) && UnityEngine.Camera.main is UnityEngine.Camera cam)
                {
                    // Still under a panel (the left-hand submenu): pan so the point sits right of the middle.
                    Vector3 camRight = cam.transform.right;
                    float3 across = math.normalizesafe(new float3(camRight.x, 0f, camRight.z));
                    yield return Camera(at - across * (m_Distance * 0.35f), m_Distance, m_Yaw);
                }

                if (!Reachable(at, out screen))
                {
                    outcome.Fail("the point is off screen or under a panel, even with the camera on it");
                    yield break;
                }

                outcome.Detail = "camera moved to it";
            }

            Pointer(screen, false, false);
            yield return null;
            yield return null;
            Pointer(screen, !right, right);
            yield return null;
            yield return null;
            Pointer(screen, false, false);
            yield return null;
            yield return null;
            outcome.Detail = outcome.Detail != null ? outcome.Detail + "; " + Hint() : Hint();
        }

        IEnumerator Drag(float3 from, float3 to, Outcome outcome)
        {
            if (!Reachable(from, out Vector2 a) || !Reachable(to, out Vector2 b))
            {
                // As a player would: look at the middle of the stretch, clear of the left-hand panel.
                float3 middle = (from + to) * 0.5f;
                yield return Camera(middle, m_Distance, m_Yaw);
                if ((!Reachable(from, out a) || !Reachable(to, out b)) && UnityEngine.Camera.main is UnityEngine.Camera cam)
                {
                    Vector3 camRight = cam.transform.right;
                    float3 across = math.normalizesafe(new float3(camRight.x, 0f, camRight.z));
                    yield return Camera(middle - across * (m_Distance * 0.2f), m_Distance, m_Yaw);
                }

                if (!Reachable(from, out a) || !Reachable(to, out b))
                {
                    outcome.Fail("an end is off screen or under a panel, even with the camera on the middle: move the camera first");
                    yield break;
                }

                outcome.Detail = "camera moved to it";
            }

            Pointer(a, false, false);
            yield return null;
            Pointer(a, true, false);
            yield return null;
            yield return null;
            const int steps = 12;
            for (int i = 1; i <= steps; i++)
            {
                Pointer(Vector2.Lerp(a, b, i / (float)steps), true, false);
                yield return null;
            }

            Pointer(b, false, false);
            yield return null;
            yield return null;
            outcome.Detail = outcome.Detail != null ? outcome.Detail + "; " + Hint() : Hint();
        }

        IEnumerator Key(string name, Outcome outcome)
        {
            if (!Enum.TryParse(name, true, out UnityEngine.InputSystem.Key key))
            {
                outcome.Fail("no such key");
                yield break;
            }

            m_Keyboard.MakeCurrent();
            InputSystem.QueueStateEvent(m_Keyboard, new KeyboardState(key));
            yield return null;
            yield return null;
            InputSystem.QueueStateEvent(m_Keyboard, new KeyboardState());
            yield return null;
            yield return null;
            outcome.Detail = Hint();
        }

        // ---------- Checks ----------

        /// <summary>Every standing utility or transport facility of the type has all it needs to work (#609's checklist).</summary>
        static float3 s_Origin;

        /// <summary>Where a facility stands, in the script's metres from the start point.</summary>
        static string At(float3 p) => FormattableString.Invariant($" (at {p.x - s_Origin.x:0} {p.z - s_Origin.z:0})");

        static void ExpectWorks(string typeId, Outcome outcome)
        {
            EntityManager em = World.DefaultGameObjectInjectionWorld.EntityManager;
            var missing = new List<string>();
            int count = 0;

            FacilityType utility = UtilityCatalog.Facility(typeId);
            if (utility != null)
            {
                using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityFacility>());
                using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
                foreach (Entity e in entities)
                {
                    UtilityFacility f = em.GetComponentData<UtilityFacility>(e);
                    if (f.Type.ToString() != typeId) continue;
                    count++;
                    foreach (UtilityNeed need in utility.Needs)
                    {
                        if (!UtilityNeedsState.Met(em, e, f, utility, need)) missing.Add(UtilityNeeds.Text(utility, need) + At(f.Position));
                    }
                }
            }

            TransportFacilityType transport = TransportCatalog.Type(typeId);
            if (transport != null)
            {
                using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<TransportFacility>());
                using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
                foreach (Entity e in entities)
                {
                    TransportFacility f = em.GetComponentData<TransportFacility>(e);
                    if (f.Type.ToString() != typeId) continue;
                    count++;
                    foreach (string need in transport.Needs ?? Array.Empty<string>())
                    {
                        if (!UtilityNeedsState.Met(em, e, f, transport, need)) missing.Add(TransportNeeds.Text(transport, need) + At(f.Position));
                    }
                }
            }

            if (utility == null && transport == null)
            {
                outcome.Fail("not a utility or transport facility type");
            }
            else if (count == 0)
            {
                outcome.Fail("none built");
            }
            else if (missing.Count > 0)
            {
                outcome.Fail($"{count} built, missing: " + string.Join(", ", missing.Distinct()));
            }
            else
            {
                outcome.Detail = $"{count} built, all needs met";
            }
        }

        /// <summary>The centre of the nearest 32 m cell, within 2.5 km of the start, holding at least 20 000 t of a resource (the truth, not what is surveyed).</summary>
        static float3 Deposit(string resource)
        {
            Core.Geology.ResourceDeposits deposits = Simulation.Economy.ResourceSurveySession.Deposits ??
                throw new InvalidOperationException("no geology on this map");
            Core.Geology.ResourceKind[] kinds = Core.Geology.ResourceDeposits.ForIndustryResource(resource);
            float best = float.MaxValue;
            float2 at = default;
            foreach ((int i, int j) in deposits.CellsAround(s_Origin.x, s_Origin.z, 2500f))
            {
                float tonnes = 0f;
                foreach (Core.Geology.ResourceKind k in kinds) tonnes += deposits.Remaining(k, i, j);
                if (tonnes < 20000f) continue;
                var c = new float2(deposits.Grid.CellX(i), deposits.Grid.CellZ(j));
                if (!DryWayTo(c)) continue; // a quarry by a river is reached by a street that does not cross it
                float d = math.distancesq(c, s_Origin.xz);
                if (d < best)
                {
                    best = d;
                    at = c;
                }
            }

            if (best == float.MaxValue) throw new InvalidOperationException($"no {resource} rich enough near the start, on dry ground"); // searched within 2.5 km
            return new float3(at.x, MapSession.GroundHeight(at.x, at.y), at.y);
        }

        /// <summary>Whether the ground around a point, and a straight line to it from the start, is out of the water.</summary>
        static bool DryWayTo(float2 c)
        {
            if (!MapSession.HasMap) return true;
            Core.Terrain.TerrainMap map = MapSession.Current;
            foreach (float2 d in new[] { float2.zero, new float2(80f, 0f), new float2(-80f, 0f), new float2(0f, 80f), new float2(0f, -80f) })
            {
                if (map.WaterDepthAt(c + d) > 0f) return false;
            }

            float2 from = s_Origin.xz;
            int steps = (int)math.ceil(math.distance(from, c) / 20f);
            for (int k = 1; k < steps; k++)
            {
                if (map.WaterDepthAt(math.lerp(from, c, k / (float)steps)) > 0f) return false;
            }

            return true;
        }

        /// <summary>Exactly <paramref name="n"/> environmental permits for the resource are granted.</summary>
        static void ExpectPermits(string resource, int n, Outcome outcome)
        {
            int count = Simulation.Economy.ExtractionPermitSession.Current.All.Count(p => p.Resource == resource);
            int waiting = Core.Politics.PoliticsSession.Current?.OpenProposals.Count(p => p.Kind == Core.Politics.Decisions.EnvironmentalPermit) ?? 0;
            if (count != n) outcome.Fail($"{count} granted, expected {n}; {waiting} waiting for politics");
            else outcome.Detail = $"{count} granted";
        }

        /// <summary>At least <paramref name="atLeast"/> firms of the industry are open and have workers.</summary>
        static void ExpectFirms(string industry, int atLeast, Outcome outcome)
        {
            var firms = Core.Economy.EconomySession.Current?.ActiveFirms.Where(f => f.Industry.Id == industry).ToList() ??
                new List<Core.Economy.Firm>();
            int working = firms.Count(f => f.Workers > 0);
            if (working < atLeast)
            {
                // Where a firm of it could open, to tell a city with no premises from one that never wanted it.
                Core.Economy.IndustryDef def = Core.Economy.EconomySession.Catalog?.Industry(industry);
                string sites = def == null || !(Core.Economy.EconomySession.Services.Sites is Simulation.Zoning.FirmSites s) ? "" :
                    "; " + s.Explain(def.LandUse, def.PollutionClass, def.StartWorkers * def.FloorAreaPerWorkerM2, Core.Economy.EconomySession.Current?.ResourceNeeded(def));
                outcome.Fail($"{working} working, expected at least {atLeast} ({firms.Count} open{sites})");
            }
            else outcome.Detail = $"{working} working";
        }

        static void ExpectCount(string typeId, int atLeast, Outcome outcome)
        {
            EntityManager em = World.DefaultGameObjectInjectionWorld.EntityManager;
            int count = 0;
            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityFacility>()))
            using (NativeArray<UtilityFacility> all = q.ToComponentDataArray<UtilityFacility>(Allocator.Temp))
            {
                foreach (UtilityFacility f in all) if (f.Type.ToString() == typeId) count++;
            }

            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<TransportFacility>()))
            using (NativeArray<TransportFacility> all = q.ToComponentDataArray<TransportFacility>(Allocator.Temp))
            {
                foreach (TransportFacility f in all) if (f.Type.ToString() == typeId) count++;
            }

            // Funiculars run by themselves between their stations (no depot, no line): counted by type too.
            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<Funicular>()))
            using (NativeArray<Funicular> all = q.ToComponentDataArray<Funicular>(Allocator.Temp))
            {
                foreach (Funicular f in all) if (f.Type.ToString() == typeId) count++;
            }

            // So are cable cars, ferries and monorails, by their line's type, and airports.
            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<CableCarLine>()))
            using (NativeArray<CableCarLine> all = q.ToComponentDataArray<CableCarLine>(Allocator.Temp))
            {
                foreach (CableCarLine l in all) if (l.Type.ToString() == typeId) count++;
            }

            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<FerryLine>()))
            using (NativeArray<FerryLine> all = q.ToComponentDataArray<FerryLine>(Allocator.Temp))
            {
                foreach (FerryLine l in all) if (l.Type.ToString() == typeId) count++;
            }

            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<MonorailLine>()))
            using (NativeArray<MonorailLine> all = q.ToComponentDataArray<MonorailLine>(Allocator.Temp))
            {
                foreach (MonorailLine l in all) if (l.Type.ToString() == typeId) count++;
            }

            foreach (Core.Air.Airport a in AirportEditor.Book(em).All) if (a.TypeId == typeId) count++;

            if (count < atLeast) outcome.Fail($"{count} built, expected at least {atLeast}");
            else outcome.Detail = $"{count} built";
        }

        /// <summary>At least <paramref name="atLeast"/> buildings get the service: power, water, sewage, storm, heat, gas or fibre.</summary>
        static void ExpectServed(string service, int atLeast, Outcome outcome)
        {
            Func<UtilityService, bool> served = service switch
            {
                "power" => s => s.HasPower,
                "water" => s => s.HasWater,
                "sewage" => s => s.HasSewage && s.HasWater, // one without water has nothing to drain
                "storm" => s => s.Storm == DrainService.Ok,
                "heat" => s => s.Heat == PowerService.On,
                "gas" => s => s.Gas == PowerService.On,
                "fibre" => s => s.HasFibre,
                _ => null,
            };
            if (served == null)
            {
                outcome.Fail("not a service: power, water, sewage, storm, heat, gas or fibre");
                return;
            }

            // The state of those not served, to say why.
            Func<UtilityService, string> state = service switch
            {
                "power" => s => s.Power.ToString(),
                "water" => s => s.Water.ToString(),
                "sewage" => s => s.Sewage + (s.HasWater ? string.Empty : " (no water)"),
                "storm" => s => s.Storm.ToString(),
                "heat" => s => s.Heat + ", heated by " + s.HeatedBy,
                "gas" => s => s.Gas.ToString(),
                _ => s => s.Fibre.ToString(),
            };
            EntityManager em = World.DefaultGameObjectInjectionWorld.EntityManager;
            int count = 0, total = 0;
            var others = new List<string>();
            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityService>()))
            using (NativeArray<UtilityService> all = q.ToComponentDataArray<UtilityService>(Allocator.Temp))
            {
                foreach (UtilityService s in all)
                {
                    total++;
                    if (served(s)) count++;
                    else others.Add(state(s));
                }
            }

            string why = others.Count == 0 ? string.Empty
                : "; the others: " + string.Join(", ", others.GroupBy(o => o).Select(g => $"{g.Count()} {g.Key}"));
            if (count < atLeast) outcome.Fail($"{count} of {total} buildings served, expected at least {atLeast}{why}");
            else outcome.Detail = $"{count} of {total} buildings served";
        }

        /// <summary>Exactly <paramref name="n"/> evacuation orders in force, and how many people they moved.</summary>
        static void ExpectEvacuations(int n, Outcome outcome)
        {
            Core.People.EvacuationLedger ledger = Simulation.People.EvacuationSystem.Of(World.DefaultGameObjectInjectionWorld);
            int inForce = 0;
            if (ledger != null) foreach (Core.People.EvacuationZone z in ledger.Zones) if (z.InForce) inForce++;
            if (inForce != n) outcome.Fail($"{inForce} in force, expected {n}");
            else outcome.Detail = $"{inForce} in force";
        }

        static void ExpectTool(string id, Outcome outcome)
        {
            HudTool active = HudRegistry.Tools.FirstOrDefault(t => t.IsActive());
            if (active?.Id != id) outcome.Fail("in hand: " + (active?.Id ?? "nothing"));
        }

        /// <summary>Every tool and option the HUD has now, with its group, whether it shows and why it is greyed: to write scripts from.</summary>
        static void Dump(string file, Outcome outcome)
        {
            var text = new StringBuilder();
            text.AppendLine("# tools: id | group | name | active | hint");
            foreach (HudTool t in HudRegistry.Tools.OrderBy(t => t.Group).ThenBy(t => t.Order))
            {
                text.AppendLine($"tool {t.Id} | {t.Group} | {t.Name} | {(t.IsActive() ? "on" : "off")}");
            }

            text.AppendLine("# options: id | group | row | name | shown | locked why");
            foreach (HudMenuOption o in HudRegistry.Options.OrderBy(o => o.Group).ThenBy(o => o.Row).ThenBy(o => o.Order))
            {
                string why = null;
                try { why = o.LockedWhy?.Invoke() ?? o.Permission?.Invoke(); }
                catch (Exception e) { why = e.GetType().Name; }
                bool shown = true;
                try { shown = o.Shown == null || o.Shown(); }
                catch (Exception) { shown = false; }
                text.AppendLine($"option {o.Id} | {o.Group} | {o.Row} | {o.Name} | {(shown ? "shown" : "hidden")} | {why}");
            }

            File.WriteAllText(file, text.ToString());
            outcome.Detail = $"{HudRegistry.Tools.Count} tools, {HudRegistry.Options.Count} options to {file}";
        }

        static IEnumerator Shot(string file, Outcome outcome)
        {
            yield return new WaitForEndOfFrame();
            var texture = new Texture2D(Screen.width, Screen.height, TextureFormat.RGB24, false);
            texture.ReadPixels(new Rect(0, 0, Screen.width, Screen.height), 0, 0);
            texture.Apply();
            File.WriteAllBytes(file, texture.EncodeToPNG());
            Destroy(texture);
            outcome.Detail = file;
        }
    }
}
