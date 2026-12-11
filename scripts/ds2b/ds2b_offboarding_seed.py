"""BL-DOCSEC-01 DS-2b offboarding fixtures on the ISOLATED security-test stack `enterpriseforms-sectest` (never a persistent stack).

Creates a fresh synthetic organization (operator bootstrap endpoint, the same one the console specs use), a form with a Protected PIN document,
runs a full-tenant governance export, and drives a C17 offboarding case through the supported business API and Platform Console BFF as the
synthetic operators dana and ellis, up to the stage AuthorizeDisposition (access revoked, binding inventory stored, destruction
acknowledgement required). Nothing writes to a database. Refuses any base URL that is not the sectest port set. Prints E2E_DS2B_* values.

    python scripts/ds2b/ds2b_offboarding_seed.py [--api http://127.0.0.1:5180] [--console http://127.0.0.1:5192] [--authority http://127.0.0.1:5190]
"""
from __future__ import annotations

import argparse
import base64
import hashlib
import hmac
import http.cookiejar
import json
import os
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import ds2b_seed as seed  # noqa: E402  (reuses the form/upload helpers; its own stack guard is not used here)

ALLOWED = {"http://127.0.0.1:5180", "http://127.0.0.1:5192", "http://127.0.0.1:5190"}
OPERATOR_KEY = "b3BlcmF0b3ItZGV2LW9ubHktc2hhcmVkLWtleS0wMDAwMDAwMDAwMA=="
USER_KEY = "dGVzdC1pZHAtZGV2LW9ubHktc2lnbmluZy1rZXktMDAwMDAwMDAwMA=="
IDP_ISSUER = "https://test-idp.enterpriseforms.invalid"


def b64u(data: bytes) -> str:
    return base64.urlsafe_b64encode(data).rstrip(b"=").decode()


def jwt(key_b64: str, claims: dict) -> str:
    now = int(time.time())
    header = b64u(json.dumps({"alg": "HS256", "typ": "JWT"}).encode())
    payload = b64u(json.dumps({"iat": now, "nbf": now - 5, "exp": now + 600, **claims}).encode())
    sig = hmac.new(base64.b64decode(key_b64), f"{header}.{payload}".encode(), hashlib.sha256).digest()
    return f"{header}.{payload}.{b64u(sig)}"


def uuid7() -> str:
    raw = bytearray(uuid.uuid4().bytes)
    raw[0:6] = int(time.time() * 1000).to_bytes(6, "big")
    raw[6] = (raw[6] & 0x0F) | 0x70
    raw[8] = (raw[8] & 0x3F) | 0x80
    return str(uuid.UUID(bytes=bytes(raw)))


def call(method: str, url: str, token: str | None = None, body: object | None = None, data: bytes | None = None, ctype: str = "application/json", headers: dict | None = None, opener=None):
    payload = data if data is not None else (json.dumps(body).encode() if body is not None else None)
    request = urllib.request.Request(url, data=payload, method=method)
    request.add_header("Accept", "application/json")
    if payload is not None:
        request.add_header("Content-Type", ctype)
    if token:
        request.add_header("Authorization", f"Bearer {token}")
    if method != "GET":
        request.add_header("Idempotency-Key", uuid.uuid4().hex)
    for key, value in (headers or {}).items():
        request.add_header(key, value)
    try:
        with (opener or urllib.request.build_opener()).open(request, timeout=300) as response:
            raw = response.read()
            return json.loads(raw) if raw and response.headers.get_content_type() == "application/json" else raw
    except urllib.error.HTTPError as error:
        raise seed.ds.ApiError(error.code, error.read().decode("utf-8", errors="replace")) from None


class Business:
    """Bearer-authenticated business API client (the isolated stack's test IdP token), with the get/post/put/raw surface ds2b_seed expects."""

    def __init__(self, base: str, organization_id: str, user: dict):
        self.base, self.organization_id, self.user = base, organization_id, user

    def token(self) -> str:
        return jwt(USER_KEY, {"iss": IDP_ISSUER, "aud": "enterpriseforms", "sub": self.user["subject"], "org": self.organization_id, "authority_user_id": self.user["id"], "name": self.user["name"]})

    def request(self, method, path, body=None, *args, **kwargs):
        for attempt in range(60):
            try:
                return call(method, self.base + path, self.token(), body)
            except seed.ds.ApiError as error:
                if "AUTHORITY_NOT_READY" not in str(error) or attempt == 59:
                    raise
                time.sleep(5)

    def get(self, path):
        return self.request("GET", path)

    def post(self, path, body):
        return self.request("POST", path, body)

    def put(self, path, body, extra=None):
        return self.request("PUT", path, body)

    def raw(self, method, path, data, content_type, extra=None):
        return call(method, self.base + path, self.token(), data=data, ctype=content_type, headers=extra)


