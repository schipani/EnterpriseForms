"""C11: organization-gate availability coupling. Part 1 = MODEL (discrete-event simulation, labelled as such).
Part 2 = MEASURED DB behaviour: real gate flips in msg0-authdb at 2.4 cmds/s while messages are sent at 10/s with client retry."""
import hashlib, heapq, queue, random, sys, threading, time, uuid
from common import *

R = {"model": {}, "measured": {}}
D_LO, D_HI = 0.164, 0.513  # R-37 Effective wait range, uniform (assumption)


def simulate(cmd_rate, sim_s=3600.0, msg_rate=10.0, seed=1, max_retry_s=30.0):
    rnd = random.Random(seed)
    # security commands: Poisson arrivals, served one at a time (org FOR UPDATE serializes), gate closed while any is pending
    t = 0.0; free_at = 0.0; closed = []
    while t < sim_s:
        t += rnd.expovariate(cmd_rate)
        start = max(t, free_at); end = start + rnd.uniform(D_LO, D_HI)
        closed.append((t, end)); free_at = end
    # merge into closed intervals (gate closed from arrival of a command until the queue drains)
    merged = []
    for s, e in closed:
        if merged and s <= merged[-1][1]: merged[-1][1] = max(merged[-1][1], e)
        else: merged.append([s, e])
    total_closed = sum(min(e, sim_s) - s for s, e in merged if s < sim_s)
    import bisect
    starts = [m[0] for m in merged]

    def is_closed(x):
        i = bisect.bisect_right(starts, x) - 1
        return i >= 0 and merged[i][0] <= x < merged[i][1]
    first_refused = 0; n = 0; added = []; gave_up = 0
    x = 0.0
    while x < sim_s - max_retry_s:
        x += rnd.expovariate(msg_rate); n += 1
        tt = x; attempt = 0
        if is_closed(tt): first_refused += 1
        while is_closed(tt):
            attempt += 1
            backoff = rnd.uniform(0, min(2.0, 0.1 * 2 ** attempt))  # full jitter, base 100 ms, cap 2 s
            tt += backoff
            if tt - x > max_retry_s: gave_up += 1; break
        added.append((tt - x) * 1000)
    longest = max((e - s for s, e in merged), default=0)
    return {"cmd_rate": cmd_rate, "utilization_rho": round(cmd_rate * (D_LO + D_HI) / 2, 3), "closed_fraction": round(total_closed / sim_s, 4),
            "longest_closed_interval_s": round(longest, 2), "sends": n, "first_attempt_refusal_rate": round(first_refused / n, 4),
            "gave_up_after_30s": gave_up, "eventual_success_rate": round(1 - gave_up / n, 5), "added_latency_ms": summary(added)}


for r in (0.5, 1.0, 2.4, 3.0):
    R["model"][str(r)] = simulate(r)
print(R["model"])

# Part 2 measured: 2.4 cmds/s for 30 s
a = connect(AUTH); seed_auth(a, users=200, convs=20, members_per_conv=5)
members = dict(a.execute("SELECT conv_id, array_agg(user_id) FROM participants GROUP BY conv_id").fetchall()); a.commit(); a.close()
stop = threading.Event(); cmdq = queue.Queue()
CMD_RATE = 2.4; DUR = 30.0
closed_time = [0.0]


def cmd_worker():
    cn = connect(AUTH)
    while not stop.is_set():
        try: cmdq.get(timeout=0.1)
        except queue.Empty: continue
        with cn.cursor() as c:
            c.execute("SELECT 1 FROM org_state WHERE org_id=1 FOR UPDATE")
            c.execute("UPDATE org_state SET gate_open=false, authorization_revision=authorization_revision+1 WHERE org_id=1")
        cn.commit()
        s = time.perf_counter(); time.sleep(random.uniform(D_LO, D_HI))  # projection catch-up (SpiceDB not modelled)
        if cmdq.empty():
            cn.execute("UPDATE org_state SET gate_open=true WHERE org_id=1"); cn.commit()
        closed_time[0] += time.perf_counter() - s
    cn.close()


res = {"first_refused": 0, "sends": 0, "gave_up": 0}; added = []; lk = threading.Lock(); mq = queue.Queue()


def msg_worker():
    cn = connect(AUTH)
    while not stop.is_set() or not mq.empty():
        try: sched = mq.get(timeout=0.1)
        except queue.Empty: continue
        conv = random.randint(1, 20); snd = random.choice(members[conv]); mid = uuid.uuid4(); d = hashlib.sha256(mid.bytes).digest()
        attempt = 0; first = True
        while True:
            try:
                commit_message(cn, conv, snd, mid, d); break
            except NotReady:
                if first:
                    with lk: res["first_refused"] += 1
                first = False; attempt += 1
                if time.perf_counter() - sched > 30:
                    with lk: res["gave_up"] += 1
                    break
                time.sleep(random.uniform(0, min(2.0, 0.1 * 2 ** attempt)))
        with lk:
            res["sends"] += 1; added.append((time.perf_counter() - sched) * 1000)
    cn.close()


ts = [threading.Thread(target=cmd_worker)] + [threading.Thread(target=msg_worker) for _ in range(32)]
[t.start() for t in ts]
t0 = time.perf_counter(); nc = t0; nm = t0
while time.perf_counter() < t0 + DUR:
    now = time.perf_counter()
    if now >= nc: cmdq.put(1); nc += random.expovariate(CMD_RATE)
    if now >= nm: mq.put(nm); nm += random.expovariate(10.0)
    time.sleep(0.001)
time.sleep(35); stop.set(); [t.join() for t in ts]
R["measured"] = {"cmd_rate": CMD_RATE, "duration_s": DUR, "msg_rate": 10, "sends": res["sends"],
                 "first_attempt_refusal_rate": round(res["first_refused"] / max(1, res["sends"]), 4), "gave_up_after_30s": res["gave_up"],
                 "send_latency_incl_retries_ms": summary(added), "approx_closed_fraction": round(closed_time[0] / DUR, 3),
                 "commands_left_in_queue_at_end": cmdq.qsize()}
save("c11.json", R)
