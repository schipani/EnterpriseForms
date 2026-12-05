# MSG-0 feasibility experiments: acceptance criteria (written BEFORE running)

Scope: emulates the BL-MSG-01 proposal's Authority/BusinessDb protocol SHAPE with synthetic tables in two disposable
PostgreSQL 18.0 containers (msg0-authdb = AuthorityDb stand-in, msg0-busdb = BusinessDb stand-in). Measures PostgreSQL
locking / NOTIFY behaviour only. NOT the real Authority service (no HTTP, SpiceDB, HSM, ledger, KMS, EF Core).

Thresholds were fixed before the first run. Verdicts: PASS / FAIL / INCONCLUSIVE / NOT-PERFORMED.

| Id | Criterion | Pass threshold |
|---|---|---|
| C1 | Proposed lock protocol (non-locking org gate read, conversation head FOR UPDATE only, gate re-read after lock) under background record-commit load (org FOR UPDATE held H ms at 2.4/s, H in {200, 400}) | >= 10 committed msgs/s offered-and-achieved, DB-time p95 < 250 ms, 0 errors; two repeats each. NAIVE (org FOR UPDATE) expected to FAIL same threshold; FOR SHARE variant documented (p95 reported, expected to queue behind waiting FOR UPDATE) |
| C2 | Lock order org -> conversation, membership command vs message commits | 0 deadlocks in fixed order over >= 20 s mixed load; reversed order produces >= 1 deadlock (40P01) or lock timeout (demonstration) |
| C3 | Gap-free unique per-conversation sequence via counter row, N concurrent submitters N in {1,4,16,64} | 0 duplicates, 0 gaps, chain (prev_leaf_hash) verifies end-to-end, for every N |
| C4 | Removal (and binding disable) vs concurrent submission | 0 leaves from removed sender with sequence > removed_after_sequence (resp. committed after binding disabled) across >= 200 races each |
| C5 | Idempotent retry | same identity -> same sequence; same id different digest -> conflict; 32 concurrent identical retries -> exactly 1 leaf |
| C6 | AbortMessage tombstone | abort-before-commit -> commit returns Aborted; abort-after-commit -> returns leaf; >= 200 concurrent abort/commit races -> exactly one outcome each, 0 (leaf AND tombstone) |
| C7 | Abandoned allocation | killed/rolled-back transaction after counter increment leaves 0 gaps; reader classifies present/missing/voided correctly on a synthetic set |
| C8 | Cross-store partial failure | reconciler converges every injected case (busdb killed after Authority commit; authdb killed before commit); restore-behind cases detected by head/chain comparison; sequence-base skip produces 0 reused sequences |
| C9 | LISTEN/NOTIFY | (a) 0 deliveries before commit, per-session order preserved; (b) >8000-byte payload rejected; (c) same-txn duplicates collapse to 1; (d) at 10/100/500 notifs/s with 3 listeners: 0 losses while connected, commit->receive p95 < 100 ms at 10 and 100/s (500/s reported); (e) loss during disconnect demonstrated and catch-up repairs 100%; (f) queue usage observed; (g) ORDER BY user_id: 0 deadlocks; random order: deadlocks counted |
| C10 | Replica kill + reconnect storm of 500 `changes` queries | surviving listeners keep receiving; storm p95 < 500 ms with jitter (no-jitter reported for comparison); pooler: NOT-PERFORMED unless image present |
| C11 | Gate coupling (model + measured) | report closed fraction and refusal rate at 0.5/1/2.4/3 cmds/s with D in [164, 513] ms; PASS if, with 30 s jittered retry, >= 99.9% of sends eventually succeed at <= 2.4 cmds/s and p99 added latency < 5 s |

## Outcome (filled in after running; details and numbers in RESULTS.md)
| Id | Verdict |
|---|---|
| C1 | PASS (proposed: all offered committed, 0 errors, p95 29.5–35.8 ms, 2 repeats × H 200/400; also 29/s at p95 36 ms). NAIVE FAIL (p95 778 / 3,062 ms). FOR SHARE FAIL (p95 434 / 2,467 ms) |
| C2 | PASS (0 deadlocks fixed order; reversed order 141 deadlocks; locking verify-after 68 deadlocks) |
| C3 | PASS |
| C4 | Removal PASS (0/200). Binding disable: FAIL with an unlocked binding read (109/200), PASS with FOR SHARE (0/200) — design correction required |
| C5 | PASS |
| C6 | PASS (after harness correction) |
| C7 | PASS |
| C8 | PASS with correction (checkpoint + small margin reused a sequence; large base skip 0 reuse) |
| C9 | PASS; 500/s INCONCLUSIVE (client-bound at 306/s, 0 loss) |
| C10 | PASS (storm p95 260–366 ms no jitter, 5–7 ms jittered); pooler NOT-PERFORMED |
| C11 | FAIL at 2.4 and 3 cmds/s (model: 3.45 % / 92.7 % of sends exceed 30 s; measured p95 14.4 s at 2.4/s); PASS at 0.5 and 1 cmds/s |
