# BL-DOCSEC-01 DS-2a M-2: observed finding (journal and unlock forgery by the Authority runtime database credential)

**Status:** observed technical finding. **Severity: not classified.** A P0 classification was proposed on 2026-12-06. It is **provisional pending owner review** and is not confirmed. E-6/E-7 and G8-4 are **not reopened**: their original guarantees are being established first. No correction is authorized; the owner decision on M-2 is pending. This is an AI assessment, not independent human assurance.

Source: targeted threat-model assessment of 2026-12-09 (below), and the executed attack tests `JournalVerificationPostgresIntegrationTests.DocSecM2.cs` (WIP commit 9934e9cb on feat/bl-docsec-01-ds2a-protected-core).

# DS-2a M-2: threat-model memo (AI analysis, read-only; not independent assurance)

Sources: `C:/t/ds2a` at `9934e9cb`; main; `ds2a/m2ev/`. No tests re-run. "Contract" = `docs/security/SEC_BL_01_DR_CONTRACT_CLOSURE.md` (main).

## Critical question: plaintext or only an Allow?
**Only an Authority Allow decision.** Every attack calls `ContentService.AuthorizeDocumentContentReleaseAsync` in-process (test file :170-186). The result is a `DocumentContentReleaseDecision` with flags and revisions, no key (`ContentService.DocumentSecurity.cs` `Decide`, ~:1252). No business download, storage read, key release or decryption ran. Other test limits: SpiceDB is a fake; the main test uses a receipt double (:31-42); the data is synthetic.

## Confirmed behaviour (executed, `m2ev/console.txt`, `docsec-m2-attacks.txt`)
- **Attack 1.** A forged chain-coherent `DocumentUnlockIssued` audit entry plus an unlock row, written as J1, gave RELEASED (Protected) for InteractiveDownload and StreamRecheck.
- **Attack 2b.** A forged `UnprotectDocument` entry at revision 0, marked Anchored, plus a downgrade gave RELEASED (Secured). The gate stayed Ready, and both sweeps were Clean (`DocSecM2A…`).
- **Attack 2a.** A forged entry at the stream head was refused with AUTHORITY_NOT_READY.
- **Replays 3a/3b/3c.** All were refused by the M-2 triggers (23505/23514).
- **Delivery.** The real archive processor delivered J1-forged entries on the audit and authorization streams. They got `RECEIPT_VERIFIED`, the gate was Ready, and the sweeps were Clean.
- **Who the victim user was.** The user already had legitimate read and discover permission (`DocumentPinWorld.cs:130-134`). The forgery bypassed only the PIN layer, which is additional to authorization (proposal §5.5).

## Hypothetical downstream consequences (inferred, not reproduced)
- **Plaintext.** The business download calls `RequireReleasedAsync` (`DocumentHandlers.cs:120`) and then `DecryptVerifiedAsync` with business-held keys (:162). Plaintext would very likely reach that user. Stream rechecks would keep it flowing (:235-249).
- **Attack 2a after delivery.** It likely becomes effective once the archive processor delivers the entry. This combines two tests; it was never run end to end.

## Answers
1. **In the approved threat model?** Not in the original Level 2 model.
   - `CLAUDE.md` §4M and `trust_authority/PRIVILEGED_POSTGRESQL_ACCESS.md:5` both exclude "its PostgreSQL store". PG-19 says "Report Level 2 assurance boundary exceeded".
   - **C-155 later added class J1** ("credential only; the Authority process is honest"), contract §2.2, for SEC-BL-01 scope.
   - C-124 recorded the same actor as AD-1 (`AUTHORITY_PRIVILEGE_REMEDIATION_PROPOSAL.md` §2).
   - BL-DOCSEC-01 addresses only "database only" offline guessing and a malicious Authority **runtime** (§5.9.4, §8, §17 item 9). It says nothing about unlock or registration rows written by J1.
2. **Approved guarantees against J1:**
   - Detection only: "altered delivered rows; forged rows below a delivered anchor; fake delivery state…". Not covered: "Undelivered-tail forgery (R-DR-1)" (§2.2).
   - "Authenticity of an event when originally recorded: **Not provided**" (§2.1). R-DR-1 is an "Accepted residual" (§18).
   - G8-4: a forged insertion "has no trusted receipt, so it closes the gate or withholds release (fail closed) and D-R detects it".
   - C-159 A8-2/A8-3: a forged state "neither opens the organization gate nor releases content". This covers the gate and the content head only.
   - C-124 OR-1: unkeyed hashes are "never represented as protection against compromise of the Authority runtime credential".
