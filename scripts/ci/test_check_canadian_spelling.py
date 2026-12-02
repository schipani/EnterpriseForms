"""Self-tests of the Canadian English spelling check (owner decision C-229).

Run: python -m unittest scripts/ci/test_check_canadian_spelling.py
"""

from __future__ import annotations

import json
import pathlib
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))

import check_canadian_spelling as checker  # noqa: E402  (path set above)


def config(**overrides: object) -> checker.Config:
    raw = {
        "variants": {"catalog": "catalogue", "center": "centre", "behavior": "behaviour", "dialog": "dialogue", "color": "colour"},
        "allowlist": ["prefers-color-scheme", "Entra admin center"],
        "catalogueRoots": ["web"],
        "documents": [],
        "excludedDirectories": ["node_modules", "generated"],
    }
    raw.update(overrides)
    with tempfile.TemporaryDirectory() as folder:
        path = pathlib.Path(folder) / "config.json"
        path.write_text(json.dumps(raw), encoding="utf-8")
        return checker.Config.load(path)


class FindInTextTests(unittest.TestCase):
    def test_reports_whole_words_case_insensitively_with_the_canadian_form(self) -> None:
        found = checker.find_in_text("Open the Upload Center and the field catalog", config())
        self.assertEqual(found, [("Center", "centre"), ("catalog", "catalogue")])

    def test_ignores_longer_words_identifiers_and_placeholders(self) -> None:
        cfg = config()
        self.assertEqual(checker.find_in_text("catalogue, centred, dialogue, behaviours", cfg), [])
        self.assertEqual(checker.find_in_text("formCatalog and catalog_id and dialogTitle", cfg), [])
        self.assertEqual(checker.find_in_text("Edit {catalog} in {center}", cfg), [])

    def test_allowlisted_phrases_and_the_allow_marker_suppress_findings(self) -> None:
        cfg = config()
        self.assertEqual(checker.find_in_text("Uses prefers-color-scheme; see the Entra admin center", cfg), [])
        self.assertEqual(checker.find_in_text("a color here canadian-spelling: allow (quotation)", cfg), [])
        self.assertEqual(checker.find_in_text("a color here", cfg), [("color", "colour")])

    def test_variant_words_must_be_single_lower_case_words(self) -> None:
        with self.assertRaises(ValueError):
            config(variants={"check (payment)": "cheque"})


