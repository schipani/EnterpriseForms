#!/usr/bin/env python3
"""Persistent development stack operator tool (Phase C6, decision C-47). DEVELOPMENT ONLY.

Runs the local trust-separated stack (infrastructure/docker/compose.yaml + compose.dev-persistent.yaml) under its own
Compose project with a persistent, sealed-at-rest Vault. Secrets (Vault unseal key and root token, the Authority's Vault
token, the per-environment business KEK) live in a custody file OUTSIDE the repository; nothing secret is printed,
passed on a command line or written into the working tree.

    python scripts/devstack/devstack.py init                 # first time only: build, initialize Vault, seed
    python scripts/devstack/devstack.py up                   # start (unseals Vault) -- after any restart or reboot
    python scripts/devstack/devstack.py unseal               # unseal only (e.g. after `docker restart` of vault)
    python scripts/devstack/devstack.py status
    python scripts/devstack/devstack.py stop                 # stop containers; volumes are kept
    python scripts/devstack/devstack.py rebuild [authority api worker web platform-console platform-console-web]  # new application images; Vault and data untouched
    python scripts/devstack/devstack.py backup               # consistent cold backup of every volume of the project
    python scripts/devstack/devstack.py restore-test DIR     # restore a backup into a DISPOSABLE project and verify it
    python scripts/devstack/devstack.py verify-persistence   # restart/kill/stop-start proofs against the live stack
    python scripts/devstack/devstack.py verify-workflow      # M1 lifecycle and restriction checks through the API
    python scripts/devstack/devstack.py prepare-acceptance   # synthetic Draft records for the owner's browser review
    python scripts/devstack/devstack.py security-admin status            # DR-C7-3: members and Security Administrators
    python scripts/devstack/devstack.py membership list                  # C8 M2: owner membership requests (AC-7.4)
    python scripts/devstack/devstack.py membership approve --request-id ID --justification "..."            # dry run
    python scripts/devstack/devstack.py membership approve --request-id ID --justification "..." --execute  # confirm
    python scripts/devstack/devstack.py security-admin enable-approvals  # DR-C7-3: synthetic approver keys (once)
    python scripts/devstack/devstack.py security-admin appoint --persona owner --justification "..."            # dry run
    python scripts/devstack/devstack.py security-admin appoint --persona owner --justification "..." --execute  # confirm
    python scripts/devstack/devstack.py protection-verifier status|enable  # Phase C7 M4: verifier credential (no data changes)
    python scripts/devstack/devstack.py platform-console init [--execute]  # C8 M2 Stage 3: backup, migrate, keys, operators, console
    python scripts/devstack/devstack.py platform-console status             # platform operators, journal and console health
    python scripts/devstack/devstack.py owner-recovery init|status          # C8 owner recovery (C-105): backup, migrate, rebuild; no case opened

See docs/infrastructure/DEV_ENVIRONMENT_PERSISTENT_VAULT.md. Production signing uses Azure Managed HSM; nothing here is a
production control or Level 2 evidence.
"""
from __future__ import annotations

import argparse
import base64
import datetime as dt
import hashlib
import http.cookiejar
import json
import os
import re
import secrets
import subprocess
import sys
import tarfile
import tempfile
import time
import urllib.error
import urllib.request
import uuid
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
DOCKER_DIR = REPO / "infrastructure" / "docker"
DEFAULT_PROJECT = "enterpriseforms-dev"
RESTORE_SUFFIX = "-restoretest"
VAULT_IMAGE = "hashicorp/vault:1.20.4"  # also used as the busybox tar helper (already present locally)
KEY_PURPOSE = "row-integrity-v1"
PROBE_KEY = "devstack-persistence-probe"  # separate non-organization transit key; never used to sign records
PROBE_INPUT_B64 = base64.b64encode(b"enterpriseforms-dev vault persistence probe v1").decode()

# Projects this tool must never operate on: the retired development project (in-memory Vault, keys lost 2026-10-22) and
# the disposable security-test stack, which the test harness owns.
PROTECTED_PROJECTS = {"enterpriseforms", "enterpriseforms-sectest"}
# Organizations of the retired project. A new environment must never provision a signing key under their identities.
RETIRED_ORGANIZATION_IDS = {"01a1579b-a25b-7eaa-bf8e-62f0461624a0"}

PERSONAS = ("owner", "designer", "clerk", "reader")
# Long-running services; `up --wait` would treat the one-shot dev-seed exiting 0 as a failure, so it is run separately.
LONG_RUNNING = ("business-db", "authority-db", "spicedb-db", "spicedb", "vault", "archive-store", "azurite", "clamav", "authority", "api", "worker", "web")


class DevStackError(Exception):
    pass


# --------------------------------------------------------------------------------------------------------------------
# Custody (secrets) and state (non-secret) files, outside the repository
# --------------------------------------------------------------------------------------------------------------------

def custody_root() -> Path:
    return Path(os.environ.get("DEVSTACK_CUSTODY_ROOT") or Path.home() / ".enterpriseforms" / "dev-vault")


def custody_dir(project: str) -> Path:
    return custody_root() / project


def restrict(path: Path, directory: bool) -> None:
    """Owner-only access: NTFS ACL without inheritance on Windows, 0700/0600 elsewhere."""
    if os.name == "nt":
        grant = f"{os.environ.get('USERNAME', '')}:{'(OI)(CI)F' if directory else 'F'}"
        subprocess.run(["icacls", str(path), "/inheritance:r", "/grant:r", grant], check=True, capture_output=True)
    else:
        os.chmod(path, 0o700 if directory else 0o600)


def write_private_json(path: Path, data: dict) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    restrict(path.parent, directory=True)
    temporary = path.with_suffix(".tmp")
    temporary.write_text(json.dumps(data, indent=2), encoding="utf-8")
    restrict(temporary, directory=False)
    os.replace(temporary, path)


def load_custody(project: str) -> dict:
    path = custody_dir(project) / "custody.json"
    if not path.exists():
        raise DevStackError(f"no custody file for '{project}' at {path}; run `devstack.py init` first (or restore the custody file from your secure copy)")
    return json.loads(path.read_text(encoding="utf-8"))


APPROVERS_FILE = "operator-approvers.json"  # DR-C7-3; separate from custody.json so that file is never rewritten for this


def load_approvers(project: str) -> list[dict]:
    path = custody_dir(project) / APPROVERS_FILE
    return json.loads(path.read_text(encoding="utf-8"))["approvers"] if path.exists() else []


VERIFIER_FILE = "protection-verifier.json"  # Phase C7 M4 (OD-1); separate custody file, never part of custody.json


def load_verifier(project: str) -> dict | None:
    path = custody_dir(project) / VERIFIER_FILE
    return json.loads(path.read_text(encoding="utf-8")) if path.exists() else None


def load_state(project: str) -> dict:
    path = custody_dir(project) / "state.json"
    return json.loads(path.read_text(encoding="utf-8")) if path.exists() else {}


def save_state(project: str, state: dict) -> None:
    write_private_json(custody_dir(project) / "state.json", state)


# --------------------------------------------------------------------------------------------------------------------
# Docker / Compose
# --------------------------------------------------------------------------------------------------------------------

def run(command: list[str], *, cwd: Path | None = None, env: dict | None = None, input_text: str | None = None,
        check: bool = True, timeout: int | None = None) -> subprocess.CompletedProcess:
    # Binary stdin: text mode on Windows would translate "\n" to "\r\n" and corrupt a token read with `read -r`.
    raw = subprocess.run(command, cwd=cwd, env=env, input=input_text.encode("utf-8") if input_text is not None else None,
                         capture_output=True, timeout=timeout)
    result = subprocess.CompletedProcess(raw.args, raw.returncode, raw.stdout.decode("utf-8", errors="replace"), raw.stderr.decode("utf-8", errors="replace"))
    if check and result.returncode != 0:
        # stdin is never echoed; stdout/stderr of docker/vault carry no secrets for the commands used here.
        raise DevStackError(f"command failed ({result.returncode}): {' '.join(command[:8])} ...\n{result.stderr.strip()[-2000:]}")
    return result


class Stack:
    """One Compose project of the persistent development stack."""

    def __init__(self, project: str, custody: dict | None, overrides: dict | None = None):
        if project in PROTECTED_PROJECTS:
            raise DevStackError(f"refusing to operate on protected project '{project}'")
        if not (DOCKER_DIR / ".env").exists():
            raise DevStackError("infrastructure/docker/.env is missing; copy env.example to .env (synthetic values)")
        self.project = project
        self.custody = custody or {}
        self.overrides = overrides or {}

    def env(self) -> dict:
        env = dict(os.environ)
        env["DEVSTACK_PROJECT"] = self.project
        env["DEVSTACK_VAULT_AUTHORITY_TOKEN"] = self.custody.get("authority_vault_token") or "pending-initialization"
        env["DEVSTACK_LOCAL_DEV_KEK_BASE64"] = self.custody.get("local_dev_kek_base64") or "pending-initialization"
        # DR-C7-3: only the public halves of the synthetic approver keys, and only once enable-approvals created them.
        approvers = load_approvers(self.project)
        env["DEVSTACK_OPERATOR_APPROVAL_MODE"] = "SyntheticDevelopment" if approvers else "Unavailable"
        for index, approver in enumerate(approvers[:2], start=1):
            env[f"DEVSTACK_OPERATOR_APPROVER_{index}_ID"] = approver["approver_id"]
            env[f"DEVSTACK_OPERATOR_APPROVER_{index}_PUBLIC_KEY"] = approver["public_key_spki_base64"]
        # Phase C7 M4: the field-protection verifier credential (Authority + Worker only), once `protection-verifier enable` created it.
        verifier = load_verifier(self.project)
        if verifier:
            env["DEVSTACK_PROTECTION_VERIFIER_ISSUER"] = verifier["issuer"]
            env["DEVSTACK_PROTECTION_VERIFIER_AUDIENCE"] = verifier["audience"]
            env["DEVSTACK_PROTECTION_VERIFIER_KEY"] = verifier["shared_key_base64"]
        # C8 M2 Stage 3: the platform plane and the Platform Console, once `platform-console init` created their custody file.
        env.update(console_env(self.project))
        # C8 onboarding (C-104): the approved owner issuer, once `onboarding init` created the custody file.
        env.update(onboarding_env(self.project))
        env.update(self.overrides)
        return env

    def long_running(self) -> list[str]:
        """LONG_RUNNING plus the Platform Console when it has been initialized for this project."""
        return [*LONG_RUNNING, "platform-console", "platform-console-web"] if load_console(self.project) else list(LONG_RUNNING)

    def compose(self, *args: str, input_text: str | None = None, check: bool = True, timeout: int | None = 900) -> subprocess.CompletedProcess:
        command = ["docker", "compose", "-p", self.project, "-f", "compose.yaml", "-f", "compose.dev-persistent.yaml", "--env-file", ".env", *args]
        return run(command, cwd=DOCKER_DIR, env=self.env(), input_text=input_text, check=check, timeout=timeout)

    def volumes(self) -> list[str]:
        out = run(["docker", "volume", "ls", "-q", "--filter", f"label=com.docker.compose.project={self.project}"]).stdout
        return sorted(v for v in out.split() if v)

    def env_file_value(self, key: str) -> str:
        for line in (DOCKER_DIR / ".env").read_text(encoding="utf-8").splitlines():
            if line.startswith(key + "="):
                return line.split("=", 1)[1].strip()
        raise DevStackError(f"{key} not set in .env")

    def api_base(self) -> str:
        return f"http://127.0.0.1:{self.overrides.get('DEVSTACK_API_PORT', '5280')}"

    def web_base(self) -> str:
        return f"http://127.0.0.1:{self.overrides.get('DEVSTACK_WEB_PORT', '8091')}"

    # ---- Vault -------------------------------------------------------------------------------------------------------

    def vault(self, script: str, token: str | None = None, check: bool = True) -> subprocess.CompletedProcess:
        """Runs a shell script in the vault container. A token travels only on stdin, never in argv or the environment."""
        if token is not None:
            script = "IFS= read -r VAULT_TOKEN; export VAULT_TOKEN; " + script
        return self.compose("exec", "-T", "vault", "sh", "-c", script, input_text=(token + "\n") if token else "", check=check, timeout=120)

    def vault_status(self) -> str:
        result = self.vault("vault status -format=json", check=False)
        try:
            status = json.loads(result.stdout)
        except json.JSONDecodeError:
            return "unreachable"
        if not status.get("initialized"):
            return "uninitialized"
        return "sealed" if status.get("sealed") else "unsealed"

    def wait_vault(self, wanted: set[str], seconds: int = 90) -> str:
        deadline = time.monotonic() + seconds
        status = "unreachable"
        while time.monotonic() < deadline:
            status = self.vault_status()
            if status in wanted:
                return status
            time.sleep(2)
        raise DevStackError(f"vault did not reach {sorted(wanted)} within {seconds}s (last status: {status})")

    def unseal(self) -> None:
        if self.wait_vault({"sealed", "unsealed", "uninitialized"}) == "uninitialized":
            raise DevStackError("vault is not initialized for this project; run `devstack.py init`")
        if self.vault_status() == "unsealed":
            return
        for key in self.custody["vault_unseal_keys_b64"]:
            self.compose("exec", "-T", "vault", "vault", "write", "-format=json", "sys/unseal", "key=-", input_text=key, timeout=60)
        self.wait_vault({"unsealed"}, 60)
        self.wait_vault_active()

    def wait_vault_active(self, seconds: int = 60) -> None:
        """After unseal the single Raft node must elect itself before requests succeed."""
        deadline = time.monotonic() + seconds
        while time.monotonic() < deadline:
            try:
                status = json.loads(self.vault("vault status -format=json", check=False).stdout)
                if not status.get("sealed") and (not status.get("ha_enabled") or status.get("is_self")):
                    return
            except json.JSONDecodeError:
                pass
            time.sleep(2)
        raise DevStackError("vault unsealed but its Raft node did not become active")

    def org_key_metadata(self, organization_id: str) -> dict:
        name = f"org-{uuid.UUID(organization_id).hex}-{KEY_PURPOSE}"
        data = json.loads(self.vault(f"vault read -format=json transit/keys/{name}", token=self.custody["authority_vault_token"]).stdout)["data"]
        fields = ("type", "key_size", "exportable", "allow_plaintext_backup", "deletion_allowed", "latest_version", "min_decryption_version")
        return {"key_name": name, **{field: data[field] for field in fields}}

    def archive_object_count(self) -> int:
        out = self.compose("exec", "-T", "archive-store", "sh", "-c", "find /data/__blobstorage__ -type f | wc -l", timeout=60).stdout
        return int(out.strip())

    def pin_authority_policy(self, key_name: str) -> None:
        """Replaces the bootstrap policy with one limited to the single organization key's exact paths, then proves the
        Authority's token can still read that key but can no longer change its configuration or rotate it."""
        if not key_name.startswith("org-") or not all(c.isalnum() or c == "-" for c in key_name):
            raise DevStackError(f"unexpected key name {key_name!r}")
        # DS-2b: the same organization's Protected-document PIN verifier key (document-pin-verifier-v1) gets exactly the same
        # three capabilities on its own exact paths (read, HMAC, verify); it is never created, rotated or reconfigured by the Authority.
        pin_key = key_name.removesuffix("-row-integrity-v1") + "-document-pin-verifier-v1"
        policy = "\n".join((
            *(line for name in (key_name, pin_key) for line in (
                f'path "transit/keys/{name}" {{ capabilities = ["read"] }}',
                f'path "transit/hmac/{name}/sha2-256" {{ capabilities = ["update"] }}',
                f'path "transit/verify/{name}/sha2-256" {{ capabilities = ["update"] }}')),
            'path "auth/token/lookup-self" { capabilities = ["read"] }',
        ))
        self.vault("vault policy write authority-transit - <<'POLICY'\n" + policy + "\nPOLICY\n", token=self.custody["vault_root_token"])
        authority = self.custody["authority_vault_token"]
        self.vault(f"vault read -format=json transit/keys/{key_name} >/dev/null", token=authority)
        for denied in (f"vault write transit/keys/{key_name}/config deletion_allowed=true", f"vault write -f transit/keys/{key_name}/rotate",
                       "vault write transit/keys/org-00000000000000000000000000000000-row-integrity-v1 type=hmac key_size=32"):
            if self.vault(denied + " >/dev/null 2>&1", token=authority, check=False).returncode == 0:
                raise DevStackError("the pinned Authority policy still allows: " + denied.split(" ")[2])
        print(f"[init] Authority Vault policy pinned to {key_name} (config, rotate and other keys denied)")

    def probe_mac(self) -> str:
        out = self.vault(f"vault write -format=json transit/hmac/{PROBE_KEY}/sha2-256 input={PROBE_INPUT_B64}", token=self.custody["vault_root_token"]).stdout
        return json.loads(out)["data"]["hmac"]

    # ---- lifecycle ---------------------------------------------------------------------------------------------------

    def up(self, services: list[str] | None = None) -> None:
        self.compose("up", "-d", "--no-deps", "vault")
        self.unseal()
        self.compose("up", "-d", "--wait", "--wait-timeout", "600", *(services or self.long_running()), timeout=1200)

    def seed(self) -> None:
        """Runs the one-shot dev-seed (idempotent: it reuses the persisted organization and persona ids) and checks its exit code."""
        self.compose("up", "-d", "--no-deps", "--force-recreate", "dev-seed")
        waited = self.compose("wait", "dev-seed", timeout=600, check=False)
        found = re.search(r"(\d+)\s*$", (waited.stdout + waited.stderr).strip())
        code = found.group(1) if found else "unknown"
        if code != "0":
            logs = self.compose("logs", "--no-color", "--tail", "20", "dev-seed", check=False).stdout
            raise DevStackError(f"dev-seed exited {code}:\n{logs}")

    def authority_head(self, record_id: str) -> dict:
        record = str(uuid.UUID(record_id))
        sql = ("SELECT coalesce(committed_operation_id::text, '') || '|' || committed_content_revision "
               f"FROM authority.record_content_heads WHERE form_record_id = '{record}';")
        # Read-only query as the database admin; the password comes from the container's own environment.
        out = self.compose("exec", "-T", "authority-db", "sh", "-c", 'PGPASSWORD="$POSTGRES_PASSWORD" psql -U "$POSTGRES_USER" -d "$POSTGRES_DB" -At -f -',
                           input_text=sql, timeout=60).stdout.strip()
        if not out:
            raise DevStackError(f"no Authority content head for record {record}")
        operation, revision = out.split("|")
        return {"committed_operation_id": operation, "committed_content_revision": int(revision)}


