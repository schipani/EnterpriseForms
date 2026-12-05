"""C9/C10: PostgreSQL LISTEN/NOTIFY as the hint bus; user_inbox_streams contention; replica kill and reconnect storm."""
import json, queue, random, threading, time
import psycopg
from psycopg import errors as pgerr
from common import *

R = {}
b = connect(BUS, autocommit=True)
b.execute("""DROP TABLE IF EXISTS user_inbox_streams, participant_projection, business_conv_heads;
CREATE TABLE user_inbox_streams(user_id int PRIMARY KEY, stream_sequence bigint NOT NULL DEFAULT 0, published_sequence bigint NOT NULL DEFAULT 0, stream_epoch int NOT NULL DEFAULT 1);
CREATE TABLE participant_projection(user_id int, conv_id int, PRIMARY KEY(user_id, conv_id));
CREATE TABLE business_conv_heads(conv_id int PRIMARY KEY, head_sequence bigint NOT NULL DEFAULT 0);
INSERT INTO user_inbox_streams(user_id) SELECT g FROM generate_series(1,500) g;
INSERT INTO business_conv_heads(conv_id, head_sequence) SELECT g, (random()*1000)::int FROM generate_series(1,2000) g;
INSERT INTO participant_projection SELECT DISTINCT 1 + (random()*499)::int, g FROM generate_series(1,2000) g, generate_series(1,5);
CREATE INDEX ON participant_projection(conv_id);
ANALYZE;""")


class Listener:
    def __init__(self, name):
        self.name = name; self.got = []; self.conn = connect(BUS, autocommit=True); self.conn.execute("LISTEN inbox_changed")
        self.pid = self.conn.execute("SELECT pg_backend_pid()").fetchone()[0]
        self.alive = True; self.t = threading.Thread(target=self.run, daemon=True); self.t.start()

    def run(self):
        try:
            while self.alive:
                for n in self.conn.notifies(timeout=0.2):
                    self.got.append((time.perf_counter(), n.payload))
        except Exception as ex:
            self.err = type(ex).__name__

    def stop(self):
        self.alive = False
        self.t.join(timeout=3)
        try:
            self.conn.close()
        except Exception:
            pass


# (a) delivery only after commit; ordering
L = Listener("a")
s = connect(BUS)
s.execute("SELECT pg_notify('inbox_changed', 'pre-commit-1')"); s.execute("SELECT pg_notify('inbox_changed', 'pre-commit-2')")
time.sleep(0.5); before = len(L.got)
s.commit(); time.sleep(0.5); after = [p for _, p in L.got]
s.execute("SELECT pg_notify('inbox_changed','rolled-back')"); s.rollback(); time.sleep(0.3)
seqs = []
for i in range(200):
    s.execute("SELECT pg_notify('inbox_changed', %s)", (f"ord-{i}",)); s.commit()
time.sleep(0.5)
ordp = [p for _, p in L.got if p.startswith("ord-")]
R["a_after_commit_and_order"] = {"received_before_commit": before, "received_after_commit": after[:2],
                                 "rolled_back_delivered": any(p == "rolled-back" for _, p in L.got),
                                 "ordered_200": ordp == [f"ord-{i}" for i in range(200)]}
# (b) payload limit
try:
    s.execute("SELECT pg_notify('inbox_changed', %s)", ("x" * 7999,)); s.commit(); ok7999 = True
except Exception as ex:
    s.rollback(); ok7999 = type(ex).__name__
try:
    s.execute("SELECT pg_notify('inbox_changed', %s)", ("x" * 8000,)); s.commit(); ok8000 = True
except Exception as ex:
    s.rollback(); ok8000 = f"{type(ex).__name__}: {str(ex).splitlines()[0]}"
R["b_payload_limit"] = {"7999_bytes": ok7999, "8000_bytes": ok8000}
# (c) duplicate collapse
L.got.clear()
for _ in range(5): s.execute("SELECT pg_notify('inbox_changed','dup-same')")
s.execute("SELECT pg_notify('inbox_changed','dup-other')"); s.commit(); time.sleep(0.5)
R["c_same_txn_duplicates"] = {"sent": "5x dup-same + 1x dup-other in one txn", "received": [p for _, p in L.got]}
L.stop()


