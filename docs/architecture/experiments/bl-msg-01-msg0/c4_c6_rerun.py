"""C4 and C6 re-run. Fixes two harness defects found in c2_c7_correctness.py (kept for the record):
C4: sender threads connected after the cut-off, so the race was vacuous (0 sends). Now senders connect first and the cut-off
is applied only after >=1 send has committed, then at a random 0-20 ms offset.
C6: abort always won because commit performs one extra round trip before taking the conversation lock. Now a random 0-15 ms
delay is applied to either side so both orders occur."""
import hashlib, random, threading, time, uuid
from common import *

def dg(): return hashlib.sha256(uuid.uuid4().bytes).digest()
a = connect(AUTH)
def new_conv(conv, users):
    a.execute("INSERT INTO conversation_heads(conv_id,org_id) VALUES (%s,1) ON CONFLICT DO NOTHING", (conv,))
    for u in users: a.execute("INSERT INTO participants(conv_id,user_id) VALUES (%s,%s) ON CONFLICT DO NOTHING", (conv, u))
    a.commit()

def race(kind, base, iterations=200, binding_lock=True):
    viol = 0; before = 0; refused = 0; other = {}; samples = []
    for i in range(iterations):
        conv = base + i; X = 150 + (i % 40); new_conv(conv, [X, 1, 2])
        conns = [connect(AUTH) for _ in range(3)]
        stop = threading.Event(); go = threading.Event(); res = []; lk = threading.Lock()
        def sender(cn):
            go.wait()
            while not stop.is_set():
                try:
                    s, _ = commit_message(cn, conv, X, uuid.uuid4(), dg(), binding_lock=binding_lock, inject_sleep=0.003)
                    with lk: res.append(s)
                except Refused:
                    with lk: res.append("refused")
                except Exception as ex:
                    with lk: other[type(ex).__name__] = other.get(type(ex).__name__, 0) + 1
        ts = [threading.Thread(target=sender, args=(c,)) for c in conns]; [t.start() for t in ts]; go.set()
        while not any(isinstance(r, int) for r in res): time.sleep(0.001)
        time.sleep(random.uniform(0, 0.02))
        if kind == "removal":
            with a.cursor() as c:
                c.execute("SELECT 1 FROM org_state WHERE org_id=1 FOR UPDATE")
                c.execute("SELECT head_seq FROM conversation_heads WHERE conv_id=%s FOR UPDATE", (conv,)); h = c.fetchone()[0]
                c.execute("UPDATE participants SET removed_after_sequence=%s WHERE conv_id=%s AND user_id=%s", (h, conv, X))
            a.commit()
        else:
            with a.cursor() as c:
                c.execute("SELECT 1 FROM org_state WHERE org_id=1 FOR UPDATE")
                c.execute("UPDATE bindings SET binding_enabled=false WHERE org_id=1 AND user_id=%s", (X,))
            a.commit()
            dis_ts = a.execute("SELECT pg_xact_commit_timestamp(xmin) FROM bindings WHERE org_id=1 AND user_id=%s", (X,)).fetchone()[0]; a.commit()
        time.sleep(0.03); stop.set(); [t.join() for t in ts]; [c.close() for c in conns]
        if kind == "removal":
            v = a.execute("SELECT count(*) FROM leaves WHERE conv_id=%s AND sender=%s AND seq>%s", (conv, X, h)).fetchone()[0]
        else:
            v = a.execute("SELECT count(*) FROM leaves WHERE conv_id=%s AND sender=%s AND pg_xact_commit_timestamp(xmin) > %s", (conv, X, dis_ts)).fetchone()[0]
            a.execute("UPDATE bindings SET binding_enabled=true WHERE org_id=1 AND user_id=%s", (X,))
        before += a.execute("SELECT count(*) FROM leaves WHERE conv_id=%s AND sender=%s", (conv, X)).fetchone()[0]; a.commit()
        viol += v; refused += res.count("refused")
        if v and len(samples) < 5: samples.append({"conv": conv, "violating_leaves": v})
    return {"iterations": iterations, "violations": viol, "leaves_by_target_total": before, "refusals_after_cutoff": refused,
            "other_errors": other, "samples": samples}

R = {"C4": {"removal_vs_submit": race("removal", 300000),
            "binding_disable_vs_submit_FOR_SHARE_on_binding": race("binding", 400000, binding_lock=True),
            "binding_disable_vs_submit_UNLOCKED_binding_read": race("binding", 500000, binding_lock=False)}}
print(R["C4"])

conv = 600000; new_conv(conv, [1, 2, 3])
both = neither = inconsistent = 0; outcomes = {}
for i in range(300):
    mm = uuid.uuid4(); d = dg(); r = {}
    ca, cb = connect(AUTH), connect(AUTH); bar = threading.Barrier(2)
    dc, da = (random.uniform(0, 0.015), 0) if i % 2 else (0, random.uniform(0, 0.015))
    def tc():
        bar.wait(); time.sleep(dc)
        try: r["c"] = ("seq", commit_message(ca, conv, 2, mm, d)[0])
        except Aborted: r["c"] = ("Aborted",)
    def ta():
        bar.wait(); time.sleep(da); r["a"] = abort_message(cb, conv, mm)
    t1, t2 = threading.Thread(target=tc), threading.Thread(target=ta); t1.start(); t2.start(); t1.join(); t2.join(); ca.close(); cb.close()
    L = a.execute("SELECT count(*) FROM leaves WHERE conv_id=%s AND message_id=%s", (conv, mm)).fetchone()[0]
    T = a.execute("SELECT count(*) FROM tombstones WHERE conv_id=%s AND message_id=%s", (conv, mm)).fetchone()[0]; a.commit()
    both += bool(L and T); neither += bool(not L and not T)
    ok = (L == 1 and T == 0 and r["c"][0] == "seq" and r["a"][0] == "Leaf") or (L == 0 and T == 1 and r["c"][0] == "Aborted" and r["a"][0] == "Tombstoned")
    inconsistent += (not ok); k = "leaf_won" if L else "tombstone_won"; outcomes[k] = outcomes.get(k, 0) + 1
R["C6_race"] = {"iterations": 300, "outcomes": outcomes, "both": both, "neither": neither, "inconsistent_return_values": inconsistent, "chain": verify_chain(a, conv)}
save("c4_c6_rerun.json", R)
