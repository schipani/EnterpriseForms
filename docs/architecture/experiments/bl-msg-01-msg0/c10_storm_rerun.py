"""C10 storm re-run: fixes a harness bug in c9_c10_notify.py where jittered tasks were not sorted by scheduled time
(workers blocked on future items while due items waited), which inflated the jitter latency. Also records a client-side baseline."""
import queue, random, threading, time
from common import *
CHANGES = ("SELECT p.conv_id, h.head_sequence FROM participant_projection p JOIN business_conv_heads h ON h.conv_id=p.conv_id "
           "WHERE p.user_id=%s ORDER BY p.conv_id")
def storm(clients=500, jitter_s=0.0, pool=60):
    items = sorted((random.uniform(0, jitter_s), 1 + i % 500) for i in range(clients))
    conns = [connect(BUS, autocommit=True) for _ in range(pool)]
    q = queue.Queue(); lat = []; svc = []; lk = threading.Lock()
    t0 = time.perf_counter()
    for off, u in items: q.put((t0 + off, u))
    def w(c):
        while True:
            try: when, u = q.get_nowait()
            except queue.Empty: break
            d = when - time.perf_counter()
            if d > 0: time.sleep(d)
            s = time.perf_counter(); c.execute(CHANGES, (u,)).fetchall(); e = time.perf_counter()
            with lk: lat.append((e - when) * 1000); svc.append((e - s) * 1000)
    ts = [threading.Thread(target=w, args=(c,)) for c in conns]; [t.start() for t in ts]; [t.join() for t in ts]
    for c in conns: c.close()
    return {"clients": clients, "jitter_s": jitter_s, "pool_connections": pool, "latency_from_due_time_ms": summary(lat),
            "query_round_trip_ms": summary(svc), "wall_s": round(time.perf_counter() - t0, 2)}
c = connect(BUS, autocommit=True)
base = []
for i in range(200):
    s = time.perf_counter(); c.execute(CHANGES, (1 + i,)).fetchall(); base.append((time.perf_counter() - s) * 1000)
out = {"serial_single_connection_round_trip_ms": summary(base)}
for r in (1, 2):
    out[f"no_jitter_r{r}"] = storm(jitter_s=0.0)
    out[f"jitter_5s_r{r}"] = storm(jitter_s=5.0)
save("c10_storm_rerun.json", out)
