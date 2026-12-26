"""Select one version section from cumulative release notes."""
from pathlib import Path
import re


def select_section(body: str, tag: str) -> str:
    version = tag.strip().lstrip("vV")
    if not version:
        return body.strip()
    pattern = re.compile(
        rf"(?ms)^##[ \t]+{re.escape(version)}[ \t]*\r?\n(.*?)(?=^##[ \t]+|\Z)"
    )
    match = pattern.search(body)
    return match.group(1).strip() if match else body.strip()


def select_file(source: str, destination: str, tag: str) -> None:
    selected = select_section(Path(source).read_text(encoding="utf-8"), tag)
    Path(destination).write_text(selected + "\n", encoding="utf-8")


if __name__ == "__main__":
    import sys

    if len(sys.argv) != 4:
        raise SystemExit("usage: release_notes.py VERSION SOURCE DESTINATION")
    select_file(sys.argv[2], sys.argv[3], sys.argv[1])
