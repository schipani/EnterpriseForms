"""C2..C7: lock order, sequence gap-freedom, removal/revocation linearizability, idempotency, abort tombstones, abandoned allocation."""
import hashlib, random, threading, time, uuid
import psycopg
from psycopg import errors as pgerr
from common import *

a = connect(AUTH)
seed_auth(a, users=200, convs=10, members_per_conv=5)
R = {}


def dg(x=None):
    return hashlib.sha256((x or uuid.uuid4().bytes)).digest()


def new_conv(conn, conv, users):
    with conn.cursor() as c:
        c.execute("INSERT INTO conversation_heads(conv_id,org_id) VALUES (%s,1) ON CONFLICT DO NOTHING", (conv,))
        c.executemany("INSERT INTO participants(conv_id,user_id) VALUES (%s,%s) ON CONFLICT DO NOTHING", [(conv, u) for u in users])
    conn.commit()


# ---------------- C2 lock order ----------------
def membership_cmd(conn, conv, user, order="org_first", hold=0.01):
    with conn.cursor() as c:
        try:
            if order == "org_first":
                c.execute("SELECT 1 FROM org_state WHERE org_id=1 FOR UPDATE"); time.sleep(hold)
                c.execute("SELECT head_seq FROM conversation_heads WHERE conv_id=%s FOR UPDATE", (conv,))
            else:
                c.execute("SELECT head_seq FROM conversation_heads WHERE conv_id=%s FOR UPDATE", (conv,)); time.sleep(hold)
                c.execute("SELECT 1 FROM org_state WHERE org_id=1 FOR UPDATE")
            c.execute("UPDATE org_state SET authorization_revision=authorization_revision+1 WHERE org_id=1")
            c.execute("UPDATE participants SET visible_from=visible_from WHERE conv_id=%s AND user_id=%s", (conv, user))
            conn.commit(); return "ok"
        except pgerr.DeadlockDetected:
            conn.rollback(); return "deadlock"
        except pgerr.LockNotAvailable:
            conn.rollback(); return "lock_timeout"


def msg_reverse_gate_lock(conn, conv, sender):
    """Anti-pattern: verify-after implemented as a LOCKING re-read (conversation lock, then org FOR SHARE)."""
    with conn.cursor() as c:
        try:
            c.execute("SELECT head_seq FROM conversation_heads WHERE conv_id=%s FOR UPDATE", (conv,)); time.sleep(0.01)
            c.execute("SELECT gate_open FROM org_state WHERE org_id=1 FOR SHARE")
            c.execute("UPDATE conversation_heads SET head_seq=head_seq WHERE conv_id=%s", (conv,))
            conn.commit(); return "ok"
        except pgerr.DeadlockDetected:
            conn.rollback(); return "deadlock"


def c2_run(label, mem_order, msg_fn, dur=20.0):
    stop = threading.Event(); counts = {}
    lk = threading.Lock()
    with a.cursor() as c:
        c.execute("SELECT conv_id, array_agg(user_id) FROM participants WHERE conv_id<=3 GROUP BY conv_id"); mem = dict(c.fetchall())

    def bump(k):
        with lk: counts[k] = counts.get(k, 0) + 1

    def mem_worker():
        cn = connect(AUTH)
        while not stop.is_set():
            conv = random.randint(1, 3); bump("membership_" + membership_cmd(cn, conv, mem[conv][0], mem_order))
        cn.close()

    def msg_worker():
        cn = connect(AUTH)
        while not stop.is_set():
            conv = random.randint(1, 3)
            r = msg_fn(cn, conv, random.choice(mem[conv]))
            bump("message_" + r)
        cn.close()
    ts = [threading.Thread(target=mem_worker) for _ in range(2)] + [threading.Thread(target=msg_worker) for _ in range(8)]
    for t in ts: t.start()
    time.sleep(dur); stop.set()
    for t in ts: t.join()
    R.setdefault("C2", {})[label] = counts


def proposed_msg(cn, conv, sender):
    try:
        commit_message(cn, conv, sender, uuid.uuid4(), dg(), variant="proposed"); return "ok"
    except pgerr.DeadlockDetected:
        return "deadlock"


