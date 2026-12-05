# MSG-0 feasibility results (BL-MSG-01) — 2026-12-05

**What this is:** PostgreSQL-level experiments on the *shape* of the proposed protocol (§9.3–9.5, §10.4–10.5, §11.2), using synthetic
tables in two disposable `postgres:18.0` containers (msg0-authdb ≈ AuthorityDb, msg0-busdb ≈ BusinessDb). **What it is not:** the real
Authority service. No HTTP hop, EF Core, actor binding, session-digest check, SpiceDB projection, HSM, ledger, KMS, envelope validation or
archive is modelled. Those add time *inside* the conversation-lock critical section (bias: real per-conversation throughput will be lower
and lock hold times longer than measured here) and add failure modes not exercised here.

Labels: **MEASURED** = observed in these runs; **MODEL** = simulation; **REASONED** = argument, not measured.

## Environment
- Windows 11, Docker Desktop (WSL2); Docker reports 16 CPUs, 15.2 GiB. Host concurrently ran ~30 other containers (other assignments, not
  touched), so timing is indicative only.
- Each container `--cpus 2 --memory 2g`, `shared_buffers=256MB`, `max_connections=700`, `deadlock_timeout=200ms`;
  authdb `track_commit_timestamp=on`. Client: Python 3.14 + psycopg 3.3.9, threads, one connection per thread, over the Docker Desktop
  localhost port-forward. Observed client round trip ≈ 2–3 ms per statement (a serial `changes` query: p95 6.0 ms round trip, 0.35 ms
  server execution), so an 8-statement emulated commit costs ≈ 20 ms of which most is network round trips.
- Run order: C1 matrix overlapped in time with C9/C10 (different containers, same host); C10 storm re-run overlapped with C2–C7. Then C4/C6
  re-run, C11, C8 sequentially.

## Harness defects found and corrected (honesty note)
1. **C4 first run was vacuous**: sender threads connected after the cut-off, so 0 sends happened (0 leaves, 0 refusals). Raw output kept in
   `results/c2_c7.json`; corrected in `c4_c6_rerun.py` (senders connect first; cut-off only after ≥1 committed send).
2. **C6 first run did not race**: abort won 300/300 because commit performs one extra round trip before the conversation lock. Corrected with
   random 0–15 ms delays on either side.
3. **C10 first storm** included connection set-up inside the measured window and did not sort jittered tasks (inflated jitter latency).
   Corrected in `c10_storm_rerun.py`; first-run numbers are in `results/c10.json` but are not used.
4. C1 first five runs did not record the exact offered count (Poisson arrivals at 10/s; achieved 9.2–10.4/s reflects Poisson variance);
   backlog after drain was 0 and errors 0 in every run, i.e. **every offered message committed**. Later runs record `offered`.

## Verdicts

| Id | Verdict | One line |
|---|---|---|
| C1 | **PASS** (proposed), naive FAIL, share FAIL | Proposed protocol p95 29–36 ms at 10/s and 36 ms at 29/s while org lock held 48–96 % of the time |
| C2 | **PASS** | 0 deadlocks in fixed order; reversed order 141 deadlocks/10 s; a *locking* verify-after re-read deadlocks too |
| C3 | **PASS** | 0 dup / 0 gaps / chain valid for N = 1, 4, 16, 64 (640 each); ≈ 50–62 commits/s on one conversation |
| C4 | **PASS for removal; FAIL as specified for binding disable** | removal 0/200 violations; unlocked binding read 109 violations/200; `FOR SHARE` on the binding row 0/200 |
| C5 | **PASS** | same identity → same seq; different digest → conflict; 32 concurrent retries → 1 leaf, 31 replays |
| C6 | **PASS** | 300 races: 136 leaf / 164 tombstone, 0 both, 0 neither, 0 inconsistent returns |
| C7 | **PASS** | 10 killed + 10 rolled-back allocations → 0 gaps; reader classification correct on synthetic set |
| C8 | **PASS (with a correction)** | all injected cases converge; restore-behind detected; checkpoint+small margin **reused** a sequence |
| C9 | **PASS** (500/s INCONCLUSIVE) | after-commit, ordering, 8000-byte limit, collapse confirmed; 0 loss while connected; p95 5.8 / 14 / 22 ms at 10 / 100 / 306 per s; random lock order deadlocks |
| C10 | **PASS** (pooler NOT-PERFORMED) | surviving listeners unaffected by a replica kill; 500-client storm p95 260–366 ms no jitter, 5–7 ms with 5 s jitter |
| C11 | **FAIL** at 2.4 cmds/s (and 3) | gate closed 56–80 % of the time at 2.4/s; 3.5 % of sends exceed 30 s (model); measured p95 14 s |