# --------------------------------------------------------------------------------------------------------------------
# Business API client (development login through the BFF; the same path as the browser)
# --------------------------------------------------------------------------------------------------------------------

class ApiError(Exception):
    def __init__(self, status: int, body: str):
        super().__init__(f"HTTP {status}: {body[:600]}")
        self.status = status
        self.body = body

    @property
    def code(self) -> str:
        try:
            parsed = json.loads(self.body)
            return parsed.get("errorCode") or parsed.get("title") or ""
        except json.JSONDecodeError:
            return ""


class Api:
    def __init__(self, base: str):
        self.base = base
        self.opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
        self.csrf = ""

    def request(self, method: str, path: str, body: object | None = None) -> object:
        data = json.dumps(body).encode() if body is not None else None
        request = urllib.request.Request(self.base + path, data=data, method=method)
        request.add_header("Accept", "application/json")
        if data is not None:
            request.add_header("Content-Type", "application/json")
        if method != "GET":
            request.add_header("X-CSRF-Token", self.csrf)
            request.add_header("Idempotency-Key", "devstack-" + uuid.uuid4().hex)
        try:
            with self.opener.open(request, timeout=120) as response:
                text = response.read().decode("utf-8")
                return json.loads(text) if text else None
        except urllib.error.HTTPError as error:
            raise ApiError(error.code, error.read().decode("utf-8", errors="replace")) from None

    def get(self, path: str) -> object:
        return self.request("GET", path)

    def post(self, path: str, body: object) -> object:
        return self.request("POST", path, body)

    def sign_in(self, persona: str) -> "Api":
        session = self.post("/api/v1/session/development-login", {"personaKey": persona})
        self.csrf = session["csrfToken"]
        return self

    def refused(self, method: str, path: str, body: object | None = None) -> ApiError:
        try:
            self.request(method, path, body)
        except ApiError as error:
            return error
        raise DevStackError(f"expected {method} {path} to be refused, but it succeeded")


def signed_in(stack: Stack, persona: str) -> Api:
    return Api(stack.api_base()).sign_in(persona)


def wait_api(stack: Stack, seconds: int = 180) -> None:
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        try:
            urllib.request.urlopen(stack.api_base() + "/health/live", timeout=5).close()
            return
        except (urllib.error.URLError, ConnectionError, TimeoutError):
            time.sleep(2)
    raise DevStackError("business API did not become live")


def personas(stack: Stack) -> list[dict]:
    return Api(stack.api_base()).get("/api/v1/session/development-personas")


def user_ids(api: Api) -> dict:
    users = api.get("/api/v1/users")
    def find(fragment: str) -> str:
        return next(u["userId"] for u in users if fragment in u["displayName"])
    return {"owner": find("Avery Owner"), "designer": find("Dana Designer"), "clerk": find("Casey Clerk"), "reader": find("Riley Reader")}


CASE_FIELDS = (("case_title", "Case title", True), ("internal_notes", "Internal notes", False))
STAGED_FIELDS = (("case_title", "Case title", True), ("case_number", "Case number", False), ("internal_notes", "Internal notes", False))


def publish_case_form(api: Api, name: str, description: str, owner_user_id: str, specs=CASE_FIELDS) -> tuple[str, list[dict]]:
    """Creates and publishes (version 1) a synthetic text-field form; returns its id and layout elements."""
    created = api.post("/api/v1/form-definitions/designer", {"formDefinitionName": name, "formDefinitionDescription": description,
                                                             "formUserUserIds": [owner_user_id], "formUserTeamIds": []})
    form_id = created["summary"]["formDefinitionId"]
    elements = []
    for key, label, required in specs:
        added = api.post(f"/api/v1/form-definitions/{form_id}/fields", {"fieldKey": key, "fieldDisplayName": label, "fieldDescription": "",
                                                                       "fieldDataType": "String", "options": None, "groupDefinitionId": None})
        elements.append({"kind": "field", "fieldDefinitionId": added["fieldDefinitionId"], "fieldKey": key, "control": "text", "label": label,
                         "required": required, "layout": {"columnSpan": 2, "startOnNewRow": False}, "validation": {}})
    publish_layout(api, form_id, name, elements, 0, "synthetic development data (devstack)")
    return form_id, elements


def publish_layout(api: Api, form_id: str, name: str, elements: list[dict], current_version: int, reason: str) -> None:
    detail = api.get(f"/api/v1/form-definitions/{form_id}")
    draft_revision = int(detail["draft"]["draftRevision"]) if detail.get("draft") else 0
    placed = [{k: v for k, v in e.items() if k != "fieldKey"} for e in elements]
    layout = {"layoutSchemaVersion": 2, "title": name, "sections": [{"sectionKey": "main", "title": "Case", "gridColumns": 4, "elements": placed}]}
    saved = api.request("PUT", f"/api/v1/form-definitions/{form_id}/draft", {"expectedDraftRevision": draft_revision, "layoutJson": json.dumps(layout)})
    api.post(f"/api/v1/form-definitions/{form_id}/publish", {"expectedDraftRevision": int(saved["draftRevision"]),
                                                            "expectedCurrentVersionNumber": current_version, "changeReason": reason})


def require_case_number(api: Api, form_id: str, name: str, elements: list[dict]) -> None:
    """Publishes version 2 in which "Case number" becomes required (records created under version 1 may lack it)."""
    for element in elements:
        if element["fieldKey"] == "case_number":
            element["required"] = True
    publish_layout(api, form_id, name, elements, 1, "Case number becomes required (synthetic)")


def create_record(api: Api, form_id: str, values: dict) -> str:
    return api.post(f"/api/v1/form-definitions/{form_id}/records", {"values": values, "ownerTeamId": None, "groups": []})["formRecordId"]


def projection(api: Api, record_id: str, seconds: int = 60) -> dict:
    deadline = time.monotonic() + seconds
    while True:
        try:
            view = api.get(f"/api/v1/form-records/{record_id}/projection")
            if view["summary"].get("recordReference"):
                return view
        except ApiError:
            if time.monotonic() > deadline:
                raise
        if time.monotonic() > deadline:
            raise DevStackError(f"projection of {record_id} not available")
        time.sleep(1)


def values_of(view: dict) -> dict:
    return {v["fieldKey"]: v.get("stringValue") for v in view["record"]["values"]}


def lifecycle(view: dict) -> tuple[str, list[str], int]:
    return view["lifecycle"]["status"], list(view["lifecycle"]["allowedTransitions"]), int(view["record"]["contentRevision"])


def transition(api: Api, record_id: str, name: str, view: dict, reason: str | None = None) -> dict:
    status, _, revision = lifecycle(view)
    return api.post(f"/api/v1/form-records/{record_id}/{name}", {"expectedContentRevision": revision, "expectedStatus": status, "reason": reason})


# --------------------------------------------------------------------------------------------------------------------
# Commands
# --------------------------------------------------------------------------------------------------------------------

def cmd_init(args) -> None:
    project = args.project
    custody_file = custody_dir(project) / "custody.json"
    if custody_file.exists():
        # Resume an interrupted init of THIS environment: the custody file proves which Vault it initialized. Never
        # re-initializes Vault, never replaces a key or token that already exists.
        custody = load_custody(project)
        if load_state(project).get("organization_id"):
            raise DevStackError(f"'{project}' is already initialized; init never overwrites an environment (use `up`)")
        print(f"[init] resuming the interrupted initialization of {project} from its custody file")
        finish_init(Stack(project, custody), custody)
        return
    stack = Stack(project, None)
    if stack.volumes():
        raise DevStackError(f"volumes already exist for project '{project}': {stack.volumes()}; refusing to initialize over them")

    print(f"[init] building images for project {project} ...")
    stack.compose("build", timeout=3600)
    stack.compose("up", "-d", "--no-deps", "vault")
    if stack.wait_vault({"uninitialized", "sealed", "unsealed"}) != "uninitialized":
        raise DevStackError("new vault volume is unexpectedly initialized; stopping")

    init = json.loads(stack.compose("exec", "-T", "vault", "vault", "operator", "init", "-key-shares=1", "-key-threshold=1", "-format=json").stdout)
    custody = {
        "purpose": "DEVELOPMENT ONLY custody material for the persistent development stack (C-47). Keep a copy in a password manager; never commit.",
        "project": project,
        "created_on": dt.datetime.now(dt.timezone.utc).isoformat(),
        "vault_unseal_keys_b64": init["unseal_keys_b64"],
        "vault_unseal_threshold": init["unseal_threshold"],
        "vault_root_token": init["root_token"],
        "authority_vault_token": None,
        "local_dev_kek_base64": base64.b64encode(secrets.token_bytes(32)).decode(),
    }
    write_private_json(custody_dir(project) / "custody.json", custody)  # written before anything else can fail
    print(f"[init] vault initialized; custody file written to {custody_dir(project) / 'custody.json'} (owner-only ACL)")
    stack.custody = custody
    finish_init(stack, custody)


def finish_init(stack: Stack, custody: dict) -> None:
    project = stack.project
    stack.compose("up", "-d", "--no-deps", "vault")
    stack.unseal()
    root = custody["vault_root_token"]
    mounts = json.loads(stack.vault("vault secrets list -format=json", token=root).stdout)
    if "transit/" not in mounts:
        stack.vault("vault secrets enable transit", token=root)
    stack.vault("vault policy write authority-transit /vault/policies/authority-transit.hcl", token=root)  # idempotent
    stack.vault(f"vault write transit/keys/{PROBE_KEY} type=hmac key_size=32 exportable=false", token=root)  # no-op if it exists
    if not custody.get("authority_vault_token"):
        token = json.loads(stack.vault("vault token create -orphan -no-default-policy -policy=authority-transit -ttl=87600h "
                                       "-display-name=authorization-authority-dev -format=json", token=root).stdout)
        custody["authority_vault_token"] = token["auth"]["client_token"]
        write_private_json(custody_dir(project) / "custody.json", custody)
    stack.custody = custody
    print("[init] transit engine, Authority policy and least-privilege Authority token in place")

    print("[init] starting the stack (migrations, SpiceDB, Authority, dev-seed) ...")
    stack.up()
    stack.seed()
    wait_api(stack)
    seeded = personas(stack)
    organization_ids = {p["organizationId"] for p in seeded}
    if organization_ids & RETIRED_ORGANIZATION_IDS:
        raise DevStackError("dev-seed produced a retired organization id; refusing to continue")
    if sorted(p["personaKey"] for p in seeded) != sorted(PERSONAS):
        raise DevStackError(f"unexpected personas: {[p['personaKey'] for p in seeded]}")
    organization_id = organization_ids.pop()
    key = stack.org_key_metadata(organization_id)
    if key["exportable"] or key["type"] != "hmac":
        raise DevStackError(f"organization key has unexpected properties: {key}")
    stack.pin_authority_policy(key["key_name"])
    save_state(project, {"organization_id": organization_id, "organization_key": key, "probe_mac": stack.probe_mac()})
    print(f"[init] organization {organization_id}; signing key {key['key_name']} v{key['latest_version']} (non-exportable)")
    print(f"[init] ready: {stack.web_base()}  (API {stack.api_base()})")


def cmd_up(args) -> None:
    stack = Stack(args.project, load_custody(args.project))
    stack.up()
    wait_api(stack)
    print(f"[up] vault unsealed; stack running: {stack.web_base()}")


def cmd_unseal(args) -> None:
    stack = Stack(args.project, load_custody(args.project))
    stack.unseal()
    print("[unseal] vault unsealed")


CONSOLE_SERVICES = ("platform-console", "platform-console-web")
APPLICATION_SERVICES = ("authority", "api", "worker", "web", *CONSOLE_SERVICES)


