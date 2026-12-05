"""C8: cross-store partial failures (kill containers) and restore-behind detection; sequence-base skip."""
import hashlib, subprocess, threading, time, uuid
import psycopg
from common import *

R = {}


def wait_ready(name, timeout=60):
    t0 = time.time()
    while time.time() - t0 < timeout:
        try:
            c = connect(name); c.execute("SELECT 1"); c.close(); return round(time.time() - t0, 2)
        except Exception:
            time.sleep(0.5)
    raise RuntimeError("not ready " + name)


def docker(*args):
    subprocess.run(["docker", *args], check=True, capture_output=True)


a = connect(AUTH); seed_auth(a, users=20, convs=3, members_per_conv=3)
with a.cursor() as c: c.execute("SELECT user_id FROM participants WHERE conv_id=1 ORDER BY user_id"); U = [r[0] for r in c.fetchall()]
a.close()
b = connect(BUS)
with b.cursor() as c:
    c.execute("DROP TABLE IF EXISTS messages; CREATE TABLE messages(conv_id int, message_id uuid, sender int, envelope_digest bytea, message_state text,"
              " message_sequence bigint, PRIMARY KEY(conv_id,message_id))")
b.commit(); b.close()


def stage(conv, mid, sender, d):
    with connect(BUS) as b:
        b.execute("INSERT INTO messages VALUES (%s,%s,%s,%s,'Staged',NULL)", (conv, mid, sender, d))


def finalize(conv, mid, seq):
    with connect(BUS) as b:
        b.execute("UPDATE messages SET message_state='Committed', message_sequence=%s WHERE conv_id=%s AND message_id=%s AND message_state='Staged'", (seq, conv, mid))


def reconcile():
    """Leased reconciler (own credential in the design): finalize if leaf; else AbortMessage, then expire on tombstone."""
    acts = []
    with connect(BUS) as b, connect(AUTH) as au:
        staged = b.execute("SELECT conv_id, message_id FROM messages WHERE message_state='Staged'").fetchall()
        for conv, mid in staged:
            r = abort_message(au, conv, mid)
            if r[0] == "Leaf":
                b.execute("UPDATE messages SET message_state='Committed', message_sequence=%s WHERE conv_id=%s AND message_id=%s", (r[1], conv, mid)); acts.append("finalized")
            else:
                b.execute("UPDATE messages SET message_state='Expired' WHERE conv_id=%s AND message_id=%s", (conv, mid)); acts.append("aborted+expired")
            b.commit()
    return acts


def state_of(conv, mid):
    with connect(BUS) as b, connect(AUTH) as au:
        s = b.execute("SELECT message_state, message_sequence FROM messages WHERE conv_id=%s AND message_id=%s", (conv, mid)).fetchone()
        l = au.execute("SELECT seq FROM leaves WHERE conv_id=%s AND message_id=%s", (conv, mid)).fetchone()
        t = au.execute("SELECT 1 FROM tombstones WHERE conv_id=%s AND message_id=%s", (conv, mid)).fetchone()
    return {"business": s, "leaf_seq": l[0] if l else None, "tombstone": bool(t)}


def send(conv, sender):
    mid = uuid.uuid4(); d = hashlib.sha256(mid.bytes).digest(); stage(conv, mid, sender, d)
    with connect(AUTH) as au: seq, _ = commit_message(au, conv, sender, mid, d)
    finalize(conv, mid, seq); return mid, d, seq


for _ in range(5): send(1, U[0])

# Case 1: BusinessDb dies after Authority commit, before finalize
mid = uuid.uuid4(); d = hashlib.sha256(mid.bytes).digest(); stage(1, mid, U[0], d)
with connect(AUTH) as au: seq, _ = commit_message(au, 1, U[0], mid, d)
docker("kill", BUS)
try:
    finalize(1, mid, seq); fin = "unexpected success"
except Exception as ex:
    fin = type(ex).__name__
docker("start", BUS); rt = wait_ready(BUS)
before = state_of(1, mid); acts = reconcile(); after = state_of(1, mid)
R["case1_busdb_killed_after_authority_commit"] = {"finalize_error": fin, "busdb_restart_s": rt, "before_reconcile": before, "reconciler": acts, "after": after,
                                                  "converged": after["business"] == ("Committed", seq)}