## Key measurements

### C1 — lock protocol under background org-wide `FOR UPDATE` (MEASURED)
Background: "record commits" Poisson 2.4/s, each `SELECT … FOR UPDATE` on the org row then `pg_sleep(H)`. Messages: Poisson, 48 workers,
20 conversations, 5 s warm-up + 30 s measured. DB time = BEGIN → COMMIT return.

| Variant | H ms | msgs committed (30 s) | msg DB p50 / p95 / p99 / max ms | record lock-wait p95 ms | errors |
|---|---|---|---|---|---|
| proposed r1 | 200 | 311 | 20.2 / 31.6 / 43.8 / 87.8 | 295 | 0 |
| proposed r2 | 200 | 307 | 20.3 / 29.5 / 33.4 / 36.6 | 268 | 0 |
| proposed r1 | 400 | 294 | 21.1 / 35.8 / 46.9 / 50.7 | 2,057 | 0 |
| proposed r2 | 400 | 277 | 20.3 / 31.2 / 43.7 / 66.3 | 2,055 | 0 |
| proposed, 30 msgs/s offered | 400 | 869 of 870 offered | 22.4 / 36.1 / 84.1 / 109.5 | 2,044 | 0 |
| naive (org `FOR UPDATE`) | 200 | 278 | 195.8 / **777.9** / 976.0 / 1,071 | 674 | 0 |
| naive | 400 | 300 of 301 | 2,762 / **3,062** / 3,202 / 3,222 | 2,769 | 0 |
| share (org `FOR SHARE`) | 200 | 313 of 314 | 34.1 / **433.9** / 603.3 / 757.0 | 424 | 0 |
| share | 400 | 281 of 282 | 1,021 / **2,467** / 2,605 / 2,646 | 2,196 | 0 |

- At H = 400 ms the synthetic record load itself saturates (utilization ≈ 0.96; record lock-wait p95 ≈ 2 s), reproducing the R-37 shape;
  proposed message latency is unchanged. The `FOR SHARE` variant confirms the queueing hazard the proposal predicts (row-lock waiters queue
  behind a waiting `FOR UPDATE`).
- In the naive variant messages also starve record commits (record lock-wait p95 2.8 s).

### C2 — lock order (MEASURED; 2 membership workers + 8 message workers, 3 conversations)
| Scenario | Duration | ok | deadlocks |
|---|---|---|---|
| membership org→conv vs proposed messages | 20 s | 353 membership, 2,688 messages | 0 |
| membership org→conv vs naive messages org→conv | 20 s | 213 / 845 | 0 |
| membership **conv→org** vs naive messages org→conv | 10 s | 17 / 78 | 34 + 107 |
| membership org→conv vs message that re-reads the gate **with `FOR SHARE` after the conversation lock** | 10 s | 8 / 62 | 34 + 34 |

### C3 — gap-free counter sequence (MEASURED)
640 submissions per N into one conversation: N = 1 / 4 / 16 / 64 → 0 duplicates, 0 gaps, 0 chain breaks, head = last leaf, 0 errors;
53 / 62 / 60 / 50 commits/s on a single conversation (critical section ≈ 6 round trips ≈ 16 ms here).