def naive_msg(cn, conv, sender):
    try:
        commit_message(cn, conv, sender, uuid.uuid4(), dg(), variant="naive"); return "ok"
    except pgerr.DeadlockDetected:
        return "deadlock"


c2_run("fixed_order_membership_vs_proposed_msgs", "org_first", proposed_msg)
c2_run("fixed_order_membership_vs_naive_msgs(org->conv)", "org_first", naive_msg)
c2_run("REVERSED_membership(conv->org)_vs_naive_msgs(org->conv)", "conv_first", naive_msg, dur=10)
c2_run("fixed_membership_vs_ANTIPATTERN_msg(conv->org FOR SHARE)", "org_first", msg_reverse_gate_lock, dur=10)
print("C2", R["C2"])

# ---------------- C3 gap-free sequence ----------------
R["C3"] = {}
for N in (1, 4, 16, 64):
    conv = 1000 + N; users = list(range(1, 6)); new_conv(a, conv, users)
    total = 640; per = total // N; errs = []
    def w():
        cn = connect(AUTH)
        for _ in range(per):
            try: commit_message(cn, conv, random.choice(users), uuid.uuid4(), dg())
            except Exception as ex: errs.append(type(ex).__name__)
        cn.close()
    t0 = time.perf_counter()
    ts = [threading.Thread(target=w) for _ in range(N)]
    [t.start() for t in ts]; [t.join() for t in ts]
    el = time.perf_counter() - t0
    v = verify_chain(a, conv); v.update({"submitted": per * N, "errors": len(errs), "elapsed_s": round(el, 2),
                                         "single_conversation_commits_per_s": round(v["leaves"] / el, 1)})
    R["C3"][f"N={N}"] = v
print("C3", R["C3"])

# ---------------- C4 removal and binding disable vs submission ----------------
def removal_cmd(cn, conv, user):
    with cn.cursor() as c:
        c.execute("SELECT 1 FROM org_state WHERE org_id=1 FOR UPDATE")
        c.execute("SELECT head_seq FROM conversation_heads WHERE conv_id=%s FOR UPDATE", (conv,))
        h = c.fetchone()[0]
        c.execute("UPDATE participants SET removed_after_sequence=%s WHERE conv_id=%s AND user_id=%s", (h, conv, user))
        c.execute("UPDATE org_state SET authorization_revision=authorization_revision+1 WHERE org_id=1")
    cn.commit(); return h


def race(kind, iterations=200, binding_lock=True):
    viol = 0; committed_by_x = 0; refused = 0; samples = []
    ctrl = connect(AUTH)
    for i in range(iterations):
        conv = 5000 + i + (0 if kind == "removal" else 100000) + (0 if binding_lock else 200000)
        X = 150 + (i % 40)
        new_conv(ctrl, conv, [X, 1, 2])
        stop = threading.Event(); res = []
        def sender():
            cn = connect(AUTH)
            while not stop.is_set():
                try:
                    s, _ = commit_message(cn, conv, X, uuid.uuid4(), dg(), binding_lock=binding_lock, inject_sleep=0.003)
                    res.append(s)
                except (Refused,):
                    res.append("refused")
                except Exception as ex:
                    res.append(type(ex).__name__)
            cn.close()
        ts = [threading.Thread(target=sender) for _ in range(3)]
        [t.start() for t in ts]
        time.sleep(random.uniform(0.005, 0.04))
        if kind == "removal":
            h = removal_cmd(ctrl, conv, X)
        else:
            with ctrl.cursor() as c:
                c.execute("SELECT 1 FROM org_state WHERE org_id=1 FOR UPDATE")
                c.execute("UPDATE bindings SET binding_enabled=false WHERE org_id=1 AND user_id=%s", (X,))
            ctrl.commit()
            with ctrl.cursor() as c:
                c.execute("SELECT pg_xact_commit_timestamp(xmin) FROM bindings WHERE org_id=1 AND user_id=%s", (X,)); dis_ts = c.fetchone()[0]
            ctrl.commit()
        time.sleep(0.03); stop.set(); [t.join() for t in ts]
        with ctrl.cursor() as c:
            if kind == "removal":
                c.execute("SELECT count(*) FROM leaves WHERE conv_id=%s AND sender=%s AND seq>%s", (conv, X, h)); v = c.fetchone()[0]
            else:
                c.execute("SELECT count(*) FROM leaves WHERE conv_id=%s AND sender=%s AND pg_xact_commit_timestamp(xmin) > %s", (conv, X, dis_ts)); v = c.fetchone()[0]
                c.execute("UPDATE bindings SET binding_enabled=true WHERE org_id=1 AND user_id=%s", (X,))
            c.execute("SELECT count(*) FROM leaves WHERE conv_id=%s AND sender=%s", (conv, X)); committed_by_x += c.fetchone()[0]
        ctrl.commit()
        viol += v; refused += res.count("refused")
        if v and len(samples) < 5: samples.append({"conv": conv, "violating_leaves": v})
    ctrl.close()
    return {"iterations": iterations, "violations": viol, "leaves_by_target_before_cutoff_total": committed_by_x, "refusals_after_cutoff": refused, "samples": samples}