def cmd_rebuild(args) -> None:
    """Rebuilds application images from the working tree and recreates only those containers (no dependencies): Vault,
    the databases, SpiceDB and their volumes are not restarted. The authority and api migrations run first (idempotent)."""
    services = args.services or [s for s in APPLICATION_SERVICES if s not in CONSOLE_SERVICES or load_console(args.project)]
    unknown = [s for s in services if s not in APPLICATION_SERVICES]
    if unknown:
        raise DevStackError(f"rebuild only recreates application services {APPLICATION_SERVICES}; refused: {unknown}")
    if any(s in CONSOLE_SERVICES for s in services) and not load_console(args.project):
        raise DevStackError("the Platform Console is not initialized for this project; run `devstack.py platform-console init`")
    stack = Stack(args.project, load_custody(args.project))
    if stack.vault_status() != "unsealed":
        raise DevStackError("vault is not unsealed; run `devstack.py up` first")
    stack.compose("build", *services, timeout=3600)  # the *-migrate services share the authority and api images
    for service, migrate in (("authority", "authority-migrate"), ("api", "business-migrate")):
        if service in services:
            stack.compose("up", "--no-deps", "--force-recreate", "--exit-code-from", migrate, migrate, timeout=900)
    stack.compose("up", "-d", "--no-deps", "--force-recreate", "--wait", "--wait-timeout", "300", *services, timeout=900)
    print(f"[rebuild] recreated {', '.join(services)}; Vault and data services untouched")


def cmd_stop(args) -> None:
    stack = Stack(args.project, load_custody(args.project))
    stack.compose("stop")
    print("[stop] containers stopped; volumes kept")


def cmd_status(args) -> None:
    stack = Stack(args.project, load_custody(args.project))
    print(stack.compose("ps", "-a", "--format", "table {{.Service}}\t{{.State}}\t{{.Status}}").stdout)
    print("vault:", stack.vault_status())
    print("volumes:", ", ".join(stack.volumes()))
    print("custody:", custody_dir(args.project) / "custody.json")
    print("browser:", stack.web_base())


def snapshot(stack: Stack, state: dict) -> dict:
    """Everything a later comparison needs: verified record values, Authority head, signing-key metadata, probe MAC."""
    owner = signed_in(stack, "owner")
    view = projection(owner, state["probe"]["record_id"], seconds=90)
    return {
        "projection_values": values_of(view),
        "projection_revision": int(view["record"]["contentRevision"]),
        "projection_status": view["lifecycle"]["status"],
        "authority_head": stack.authority_head(state["probe"]["record_id"]),
        "organization_key": stack.org_key_metadata(state["organization_id"]),
        "probe_mac": stack.probe_mac(),
        # New security events may be archived between snapshots (e.g. the refused reads while sealed); none may disappear.
        "archive_objects_nondecreasing": stack.archive_object_count(),
    }


def ensure_probe(stack: Stack, state: dict) -> dict:
    if state.get("probe"):
        return state
    owner = signed_in(stack, "owner")
    ids = user_ids(owner)
    form_id, _ = publish_case_form(owner, "Devstack persistence probe", "synthetic record used to prove Vault key persistence", ids["owner"])
    record_id = create_record(owner, form_id, {"case_title": "Persistence probe record", "internal_notes": "signed before the restarts"})
    projection(owner, record_id)
    state["probe"] = {"form_id": form_id, "record_id": record_id}
    save_state(stack.project, state)
    return state


def compare(label: str, baseline: dict, current: dict) -> dict:
    differences = {k: {"before": baseline[k], "after": current[k]} for k in baseline
                   if (current[k] < baseline[k] if k.endswith("_nondecreasing") else current[k] != baseline[k])}
    print(f"  [{label}] {'IDENTICAL' if not differences else 'DIFFERENT: ' + json.dumps(differences)}")
    if differences:
        raise DevStackError(f"{label}: state changed across the restart: {differences}")
    return {"phase": label, "identical": True}


def read_while_sealed(stack: Stack, state: dict) -> dict:
    """While Vault is sealed the verified read must fail closed, never fall back to unverified data."""
    owner = signed_in(stack, "owner")
    try:
        owner.get(f"/api/v1/form-records/{state['probe']['record_id']}/projection")
    except ApiError as error:
        print(f"  [sealed] verified read refused: HTTP {error.status} {error.code}")
        return {"status": error.status, "code": error.code}
    raise DevStackError("a verified read succeeded while Vault was sealed")


def wait_reads(stack: Stack, state: dict, seconds: int = 120) -> None:
    deadline = time.monotonic() + seconds
    while True:
        try:
            signed_in(stack, "owner").get(f"/api/v1/form-records/{state['probe']['record_id']}/projection")
            return
        except (ApiError, urllib.error.URLError, ConnectionError):
            if time.monotonic() > deadline:
                raise
            time.sleep(2)


def cmd_verify_persistence(args) -> None:
    stack = Stack(args.project, load_custody(args.project))
    state = ensure_probe(stack, load_state(args.project))
    evidence = {"project": args.project, "started_on": dt.datetime.now(dt.timezone.utc).isoformat(), "probe": state["probe"], "phases": []}
    baseline = snapshot(stack, state)
    evidence["baseline"] = baseline
    print(f"[verify] baseline: record {state['probe']['record_id']} revision {baseline['projection_revision']} values {baseline['projection_values']}")
    print(f"[verify] key {baseline['organization_key']['key_name']} v{baseline['organization_key']['latest_version']}; probe MAC captured")

    print("[verify] phase 1: restart the vault container")
    stack.compose("restart", "vault")
    phase = {"phase": "vault-restart", "status_after_restart": stack.wait_vault({"sealed", "unsealed"})}
    phase["sealed_read"] = read_while_sealed(stack, state) if phase["status_after_restart"] == "sealed" else None
    stack.unseal()
    wait_reads(stack, state)
    phase.update(compare("vault-restart", baseline, snapshot(stack, state)))
    evidence["phases"].append(phase)

    print("[verify] phase 2: SIGKILL the vault container (unclean stop, as when the Docker engine dies)")
    stack.compose("kill", "-s", "SIGKILL", "vault")
    stack.compose("up", "-d", "--no-deps", "vault")
    phase = {"phase": "vault-kill", "status_after_restart": stack.wait_vault({"sealed", "unsealed"})}
    phase["sealed_read"] = read_while_sealed(stack, state) if phase["status_after_restart"] == "sealed" else None
    stack.unseal()
    wait_reads(stack, state)
    phase.update(compare("vault-kill", baseline, snapshot(stack, state)))
    evidence["phases"].append(phase)

    print("[verify] phase 3: docker compose stop of the whole stack, then start")
    stack.compose("stop")
    stack.up()
    wait_api(stack)
    wait_reads(stack, state)
    evidence["phases"].append(compare("stack-stop-start", baseline, snapshot(stack, state)))

    print("[verify] phase 4: docker compose down (volumes kept), then up: every container and network is recreated")
    stack.compose("down")  # never -v: the volumes are the environment
    stack.up()
    wait_api(stack)
    wait_reads(stack, state)
    evidence["phases"].append(compare("stack-down-up", baseline, snapshot(stack, state)))

    evidence["finished_on"] = dt.datetime.now(dt.timezone.utc).isoformat()
    write_evidence(args.project, "persistence", evidence)
    print("[verify] PASSED: the same record verifies with the same signing key after every restart")


def write_evidence(project: str, kind: str, evidence: dict) -> Path:
    directory = REPO / "artifacts" / "dev-persistent"  # git-ignored
    directory.mkdir(parents=True, exist_ok=True)
    path = directory / f"{project}-{kind}-{dt.datetime.now().strftime('%Y%m%d-%H%M%S')}.json"
    path.write_text(json.dumps(evidence, indent=2), encoding="utf-8")
    print(f"[evidence] {path}")
    return path


def backup_root(project: str) -> Path:
    return Path(os.environ.get("DEVSTACK_BACKUP_ROOT") or Path.home() / "Documents" / "EnterpriseForms-dev-backups") / project


def sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1 << 20), b""):
            digest.update(chunk)
    return digest.hexdigest()


def cmd_backup(args) -> None:
    stack = Stack(args.project, load_custody(args.project))
    state = ensure_probe(stack, load_state(args.project))
    expected = snapshot(stack, state)  # what a restore of this backup must reproduce
    target = backup_root(args.project) / dt.datetime.now().strftime("%Y%m%d-%H%M%S")
    target.mkdir(parents=True)
    commit = run(["git", "rev-parse", "HEAD"], cwd=REPO).stdout.strip()
    print(f"[backup] stopping {args.project} for a consistent cold copy ...")
    stack.compose("stop")
    entries = []
    try:
        for volume in stack.volumes():
            archive = target / f"{volume}.tgz"
            run(["docker", "run", "--rm", "--entrypoint", "tar", "-v", f"{volume}:/source:ro", "-v", f"{target}:/backup",
                 VAULT_IMAGE, "czf", f"/backup/{archive.name}", "-C", "/source", "."], timeout=1800)
            with tarfile.open(archive, "r:gz") as handle:
                count = sum(1 for _ in handle)
            entries.append({"volume": volume, "file": archive.name, "sha256": sha256(archive), "entries": count, "bytes": archive.stat().st_size})
            print(f"  {volume}: {count} entries")
    finally:
        print("[backup] restarting the stack ...")
        stack.up()
    manifest = {
        "purpose": "DEVELOPMENT ONLY backup of the persistent development stack (C-47). Contains NO custody secrets; the Vault data is "
                   "sealed and needs the separately held custody file to open.",
        "project": args.project, "created_on": dt.datetime.now(dt.timezone.utc).isoformat(), "git_commit": commit,
        "organization_id": state["organization_id"], "probe": state["probe"], "expected": expected, "volumes": entries,
    }
    (target / "manifest.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")
    print(f"[backup] {len(entries)} volumes -> {target}")


def restore_pg_hba(directory: Path, business_prefix: str, authority_prefix: str) -> None:
    for name, prefix in (("business", business_prefix), ("authority", authority_prefix)):
        source = (DOCKER_DIR / "postgres" / "dev-persistent" / f"pg_hba.{name}.conf").read_text(encoding="utf-8")
        live = "172.31.0" if name == "business" else "172.31.1"
        (directory / f"pg_hba.{name}.conf").write_text(source.replace(live, prefix), encoding="utf-8", newline="\n")


def cmd_restore_test(args) -> None:
    source_project = args.project
    custody = load_custody(source_project)
    backup = Path(args.backup_dir)
    manifest = json.loads((backup / "manifest.json").read_text(encoding="utf-8"))
    if manifest["project"] != source_project:
        raise DevStackError(f"backup belongs to '{manifest['project']}', not '{source_project}'")
    for entry in manifest["volumes"]:
        if sha256(backup / entry["file"]) != entry["sha256"]:
            raise DevStackError(f"checksum mismatch: {entry['file']}")
    print(f"[restore-test] {len(manifest['volumes'])} archives verified against manifest checksums")

    project = source_project + RESTORE_SUFFIX
    work = Path(tempfile.mkdtemp(prefix="devstack-restore-"))
    restore_pg_hba(work, "172.29.0", "172.29.1")
    overrides = {"DEVSTACK_BUSINESS_SUBNET": "172.29.0.0/24", "DEVSTACK_AUTHORITY_SUBNET": "172.29.1.0/24", "DEVSTACK_PG_HBA_DIR": work.as_posix(),
                 "DEVSTACK_API_PORT": "5281", "DEVSTACK_WEB_PORT": "8093", "DEVSTACK_CONSOLE_PORT": "8094"}
    stack = Stack(project, custody, overrides)
    destroy_disposable(stack)
    result = {"source_project": source_project, "restore_project": project, "backup": str(backup), "started_on": dt.datetime.now(dt.timezone.utc).isoformat()}
    try:
        for entry in manifest["volumes"]:
            logical = entry["volume"][len(source_project) + 1:]
            volume = f"{project}_{logical}"
            run(["docker", "volume", "create", "--label", f"com.docker.compose.project={project}", "--label", f"com.docker.compose.volume={logical}", volume])
            run(["docker", "run", "--rm", "--entrypoint", "tar", "-v", f"{volume}:/target", "-v", f"{backup}:/backup:ro",
                 VAULT_IMAGE, "xzf", f"/backup/{entry['file']}", "-C", "/target"], timeout=1800)
        print(f"[restore-test] restored into disposable volumes of project {project}")
        stack.up(["api"])
        wait_api(stack)
        state = {"probe": manifest["probe"], "organization_id": manifest["organization_id"]}
        wait_reads(stack, state)
        restored = snapshot(stack, state)
        expected = manifest["expected"]
        result["comparison"] = compare("restore", expected, restored)
        result["restored"] = restored
        print("[restore-test] PASSED: the restored copy verifies the backed-up record with the same signing key")
    finally:
        if not args.keep:
            destroy_disposable(stack)
            print(f"[restore-test] disposable project {project} removed")
    result["finished_on"] = dt.datetime.now(dt.timezone.utc).isoformat()
    write_evidence(source_project, "restore-test", result)


def destroy_disposable(stack: Stack) -> None:
    if not stack.project.endswith(RESTORE_SUFFIX):
        raise DevStackError(f"refusing to remove non-disposable project '{stack.project}'")
    stack.compose("down", "-v", "--remove-orphans", check=False)
    for volume in stack.volumes():
        run(["docker", "volume", "rm", volume], check=False)


