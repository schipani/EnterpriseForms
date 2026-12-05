"""C1: message commit throughput/latency under background org-wide FOR UPDATE record commits.
Usage: python c1_throughput.py <variant proposed|naive|share> <hold_ms> <msg_rate> <duration_s> <tag>"""
import queue, random, sys, threading, time, uuid, hashlib
import psycopg
from common import *

variant, hold_ms, rate, dur, tag = sys.argv[1], int(sys.argv[2]), float(sys.argv[3]), float(sys.argv[4]), sys.argv[5]
REC_RATE = 2.4
WARM = 5.0

a = connect(AUTH)
seed_auth(a, users=200, convs=20, members_per_conv=5)
with a.cursor() as c:
    c.execute("SELECT conv_id, array_agg(user_id) FROM participants GROUP BY conv_id")
    members = dict(c.fetchall())
a.close()

stop = threading.Event()
rec_q, msg_q = queue.Queue(), queue.Queue()
rec_lat, rec_wait, msg_db, msg_e2e, errors = [], [], [], [], {}
lock = threading.Lock()
t0 = time.perf_counter()


def rec_worker():
    conn = connect(AUTH)
    while not stop.is_set():
        try:
            sched = rec_q.get(timeout=0.2)
        except queue.Empty:
            continue
        s = time.perf_counter()
        with conn.cursor() as c:
            c.execute("SELECT authorization_revision FROM org_state WHERE org_id=1 FOR UPDATE")
            got = time.perf_counter()
            c.execute("SELECT pg_sleep(%s)", (hold_ms / 1000.0,))
            c.execute("INSERT INTO record_heads(org_id,content_revision) VALUES (1,1)")
        conn.commit()
        e = time.perf_counter()
        if sched - t0 > WARM:
            with lock:
                rec_lat.append((e - sched) * 1000); rec_wait.append((got - s) * 1000)
    conn.close()


def msg_worker():
    conn = connect(AUTH)
    while not stop.is_set():
        try:
            sched = msg_q.get(timeout=0.2)
        except queue.Empty:
            continue
        conv = random.randint(1, 20)
        sender = random.choice(members[conv])
        mid = uuid.uuid4()
        dg = hashlib.sha256(mid.bytes).digest()
        s = time.perf_counter()
        try:
            commit_message(conn, conv, sender, mid, dg, variant=variant)
            ok = True
        except Exception as ex:
            ok = False
            with lock:
                errors[type(ex).__name__] = errors.get(type(ex).__name__, 0) + 1
        e = time.perf_counter()
        if ok and sched - t0 > WARM:
            with lock:
                msg_db.append((e - s) * 1000); msg_e2e.append((e - sched) * 1000)
    conn.close()


threads = [threading.Thread(target=rec_worker) for _ in range(6)] + [threading.Thread(target=msg_worker) for _ in range(48)]
for t in threads: t.start()
time.sleep(1.0)
t0 = time.perf_counter()
end = t0 + WARM + dur
nr, nm = t0, t0
offered = 0
while time.perf_counter() < end:
    now = time.perf_counter()
    if now >= nr:
        rec_q.put(nr); nr += random.expovariate(REC_RATE)
    if now >= nm:
        msg_q.put(nm); nm += random.expovariate(rate)
        if nm - t0 > WARM: offered += 1
    time.sleep(0.0005)
# drain up to 20 s
drain_start = time.perf_counter()
while (not msg_q.empty()) and time.perf_counter() - drain_start < 20:
    time.sleep(0.1)
time.sleep(2)
stop.set()
for t in threads: t.join()
backlog = msg_q.qsize()
res = {"variant": variant, "hold_ms": hold_ms, "offered_rate": rate, "offered_msgs_measured_window": offered, "measure_s": dur, "record_rate": REC_RATE,
       "msgs_committed_measured": len(msg_db), "achieved_msgs_per_s": round(len(msg_db) / dur, 2),
       "msg_db_ms": summary(msg_db), "msg_end_to_end_ms_incl_queue": summary(msg_e2e), "unprocessed_backlog_after_drain": backlog,
       "record_commits": len(rec_lat), "record_lock_wait_ms": summary(rec_wait), "record_end_to_end_ms": summary(rec_lat), "errors": errors}
save(f"c1_{tag}.json", res)