R["C4"] = {"removal_vs_submit": race("removal"),
           "binding_disable_vs_submit_FOR_SHARE_on_binding": race("binding", binding_lock=True),
           "binding_disable_vs_submit_UNLOCKED_binding_read": race("binding", binding_lock=False)}
print("C4", R["C4"])

# ---------------- C5 idempotency ----------------
conv = 7000; new_conv(a, conv, [1, 2, 3])
mid = uuid.uuid4(); d1 = dg()
s1, rp1 = commit_message(a, conv, 1, mid, d1)
s2, rp2 = commit_message(a, conv, 1, mid, d1)
try:
    commit_message(a, conv, 1, mid, dg()); conflict = False
except Conflict:
    conflict = True
mid2 = uuid.uuid4(); d2 = dg(); outs = []
def retry():
    cn = connect(AUTH)
    try: outs.append(commit_message(cn, conv, 2, mid2, d2))
    except Exception as ex: outs.append(type(ex).__name__)
    cn.close()
ts = [threading.Thread(target=retry) for _ in range(32)]; [t.start() for t in ts]; [t.join() for t in ts]
with a.cursor() as c:
    c.execute("SELECT count(*) FROM leaves WHERE conv_id=%s AND message_id=%s", (conv, mid2)); n_leaf = c.fetchone()[0]
a.commit()
R["C5"] = {"same_identity_same_seq": s1 == s2 and rp2, "different_digest_conflict": conflict,
           "concurrent_retries": 32, "leaves_created": n_leaf, "distinct_seqs_returned": len({o[0] for o in outs if isinstance(o, tuple)}),
           "replays_reported": sum(1 for o in outs if isinstance(o, tuple) and o[1]), "errors": [o for o in outs if not isinstance(o, tuple)]}
print("C5", R["C5"])

# ---------------- C6 abort tombstone ----------------
conv = 7100; new_conv(a, conv, [1, 2, 3])
m = uuid.uuid4(); ab = abort_message(a, conv, m)
try: commit_message(a, conv, 1, m, dg()); after_abort = "committed"
except Aborted: after_abort = "Aborted"
m2 = uuid.uuid4(); sq, _ = commit_message(a, conv, 1, m2, dg()); ab2 = abort_message(a, conv, m2)
both = 0; neither = 0; inconsistent = 0; outcomes = {}
for i in range(300):
    mm = uuid.uuid4(); d = dg(); r = {}
    bar = threading.Barrier(2)
    def tc():
        cn = connect(AUTH); bar.wait()
        try: r["c"] = ("seq", commit_message(cn, conv, 2, mm, d)[0])
        except Aborted: r["c"] = ("Aborted",)
        cn.close()
    def ta():
        cn = connect(AUTH); bar.wait(); r["a"] = abort_message(cn, conv, mm); cn.close()
    t1, t2 = threading.Thread(target=tc), threading.Thread(target=ta); t1.start(); t2.start(); t1.join(); t2.join()
    with a.cursor() as c:
        c.execute("SELECT count(*) FROM leaves WHERE conv_id=%s AND message_id=%s", (conv, mm)); L = c.fetchone()[0]
        c.execute("SELECT count(*) FROM tombstones WHERE conv_id=%s AND message_id=%s", (conv, mm)); T = c.fetchone()[0]
    a.commit()
    if L and T: both += 1
    if not L and not T: neither += 1
    ok = (L == 1 and T == 0 and r["c"][0] == "seq" and r["a"][0] == "Leaf") or (L == 0 and T == 1 and r["c"][0] == "Aborted" and r["a"][0] == "Tombstoned")
    if not ok: inconsistent += 1
    k = "leaf_won" if L else "tombstone_won"; outcomes[k] = outcomes.get(k, 0) + 1