def cmd_verify_workflow(args) -> None:
    stack = Stack(args.project, load_custody(args.project))
    state = ensure_probe(stack, load_state(args.project))
    owner = signed_in(stack, "owner")
    clerk = signed_in(stack, "clerk")
    ids = user_ids(owner)
    form_id = state["probe"]["form_id"]
    checks: list[dict] = []

    def check(name: str, outcome: object) -> None:
        checks.append({"check": name, "outcome": outcome})
        print(f"  ok  {name}: {outcome}")

    record = create_record(owner, form_id, {"case_title": "Workflow check " + uuid.uuid4().hex[:6], "internal_notes": "draft"})
    owner.post(f"/api/v1/form-records/{record}/shares", {"recipientUserId": ids["clerk"], "recipientTeamId": None, "recipientRole": "Reader", "fieldKeys": ["case_title"]})
    view = projection(owner, record)
    check("new record is Draft with Submit/Archive offered", lifecycle(view)[:2])

    staged_name = "Devstack workflow check " + uuid.uuid4().hex[:6]
    staged_form, staged_elements = publish_case_form(owner, staged_name, "synthetic", ids["owner"], STAGED_FIELDS)
    missing = create_record(owner, staged_form, {"case_title": "Created before Case number was required", "internal_notes": ""})
    require_case_number(owner, staged_form, staged_name, staged_elements)
    error = owner.refused("POST", f"/api/v1/form-records/{missing}/submit", {"expectedContentRevision": lifecycle(projection(owner, missing))[2], "expectedStatus": "Draft"})
    check("submit with a required field missing is refused and names it", f"HTTP {error.status} {error.code} {json.loads(error.body).get('field_keys')}")

    transition(owner, record, "submit", view)
    view = projection(owner, record)
    check("owner submit -> Submitted", lifecycle(view)[:2])
    error = owner.refused("PATCH", f"/api/v1/form-records/{record}", {"expectedContentRevision": lifecycle(view)[2], "values": {"internal_notes": "edit while submitted"}})
    check("owner edit while Submitted is refused", f"HTTP {error.status} {error.code}")

    clerk_view = projection(clerk, record)
    check("clerk sees the status but no lifecycle action", lifecycle(clerk_view)[:2])
    error = clerk.refused("POST", f"/api/v1/form-records/{record}/reopen", {"expectedContentRevision": lifecycle(clerk_view)[2], "expectedStatus": "Submitted", "reason": "clerk attempt"})
    check("clerk reopen is refused", f"HTTP {error.status} {error.code}")
    error = clerk.refused("PATCH", f"/api/v1/form-records/{record}", {"expectedContentRevision": lifecycle(clerk_view)[2], "values": {"case_title": "clerk edit"}})
    check("clerk edit is refused", f"HTTP {error.status} {error.code}")

    error = owner.refused("POST", f"/api/v1/form-records/{record}/reopen", {"expectedContentRevision": lifecycle(view)[2], "expectedStatus": "Submitted", "reason": "  "})
    check("reopen without a reason is refused", f"HTTP {error.status} {error.code}")
    transition(owner, record, "reopen", view, reason="correcting the internal notes")
    view = projection(owner, record)
    check("owner reopen with a reason -> Draft", lifecycle(view)[:2])
    owner.request("PATCH", f"/api/v1/form-records/{record}", {"expectedContentRevision": lifecycle(view)[2], "values": {"case_title": values_of(view)["case_title"], "internal_notes": "edited after reopening"}})
    view = projection(owner, record)
    check("owner edit after reopening is saved", values_of(view)["internal_notes"])

    transition(owner, record, "submit", view)
    view = projection(owner, record)
    transition(owner, record, "archive", view)
    view = projection(owner, record)
    check("owner archive of a Submitted record -> Archived", lifecycle(view)[:2])
    default_list = {i["formRecordId"] for i in owner.get(f"/api/v1/form-records?formDefinitionId={form_id}&pageSize=100")["items"]}
    with_archived = {i["formRecordId"] for i in owner.get(f"/api/v1/form-records?formDefinitionId={form_id}&pageSize=100&includeArchived=true")["items"]}
    check("archived record hidden by default, listed with includeArchived", {"default": record in default_list, "includeArchived": record in with_archived})
    transition(owner, record, "unarchive", view)
    view = projection(owner, record)
    check("unarchive returns to the archived-from state (Submitted)", lifecycle(view)[:2])

    draft = create_record(owner, form_id, {"case_title": "Draft archive round trip", "internal_notes": ""})
    draft_view = projection(owner, draft)
    transition(owner, draft, "archive", draft_view)
    transition(owner, draft, "unarchive", projection(owner, draft))
    check("archive then unarchive of a Draft returns to Draft", lifecycle(projection(owner, draft))[:2])

    try:
        owner.post(f"/api/v1/form-records/{draft}/shares", {"recipientUserId": ids["clerk"], "recipientTeamId": None, "recipientRole": "Contributor", "fieldKeys": ["case_title"]})
        contributor_view = projection(clerk, draft)
        error = clerk.refused("PATCH", f"/api/v1/form-records/{draft}", {"expectedContentRevision": lifecycle(contributor_view)[2], "values": {"case_title": "contributor edit"}})
        check("Contributor share: clerk edit refused while contributor writes are disabled (default)", f"HTTP {error.status} {error.code}")
    except ApiError as error:
        check("Contributor share refused while contributor writes are disabled (default)", f"HTTP {error.status} {error.code}")

    write_evidence(args.project, "workflow", {"project": args.project, "checks": checks, "finished_on": dt.datetime.now(dt.timezone.utc).isoformat()})
    print(f"[verify-workflow] PASSED ({len(checks)} checks)")


def cmd_prepare_acceptance(args) -> None:
    stack = Stack(args.project, load_custody(args.project))
    state = load_state(args.project)
    owner = signed_in(stack, "owner")
    ids = user_ids(owner)
    name = "M1 Acceptance - Case intake"
    form_id, elements = publish_case_form(owner, name, "Synthetic form for the Phase C6 M1 browser acceptance review", ids["owner"], STAGED_FIELDS)
    incomplete = create_record(owner, form_id, {"case_title": "M1 acceptance case - missing case number",
                                                "internal_notes": "Synthetic. Created before Case number became required: Submit must name it."})
    require_case_number(owner, form_id, name, elements)
    ready = create_record(owner, form_id, {"case_title": "M1 acceptance case", "case_number": "C6-0001",
                                           "internal_notes": "Synthetic. Use for Submit, Reopen, Archive and Unarchive."})
    owner.post(f"/api/v1/form-records/{ready}/shares", {"recipientUserId": ids["clerk"], "recipientTeamId": None, "recipientRole": "Reader", "fieldKeys": ["case_title"]})
    references = {}
    for record in (ready, incomplete):
        view = projection(owner, record)
        references[record] = view["summary"]["recordReference"]
        if lifecycle(view)[0] != "Draft":
            raise DevStackError(f"{record} is not a Draft")
    state["acceptance"] = {"form_id": form_id, "ready_record_id": ready, "incomplete_record_id": incomplete, "references": references}
    save_state(args.project, state)
    print(f"[acceptance] form 'M1 Acceptance - Case intake' ({form_id})")
    print(f"[acceptance] Draft ready to submit: {references[ready]}  {stack.web_base()}/app/records/{ready}")
    print(f"[acceptance] Draft missing the now-required Case number: {references[incomplete]}  {stack.web_base()}/app/records/{incomplete}")
    print("[acceptance] Casey Clerk has a Reader share of 'Case title' on the first record")


# --------------------------------------------------------------------------------------------------------------------
# DR-C7-3: first and recovery Security Administrator through the Authority operator plane (development procedure)
# --------------------------------------------------------------------------------------------------------------------

def operator_tool(stack: Stack, request: dict) -> tuple[int, dict]:
    """Runs the dev-seed image's operator mode inside the stack's network. The request (with approver private keys when
    executing) travels on stdin only; the tool's output never contains keys or approvals."""
    result = stack.compose("run", "--rm", "--no-deps", "-T", "-e", "DEVSEED_MODE=operator-security-admin", "dev-seed",
                           input_text=json.dumps(request), check=False, timeout=300)
    text = result.stdout.strip()
    start = text.find("{")
    if start < 0:
        raise DevStackError(f"operator tool failed ({result.returncode}): {result.stderr.strip()[-1200:]}")
    return result.returncode, json.loads(text[start:])


def print_members(status: dict) -> None:
    print(f"Organization : {status['organization_display_name']}  ({status['organization_id']})")
    print(f"Revision     : {status['authorization_revision']}    usable Security Administrators: {status['usable_administrator_count']}")
    print(f"Approvals    : {status['approval_mode']} - {status['approval_assurance']}")
    for member in status["members"]:
        role = "SECURITY ADMINISTRATOR" if member["is_security_administrator"] else "member"
        enabled = "" if member["identity_enabled"] else "  (identity disabled)"
        label = member.get("display_name") or "(no dev persona)"
        print(f"  {role:22} {member.get('persona_key') or '-':9} {label:45} {member['subject_identifier']}  {member['authority_user_id']}{enabled}")


def print_preview(preview: dict) -> None:
    target = preview["target"]
    print(f"Operation    : {preview['operation_kind']}  (single-use id {preview['operation_id']}){'  [DRY RUN - nothing changed]' if preview['dry_run'] else ''}")
    print(f"Organization : {preview['organization_display_name']}  ({preview['organization_id']})")
    print(f"Member       : {preview.get('target_display_name') or '-'}  user {target['authority_user_id']}")
    print(f"Identity     : {target['subject_identifier']}  issuer {target['issuer_uri']}")
    print(f"Role         : {preview['role_name']} (Security Administrator)")
    current = ", ".join(a["subject_identifier"] for a in preview["current_administrators"]) or "none"
    print(f"Current Security Administrators: {current}")
    if preview.get("removed_administrator_ids"):
        print(f"Removed by this recovery: {', '.join(preview['removed_administrator_ids'])}")
    print("Consequences :")
    for line in preview["consequences"]:
        print(f"  - {line}")
    print(f"Approvals    : {preview['required_approvals']} x {preview['approval_assurance']}")
    print(f"Statement    : sha256 {preview['approval_statement_sha256']}")
    if not preview["eligible"]:
        print(f"NOT ELIGIBLE : {preview['refusal_code']} - {preview.get('refusal_detail') or ''}")


def cmd_protection_verifier(args) -> None:
    """Phase C7 M4: enable the DEVELOPMENT-ONLY field-protection verifier credential (Authority + Worker). No data changes."""
    stack = Stack(args.project, load_custody(args.project))
    path = custody_dir(args.project) / VERIFIER_FILE
    if args.action == "status":
        verifier = load_verifier(args.project)
        print(f"[protection-verifier] {'enabled (issuer ' + verifier['issuer'] + ')' if verifier else 'not enabled: reconciliations report themselves unavailable'}")
        return
    if stack.vault_status() != "unsealed":
        raise DevStackError("vault is not unsealed; run `devstack.py up` first")
    if path.exists():
        print("[protection-verifier] credential already exists in the custody directory")
    else:
        # Own issuer, audience and 256-bit key, distinct from the workload and operator credentials (both hosts refuse reuse).
        write_private_json(path, {
            "purpose": "DEVELOPMENT ONLY field-protection verifier credential (Phase C7 M4, OD-1). Never commit.",
            "issuer": "enterpriseforms-field-protection-verifier-dev",
            "audience": "authorization-authority-verifier",
            "shared_key_base64": base64.b64encode(secrets.token_bytes(32)).decode("ascii"),
        })
        print(f"[protection-verifier] generated a DEVELOPMENT-ONLY verifier credential in {path} (owner-only ACL; never printed)")
    stack.compose("up", "-d", "--no-deps", "--force-recreate", "--wait", "--wait-timeout", "300", "authority", "worker", timeout=900)
    print("[protection-verifier] authority and worker recreated with the verifier credential (no data changed; no migration started).")
    print("[protection-verifier] reconciliations run only when a protection migration finishes or when you request one in the Edit field dialog.")


def cmd_security_admin(args) -> None:
    stack = Stack(args.project, load_custody(args.project))
    if stack.vault_status() != "unsealed":
        raise DevStackError("vault is not unsealed; run `devstack.py up` first")
    stack.compose("build", "dev-seed", timeout=1800)
    if args.action == "status":
        code, status = operator_tool(stack, {"action": "status"})
        if code != 0 or "error_code" in status:
            raise DevStackError(f"status refused: {status.get('error_code')} {status.get('detail') or ''}")
        print_members(status)
        return

    if args.action == "enable-approvals":
        path = custody_dir(args.project) / APPROVERS_FILE
        if path.exists():
            print(f"[security-admin] synthetic approver keys already exist ({', '.join(a['approver_id'] for a in load_approvers(args.project))})")
        else:
            out = stack.compose("run", "--rm", "--no-deps", "-T", "-e", "DEVSEED_MODE=generate-approver-keys", "dev-seed", timeout=300).stdout
            keys = json.loads(out[out.find("{"):])
            write_private_json(path, keys)  # private keys stay in the custody directory (owner-only ACL), never printed
            print(f"[security-admin] generated {len(keys['approvers'])} DEVELOPMENT-ONLY synthetic approver keys in {path}")
        stack.compose("up", "-d", "--no-deps", "--force-recreate", "--wait", "--wait-timeout", "300", "authority", timeout=900)
        print("[security-admin] authority recreated with the synthetic approver public keys (no data changed)")
        return

    if not args.justification:
        raise DevStackError("--justification is required (10 to 500 characters)")
    if not (args.persona or args.user_id):
        raise DevStackError("name the member with --persona (owner, designer, clerk, reader) or --user-id")
    request = {"action": "first-appointment" if args.action == "appoint" else "recovery", "operation_id": str(uuid.uuid4()),
               "justification": args.justification, "persona": args.persona, "target_authority_user_id": args.user_id}
    if args.action == "recover":
        if not args.incident:
            raise DevStackError("--incident is required for recovery")
        request["incident_reference"] = args.incident
        request["removed_administrator_ids"] = args.remove_user_id or []
    request = {k: v for k, v in request.items() if v is not None}

    code, preview = operator_tool(stack, request)
    if "error_code" in preview:
        raise DevStackError(f"refused: {preview['error_code']} {preview.get('detail') or ''}")
    print_preview(preview)
    if not args.execute:
        print("\n[security-admin] dry run only. Re-run with --execute to appoint after confirming.")
        return
    if not preview["eligible"]:
        raise DevStackError("not eligible; nothing changed")
    approvers = load_approvers(args.project)
    if len(approvers) < 2:
        raise DevStackError("no synthetic approver keys; run `devstack.py security-admin enable-approvals` first")
    print("\nThis changes the organization's Security Administrators. Confirm with the exact values above.")
    if input("Type the organization id: ").strip() != preview["organization_id"]:
        raise DevStackError("organization id did not match; nothing changed")
    if input(f"Type APPOINT to give {preview['target']['subject_identifier']} the Security Administrator role: ").strip() != "APPOINT":
        raise DevStackError("not confirmed; nothing changed")
    request["execute"] = True
    request["operation_id"] = preview["operation_id"]
    request["confirm_organization_id"] = preview["organization_id"]
    request["approvers"] = [{"approver_id": a["approver_id"], "private_key_pkcs8_base64": a["private_key_pkcs8_base64"]} for a in approvers[:2]]
    code, outcome = operator_tool(stack, request)
    if "error_code" in outcome:
        raise DevStackError(f"refused: {outcome['error_code']} {outcome.get('detail') or ''}; nothing changed")
    print(f"\n[security-admin] {outcome['operation_kind']} executed: command {outcome['security_command_id']} ({outcome['command_status']}), revision {outcome['authorization_revision']}")
    print("[security-admin] recorded with synthetic development approvals (not two-human evidence). Reload the browser to see the role.")


# --------------------------------------------------------------------------------------------------------------------
# C8 M2 (AC-7.4): owner membership requests decided on the Authority operator plane (development procedure)
# --------------------------------------------------------------------------------------------------------------------

def membership_tool(stack: Stack, request: dict) -> dict:
    """Runs the dev-seed image's membership mode. Approver private keys travel on stdin only; output never contains them."""
    result = stack.compose("run", "--rm", "--no-deps", "-T", "-e", "DEVSEED_MODE=operator-membership", "dev-seed",
                           input_text=json.dumps(request), check=False, timeout=300)
    text = result.stdout.strip()
    start = text.find("{")
    if start < 0:
        raise DevStackError(f"membership tool failed ({result.returncode}): {result.stderr.strip()[-1200:]}")
    return json.loads(text[start:])


