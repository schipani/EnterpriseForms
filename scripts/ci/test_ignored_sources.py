"""Fails when a source file under src/ or tests/ is git-ignored (C12 review finding 1).

A source file whose path matches an ignore pattern (for example ``artifacts/`` under
``core.ignorecase``) silently never reaches a commit, so CI builds a different tree from the
developer's. This check lists ignored, untracked files and refuses any C#/TypeScript source
outside build-output and dependency folders.
"""

from __future__ import annotations

import pathlib
import subprocess
import unittest

REPOSITORY_ROOT = pathlib.Path(__file__).resolve().parents[2]
SOURCE_SUFFIXES = (".cs", ".ts", ".tsx")
SOURCE_ROOTS = ("src/", "tests/")
EXCLUDED_SEGMENTS = {"bin", "obj", "dist", "node_modules"}


def ignored_source_files(paths: list[str]) -> list[str]:
    """Returns the ignored paths that are sources and must therefore be tracked."""
    offending = []
    for raw in paths:
        path = raw.strip().replace("\\", "/")
        if not path or not path.startswith(SOURCE_ROOTS):
            continue
        if not path.lower().endswith(SOURCE_SUFFIXES):
            continue
        if EXCLUDED_SEGMENTS.intersection(path.split("/")[:-1]):
            continue
        offending.append(path)
    return sorted(offending)


def list_ignored_untracked() -> list[str]:
    completed = subprocess.run(
        ["git", "ls-files", "--others", "--ignored", "--exclude-standard", "--", "src", "tests"],
        cwd=REPOSITORY_ROOT,
        check=True,
        capture_output=True,
        text=True,
    )
    return completed.stdout.splitlines()


class IgnoredSourceFileTests(unittest.TestCase):
    def test_no_source_file_is_git_ignored(self) -> None:
        offending = ignored_source_files(list_ignored_untracked())
        self.assertEqual(
            [],
            offending,
            "These source files are git-ignored and would never be committed; rename the folder "
            "rather than editing .gitignore: " + ", ".join(offending),
        )

    def test_filter_detects_ignored_sources_and_skips_build_output(self) -> None:
        sample = [
            "src/backend/App/Features/Exports/Artifacts/StoredZipWriter.cs",
            "tests/features/Api.Tests/Artifacts/Helper.cs",
            "src/frontend/apps/web/src/artifacts/view.tsx",
            "src/frontend/packages/x/src/artifacts/a.ts",
            "src/backend/App/bin/Release/Generated.cs",
            "src/backend/App/obj/Debug/AssemblyInfo.cs",
            "src/frontend/node_modules/pkg/index.ts",
            "src/frontend/apps/web/dist/assets/index.ts",
            "artifacts/test-results/result.cs",
            "src/backend/App/notes.md",
        ]
        self.assertEqual(
            [
                "src/backend/App/Features/Exports/Artifacts/StoredZipWriter.cs",
                "src/frontend/apps/web/src/artifacts/view.tsx",
                "src/frontend/packages/x/src/artifacts/a.ts",
                "tests/features/Api.Tests/Artifacts/Helper.cs",
            ],
            ignored_source_files(sample),
        )


if __name__ == "__main__":
    unittest.main()
