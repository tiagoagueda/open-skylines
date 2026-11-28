using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Assets
{
    /// <summary>An axis-aligned box in metres, in glTF axes: +Y up, the front faces +Z.</summary>
    public readonly struct Bounds3
    {
        public readonly double MinX, MinY, MinZ, MaxX, MaxY, MaxZ;

        public Bounds3(double minX, double minY, double minZ, double maxX, double maxY, double maxZ)
        {
            MinX = minX;
            MinY = minY;
            MinZ = minZ;
            MaxX = maxX;
            MaxY = maxY;
            MaxZ = maxZ;
        }

        public static readonly Bounds3 Empty = new Bounds3(double.MaxValue, double.MaxValue, double.MaxValue, double.MinValue, double.MinValue, double.MinValue);

        public bool IsEmpty => MinX > MaxX;
        /// <summary>Size along X.</summary>
        public double Width => IsEmpty ? 0 : MaxX - MinX;
        /// <summary>Size along Y (up).</summary>
        public double Height => IsEmpty ? 0 : MaxY - MinY;
        /// <summary>Size along Z.</summary>
        public double Depth => IsEmpty ? 0 : MaxZ - MinZ;
        public double CentreX => (MinX + MaxX) * 0.5;
        public double CentreZ => (MinZ + MaxZ) * 0.5;
        public double Largest => Math.Max(Width, Math.Max(Height, Depth));

        public Bounds3 Encapsulate(double x, double y, double z) => new Bounds3(
            Math.Min(MinX, x), Math.Min(MinY, y), Math.Min(MinZ, z),
            Math.Max(MaxX, x), Math.Max(MaxY, y), Math.Max(MaxZ, z));

        public Bounds3 Scaled(double s) => IsEmpty ? this : new Bounds3(MinX * s, MinY * s, MinZ * s, MaxX * s, MaxY * s, MaxZ * s);

        public override string ToString() => IsEmpty ? "empty" : $"{Width:0.##} x {Depth:0.##} x {Height:0.##} m";
    }

    /// <summary>
    /// What the asset editor and the game need to know about a glTF 2.0 model
    /// (.gltf or .glb) without loading it for rendering: its size from the
    /// position bounds every exporter must write, its triangle count, the
    /// files it refers to and the extensions it needs. glTF lengths are
    /// metres by the specification.
    /// </summary>
    public sealed class GltfInfo
    {
        /// <summary>Extensions the game can load (glTFast without optional packages).</summary>
        public static readonly HashSet<string> SupportedExtensions = new HashSet<string>(StringComparer.Ordinal)
        {
            "KHR_mesh_quantization",
            "KHR_texture_transform",
            "KHR_materials_unlit",
            "KHR_materials_emissive_strength",
            "KHR_materials_clearcoat",
            "KHR_materials_ior",
            "KHR_materials_specular",
            "KHR_materials_transmission",
            "KHR_materials_volume",
            "KHR_materials_sheen",
            "KHR_lights_punctual",
            "KHR_materials_pbrSpecularGlossiness",
            "EXT_mesh_gpu_instancing",
        };

        public bool IsBinary { get; private set; }
        public string Generator { get; private set; } = string.Empty;
        /// <summary>Bounds of every mesh in the default scene, in the file's own units (metres for a correct file).</summary>
        public Bounds3 Bounds { get; private set; } = Bounds3.Empty;
        public int MeshCount { get; private set; }
        public long Triangles { get; private set; }
        public int MaterialCount { get; private set; }
        public int ImageCount { get; private set; }
        /// <summary>Files the model refers to, relative to it (buffers and images that are not embedded).</summary>
        public IReadOnlyList<string> ExternalFiles => m_External;
        public IReadOnlyList<string> RequiredExtensions => m_Required;
        /// <summary>Problems found while reading; empty for a clean file.</summary>
        public IReadOnlyList<string> Problems => m_Problems;

        /// <summary>The names of the nodes in the default scene, in the order they are reached (moving parts are found by name: <see cref="ModelMotion"/>).</summary>
        public IReadOnlyList<string> NodeNames => m_NodeNames;
        readonly List<string> m_NodeNames = new List<string>();

        readonly List<string> m_External = new List<string>();
        readonly HashSet<string> m_ExternalSet = new HashSet<string>(StringComparer.Ordinal);
        readonly List<string> m_Required = new List<string>();
        readonly List<string> m_Problems = new List<string>();

        GltfInfo()
        {
        }

        public static bool IsModelFile(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            return ext == ".glb" || ext == ".gltf";
        }

        public static GltfInfo ReadFile(string path) => Read(File.ReadAllBytes(path));

        /// <summary>
        /// Reads a .glb or .gltf file. Throws <see cref="FormatException"/> when it is not
        /// glTF 2.0 or is malformed, and nothing else for any bytes; the walk through the
        /// node tree is bounded by <see cref="MaxVisits"/>.
        /// </summary>
        public static GltfInfo Read(byte[] bytes)
        {
            var info = new GltfInfo();
            string json;
            if (bytes.Length >= 12 && bytes[0] == 'g' && bytes[1] == 'l' && bytes[2] == 'T' && bytes[3] == 'F')
            {
                info.IsBinary = true;
                uint version = BitConverter.ToUInt32(bytes, 4);
                if (version != 2)
                {
                    throw new FormatException($"this is glTF {version}; only glTF 2.0 is supported");
                }

                if (bytes.Length < 20)
                {
                    throw new FormatException("the .glb file is cut short");
                }

                uint chunkLength = BitConverter.ToUInt32(bytes, 12);
                uint chunkType = BitConverter.ToUInt32(bytes, 16);
                if (chunkType != 0x4E4F534A || chunkLength > (uint)(bytes.Length - 20))
                {
                    throw new FormatException("the .glb file has no JSON chunk");
                }

                json = Encoding.UTF8.GetString(bytes, 20, (int)chunkLength);
            }
            else
            {
                int start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
                json = Encoding.UTF8.GetString(bytes, start, bytes.Length - start);
            }

            object root;
            try
            {
                root = JsonLite.Parse(json);
            }
            catch (JsonLite.ParseException e)
            {
                throw new FormatException("not a glTF file: " + e.Message);
            }

            string assetVersion = JsonLite.Str(JsonLite.Obj(root, "asset"), "version");
            if (assetVersion == null || !assetVersion.StartsWith("2.", StringComparison.Ordinal))
            {
                throw new FormatException(assetVersion == null ? "not a glTF file: no asset version" : $"this is glTF {assetVersion}; only glTF 2.0 is supported");
            }

            info.Generator = JsonLite.Str(JsonLite.Obj(root, "asset"), "generator") ?? string.Empty;
            try
            {
                info.Measure(root);
            }
            catch (Exception e) when (e is IndexOutOfRangeException || e is ArgumentException || e is InvalidCastException ||
                                      e is OverflowException || e is NullReferenceException)
            {
                // Measure checks what it reads; this keeps the promise that a broken file only ever throws FormatException.
                throw new FormatException("the glTF file is malformed: " + e.Message, e);
            }

            return info;
        }

        /// <summary>
        /// Most nodes and mesh primitives one model is measured through. A
        /// correct file reaches each node once; a file that repeats children
        /// (k children over d levels reach k^d paths) stops here instead of hanging.
        /// </summary>
        public const int MaxVisits = 200_000;

        /// <summary>Most different problems one model reports (a broken file can repeat one per node).</summary>
        const int MaxProblems = 50;

        void AddProblem(string problem)
        {
            if (m_Problems.Count < MaxProblems)
            {
                if (!m_Problems.Contains(problem)) m_Problems.Add(problem);
            }
        }

        void Measure(object root)
        {
            List<object> nodes = JsonLite.Arr(root, "nodes") ?? new List<object>();
            List<object> meshes = JsonLite.Arr(root, "meshes") ?? new List<object>();
            List<object> accessors = JsonLite.Arr(root, "accessors") ?? new List<object>();
            MaterialCount = JsonLite.Arr(root, "materials")?.Count ?? 0;

            foreach (object e in JsonLite.Arr(root, "extensionsRequired") ?? new List<object>())
            {
                if (e is string name)
                {
                    m_Required.Add(name);
                }
            }

            List<object> buffers = JsonLite.Arr(root, "buffers") ?? new List<object>();
            for (int i = 0; i < buffers.Count; i++)
            {
                AddExternal(JsonLite.Str(buffers[i], "uri"));
            }

            List<object> images = JsonLite.Arr(root, "images") ?? new List<object>();
            ImageCount = images.Count;
            foreach (object image in images)
            {
                AddExternal(JsonLite.Str(image, "uri"));
            }

            // Root nodes: the default scene's, or every node nobody parents.
            List<int> roots;
            List<object> scenes = JsonLite.Arr(root, "scenes");
            int sceneIndex = JsonLite.Int(root, "scene", 0);
            if (scenes != null && sceneIndex >= 0 && sceneIndex < scenes.Count)
            {
                roots = Indices(JsonLite.Arr(scenes[sceneIndex], "nodes"));
            }
            else
            {
                var children = new HashSet<int>(nodes.SelectMany(n => Indices(JsonLite.Arr(n, "children"))));
                roots = Enumerable.Range(0, nodes.Count).Where(i => !children.Contains(i)).ToList();
            }

            var usedMeshes = new HashSet<int>();
            var visiting = new HashSet<int>();
            Bounds3 bounds = Bounds3.Empty;
            int visits = 0;
            bool overBudget = false;

            // An explicit stack (a 100,000-node chain would overflow recursion), in the
            // order recursion would reach the nodes. An entry with Leave set takes its
            // node off the current path, so a node that is its own ancestor is caught.
            var stack = new Stack<(int Index, double[] Parent, bool Leave)>();
            // Every entry pushed spends one visit, so the stack never outgrows the budget.
            for (int i = Math.Min(roots.Count, MaxVisits) - 1; i >= 0; i--)
            {
                visits++;
                stack.Push((roots[i], Matrix.Identity, false));
            }

            if (roots.Count > MaxVisits)
            {
                Spend();
            }

            while (stack.Count > 0 && !overBudget)
            {
                (int index, double[] parent, bool leave) = stack.Pop();
                if (leave)
                {
                    visiting.Remove(index);
                    continue;
                }

                if (index < 0 || index >= nodes.Count)
                {
                    AddProblem(Translations.T("Node {0} does not exist.", index));
                    continue;
                }

                if (!visiting.Add(index))
                {
                    AddProblem(Translations.T("Node {0} is its own ancestor.", index));
                    continue;
                }

                object node = nodes[index];
                string nodeName = JsonLite.Str(node, "name");
                if (!string.IsNullOrEmpty(nodeName)) m_NodeNames.Add(nodeName);
                double[] world = Matrix.Multiply(parent, Matrix.Local(node));
                int mesh = JsonLite.Int(node, "mesh");
                if (mesh >= 0 && mesh < meshes.Count)
                {
                    usedMeshes.Add(mesh);
                    foreach (object primitive in JsonLite.Arr(meshes[mesh], "primitives") ?? new List<object>())
                    {
                        if (!Spend()) break;
                        AddPrimitive(primitive, world);
                    }
                }

                stack.Push((index, null, true));
                List<int> children = Indices(JsonLite.Arr(node, "children"));
                if (visits + children.Count > MaxVisits)
                {
                    Spend(children.Count);
                    break;
                }

                visits += children.Count;
                for (int c = children.Count - 1; c >= 0; c--)
                {
                    stack.Push((children[c], world, false));
                }
            }

            Bounds = bounds;
            MeshCount = usedMeshes.Count;

            bool Spend(int amount = 1)
            {
                visits += amount;
                if (visits <= MaxVisits)
                {
                    return true;
                }

                if (!overBudget)
                {
                    overBudget = true;
                    m_Problems.Add(Translations.T("The model reaches more than {0} nodes and parts, repeating some; only those were measured.", MaxVisits));
                }

                return false;
            }

            void AddPrimitive(object primitive, double[] world)
            {
                int position = JsonLite.Int(JsonLite.Obj(primitive, "attributes"), "POSITION");
                if (position < 0 || position >= accessors.Count)
                {
                    return;
                }

                object accessor = accessors[position];
                double[] min = JsonLite.Numbers(accessor, "min");
                double[] max = JsonLite.Numbers(accessor, "max");
                if (min == null || max == null || min.Length < 3 || max.Length < 3)
                {
                    AddProblem(Translations.T("A mesh has no position bounds (min and max); export it again."));
                    return;
                }

                if (JsonLite.Obj(accessor, "sparse") != null)
                {
                    AddProblem(Translations.T("A mesh uses sparse positions; its size may be measured wrong."));
                }

                double scale = 1;
                if (accessor is Dictionary<string, object> a && a.TryGetValue("normalized", out object n) && n is true)
                {
                    // KHR_mesh_quantization: normalised integers map to [-1, 1] or [0, 1].
                    int componentType = JsonLite.Int(accessor, "componentType");
                    scale = componentType switch
                    {
                        5120 => 1.0 / 127, 5121 => 1.0 / 255, 5122 => 1.0 / 32767, 5123 => 1.0 / 65535, _ => 1,
                    };
                }

                for (int c = 0; c < 8; c++)
                {
                    double x = ((c & 1) == 0 ? min[0] : max[0]) * scale;
                    double y = ((c & 2) == 0 ? min[1] : max[1]) * scale;
                    double z = ((c & 4) == 0 ? min[2] : max[2]) * scale;
                    Matrix.Transform(world, x, y, z, out double wx, out double wy, out double wz);
                    bounds = bounds.Encapsulate(wx, wy, wz);
                }

                int mode = JsonLite.Int(primitive, "mode", 4);
                int indices = JsonLite.Int(primitive, "indices");
                int count = indices >= 0 && indices < accessors.Count ? JsonLite.Int(accessors[indices], "count", 0) : JsonLite.Int(accessor, "count", 0);
                Triangles += mode switch
                {
                    4 => count / 3,
                    5 or 6 => Math.Max(0, count - 2),
                    _ => 0,
                };
            }
        }

        void AddExternal(string uri)
        {
            if (string.IsNullOrEmpty(uri) || uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            string path = Uri.UnescapeDataString(uri).Replace('\\', '/');
            if (path.Contains(":") || path.StartsWith("/", StringComparison.Ordinal) || path.Split('/').Any(s => s == ".."))
            {
                AddProblem(Translations.T("'{0}' points outside the model's folder; export as .glb or keep its files next to it.", uri));
                return;
            }

            if (m_ExternalSet.Add(path))
            {
                m_External.Add(path);
            }
        }

        static List<int> Indices(List<object> list) =>
            list?.OfType<double>().Select(d => (int)d).ToList() ?? new List<int>();

        /// <summary>Column-major 4x4 matrices, as glTF writes them.</summary>
        static class Matrix
        {
            public static readonly double[] Identity = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };

            public static double[] Local(object node)
            {
                double[] m = JsonLite.Numbers(node, "matrix");
                if (m != null && m.Length == 16)
                {
                    return m;
                }

                // A property of the wrong length is ignored, as if it were missing.
                double[] t = JsonLite.Numbers(node, "translation");
                double[] r = JsonLite.Numbers(node, "rotation");
                double[] s = JsonLite.Numbers(node, "scale");
                if (t == null || t.Length != 3) t = new double[] { 0, 0, 0 };
                if (r == null || r.Length != 4) r = new double[] { 0, 0, 0, 1 };
                if (s == null || s.Length != 3) s = new double[] { 1, 1, 1 };
                double x = r[0], y = r[1], z = r[2], w = r[3];
                // Rotation matrix from the unit quaternion, then scale columns, then translate.
                double[] result =
                {
                    (1 - 2 * (y * y + z * z)) * s[0], (2 * (x * y + z * w)) * s[0], (2 * (x * z - y * w)) * s[0], 0,
                    (2 * (x * y - z * w)) * s[1], (1 - 2 * (x * x + z * z)) * s[1], (2 * (y * z + x * w)) * s[1], 0,
                    (2 * (x * z + y * w)) * s[2], (2 * (y * z - x * w)) * s[2], (1 - 2 * (x * x + y * y)) * s[2], 0,
                    t[0], t[1], t[2], 1,
                };
                return result;
            }

            public static double[] Multiply(double[] a, double[] b)
            {
                var r = new double[16];
                for (int col = 0; col < 4; col++)
                {
                    for (int row = 0; row < 4; row++)
                    {
                        double sum = 0;
                        for (int k = 0; k < 4; k++)
                        {
                            sum += a[k * 4 + row] * b[col * 4 + k];
                        }

                        r[col * 4 + row] = sum;
                    }
                }

                return r;
            }

            public static void Transform(double[] m, double x, double y, double z, out double ox, out double oy, out double oz)
            {
                ox = m[0] * x + m[4] * y + m[8] * z + m[12];
                oy = m[1] * x + m[5] * y + m[9] * z + m[13];
                oz = m[2] * x + m[6] * y + m[10] * z + m[14];
            }
        }
    }
}