def cmd_membership(args) -> None:
    stack = Stack(args.project, load_custody(args.project))
    if stack.vault_status() != "unsealed":
        raise DevStackError("vault is not unsealed; run `devstack.py up` first")
    stack.compose("build", "dev-seed", timeout=1800)
    if args.action == "list":
        listing = membership_tool(stack, {"action": "list"})
        if "error_code" in listing:
            raise DevStackError(f"refused: {listing['error_code']} {listing.get('detail') or ''}")
        print(f"Organization : {listing['organization_display_name']}  ({listing['organization_id']})")
        print(f"Approvals    : {listing['approval_mode']}{'' if listing['approvals_operational'] else '  (not available: run `devstack.py security-admin enable-approvals`)'}")
        for r in listing["requests"]:
            role = r.get("initial_role_name") or "no role"
            print(f"  {r['request_state']:9} {r['request_id']}  {r['display_name_hint']:30} {r['subject_identifier']:40} {role:9} expires {r['expires_on']}")
        if not listing["requests"]:
            print("  (no membership requests in the last 30 days)")
        return

    if not args.request_id:
        raise DevStackError("--request-id is required (see `devstack.py membership list`)")
    if args.action == "reject":
        if not args.reason:
            raise DevStackError("--reason is required")
        outcome = membership_tool(stack, {"action": "reject", "request_id": args.request_id, "reason": args.reason})
        if "error_code" in outcome:
            raise DevStackError(f"refused: {outcome['error_code']} {outcome.get('detail') or ''}")
        print(f"[membership] request {args.request_id} rejected; nothing was granted")
        return

    if not args.justification:
        raise DevStackError("--justification is required (10 to 500 characters)")
    request = {"action": "approve", "request_id": args.request_id, "justification": args.justification}
    preview = membership_tool(stack, request)
    if "error_code" in preview:
        raise DevStackError(f"refused: {preview['error_code']} {preview.get('detail') or ''}")
    target = preview["target"]
    print(f"Operation    : membership approval (single-use id {preview['operation_id']}){'  [DRY RUN - nothing changed]' if preview['dry_run'] else ''}")
    print(f"Organization : {preview['organization_display_name']}  ({preview['organization_id']})")
    print(f"Identity     : {target['subject_identifier']}  issuer {target['issuer_uri']}  user {target['authority_user_id']}")
    print(f"Initial role : {preview.get('initial_role_name') or 'none'}    request state: {preview['request_state']}")
    print("Consequences :")
    for line in preview["consequences"]:
        print(f"  - {line}")
    print(f"Approvals    : {preview['required_approvals']} x {preview['approval_assurance']}")
    if not preview["eligible"]:
        raise DevStackError(f"not eligible: {preview['refusal_code']} - {preview.get('refusal_detail') or ''}; nothing changed")
    if not args.execute:
        print("\n[membership] dry run only. Re-run with --execute to approve after confirming.")
        return
    approvers = load_approvers(args.project)
    if len(approvers) < 2:
        raise DevStackError("no synthetic approver keys; run `devstack.py security-admin enable-approvals` first")
    if input("Type the organization id: ").strip() != preview["organization_id"]:
        raise DevStackError("organization id did not match; nothing changed")
    if input(f"Type APPROVE to make {target['subject_identifier']} a member: ").strip() != "APPROVE":
        raise DevStackError("not confirmed; nothing changed")
    request["execute"] = True
    request["approvers"] = [{"approver_id": a["approver_id"], "private_key_pkcs8_base64": a["private_key_pkcs8_base64"]} for a in approvers[:2]]
    outcome = membership_tool(stack, request)
    if "error_code" in outcome:
        raise DevStackError(f"refused: {outcome['error_code']} {outcome.get('detail') or ''}; nothing changed")
    print(f"\n[membership] approved: command {outcome['security_command_id']} ({outcome['command_status']}), revision {outcome['authorization_revision']}")
    print("[membership] recorded with synthetic development approvals (not two-human evidence). The person is a member but cannot sign in until the Entra integration (PB-08).")


def cmd_seed_acceptance(args) -> None:
    """C8 M2 owner acceptance: bootstraps ONE extra synthetic organization with three owners (personas acc-*) through the
    Authority operator plane and merges its personas into dev-personas.json. The original organization is not touched.
    The Authority's Vault policy is pinned to exact key paths, so for the one bootstrap the operator (root custody) grants
    create+read on the NEW organization's exact key path only, then re-pins every organization key to read/hmac/verify."""
    stack = Stack(args.project, load_custody(args.project))
    if stack.vault_status() != "unsealed":
        raise DevStackError("vault is not unsealed; run `devstack.py up` first")
    stack.compose("build", "dev-seed", timeout=1800)
    run = lambda mode, *extra: stack.compose("run", "--rm", "--no-deps", "-T", "-e", f"DEVSEED_MODE={mode}", *extra, "dev-seed", check=False, timeout=600)
    prepared = run("seed-acceptance", "-e", "DEVSEED_PREPARE_ONLY=1")
    found = re.search(r"ORGANIZATION_ID=([0-9a-f-]{36})", prepared.stdout)
    if prepared.returncode != 0 or not found:
        raise DevStackError(f"could not prepare the acceptance organization id: {(prepared.stdout + prepared.stderr).strip()[-600:]}")
    new_key = f"org-{uuid.UUID(found.group(1)).hex}-{KEY_PURPOSE}"
    root = stack.custody["vault_root_token"]
    current = stack.vault("vault policy read authority-transit", token=root).stdout
    existing = sorted(set(re.findall(r'path "transit/keys/(org-[0-9a-f]{32}-[a-z0-9-]+)"', current)))
    if not existing and load_onboarding(args.project):
        existing = existing_organization_keys(stack)  # C8 onboarding: the policy is by prefix, so list the registered keys instead
    if not existing:
        raise DevStackError("could not read the pinned Authority policy; nothing changed")

    def write_policy(keys: list[str], creatable: set[str] | None) -> None:
        lines = []
        for key in keys:
            caps = '["read", "create", "update"]' if creatable and key in creatable else '["read"]'
            lines += [f'path "transit/keys/{key}" {{ capabilities = {caps} }}',
                      f'path "transit/hmac/{key}/sha2-256" {{ capabilities = ["update"] }}',
                      f'path "transit/verify/{key}/sha2-256" {{ capabilities = ["update"] }}']
        lines.append('path "auth/token/lookup-self" { capabilities = ["read"] }')
        if load_onboarding(args.project) and creatable is None:
            lines = AUTHORITY_ONBOARDING_POLICY_HCL.splitlines()  # C8 onboarding: read/hmac/verify by prefix; never create
        stack.vault("vault policy write authority-transit - <<'POLICY'\n" + "\n".join(lines) + "\nPOLICY\n", token=root)

    # DS-2b: the new organization's Protected-document PIN verifier key (document-pin-verifier-v1) is provisioned at its bootstrap too.
    new_pin_key = new_key.removesuffix("-" + KEY_PURPOSE) + "-document-pin-verifier-v1"
    keys = sorted(set(existing) | {new_key, new_pin_key})
    write_policy(keys, {new_key, new_pin_key})
    try:
        result = run("seed-acceptance")
        print((result.stdout + result.stderr).strip())
    finally:
        write_policy(keys, None)  # always return to read/hmac/verify only
    if result.returncode != 0:
        raise DevStackError(f"seed-acceptance failed ({result.returncode}); the Authority Vault policy is back to read/hmac/verify only")
    authority = stack.custody["authority_vault_token"]
    for key in keys:
        stack.vault(f"vault read -format=json transit/keys/{key} >/dev/null", token=authority)
    for denied in (f"vault write transit/keys/{new_key}/config deletion_allowed=true", f"vault write -f transit/keys/{new_key}/rotate",
                   f"vault write transit/keys/{new_key} type=hmac key_size=32"):
        if stack.vault(denied + " >/dev/null 2>&1", token=authority, check=False).returncode == 0:
            raise DevStackError("the re-pinned Authority policy still allows: " + denied.split(" ")[2])
    print(f"[seed-acceptance] Authority Vault policy re-pinned to {len(keys)} organization keys (config, rotate, create denied)")


# --------------------------------------------------------------------------------------------------------------------
# C8 M2 Stage 3 (C-99): Platform Console activation on the persistent development stack (development procedure)
# --------------------------------------------------------------------------------------------------------------------

CONSOLE_FILE = "platform-console.json"  # separate custody file (credentials + Vault token); never part of custody.json
CONSOLE_POLICY = "platform-console-signing"
CONSOLE_MIGRATION = "20261031091021_PlatformOperatorApprovals"
CONSOLE_OPERATOR_ISSUER = "https://platform-operators.dev.enterpriseforms.invalid/"
# The three synthetic development operators (subjects, display names and Vault Transit key names are not secret; they are also
# listed in compose.dev-persistent.yaml). Each signs with its own non-exportable ECDSA P-256 key.
CONSOLE_OPERATORS = (
    ("dev-platform-operator-morgan", "Morgan Operator (synthetic)", "dev-platform-operator-key-morgan"),
    ("dev-platform-operator-quinn", "Quinn Operator (synthetic)", "dev-platform-operator-key-quinn"),
    ("dev-platform-operator-rowan", "Rowan Operator (synthetic)", "dev-platform-operator-key-rowan"),
)


def uuid7() -> uuid.UUID:
    """RFC 9562 UUIDv7 (48-bit Unix milliseconds, version 7, variant 10, random rest); uuid.uuid7 where Python provides it."""
    if hasattr(uuid, "uuid7"):
        return uuid.uuid7()
    value = (int(time.time() * 1000) & ((1 << 48) - 1)) << 80 | int.from_bytes(secrets.token_bytes(10), "big")
    value = (value & ~(0xF << 76)) | (0x7 << 76)
    value = (value & ~(0x3 << 62)) | (0x2 << 62)
    return uuid.UUID(int=value)


def load_console(project: str) -> dict | None:
    path = custody_dir(project) / CONSOLE_FILE
    return json.loads(path.read_text(encoding="utf-8")) if path.exists() else None


def console_env(project: str) -> dict:
    """Compose variables for the Authority's platform plane and the console, once `platform-console init` created the custody file."""
    console = load_console(project)
    if not console:
        return {}
    env = {
        "DEVSTACK_PLATFORM_OPERATORS_MODE": "SyntheticDevelopment",
        "DEVSTACK_PLATFORM_CONSOLE_ISSUER": console["console_issuer"],
        "DEVSTACK_PLATFORM_CONSOLE_AUDIENCE": console["console_audience"],
        "DEVSTACK_PLATFORM_CONSOLE_KEY": console["console_key_base64"],
        "DEVSTACK_OPERATOR_ASSERTION_ISSUER": console["assertion_issuer"],
        "DEVSTACK_OPERATOR_ASSERTION_AUDIENCE": console["assertion_audience"],
        "DEVSTACK_OPERATOR_ASSERTION_KEY": console["assertion_key_base64"],
    }
    if console.get("vault_token"):
        env["DEVSTACK_PLATFORM_CONSOLE_VAULT_TOKEN"] = console["vault_token"]
    return env


def authority_sql(stack: "Stack", sql: str) -> str:
    """Read-only query against AuthorityDb as its administrator (inside the container; the password comes from its environment)."""
    return stack.compose("exec", "-T", "authority-db", "sh", "-c",
                         'PGPASSWORD="$POSTGRES_PASSWORD" PGOPTIONS="-c default_transaction_read_only=on" psql -U "$POSTGRES_USER" -d "$POSTGRES_DB" -v ON_ERROR_STOP=1 -At -f -',
                         input_text=sql, timeout=60).stdout.strip()  # a SQL error fails the command (never read as "0")


def console_migration_applied(stack: "Stack") -> bool:
    # EF's history table keeps its default quoted column names ("MigrationId"), unlike the snake_case entity tables.
    return authority_sql(stack, f"SELECT count(*) FROM authority.ef_migrations_history WHERE \"MigrationId\" = '{CONSOLE_MIGRATION}';") == "1"


def platform_tool(stack: "Stack", request: dict) -> tuple[int, dict]:
    """The dev-seed image's platform bootstrap mode. Custodian private keys travel on stdin only; output never contains them."""
    result = stack.compose("run", "--rm", "--no-deps", "-T", "-e", "DEVSEED_MODE=operator-platform-bootstrap", "dev-seed",
                           input_text=json.dumps(request), check=False, timeout=300)
    text = result.stdout.strip()
    start = text.find("{")
    if start < 0:
        raise DevStackError(f"platform bootstrap tool failed ({result.returncode}): {result.stderr.strip()[-1200:]}")
    return result.returncode, json.loads(text[start:])


def verify_backup(directory: Path) -> dict:
    """Re-reads every archive of a backup: checksum equal to the manifest, archive readable end to end, same entry count."""
    manifest = json.loads((directory / "manifest.json").read_text(encoding="utf-8"))
    for entry in manifest["volumes"]:
        archive = directory / entry["file"]
        if sha256(archive) != entry["sha256"]:
            raise DevStackError(f"backup verification failed: checksum mismatch for {entry['file']}")
        with tarfile.open(archive, "r:gz") as handle:
            count = sum(1 for _ in handle)
        if count != entry["entries"]:
            raise DevStackError(f"backup verification failed: {entry['file']} has {count} entries, manifest says {entry['entries']}")
    print(f"[platform-console] backup verified: {len(manifest['volumes'])} archives, checksums and entry counts match ({directory})")
    return manifest


def vault_public_key_spki(stack: "Stack", key_name: str) -> str:
    data = json.loads(stack.vault(f"vault read -format=json transit/keys/{key_name}", token=stack.custody["vault_root_token"]).stdout)["data"]
    if data["type"] != "ecdsa-p256" or data["exportable"] or data.get("allow_plaintext_backup"):
        raise DevStackError(f"Vault key {key_name} has unexpected properties (type {data['type']}, exportable {data['exportable']})")
    pem = data["keys"]["1"]["public_key"]
    return "".join(line for line in pem.strip().splitlines() if not line.startswith("-----"))


def ensure_console_vault(stack: "Stack", console: dict) -> dict:
    """Per-operator keys (created once, never replaced), the exact-path signing policy, and the console's token."""
    root = stack.custody["vault_root_token"]
    keys = {}
    for _, _, key in CONSOLE_OPERATORS:
        if stack.vault(f"vault read transit/keys/{key} >/dev/null 2>&1", token=root, check=False).returncode != 0:
            stack.vault(f"vault write transit/keys/{key} type=ecdsa-p256 exportable=false allow_plaintext_backup=false >/dev/null", token=root)
            print(f"[platform-console] created non-exportable ECDSA P-256 Transit key {key}")
        keys[key] = vault_public_key_spki(stack, key)
    policy = "\n".join([*(f'path "transit/sign/{key}/sha2-256" {{ capabilities = ["update"] }}' for _, _, key in CONSOLE_OPERATORS),
                        'path "auth/token/lookup-self" { capabilities = ["read"] }'])
    stack.vault(f"vault policy write {CONSOLE_POLICY} - <<'POLICY'\n" + policy + "\nPOLICY\n", token=root)  # idempotent
    token = console.get("vault_token")
    accessor = None
    if token:
        lookup = stack.vault("vault token lookup -format=json", token=token, check=False)
        if lookup.returncode == 0:
            accessor = json.loads(lookup.stdout)["data"]["accessor"]
        else:
            print("[platform-console] the console's Vault token in custody is no longer valid; issuing a new one (no operator or organization state changes)")
            token = None
    if not token:
        created = json.loads(stack.vault(f"vault token create -orphan -no-default-policy -policy={CONSOLE_POLICY} -ttl=87600h "
                                         "-display-name=platform-console-dev -format=json", token=root).stdout)
        console["vault_token"] = created["auth"]["client_token"]
        accessor = created["auth"]["accessor"]
        write_private_json(custody_dir(stack.project) / CONSOLE_FILE, console)
    revoke_superseded_console_tokens(stack, accessor)
    verify_console_vault_isolation(stack, console)
    return keys