class Console:
    """One signed-in Platform Console operator session (cookie jar + CSRF), the way the browser holds it."""

    def __init__(self, base: str, subject: str):
        self.base = base
        request = urllib.request.Request(base + "/console-api/v1/session/development-login", data=json.dumps({"subjectIdentifier": subject}).encode(), method="POST")
        for key, value in {"Content-Type": "application/json", "Origin": base, "Accept": "application/json"}.items():
            request.add_header(key, value)
        with urllib.request.urlopen(request, timeout=60) as response:
            session = json.loads(response.read())
            # The session cookie may be Secure/__Host- prefixed (refused by a cookie jar over http): hold it by hand, as a browser on localhost does.
            self.cookie = "; ".join(c.split(";", 1)[0] for c in response.headers.get_all("Set-Cookie") or [])
        self.csrf = session["csrfToken"]

    def _headers(self, extra: dict | None = None) -> dict:
        return {"Origin": self.base, "Cookie": self.cookie, **(extra or {})}

    def post(self, path: str, body: dict):
        return call("POST", self.base + "/console-api/v1" + path, body=body, headers=self._headers({"X-CSRF-Token": self.csrf}))

    def get(self, path: str):
        return call("GET", self.base + "/console-api/v1" + path, headers=self._headers())

    def approve(self, case_id: str, stage: str, why: str, **inputs) -> dict:
        preview = self.post(f"/offboarding/{case_id}/preview", {"decision": "approve", "stage": stage, **inputs})
        if not preview.get("eligible"):
            raise SystemExit(f"{stage}: not eligible: {preview.get('refusalCode')} {preview.get('refusalDetail')}")
        return self.post(f"/offboarding/{case_id}/approve", {"expectedStatementSha256": preview["statementSha256"], "justification": why, "stage": stage, **inputs})


def create_org(authority: str, api: str, label: str) -> tuple[str, dict[str, dict]]:
    organization_id = uuid7()
    people = {key: {"id": uuid7(), "subject": f"ds2b-off-{key}-{uuid.uuid4().hex[:8]}", "name": f"{key.title()} Offboarding Seed"} for key in ("owner1", "owner2", "designer", "clerk")}
    roles = {"owner1": ["organization_owner", "designer"], "owner2": ["organization_owner"], "designer": ["designer"], "clerk": []}
    operator = jwt(OPERATOR_KEY, {"iss": "authority-operator", "aud": "authorization-authority-operator", "sub": "ds2b-offboarding-seed", "workload_role": "authority-operator", "workload_name": "ds2b-offboarding-seed"})
    call("POST", f"{authority}/internal/v1/operator/organizations", operator, {
        "organization_display_name": f"DS2b offboarding {label} {uuid.uuid4().hex[:5]}",
        "identities": [{"authority_user_id": p["id"], "issuer_uri": IDP_ISSUER, "subject_identifier": p["subject"], "organization_roles": roles[k]} for k, p in people.items()]})
    for _ in range(100):
        gate = call("GET", f"{authority}/internal/v1/operator/organizations/{organization_id}/gate", operator)
        if gate.get("projection_gate_state") == "Ready":
            break
        time.sleep(0.5)
    for person in people.values():
        Business(api, organization_id, person).get("/api/v1/users/me")
    return organization_id, people