# (d) throughput/latency with 3 listener replicas; each notify bumps a user stream (same txn)
def rate_run(rate, dur=20.0, senders=6):
    Ls = [Listener(f"r{i}") for i in range(3)]
    time.sleep(0.3)
    sent = {}; lk = threading.Lock(); stop = threading.Event(); q = queue.Queue(); errs = [0]

    def sender():
        cn = connect(BUS)
        while not stop.is_set():
            try: k = q.get(timeout=0.2)
            except queue.Empty: continue
            u = random.randint(1, 500)
            try:
                seq = cn.execute("UPDATE user_inbox_streams SET stream_sequence=stream_sequence+1 WHERE user_id=%s RETURNING stream_sequence", (u,)).fetchone()[0]
                cn.execute("SELECT pg_notify('inbox_changed', %s)", (f"{k}|{u}|messages|{seq}",))
                t = time.perf_counter(); cn.commit(); te = time.perf_counter()
                with lk: sent[str(k)] = (t, te)
            except Exception:
                cn.rollback(); errs[0] += 1
        cn.close()
    ts = [threading.Thread(target=sender) for _ in range(senders)]; [t.start() for t in ts]
    t0 = time.perf_counter(); nxt = t0; k = 0
    while time.perf_counter() < t0 + dur:
        if time.perf_counter() >= nxt:
            q.put(k); k += 1; nxt += 1.0 / rate
        else:
            time.sleep(0.0003)
    time.sleep(2); stop.set(); [t.join() for t in ts]; time.sleep(1)
    usage = connect(BUS, autocommit=True).execute("SELECT pg_notification_queue_usage()").fetchone()[0]
    out = {"offered": k, "committed": len(sent), "achieved_per_s": round(len(sent) / dur, 1), "sender_errors": errs[0], "queue_usage_after": usage, "listeners": {}}
    for Lr in Ls:
        lat_start, lat_end = [], []; got = set()
        for tr, p in Lr.got:
            key = p.split("|")[0]
            if key in sent:
                got.add(key); lat_start.append((tr - sent[key][0]) * 1000); lat_end.append((tr - sent[key][1]) * 1000)
        out["listeners"][Lr.name] = {"received": len(got), "lost_while_connected": len(sent) - len(got),
                                     "latency_from_commit_call_ms": summary(lat_start), "latency_from_commit_return_ms": summary(lat_end)}
        Lr.stop()
    return out


R["d_rates"] = {str(r): rate_run(r) for r in (10, 100, 500)}

# (e) listener disconnect: loss and catch-up repair
Lr = Listener("e")
cn = connect(BUS)
users = list(range(1, 51))
last_seen = {u: cn.execute("SELECT stream_sequence FROM user_inbox_streams WHERE user_id=%s", (u,)).fetchone()[0] for u in users}
cn.commit()
Lr.stop()  # replica's LISTEN connection drops
during = 0
for i in range(100):
    u = random.choice(users)
    cn.execute("UPDATE user_inbox_streams SET stream_sequence=stream_sequence+1 WHERE user_id=%s", (u,))
    cn.execute("SELECT pg_notify('inbox_changed', %s)", (f"lost-{i}|{u}",)); cn.commit(); during += 1
L2 = Listener("e2")  # reconnect
time.sleep(0.5)
recv_lost = [p for _, p in L2.got if p.startswith("lost-")]
# catch-up: on (re)connect the hub sends current sequences; the client compares with last seen
cur = dict(cn.execute("SELECT user_id, stream_sequence FROM user_inbox_streams WHERE user_id = ANY(%s)", (users,)).fetchall()); cn.commit()
behind = {u for u in users if cur[u] > last_seen[u]}
actually_changed = {u for u in users if cur[u] != last_seen[u]}
R["e_disconnect"] = {"notified_during_disconnect": during, "received_after_reconnect": len(recv_lost),
                     "users_with_updates": len(actually_changed), "users_detected_behind_by_catchup": len(behind),
                     "repaired_fraction": (len(behind & actually_changed) / len(actually_changed)) if actually_changed else None}
L2.stop()

# (f) queue usage with a stalled listener (bounded test; never filling the 8 GB queue)
stalled = connect(BUS, autocommit=True); stalled.execute("LISTEN inbox_changed")
stalled.execute("BEGIN"); stalled.execute("SELECT 1")  # an open transaction in a listening session pins the queue tail
usage = []
for blk in range(5):
    for i in range(2000):
        cn.execute("SELECT pg_notify('inbox_changed', %s)", (f"fill-{blk}-{i}-" + "y" * 900,)); cn.commit()
    usage.append(cn.execute("SELECT pg_notification_queue_usage()").fetchone()[0]); cn.commit()
stalled.execute("COMMIT"); stalled.close(); time.sleep(1)
usage_after = cn.execute("SELECT pg_notification_queue_usage()").fetchone()[0]; cn.commit()
R["f_queue_usage"] = {"notifications_~930B": 10000, "usage_while_stalled": usage, "usage_after_stalled_listener_gone": usage_after}


# (g) user_inbox_streams update contention: overlapping groups of 49
def contention(ordered, dur=20.0, threads=16):
    stop = threading.Event(); res = {"ok": 0, "deadlock": 0, "other": 0}; lat = []; lk = threading.Lock()
    hot = list(range(1, 101))  # 100 users, groups of 49 overlap heavily

    def w():
        c = connect(BUS)
        while not stop.is_set():
            g = random.sample(hot, 49)
            if ordered: g.sort()
            t = time.perf_counter()
            try:
                for u in g:
                    c.execute("UPDATE user_inbox_streams SET stream_sequence=stream_sequence+1 WHERE user_id=%s", (u,))
                c.commit(); k = "ok"
            except pgerr.DeadlockDetected:
                c.rollback(); k = "deadlock"
            except Exception:
                c.rollback(); k = "other"
            with lk:
                res[k] += 1
                if k == "ok": lat.append((time.perf_counter() - t) * 1000)
        c.close()
    ts = [threading.Thread(target=w) for _ in range(threads)]; [t.start() for t in ts]; time.sleep(dur); stop.set(); [t.join() for t in ts]
    res["txn_ms"] = summary(lat); res["group_sends_per_s"] = round(res["ok"] / dur, 1)
    return res