def revoke_superseded_console_tokens(stack: "Stack", current_accessor: str) -> None:
    """Exactly one console token stays valid: any other token issued for the console (display name) is revoked by accessor."""
    root = stack.custody["vault_root_token"]
    listed = stack.vault("vault list -format=json auth/token/accessors", token=root, check=False)
    accessors = json.loads(listed.stdout) if listed.returncode == 0 and listed.stdout.strip() else []
    revoked = 0
    for accessor in accessors:
        if accessor == current_accessor:
            continue
        info = stack.vault(f"vault token lookup -format=json -accessor {accessor}", token=root, check=False)
        if info.returncode != 0:
            continue
        data = json.loads(info.stdout)["data"]
        if data.get("display_name") == "token-platform-console-dev" and CONSOLE_POLICY in (data.get("policies") or []):
            stack.vault(f"vault token revoke -accessor {accessor} >/dev/null", token=root)
            revoked += 1
    if revoked:
        print(f"[platform-console] revoked {revoked} superseded console Vault token(s); one console token remains valid")


def verify_console_vault_isolation(stack: "Stack", console: dict) -> None:
    """The console token signs with the three operator keys only; it cannot read or manage them or use any organization key; the
    Authority's token cannot sign with an operator key."""
    token = console["vault_token"]
    probe = base64.b64encode(b"enterpriseforms platform console isolation probe").decode()
    for _, _, key in CONSOLE_OPERATORS:
        signed = json.loads(stack.vault(f"vault write -format=json transit/sign/{key}/sha2-256 input={probe} marshaling_algorithm=jws", token=token).stdout)
        if not signed["data"]["signature"].startswith("vault:v1:"):
            raise DevStackError(f"unexpected signature form from {key}")
    state = load_state(stack.project)
    organization_key = (state.get("organization_key") or {}).get("key_name", "org-00000000000000000000000000000000-row-integrity-v1")
    denied = [
        f"vault read transit/keys/{CONSOLE_OPERATORS[0][2]}",
        f"vault write -f transit/keys/{CONSOLE_OPERATORS[0][2]}/rotate",
        f"vault write transit/keys/{CONSOLE_OPERATORS[0][2]}/config deletion_allowed=true",
        f"vault write transit/keys/console-new-key type=ecdsa-p256",
        f"vault write transit/hmac/{organization_key}/sha2-256 input={probe}",
        f"vault write transit/sign/{PROBE_KEY}/sha2-256 input={probe}",
        f"vault read transit/export/signing-key/{CONSOLE_OPERATORS[0][2]}",
        "vault policy read authority-transit",
    ]
    for command in denied:
        if stack.vault(command + " >/dev/null 2>&1", token=token, check=False).returncode == 0:
            raise DevStackError("the console's Vault token is allowed: " + command.split(" ")[2])
    authority = stack.custody["authority_vault_token"]
    if stack.vault(f"vault write transit/sign/{CONSOLE_OPERATORS[0][2]}/sha2-256 input={probe} >/dev/null 2>&1", token=authority, check=False).returncode == 0:
        raise DevStackError("the Authority's Vault token can sign with an operator key")
    print("[platform-console] Vault isolation verified: console token = sign with its 3 operator keys only; no read/rotate/config/export/create, no organization key; Authority token cannot sign with operator keys")


def platform_status(stack: "Stack") -> dict:
    code, status = platform_tool(stack, {"action": "status"})
    if code != 0 or "error_code" in status:
        raise DevStackError(f"platform status refused: {status.get('error_code')} {status.get('detail') or ''}")
    return status


def print_platform_status(status: dict) -> None:
    journal = status["journal"]
    print(f"Mode         : {status['mode']}  operational={status['operational']}  active operators={status['active_operator_count']}  recovery ceremony allowed={status['recovery_ceremony_allowed']}")
    print(f"Journal      : revision {journal['revision']}  pending archive {journal['pending_archive_entries']}  quarantined={journal['quarantined']}  gate refusal={status.get('journal_gate_refusal') or 'none'}")
    print(f"Assurance    : {status['evidence_assurance']}")
    for o in status["operators"]:
        print(f"  {o['status']:9} {o['subject_identifier']:32} {o['display_name']:30} key {o.get('synthetic_key_identifier') or '-':34} {o['platform_operator_id']}")


def console_http(stack: "Stack", method: str, path: str, body: object | None = None, cookie: str | None = None, csrf: str | None = None) -> tuple[int, dict, str | None]:
    """One request to the console as a browser on its own origin would send it (cookie handled by hand: it is Secure + path-scoped)."""
    base = f"http://127.0.0.1:{stack.overrides.get('DEVSTACK_CONSOLE_PORT', '8092')}"
    request = urllib.request.Request(base + path, data=json.dumps(body).encode() if body is not None else None, method=method)
    request.add_header("Accept", "application/json")
    request.add_header("Origin", base)
    if body is not None:
        request.add_header("Content-Type", "application/json")
    if cookie:
        request.add_header("Cookie", cookie)
    if csrf:
        request.add_header("X-CSRF-Token", csrf)
    try:
        with urllib.request.urlopen(request, timeout=60) as response:
            text = response.read().decode("utf-8")
            set_cookie = response.headers.get("Set-Cookie")
            return response.status, (json.loads(text) if text else {}), set_cookie
    except urllib.error.HTTPError as error:
        text = error.read().decode("utf-8", errors="replace")
        try:
            parsed = json.loads(text) if text else {}
        except json.JSONDecodeError:
            parsed = {"raw": text[:300]}
        return error.code, parsed, None


def wait_console(stack: "Stack", seconds: int = 120) -> dict:
    deadline = time.monotonic() + seconds
    last: dict = {}
    while time.monotonic() < deadline:
        try:
            status, body, _ = console_http(stack, "GET", "/console-api/health/ready")
            last = body
            if status == 200:
                return body
        except (urllib.error.URLError, ConnectionError, TimeoutError):
            pass
        time.sleep(2)
    raise DevStackError(f"the Platform Console did not become ready within {seconds}s: {last}")


def verify_console_sessions(stack: "Stack", expected: dict) -> list[dict]:
    """Signs in each synthetic operator through the console, checks the bound identity against the registry, and signs out."""
    results = []
    for subject, _, key in CONSOLE_OPERATORS:
        status, body, set_cookie = console_http(stack, "POST", "/console-api/v1/session/development-login", {"subjectIdentifier": subject})
        if status != 200 or not set_cookie:
            raise DevStackError(f"console sign-in of {subject} failed: {status} {body}")
        cookie = set_cookie.split(";")[0]
        if body["subjectIdentifier"] != subject or body["platformOperatorId"] != expected[subject]:
            raise DevStackError(f"console session of {subject} is bound to the wrong operator: {body.get('subjectIdentifier')} {body.get('platformOperatorId')}")
        status, me, _ = console_http(stack, "GET", "/console-api/v1/operator/me", cookie=cookie)
        if status != 200 or me["operator"]["syntheticKeyIdentifier"] != key or me["operator"]["status"] != "Active":
            raise DevStackError(f"console /operator/me for {subject} failed: {status} {me}")
        status, _, _ = console_http(stack, "POST", "/console-api/v1/session/sign-out", {}, cookie=cookie, csrf=body["csrfToken"])
        if status != 204:
            raise DevStackError(f"console sign-out of {subject} failed: {status}")
        status, _, _ = console_http(stack, "GET", "/console-api/v1/operator/me", cookie=cookie)
        if status != 401:
            raise DevStackError(f"a signed-out console session of {subject} still works ({status})")
        results.append({"subject": subject, "platform_operator_id": body["platformOperatorId"], "permissions": body["permissions"], "signed_out": True})
        print(f"[platform-console] {subject}: signed in (operator {body['platformOperatorId']}), registry key {key} confirmed, signed out, session invalid afterwards")
    return results


def cmd_platform_console(args) -> None:
    stack = Stack(args.project, load_custody(args.project))
    if stack.vault_status() != "unsealed":
        raise DevStackError("vault is not unsealed; run `devstack.py up` first")
    if args.action == "status":
        stack.compose("build", "dev-seed", timeout=1800)
        print_platform_status(platform_status(stack))
        console = load_console(args.project)
        print(f"Console      : {'configured' if console else 'not initialized (run `devstack.py platform-console init`)'}; {stack.web_base().rsplit(':', 1)[0]}:{stack.overrides.get('DEVSTACK_CONSOLE_PORT', '8092')}")
        if console:
            try:
                print("Health       :", json.dumps(wait_console(stack, 10)))
            except DevStackError as error:
                print("Health       :", error)
        return

    # ---- init (idempotent; never overwrites operator or organization state) ----------------------------------------------
    state = load_state(args.project)
    record = state.get("platform_console") or {}
    if len(load_approvers(args.project)) < 2:
        raise DevStackError("the recovery ceremony needs the DR-C7-3 synthetic custodian keys; run `devstack.py security-admin enable-approvals` first")
    evidence: dict = {"project": args.project, "started_on": dt.datetime.now(dt.timezone.utc).isoformat(), "git_commit": run(["git", "rev-parse", "HEAD"], cwd=REPO).stdout.strip()}

    migrated = console_migration_applied(stack)
    if not migrated or not record.get("backup"):
        # 1-2. Backup, then verify it, BEFORE any change.
        backups_before = set(backup_root(args.project).glob("*")) if backup_root(args.project).exists() else set()
        cmd_backup(args)
        created = sorted(set(backup_root(args.project).glob("*")) - backups_before)
        if len(created) != 1:
            raise DevStackError("could not identify the backup just taken; nothing was changed")
        manifest = verify_backup(created[0])
        if not args.skip_restore_test:
            print("[platform-console] restoring the backup into a disposable project to prove it opens (restore-test) ...")
            cmd_restore_test(argparse.Namespace(project=args.project, backup_dir=str(created[0]), keep=False))
        record["backup"] = {"directory": str(created[0]), "volumes": len(manifest["volumes"]), "restore_tested": not args.skip_restore_test}
        state["platform_console"] = record
        save_state(args.project, state)
        stack = Stack(args.project, load_custody(args.project))
    else:
        print(f"[platform-console] migration already applied and backup recorded ({record['backup']['directory']}); not taking another backup")
    evidence["backup"] = record["backup"]

    # 3. Additive migration (idempotent EF migration run by the one-shot authority-migrate container).
    stack.compose("build", "authority", "platform-console", "platform-console-web", "dev-seed", timeout=3600)
    if not migrated:
        stack.compose("up", "--no-deps", "--force-recreate", "--exit-code-from", "authority-migrate", "authority-migrate", timeout=900)
        if not console_migration_applied(stack):
            raise DevStackError(f"migration {CONSOLE_MIGRATION} is not recorded after authority-migrate; stopping")
        print(f"[platform-console] AuthorityDb migration {CONSOLE_MIGRATION} applied (additive)")
    evidence["migration"] = {"name": CONSOLE_MIGRATION, "applied_now": not migrated}

    # 4. Isolated console credentials (own issuer, audience and 256-bit key each; never printed).
    console_path = custody_dir(args.project) / CONSOLE_FILE
    console = load_console(args.project)
    if console is None:
        console = {
            "purpose": "DEVELOPMENT ONLY Platform Console credentials (C8 M2 Stage 3, C-99). Never commit.",
            "console_issuer": "enterpriseforms-platform-console-dev",
            "console_audience": "authorization-authority-platform",
            "console_key_base64": base64.b64encode(secrets.token_bytes(32)).decode("ascii"),
            "assertion_issuer": CONSOLE_OPERATOR_ISSUER,
            "assertion_audience": "authorization-authority-platform-operator",
            "assertion_key_base64": base64.b64encode(secrets.token_bytes(32)).decode("ascii"),
            "vault_token": None,
        }
        write_private_json(console_path, console)
        print(f"[platform-console] generated the console credential and operator-assertion key in {console_path} (owner-only ACL; never printed)")
    else:
        print(f"[platform-console] console credentials already in custody ({console_path}); reusing them")

    # 5. Vault: one key per operator, exact-path signing policy, console token; isolation proven.
    public_keys = ensure_console_vault(stack, console)
    evidence["vault"] = {"keys": sorted(public_keys), "policy": CONSOLE_POLICY, "isolation_verified": True}

    # Authority with the platform plane enabled (its credentials from custody; Vault, data and the business services untouched).
    stack = Stack(args.project, load_custody(args.project))
    stack.compose("up", "-d", "--no-deps", "--force-recreate", "--wait", "--wait-timeout", "300", "authority", timeout=900)
    print("[platform-console] authority recreated with the platform plane (SyntheticDevelopment) and the console credentials")

    # 6. The approved bootstrap ceremony registers the three operators -- only when fewer than two are active.
    status = platform_status(stack)
    registered = {o["subject_identifier"]: o for o in status["operators"]}
    wanted = {subject: (name, key) for subject, name, key in CONSOLE_OPERATORS}
    present = [s for s in wanted if s in registered]
    if len(present) == len(wanted):
        for subject, (_, key) in wanted.items():
            row = registered[subject]
            if row["issuer_uri"] != CONSOLE_OPERATOR_ISSUER or row.get("synthetic_key_identifier") != key:
                raise DevStackError(f"registered operator {subject} does not match the expected issuer/key; nothing changed")
        print("[platform-console] the three synthetic operators are already registered; no ceremony needed")
    elif present or status["active_operator_count"] >= 2:
        raise DevStackError(f"the registry already holds other or partial operators ({sorted(registered)}); refusing to change it. "
                            "Inspect with `devstack.py platform-console status`; nothing changed")
    else:
        operation_id = str(uuid7())  # the Authority requires a UUIDv7 chosen for this ceremony
        request = {
            "action": "bootstrap", "operation_id": operation_id,
            "operators": [{"issuer_uri": CONSOLE_OPERATOR_ISSUER, "subject_identifier": subject, "display_name": name, "evidence_kind": "SyntheticDevelopmentJws",
                           "synthetic_key_identifier": key, "synthetic_public_key_base64": public_keys[key]} for subject, name, key in CONSOLE_OPERATORS],
            "justification": "C-99: first synthetic Platform Operators of the persistent development stack (Stage 3, Development/Testing only)",
            "incident_reference": "DEV-C8-M2-STAGE3",
        }
        code, preview = platform_tool(stack, request)
        if code != 0 or "error_code" in preview or not preview.get("eligible"):
            raise DevStackError(f"bootstrap dry run refused: {preview.get('error_code') or preview.get('refusal_code')} {preview.get('detail') or preview.get('refusal_detail') or ''}")
        print(f"[platform-console] ceremony dry run: {len(request['operators'])} operators, statement sha256 {preview['approval_statement_sha256']}, approvals {preview['required_approvals']} x {preview['approval_assurance']}")
        if not args.execute:
            print("[platform-console] dry run only. Re-run with --execute to register the operators (two synthetic custodian approvals).")
            return
        request["execute"] = True
        request["approvers"] = [{"approver_id": a["approver_id"], "private_key_pkcs8_base64": a["private_key_pkcs8_base64"]} for a in load_approvers(args.project)[:2]]
        code, outcome = platform_tool(stack, request)
        if code != 0 or "error_code" in outcome:
            raise DevStackError(f"bootstrap refused: {outcome.get('error_code')} {outcome.get('detail') or ''}; nothing changed")
        print(f"[platform-console] ceremony executed (operation {operation_id}); journal archive state {outcome.get('journal_archive_state')}")
        evidence["ceremony"] = {"operation_id": operation_id, "statement_sha256": preview["approval_statement_sha256"]}

    # 7. Verify permissions and journal checkpoint integrity (archive probe at head+1 = no rollback; everything anchored).
    deadline = time.monotonic() + 120
    while True:
        status = platform_status(stack)
        if status["journal"]["pending_archive_entries"] == 0 or time.monotonic() > deadline:
            break
        time.sleep(3)
    print_platform_status(status)
    active = {o["subject_identifier"]: o["platform_operator_id"] for o in status["operators"] if o["status"] == "Active"}
    if any(subject not in active for subject in wanted) or status["journal"]["quarantined"] or status.get("journal_gate_refusal") or status["journal"]["pending_archive_entries"] != 0 or not status["operational"]:
        raise DevStackError("platform plane verification failed (operators not active, journal quarantined, gate refused or events not anchored)")
    evidence["platform"] = {"active_operators": active, "journal_revision": status["journal"]["revision"], "pending_archive_entries": 0, "gate_refusal": None}

    # 8. Start the console and prove sessions are bound to the registered operators.
    stack = Stack(args.project, load_custody(args.project))
    stack.compose("up", "-d", "--no-deps", "--force-recreate", "--wait", "--wait-timeout", "300", "platform-console", "platform-console-web", timeout=900)
    evidence["health"] = wait_console(stack)
    evidence["sessions"] = verify_console_sessions(stack, active)
    record.update({"activated_on": dt.datetime.now(dt.timezone.utc).isoformat(), "operators": active, "migration": CONSOLE_MIGRATION})
    state = load_state(args.project)
    state["platform_console"] = record
    save_state(args.project, state)
    evidence["finished_on"] = dt.datetime.now(dt.timezone.utc).isoformat()
    write_evidence(args.project, "platform-console-init", evidence)
    print(f"[platform-console] BFF ready: http://127.0.0.1:{stack.overrides.get('DEVSTACK_CONSOLE_PORT', '8092')}/console-api (synthetic development operators; not two-person evidence)")
    print(f"[platform-console] web app: http://127.0.0.1:{stack.overrides.get('DEVSTACK_CONSOLE_WEB_PORT', '8095')}/platform/sign-in")


