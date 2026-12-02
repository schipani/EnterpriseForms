#!/usr/bin/env python3
"""Recomputes trust_authority/organization-catalog-v1.test-vectors.json with the Python reference and compares.

Exit code 0 only when every positive case matches byte-for-byte and every negative case is refused. The C# test
(OrganizationCatalogV1VectorTests) checks the C# encoder against the same JSON (two independent implementations).
"""
from __future__ import annotations

import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import organization_catalog_v1 as oc  # noqa: E402

ROOT = Path(__file__).resolve().parents[2]
doc = json.loads((ROOT / "trust_authority" / "organization-catalog-v1.test-vectors.json").read_text(encoding="utf-8"))
failures: list[str] = []
if doc.get("scheme") != "organization-catalog/v1":
    failures.append("scheme")
for case in doc["cases"]:
    encoded = oc.encode(case["organizationId"], case["body"])
    if encoded.hex() != case["expected"]["canonicalBytesHex"]:
        failures.append(f"{case['caseId']}: canonical bytes")
    if oc.digest(case["organizationId"], case["body"]).hex() != case["expected"]["digestHex"]:
        failures.append(f"{case['caseId']}: digest")
for case in doc["negativeCases"]:
    try:
        oc.encode(case["organizationId"], case["body"])
        failures.append(f"{case['caseId']}: not refused")
    except oc.CatalogFormatError:
        pass
by_id = {c["caseId"]: c["expected"]["digestHex"] for c in doc["cases"]}
if by_id["OCV1-TIME-ZONE-POLICIES-UNSORTED-INPUT"] != by_id["OCV1-TIME-ZONE-POLICIES-SORTED-INPUT"]:
    failures.append("input order must not change the digest")
if by_id["OCV1-EMPTY-TIME-ZONE"] == by_id["OCV1-EMPTY-TIME-ZONE-OTHER-ORGANIZATION"]:
    failures.append("the organization must be bound into the digest")
if failures:
    print("organization-catalog/v1 vectors: FAILED")
    for f in failures:
        print("  " + f)
    sys.exit(1)
print(f"organization-catalog/v1 vectors: {len(doc['cases'])} cases and {len(doc['negativeCases'])} negative cases OK")
