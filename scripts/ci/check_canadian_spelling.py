"""Canadian English spelling check for human-readable product text (owner decision C-229).

Scans the string VALUES of every English interface catalogue (files named ``en.ts`` or ``*.en.ts`` under the configured roots)
and the configured user-facing Markdown documents for American spelling variants, and prints ``file:line`` with the suggested
Canadian English form. Exits 1 when anything is found, 0 otherwise. Nothing is ever rewritten: every correction is a human
decision (docs/governance/CANADIAN_LANGUAGE_STANDARD.md).

What is not checked, by design:
- catalogue KEYS, identifiers, import specifiers, comments and ``{placeholder}`` names (technical identifiers never change);
- generated code, dependencies, build output and historical evidence (``excludedDirectories``);
- inline code, fenced code blocks and HTML comments in Markdown documents;
- any finding inside an allowlisted phrase (technical identifiers, brand and third-party names) or on a line carrying the
  marker ``canadian-spelling: allow``.

Configuration: scripts/ci/canadian-spelling.json. Standard library only.

Usage: python scripts/ci/check_canadian_spelling.py [--config PATH] [--root PATH]
"""

from __future__ import annotations

import argparse
import json
import pathlib
import re
import sys
from dataclasses import dataclass

REPOSITORY_ROOT = pathlib.Path(__file__).resolve().parents[2]
DEFAULT_CONFIG = REPOSITORY_ROOT / "scripts" / "ci" / "canadian-spelling.json"
ALLOW_MARKER = "canadian-spelling: allow"
PLACEHOLDER = re.compile(r"\{[^{}]*\}")


@dataclass(frozen=True)
class Finding:
    path: str
    line: int
    word: str
    suggestion: str

    def render(self) -> str:
        return f"{self.path}:{self.line}: '{self.word}' -> {self.suggestion}"


@dataclass(frozen=True)
class Document:
    """A user-facing Markdown document. Bilingual documents mark French so that it is not checked as English:
    ``skipEmphasis`` skips *emphasized* spans (French examples are written in italics) and ``tableColumns`` lists the 0-based
    table columns that hold English (the other columns of a table row, such as the French column, are skipped)."""

    path: str
    skip_emphasis: bool = False
    table_columns: tuple[int, ...] | None = None

    @staticmethod
    def parse(raw: object) -> "Document":
        if isinstance(raw, str):
            return Document(raw)
        if isinstance(raw, dict):
            columns = raw.get("tableColumns")
            return Document(
                path=str(raw["path"]),
                skip_emphasis=bool(raw.get("skipEmphasis", False)),
                table_columns=None if columns is None else tuple(int(c) for c in columns),
            )
        raise ValueError(f"unsupported document entry: {raw!r}")


@dataclass(frozen=True)
class Config:
    variants: dict[str, str]
    allowlist: tuple[str, ...]
    catalogue_roots: tuple[str, ...]
    documents: tuple[Document, ...]
    excluded_directories: frozenset[str]

    @staticmethod
    def load(path: pathlib.Path) -> "Config":
        raw = json.loads(path.read_text(encoding="utf-8"))
        variants = {str(k).lower(): str(v) for k, v in raw["variants"].items()}
        for word in variants:
            if not re.fullmatch(r"[a-z]+", word):
                raise ValueError(f"variant '{word}' must be one lower-case word")
        return Config(
            variants=variants,
            allowlist=tuple(raw.get("allowlist", [])),
            catalogue_roots=tuple(raw.get("catalogueRoots", [])),
            documents=tuple(Document.parse(d) for d in raw.get("documents", [])),
            excluded_directories=frozenset(raw.get("excludedDirectories", [])),
        )

    def pattern(self) -> re.Pattern[str]:
        # Longest first so that "catalogs" is not reported as "catalog" + "s" (word boundaries already prevent it; kept for clarity).
        words = sorted(self.variants, key=len, reverse=True)
        return re.compile(r"(?<![A-Za-z0-9_])(" + "|".join(map(re.escape, words)) + r")(?![A-Za-z0-9_])", re.IGNORECASE)


