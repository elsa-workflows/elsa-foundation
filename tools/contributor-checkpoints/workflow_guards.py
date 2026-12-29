"""Small shared guards for metadata-only contributor checkpoints."""

from __future__ import annotations

from datetime import datetime
import os
import re
import sys


_CHECKPOINT_TAG = re.compile(
    r"contributor-preview-(?P<date>[0-9]{4}-[0-9]{2}-[0-9]{2})\.[1-9][0-9]*"
)
_RELEASE_ACTIONS = {"prereleased", "published"}


def is_metadata_only_checkpoint(action: str, prerelease: str, tag_name: str) -> bool:
    """Accept only the reserved prerelease event/tag pair."""
    match = _CHECKPOINT_TAG.fullmatch(tag_name)
    if action not in _RELEASE_ACTIONS or prerelease != "true" or match is None:
        return False
    try:
        datetime.strptime(match.group("date"), "%Y-%m-%d")
    except ValueError:
        return False
    return True


def main(argv: list[str]) -> int:
    if argv == ["release"]:
        if is_metadata_only_checkpoint(
            os.environ.get("RELEASE_ACTION", ""),
            os.environ.get("RELEASE_PRERELEASE", ""),
            os.environ.get("RELEASE_TAG_NAME", ""),
        ):
            print("::notice title=Metadata-only contributor checkpoint::No packages or images are published by this release event.")
            return 0

        print(
            "::error title=Releases publish nothing yet::Packages from a GitHub Release are not published until "
            "the 4.0 release cut is built (#2085, https://github.com/elsa-workflows/elsa-foundation/issues/2085). "
            "Previews require a manual publish from main."
        )
        return 1

    print("Usage: workflow_guards.py release", file=sys.stderr)
    return 2


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
