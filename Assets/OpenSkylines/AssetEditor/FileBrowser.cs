using System;
using System.IO;
using System.Linq;
using OpenSkylines.UI;
using UnityEngine.UIElements;

namespace OpenSkylines.AssetEditor
{
    /// <summary>
    /// A small file and folder picker inside the editor (a player build has
    /// no native file dialog). Lists drives, folders and the files that match.
    /// </summary>
    public sealed class FileBrowser
    {
        readonly VisualElement m_Backdrop;
        readonly TextField m_Path;
        readonly ScrollView m_List;
        readonly Label m_Title;
        readonly Button m_Choose;
        string[] m_Extensions;
        bool m_PickFolder;
        Action<string> m_Done;
        string m_Selected;

        public FileBrowser(VisualElement root)
        {
            m_Backdrop = Ui.Box("os-modal-backdrop", "os-fill", "os-hidden");
            var panel = Ui.Box("os-panel", "ae-browser");
            m_Title = Ui.Raw(string.Empty, "os-h2");
            panel.Add(m_Title);

            var bar = Ui.Box("os-row");
            bar.Add(Ui.IconButton(IconKind.Restore, "Up one folder", Up, "os-quiet"));
            bar.Add(Ui.IconButton(IconKind.Home, "Documents", () => Show(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)), "os-quiet"));
            m_Path = new TextField();
            m_Path.AddToClassList("os-grow");
            m_Path.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode == UnityEngine.KeyCode.Return || e.keyCode == UnityEngine.KeyCode.KeypadEnter)
                {
                    Show(m_Path.value);
                }
            }, TrickleDown.TrickleDown);
            bar.Add(m_Path);
            panel.Add(bar);

            m_List = new ScrollView(ScrollViewMode.Vertical);
            m_List.AddToClassList("ae-browser-list");
            panel.Add(m_List);

            var footer = Ui.Box("os-row");
            footer.Add(Ui.Box("os-grow"));
            footer.Add(Ui.Button("Cancel", Close));
            m_Choose = Ui.Button("Choose", Choose, "os-primary");
            footer.Add(m_Choose);
            panel.Add(footer);

            m_Backdrop.Add(panel);
            root.Add(m_Backdrop);
        }

        public bool IsOpen => !m_Backdrop.ClassListContains("os-hidden");

        /// <summary>Picks a file with one of <paramref name="extensions"/> (such as ".glb").</summary>
        public void PickFile(string title, string start, string[] extensions, Action<string> done)
        {
            m_PickFolder = false;
            m_Extensions = extensions;
            Open(title, start, done);
        }

        /// <summary>Picks a folder; Choose takes the folder being shown, or the one clicked.</summary>
        public void PickFolder(string title, string start, Action<string> done)
        {
            m_PickFolder = true;
            m_Extensions = Array.Empty<string>();
            Open(title, start, done);
        }

        void Open(string title, string start, Action<string> done)
        {
            m_Done = done;
            m_Title.text = title;
            m_Backdrop.SetShown(true);
            Show(Directory.Exists(start) ? start : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        }

        public void Close()
        {
            m_Backdrop.SetShown(false);
            m_Done = null;
        }

        void Choose()
        {
            string result = m_Selected ?? (m_PickFolder ? m_Path.value : null);
            if (string.IsNullOrEmpty(result) || (m_PickFolder ? !Directory.Exists(result) : !File.Exists(result)))
            {
                return;
            }

            Action<string> done = m_Done;
            Close();
            done?.Invoke(result);
        }

        void Up()
        {
            DirectoryInfo parent = Directory.GetParent(m_Path.value.TrimEnd('\\', '/'));
            if (parent != null)
            {
                Show(parent.FullName);
            }
            else
            {
                ShowDrives();
            }
        }

        void ShowDrives()
        {
            m_List.Clear();
            m_Selected = null;
            m_Path.SetValueWithoutNotify(string.Empty);
            foreach (string drive in Directory.GetLogicalDrives())
            {
                string d = drive;
                m_List.Add(Item(IconKind.Folder, d, d, () => Show(d)));
            }
        }

        void Show(string folder)
        {
            if (!Directory.Exists(folder))
            {
                return;
            }

            folder = Path.GetFullPath(folder);
            m_Path.SetValueWithoutNotify(folder);
            m_Selected = null;
            m_List.Clear();
            try
            {
                foreach (string dir in Directory.GetDirectories(folder).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    var info = new DirectoryInfo(dir);
                    if ((info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 || info.Name.StartsWith(".", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    string d = dir;
                    bool isPackage = File.Exists(Path.Combine(dir, Core.Modding.ModManifest.FileName));
                    m_List.Add(Item(isPackage ? IconKind.Package : IconKind.Folder, info.Name, d, () => Show(d), m_PickFolder ? () => Select(d) : (Action)null));
                }

                foreach (string file in Directory.GetFiles(folder).Where(f => m_Extensions.Any(e => f.EndsWith(e, StringComparison.OrdinalIgnoreCase))).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    string f = file;
                    m_List.Add(Item(IconKind.Box, Path.GetFileName(file), f, () => { Select(f); Choose(); }, () => Select(f)));
                }
            }
            catch (Exception e) when (e is UnauthorizedAccessException || e is IOException)
            {
                m_List.Add(Ui.Raw(e.Message, "os-dim", "os-wrap"));
            }
        }

        void Select(string path)
        {
            m_Selected = path;
            m_List.Query<Button>().ForEach(b => b.SetSelected(b.userData as string == path));
        }

        /// <summary>A row: single click selects, double click opens.</summary>
        static Button Item(IconKind icon, string text, string path, Action open, Action select = null)
        {
            var b = new Button { userData = path };
            b.AddToClassList("ae-browser-item");
            b.Add(new Icon(icon));
            b.Add(Ui.Raw(text, "os-grow"));
            b.RegisterCallback<ClickEvent>(e =>
            {
                if (e.clickCount >= 2 || select == null)
                {
                    open();
                }
                else
                {
                    select();
                }
            });
            return b;
        }
    }
}
