using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Networks.Parallel;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Presentation.Cameras;
using OpenSkylines.Presentation.Tools;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Puts the parallel tool on the toolbar: one button that opens a menu
    /// with the ways to draw the path (straight, curved, beside existing
    /// roads), a pictogram per template, a pictogram per strand of the
    /// template being laid (click to pick it, its offset beside it), and
    /// buttons to move, mirror, reverse, copy, remove a strand, add one of
    /// each kind and save the template. Y turns the tool on and off.
    /// </summary>
    public sealed class ParallelHud : MonoBehaviour
    {
        public const string Group = "Parallel";
        public const int Order = 26;

        ParallelTool m_Tool;
        string m_RegisteredShape;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            InstallInActiveScene();
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => InstallInActiveScene();

        static void InstallInActiveScene()
        {
            if (FindAnyObjectByType<RtsCameraController>() == null || FindAnyObjectByType<ParallelHud>() != null) return;
            new GameObject("Parallel UI").AddComponent<ParallelHud>();
        }

        void Update()
        {
            if (m_Tool == null)
            {
                m_Tool = FindAnyObjectByType<ParallelTool>();
                if (m_Tool == null) return;
            }

            // The menu rows follow the templates on offer and the strands of the one being laid.
            string shape = Shape();
            if (!HudRegistry.Tools.Any(t => t.Group == Group) || shape != m_RegisteredShape)
            {
                Register(shape);
            }
        }

        static string Shape() =>
            string.Join(",", ParallelTemplates.Ids) + "|" + string.Join(",", ParallelTool.Template.Strands.Select(s => (int)s.Kind + s.Preset)) +
            "|" + AssetCatalog.Generation;

        void Register(string shape)
        {
            ParallelTool tool = m_Tool;
            m_RegisteredShape = shape;
            foreach (HudTool old in HudRegistry.Tools.Where(t => t.Group == Group).ToList()) HudRegistry.Unregister(old.Id);
            foreach (HudMenuOption old in HudRegistry.Options.Where(o => o.Group == Group).ToList()) HudRegistry.UnregisterOption(old.Id);

            HudRegistry.Register(new HudMenu { Group = Group, Name = "Networks in parallel", Icon = IconKind.Parallel });
            void Mode(string id, [Localised] string name, IconKind icon, ParallelTool.Mode mode, string key = null) => HudRegistry.Register(new HudTool
            {
                Id = id, Group = Group, Order = Order, Name = name, Icon = icon, Key = key,
                IsActive = () => tool != null && tool.IsOn(mode),
                Toggle = () => tool.Toggle(mode),
                Hint = () => tool.Hint(),
            });
            Mode("parallel.straight", "Lay the template along a straight path", IconKind.Road, ParallelTool.Mode.Straight, "Y");
            Mode("parallel.curved", "Lay the template along a curved path", IconKind.CurvedRoad, ParallelTool.Mode.Curved);
            Mode("parallel.along", "Lay the strands beside existing roads", IconKind.Parallel, ParallelTool.Mode.AlongRoad);

            void TurnOn()
            {
                if (tool.CurrentMode == ParallelTool.Mode.None) tool.SetMode(ParallelTool.Mode.Straight);
            }

            int order = 0;
            foreach (string id in ParallelTemplates.Ids)
            {
                ParallelTemplate t = ParallelTemplates.Get(id);
                string templateId = id;
                HudRegistry.Register(new HudMenuOption
                {
                    Id = "parallel.template." + id, Group = Group, Row = "templates", Order = order++,
                    Name = t.Name, LucideIcon = TemplateIcon(t),
                    IsSelected = () => ParallelTool.Template.Id == templateId,
                    Select = () =>
                    {
                        ParallelTool.Use(templateId);
                        TurnOn();
                    },
                });
            }

            List<ParallelStrand> strands = ParallelTool.Template.Strands;
            for (int i = 0; i < strands.Count; i++)
            {
                int index = i;
                HudRegistry.Register(new HudMenuOption
                {
                    Id = "parallel.strand." + i, Group = Group, Row = "strands", Order = i,
                    Name = ParallelTool.StrandName(strands[i]), LucideIcon = StrandIcon(strands[i]),
                    IsSelected = () => ParallelTool.Selected == index,
                    Select = () => ParallelTool.Select(index),
                    Value = () => index < ParallelTool.Template.Strands.Count ? ParallelTool.Side(ParallelTool.Template.Strands[index].Offset) : string.Empty,
                });
            }

            void Edit(string id, [Localised] string name, string icon, int at, System.Action act, System.Func<string> value = null) => HudRegistry.Register(new HudMenuOption
            {
                Id = "parallel.edit." + id, Group = Group, Row = "edit", Order = at, Name = name, LucideIcon = icon, Select = act, Value = value,
            });
            Edit("left", "Move the strand left ([; Shift for a finer step)","minus", 0, () => ParallelTool.Nudge(-ParallelTool.CoarseStep));
            Edit("offset", "Offset of the strand from the path", "ruler", 1, null,
                () => ParallelTool.SelectedStrand != null ? ParallelTool.Side(ParallelTool.SelectedStrand.Offset) : "–");
            Edit("right", "Move the strand right (]; Shift for a finer step)","plus", 2, () => ParallelTool.Nudge(ParallelTool.CoarseStep));
            Edit("mirror", "Mirror the strand to the other side (M)", "flip-horizontal-2", 3, ParallelTool.Mirror);
            Edit("reverse", "Build the strand the other way (R)", "arrow-left-right", 4, ParallelTool.Reverse);
            Edit("preset", "Next preset for the strand (N; Shift+N previous)", "rotate-ccw", 5, () => ParallelTool.CyclePreset(1));
            Edit("copy", "Copy the strand (Insert)", "copy", 6, ParallelTool.Duplicate);
            Edit("remove", "Remove the strand (Delete)", "trash-2", 7, ParallelTool.RemoveSelected);
            Edit("save", "Save the template as your own (Ctrl+S)", "save", 8, () => ParallelTool.Save(null, out _));

            void AddKind(string id, [Localised] string name, string icon, StrandKind kind, int at) => HudRegistry.Register(new HudMenuOption
            {
                Id = "parallel.add." + id, Group = Group, Row = "add", Order = at, Name = name, LucideIcon = icon,
                Select = () =>
                {
                    ParallelTool.Add(kind);
                    TurnOn();
                },
            });
            AddKind("road", "Add a road, cycle track or path", "route", StrandKind.Road, 0);
            AddKind("rail", "Add a railway track", "train-front", StrandKind.Rail, 1);
            AddKind("utility", "Add a power line, cable or pipe", "utility-pole", StrandKind.Utility, 2);
            AddKind("props", "Add a row of trees or props", "trees", StrandKind.PropRow, 3);
        }

        /// <summary>The pictogram of a strand: its road preset's, a train, a pole or cable, or its prop's.</summary>
        public static string StrandIcon(ParallelStrand s)
        {
            switch (s.Kind)
            {
                case StrandKind.Road:
                    CrossSection section = ParallelStrandCatalog.Road(s.Preset);
                    return section != null ? Hud.RoadPresetIcon(section) : "route";
                case StrandKind.Rail:
                    return "train-front";
                case StrandKind.Utility:
                    LineType type = UtilityCatalog.Line(s.Preset);
                    return type == null ? "cable" : type.Overhead ? "utility-pole" : type.Kind == Core.Networks.UtilityKind.Power ? "cable" : "droplet";
                default:
                    CatalogAsset asset = AssetCatalog.Current.Find(ParallelStrandCatalog.PropId(s.Preset));
                    return asset != null ? PropsHud.IconOf(asset.Definition) : "trees";
            }
        }

        /// <summary>A template's pictogram: that of its most telling strand (rail, then a road that is not a street, then the first).</summary>
        public static string TemplateIcon(ParallelTemplate t)
        {
            ParallelStrand pick = t.Strands.FirstOrDefault(s => s.Kind == StrandKind.Rail)
                ?? t.Strands.FirstOrDefault(s => s.Kind == StrandKind.Road && s.Preset != RoadPresets.LocalStreet)
                ?? t.Strands.FirstOrDefault();
            return pick == null ? "rows-3" : StrandIcon(pick);
        }
    }
}
