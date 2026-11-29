using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.I18n
{
    /// <summary>
    /// osi18n: the string tools.
    ///   extract           write Assets/StreamingAssets/Languages/openskylines.pot from the code
    ///   check             fail on hard-coded text and a stale template; warn about broken language files
    ///   audit             also list word-like literals that are neither translated nor clearly technical
    ///   update CODE [--name "Native name"]
    ///                     create or refresh Assets/StreamingAssets/Languages/CODE.po from the template
    /// Options: --root PATH (the repository; found from the current folder otherwise).
    /// </summary>
    public static class Program
    {
        public static int Main(string[] args)
        {
            var list = new List<string>(args);
            string root = TakeOption(list, "--root") ?? FindRoot(Directory.GetCurrentDirectory());
            if (root == null)
            {
                Console.Error.WriteLine("osi18n: run it inside the repository, or pass --root PATH");
                return 2;
            }

            string command = list.Count > 0 ? list[0] : "help";
            switch (command)
            {
                case "extract":
                    return Extract(root);
                case "audit":
                    StringScanner audit = Scan(root);
                    foreach (Finding f in audit.Findings.Concat(audit.Unclear))
                    {
                        Console.WriteLine(f);
                    }

                    Console.WriteLine($"{audit.Findings.Count} hard-coded, {audit.Unclear.Count} to look over");
                    return 0;
                case "check":
                    return Check(root, Console.Out);
                case "update" when list.Count >= 2:
                    string name = TakeOption(list, "--name");
                    return Update(root, list[1], name);
                default:
                    Console.WriteLine("osi18n extract | check | update CODE [--name \"Native name\"]   (docs/TRANSLATING.md)");
                    return command == "help" ? 0 : 2;
            }
        }

        static string TakeOption(List<string> args, string name)
        {
            int i = args.IndexOf(name);
            if (i < 0 || i + 1 >= args.Count)
            {
                return null;
            }

            string value = args[i + 1];
            args.RemoveRange(i, 2);
            return value;
        }

        public static string FindRoot(string from)
        {
            for (string d = Path.GetFullPath(from); d != null; d = Path.GetDirectoryName(d))
            {
                if (Directory.Exists(Path.Combine(d, "Assets", "OpenSkylines")))
                {
                    return d;
                }
            }

            return null;
        }

        public static string LanguagesFolder(string root) => Path.Combine(root, "Assets", "StreamingAssets", "Languages");
        public static string TemplatePath(string root) => Path.Combine(LanguagesFolder(root), Template.FileName);

        public static StringScanner Scan(string root)
        {
            var scanner = new StringScanner(root);
            foreach (string file in StringScanner.GameSources(root))
            {
                scanner.AddFile(file);
            }

            scanner.Scan();
            scanner.Texts.AddRange(PackageTexts.Find(root));
            return scanner;
        }

        /// <summary>The template text the code calls for now.</summary>
        public static string TemplateText(string root) => Template.Build(Scan(root).Texts).Write();

        static readonly UTF8Encoding s_Utf8 = new UTF8Encoding(false);

        static int Extract(string root)
        {
            StringScanner scanner = Scan(root);
            PoFile template = Template.Build(scanner.Texts);
            Directory.CreateDirectory(LanguagesFolder(root));
            File.WriteAllText(TemplatePath(root), template.Write(), s_Utf8);
            Console.WriteLine($"{template.Messages.Count} texts written to {Relative(root, TemplatePath(root))}");
            foreach (Finding f in scanner.Findings)
            {
                Console.WriteLine("warning: " + f);
            }

            return 0;
        }

        /// <summary>
        /// The code-side problems, one line each: hard-coded text and a stale
        /// template. They fail the tests and "check". The language files'
        /// are <see cref="TranslationWarnings"/>.
        /// </summary>
        public static List<string> Problems(string root)
        {
            var problems = new List<string>();
            StringScanner scanner = Scan(root);
            problems.AddRange(scanner.Findings.Select(f => f.ToString()));

            string expected = Template.Build(scanner.Texts).Write();
            string path = TemplatePath(root);
            string actual = File.Exists(path) ? File.ReadAllText(path).Replace("\r\n", "\n") : null;
            if (actual != expected)
            {
                problems.Add($"{Relative(root, path)} is out of date with the code: run  dotnet run --project DotNet/OpenSkylines.I18n -- extract");
            }

            return problems;
        }

        /// <summary>
        /// What is wrong in the language files, one line each. Warnings only
        /// (issue #594): translations come from Weblate, never block a build,
        /// and the game leaves a broken entry out.
        /// </summary>
        public static List<string> TranslationWarnings(string root)
        {
            var problems = new List<string>();
            string folder = LanguagesFolder(root);
            if (Directory.Exists(folder))
            {
                foreach (string po in Directory.GetFiles(folder, "*.po").OrderBy(f => f, StringComparer.Ordinal))
                {
                    string code = Path.GetFileNameWithoutExtension(po);
                    if (LanguageCode.Normalise(code) != code)
                    {
                        problems.Add($"{Relative(root, po)}: name the file {LanguageCode.Normalise(code)}.po");
                    }

                    PoFile file = PoFile.Parse(TranslationSource.StripBom(File.ReadAllText(po)));
                    problems.AddRange(CatalogCheck.Problems(file, code).Select(p => $"{Relative(root, po)}: {p}"));
                }
            }

            return problems;
        }

        public static int Check(string root, TextWriter output)
        {
            foreach (string warning in TranslationWarnings(root))
            {
                output.WriteLine("warning: " + warning);
            }

            List<string> problems = Problems(root);
            foreach (string p in problems)
            {
                output.WriteLine(p);
            }

            output.WriteLine(problems.Count == 0 ? "No string problems." : $"{problems.Count} string problem(s). See docs/UI.md (Text) and docs/TRANSLATING.md.");
            return problems.Count == 0 ? 0 : 1;
        }

        static int Update(string root, string language, string nativeName)
        {
            string code = LanguageCode.Normalise(language);
            if (code.Length == 0 || code == Translations.English)
            {
                Console.Error.WriteLine($"osi18n: {Translations.English} is the game's own language and needs no file");
                return 2;
            }

            PoFile template = Template.Build(Scan(root).Texts);
            string path = Path.Combine(LanguagesFolder(root), code + ".po");
            PoFile existing = File.Exists(path) ? PoFile.Parse(TranslationSource.StripBom(File.ReadAllText(path))) : null;
            PoFile updated = Template.Update(template, existing, code, nativeName);
            File.WriteAllText(path, Template.Write(updated), s_Utf8);
            int done = updated.Messages.Count(m => m.IsTranslated && !m.IsFuzzy);
            Console.WriteLine($"{Relative(root, path)}: {done} of {updated.Messages.Count} texts translated");
            return 0;
        }

        static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
    }
}
