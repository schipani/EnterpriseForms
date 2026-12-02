#!/usr/bin/env python3
"""Python reference implementation of `reference-catalog/v1` (C14b, WP-0 §3.1; docs/dynamic-forms/reference-catalog-format.md).

A table digest is SHA-256 over:

    UInt16BE(len) || ASCII("EnterpriseForms/ReferenceCatalog/v1")
    || UInt16BE(len) || ASCII(table_name)
    || UInt32BE(row_count)
    || for each row, ordered by the 16 big-endian bytes of its primary key:
         UUID16(primary_key) || UInt32BE(column_count)
         || for each designated column, ordinal by column name:
              UInt16BE(len) || ASCII(column_name) || tag || value

Tags follow row-integrity v1: 0x00 NULL, 0x01 Boolean (1 byte), 0x02 Int32 (4 bytes), 0x03 Int64 (8 bytes), 0x07 Uuid (16 bytes),
0x08 Text (UInt32BE(byte_len) || UTF-8). Text must already be NFC: a non-NFC text is refused, never normalized (G21 §4.3.2).
The combined digest is SHA-256 over ASCII("EnterpriseForms/ReferenceCatalog/v1/combined") || UInt32BE(n) || for each table in ordinal
name order: UInt16BE(len) || ASCII(table_name) || 32 digest bytes.
"""
from __future__ import annotations

import hashlib
import struct
import unicodedata
import uuid

DOMAIN = "EnterpriseForms/ReferenceCatalog/v1"
COMBINED_DOMAIN = "EnterpriseForms/ReferenceCatalog/v1/combined"

NULL, BOOLEAN, INT32, INT64, UUID, TEXT = 0x00, 0x01, 0x02, 0x03, 0x07, 0x08


class FormatError(ValueError):
    pass


def _ascii(value: str) -> bytes:
    data = value.encode("ascii")
    if not data or len(data) > 0xFFFF:
        raise FormatError("identifier length")
    return struct.pack(">H", len(data)) + data


def encode_value(kind: str, value) -> bytes:
    """kind is one of bool, int32, int64, uuid, text; value None encodes NULL."""
    if value is None:
        return bytes([NULL])
    if kind == "bool":
        if not isinstance(value, bool):
            raise FormatError("boolean expected")
        return bytes([BOOLEAN, 1 if value else 0])
    if kind == "int32":
        if isinstance(value, bool) or not isinstance(value, int) or not -(2**31) <= value < 2**31:
            raise FormatError("int32 expected")
        return bytes([INT32]) + struct.pack(">i", value)
    if kind == "int64":
        if isinstance(value, bool) or not isinstance(value, int) or not -(2**63) <= value < 2**63:
            raise FormatError("int64 expected")
        return bytes([INT64]) + struct.pack(">q", value)
    if kind == "uuid":
        return bytes([UUID]) + uuid.UUID(str(value)).bytes
    if kind == "text":
        if not isinstance(value, str):
            raise FormatError("text expected")
        if unicodedata.normalize("NFC", value) != value:
            raise FormatError("text is not NFC")
        try:
            data = value.encode("utf-8", "strict")
        except UnicodeEncodeError as exc:  # unpaired surrogates
            raise FormatError("invalid unicode") from exc
        return bytes([TEXT]) + struct.pack(">I", len(data)) + data
    raise FormatError("unknown kind " + kind)


def table_digest(table_name: str, rows: list[dict]) -> bytes:
    """rows: [{"pk": uuid-string, "columns": {name: (kind, value)}}]"""
    return hashlib.sha256(table_bytes(table_name, rows)).digest()


def table_bytes(table_name: str, rows: list[dict]) -> bytes:
    """The canonical bytes hashed by table_digest."""
    out = bytearray(_ascii(DOMAIN) + _ascii(table_name) + struct.pack(">I", len(rows)))
    ordered = sorted(rows, key=lambda r: uuid.UUID(str(r["pk"])).bytes)
    seen = set()
    for row in ordered:
        pk = uuid.UUID(str(row["pk"])).bytes
        if pk in seen:
            raise FormatError("duplicate primary key")
        seen.add(pk)
        columns = row["columns"]
        out += pk + struct.pack(">I", len(columns))
        for name in sorted(columns):
            kind, value = columns[name]
            out += _ascii(name) + encode_value(kind, value)
    return bytes(out)


def combined_digest(digests: dict[str, bytes]) -> bytes:
    out = bytearray(COMBINED_DOMAIN.encode("ascii") + struct.pack(">I", len(digests)))
    for name in sorted(digests):
        if len(digests[name]) != 32:
            raise FormatError("digest length")
        out += _ascii(name) + digests[name]
    return hashlib.sha256(bytes(out)).digest()
