#!/usr/bin/env python3
"""Writes .github/README.md, the README GitHub shows on the read-only mirror (issue #622).

    python3 Tools/ci/github_readme.py           # rewrite the file
    python3 Tools/ci/github_readme.py --check   # exit 1 if it is out of date

GitHub looks in .github/ before the repository root; Forgejo shows the root
README. So this file changes only what GitHub shows. It is the root README
with a notice on top that the project lives on Forgejo, and with every
relative link made absolute on Forgejo: GitHub resolves them from .github/,
where they would break, and absolute ones also send readers to the real
repository. Links are pages (/src/branch/main/...), pictures are fetched raw
(/raw/branch/main/...). Text inside ``` fences is left alone.

Both modes also fail when a relative link of README.md points at a file that
is not in the repository, since the mirror would then link to a missing page.

The file is written with LF line endings whatever the system, and the check
ignores line endings, as git does for *.md (.gitattributes), so the result is
the same on Windows and Linux. Standard library only.
"""

import os
import re
import sys

REPO = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))
README = os.path.join(REPO, "README.md")
MIRROR = os.path.join(REPO, ".github", "README.md")

FORGEJO = "https://source.tiagoagueda.com/tiagoagueda/open-skylines"
BRANCH = "main"
HEADER = "<!-- Generated from ../README.md by Tools/ci/github_readme.py; do not edit by hand. -->\n"
NOTICE = (
    "> **This is a read-only mirror.** OpenSkylines is developed at "
    f"[source.tiagoagueda.com/tiagoagueda/open-skylines]({FORGEJO}). Please open issues, "
    "suggestions and pull requests there.\n\n"
)

IMAGES = (".png", ".jpg", ".jpeg", ".gif", ".svg", ".webp")
# Markdown "](target" and HTML src="..." / href="..."; group 2 is the target.
MARKDOWN = re.compile(r"(\]\()([^)\s]+)")
HTML = re.compile(r'((?:src|href)=")([^"]+)')
# A target that is already absolute (a scheme, //host) or an anchor on this page.
ABSOLUTE = re.compile(r"[a-z][a-z0-9+.-]*:|//|#", re.I)


def is_image_syntax(text, close):
    """Whether the "]" at text[close] ends an image, ![alt](...), and not a link."""
    depth = 0
    for i in range(close, -1, -1):
        if text[i] == "]":
            depth += 1
        elif text[i] == "[":
            depth -= 1
            if depth == 0:
                return i > 0 and text[i - 1] == "!"
    return False


def absolute(target, image, missing):
    if ABSOLUTE.match(target):
        return target
    path = target[2:] if target.startswith("./") else target
    file = path.split("#")[0].split("?")[0]
    if not os.path.exists(os.path.join(REPO, *file.split("/"))):
        missing.append(target)
    kind = "raw" if image or file.lower().endswith(IMAGES) else "src"
    return f"{FORGEJO}/{kind}/branch/{BRANCH}/{path}"


def rewrite(text, missing):
    text = MARKDOWN.sub(
        lambda m: m[1] + absolute(m[2], is_image_syntax(m.string, m.start()), missing), text)
    return HTML.sub(lambda m: m[1] + absolute(m[2], m[1].startswith("src"), missing), text)


def render(text, missing):
    """The mirror's README from the root README's text (LF line endings)."""
    # Odd pieces are the ``` fenced blocks: shown as written.
    pieces = re.split(r"(^```.*?^```[^\n]*$)", text, flags=re.M | re.S)
    body = "".join(p if i % 2 else rewrite(p, missing) for i, p in enumerate(pieces))
    return HEADER + NOTICE + body


def read(path):
    with open(path, encoding="utf-8", newline="") as f:
        return f.read().replace("\r\n", "\n")


def main(argv):
    missing = []
    wanted = render(read(README), missing)
    if missing:
        print("README.md links to files that are not in the repository: " + ", ".join(missing))
        return 1
    if "--check" in argv:
        current = read(MIRROR) if os.path.isfile(MIRROR) else ""
        if current != wanted:
            print(".github/README.md is out of date with README.md: "
                  "run python3 Tools/ci/github_readme.py and commit the result")
            return 1
        print(".github/README.md is up to date")
        return 0
    os.makedirs(os.path.dirname(MIRROR), exist_ok=True)
    with open(MIRROR, "w", encoding="utf-8", newline="\n") as f:
        f.write(wanted)
    print("wrote .github/README.md")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
