# Translating OpenSkylines

OpenSkylines is written in **British English (en-GB)**. Every other language
is a community file: anyone can write one, share it as a mod package, or offer
it to the base game. This page is for translators; programmers adding text
should read "Text" in [UI.md](UI.md).

Which languages ship with the game depends on the workload and on
contributions (Tiago, 19 November 2026). For now the game ships English only;
Portuguese (pt-PT), French (fr-FR) and others are welcome as contributions.

## How it works

- Translations are **gettext PO files**, the most common format for open
  translations. Edit them in [Poedit](https://poedit.net), Weblate, Lokalize or
  any text editor.
- The English text is the key (the `msgid`). A text you have not translated
  yet shows in English, so a half-done file is still usable.
- One file per language, named with its code: `pt-PT.po`, `fr-FR.po`,
  `pt-BR.po`. A file for the bare language (`pt.po`) serves every region with
  no file of its own; a regional file only needs the texts that differ.
- `Assets/StreamingAssets/Languages/openskylines.pot` is the **template**:
  every text of the game, generated from the code. Start a translation from it.
  It also holds the names and descriptions of the game's own assets (from
  every `assets/*/asset.toml` in `Assets/StreamingAssets/Packages`).

The game reads a language from these places, later ones winning text by text:

1. the game's own files, `<game>/OpenSkylines_Data/StreamingAssets/Languages/`;
2. the `languages/` folder of each package the game loads (see
   [MODDING.md](MODDING.md)), in load order;
3. the player's own files, `<persistent data>/Languages/`. On Windows that is
   `%USERPROFILE%\AppData\LocalLow\<company>\OpenSkylines\Languages`.

Choose the language in **Settings > General**, or in the console
(Ctrl+Shift+C) with `language pt-PT`. `language` alone lists what is installed.

## Start a language

With the .NET 8 SDK (no Unity needed), from the repository:

```
dotnet run --project DotNet/OpenSkylines.I18n -- update pt-PT --name "Português"
```

This creates `Assets/StreamingAssets/Languages/pt-PT.po` with every text, the
header filled in (language, its own name, its plural rule) and empty
translations. Run the same command later to bring the file in step with new
texts: your translations are kept, new texts are added, removed texts are kept
at the end as `#~` lines so no work is lost.

Without the repository: copy `openskylines.pot` from the game's
`StreamingAssets/Languages` folder, rename it `<code>.po`, open it in Poedit
(which fills in the header and plural rule when you pick the language) and
save it in your `<persistent data>/Languages` folder. The game lists it at the
next start.

The header matters:

```
msgid ""
msgstr ""
"Language: pt-PT\n"
"Language-Name: Português\n"
"Content-Type: text/plain; charset=UTF-8\n"
"Plural-Forms: nplurals=2; plural=(n != 1);\n"
```

`Language-Name` is the language's name in itself, shown on the settings page.
`Plural-Forms` is the [gettext plural rule](https://www.gnu.org/software/gettext/manual/html_node/Plural-forms.html);
if it is missing, the game uses the usual rule for the language.

## What to translate, and how

**Placeholders.** `{0}`, `{1}` are values the game fills in: a city name, a
number, a date. Keep every one, in any order your language needs:

```
msgid "Brush {0}: each step moves {1} for {2}."
msgstr "Pincel de {0}: cada passo move {1} por {2}."
```

`{0:N0}` and similar keep their format part. A literal brace is written `{{`.

**Plurals.** Counted texts have a singular, a plural and one `msgstr[n]` per
form of your language:

```
msgid "{0} household"
msgid_plural "{0} households"
msgstr[0] "{0} agregado"
msgstr[1] "{0} agregados"
```

A form may leave out `{0}` ("one household") but may not add placeholders.

**Contexts.** The same English can mean two things. A `msgctxt` line tells
them apart and each gets its own translation:

| Context | Used for |
| --- | --- |
| `unit` | Unit symbols around a number: `{0} km`, `{0} ft`, `{0} km/h`. Change only if your language writes them differently |
| `month`, `weekday` | Month names and short day names |
| `date` | The order of a date's parts, e.g. `{0} {1} {2} {3}` is weekday, day, month, year: write `{0}, {1} de {2} de {3}` for "qui, 1 de janeiro de 2026" |
| `verb` and others | Added by programmers where a word is ambiguous |

**Notes for translators** appear as `#.` lines above a text, and `#:` lines
say which file uses it.

**Numbers** follow your language's style on their own (decimal comma,
thousands separator), from the language code. Units follow the player's
metric or imperial setting; translate only the symbols if needed.

**Style.** The interface is pictogram-first: most text is tooltips, menus and
messages. Keep translations about as short as the English; buttons have little
room. Use the informal or formal register your players expect, and keep it
the same across the file.

## Check your file

Look at it in the game: switch to your language, and also try
`language qps-ploc` in the console. That made-up language shows every
translated text accented and in brackets, so anything still in plain English
is a text the game forgot to send to translation (please report it).

Before offering a file, run the checks:

```
dotnet run --project DotNet/OpenSkylines.I18n -- check
```

They report missing or extra placeholders, plural forms that do not match the
plural rule, a broken rule, and a `Language` header that does not match the
file name. Fuzzy entries (`#, fuzzy`) are not used by the game until you remove
the flag.

## Share it

- **As a mod package**: put the file in your package's `languages/` folder
  (`languages/pt-PT.po`). It also translates the package's own text.
- **For the base game**: open a pull request that adds
  `Assets/StreamingAssets/Languages/<code>.po`. Say whether you will keep it
  up to date; a language ships once it is complete enough to play in and has
  someone to look after it.

## For maintainers

- `dotnet run --project DotNet/OpenSkylines.I18n -- extract` rewrites the
  template from the code. Run it after adding or changing text; the test
  `dotnet test DotNet/OpenSkylines.Pure.sln` fails while it is out of date.
- `... -- update <code>` refreshes a language file after the template changes.
- `... -- audit` lists word-like strings in the code that are neither
  translated nor clearly technical, to look over by hand.