def contention_single_stmt(dur=20.0, threads=16):
    stop = threading.Event(); res = {"ok": 0, "deadlock": 0, "other": 0}; lat = []; lk = threading.Lock()

    def w():
        c = connect(BUS)
        while not stop.is_set():
            g = random.sample(range(1, 101), 49); t = time.perf_counter()
            try:
                c.execute("UPDATE user_inbox_streams s SET stream_sequence=s.stream_sequence+1 FROM (SELECT user_id FROM user_inbox_streams WHERE user_id = ANY(%s) ORDER BY user_id FOR UPDATE) o WHERE s.user_id=o.user_id", (g,))
                c.commit(); k = "ok"
            except pgerr.DeadlockDetected:
                c.rollback(); k = "deadlock"
            except Exception:
                c.rollback(); k = "other"
            with lk:
                res[k] += 1
                if k == "ok": lat.append((time.perf_counter() - t) * 1000)
        c.close()
    ts = [threading.Thread(target=w) for _ in range(threads)]; [t.start() for t in ts]; time.sleep(dur); stop.set(); [t.join() for t in ts]
    res["txn_ms"] = summary(lat); res["group_sends_per_s"] = round(res["ok"] / dur, 1)
    return res


R["g_stream_contention"] = {"ordered_by_user_id": contention(True), "random_order": contention(False),
                            "single_statement_locked_in_order": contention_single_stmt()}
save("c9.json", R)

# ---------------- C10 replica kill + reconnect storm ----------------
C = {}
Ls = [Listener(f"rep{i}") for i in range(3)]
time.sleep(0.3)
killer = connect(BUS, autocommit=True)
for i in range(50): cn.execute("SELECT pg_notify('inbox_changed', %s)", (f"pre-{i}",)); cn.commit()
killer.execute("SELECT pg_terminate_backend(%s)", (Ls[0].pid,))
for i in range(50): cn.execute("SELECT pg_notify('inbox_changed', %s)", (f"post-{i}",)); cn.commit()
time.sleep(0.5)
C["replica_kill"] = {Lr.name: {"pre": sum(p.startswith('pre-') for _, p in Lr.got), "post": sum(p.startswith('post-') for _, p in Lr.got),
                               "error": getattr(Lr, 'err', None)} for Lr in Ls}
for Lr in Ls: Lr.stop()

CHANGES = ("SELECT p.conv_id, h.head_sequence FROM participant_projection p JOIN business_conv_heads h ON h.conv_id=p.conv_id "
           "WHERE p.user_id=%s ORDER BY p.conv_id")


def storm(clients=500, jitter_s=0.0, pool=60):
    q = queue.Queue(); lat = []; lk = threading.Lock(); t0 = time.perf_counter()
    for i in range(clients):
        q.put((t0 + random.uniform(0, jitter_s), 1 + i % 500))
    def w():
        c = connect(BUS, autocommit=True)
        while True:
            try: when, u = q.get_nowait()
            except queue.Empty: break
            d = when - time.perf_counter()
            if d > 0: time.sleep(d)
            c.execute(CHANGES, (u,)).fetchall()
            with lk: lat.append((time.perf_counter() - when) * 1000)
        c.close()
    # pre-open pool (models replicas' connection pools), then release
    ts = [threading.Thread(target=w) for _ in range(pool)]; [t.start() for t in ts]; [t.join() for t in ts]
    return {"clients": clients, "jitter_s": jitter_s, "pool_connections": pool, "latency_incl_pool_wait_ms": summary(lat),
            "wall_s": round(time.perf_counter() - t0, 2)}


st0 = connect(BUS, autocommit=True).execute("SELECT xact_commit, blks_hit, blks_read, tup_returned FROM pg_stat_database WHERE datname='msg0'").fetchone()
C["storm_no_jitter"] = storm(jitter_s=0.0)
C["storm_jitter_5s"] = storm(jitter_s=5.0)
C["storm_no_jitter_repeat"] = storm(jitter_s=0.0)
st1 = connect(BUS, autocommit=True).execute("SELECT xact_commit, blks_hit, blks_read, tup_returned FROM pg_stat_database WHERE datname='msg0'").fetchone()
C["db_counters_delta_3_storms"] = dict(zip(["xact_commit", "blks_hit", "blks_read", "tup_returned"], [y - x for x, y in zip(st0, st1)]))
C["explain_changes"] = [r[0] for r in connect(BUS, autocommit=True).execute("EXPLAIN (ANALYZE, BUFFERS) " + CHANGES.replace("%s", "42")).fetchall()]
C["pooler"] = "NOT-PERFORMED: no pgbouncer image present locally (not pulled)."
save("c10.json", C)
