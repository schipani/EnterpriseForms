// BL-DOCSEC-01 DS-2b: registers the three synthetic Platform Console operators on the DISPOSABLE security-test stack (compose project
// enterpriseforms-sectest), exactly as the Stage B harness does (PlatformConsoleHarness.EnsureConsoleOperatorsAsync): the harness trio is
// bootstrapped through the Authority's operator endpoint with two synthetic approvals, then each console operator is provisioned by two
// harness operators through the Authority's own two-operator proposal flow. Supported Authority API calls only; nothing touches a database.
// Synthetic keys of compose.security-test.yaml / TestIdentity only. Refuses any base URL other than the sectest Authority (5190).
//   node scripts/ds2b/ds2b_register_console_operators.mjs [http://127.0.0.1:5190]
import { createHash, createHmac, createPrivateKey, createPublicKey, randomUUID, sign } from "node:crypto";
import { execFileSync } from "node:child_process";

const base = process.argv[2] ?? "http://127.0.0.1:5190";
if (base !== "http://127.0.0.1:5190") throw new Error(`refused: ${base} is not the isolated security-test Authority`);

const OPERATOR_KEY = "b3BlcmF0b3ItZGV2LW9ubHktc2hhcmVkLWtleS0wMDAwMDAwMDAwMA==";
const CONSOLE_KEY = "cGxhdGZvcm0tY29uc29sZS1zZWN0ZXN0LW9ubHktc2hhcmVkLWtleS0wMA==";
const ASSERTION_KEY = "cGxhdGZvcm0tb3BlcmF0b3ItYXNzZXJ0aW9uLXNlY3Rlc3Qtb25seS1rMDE=";
const ISSUER = "https://platform-operators.sectest.enterpriseforms.invalid/";
const JUSTIFICATION = "Stage B harness: console operators of this disposable stack (C8 M2 Stage 3)";
const APPROVERS = {
  "test-synthetic-approver-1": "MIGHAgEAMBMGByqGSM49AgEGCCqGSM49AwEHBG0wawIBAQQgubV0XkbnW6lMPVhJU6JKK4FQRgKcwkxV3TgVshYi4UKhRANCAARoELZWd+48UQ18N+lEvmAbpmFgIPE4kH8yPzJe/DY/G6x8FGBXV3XCO/L8c/rtUhEJ9bSHrv6Ey4cIXHutX+oN",
  "test-synthetic-approver-2": "MIGHAgEAMBMGByqGSM49AgEGCCqGSM49AwEHBG0wawIBAQQguS+l+uQrwnftGAtgkLX9YrrSmPp5RJrSBIFbyAg8EBehRANCAAThWvAJuI7Aysr5TgXTtXlpoudJOuB8GHSnuH1pqkv8i5ma8gj9i/L2df8jPq+NUPPjrkNEd7R1Zl4gtHiH8T8T",
};
const TRIO = [
  ["sectest-operator-avery", "Avery Operator (synthetic)", "sectest-operator-key-avery", "MIGHAgEAMBMGByqGSM49AgEGCCqGSM49AwEHBG0wawIBAQQgUhXaF4rF+Jn6kloGJ2ZEPjy4kigiueg/90ohtF4X78ihRANCAASXj1UlLlZd41HaQ74j976Lf15SkD2Uuso1F9EM0U766fG6ZT9oxfUjIAKt1jIl2Zr/VRbm5dXUPsBuKMKf+qqZ"],
  ["sectest-operator-blair", "Blair Operator (synthetic)", "sectest-operator-key-blair", "MIGHAgEAMBMGByqGSM49AgEGCCqGSM49AwEHBG0wawIBAQQg/lNZswPvAMHcat3NXfbfS1vcDJ3ZHmguQypX0UQrEcihRANCAASC0hCuDryciPThMmeLcphkkZr77IiHyv9IgiQhVIHIz2Ks+RCkVQauEAr7WpyfaB0cpsER4mLR74CEtUhyifR7"],
  ["sectest-operator-cameron", "Cameron Operator (synthetic)", "sectest-operator-key-cameron", "MIGHAgEAMBMGByqGSM49AgEGCCqGSM49AwEHBG0wawIBAQQgwU/2uyEyssxFLRMGeiWqwCyoNgDkYAqC3niAP8OY3lmhRANCAATMAehdEXwB+XQCGVLPvuYHrt9qWZLVWAgkK/C/j90Qpre2xUE2J2KlD8xTKJeNI0Z0Zl2EoQZfBDjakVUQl4Xp"],
];
const CONSOLE_OPERATORS = [
  ["sectest-console-operator-dana", "Dana Console Operator (synthetic)", "sectest-console-key-dana"],
  ["sectest-console-operator-ellis", "Ellis Console Operator (synthetic)", "sectest-console-key-ellis"],
  ["sectest-console-operator-frankie", "Frankie Console Operator (synthetic)", "sectest-console-key-frankie"],
];