def build_case(api: str, authority: str, console: str, label: str) -> dict:
    """Uses the stack's own seeded personas (browser-session sign-in): exports need a browser session, which only personas have. This offboards the
    stack's seeded organization (Northwind, synthetic), so the stack must be recreated before any later run that needs it."""
    designer, owner, security, clerk = (seed.login(api, key) for key in ("designer", "owner", "security", "clerk"))
    users = {u["displayName"].split(" ")[0]: u["userId"] for u in designer.get("/api/v1/users")}
    form_id, _title, files_field = seed.publish_documents_form(designer, f"DS2b offboarding cases {uuid.uuid4().hex[:5]}", [users["Casey"], users["Dana"]])
    record = clerk.post(f"/api/v1/form-definitions/{form_id}/records", {"values": {"case_title": "DS2b offboarding case"}, "ownerTeamId": None, "groups": []})["formRecordId"]
    attachment = seed.upload_protected(clerk, record, files_field, "protected.pdf")
    grant = owner.post("/api/v1/data-governance-grants", {"exportIntent": "FullTenantAuthorized", "grantScopeKind": "Organization", "formDefinitionId": None, "targetOrganizationId": None, "recordHistoryIncluded": False,
                                                           "grantRequestReason": "DS-2b acceptance of a partial full-tenant export (synthetic).", "useDevelopmentStepUp": True})
    grant_id = grant["dataGovernanceGrantId"]
    security.post(f"/api/v1/data-governance-grants/{grant_id}/approve", {"useDevelopmentStepUp": True})
    status = owner.post("/api/v1/organization/offboarding", {"reason": "DS-2b acceptance offboarding (synthetic organization).", "useDevelopmentStepUp": True})
    case_id = status["case"]["caseId"] if "caseId" in status["case"] else status["case"]["organizationOffboardingCaseId"]
    dana, ellis = Console(console, "sectest-console-operator-dana"), Console(console, "sectest-console-operator-ellis")
    why = "Synthetic DS-2b acceptance decision."
    dana.approve(case_id, "Verify", why)
    for stage in ("Approve", "Freeze"):
        dana.approve(case_id, stage, why)
        ellis.approve(case_id, stage, why)
    job = owner.post("/api/v1/exports", {"exportIntent": "FullTenantAuthorized", "exportFormat": "JsonArchive", "scopeKind": "Organization", "formDefinitionId": None, "formRecordIds": None, "documentsIncluded": True,
                                                  "relatedRecordsIncluded": True, "selectedFieldDefinitionIds": None, "presentationIanaTimeZoneId": "America/Toronto", "useDevelopmentStepUp": True,
                                                  "dataGovernanceGrantId": grant_id, "recordHistoryIncluded": False})
    job_id = job["exportJobId"]

    def advance():
        current = owner.post(f"/api/v1/exports/{job_id}/advance", {"resumeInThisSession": False, "useDevelopmentStepUp": False})
        return current if current["exportJobState"] in ("Ready", "Failed", "Invalidated") else None

    ready = seed.wait(advance, 300, "export Ready")
    if ready["exportJobState"] != "Ready":
        raise SystemExit(f"export ended {ready['exportJobState']}: {ready.get('lastErrorCode')}")
    export_inputs = {"exportJobId": job_id, "exportManifestSha256": ready["manifestSha256"]}
    dana.approve(case_id, "Export", why, **export_inputs)
    ellis.approve(case_id, "Export", why, **export_inputs)
    dana.approve(case_id, "EvaluateHolds", why, legalHoldDetermination="NoHoldsKnown", legalHoldReference="DS2B-ACCEPT-001")
    dana.approve(case_id, "Revoke", why)
    ellis.approve(case_id, "Revoke", why)
    detail = dana.get(f"/offboarding/{case_id}")
    inventory = detail.get("openStageInventory") or detail.get("exclusionInventory") or {}
    return {"case_id": case_id, "export_job_id": job_id, "attachment_id": attachment, "record_id": record, "state": detail["case"]["case"]["state"], "nextStage": detail["case"]["nextStage"],
            "fidelity": inventory.get("exportFidelity"), "ackRequired": inventory.get("destructionAcknowledgementRequired"), "withheld": inventory.get("withheldProtectedDocumentCount")}


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--api", default="http://127.0.0.1:5180")
    parser.add_argument("--console", default="http://127.0.0.1:5192")
    parser.add_argument("--authority", default="http://127.0.0.1:5190")
    args = parser.parse_args()
    for url in (args.api, args.console, args.authority):
        if url.rstrip("/") not in ALLOWED:
            raise SystemExit(f"refused: {url} is not the isolated security-test stack")
    print(json.dumps(build_case(args.api, args.authority, args.console, "case"), indent=2))


if __name__ == "__main__":
    main()