# Case 2: AuthorityDb dies before commit (staged row exists, no leaf)
mid2 = uuid.uuid4(); d2 = hashlib.sha256(mid2.bytes).digest(); stage(1, mid2, U[0], d2)
docker("kill", AUTH)
try:
    with connect(AUTH) as au: commit_message(au, 1, U[0], mid2, d2); ce = "unexpected success"
except Exception as ex:
    ce = type(ex).__name__
docker("start", AUTH); rt2 = wait_ready(AUTH)
acts2 = reconcile(); after2 = state_of(1, mid2)
try:
    with connect(AUTH) as au: commit_message(au, 1, U[0], mid2, d2); late = "committed (BAD)"
except Aborted:
    late = "Aborted"
R["case2_authdb_killed_before_commit"] = {"commit_error": ce, "authdb_restart_s": rt2, "reconciler": acts2, "after": after2, "late_commit_retry": late,
                                          "converged": after2["business"][0] == "Expired" and after2["tombstone"] and late == "Aborted"}

# Case 3: AuthorityDb killed while a commit is in flight (outcome unknown to the API)
mid3 = uuid.uuid4(); d3 = hashlib.sha256(mid3.bytes).digest(); stage(1, mid3, U[0], d3)
out = {}
def inflight():
    try:
        with connect(AUTH) as au: out["r"] = commit_message(au, 1, U[0], mid3, d3, inject_sleep=2.0)
    except Exception as ex:
        out["r"] = type(ex).__name__
t = threading.Thread(target=inflight); t.start(); time.sleep(0.8); docker("kill", AUTH); t.join()
docker("start", AUTH); wait_ready(AUTH)
acts3 = reconcile(); after3 = state_of(1, mid3)
R["case3_authdb_killed_during_commit"] = {"api_observed": out["r"], "reconciler": acts3, "after": after3, "chain": verify_chain(connect(AUTH), 1)}

# Case 4: BusinessDb restored behind the Authority head
with connect(BUS) as b: b.execute("DROP TABLE IF EXISTS messages_snap; CREATE TABLE messages_snap AS SELECT * FROM messages")
lost = [send(1, U[1])[2] for _ in range(4)]
with connect(BUS) as b: b.execute("DELETE FROM messages; INSERT INTO messages SELECT * FROM messages_snap")


def detect(conv):
    with connect(BUS) as b, connect(AUTH) as au:
        bmax = b.execute("SELECT coalesce(max(message_sequence),0) FROM messages WHERE conv_id=%s AND message_state='Committed'", (conv,)).fetchone()[0]
        bseqs = {r[0] for r in b.execute("SELECT message_sequence FROM messages WHERE conv_id=%s AND message_state='Committed'", (conv,))}
        head = au.execute("SELECT head_seq FROM conversation_heads WHERE conv_id=%s", (conv,)).fetchone()[0]
        aseqs = {r[0]: r[1] for r in au.execute("SELECT seq, message_id FROM leaves WHERE conv_id=%s", (conv,))}
        bmap = {r[0]: r[1] for r in b.execute("SELECT message_sequence, message_id FROM messages WHERE conv_id=%s AND message_state='Committed'", (conv,))}
    missing = sorted(s for s in aseqs if s not in bseqs)
    beyond = sorted(s for s in bseqs if s > head)
    mism = sorted(s for s in bseqs if s in aseqs and aseqs[s] != bmap[s])
    return {"authority_head": head, "business_max": bmax, "missing_in_business": missing, "business_beyond_authority_head": beyond, "id_mismatch": mism}


R["case4_busdb_restored_behind"] = {"lost_sequences": lost, "detection": detect(1)}
# restore business rows for later cases (re-sync from snapshot not possible: ciphertext lost => operator Voided(RowLost) in the design)

