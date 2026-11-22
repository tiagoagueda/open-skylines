using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace OpenSkylines.I18n
{
    /// <summary>A translatable text found in the code.</summary>
    public sealed class FoundText
    {
        public string Context;
        public string Id;
        public string IdPlural;
        public string File;
        public int Line;
        public readonly List<string> Comments = new List<string>();
        public string Key => OpenSkylines.Core.Localization.Catalog.KeyOf(Context, Id);
    }

    /// <summary>A user-facing string that does not go through the translations.</summary>
    public sealed class Finding
    {
        public string File;
        public int Line;
        public string Message;
        public override string ToString() => $"{File}:{Line}: {Message}";
    }

    /// <summary>
    /// Reads the game's C# (syntax only, no Unity needed) to find:
    /// <list type="bullet">
    /// <item>every English text that will be translated: arguments of
    /// <c>Translations.T/TC/N/NC/Mark</c>, and literals given to parameters,
    /// fields and properties marked <c>[Localised]</c>;</item>
    /// <item>hard-coded text: literals with words that reach the screen
    /// without a translation (UI Toolkit <c>text</c>, <c>tooltip</c>,
    /// <c>label</c>, <c>title</c>, new <c>Label("...")</c>, <c>Ui.Raw("...")</c>,
    /// notification titles), and interpolated strings used as translation keys.</item>
    /// </list>
    /// A line (or the line above it) with <c>// i18n-ignore</c> is skipped by the check.
    /// </summary>
    public sealed class StringScanner
    {
        // Translation calls: method name -> (context argument, English arguments).
        static readonly Dictionary<string, (int context, int[] english, bool plural)> s_Calls = new Dictionary<string, (int, int[], bool)>
        {
            ["T"] = (-1, new[] { 0 }, false),
            ["TC"] = (0, new[] { 1 }, false),
            ["N"] = (-1, new[] { 1, 2 }, true),
            ["NC"] = (0, new[] { 2, 3 }, true),
            ["Mark"] = (-2, new[] { 0 }, false), // -2: one argument = English; two = context, English
        };

        // UI Toolkit members that put text on screen.
        static readonly HashSet<string> s_ShownMembers = new HashSet<string>(StringComparer.Ordinal) { "text", "tooltip", "label", "title" };

        // Controls whose first constructor argument is shown.
        static readonly HashSet<string> s_ShownConstructors = new HashSet<string>(StringComparer.Ordinal)
        {
            "Label", "Button", "Toggle", "TextField", "Foldout", "DropdownField", "Tab", "GroupBox", "RadioButton",
            "RadioButtonGroup", "Slider", "SliderInt", "MinMaxSlider", "IntegerField", "FloatField", "EnumField", "ProgressBar",
        };

        // Calls whose arguments are shown exactly as given: (method, parameter index, parameter name).
        static readonly (string method, int index, string name)[] s_ShownArguments =
        {
            ("Raw", 0, "text"),
            ("Post", 3, "title"),
            ("Post", 4, "body"),
        };

        readonly string m_Root;
        readonly List<(string method, int index, string name, string context)> m_LocalisedParameters = new List<(string, int, string, string)>();
        readonly Dictionary<(string type, string member), string> m_LocalisedMembers = new Dictionary<(string, string), string>();
        readonly List<(string path, SyntaxTree tree, string[] lines)> m_Files = new List<(string, SyntaxTree, string[])>();

        public List<FoundText> Texts { get; } = new List<FoundText>();
        public List<Finding> Findings { get; } = new List<Finding>();

        /// <summary>Word-like literals that are neither translated nor clearly technical: for a human to look over (osi18n audit).</summary>
        public List<Finding> Unclear { get; } = new List<Finding>();

        /// <param name="root">The repository root; paths in results are relative to it, with forward slashes.</param>
        public StringScanner(string root) => m_Root = Path.GetFullPath(root);

        /// <summary>The C# files the game's text can live in: everything under Assets/OpenSkylines except tests and editor tools.</summary>
        public static IEnumerable<string> GameSources(string root)
        {
            string folder = Path.Combine(root, "Assets", "OpenSkylines");
            foreach (string file in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories).OrderBy(f => f.Replace('\\', '/'), StringComparer.Ordinal))
            {
                string rel = file.Substring(folder.Length).Replace('\\', '/');
                if (rel.StartsWith("/Tests/", StringComparison.Ordinal) || rel.StartsWith("/Editor/", StringComparison.Ordinal))
                {
                    continue;
                }

                yield return file;
            }
        }

        public void AddFile(string path) => AddSource(Relative(path), File.ReadAllText(path));

        public void AddSource(string relativePath, string code)
        {
            SyntaxTree tree = CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.CSharp9, preprocessorSymbols: new[] { "UNITY_5_3_OR_NEWER", "UNITY_2017_1_OR_NEWER" }));
            m_Files.Add((relativePath, tree, code.Replace("\r\n", "\n").Split('\n')));
        }

        /// <summary>Runs both passes over every added file.</summary>
        public void Scan()
        {
            Texts.Clear();
            Findings.Clear();
            Unclear.Clear();
            foreach ((string _, SyntaxTree tree, string[] _) in m_Files)
            {
                CollectLocalisedMembers(tree.GetRoot());
            }

            ResolveContexts();
            foreach ((string path, SyntaxTree tree, string[] lines) in m_Files)
            {
                var walker = new Walker(this, path, lines);
                walker.Visit(tree.GetRoot());
                walker.Audit(tree.GetRoot());
            }
        }

        string Relative(string path)
        {
            string full = Path.GetFullPath(path);
            return full.StartsWith(m_Root, StringComparison.Ordinal)
                ? full.Substring(m_Root.Length).TrimStart('/', '\\').Replace('\\', '/')
                : full.Replace('\\', '/');
        }

        // ---------- Pass 1: what is marked [Localised] ----------

        const string ConstantPrefix = "\u0001const:";

        /// <summary>The value of a string constant declared anywhere in the scanned code, by its (last) name.</summary>
        internal string ConstantValue(string name)
        {
            int dot = name.LastIndexOf('.');
            if (dot >= 0)
            {
                name = name.Substring(dot + 1);
            }

            foreach ((string _, SyntaxTree tree, string[] _) in m_Files)
            {
                foreach (VariableDeclaratorSyntax v in tree.GetRoot().DescendantNodes().OfType<VariableDeclaratorSyntax>())
                {
                    if (v.Identifier.ValueText == name && v.Initializer?.Value is LiteralExpressionSyntax lit &&
                        lit.IsKind(SyntaxKind.StringLiteralExpression) && v.Parent?.Parent is FieldDeclarationSyntax f &&
                        f.Modifiers.Any(SyntaxKind.ConstKeyword))
                    {
                        return lit.Token.ValueText;
                    }
                }
            }

            return null;
        }

        void ResolveContexts()
        {
            string Resolve(string c) => c != null && c.StartsWith(ConstantPrefix, StringComparison.Ordinal) ? ConstantValue(c.Substring(ConstantPrefix.Length)) : c;
            for (int i = 0; i < m_LocalisedParameters.Count; i++)
            {
                var p = m_LocalisedParameters[i];
                m_LocalisedParameters[i] = (p.method, p.index, p.name, Resolve(p.context));
            }

            foreach (var key in m_LocalisedMembers.Keys.ToList())
            {
                m_LocalisedMembers[key] = Resolve(m_LocalisedMembers[key]);
            }
        }

        static bool IsLocalisedAttribute(AttributeSyntax a)
        {
            string name = a.Name.ToString();
            int dot = name.LastIndexOf('.');
            if (dot >= 0)
            {
                name = name.Substring(dot + 1);
            }

            return name == "Localised" || name == "LocalisedAttribute";
        }

        static bool HasLocalised(SyntaxList<AttributeListSyntax> lists, out string context)
        {
            context = null;
            foreach (AttributeSyntax a in lists.SelectMany(l => l.Attributes))
            {
                if (IsLocalisedAttribute(a))
                {
                    if (a.ArgumentList != null && a.ArgumentList.Arguments.Count > 0)
                    {
                        ExpressionSyntax arg = a.ArgumentList.Arguments[0].Expression;
                        // A literal, or the name of a string constant (resolved after pass 1).
                        context = arg is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression)
                            ? lit.Token.ValueText
                            : ConstantPrefix + arg.ToString();
                    }

                    return true;
                }
            }

            return false;
        }

        void CollectLocalisedMembers(SyntaxNode root)
        {
            foreach (SyntaxNode node in root.DescendantNodes())
            {
                switch (node)
                {
                    case BaseMethodDeclarationSyntax m when m.ParameterList != null:
                        CollectParameters(MethodName(m), m.ParameterList);
                        break;
                    case LocalFunctionStatementSyntax f:
                        CollectParameters(f.Identifier.ValueText, f.ParameterList);
                        break;
                    case FieldDeclarationSyntax field when HasLocalised(field.AttributeLists, out string fc):
                        foreach (VariableDeclaratorSyntax v in field.Declaration.Variables)
                        {
                            m_LocalisedMembers[(TypeName(field), v.Identifier.ValueText)] = fc;
                        }

                        break;
                    case PropertyDeclarationSyntax prop when HasLocalised(prop.AttributeLists, out string pc):
                        m_LocalisedMembers[(TypeName(prop), prop.Identifier.ValueText)] = pc;
                        break;
                }
            }
        }

        static string MethodName(BaseMethodDeclarationSyntax m) => m switch
        {
            MethodDeclarationSyntax md => md.Identifier.ValueText,
            ConstructorDeclarationSyntax cd => cd.Identifier.ValueText,
            _ => string.Empty,
        };

        static string TypeName(SyntaxNode member) => member.Ancestors().OfType<BaseTypeDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText ?? string.Empty;

        void CollectParameters(string method, ParameterListSyntax parameters)
        {
            for (int i = 0; i < parameters.Parameters.Count; i++)
            {
                ParameterSyntax p = parameters.Parameters[i];
                if (HasLocalised(p.AttributeLists, out string context))
                {
                    m_LocalisedParameters.Add((method, i, p.Identifier.ValueText, context));
                }
            }
        }

        // ---------- Pass 2: texts and findings ----------

        sealed class Walker : CSharpSyntaxWalker
        {
            readonly StringScanner m_Scanner;
            readonly string m_Path;
            readonly string[] m_Lines;
            readonly HashSet<SyntaxNode> m_Handled = new HashSet<SyntaxNode>();

            public Walker(StringScanner scanner, string path, string[] lines)
            {
                m_Scanner = scanner;
                m_Path = path;
                m_Lines = lines;
            }

            int LineOf(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

            bool Ignored(SyntaxNode node)
            {
                int line = LineOf(node);
                bool Has(int l) => l >= 1 && l <= m_Lines.Length && m_Lines[l - 1].Contains("i18n-ignore");
                return Has(line) || Has(line - 1);
            }

            void Report(SyntaxNode node, string message)
            {
                if (!Ignored(node))
                {
                    m_Scanner.Findings.Add(new Finding { File = m_Path, Line = LineOf(node), Message = message });
                }
            }

            List<string> TranslatorComments(SyntaxNode node)
            {
                var notes = new List<string>();
                for (int l = LineOf(node) - 1; l >= 1; l--)
                {
                    string text = m_Lines[l - 1].Trim();
                    if (!text.StartsWith("//", StringComparison.Ordinal))
                    {
                        break;
                    }

                    text = text.TrimStart('/').Trim();
                    if (text.StartsWith("TRANSLATORS:", StringComparison.Ordinal))
                    {
                        notes.Insert(0, text.Substring("TRANSLATORS:".Length).Trim());
                        break;
                    }
                }

                return notes;
            }

            void AddText(SyntaxNode at, string context, string id, string plural = null)
            {
                if (string.IsNullOrEmpty(id))
                {
                    return;
                }

                var found = new FoundText { Context = context, Id = id, IdPlural = plural, File = m_Path, Line = LineOf(at) };
                found.Comments.AddRange(TranslatorComments(at));
                m_Scanner.Texts.Add(found);
            }

            /// <summary>The value of a literal, a constant concatenation of literals, or null.</summary>
            static string Constant(ExpressionSyntax e)
            {
                switch (e)
                {
                    case LiteralExpressionSyntax lit when lit.IsKind(SyntaxKind.StringLiteralExpression):
                        return lit.Token.ValueText;
                    case BinaryExpressionSyntax bin when bin.IsKind(SyntaxKind.AddExpression):
                        string a = Constant(bin.Left), b = Constant(bin.Right);
                        return a != null && b != null ? a + b : null;
                    case ParenthesizedExpressionSyntax p:
                        return Constant(p.Expression);
                    default:
                        return null;
                }
            }

            static string CalledName(ExpressionSyntax e) => e switch
            {
                MemberAccessExpressionSyntax m => m.Name.Identifier.ValueText,
                IdentifierNameSyntax i => i.Identifier.ValueText,
                GenericNameSyntax g => g.Identifier.ValueText,
                _ => null,
            };

            static string Receiver(ExpressionSyntax e) => e is MemberAccessExpressionSyntax m ? m.Expression.ToString() : null;

            bool IsTranslationsCall(InvocationExpressionSyntax inv, out string name)
            {
                name = CalledName(inv.Expression);
                if (name == null || !s_Calls.ContainsKey(name))
                {
                    return false;
                }

                string receiver = Receiver(inv.Expression);
                if (receiver != null)
                {
                    return receiver == "Translations" || receiver.EndsWith(".Translations", StringComparison.Ordinal);
                }

                // Unqualified T(...) inside Translations itself, or with "using static".
                return m_Path.EndsWith("Localization/Translations.cs", StringComparison.Ordinal) ||
                       inv.SyntaxTree.GetRoot().DescendantNodes().OfType<UsingDirectiveSyntax>()
                           .Any(u => u.StaticKeyword.IsKind(SyntaxKind.StaticKeyword) && u.Name.ToString().EndsWith("Translations", StringComparison.Ordinal));
            }

            static ExpressionSyntax Argument(ArgumentListSyntax args, int index, string name)
            {
                if (args == null)
                {
                    return null;
                }

                foreach (ArgumentSyntax a in args.Arguments)
                {
                    if (a.NameColon != null && a.NameColon.Name.Identifier.ValueText == name)
                    {
                        return a.Expression;
                    }
                }

                return index < args.Arguments.Count && args.Arguments[index].NameColon == null ? args.Arguments[index].Expression : null;
            }

            public override void VisitInvocationExpression(InvocationExpressionSyntax inv)
            {
                if (IsTranslationsCall(inv, out string name))
                {
                    HandleTranslationCall(inv, name);
                }
                else
                {
                    string called = CalledName(inv.Expression);
                    foreach ((string method, int index, string pname, string context) in m_Scanner.m_LocalisedParameters)
                    {
                        if (method == called)
                        {
                            ExpressionSyntax arg = Argument(inv.ArgumentList, index, pname);
                            if (arg != null)
                            {
                                HandleLocalisedValue(arg, context);
                            }
                        }
                    }

                    foreach ((string method, int index, string pname) in s_ShownArguments)
                    {
                        if (method == called)
                        {
                            ExpressionSyntax arg = Argument(inv.ArgumentList, index, pname);
                            if (arg != null)
                            {
                                CheckShown(arg, $"{called}() shows its {pname} as given");
                            }
                        }
                    }
                }

                base.VisitInvocationExpression(inv);
            }

            void HandleTranslationCall(InvocationExpressionSyntax inv, string name)
            {
                (int contextIndex, int[] english, bool plural) = s_Calls[name];
                SeparatedSyntaxList<ArgumentSyntax> args = inv.ArgumentList.Arguments;
                if (name == "Mark")
                {
                    contextIndex = args.Count >= 2 ? 0 : -1;
                    english = new[] { args.Count >= 2 ? 1 : 0 };
                }

                string context = null;
                if (contextIndex >= 0 && contextIndex < args.Count)
                {
                    context = Constant(args[contextIndex].Expression);
                    if (context == null)
                    {
                        // A context from a constant (DisplayUnits.UnitContext) is resolved by name where we can.
                        context = ResolveConstant(args[contextIndex].Expression);
                    }
                }

                var values = new List<string>();
                foreach (int i in english)
                {
                    if (i >= args.Count)
                    {
                        return;
                    }

                    ExpressionSyntax e = args[i].Expression;
                    if (e is InterpolatedStringExpressionSyntax)
                    {
                        Report(e, $"Translations.{name}() is given an interpolated string; use a format string with {{0}} placeholders so the English is a fixed key");
                        return;
                    }

                    string value = Constant(e);
                    if (value == null)
                    {
                        return; // a variable: its text is collected where it is set (Mark or [Localised])
                    }

                    values.Add(value);
                    m_Handled.Add(e);
                }

                AddText(inv, context, values[0], plural ? values[1] : null);
            }

            string ResolveConstant(ExpressionSyntax e) => e is IdentifierNameSyntax || e is MemberAccessExpressionSyntax ? m_Scanner.ConstantValue(e.ToString()) : null;

            /// <summary>Collects literals given to a [Localised] member: directly, in tuples, collections or conditionals.</summary>
            void HandleLocalisedValue(ExpressionSyntax value, string context)
            {
                if (value is InterpolatedStringExpressionSyntax)
                {
                    Report(value, "an interpolated string is given as English to translate; use Translations.T(\"... {0}\", value) instead");
                    return;
                }

                string constant = Constant(value);
                if (constant != null)
                {
                    m_Handled.Add(value);
                    AddText(value, context, constant);
                    return;
                }

                if (value is InvocationExpressionSyntax || value is LambdaExpressionSyntax)
                {
                    return; // a call or a function: translated or collected on its own
                }

                foreach (SyntaxNode node in value.DescendantNodes(n => !(n is InvocationExpressionSyntax) && !(n is LambdaExpressionSyntax)))
                {
                    if (node is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression) && !m_Handled.Contains(lit))
                    {
                        m_Handled.Add(lit);
                        AddText(lit, context, lit.Token.ValueText);
                    }
                }
            }

            public override void VisitObjectCreationExpression(ObjectCreationExpressionSyntax node)
            {
                string type = node.Type is QualifiedNameSyntax q ? q.Right.Identifier.ValueText : node.Type.ToString();
                int lt = type.IndexOf('<');
                if (lt >= 0)
                {
                    type = type.Substring(0, lt);
                }

                if (node.Initializer != null)
                {
                    foreach (ExpressionSyntax e in node.Initializer.Expressions)
                    {
                        if (e is AssignmentExpressionSyntax a && a.Left is IdentifierNameSyntax member)
                        {
                            string name = member.Identifier.ValueText;
                            if (m_Scanner.m_LocalisedMembers.TryGetValue((type, name), out string context))
                            {
                                HandleLocalisedValue(a.Right, context);
                            }
                            else if (s_ShownMembers.Contains(name))
                            {
                                CheckShown(a.Right, $"{type}.{name} is shown as given");
                            }
                        }
                    }
                }

                if (s_ShownConstructors.Contains(type) && node.ArgumentList != null && node.ArgumentList.Arguments.Count > 0)
                {
                    CheckShown(node.ArgumentList.Arguments[0].Expression, $"new {type}(...) shows its first argument as given");
                }

                foreach ((string method, int index, string pname, string context) in m_Scanner.m_LocalisedParameters)
                {
                    if (method == type)
                    {
                        ExpressionSyntax arg = Argument(node.ArgumentList, index, pname);
                        if (arg != null)
                        {
                            HandleLocalisedValue(arg, context);
                        }
                    }
                }

                base.VisitObjectCreationExpression(node);
            }

            public override void VisitAssignmentExpression(AssignmentExpressionSyntax node)
            {
                if (node.Left is MemberAccessExpressionSyntax m)
                {
                    string name = m.Name.Identifier.ValueText;
                    if (s_ShownMembers.Contains(name))
                    {
                        CheckShown(node.Right, $".{name} is shown as given");
                    }
                    else if (m_Scanner.m_LocalisedMembers.Keys.Any(k => k.member == name && k.type.Length > 0) &&
                             m_Scanner.m_LocalisedMembers.Count(k => k.Key.member == name) == 1)
                    {
                        HandleLocalisedValue(node.Right, m_Scanner.m_LocalisedMembers.First(k => k.Key.member == name).Value);
                    }
                }

                base.VisitAssignmentExpression(node);
            }

            /// <summary>Reports text that reaches the screen without a translation.</summary>
            void CheckShown(ExpressionSyntax value, string what)
            {
                switch (value)
                {
                    case InterpolatedStringExpressionSyntax interp:
                        if (interp.Contents.OfType<InterpolatedStringTextSyntax>().Any(t => LooksLikeWords(t.TextToken.ValueText)))
                        {
                            Report(value, $"{what}: interpolated text with words is not translated; use Translations.T(\"... {{0}}\", value)");
                        }

                        break;
                    case ConditionalExpressionSyntax c:
                        CheckShown(c.WhenTrue, what);
                        CheckShown(c.WhenFalse, what);
                        break;
                    case BinaryExpressionSyntax b when b.IsKind(SyntaxKind.AddExpression) || b.IsKind(SyntaxKind.CoalesceExpression):
                        CheckShown(b.Left, what);
                        CheckShown(b.Right, what);
                        break;
                    case ParenthesizedExpressionSyntax p:
                        CheckShown(p.Expression, what);
                        break;
                    case LiteralExpressionSyntax lit when lit.IsKind(SyntaxKind.StringLiteralExpression):
                        if (!m_Handled.Contains(lit) && LooksLikeWords(lit.Token.ValueText))
                        {
                            Report(value, $"{what}: \"{Short(lit.Token.ValueText)}\" is not translated; use Translations.T(...) or a Ui builder");
                        }

                        break;
                }
            }

            static readonly HashSet<string> s_TechnicalCalls = new HashSet<string>(StringComparer.Ordinal)
            {
                "Log", "LogWarning", "LogError", "LogException", "LogFormat", "Assert", "GameObject", "Find", "Load", "LoadAll",
                "Combine", "GetFiles", "PropertyToID", "SetFloat", "SetColor", "SetInt", "SetTexture", "EnableKeyword", "DisableKeyword",
                "Q", "Query", "AddToClassList", "RemoveFromClassList", "EnableInClassList", "ClassListContains", "Register", "StartsWith",
                "EndsWith", "Contains", "Equals", "Replace", "Split", "IndexOf", "WriteLine", "Write", "Append", "AppendLine",
            };

            /// <summary>Lists word-like literals that are not translated and not clearly technical.</summary>
            public void Audit(SyntaxNode root)
            {
                foreach (LiteralExpressionSyntax lit in root.DescendantNodes().OfType<LiteralExpressionSyntax>())
                {
                    if (!lit.IsKind(SyntaxKind.StringLiteralExpression) || m_Handled.Contains(lit) || !LooksLikeWords(lit.Token.ValueText) || Ignored(lit))
                    {
                        continue;
                    }

                    if (m_Scanner.Findings.Any(f => f.File == m_Path && f.Line == LineOf(lit)))
                    {
                        continue;
                    }

                    if (IsTechnical(lit))
                    {
                        continue;
                    }

                    m_Scanner.Unclear.Add(new Finding { File = m_Path, Line = LineOf(lit), Message = $"\"{Short(lit.Token.ValueText)}\"" });
                }
            }

            bool IsTechnical(SyntaxNode lit)
            {
                foreach (SyntaxNode a in lit.Ancestors())
                {
                    switch (a)
                    {
                        case AttributeSyntax _:
                        case ThrowExpressionSyntax _:
                        case ThrowStatementSyntax _:
                        case CaseSwitchLabelSyntax _:
                        case ConstantPatternSyntax _:
                        case ElementAccessExpressionSyntax _:
                            return true;
                        case BinaryExpressionSyntax b when b.IsKind(SyntaxKind.EqualsExpression) || b.IsKind(SyntaxKind.NotEqualsExpression):
                            return true;
                        case InvocationExpressionSyntax inv when s_TechnicalCalls.Contains(CalledName(inv.Expression) ?? string.Empty):
                            return true;
                        case ObjectCreationExpressionSyntax oc when oc.Type.ToString().EndsWith("Exception", StringComparison.Ordinal) || oc.Type.ToString() == "GameObject":
                            return true;
                        case AssignmentExpressionSyntax asg when asg.Left.ToString().EndsWith("name", StringComparison.Ordinal):
                            return true;
                        case StatementSyntax _:
                        case MemberDeclarationSyntax _:
                            return false;
                    }
                }

                return false;
            }

            static string Short(string s) => s.Length <= 50 ? s : s.Substring(0, 47) + "...";
        }

        /// <summary>
        /// Whether a literal reads as words for a player rather than an id,
        /// a class name, a key or a symbol: at least two letters in a row, and
        /// either a space, a capital first letter or a sentence mark.
        /// </summary>
        public static bool LooksLikeWords(string s)
        {
            if (string.IsNullOrWhiteSpace(s))
            {
                return false;
            }

            int run = 0, best = 0;
            foreach (char c in s)
            {
                run = char.IsLetter(c) ? run + 1 : 0;
                best = Math.Max(best, run);
            }

            if (best < 2)
            {
                return false;
            }

            string t = s.Trim();
            bool idLike = t.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.' || c == '/' || c == ':');
            if (idLike && !char.IsUpper(t[0]))
            {
                return false; // "os-dim", "traffic", "settings.json"
            }

            return true;
        }
    }
}
