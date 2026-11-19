using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace OpenSkylines.Core.Localization
{
    /// <summary>
    /// A place translation files come from: a folder of <c>&lt;code&gt;.po</c>
    /// files (the game's own, the player's community files) or a package's
    /// <c>languages/</c> folder. <see cref="Translations.Load(string, IEnumerable{TranslationSource})"/>
    /// reads them in order, later sources winning.
    /// </summary>
    public abstract class TranslationSource
    {
        /// <summary>Shown in warnings ("StreamingAssets/Languages", "tiago.lisbon-pack").</summary>
        public abstract string Name { get; }

        /// <summary>The language codes it has a file for, normalised.</summary>
        public abstract IEnumerable<string> Languages();

        /// <summary>The PO text for exactly <paramref name="language"/>, or null.</summary>
        public abstract string Read(string language);

        /// <summary>A folder of <c>&lt;code&gt;.po</c> files. A missing folder has no languages.</summary>
        public static TranslationSource Folder(string path) => new FolderSource(path);

        /// <summary>A source from two functions, e.g. over a package's files.</summary>
        public static TranslationSource From(string name, Func<IEnumerable<string>> languages, Func<string, string> read) =>
            new DelegateSource(name, languages, read);

        /// <summary>Text with a byte order mark removed, as editors on Windows like to add one.</summary>
        public static string StripBom(string text) => text != null && text.Length > 0 && text[0] == '﻿' ? text.Substring(1) : text;

        sealed class FolderSource : TranslationSource
        {
            readonly string m_Path;

            public FolderSource(string path) => m_Path = path ?? string.Empty;

            public override string Name => m_Path;

            public override IEnumerable<string> Languages()
            {
                if (m_Path.Length == 0 || !Directory.Exists(m_Path))
                {
                    yield break;
                }

                foreach (string file in Directory.GetFiles(m_Path, "*.po"))
                {
                    yield return LanguageCode.Normalise(Path.GetFileNameWithoutExtension(file));
                }
            }

            public override string Read(string language)
            {
                if (m_Path.Length == 0 || !Directory.Exists(m_Path))
                {
                    return null;
                }

                string wanted = LanguageCode.Normalise(language);
                foreach (string file in Directory.GetFiles(m_Path, "*.po"))
                {
                    if (LanguageCode.Normalise(Path.GetFileNameWithoutExtension(file)) == wanted)
                    {
                        return StripBom(File.ReadAllText(file, Encoding.UTF8));
                    }
                }

                return null;
            }
        }

        sealed class DelegateSource : TranslationSource
        {
            readonly string m_Name;
            readonly Func<IEnumerable<string>> m_Languages;
            readonly Func<string, string> m_Read;

            public DelegateSource(string name, Func<IEnumerable<string>> languages, Func<string, string> read)
            {
                m_Name = name;
                m_Languages = languages;
                m_Read = read;
            }

            public override string Name => m_Name;

            public override IEnumerable<string> Languages()
            {
                foreach (string code in m_Languages())
                {
                    yield return LanguageCode.Normalise(code);
                }
            }

            public override string Read(string language) => m_Read(LanguageCode.Normalise(language));
        }
    }
}
