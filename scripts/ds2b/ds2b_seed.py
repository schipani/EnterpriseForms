"""BL-DOCSEC-01 DS-2b browser-acceptance fixtures on the ISOLATED acceptance stack (never a persistent stack).

Everything goes through the real business API (development login, the same path as the browser); nothing writes to a database.
Refuses any base URL whose port is a persistent development endpoint. Usage:
    python scripts/ds2b/ds2b_seed.py export-import [--api http://127.0.0.1:5381]
Prints the E2E_DS2B_* values for the Playwright specs. Synthetic data only.
"""
from __future__ import annotations

import argparse
import hashlib
import importlib.util
import json
import os
import sys
import time
import urllib.parse
import uuid
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
FORBIDDEN_PORTS = {"5280", "8091", "8092", "8095", "5173", "5080"} | {str(p) for p in range(5180, 5193)}
PIN = "493017"  # six digits, passes the PIN rules (not sequential, repeated or date-shaped); synthetic
MINIMAL_PDF = b"%PDF-1.4\n1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj\n2 0 obj<</Type/Pages/Kids[3 0 R]/Count 1>>endobj\n3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]>>endobj\ntrailer<</Root 1 0 R>>\n%%EOF\n"

spec = importlib.util.spec_from_file_location("devstack", REPO / "scripts" / "devstack" / "devstack.py")
ds = importlib.util.module_from_spec(spec)
sys.modules["devstack"] = ds
spec.loader.exec_module(ds)


def guard(url: str) -> None:
    port = urllib.parse.urlparse(url).port
    if str(port) in FORBIDDEN_PORTS:
        raise SystemExit(f"refused: {url} is a persistent development endpoint")


class Client(ds.Api):
    def request(self, method, path, body=None, *args, **kwargs):  # retry while the Authority is gated (AWAITING_ARCHIVE etc.)
        for attempt in range(60):
            try:
                return super().request(method, path, body, *args, **kwargs)
            except ds.ApiError as error:
                if "AUTHORITY_NOT_READY" not in str(error) or attempt == 59:
                    raise
                time.sleep(5)

    def raw(self, method: str, path: str, data: bytes | None, content_type: str, extra: dict | None = None) -> bytes:
        import urllib.request

        request = urllib.request.Request(self.base + path, data=data, method=method)
        request.add_header("Content-Type", content_type)
        request.add_header("X-CSRF-Token", self.csrf)
        request.add_header("Idempotency-Key", "ds2b-" + uuid.uuid4().hex)
        for key, value in (extra or {}).items():
            request.add_header(key, value)
        try:
            with self.opener.open(request, timeout=300) as response:
                return response.read()
        except urllib.error.HTTPError as error:  # type: ignore[attr-defined]
            raise ds.ApiError(error.code, error.read().decode("utf-8", errors="replace")) from None

    def put(self, path: str, body: object, extra: dict | None = None) -> object:
        return self.request("PUT", path, body)


def login(base: str, persona: str) -> Client:
    return Client(base).sign_in(persona)  # type: ignore[return-value]


def wait(check, seconds: int = 120, label: str = "condition"):
    deadline = time.monotonic() + seconds
    while True:
        value = check()
        if value:
            return value
        if time.monotonic() > deadline:
            raise SystemExit(f"timed out waiting for {label}")
        time.sleep(2)