def _masked_allowlist(text: str, allowlist: tuple[str, ...]) -> str:
    """Blanks every allowlisted phrase (same length, so match positions stay meaningful)."""
    for phrase in allowlist:
        if phrase:
            text = text.replace(phrase, " " * len(phrase))
    return text


def find_in_text(text: str, config: Config, pattern: re.Pattern[str] | None = None) -> list[tuple[str, str]]:
    """Returns (word as written, suggestion) for every variant in a piece of human-readable text."""
    if ALLOW_MARKER in text:
        return []
    pattern = pattern or config.pattern()
    cleaned = _masked_allowlist(PLACEHOLDER.sub(" ", text), config.allowlist)
    return [(m.group(1), config.variants[m.group(1).lower()]) for m in pattern.finditer(cleaned)]


# --- TypeScript catalogue values -------------------------------------------------------------------------------------------------

_ESCAPES = {"n": "\n", "t": "\t", "r": "\r", "\\": "\\", '"': '"', "'": "'", "`": "`"}
_UNICODE_ESCAPE = re.compile(r"\\(?:u([0-9A-Fa-f]{4})|u\{([0-9A-Fa-f]{1,6})\}|x([0-9A-Fa-f]{2}))")


def catalogue_values(source: str) -> list[tuple[int, str]]:
    """Extracts (line, text) of every string literal VALUE in a TypeScript catalogue.

    Comments are skipped; a literal immediately followed by ':' is a key; a literal after ``from`` or ``import`` is a module
    specifier. Template literal substitutions ``${...}`` are dropped. Lines carrying the allow marker are dropped.
    """
    values: list[tuple[int, str]] = []
    allowed_lines = {i + 1 for i, text in enumerate(source.splitlines()) if ALLOW_MARKER in text}
    i, n, line = 0, len(source), 1
    previous_word = ""
    while i < n:
        c = source[i]
        if c == "\n":
            line += 1
            i += 1
            continue
        if source.startswith("//", i):
            end = source.find("\n", i)
            i = n if end < 0 else end
            continue
        if source.startswith("/*", i):
            end = source.find("*/", i + 2)
            end = n if end < 0 else end + 2
            line += source.count("\n", i, end)
            i = end
            continue
        if c in "\"'`":
            start_line = line
            quote = c
            i += 1
            out: list[str] = []
            depth = 0
            while i < n:
                ch = source[i]
                if ch == "\\" and i + 1 < n:
                    escaped = _UNICODE_ESCAPE.match(source, i)
                    if escaped:
                        code = escaped.group(1) or escaped.group(2) or escaped.group(3)
                        out.append(chr(int(code, 16)))
                        i = escaped.end()
                        continue
                    out.append(_ESCAPES.get(source[i + 1], source[i + 1]))
                    i += 2
                    continue
                if ch == "\n":
                    line += 1
                if quote == "`" and source.startswith("${", i):
                    depth = 1
                    i += 2
                    while i < n and depth:
                        if source[i] == "{":
                            depth += 1
                        elif source[i] == "}":
                            depth -= 1
                        elif source[i] == "\n":
                            line += 1
                        i += 1
                    out.append(" ")
                    continue
                if ch == quote:
                    i += 1
                    break
                out.append(ch)
                i += 1
            j = i
            while j < n and source[j] in " \t\r\n":
                j += 1
            is_key = j < n and source[j] == ":"
            is_specifier = previous_word in ("from", "import")
            if not is_key and not is_specifier and start_line not in allowed_lines:
                values.append((start_line, "".join(out)))
            previous_word = ""
            continue
        if c.isalpha() or c == "_" or c == "$":
            j = i
            while j < n and (source[j].isalnum() or source[j] in "_$"):
                j += 1
            previous_word = source[i:j]
            i = j
            continue
        if not c.isspace():
            previous_word = ""
        i += 1
    return values


def is_catalogue_file(path: pathlib.Path) -> bool:
    return path.name == "en.ts" or path.name.endswith(".en.ts")