function uuid7() {
  const b = Buffer.from(randomUUID().replaceAll("-", ""), "hex");
  b.writeUIntBE(Date.now(), 0, 6);
  b[6] = (b[6] & 0x0f) | 0x70;
  b[8] = (b[8] & 0x3f) | 0x80;
  const h = b.toString("hex");
  return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`;
}
const b64u = (b) => Buffer.from(b).toString("base64url");
const now = () => Math.floor(Date.now() / 1000);
function hs(keyB64, claims) {
  const h = b64u(JSON.stringify({ alg: "HS256", typ: "JWT" }));
  const p = b64u(JSON.stringify({ iat: now(), nbf: now() - 5, exp: now() + 300, ...claims }));
  return `${h}.${p}.${b64u(createHmac("sha256", Buffer.from(keyB64, "base64")).update(`${h}.${p}`).digest())}`;
}
function es(privB64, kid, claims) {
  const key = createPrivateKey({ key: Buffer.from(privB64, "base64"), format: "der", type: "pkcs8" });
  const h = b64u(JSON.stringify({ alg: "ES256", typ: "JWT", kid }));
  const p = b64u(JSON.stringify(claims));
  return `${h}.${p}.${b64u(sign("sha256", Buffer.from(`${h}.${p}`), { key, dsaEncoding: "ieee-p1363" }))}`;
}
const spki = (privB64) => createPublicKey(createPrivateKey({ key: Buffer.from(privB64, "base64"), format: "der", type: "pkcs8" })).export({ type: "spki", format: "der" }).toString("base64");
const sha = (s) => createHash("sha256").update(s, "utf8").digest("hex");

async function http(method, path, headers, body) {
  const r = await fetch(base + path, { method, headers: { "Content-Type": "application/json", ...headers }, body: body === undefined ? undefined : JSON.stringify(body) });
  const text = await r.text();
  let json = null;
  try { json = text ? JSON.parse(text) : null; } catch { /* not json */ }
  return { ok: r.ok, status: r.status, json, text };
}
const operator = (method, path, body) => http(method, path, { Authorization: `Bearer ${hs(OPERATOR_KEY, { iss: "authority-operator", aud: "authorization-authority-operator", sub: "ds2b-console-operator-registration", workload_role: "authority-operator", workload_name: "ds2b-console-operator-registration" })}` }, body);
const platform = (method, path, subject, body) => http(method, path, {
  Authorization: `Bearer ${hs(CONSOLE_KEY, { iss: "enterpriseforms-platform-console", aud: "authorization-authority-platform", sub: "c8-platform-console-harness", workload_role: "platform-console", workload_name: "c8-platform-console-harness" })}`,
  "X-Platform-Operator-Assertion": hs(ASSERTION_KEY, { iss: ISSUER, aud: "authorization-authority-platform-operator", sub: subject }),
  "X-Correlation-Id": randomUUID(),
}, body);
const must = (r, label) => { if (!r.ok) throw new Error(`${label}: HTTP ${r.status} ${r.text.slice(0, 500)}`); return r.json; };

function approval(preview, approverId) {
  const t = now();
  return es(APPROVERS[approverId], approverId, {
    iss: "enterpriseforms-operator-approval", aud: "authorization-authority-operator-approval", sub: approverId, jti: randomUUID().replaceAll("-", ""), iat: t, nbf: t - 5, exp: t + 600,
    statement_sha256: preview.approval_statement_sha256, operation_id: preview.operation_id, operation_kind: preview.operation_kind, organization_id: preview.organization_id, target_authority_user_id: preview.target.authority_user_id,
  });
}
function evidence(op, decision, kind, operationId, statementSha) {
  const t = now();
  return es(op.key, op.keyId, {
    iss: "enterpriseforms-platform-operator-evidence", aud: "authorization-authority-platform-operator", sub: op.keyId, jti: randomUUID().replaceAll("-", ""), iat: t, nbf: t - 5, exp: t + 300,
    platform_operator_id: op.id, decision, operation_kind: kind, operation_id: operationId, organization_id: "00000000-0000-0000-0000-000000000000", statement_sha256: statementSha, justification_sha256: sha(JUSTIFICATION),
  });
}
function vaultPublicKey(key) {
  const out = execFileSync("docker", ["exec", "enterpriseforms-sectest-vault-1", "sh", "-c", `VAULT_ADDR=http://127.0.0.1:8200 VAULT_TOKEN=dev-only-token vault read -format=json transit/keys/${key}`], { encoding: "utf8" });
  const pem = JSON.parse(out).data.keys["1"].public_key;
  return pem.split("\n").map((l) => l.trim()).filter((l) => l && !l.startsWith("-----")).join("");
}