def publish_documents_form(designer: Client, name: str, user_ids: list[str]) -> tuple[str, str, str]:
    created = designer.post("/api/v1/form-definitions/designer", {"formDefinitionName": name, "formDefinitionDescription": "DS-2b acceptance (synthetic)", "formUserUserIds": user_ids, "formUserTeamIds": []})
    form_id = created["summary"]["formDefinitionId"]
    text = designer.post(f"/api/v1/form-definitions/{form_id}/fields", {"fieldKey": "case_title", "fieldDisplayName": "Case title", "fieldDescription": "", "fieldDataType": "String", "options": None, "groupDefinitionId": None})
    files = designer.post(f"/api/v1/form-definitions/{form_id}/fields", {"fieldKey": "case_documents", "fieldDisplayName": "Case documents", "fieldDescription": "", "fieldDataType": "File", "options": None, "groupDefinitionId": None})
    elements = [
        {"kind": "field", "fieldDefinitionId": text["fieldDefinitionId"], "control": "text", "label": "Case title", "required": True, "layout": {"columnSpan": 2, "startOnNewRow": False}, "validation": {}},
        {"kind": "documentCollection", "fieldDefinitionId": files["fieldDefinitionId"], "label": "Case documents", "required": False, "layout": {"columnSpan": 4, "startOnNewRow": True},
         "upload": {"allowMultiple": True, "maxFiles": 20, "maxFileSizeBytes": 50 * 1024 * 1024, "allowedContentTypes": ["application/pdf"]}},
    ]
    detail = designer.get(f"/api/v1/form-definitions/{form_id}")
    revision = int(detail["draft"]["draftRevision"]) if detail.get("draft") else 0
    layout = {"layoutSchemaVersion": 2, "title": name, "sections": [{"sectionKey": "main", "title": "Case", "gridColumns": 4, "elements": elements}]}
    saved = designer.put(f"/api/v1/form-definitions/{form_id}/draft", {"expectedDraftRevision": revision, "layoutJson": json.dumps(layout)})
    designer.post(f"/api/v1/form-definitions/{form_id}/publish", {"expectedDraftRevision": int(saved["draftRevision"]), "expectedCurrentVersionNumber": 0, "changeReason": "DS-2b acceptance (synthetic)"})
    return form_id, text["fieldDefinitionId"], files["fieldDefinitionId"]


def upload_protected(clerk: Client, record_id: str, field_id: str, file_name: str) -> str:
    """Begin (Protected + PIN), one chunk, bind the content digest, complete, wait until Ready, commit; returns the attachment id."""
    session = clerk.post("/api/v1/upload-sessions", {"formRecordId": record_id, "fieldDefinitionId": field_id, "originalFileName": file_name, "contentType": "application/pdf",
                                                      "sizeBytes": len(MINIMAL_PDF), "requestedDocumentSecurityLevel": "Protected", "documentPin": PIN})
    sid = session["uploadSessionId"]
    token = session.get("documentIntentToken")
    clerk.raw("PUT", f"/api/v1/upload-sessions/{sid}/chunks/0", MINIMAL_PDF, "application/octet-stream")
    if token:
        clerk.post(f"/api/v1/upload-sessions/{sid}/content-binding", {"documentIntentToken": token, "contentSha256Hex": hashlib.sha256(MINIMAL_PDF).hexdigest()})
    clerk.post(f"/api/v1/upload-sessions/{sid}/complete", {})
    ready = wait(lambda: (lambda s: s if s["sessionState"] in ("Ready", "Processed", "Failed") else None)(clerk.get(f"/api/v1/upload-sessions/{sid}")), 180, "upload Ready")
    if ready["sessionState"] == "Failed":
        raise SystemExit(f"upload failed: {ready.get('failureReasonCode')}")
    committed = clerk.post(f"/api/v1/upload-sessions/{sid}/commit", {})
    return committed["fileAttachmentId"]


