#!/usr/bin/env python3
"""Rebuild index.css and prescript.js from their editable parts.

The wiki is published as prebuilt Quartz output, so the two assets are hand-patched:

    index.css     = Quartz's own CSS + tools/wiki/site.css
    prescript.js  = Quartz's bootstrap + tools/wiki/copy.js + tools/wiki/site.js

site.css and site.js are the files to edit; then run

    python3 tools/build_assets.py

from the repository root and commit both the parts and the rebuilt assets.
`prescript.head.js` is the untouched Quartz bootstrap at the top of prescript.js
(theme flash guard and reader mode); it is kept so the rebuild is byte-stable.
"""
import pathlib
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
PARTS = ROOT / "tools" / "wiki"
MARKER = "/* wiki patches:"


def rebuild_css() -> None:
    target = ROOT / "index.css"
    css = target.read_text(encoding="utf-8")
    cut = css.find(MARKER)
    head = css[:cut] if cut != -1 else css
    target.write_text(head.rstrip() + "\n" + (PARTS / "site.css").read_text(encoding="utf-8"), encoding="utf-8")


def rebuild_js() -> None:
    target = ROOT / "prescript.js"
    body = "".join((PARTS / name).read_text(encoding="utf-8") for name in ("prescript.head.js", "copy.js", "site.js"))
    target.write_text(body, encoding="utf-8")


def main() -> int:
    for part in ("site.css", "site.js", "copy.js", "prescript.head.js"):
        if not (PARTS / part).exists():
            print(f"нет части: {PARTS / part}")
            return 1
    rebuild_css()
    rebuild_js()
    print("index.css и prescript.js пересобраны")
    return 0


if __name__ == "__main__":
    sys.exit(main())