### C4 — revocation vs submission (MEASURED, `c4_c6_rerun.py`; 3 concurrent senders, 3 ms injected delay between check and leaf insert)
| Race (200 iterations each) | leaves by target before cut-off | refusals after cut-off | violations |
|---|---|---|---|
| participant removal (org lock → conversation lock, `removed_after_sequence = head`) | 768 | 1,222 | **0** |
| binding disable, message reads binding **with `FOR SHARE`** | 364 | 1,342 | **0** |
| binding disable, message reads binding **without a lock** | 409 | 1,171 | **109** (leaf commit timestamp later than the disable's commit timestamp) |

Observed interleavings for removal: (a) message holds conversation lock → removal waits → message commits with seq ≤ removed_after;
(b) removal holds conversation lock → message waits, then re-reads participant (READ COMMITTED fresh snapshot) → refused.

### C5 / C6 / C7 (MEASURED)
- C5: identity replay → same sequence (replay flag); different digest → `Conflict`; 32 concurrent identical retries → 1 leaf, 1 distinct
  sequence, 31 replays, 0 errors.
- C6: abort-before-commit → `Tombstoned`, later commit → `Aborted`; abort-after-commit → `Leaf(1)`; 300 races → leaf 136 / tombstone 164,
  0 both, 0 neither, 0 inconsistent; chain valid (136 leaves).
- C7: 10 transactions killed by `pg_terminate_backend` and 10 rolled back after incrementing the counter and inserting the leaf → 25 leaves,
  0 gaps, chain valid. Reader classification (logic only): missing row → unavailable + integrity event; voided leaf → unavailable; sender
  mismatch and extra row (seq beyond head) → page fails closed.

### C8 — cross-store partial failure (MEASURED with `docker kill`/`start` of msg0 containers)
| Case | State reached | Reconciler | Converged |
|---|---|---|---|
| busdb killed after Authority commit | business `Staged`, leaf 6 | finalize from leaf | yes (`Committed`, 6) |
| authdb killed before commit | business `Staged`, no leaf | AbortMessage → tombstone → `Expired`; late commit retry → `Aborted` | yes |
| authdb killed during an in-flight commit (API saw `OperationalError`, outcome unknown) | no leaf (transaction lost) | AbortMessage → `Expired` | yes, chain valid |
| busdb restored behind Authority head (lost 7–10) | Authority head 10, business max 6 | detection: missing 7–10 by contiguity vs head | detected (rows unrecoverable from BusinessDb) |
| authdb restored behind (lost leaves 6–11, archived checkpoint at 8) | restored head 5, business max 11 | detected by business rows beyond head **and** by checkpoint > head | detected |
| …then new commits with no base skip | new seqs 6, 7, 8 | — | **3 reused sequences** |
| …base = checkpoint + 2 | new seqs 11, 12, 13 | — | **1 reused sequence (11)** |
| …base = max(checkpoint, business max) + 10⁶ | 1000012… | — | 0 reused |
(Restart times: busdb 1.3 s, authdb 0.7 s. While a container is down, port discovery fails before connecting — equivalent to a connect error.)

### C9 — LISTEN/NOTIFY (MEASURED on busdb; 3 listener connections = 3 replicas; each send = stream `UPDATE … RETURNING` + `pg_notify` + COMMIT)
- (a) 0 notifications before commit; delivered after commit; rolled-back notify never delivered; 200 sequential notifies in order.
- (b) 7,999-byte payload accepted; 8,000-byte payload rejected (`InvalidParameterValue: payload string too long`).
- (c) 5 identical + 1 different notify in one transaction → 2 delivered.
- (d) latency commit-call → listener receive (all 3 listeners similar; 0 lost while connected):

| Offered /s | Achieved /s | n per listener | p50 / p95 / p99 / max ms |
|---|---|---|---|
| 10 | 10.0 | 200 | 4.7 / 5.8 / 8.0 / 9.5 |
| 100 | 100.0 | 2,000 | 4.8 / 14.0 / 39 / 78 |
| 500 | **306** (6 client sender threads saturated; client-bound, not a DB limit shown) | 6,129 | 14.3 / 22.2 / 28.8 / 63–121 |
  Measured from commit *return*, receive time is ≈ 0 ms (p95 0.2–0.3 ms): the hint arrives essentially as the commit returns.
- (e) listener disconnected, 100 notifies sent → 0 received after reconnect (loss proven); catch-up by comparing stream sequences found 42/42
  users with updates (100 %).
- (f) a listening session with an open transaction pinned the queue: 10,000 × ~930 B notifications → usage 0.00024 → 0.0012 (≈ 0.12 % of the
  8 GB queue); returned to 0 when the session ended. Not filled further, by design.
- (g) group send touching 49 of 100 hot `user_inbox_streams` rows, 16 concurrent closed-loop senders, 20 s:

| Variant | committed group sends | deadlocks | txn p50 / p95 ms |
|---|---|---|---|
| 49 single-row UPDATEs `ORDER BY user_id` | 249 (12.4/s) | **0** | 397 / 4,886 |
| 49 single-row UPDATEs random order | 2 | **131** | — |
| one statement, `SELECT … ORDER BY user_id FOR UPDATE` then UPDATE | 834 (41.7/s) | **0** | 122 / 1,828 |
  This is a deliberately saturating worst case (all groups drawn from the same 100 users); latency reflects lock queueing, not the 10/s plan.

### C10 — replica kill and reconnect storm (MEASURED)
- `pg_terminate_backend` on replica 0's LISTEN session: replica 0 got 50 pre / 0 post (OperationalError surfaced); replicas 1 and 2 got
  50/50 pre and post.
- `changes` query (participant projection ⋈ business heads; 500 users, 2,000 conversations, ~5 participants each): server execution 0.35 ms,
  136 shared-buffer hits. 500 clients over a pre-opened pool of 60 connections:

| Run | latency from due time p50/p95/p99 | query round trip p95 | wall |
|---|---|---|---|
| no jitter r1 | p95 366 ms | 116 ms | 0.38 s |
| no jitter r2 | p95 260 ms | 57 ms | 0.27 s |
| 5 s uniform jitter r1 | p95 5.4 ms | 4.9 ms | 5.0 s |
| 5 s uniform jitter r2 | p95 6.9 ms | 6.4 ms | 5.0 s |
- Transaction-mode pooler (`LISTEN` through PgBouncer): **NOT-PERFORMED**, no pgbouncer image present locally; not pulled.

### C11 — organization-gate coupling (MODEL + MEASURED)
MODEL (1 h simulated, 10 sends/s, D ~ U[164, 513] ms, full-jitter backoff base 100 ms cap 2 s, give up at 30 s):

| cmds/s | ρ = λ·E[D] | gate closed (serialized commands) | closed if closures overlap (1−e^−ρ) | first-attempt refusal | gave up > 30 s | added latency p50 / p95 / p99 |
|---|---|---|---|---|---|---|
| 0.5 | 0.17 | 16.4 % | 15.6 % | 16.8 % | 0 | 0 / 617 ms / 1.7 s |
| 1.0 | 0.34 | 32.9 % | 28.7 % | 32.9 % | 0 | 0 / 1.9 s / 3.7 s |
| 2.4 | 0.81 | 80.1 % | 55.6 % | 80.1 % | **3.45 %** | 2.9 s / 25.5 s / 30.9 s |
| 3.0 | 1.02 | 99.3 % (unstable queue; longest closed period 41 min) | 63.8 % | 99.2 % | **92.7 %** | 30.5 s / 31.5 s / 31.8 s |

MEASURED at 2.4 cmds/s for 30 s against msg0-authdb (gate flag flipped by a single serialized command worker; 10 sends/s; 32 client
workers): 280 sends, 0 gave up within the short run, send latency incl. retries p50 3.9 s, p95 14.4 s, p99 21.8 s, max 29.5 s; approximate
closed fraction 0.89. (First-attempt refusal 36 % is biased low because blocked workers delay first attempts.)

## Findings that change the design (from MEASURED unless marked)
1. **Binding (account revocation) check must lock.** §9.3 step 1 / §9.9 say the enabled binding is "part of every decision" but do not say how.
   A non-locking read lets a message commit *after* `DisableIdentityBinding` commits (109/200 races). Fix: read the binding row `FOR SHARE`
   (REASONED, not measured: `FOR KEY SHARE` would not suffice, because an UPDATE of a non-key column takes `FOR NO KEY UPDATE`, which does not conflict with it) inside the message transaction, or have the disable command
   take every affected conversation lock (impractical). `FOR SHARE` on a per-user row does not reintroduce org-wide queueing. Same pattern
   applies to any other per-actor revocation state read by the commit (session digest row): lock it or make the revoker take the conversation lock.
2. **"Verify-after" must remain a non-locking read.** Implementing the post-lock gate re-read as `FOR SHARE`/`FOR UPDATE` on the org row
   inverts the lock order and deadlocks against membership commands (34+34 deadlocks/10 s). State this explicitly in §9.3.
3. **Sequence base skip after an AuthorityDb restore must not be "checkpoint + small margin".** A margin smaller than the number of leaves
   committed after the last archived checkpoint reuses sequences (measured). Rule: new base ≥ max(archived checkpoint head, highest business
   sequence observed — untrusted but can only *raise* the base, so a hostile BusinessDb can at worst waste sequence space) + a margin larger
   than the checkpoint interval's maximum leaf count (with the default 500 leaves / 60 s, a fixed large margin such as 10⁶ is simplest). Also
   cap: a hostile BusinessDb inflating sequences toward 2⁶³ needs a sanity bound + quarantine.
4. **user_inbox_streams bump should be one set-based statement** (`ORDER BY user_id FOR UPDATE` subquery, then UPDATE) rather than 49
   row-by-row statements: 0 deadlocks either way when ordered, but 3.4× throughput and ~3× lower p50 under contention, because locks are held
   for one round trip instead of 49. Random order deadlocks massively (131/133) — the B-9 rule is necessary, not cosmetic.
5. **Gate coupling is the binding constraint, not the lock protocol (MODEL + MEASURED).** If record registration closes the org gate for
   164–513 ms and runs at 2.4/s, messaging in that organization is refused 56–80 % of the time and ≈ 3.5 % of sends exceed the 30 s client
   budget (model, serialized case); at 3/s the gate effectively never opens. The proposed client retry rule cannot absorb this. The
   proposal's fallbacks (batching, lower budget, membership epoch) do **not** address it, because they address lock contention, which
   measured fine. Needed decision: either messaging must not depend on the org-wide gate for content commits (e.g. a per-conversation
   "projection-current" check, since a non-conversation security command cannot change conversation membership — REASONED, needs security
   review), or PB-09 must state that messaging availability degrades with concurrent security-command rate, or R-37's record-registration
   gate window must shrink first.
6. LISTEN/NOTIFY behaviour matches §10.5's documented claims; adequate as a *hint* bus at PB-09 scale (10 sends/s × ≤ 50 recipients ≤ 500
   hints/s worst case if one notify per recipient; at average group 5 ≈ 50/s): p95 ≤ 14 ms at 100/s, ≥ 306/s sustained from 6 client
   threads with 0 loss. Loss on listener disconnect is real; the stream-sequence catch-up repaired 100 % in the test.
