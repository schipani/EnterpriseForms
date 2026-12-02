#!/usr/bin/env python3
"""Reference implementation of the organization-catalog/v1 canonical digest (Phase C14b, design section 3.7).

Independent of the C# encoder (src/shared/EnterpriseForms.Integrity/Catalogs/OrganizationCatalogDigestV1.cs); both must agree
byte-for-byte on trust_authority/organization-catalog-v1.test-vectors.json. Input bodies use the wire shape (snake_case keys).

digest = SHA-256(
     UInt16BE(len) || ASCII("EnterpriseForms/OrganizationCatalog/v1")
  || UUID16(organization_id)
  || UInt16BE(len) || ASCII(catalog_type_key)
  || UInt32BE(section_count)
  || for each section of the type, in fixed order:
       UInt16BE(len) || ASCII(section_name) || UInt32BE(row_count)
       || for each row, ascending by its UUID16 sort key (unsigned bytes):
            UInt32BE(column_count) || for each column, ascending by name:
                 UInt16BE(len) || ASCII(column_name) || tag || value )
Tags (row-integrity v1): 0x00 NULL, 0x01 Boolean, 0x02 Int32, 0x07 Uuid, 0x08 Text.
"""
from __future__ import annotations

import hashlib
import struct
import uuid

DOMAIN = "EnterpriseForms/OrganizationCatalog/v1"
MAX_ROWS = 10_000

REFERENCE_TYPES = ["REGION", "COUNTRY", "ADMINISTRATIVE_DIVISION", "TIME_ZONE", "LANGUAGE", "DATE_FORMAT", "NUMBER_FORMAT"]
POLICY_TYPES = REFERENCE_TYPES + ["LIST_OPTION", "FIELD_OPTION"]
ALL_KEYS = POLICY_TYPES + ["ORGANIZATION_DEFAULTS", "LIST_DEPENDENCY", "OPTION_AFFINITY"]
AFFINITY_TARGETS = REFERENCE_TYPES + ["LIST_OPTION"]


class CatalogFormatError(ValueError):
    pass


def sections_of(key: str) -> list[str]:
    if key == "ORGANIZATION_DEFAULTS":
        return ["organization_defaults", "list_configurations"]
    if key == "LIST_DEPENDENCY":
        return ["list_dependencies"]
    if key == "OPTION_AFFINITY":
        return ["option_affinities"]
    if key in POLICY_TYPES:
        return ["option_policies"]
    raise CatalogFormatError("unknown catalog_type_key")


def _uuid(value) -> uuid.UUID:
    if value is None:
        raise CatalogFormatError("uuid required")
    parsed = uuid.UUID(value)
    if parsed.int == 0:
        raise CatalogFormatError("empty uuid")
    return parsed


def _opt_uuid(value):
    return None if value is None else _uuid(value)


def _identifier(value, column: str) -> str:
    if not isinstance(value, str) or not 1 <= len(value) <= 64 or any(not ("!" <= c <= "~") for c in value):
        raise CatalogFormatError(f"{column} must be 1..64 printable ASCII characters")
    return value


def _a16(text: str) -> bytes:
    raw = text.encode("ascii")
    return struct.pack(">H", len(raw)) + raw


def _v_uuid(u: uuid.UUID) -> bytes:
    return b"\x07" + u.bytes


def _v_opt_uuid(u) -> bytes:
    return b"\x00" if u is None else _v_uuid(u)


def _v_bool(b: bool) -> bytes:
    if not isinstance(b, bool):
        raise CatalogFormatError("boolean required")
    return b"\x01" + (b"\x01" if b else b"\x00")


def _v_int32(i: int) -> bytes:
    if not isinstance(i, int) or isinstance(i, bool) or not -(2**31) <= i < 2**31:
        raise CatalogFormatError("int32 required")
    return b"\x02" + struct.pack(">i", i)


def _v_text(t: str) -> bytes:
    raw = t.encode("utf-8")
    return b"\x08" + struct.pack(">I", len(raw)) + raw


def _unique(keys, what: str) -> None:
    seen = set()
    for k in keys:
        if k in seen:
            raise CatalogFormatError(f"duplicate {what}")
        seen.add(k)