# Case 5: AuthorityDb restored behind the business head; archived checkpoint; sequence-base skip
conv = 2
with connect(AUTH) as _au: U = [r[0] for r in _au.execute("SELECT user_id FROM participants WHERE conv_id=2 ORDER BY user_id")]
for _ in range(5): send(conv, U[0])
with connect(AUTH) as au:
    au.execute("DROP TABLE IF EXISTS leaves_snap, heads_snap; CREATE TABLE leaves_snap AS SELECT * FROM leaves WHERE conv_id=2;"
               " CREATE TABLE heads_snap AS SELECT * FROM conversation_heads WHERE conv_id=2")
post = [send(conv, U[0])[2] for _ in range(6)]
archived_checkpoint_head = post[2]  # an external checkpoint was taken mid-way through the lost window
with connect(AUTH) as au:
    au.execute("DELETE FROM leaves WHERE conv_id=2; INSERT INTO leaves SELECT * FROM leaves_snap;"
               " DELETE FROM conversation_heads WHERE conv_id=2; INSERT INTO conversation_heads SELECT * FROM heads_snap")
det5 = detect(conv)
with connect(AUTH) as au:
    rhead = au.execute("SELECT head_seq FROM conversation_heads WHERE conv_id=2").fetchone()[0]
ck_detect = archived_checkpoint_head > rhead


def try_commits(skip_base):
    with connect(AUTH) as au:
        au.execute("UPDATE conversation_heads SET seq_base=%s WHERE conv_id=2", (skip_base,))
        au.commit()
        seqs = [send(conv, U[1])[2] for _ in range(3)]
    with connect(BUS) as b:
        dup = b.execute("SELECT message_sequence, count(*) FROM messages WHERE conv_id=2 AND message_state='Committed' GROUP BY 1 HAVING count(*)>1").fetchall()
    return seqs, dup


# no skip: demonstrate reuse (save and restore state so the second variant starts identically)
with connect(AUTH) as au:
    au.execute("DROP TABLE IF EXISTS l2, h2; CREATE TABLE l2 AS SELECT * FROM leaves WHERE conv_id=2; CREATE TABLE h2 AS SELECT * FROM conversation_heads WHERE conv_id=2")
with connect(BUS) as b:
    b.execute("DROP TABLE IF EXISTS m2; CREATE TABLE m2 AS SELECT * FROM messages WHERE conv_id=2")
s_noskip, dup_noskip = try_commits(0)
with connect(AUTH) as au:
    au.execute("DELETE FROM leaves WHERE conv_id=2; INSERT INTO leaves SELECT * FROM l2; DELETE FROM conversation_heads WHERE conv_id=2; INSERT INTO conversation_heads SELECT * FROM h2")
with connect(BUS) as b:
    b.execute("DELETE FROM messages WHERE conv_id=2; INSERT INTO messages SELECT * FROM m2")
# skip from checkpoint + margin (margin must exceed leaves possible between checkpoint and failure)
margin_small = 2
s_small, dup_small = try_commits(archived_checkpoint_head + margin_small)
with connect(AUTH) as au:
    au.execute("DELETE FROM leaves WHERE conv_id=2; INSERT INTO leaves SELECT * FROM l2; DELETE FROM conversation_heads WHERE conv_id=2; INSERT INTO conversation_heads SELECT * FROM h2")
with connect(BUS) as b:
    b.execute("DELETE FROM messages WHERE conv_id=2; INSERT INTO messages SELECT * FROM m2")
s_big, dup_big = try_commits(max(archived_checkpoint_head, det5["business_max"]) + 1_000_000)
R["case5_authdb_restored_behind"] = {"lost_authority_leaves": post, "restored_authority_head": rhead, "archived_checkpoint_head": archived_checkpoint_head,
                                     "detection_by_business_head": det5, "detection_by_checkpoint": ck_detect,
                                     "no_skip": {"new_seqs": s_noskip, "duplicate_business_sequences": dup_noskip},
                                     "skip_checkpoint_plus_2": {"new_seqs": s_small, "duplicate_business_sequences": dup_small},
                                     "skip_max(checkpoint,business_max)+1e6": {"new_seqs": s_big, "duplicate_business_sequences": dup_big}}
save("c8.json", R)
