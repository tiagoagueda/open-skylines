# Translating OpenSkylines

OpenSkylines is written in **British English (en-GB)**. Every other language
is a community file: anyone can write one, share it as a mod package, or offer
it to the base game. This page is for translators; programmers adding text
should read "Text" in [UI.md](UI.md).

Which languages ship with the game depends on the workload and on
contributions (Tiago, 19 November 2026). The game ships English and European
Portuguese (pt-PT); French (fr-FR) and others are welcome as contributions.

**Translate on Weblate:**
[translate.tiagoagueda.com/projects/open-skylines](https://translate.tiagoagueda.com/projects/open-skylines/).
Sign in, pick a language (or start one), and translate in the browser; your work
reaches the game through the repository on its own (see "How Weblate is wired"
below). Editing the files by hand still works and is described here too.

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
  every `assets/*/asset.toml` in `Assets/StreamingAssets/Packages`) and
  achievements (the files their manifests list under `achievements`).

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

## Glossary: European Portuguese (pt-PT)

Terms settled by the maintainer (issue #452). Use them everywhere in `pt-PT.po`
so the same thing always has the same name.

| English | pt-PT | Notes |
| --- | --- | --- |
| host (multiplayer) | anfitrião | Also for the verb: "Host a game" is "Ser anfitrião de um jogo". A repository's or server's host (Git LFS) is "alojamento" or "servidor": not the multiplayer sense |
| lobby (multiplayer) | sala | "Lobby the state" (asking the state for something) is another sense: "fazer pedidos ao Estado" |
| office (a position a player holds) | cargo | "o cargo de presidente", "não compete ao seu cargo" |
| office or department (of the municipality: a department or portfolio, including the budget's departments) | pelouro | "definida pelo pelouro do trânsito", "o pelouro do urbanismo" (planning), "Pelouros: a sua parte do orçamento", "o pelouro dos transportes". A firm's or other non-municipal department stays "departamento"; an office as a room in a building stays "escritório" or "gabinete" |
| district (a player's district) | bairro | Never "freguesia"; a real Portuguese freguesia, the civil parish, stays "freguesia" |
| AI mayor | presidente virtual | Plural "presidentes virtuais" |
| pounds (of a canal, between locks) | patamares | |
| vent (of a volcano) | cratera | |
| not sandboxed (C# plugins) | não isolado | "plugin não isolado", "código C# não isolado". The sandbox game mode is "modo livre" |
| permission | autorização | Plural "autorizações"; feminine: "a autorização", "esta autorização" |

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

- **For the base game: on Weblate.** Translate at
  [translate.tiagoagueda.com/projects/open-skylines](https://translate.tiagoagueda.com/projects/open-skylines/).
  A new language is started from the template there ("Start new translation").
  Weblate's checks (placeholders, plurals) run as you type, and the project's
  instructions on Weblate say how the game likes to be translated. A language
  ships once it is complete enough to play in and has someone to look after it.
- **For the base game, by hand:** a pull request that adds or changes
  `Assets/StreamingAssets/Languages/<code>.po` still works. Run the checks
  above first.
- **As a mod package**: put the file in your package's `languages/` folder
  (`languages/pt-PT.po`). It also translates the package's own text. Packages
  that are not part of the base game are translated by their authors, not on
  the game's Weblate project. The base game's own packages need nothing of
  their own: their asset names and descriptions are already in the game's
  template.

## How Weblate is wired

Set up 27 November 2026 (issue #32), the same way as the Postulo project on the
same server:

- **Project** `open-skylines`, **component** `game`: Weblate's copy of this
  repository's `main` branch, with `Assets/StreamingAssets/Languages/*.po` as
  the translations and `openskylines.pot` as the base for new languages.
  Language codes are written `pt-PT` (BCP style), matching the file names.
  Lines are not wrapped (`po_line_wrap` 65535), so Weblate's commits change only
  the lines that changed.
- **Into Weblate:** a webhook on the Forgejo repository (Settings > Webhooks,
  `https://translate.tiagoagueda.com/hooks/gitea/`, push events) makes Weblate
  pull after every push. New texts reach Weblate once the files in `main` have
  them: after changing text, run `extract` and `update <code>` for every
  language, and push.
- **Out of Weblate:** Weblate commits translations an hour after the last
  change and pushes them, as the `weblate` account, to the `weblate` branch,
  then opens (or updates) a pull request into `main`. Review and merge it like
  any other. Its commits only touch `*.po` files; run `check` if in doubt.
- **If the pull request conflicts** (a language was updated on `main` and on
  Weblate at once): merge it anyway after resolving in favour of Weblate's
  translations, run `update <code>`, push, and Weblate rebases on the next
  pull. Or, on Weblate, *Repository maintenance > Reset* to throw its pending
  changes away (only if nothing there is worth keeping).
- **A new language started on Weblate** arrives as a new `.po` without a Unity
  `.meta` file; Unity writes one the next time the project is opened, and it
  should be committed with the merge.

## For maintainers

- `dotnet run --project DotNet/OpenSkylines.I18n -- extract` rewrites the
  template from the code. Run it after adding or changing text; the test
  `dotnet test DotNet/OpenSkylines.Pure.sln` fails while it is out of date.
- `... -- update <code>` refreshes a language file after the template changes.
  Do it for every language before pushing, so Weblate sees the new texts (it
  does not merge the template itself: no msgmerge add-on is installed, to keep
  one tool writing the files).
- `... -- audit` lists word-like strings in the code that are neither
  translated nor clearly technical, to look over by hand.