let registry = must(await operator("GET", "/internal/v1/operator/platform-operators"), "registry");
const has = (s) => registry.operators.some((o) => o.subject_identifier === s);
const missingTrio = TRIO.filter((t) => !has(t[0]));
if (missingTrio.length > 0) {
  if (registry.active_operator_count >= 2) throw new Error("registry has other active operators but not the harness trio");
  const body = { operation_id: uuid7(), operators: missingTrio.map((t) => ({ issuer_uri: ISSUER, subject_identifier: t[0], display_name: t[1], evidence_kind: "SyntheticDevelopmentJws", synthetic_key_identifier: t[2], synthetic_public_key_base64: spki(t[3]) })),
    justification: "Stage B harness: first platform operators of this disposable stack", incident_reference: "SECTEST-C8-PO" };
  const preview = must(await operator("POST", "/internal/v1/operator/platform-operators/bootstrap", { ...body, dry_run: true }), "bootstrap preview");
  if (!preview.eligible) throw new Error("bootstrap not eligible: " + JSON.stringify(preview));
  must(await operator("POST", "/internal/v1/operator/platform-operators/bootstrap", { ...body, dry_run: false, approvals: [approval(preview, "test-synthetic-approver-1"), approval(preview, "test-synthetic-approver-2")] }), "bootstrap");
  registry = must(await operator("GET", "/internal/v1/operator/platform-operators"), "registry");
}
const ops = TRIO.map((t) => ({ subject: t[0], keyId: t[2], key: t[3], id: registry.operators.find((o) => o.subject_identifier === t[0]).platform_operator_id }));

for (const [subject, name, keyName] of CONSOLE_OPERATORS) {
  if (has(subject)) continue;
  const operationId = uuid7();
  const dry = { operation_id: operationId, change: "Provision", candidate: { issuer_uri: ISSUER, subject_identifier: subject, display_name: name, evidence_kind: "SyntheticDevelopmentJws", synthetic_key_identifier: keyName, synthetic_public_key_base64: vaultPublicKey(keyName) }, justification: JUSTIFICATION };
  const preview = must(await platform("POST", "/internal/v1/platform/operators/proposals", ops[0].subject, { ...dry, dry_run: true }), "proposal preview");
  if (!preview.eligible) throw new Error("proposal not eligible: " + JSON.stringify(preview));
  const statement = preview.statement_sha256;
  must(await platform("POST", "/internal/v1/platform/operators/proposals", ops[0].subject, { ...dry, dry_run: false, evidence_kind: "SyntheticDevelopmentJws", evidence: evidence(ops[0], "propose", "PlatformOperatorChange", operationId, statement) }), "propose");
  must(await platform("POST", `/internal/v1/platform/operators/proposals/${operationId}/confirm`, ops[1].subject, { expected_statement_sha256: statement, justification: JUSTIFICATION, dry_run: false, evidence_kind: "SyntheticDevelopmentJws", evidence: evidence(ops[1], "confirm", "PlatformOperatorChange", operationId, statement) }), "confirm");
  console.log("registered", subject);
}
registry = must(await operator("GET", "/internal/v1/operator/platform-operators"), "registry");
console.log(JSON.stringify(registry.operators.map((o) => [o.subject_identifier, o.status])));