def catalogue_files(root: pathlib.Path, config: Config) -> list[pathlib.Path]:
    files: list[pathlib.Path] = []
    for relative in config.catalogue_roots:
        base = root / relative
        if not base.is_dir():
            continue
        for path in base.rglob("*.ts"):
            parts = set(path.relative_to(root).parts[:-1])
            if parts & config.excluded_directories:
                continue
            if is_catalogue_file(path):
                files.append(path)
    return sorted(files)


# --- Markdown documents -------------------------------------------------------------------------------------------------------

_INLINE_CODE = re.compile(r"(`+)(?:(?!\1).)+?\1")
_HTML_COMMENT = re.compile(r"<!--.*?-->", re.DOTALL)
_EMPHASIS = re.compile(r"(?<![*\w])\*(?!\s)[^*\n]+?(?<!\s)\*(?![*\w])|(?<![_\w])_(?!\s)[^_\n]+?(?<!\s)_(?![_\w])")
_TABLE_SEPARATOR = re.compile(r"^\s*\|?\s*:?-{3,}")


def _prose(text: str, document: Document) -> str:
    text = _INLINE_CODE.sub(" ", text)
    if document.table_columns is not None and text.lstrip().startswith("|"):
        cells = text.strip().strip("|").split("|")
        text = " | ".join(cell for index, cell in enumerate(cells) if index in document.table_columns)
    if document.skip_emphasis:
        text = _EMPHASIS.sub(" ", text)
    return text


def document_lines(source: str, document: Document | None = None) -> list[tuple[int, str]]:
    """Returns (line, prose) for a Markdown document with code, comments and (optionally) marked French removed."""
    document = document or Document("")
    source =_HTML_COMMENT.sub(lambda m: "\n" * m.group(0).count("\n"), source)
    result: list[tuple[int, str]] = []
    fence: str | None = None
    for number, text in enumerate(source.splitlines(), start=1):
        stripped = text.lstrip()
        if fence is not None:
            if stripped.startswith(fence):
                fence = None
            continue
        if stripped.startswith("```") or stripped.startswith("~~~"):
            fence = stripped[:3]
            continue
        if _TABLE_SEPARATOR.match(text):
            continue
        result.append((number, _prose(text, document)))
    return result


# --- Driver -------------------------------------------------------------------------------------------------------------------


def scan(root: pathlib.Path, config: Config) -> tuple[list[Finding], int, list[str]]:
    """Returns (findings, number of files scanned, configured documents that do not exist)."""
    pattern = config.pattern()
    findings: list[Finding] = []
    scanned = 0
    for path in catalogue_files(root, config):
        scanned += 1
        relative = path.relative_to(root).as_posix()
        for line, text in catalogue_values(path.read_text(encoding="utf-8")):
            for word, suggestion in find_in_text(text, config, pattern):
                findings.append(Finding(relative, line, word, suggestion))
    missing: list[str] = []
    for document in config.documents:
        relative = document.path
        path = root / relative
        if not path.is_file():
            missing.append(relative)
            continue
        scanned += 1
        for line, text in document_lines(path.read_text(encoding="utf-8"), document):
            for word, suggestion in find_in_text(text, config, pattern):
                findings.append(Finding(relative, line, word, suggestion))
    return findings, scanned, missing


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--config", type=pathlib.Path, default=DEFAULT_CONFIG)
    parser.add_argument("--root", type=pathlib.Path, default=REPOSITORY_ROOT)
    args = parser.parse_args(argv)
    config = Config.load(args.config)
    findings, scanned, missing = scan(args.root.resolve(), config)
    for relative in missing:
        print(f"{relative}: configured document does not exist", file=sys.stderr)
    for finding in findings:
        print(finding.render())
    if findings or missing:
        print(
            f"Canadian spelling check FAILED: {len(findings)} finding(s), {len(missing)} missing document(s) in {scanned} file(s). "
            "See docs/governance/CANADIAN_LANGUAGE_STANDARD.md (C-229).",
            file=sys.stderr,
        )
        return 1
    print(f"Canadian spelling check passed: {scanned} file(s), {len(config.variants)} variants.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
