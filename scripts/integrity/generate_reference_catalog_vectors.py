#!/usr/bin/env python3
"""Generate (or --check) trust_authority/reference-catalog-v1.test-vectors.json: cross-language conformance vectors of
`reference-catalog/v1` (C14b, WP-0 §3.1). The C# test ReferenceCatalogVectorTests recomputes every case with the C# encoder.

Each positive case lists the table name and rows (primary key and typed columns, given in submission order) and the expected canonical
bytes and SHA-256 digest; each negative case names the expected refusal. Usage: python -I generate_reference_catalog_vectors.py [--check]
"""
from __future__ import annotations

import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import reference_catalog_v1 as rc  # noqa: E402

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "trust_authority" / "reference-catalog-v1.test-vectors.json"

A = "01a2340d-0c00-7000-8000-000000000001"
B = "01a2340d-0c00-7000-8000-000000000002"
C = "01a2340d-0c00-7fff-bfff-ffffffffffff"


def row(pk, **columns):
    return {"pk": pk, "columns": {name: {"kind": kind, "value": value} for name, (kind, value) in columns.items()}}


POSITIVE = [
    ("RCV1-EMPTY-TABLE", "Empty table: domain, table name and a zero row count only.", "countries", []),
    ("RCV1-ALL-TYPES", "One row with every value kind, NULL distinct from the empty text.", "date_format_presets", [
        row(A, flag_true=("bool", True), flag_false=("bool", False), small_number=("int32", -7), large_number=("int64", 9007199254740993),
            reference_id=("uuid", C), empty_text=("text", ""), null_text=("text", None), null_number=("int32", None)),
    ]),
    ("RCV1-PRIMARY-KEY-ORDER", "Rows submitted in reverse primary-key order; output is ordered by UUID16.", "countries", [
        row(C, country_code=("text", "US"), display_sort_order=("int32", 2)),
        row(B, country_code=("text", "MX"), display_sort_order=("int32", 3)),
        row(A, country_code=("text", "CA"), display_sort_order=("int32", 1)),
    ]),
    ("RCV1-COLUMN-ORDER", "Columns submitted out of order; output orders them by ordinal name.", "countries", [
        row(A, top_level_choice_sort_order=("int32", 1), country_code=("text", "CA"), display_sort_order=("int32", 1), geographic_region_id=("uuid", B),
            is_country_active=("bool", True)),
    ]),
    ("RCV1-MULTILINGUAL-NAMES", "NFC names in French (accents), Arabic, Devanagari (virama) and Han.", "reference_catalog_names", [
        row(A, language_code=("text", "fr"), localized_display_name=("text", "Terre-Neuve-et-Labrador")),
        row(B, language_code=("text", "fr"), localized_display_name=("text", "Québec")),
        row(C, language_code=("text", "ar"), localized_display_name=("text", "العربية")),
        row("01a2340d-0c00-7000-8000-000000000003", language_code=("text", "hi"), localized_display_name=("text", "हिन्दी")),
        row("01a2340d-0c00-7000-8000-000000000004", language_code=("text", "zh-Hans"), localized_display_name=("text", "简体中文")),
    ]),
]

NEGATIVE = [
    ("RCV1-REFUSE-NON-NFC", "A decomposed text is refused, never normalized.", "reference_catalog_names",
     [row(A, localized_display_name=("text", "Québec"))], "TEXT_NOT_NFC"),
    ("RCV1-REFUSE-DUPLICATE-KEY", "Two rows with the same primary key.", "countries",
     [row(A, country_code=("text", "CA")), row(A, country_code=("text", "US"))], "DUPLICATE_PRIMARY_KEY"),
    ("RCV1-REFUSE-INT32-RANGE", "An Int32 value out of range.", "countries", [row(A, display_sort_order=("int32", 2**31))], "VALUE_OUT_OF_RANGE"),
]


def to_rc(rows):
    return [{"pk": r["pk"], "columns": {k: (v["kind"], v["value"]) for k, v in r["columns"].items()}} for r in rows]


def build():
    cases = []
    for case_id, description, table, rows in POSITIVE:
        data = rc.table_bytes(table, to_rc(rows))
        cases.append({"caseId": case_id, "description": description, "tableName": table, "rows": rows,
                      "expected": {"canonicalBytesHex": data.hex(), "digestHex": rc.table_digest(table, to_rc(rows)).hex()}})
    negatives = []
    for case_id, description, table, rows, code in NEGATIVE:
        try:
            rc.table_digest(table, to_rc(rows))
        except rc.FormatError:
            negatives.append({"caseId": case_id, "description": description, "tableName": table, "rows": rows, "expectedRefusal": code})
            continue
        raise SystemExit(case_id + " was not refused")
    digests = {c["tableName"] + "#" + c["caseId"]: bytes.fromhex(c["expected"]["digestHex"]) for c in cases}
    combined = {"tableDigestsHex": {k: v.hex() for k, v in sorted(digests.items())}, "expectedCombinedDigestHex": rc.combined_digest(digests).hex()}
    return {
        "scheme": "reference-catalog/v1",
        "domain": rc.DOMAIN,
        "format": "docs/dynamic-forms/reference-catalog-format.md",
        "valueKinds": {"bool": "0x01 Boolean", "int32": "0x02 Int32", "int64": "0x03 Int64", "uuid": "0x07 Uuid", "text": "0x08 Text", "null": "0x00 (value null)"},
        "cases": cases,
        "negativeCases": negatives,
        "combined": combined,
    }


def main():
    text = json.dumps(build(), indent=2, ensure_ascii=True) + "\n"
    if "--check" in sys.argv[1:]:
        if not OUT.exists() or OUT.read_text(encoding="utf-8") != text:
            print("reference-catalog-v1 vectors differ from the Python reference", file=sys.stderr)
            return 1
        print("reference-catalog-v1 vectors match the Python reference")
        return 0
    OUT.write_text(text, encoding="utf-8", newline="\n")
    print("wrote", OUT)
    return 0


if __name__ == "__main__":
    sys.exit(main())