R["C6"] = {"abort_before_commit": ab[0], "commit_after_abort": after_abort, "abort_after_commit": ab2, "commit_seq": sq,
           "race_iterations": 300, "outcomes": outcomes, "both_leaf_and_tombstone": both, "neither": neither, "inconsistent_return_values": inconsistent,
           "chain": verify_chain(a, conv)}
print("C6", R["C6"])

# ---------------- C7 abandoned allocation ----------------
conv = 7200; new_conv(a, conv, [1, 2, 3])
for _ in range(5): commit_message(a, conv, 1, uuid.uuid4(), dg())
killed = 0; rolled = 0
for i in range(20):
    victim = connect(AUTH)
    with victim.cursor() as c:
        c.execute("SELECT pg_backend_pid()"); pid = c.fetchone()[0]
        c.execute("SELECT head_seq, chain_hash FROM conversation_heads WHERE conv_id=%s FOR UPDATE", (conv,)); h, ch = c.fetchone()
        mm = uuid.uuid4(); d = dg()
        c.execute("INSERT INTO leaves(conv_id,seq,message_id,sender,envelope_digest,prev_leaf_hash,leaf_hash) VALUES (%s,%s,%s,1,%s,%s,%s)",
                  (conv, h + 1, mm, d, bytes(ch), leaf_hash(bytes(ch), conv, h + 1, mm, 1, d)))
        c.execute("UPDATE conversation_heads SET head_seq=%s WHERE conv_id=%s", (h + 1, conv))
    if i % 2 == 0:
        k = connect(AUTH, autocommit=True); k.execute("SELECT pg_terminate_backend(%s)", (pid,)); k.close(); killed += 1
        try: victim.close()
        except Exception: pass
    else:
        victim.rollback(); victim.close(); rolled += 1
    commit_message(a, conv, 2, uuid.uuid4(), dg())


def classify(leaves, rows):
    """§9.5 classification. leaves: {seq:(mid,sender,digest,state)}, rows: {seq:(mid,sender,digest)}"""
    out = {}; page_fail = False
    for s, (mid, snd, d, st) in leaves.items():
        r = rows.get(s)
        if st == "Voided": out[s] = "unavailable(voided)"
        elif r is None: out[s] = "unavailable(missing)+integrity_event"
        elif r == (mid, snd, d): out[s] = "present"
        else: out[s] = "MISMATCH"; page_fail = True
    extra = [s for s in rows if s not in leaves]
    if extra: page_fail = True
    return out, extra, page_fail


L = {s: (f"m{s}", 1, f"d{s}", "Committed") for s in range(1, 11)}
L[7] = ("m7", 1, "d7", "Voided")
rows = {s: (f"m{s}", 1, f"d{s}") for s in range(1, 11) if s not in (4, 7)}
c1, e1, f1 = classify(L, rows)
rows_bad = dict(rows); rows_bad[9] = ("m9", 2, "d9"); rows_bad[11] = ("m11", 1, "d11")
c2, e2, f2 = classify(L, rows_bad)
R["C7"] = {"killed_mid_txn": killed, "rolled_back_mid_txn": rolled, "chain_after": verify_chain(a, conv),
           "reader_case_missing_and_voided": {"classes": c1, "page_fail_closed": f1},
           "reader_case_sender_mismatch_and_extra_row": {"classes": {k: v for k, v in c2.items() if v != 'present'}, "extra_rows": e2, "page_fail_closed": f2}}
print("C7", R["C7"])
save("c2_c7.json", R)