def export_import(base: str) -> dict:
    designer, security, clerk = login(base, "designer"), login(base, "security"), login(base, "clerk")
    users = {u["displayName"].split(" ")[0]: u["userId"] for u in designer.get("/api/v1/users")}
    name = f"DS2b Protected cases {uuid.uuid4().hex[:5]}"
    form_id, title_field, files_field = publish_documents_form(designer, name, [users["Casey"], users["Dana"]])
    security.put(f"/api/v1/form-definitions/{form_id}/record-exporters", {"grantUserIds": [users["Casey"]], "revokeUserIds": [], "useDevelopmentStepUp": True})
    record = clerk.post(f"/api/v1/form-definitions/{form_id}/records", {"values": {"case_title": "DS2b protected case"}, "ownerTeamId": None, "groups": []})["formRecordId"]
    attachment = upload_protected(clerk, record, files_field, "protected.pdf")
    job = clerk.post("/api/v1/exports", {"exportIntent": "AuthorizedProjection", "exportFormat": "JsonArchive", "scopeKind": "Form", "formDefinitionId": form_id, "formRecordIds": None, "documentsIncluded": True,
                                          "relatedRecordsIncluded": False, "selectedFieldDefinitionIds": None, "presentationIanaTimeZoneId": "America/Toronto", "useDevelopmentStepUp": True})
    job_id = job["exportJobId"]

    def advance():
        current = clerk.post(f"/api/v1/exports/{job_id}/advance", {"resumeInThisSession": False, "useDevelopmentStepUp": False})
        return current if current["exportJobState"] in ("Ready", "Failed", "Invalidated") else None

    ready = wait(advance, 300, "export Ready")
    return {"form_id": form_id, "record_id": record, "attachment_id": attachment, "E2E_DS2B_EXPORT_JOB_ID": job_id, "export_state": ready["exportJobState"], "withheld": ready.get("withheldDocumentCount"), "fullFidelity": ready.get("fullFidelity")}


def import_partial(base: str, form_id: str, export_job_id: str) -> dict:
    """Downloads the (partial) export archive and drives a JSON-archive import of it to Validated (mapping saved, dry run done)."""
    security, clerk = login(base, "security"), login(base, "clerk")
    users = {u["displayName"].split(" ")[0]: u["userId"] for u in clerk.get("/api/v1/users")}
    security.put(f"/api/v1/form-definitions/{form_id}/record-importers", {"grantUserIds": [users["Casey"]], "revokeUserIds": [], "useDevelopmentStepUp": True})
    auth = clerk.post(f"/api/v1/exports/{export_job_id}/download-authorizations", {"useDevelopmentStepUp": True})
    archive = clerk.raw("GET", f"/api/v1/exports/{export_job_id}/content?downloadAuthorizationId={auth['exportDownloadAuthorizationId'] if 'exportDownloadAuthorizationId' in auth else auth['downloadAuthorizationId']}", None, "application/json")
    job = clerk.post("/api/v1/imports", {"targetFormDefinitionId": form_id})
    job_id = job["importJobId"]
    clerk.raw("PUT", f"/api/v1/imports/{job_id}/source/chunks/1", archive, "application/octet-stream")
    job = clerk.post(f"/api/v1/imports/{job_id}/source/complete", {"chunkCount": 1, "sourceBytes": len(archive)})
    etag = {"If-Match": f'"{job_id}:{job["importJobRevision"]}"'}
    body = {"columns": [], "excludedSourceKeys": None, "excludeFieldsNotInTargetVersion": False, "presets": {"dateFormat": "yyyy-MM-dd", "numberFormat": "Invariant", "timeZone": "America/Toronto"},
            "ownerSubjectKind": "User", "ownerTeamId": None, "duplicateDetection": False}
    clerk.raw("PUT", f"/api/v1/imports/{job_id}/mapping", json.dumps(body).encode(), "application/json", etag)
    wait(lambda: clerk.post(f"/api/v1/imports/{job_id}/dry-run", {}), 120, "dry run")
    final = clerk.get(f"/api/v1/imports/{job_id}")
    return {"E2E_DS2B_IMPORT_JOB_ID": job_id, "E2E_DS2B_IMPORT_PERSONA": "clerk", "state": final.get("importJobState"), "withheld": final.get("sourceWithheldDocumentCount")}


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("stage", choices=["export-import", "import"])
    parser.add_argument("--form")
    parser.add_argument("--export")
    parser.add_argument("--api", default="http://127.0.0.1:5381")
    args = parser.parse_args()
    guard(args.api)
    if args.stage == "export-import":
        print(json.dumps(export_import(args.api), indent=2))
    elif args.stage == "import":
        print(json.dumps(import_partial(args.api, args.form, args.export), indent=2))


if __name__ == "__main__":
    main()