3. **Independent compromise?** Yes, by definition (J1/AD-1). OBS-IX-1 §3 names "an SQL-injection defect in the Authority, or a stolen runtime credential".
   - **Development:** a password in env/compose (`infrastructure/docker/compose.yaml:69,254`; `compose.security-test.yaml:137`).
   - **Production:** Entra workload principals are specified but not implemented (G08 §3; R7 not authorized). The repository has no Azure IaC.
   - **Caveat:** one Authority identity holds both `row-integrity-v1` and the PIN key (proposal §5.9.2 K3). If the DB token is stolen through that managed identity, the attacker also has the MAC provider. That is AD-2/JP, where (b) gives nothing.
4. **What the tests show.** The Authority release decision trusts J1-insertable unlock and registration rows. The M-2 triggers check structural consistency, not authenticity. Forged entries are delivered and verified as genuine (R-DR-1).
5. **Plaintext:** inferred only (see above).
6. **No existing cryptographic check stops it:**
   - The journal digest is unkeyed SHA-256 (`JournalChain.cs:30`; §2.1). Receipts prove delivery, not authenticity.
   - Unlock and registration rows carry no MAC (`DocumentSecurityEntities.cs:178-275`).
   - Row HMAC and Merkle checks cover content leaves, which are genuine here.
   - The K_pin MAC protects only against offline guessing.
   - The ledger is not implemented (PP-02).
   - **Attack 2b also contradicts G8-4 and the §2.2 detection guarantee.**
     - The comparer walks only `Math.Max(1, WalkFromRevision)..head` (`JournalStreamComparer.cs:182`).
     - `security_journal_entries` has no `revision > 0` check (`AuthorityEntityConfigurations.cs:246-247`). The platform journal has one (`PlatformOperatorConfigurations.cs:141`).
     - This cause is inferred from the source.
7. **Is (b) a correction or a new guarantee?** A **new guarantee**: prevention against J1 for document-security decision rows.
   - The approved design says "Not added: … a signed-schema change" (§11.4) and treats the PIN as server-enforced.
   - The requirement comes from the AI-review Material finding M-2 and the owner's gate. Gate G-P3 requires "no open Material finding" (§15.4).
   - Fixing the revision-≤0 gap **is** a correction of an approved guarantee.
8. **Cost of (b):**
   - **Signing:** one Sign per unlock and per registration change, including every post-cut-over Commit, Secured included. Unsigned DS-1 registrations need a signing ceremony.
   - **Release:** one or two Verify calls per release decision, so per active stream every 5 s or less without a per-digest cache like TR-6′.
   - **Message format:** reusing `row-integrity-v1` avoids a new key but still needs a new message format, vectors and review (C-124 precedent).
   - **Availability:** a provider outage would fail Secured releases closed, against §5.9.4 "Secured … unaffected". The effect is probably marginal, because verified reads already call the same provider (`ContentService.cs:1672`).
   - **Gaps (b) leaves:**
     - freshness inputs that J1 can still write: the authorization-revision column, `authenticated_sessions` and the gate-digest sources;
     - counter resets (`document_pin_attempts`);
     - C15 unlocks.
9. **C15.** `record_access_unlocks` is in `MutableTables` (`AuthorityRuntimeGrants.cs:55`). It has no INSERT guard, no journal reference and no MAC (`RecordAccessChallenge.cs:56-85`; migration 20261203220824 guards UPDATE only). The same attack is inferred, not executed. That is the same model position: outside original Level 2, J1/AD-1 open.
10. **P0 classification:** **none found** on main, the `origin/feat/bl-docsec-01-ds2a-*` branches, the local ds2a branches or the worktrees.
    - Closest: OBS-IX-1/AP-3, "provisional High, pending verification" (C-124; proposal line 3), which blocks real data and production. Roadmap PRD-5 lists "OBS-IX-1/AP-3".
    - The offboarding branch, doc §4.1 ("OPEN GAP… M-2"), is not P0.

## Recommendation (confidence: high on facts, medium on course)
1. Treat M-2 as an instance of OBS-IX-1. J1 is close to full authorization authority (AP-1..AP-3, sessions, C15). A PIN-only (b) would close one narrow path and leave equivalent or broader ones.
2. Correct the revision-≤0 gap now. It falls under an approved J1 guarantee.
3. Owner decision: R6-class keyed journal authentication with verified-edge decisions, or a recorded J1 disposition under RE-2. If (b) is wanted as an interim step, scope it as defence in depth that also authenticates the freshness inputs and the C15 unlocks. Do not describe it as closing J1.
4. M-2 stays open, and G-P3 stays blocked until then.

## Migration runbook note: revision-0 constraint

Migration `AuthorityBlDocSec01Ds2aJournalRevisionPositive` adds `ck_journal_revision_positive` and is validated against existing rows. Before applying it, run `SELECT count(*) FROM authority.security_journal_entries WHERE journal_stream_revision <= 0;`. A non-zero count means a forged row exists (the Authority never writes one): the migration fails. Preserve the row as evidence, run the journal verification sweeps and escalate under the security incident process before any repair. Do not delete or edit it.