# --------------------------------------------------------------------------------------------------------------------
# C8 onboarding (C-104): organization onboarding and key custody on the persistent development stack (development procedure)
# --------------------------------------------------------------------------------------------------------------------

ONBOARDING_FILE = "organization-key-custody.json"  # separate custody file (custody credential); never part of custody.json
ONBOARDING_MIGRATION = "20261101131420_OrganizationOnboarding"
CUSTODY_POLICY = "organization-key-custody"
# The dedicated custody credential: create a key, nothing else. Vault authorizes a Transit key create as `update`, so the grant is
# `update` on exactly one path segment (transit/keys/<name>, never .../rotate, .../config or .../trim) with parameters pinned to a
# non-exportable 256-bit HMAC key; re-creating an existing key changes nothing; no read, export, delete or signing. lookup-self lets a
# re-run confirm the token is still valid. Residual: a created key's name is not forced to start with org- (it is unusable regardless).
CUSTODY_POLICY_HCL = "\n".join((
    'path "transit/keys/+" {',
    '  capabilities = ["update"]',
    '  allowed_parameters = { "type" = ["hmac"], "key_size" = ["32"], "exportable" = ["false"], "allow_plaintext_backup" = ["false"] }',
    '}',
    'path "auth/token/lookup-self" { capabilities = ["read"] }',
))
# The Authority reads, HMACs and verifies with organization keys and creates none: new keys come from custody, so no per-key policy
# widening by root custody is needed any more for onboarded organizations.
AUTHORITY_ONBOARDING_POLICY_HCL = "\n".join((
    'path "transit/keys/org-*" { capabilities = ["read"] }',
    'path "transit/hmac/org-*" { capabilities = ["update"] }',
    'path "transit/verify/org-*" { capabilities = ["update"] }',
    'path "auth/token/lookup-self" { capabilities = ["read"] }',
))
ONBOARDING_KEY_PATTERN = re.compile(r"^org-[0-9a-f]{32}-row-integrity-v1$")


def load_onboarding(project: str) -> dict | None:
    path = custody_dir(project) / ONBOARDING_FILE
    return json.loads(path.read_text(encoding="utf-8")) if path.exists() else None


def onboarding_env(project: str) -> dict:
    """Compose variables for Platform Console onboarding, once `onboarding init` created the custody file."""
    onboarding = load_onboarding(project)
    return {"DEVSTACK_ONBOARDING_IDENTITY_ISSUER": onboarding["identity_issuer"]} if onboarding else {}


def onboarding_migration_applied(stack: "Stack") -> bool:
    return authority_sql(stack, f"SELECT count(*) FROM authority.ef_migrations_history WHERE \"MigrationId\" = '{ONBOARDING_MIGRATION}';") == "1"


def onboarding_tool(stack: "Stack", request: dict) -> tuple[int, dict]:
    """The dev-seed image's onboarding mode (operator plane, read-only key custody status; persona merge)."""
    result = stack.compose("run", "--rm", "--no-deps", "-T", "-e", "DEVSEED_MODE=operator-onboarding", "dev-seed", input_text=json.dumps(request), check=False, timeout=300)
    text = result.stdout.strip()
    start = text.find("{")
    if start < 0:
        raise DevStackError(f"onboarding tool failed ({result.returncode}): {result.stderr.strip()[-1200:]}")
    return result.returncode, json.loads(text[start:])


def vault_denied(stack: "Stack", script: str, token: str) -> bool:
    result = stack.vault(script + " 2>&1", token=token, check=False)
    return result.returncode != 0 and "permission denied" in (result.stdout + result.stderr).lower()


def existing_organization_keys(stack: "Stack") -> list[str]:
    rows = authority_sql(stack, "SELECT provider_key_name FROM authority.integrity_key_registrations ORDER BY provider_key_name;")
    return [r for r in rows.splitlines() if ONBOARDING_KEY_PATTERN.match(r)]


def ensure_custody_vault(stack: "Stack", onboarding: dict) -> dict:
    """The custody policy and token (created once; a superseded token is revoked); the Authority policy switched to read/hmac/verify by prefix."""
    root = stack.custody["vault_root_token"]
    stack.vault(f"vault policy write {CUSTODY_POLICY} - <<'POLICY'\n{CUSTODY_POLICY_HCL}\nPOLICY\n", token=root)
    token = onboarding.get("custody_token")
    if not token or stack.vault("vault token lookup >/dev/null 2>&1", token=token, check=False).returncode != 0:
        created = json.loads(stack.vault(f"vault token create -orphan -no-default-policy -policy={CUSTODY_POLICY} -ttl=87600h -display-name=organization-key-custody-dev -format=json", token=root).stdout)["auth"]
        if onboarding.get("custody_accessor"):
            stack.vault(f"vault token revoke -accessor {onboarding['custody_accessor']} >/dev/null 2>&1 || true", token=root, check=False)
        onboarding["custody_token"], onboarding["custody_accessor"] = created["client_token"], created["accessor"]
        print("[onboarding] created the organization key custody token (policy organization-key-custody: create new org keys only)")
    stack.vault(f"vault policy write authority-transit - <<'POLICY'\n{AUTHORITY_ONBOARDING_POLICY_HCL}\nPOLICY\n", token=root)
    print("[onboarding] Authority Vault policy: read/hmac/verify on organization keys by prefix; create, update, rotate and config denied")
    return onboarding


def verify_custody_isolation(stack: "Stack", onboarding: dict) -> dict:
    """Proves the two credentials stay narrow (no key is created by this check)."""
    keys = existing_organization_keys(stack)
    if not keys:
        raise DevStackError("no registered organization key found to verify against; nothing was concluded")
    existing = keys[0]
    probe = f"org-{uuid.uuid4().hex}-row-integrity-v1"
    custody, authority = onboarding["custody_token"], stack.custody["authority_vault_token"]
    for key in keys:
        stack.vault(f"vault read -format=json transit/keys/{key} >/dev/null", token=authority)
    checks = {
        "authority cannot create a key": vault_denied(stack, f"vault write transit/keys/{probe} type=hmac key_size=32", authority),
        "authority cannot rotate a key": vault_denied(stack, f"vault write -f transit/keys/{existing}/rotate", authority),
        "authority cannot reconfigure a key": vault_denied(stack, f"vault write transit/keys/{existing}/config deletion_allowed=true", authority),
        "custody cannot read a key": vault_denied(stack, f"vault read transit/keys/{existing}", custody),
        "custody cannot sign": vault_denied(stack, f"vault write transit/hmac/{existing}/sha2-256 input=AAAA", custody),
        "custody cannot make a key exportable": vault_denied(stack, f"vault write transit/keys/{existing} exportable=true", custody),
        "custody cannot create a non-HMAC key": vault_denied(stack, f"vault write transit/keys/{probe} type=aes256-gcm96", custody),
        "custody cannot rotate a key": vault_denied(stack, f"vault write -f transit/keys/{existing}/rotate", custody),
        "custody cannot reconfigure a key": vault_denied(stack, f"vault write transit/keys/{existing}/config deletion_allowed=true", custody),
        "custody cannot export": vault_denied(stack, f"vault read transit/export/hmac-key/{existing}", custody),
        "custody cannot write policies": vault_denied(stack, f"vault policy write {CUSTODY_POLICY} - <<'POLICY'\npath \"*\" {{ capabilities = [\"sudo\"] }}\nPOLICY", custody),
    }
    before = json.loads(stack.vault(f"vault read -format=json transit/keys/{existing}", token=authority).stdout)["data"]
    stack.vault(f"vault write transit/keys/{existing} type=hmac key_size=32 >/dev/null", token=custody)  # re-create: must change nothing
    after = json.loads(stack.vault(f"vault read -format=json transit/keys/{existing}", token=authority).stdout)["data"]
    checks["custody re-creating an existing key changes nothing"] = (before["latest_version"], before["exportable"], before.get("deletion_allowed")) == (after["latest_version"], after["exportable"], after.get("deletion_allowed"))
    failed = [name for name, ok in checks.items() if not ok]
    if failed:
        raise DevStackError("Vault isolation check failed: " + "; ".join(failed))
    print(f"[onboarding] Vault isolation verified ({len(checks)} denials, {len(keys)} existing organization keys still readable by the Authority)")
    return {"checks": sorted(checks), "existing_keys_readable": len(keys)}


def cmd_onboarding(args) -> None:
    stack = Stack(args.project, load_custody(args.project))
    if stack.vault_status() != "unsealed":
        raise DevStackError("vault is not unsealed; run `devstack.py up` first")
    if args.action == "status":
        onboarding = load_onboarding(args.project)
        print(f"Onboarding   : {'configured (issuer ' + onboarding['identity_issuer'] + ')' if onboarding else 'not initialized (run `devstack.py onboarding init`)'}")
        print(f"Migration    : {ONBOARDING_MIGRATION} {'applied' if onboarding_migration_applied(stack) else 'NOT applied'}")
        if onboarding_migration_applied(stack):
            print("Requests     :", authority_sql(stack, "SELECT coalesce(string_agg(onboarding_state_name || '=' || n, ', '), 'none') FROM (SELECT onboarding_state_name, count(*) n FROM authority.organization_onboarding_requests GROUP BY 1) s;"))
        return

    if args.action == "provision-key":
        onboarding = load_onboarding(args.project)
        if not onboarding:
            raise DevStackError("onboarding is not initialized; run `devstack.py onboarding init` first")
        if not args.request_id:
            raise DevStackError("--request-id is required")
        request_id = str(uuid.UUID(args.request_id))
        stack.compose("build", "dev-seed", timeout=1800)
        code, status = onboarding_tool(stack, {"action": "key-custody", "request_id": request_id})
        if code != 0 or "error_code" in status:
            raise DevStackError(f"key custody status refused: {status.get('error_code')} {status.get('detail') or ''}")
        key = status["key_name"]
        print(f"[onboarding] request {request_id}: state {status['state']}, key {key}, key status {status['key_status']}, custody deadline {status.get('key_custody_expires_on')}")
        if not ONBOARDING_KEY_PATTERN.match(key):
            raise DevStackError("the Authority named an unexpected key; nothing was created")
        if status["key_status"] == "Ready":
            print("[onboarding] the key is already provisioned; nothing to do")
            return
        if not status["provision_allowed"]:
            raise DevStackError("this request does not allow key provisioning now (not approved, expired or closed); nothing was created")
        if not args.execute:
            print("[onboarding] dry run only. Re-run with --execute to create this one non-exportable HMAC key with the custody credential.")
            return
        stack.vault(f"vault write transit/keys/{key} type=hmac key_size=32 exportable=false allow_plaintext_backup=false >/dev/null", token=onboarding["custody_token"])
        code, after = onboarding_tool(stack, {"action": "key-custody", "request_id": request_id})
        if code != 0 or after.get("key_status") != "Ready":
            raise DevStackError(f"the Authority does not see a usable key after provisioning: {after}")
        write_evidence(args.project, "onboarding-provision-key", {"request_id": request_id, "key_name": key, "created_on": dt.datetime.now(dt.timezone.utc).isoformat(), "authority_key_status": after["key_status"]})
        print("[onboarding] key provisioned by custody; the Authority reports it Ready. An operator can now initialize the organization in the Platform Console.")
        return

    if args.action == "personas":
        if not args.request_id:
            raise DevStackError("--request-id is required")
        request_id = str(uuid.UUID(args.request_id))
        rows = authority_sql(stack, "SELECT r.reserved_organization_id || '|' || replace(r.organization_display_name, '|', '/') || '|' || b.authority_user_id || '|' || b.identity_subject_identifier || '|' || replace(o.owner_display_name_hint, '|', '/') "
                                    "FROM authority.organization_onboarding_requests r JOIN authority.identity_bindings b ON b.organization_onboarding_request_id = r.organization_onboarding_request_id "
                                    "JOIN authority.organization_onboarding_owners o ON o.organization_onboarding_request_id = r.organization_onboarding_request_id AND o.reserved_authority_user_id = b.authority_user_id "
                                    f"WHERE r.organization_onboarding_request_id = '{request_id}' AND r.onboarding_state_name = 'Initialized' ORDER BY o.owner_ordinal_number;")
        owners = [r.split("|") for r in rows.splitlines() if r]
        if not owners:
            raise DevStackError("no initialized organization for this request (initialize it in the Platform Console first)")
        stack.compose("build", "dev-seed", timeout=1800)
        code, merged = onboarding_tool(stack, {"action": "personas", "organization_id": owners[0][0], "organization_display_name": owners[0][1],
                                               "owners": [{"authority_user_id": o[2], "subject_identifier": o[3], "display_name": o[4]} for o in owners]})
        if code != 0:
            raise DevStackError(f"persona merge failed: {merged}")
        print(f"[onboarding] {merged['added']} development login personas added for '{owners[0][1]}' (persona keys onb-<subject>); existing personas unchanged")
        return

    # ---- init (idempotent; never changes organization data) --------------------------------------------------------------
    if not load_console(args.project):
        raise DevStackError("the Platform Console is not initialized; run `devstack.py platform-console init --execute` first")
    state = load_state(args.project)
    record = state.get("onboarding") or {}
    evidence: dict = {"project": args.project, "started_on": dt.datetime.now(dt.timezone.utc).isoformat(), "git_commit": run(["git", "rev-parse", "HEAD"], cwd=REPO).stdout.strip()}
    migrated = onboarding_migration_applied(stack)
    if not migrated or not record.get("backup"):
        backups_before = set(backup_root(args.project).glob("*")) if backup_root(args.project).exists() else set()
        cmd_backup(args)
        created = sorted(set(backup_root(args.project).glob("*")) - backups_before)
        if len(created) != 1:
            raise DevStackError("could not identify the backup just taken; nothing was changed")
        manifest = verify_backup(created[0])
        if not args.skip_restore_test:
            print("[onboarding] restoring the backup into a disposable project to prove it opens (restore-test) ...")
            cmd_restore_test(argparse.Namespace(project=args.project, backup_dir=str(created[0]), keep=False))
        record["backup"] = {"directory": str(created[0]), "volumes": len(manifest["volumes"]), "restore_tested": not args.skip_restore_test}
        state["onboarding"] = record
        save_state(args.project, state)
        stack = Stack(args.project, load_custody(args.project))
    else:
        print(f"[onboarding] migration already applied and backup recorded ({record['backup']['directory']}); not taking another backup")
    evidence["backup"] = record["backup"]

    stack.compose("build", "authority", "api", "worker", "platform-console", "platform-console-web", "dev-seed", timeout=3600)
    if not migrated:
        stack.compose("up", "--no-deps", "--force-recreate", "--exit-code-from", "authority-migrate", "authority-migrate", timeout=900)
        if not onboarding_migration_applied(stack):
            raise DevStackError(f"migration {ONBOARDING_MIGRATION} is not recorded after authority-migrate; stopping")
        print(f"[onboarding] AuthorityDb migration {ONBOARDING_MIGRATION} applied (additive; no existing row changed)")
    evidence["migration"] = {"name": ONBOARDING_MIGRATION, "applied_now": not migrated}

    onboarding_path = custody_dir(args.project) / ONBOARDING_FILE
    onboarding = load_onboarding(args.project) or {
        "purpose": "DEVELOPMENT ONLY organization key custody credential and onboarding settings (C8 onboarding, C-104). Never commit.",
        "identity_issuer": stack.env_file_value("TEST_IDP_ISSUER"),
        "custody_token": None,
        "custody_accessor": None,
    }
    onboarding = ensure_custody_vault(stack, onboarding)
    write_private_json(onboarding_path, onboarding)
    evidence["vault"] = verify_custody_isolation(stack, onboarding)

    # Authority (onboarding issuer from custody), business API/worker (team picker hint) and the console (BFF + web) recreated; data untouched.
    stack = Stack(args.project, load_custody(args.project))
    stack.compose("up", "-d", "--no-deps", "--force-recreate", "--wait", "--wait-timeout", "300", "authority", timeout=900)
    stack.compose("up", "-d", "--no-deps", "--force-recreate", "--wait", "--wait-timeout", "300", "api", "worker", "platform-console", "platform-console-web", timeout=900)
    wait_console(stack)
    subject = CONSOLE_OPERATORS[0][0]
    status, body, set_cookie = console_http(stack, "POST", "/console-api/v1/session/development-login", {"subjectIdentifier": subject})
    if status != 200 or not set_cookie:
        raise DevStackError(f"console sign-in of {subject} failed: {status} {body}")
    cookie = set_cookie.split(";")[0]
    status, page, _ = console_http(stack, "GET", "/console-api/v1/organization-onboarding", cookie=cookie)
    console_http(stack, "POST", "/console-api/v1/session/sign-out", {}, cookie=cookie, csrf=body["csrfToken"])
    if status != 200 or page.get("approvedIdentityIssuers") != [onboarding["identity_issuer"]]:
        raise DevStackError(f"onboarding is not available through the console: {status} {page}")
    evidence["console"] = {"approved_identity_issuers": page["approvedIdentityIssuers"], "requests": page["totalCount"]}
    record.update({"activated_on": dt.datetime.now(dt.timezone.utc).isoformat(), "migration": ONBOARDING_MIGRATION})
    state = load_state(args.project)
    state["onboarding"] = record
    save_state(args.project, state)
    evidence["finished_on"] = dt.datetime.now(dt.timezone.utc).isoformat()
    write_evidence(args.project, "onboarding-init", evidence)
    print(f"[onboarding] ready: http://127.0.0.1:{stack.overrides.get('DEVSTACK_CONSOLE_WEB_PORT', '8095')}/platform/onboarding (synthetic operators; owners from {onboarding['identity_issuer']})")