class CatalogueValueTests(unittest.TestCase):
    SOURCE = (
        'import type { Catalog } from "@enterpriseforms/i18n";\n'
        "/** The catalog of the feature (a comment, never checked). */\n"
        "export const en = {\n"
        '  "feature.catalog.title": "Field catalog",\n'
        '  "feature.dialog": \'Close this dialog\',\n'
        '  "feature.count": { one: "{count} behavior", other: "{count} behaviors" },\n'
        "  // a line comment about the center\n"
        '  "feature.multi":\n'
        '    "Upload Center",\n'
        '  "feature.nbsp": "Catalogue\\u00a0center",\n'
        '  "feature.template": `color ${value} done`,\n'
        '  "feature.allowed": "color", // canadian-spelling: allow (third-party term)\n'
        "} satisfies Catalog;\n"
    )

    def test_extracts_values_only_with_their_lines(self) -> None:
        values = checker.catalogue_values(self.SOURCE)
        self.assertEqual(
            values,
            [
                (4, "Field catalog"),
                (5, "Close this dialog"),
                (6, "{count} behavior"),
                (6, "{count} behaviors"),
                (9, "Upload Center"),
                (10, "Catalogue center"),
                (11, "color   done"),
            ],
        )

    def test_scan_reports_value_findings_but_not_keys_comments_or_imports(self) -> None:
        with tempfile.TemporaryDirectory() as folder:
            root = pathlib.Path(folder)
            catalogue = root / "web" / "feature" / "i18n" / "en.ts"
            catalogue.parent.mkdir(parents=True)
            catalogue.write_text(self.SOURCE, encoding="utf-8")
            # French catalogues, other files and excluded folders are never read.
            (catalogue.parent / "fr.ts").write_text('export const fr = { "a": "catalog" };\n', encoding="utf-8")
            (catalogue.parent / "page.ts").write_text('const a = "catalog";\n', encoding="utf-8")
            ignored = root / "web" / "node_modules" / "pkg" / "en.ts"
            ignored.parent.mkdir(parents=True)
            ignored.write_text('export const en = { "a": "catalog" };\n', encoding="utf-8")
            findings, scanned, missing = checker.scan(root, config())
        self.assertEqual(scanned, 1)
        self.assertEqual(missing, [])
        rendered = [f.render() for f in findings]
        self.assertEqual(
            rendered,
            [
                "web/feature/i18n/en.ts:4: 'catalog' -> catalogue",
                "web/feature/i18n/en.ts:5: 'dialog' -> dialogue",
                "web/feature/i18n/en.ts:6: 'behavior' -> behaviour",
                "web/feature/i18n/en.ts:9: 'Center' -> centre",
                "web/feature/i18n/en.ts:10: 'center' -> centre",
                "web/feature/i18n/en.ts:11: 'color' -> colour",
            ],
        )

    def test_suffixed_catalogue_files_are_included(self) -> None:
        self.assertTrue(checker.is_catalogue_file(pathlib.Path("designer.en.ts")))
        self.assertTrue(checker.is_catalogue_file(pathlib.Path("en.ts")))
        self.assertFalse(checker.is_catalogue_file(pathlib.Path("fr.ts")))
        self.assertFalse(checker.is_catalogue_file(pathlib.Path("token.ts")))


class DocumentTests(unittest.TestCase):
    TEXT = (
        "# Standard\n"
        "Use the word `catalog` only in code.\n"
        "```\n"
        "catalog = 1\n"
        "```\n"
        "<!-- color is fine in a comment -->\n"
        "The Upload Center is wrong here.\n"
        "| English | Avoid | French | Note |\n"
        "|---|---|---|---|\n"
        "| catalogue | catalog | catalogue | *le catalogue des champs* |\n"
        "| colour | color | couleur | the color column is wrong |\n"
        "A French example *la boîte de dialog* stays.\n"
    )

    def test_code_comments_and_marked_french_are_skipped(self) -> None:
        document = checker.Document("doc.md", skip_emphasis=True, table_columns=(0, 3))
        cfg = config()
        findings = [
            (line, word)
            for line, text in checker.document_lines(self.TEXT, document)
            for word, _ in checker.find_in_text(text, cfg)
        ]
        self.assertEqual(findings, [(7, "Center"), (11, "color")])

    def test_without_options_every_prose_column_is_checked(self) -> None:
        cfg = config()
        findings = [
            (line, word)
            for line, text in checker.document_lines(self.TEXT)
            for word, _ in checker.find_in_text(text, cfg)
        ]
        self.assertEqual(findings, [(7, "Center"), (10, "catalog"), (11, "color"), (11, "color"), (12, "dialog")])

    def test_a_configured_document_that_does_not_exist_fails(self) -> None:
        with tempfile.TemporaryDirectory() as folder:
            findings, _, missing = checker.scan(pathlib.Path(folder), config(documents=["docs/missing.md"]))
        self.assertEqual((findings, missing), ([], ["docs/missing.md"]))


class RepositoryTests(unittest.TestCase):
    def test_the_repository_configuration_loads_and_the_repository_passes(self) -> None:
        cfg = checker.Config.load(checker.DEFAULT_CONFIG)
        self.assertIn("catalog", cfg.variants)
        self.assertIn("organisation", cfg.variants)  # British -isation is not Canadian English either
        findings, scanned, missing = checker.scan(checker.REPOSITORY_ROOT, cfg)
        self.assertEqual(missing, [])
        self.assertGreater(scanned, 30)
        self.assertEqual([f.render() for f in findings], [])


if __name__ == "__main__":
    unittest.main()