7. Reconnect storms should be jittered: 5 s jitter cut p95 from 260–366 ms to 5–7 ms on this host.

## Things not tested (with reproducible plan)
- **Real Authority path** (HTTP + actor binding + C15 session digest + SpiceDB + EF Core): run the C1 driver against the real
  `CommitConversationMessage` once it exists (MSG-1), in the sectest stack, measuring time inside the conversation lock.
- **PgBouncer transaction mode with LISTEN**: `docker run edoburu/pgbouncer` (or bitnami) in front of msg0-busdb with
  `pool_mode=transaction`; expect LISTEN to be unusable through it (documented behaviour); verify, and verify a direct-session LISTEN alongside.
- **500 notifications/s**: rerun `rate_run(500)` with ≥ 16 sender threads or multiple processes (client-bound here).
- **Notification queue full (8 GB)**: deliberately not filled; plan: small `max_notify_queue_pages` (PG 18 GUC) in a throwaway container, stall
  a listener, measure commit failure mode.
- **Hub replica CPU/fan-out, SignalR, nginx, Container Apps**: out of DB scope.
- **Real PITR restores** (C8 used logical table snapshots, not `pg_basebackup`/WAL PITR).
- **Latency on separate hosts / Azure Flexible Server**: everything ran on one Windows host; round-trip times differ.

## Limitations and biases
- Single host, shared with ~30 busy containers; C1 overlapped with C9 and the storm re-run overlapped with C2–C7.
- Emulated critical section is short (≈ 6 round trips); real Authority will do more work under the conversation lock → lower per-conversation
  throughput than C3's 50–62/s (still far above the 10/s *platform* budget, but a hot group could approach it).
- Record-commit hold time is a `pg_sleep`, not real work; its effect on messaging is only via the org row lock, which is the point tested.
- C11 model assumes Poisson commands and uniform D; the "serialized" and "overlapping" columns bracket the real projection behaviour.
- C4's 3 ms injected delay widens race windows to make interleavings observable; the 109 violations show possibility, not production rate.
- `deadlock_timeout` was 200 ms (default 1 s); deadlock counts are unaffected, latency of deadlocked transactions is lower than default.