def _rows(body: dict, key: str, section: str) -> list[list[tuple[str, bytes]]]:
    reference = key in REFERENCE_TYPES
    field_option = key == "FIELD_OPTION"
    rows: list[tuple[bytes, list[tuple[str, bytes]]]] = []
    if section == "option_policies":
        items = body.get("option_policies") or []
        ids = []
        keys = []
        for p in items:
            oid = _uuid(p.get("catalog_option_id"))
            form = _opt_uuid(p.get("form_definition_id"))
            okey = p.get("catalog_option_key")
            if (field_option and form is None) or (not field_option and form is not None) or (not reference and okey is not None):
                raise CatalogFormatError("option policy row malformed")
            cols = [("catalog_option_id", _v_uuid(oid))]
            if reference:
                cols.append(("catalog_option_key", _v_text(_identifier(okey, "catalog_option_key"))))
                keys.append(okey)
            if field_option:
                cols.append(("form_definition_id", _v_uuid(form)))
            cols.append(("is_option_enabled", _v_bool(p.get("is_option_enabled"))))
            ids.append(oid)
            rows.append((oid.bytes, cols))
        _unique(ids, "catalog_option_id")
        _unique(keys, "catalog_option_key")
    elif section == "option_affinities":
        items = body.get("option_affinities") or []
        ids, pairs = [], []
        for a in items:
            aid = _uuid(a.get("option_geographic_affinity_id"))
            target = a.get("catalog_type_key")
            country = _opt_uuid(a.get("country_id"))
            region = _opt_uuid(a.get("geographic_region_id"))
            if target not in AFFINITY_TARGETS or (country is None) == (region is None):
                raise CatalogFormatError("affinity row malformed")
            oid = _uuid(a.get("catalog_option_id"))
            cols = [
                ("affinity_priority", _v_int32(a.get("affinity_priority"))),
                ("catalog_option_id", _v_uuid(oid)),
                ("catalog_type_key", _v_text(target)),
                ("country_id", _v_opt_uuid(country)),
                ("geographic_region_id", _v_opt_uuid(region)),
                ("option_geographic_affinity_id", _v_uuid(aid)),
            ]
            ids.append(aid)
            pairs.append((target, oid, country, region))
            rows.append((aid.bytes, cols))
        _unique(ids, "option_geographic_affinity_id")
        _unique(pairs, "affinity pair")
    elif section == "list_configurations":
        items = body.get("list_configurations") or []
        ids, lists = [], []
        for c in items:
            cid = _uuid(c.get("organization_list_configuration_id"))
            lid = _uuid(c.get("option_list_id"))
            cols = [
                ("default_option_list_item_id", _v_opt_uuid(_opt_uuid(c.get("default_option_list_item_id")))),
                ("is_list_enabled", _v_bool(c.get("is_list_enabled"))),
                ("option_list_id", _v_uuid(lid)),
                ("organization_list_configuration_id", _v_uuid(cid)),
            ]
            ids.append(cid)
            lists.append(lid)
            rows.append((cid.bytes, cols))
        _unique(ids, "organization_list_configuration_id")
        _unique(lists, "option_list_id")
    elif section == "list_dependencies":
        items = body.get("list_dependencies") or []
        ids, pairs = [], []
        for d in items:
            did = _uuid(d.get("list_option_dependency_id"))
            parent = _uuid(d.get("parent_option_list_item_id"))
            child = _uuid(d.get("child_option_list_item_id"))
            if parent == child:
                raise CatalogFormatError("self dependency")
            cols = [
                ("child_option_list_item_id", _v_uuid(child)),
                ("dependency_sort_order", _v_int32(d.get("dependency_sort_order"))),
                ("list_option_dependency_id", _v_uuid(did)),
                ("parent_option_list_item_id", _v_uuid(parent)),
            ]
            ids.append(did)
            pairs.append((parent, child))
            rows.append((did.bytes, cols))
        _unique(ids, "list_option_dependency_id")
        _unique(pairs, "dependency pair")
    elif section == "organization_defaults":
        d = body.get("organization_defaults")
        if d is not None:
            cols = [
                ("default_country_code", _v_text(_identifier(d.get("default_country_code"), "default_country_code"))),
                ("default_date_format_preset_key", _v_text(_identifier(d.get("default_date_format_preset_key"), "default_date_format_preset_key"))),
                ("default_iana_time_zone_id", _v_text(_identifier(d.get("default_iana_time_zone_id"), "default_iana_time_zone_id"))),
                ("default_language_code", _v_text(_identifier(d.get("default_language_code"), "default_language_code"))),
                ("default_number_format_preset_key", _v_text(_identifier(d.get("default_number_format_preset_key"), "default_number_format_preset_key"))),
                ("default_region_id", _v_opt_uuid(_opt_uuid(d.get("default_region_id")))),
            ]
            rows.append((b"", cols))
    if len(rows) > MAX_ROWS:
        raise CatalogFormatError("too many rows")
    rows.sort(key=lambda r: r[0])
    return [r[1] for r in rows]


SECTION_FIELDS = {
    "option_policies": "option_policies",
    "option_affinities": "option_affinities",
    "list_configurations": "list_configurations",
    "list_dependencies": "list_dependencies",
    "organization_defaults": "organization_defaults",
}


def encode(organization_id: str, body: dict) -> bytes:
    org = _uuid(organization_id)
    key = body.get("catalog_type_key")
    sections = sections_of(key)
    for field in SECTION_FIELDS.values():
        if field in sections:
            continue
        value = body.get(field)
        if value not in (None, []):
            raise CatalogFormatError("a section that does not belong to the type is not empty")
    out = bytearray(_a16(DOMAIN))
    out += org.bytes
    out += _a16(key)
    out += struct.pack(">I", len(sections))
    for section in sections:
        rows = _rows(body, key, section)
        out += _a16(section) + struct.pack(">I", len(rows))
        for cols in rows:
            out += struct.pack(">I", len(cols))
            for name, value in cols:
                out += _a16(name) + value
    return bytes(out)


def digest(organization_id: str, body: dict) -> bytes:
    return hashlib.sha256(encode(organization_id, body)).digest()
