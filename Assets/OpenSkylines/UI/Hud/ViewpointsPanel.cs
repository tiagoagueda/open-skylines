using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Cameras;
using OpenSkylines.Simulation.People;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The city's viewpoints (issue #790): mark what the camera looks at, fly
    /// back to a viewpoint (a cut with reduced motion) or remove it. Marking
    /// and removing are commands; residents' visits are the simulation's
    /// (<see cref="ViewpointVisits"/>).
    /// </summary>
    static class ViewpointsPanel
    {
        const string ToolId = "camera.viewpoints";
        const long RefreshMs = 250;

        static PanelFrame s_Frame;

        // What the list shows: rebuilt only when this changes, so the name being typed stays.
        static uint s_ShownRevision;

        /// <summary>Puts the viewpoints on the toolbar of the city that has just opened.</summary>
        public static void Register(RtsCameraController camera)
        {
            s_Frame?.Dispose();
            var frame = new PanelFrame(ToolId, HudSlot.Manage, IconKind.Eye, "Viewpoints");
            s_Frame = frame;

            var add = Ui.Box("os-row");
            var name = new TextField { maxLength = StreetNames.MaxChars };
            name.AddToClassList("os-grow");
            Ui.LocaliseTooltip(name, "A name for the viewpoint (it may be left empty)");
            add.Add(name);
            add.Add(Ui.Button("Mark this view", () =>
            {
                Mark(camera, name.value);
                name.value = string.Empty;
            }, "os-primary"));
            var note = Ui.Text("Marks the place in the middle of the screen as seen now. On some daytime outings, residents go to see a viewpoint near home.",
                "os-note", "os-wrap");
            var list = Ui.Box("os-col");
            frame.Body.Add(add);
            frame.Body.Add(note);
            frame.Body.Add(list);

            Translations.Changed += Redraw;
            frame.Root.schedule.Execute(() =>
            {
                if (frame.IsOpen && ViewpointSession.Current.Revision != s_ShownRevision) Fill(list, camera);
            }).Every(RefreshMs);

            HudRegistry.Register(new HudPanel { Id = ToolId, Root = frame.Root });
            HudRegistry.Register(new HudTool
            {
                Id = ToolId, Group = "Camera", Order = 90, Name = "Viewpoints", Icon = IconKind.Eye,
                IsActive = () => frame.IsOpen,
                Toggle = () =>
                {
                    if (frame.IsOpen)
                    {
                        frame.Close();
                    }
                    else
                    {
                        frame.Open();
                        Fill(list, camera);
                    }
                },
            });
        }

        static void Redraw() => s_ShownRevision = ViewpointSession.Current.Revision - 1;

        /// <summary>Forgets the city's panel (the city is closing).</summary>
        public static void Unregister()
        {
            Translations.Changed -= Redraw;
            s_Frame?.Dispose();
            s_Frame = null;
        }

        static void Mark(RtsCameraController camera, string name)
        {
            if (camera == null || !MapSession.HasMap) return;
            CameraView view = camera.CurrentView;
            var point = new float3(view.Focus.x, MapSession.GroundHeight(view.Focus.x, view.Focus.z), view.Focus.z);
            CommandQueue.Enqueue(new AddViewpointCommand(point, name, view.Yaw, view.Distance, view.Tilt));
        }

        static string NameOf(in Viewpoint v) => string.IsNullOrEmpty(v.Name) ? Translations.T("Viewpoint {0}", v.Id) : v.Name;

        static void Fill(VisualElement list, RtsCameraController camera)
        {
            s_ShownRevision = ViewpointSession.Current.Revision;
            list.Clear();
            if (ViewpointSession.Current.All.Count == 0)
            {
                list.Add(Ui.Text("No viewpoints yet.", "os-note"));
                return;
            }

            World world = World.DefaultGameObjectInjectionWorld;
            foreach (Viewpoint item in ViewpointSession.Current.All)
            {
                Viewpoint v = item;
                var row = Ui.Box("os-row");
                var go = new Button(() => camera?.GoTo(new CameraView
                {
                    Focus = new float3(v.X, v.Y, v.Z), Yaw = v.Yaw, Distance = v.Distance, Tilt = v.Tilt,
                })) { text = NameOf(v) };
                go.AddToClassList("os-grow");
                go.AddToClassList("os-quiet");
                Ui.LocaliseTooltip(go, "Fly to this viewpoint");
                row.Add(go);
                row.Add(Ui.IconButton(IconKind.Remove, "Remove this viewpoint", () => CommandQueue.Enqueue(new RemoveViewpointCommand(v.Id))));
                list.Add(row);
                if (world != null && world.IsCreated && !ViewpointStreets.HasStreet(world.EntityManager, v))
                {
                    list.Add(Ui.Text("No street near: residents do not go there.", "os-note", "os-wrap"));
                }
            }
        }
    }
}