OWNER_RECOVERY_MIGRATION = "20261101221445_OwnerRecovery"


def owner_recovery_migration_applied(stack: "Stack") -> bool:
    return authority_sql(stack, f"SELECT count(*) FROM authority.ef_migrations_history WHERE \"MigrationId\" = '{OWNER_RECOVERY_MIGRATION}';") == "1"


def organization_census(stack: "Stack") -> dict:
    """Counts that owner-recovery activation must leave unchanged (organizations, memberships, role edges, operators, records)."""
    return {
        "organizations": authority_sql(stack, "SELECT count(*) FROM authority.organization_authorization_states;"),
        "identity_bindings": authority_sql(stack, "SELECT count(*) FROM authority.identity_bindings;"),
        "active_edges": authority_sql(stack, "SELECT count(*) FROM authority.authority_relationship_edges WHERE relationship_removed_on IS NULL;"),
        "owner_edges": authority_sql(stack, "SELECT count(*) FROM authority.authority_relationship_edges WHERE relationship_removed_on IS NULL AND relationship_name = 'organization_owner';"),
        "platform_operators": authority_sql(stack, "SELECT count(*) FROM authority.platform_operators;"),
        "registered_records": authority_sql(stack, "SELECT count(*) FROM authority.authority_resources WHERE resource_type_name = 'form_record';"),
    }


def cmd_owner_recovery(args) -> None:
    """C8 owner recovery (C-105), Development/Testing only. `init` backs up and verifies the stack, applies the additive AuthorityDb
    migration, rebuilds the affected services and checks PG-075 through the console. It never opens a recovery case (recovering the
    existing single-owner development organization needs a separate explicit owner approval)."""
    stack = Stack(args.project, load_custody(args.project))
    if stack.vault_status() != "unsealed":
        raise DevStackError("vault is not unsealed; run `devstack.py up` first")
    if args.action == "status":
        applied = owner_recovery_migration_applied(stack)
        print(f"Migration    : {OWNER_RECOVERY_MIGRATION} {'applied' if applied else 'NOT applied'}")
        if applied:
            print("Cases        :", authority_sql(stack, "SELECT coalesce(string_agg(recovery_state_name || '=' || n, ', '), 'none') FROM (SELECT recovery_state_name, count(*) n FROM authority.organization_owner_recovery_cases GROUP BY 1) s;"))
        return

    if not load_onboarding(args.project):
        raise DevStackError("onboarding is not initialized; run `devstack.py onboarding init` first (owner recovery uses its approved issuer)")
    state = load_state(args.project)
    record = state.get("owner_recovery") or {}
    evidence: dict = {"project": args.project, "started_on": dt.datetime.now(dt.timezone.utc).isoformat(), "git_commit": run(["git", "rev-parse", "HEAD"], cwd=REPO).stdout.strip()}
    migrated = owner_recovery_migration_applied(stack)
    before = organization_census(stack)
    evidence["census_before"] = before
    if not migrated or not record.get("backup"):
        backups_before = set(backup_root(args.project).glob("*")) if backup_root(args.project).exists() else set()
        cmd_backup(args)
        created = sorted(set(backup_root(args.project).glob("*")) - backups_before)
        if len(created) != 1:
            raise DevStackError("could not identify the backup just taken; nothing was changed")
        manifest = verify_backup(created[0])
        if not args.skip_restore_test:
            print("[owner-recovery] restoring the backup into a disposable project to prove it opens (restore-test) ...")
            cmd_restore_test(argparse.Namespace(project=args.project, backup_dir=str(created[0]), keep=False))
        record["backup"] = {"directory": str(created[0]), "volumes": len(manifest["volumes"]), "restore_tested": not args.skip_restore_test}
        state["owner_recovery"] = record
        save_state(args.project, state)
        stack = Stack(args.project, load_custody(args.project))
    else:
        print(f"[owner-recovery] migration already applied and backup recorded ({record['backup']['directory']}); not taking another backup")
    evidence["backup"] = record["backup"]

    stack.compose("build", "authority", "api", "worker", "web", "platform-console", "platform-console-web", timeout=3600)
    if not migrated:
        stack.compose("up", "--no-deps", "--force-recreate", "--exit-code-from", "authority-migrate", "authority-migrate", timeout=900)
        if not owner_recovery_migration_applied(stack):
            raise DevStackError(f"migration {OWNER_RECOVERY_MIGRATION} is not recorded after authority-migrate; stopping")
        print(f"[owner-recovery] AuthorityDb migration {OWNER_RECOVERY_MIGRATION} applied (additive; no existing row changed)")
    evidence["migration"] = {"name": OWNER_RECOVERY_MIGRATION, "applied_now": not migrated}

    stack.compose("up", "-d", "--no-deps", "--force-recreate", "--wait", "--wait-timeout", "300", "authority", timeout=900)
    stack.compose("up", "-d", "--no-deps", "--force-recreate", "--wait", "--wait-timeout", "300", "api", "worker", "web", "platform-console", "platform-console-web", timeout=900)
    wait_console(stack)
    subject = CONSOLE_OPERATORS[0][0]
    status, body, set_cookie = console_http(stack, "POST", "/console-api/v1/session/development-login", {"subjectIdentifier": subject})
    if status != 200 or not set_cookie:
        raise DevStackError(f"console sign-in of {subject} failed: {status} {body}")
    cookie = set_cookie.split(";")[0]
    status, page, _ = console_http(stack, "GET", "/console-api/v1/owner-recovery", cookie=cookie)
    console_http(stack, "POST", "/console-api/v1/session/sign-out", {}, cookie=cookie, csrf=body["csrfToken"])
    if status != 200 or "waitingPeriodSeconds" not in page:
        raise DevStackError(f"owner recovery is not available through the console: {status} {page}")
    after = organization_census(stack)
    evidence["census_after"] = after
    if after != before:
        raise DevStackError(f"organization data changed during activation (before {before}, after {after}); investigate before using the stack")
    evidence["console"] = {"waiting_period_seconds": page["waitingPeriodSeconds"], "cases": page["totalCount"]}
    record.update({"activated_on": dt.datetime.now(dt.timezone.utc).isoformat(), "migration": OWNER_RECOVERY_MIGRATION})
    state = load_state(args.project)
    state["owner_recovery"] = record
    save_state(args.project, state)
    evidence["finished_on"] = dt.datetime.now(dt.timezone.utc).isoformat()
    write_evidence(args.project, "owner-recovery-init", evidence)
    print(f"[owner-recovery] data unchanged: {after}")
    print(f"[owner-recovery] ready: http://127.0.0.1:{stack.overrides.get('DEVSTACK_CONSOLE_WEB_PORT', '8095')}/platform/recovery (waiting period {page['waitingPeriodSeconds']} s; synthetic operators; no case opened)")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--project", default=os.environ.get("DEVSTACK_PROJECT", DEFAULT_PROJECT))
    commands = parser.add_subparsers(dest="command", required=True)
    for name, handler in (("init", cmd_init), ("up", cmd_up), ("unseal", cmd_unseal), ("stop", cmd_stop), ("status", cmd_status),
                          ("backup", cmd_backup), ("verify-persistence", cmd_verify_persistence), ("verify-workflow", cmd_verify_workflow),
                          ("prepare-acceptance", cmd_prepare_acceptance)):
        commands.add_parser(name).set_defaults(handler=handler)
    rebuild = commands.add_parser("rebuild", help="rebuild and recreate stateless application services only (authority, api, worker, web)")
    rebuild.add_argument("services", nargs="*")
    rebuild.set_defaults(handler=cmd_rebuild)
    commands.add_parser("seed-acceptance", help="C8 M2: add a second synthetic organization with three owners for hands-on two-owner testing").set_defaults(handler=cmd_seed_acceptance)
    membership = commands.add_parser("membership", help="C8 M2 (AC-7.4): list, approve (two synthetic operator approvals; dry run by default) or reject owner membership requests")
    membership.add_argument("action", choices=["list", "approve", "reject"])
    membership.add_argument("--request-id")
    membership.add_argument("--justification")
    membership.add_argument("--reason")
    membership.add_argument("--execute", action="store_true")
    membership.set_defaults(handler=cmd_membership)
    security = commands.add_parser("security-admin", help="DR-C7-3: first/recovery Security Administrator via the Authority operator plane (dry run by default)")
    security.add_argument("action", choices=["status", "enable-approvals", "appoint", "recover"])
    security.add_argument("--persona", choices=list(PERSONAS))
    security.add_argument("--user-id", help="Authority user id of the member (instead of --persona)")
    security.add_argument("--justification")
    security.add_argument("--incident", help="incident reference (recover only)")
    security.add_argument("--remove-user-id", action="append", help="administrator to remove (recover only; repeatable)")
    security.add_argument("--execute", action="store_true", help="after the dry run and your typed confirmation, perform the change")
    security.set_defaults(handler=cmd_security_admin)
    verifier = commands.add_parser("protection-verifier", help="Phase C7 M4: development-only field-protection verifier credential (Authority + Worker)")
    verifier.add_argument("action", choices=["status", "enable"])
    verifier.set_defaults(handler=cmd_protection_verifier)
    console = commands.add_parser("platform-console", help="C8 M2 Stage 3: activate (init) or inspect (status) the development Platform Console and platform plane")
    console.add_argument("action", choices=["init", "status"])
    console.add_argument("--execute", action="store_true", help="init: run the bootstrap ceremony after its dry run (otherwise dry run only)")
    console.add_argument("--skip-restore-test", action="store_true", help="init: verify the backup by checksums only (no disposable restore)")
    console.set_defaults(handler=cmd_platform_console)
    onboarding = commands.add_parser("onboarding", help="C8 onboarding: activate (init), inspect (status), provision an approved request's organization key with the custody credential (provision-key), or add login personas for an initialized organization's owners (personas)")
    onboarding.add_argument("action", choices=["init", "status", "provision-key", "personas"])
    onboarding.add_argument("--request-id", help="provision-key / personas: the onboarding request id shown in the Platform Console")
    onboarding.add_argument("--execute", action="store_true", help="provision-key: create the key after the dry run (otherwise dry run only)")
    onboarding.add_argument("--skip-restore-test", action="store_true", help="init: verify the backup by checksums only (no disposable restore)")
    onboarding.set_defaults(handler=cmd_onboarding)
    recovery = commands.add_parser("owner-recovery", help="C8 owner recovery (C-105): activate (init: backup, verify, migrate, rebuild; never opens a case) or inspect (status)")
    recovery.add_argument("action", choices=["init", "status"])
    recovery.add_argument("--skip-restore-test", action="store_true", help="init: verify the backup by checksums only (no disposable restore)")
    recovery.set_defaults(handler=cmd_owner_recovery)
    restore = commands.add_parser("restore-test")
    restore.add_argument("backup_dir")
    restore.add_argument("--keep", action="store_true", help="leave the disposable restore project running for inspection")
    restore.set_defaults(handler=cmd_restore_test)
    args = parser.parse_args()
    if args.project.endswith(RESTORE_SUFFIX):
        parser.error("operate on the source project; restore-test derives the disposable project name itself")
    try:
        args.handler(args)
    except DevStackError as error:
        print(f"devstack: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
