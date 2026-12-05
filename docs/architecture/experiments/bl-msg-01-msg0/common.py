"""Shared helpers for MSG-0 experiments. Synthetic data only. Emulates the BL-MSG-01 protocol SHAPE, not the real Authority."""
import hashlib, json, os, statistics, subprocess, threading, time, uuid
import psycopg

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "results")
os.makedirs(OUT, exist_ok=True)


def port(name):
    out = subprocess.check_output(["docker", "port", name, "5432"], text=True).strip().splitlines()[0]
    return int(out.rsplit(":", 1)[1])


def dsn(name):
    return f"host=127.0.0.1 port={port(name)} dbname=msg0 user=postgres password={PW} connect_timeout=5"


PW = os.environ["MSG0_PG_PASSWORD"]  # synthetic, per-run, never a real credential

AUTH = "msg0-authdb"
BUS = "msg0-busdb"


def connect(name, autocommit=False):
    return psycopg.connect(dsn(name), autocommit=autocommit)


def pct(xs, p):
    if not xs:
        return None
    s = sorted(xs)
    k = min(len(s) - 1, max(0, int(round(p / 100.0 * len(s) + 0.5)) - 1))
    return s[k]


def summary(xs):
    if not xs:
        return {"n": 0}
    return {"n": len(xs), "mean": round(statistics.mean(xs), 2), "p50": round(pct(xs, 50), 2), "p95": round(pct(xs, 95), 2),
            "p99": round(pct(xs, 99), 2), "max": round(max(xs), 2)}


def save(name, obj):
    with open(os.path.join(OUT, name), "w") as f:
        json.dump(obj, f, indent=2, default=str)
    print(json.dumps(obj, indent=2, default=str)[:6000])


AUTH_SCHEMA = """
DROP TABLE IF EXISTS leaves, tombstones, participants, conversation_heads, bindings, org_state, record_heads CASCADE;
CREATE TABLE org_state(org_id int PRIMARY KEY, authorization_revision bigint NOT NULL DEFAULT 1, gate_open boolean NOT NULL DEFAULT true);
CREATE TABLE record_heads(record_id bigserial PRIMARY KEY, org_id int NOT NULL, content_revision bigint NOT NULL);
CREATE TABLE bindings(org_id int, user_id int, binding_enabled boolean NOT NULL DEFAULT true, PRIMARY KEY(org_id,user_id));
CREATE TABLE conversation_heads(conv_id int PRIMARY KEY, org_id int NOT NULL, head_seq bigint NOT NULL DEFAULT 0,
  chain_hash bytea NOT NULL DEFAULT '\\x00', seq_base bigint NOT NULL DEFAULT 0);
CREATE TABLE participants(conv_id int, user_id int, visible_from bigint NOT NULL DEFAULT 1, removed_after_sequence bigint,
  PRIMARY KEY(conv_id,user_id));
CREATE TABLE leaves(conv_id int, seq bigint, message_id uuid NOT NULL, sender int NOT NULL, envelope_digest bytea NOT NULL,
  prev_leaf_hash bytea NOT NULL, leaf_hash bytea NOT NULL, leaf_state text NOT NULL DEFAULT 'Committed',
  inserted_at timestamptz NOT NULL DEFAULT clock_timestamp(), PRIMARY KEY(conv_id,seq), UNIQUE(conv_id,message_id));
CREATE TABLE tombstones(conv_id int, message_id uuid, PRIMARY KEY(conv_id,message_id));
"""


def seed_auth(conn, orgs=1, users=200, convs=50, members_per_conv=5):
    import random
    rnd = random.Random(42)
    with conn.cursor() as c:
        c.execute(AUTH_SCHEMA)
        for o in range(1, orgs + 1):
            c.execute("INSERT INTO org_state(org_id) VALUES (%s)", (o,))
            c.executemany("INSERT INTO bindings(org_id,user_id) VALUES (%s,%s)", [(o, u) for u in range(1, users + 1)])
        for cv in range(1, convs + 1):
            c.execute("INSERT INTO conversation_heads(conv_id,org_id) VALUES (%s,1)", (cv,))
            mem = rnd.sample(range(1, users + 1), members_per_conv)
            c.executemany("INSERT INTO participants(conv_id,user_id) VALUES (%s,%s)", [(cv, u) for u in mem])
    conn.commit()


def leaf_hash(prev, conv, seq, mid, sender, digest):
    h = hashlib.sha256()
    h.update(b"MSG0/ConversationLeaf/v0")
    for part in (prev, str(conv).encode(), str(seq).encode(), mid.bytes, str(sender).encode(), digest):
        h.update(len(part).to_bytes(4, "big")); h.update(part)
    return h.digest()


class NotReady(Exception):
    pass


class Refused(Exception):
    pass


class Conflict(Exception):
    pass


class Aborted(Exception):
    pass


def commit_message(conn, conv, sender, mid, digest, variant="proposed", binding_lock=True, inject_sleep=0.0, org=1):
    """Emulated CommitConversationMessage. Returns (seq, replay:bool). variant: proposed | naive | share."""
    with conn.cursor() as c:
        try:
            if variant == "naive":
                c.execute("SELECT gate_open, authorization_revision FROM org_state WHERE org_id=%s FOR UPDATE", (org,))
            elif variant == "share":
                c.execute("SELECT gate_open, authorization_revision FROM org_state WHERE org_id=%s FOR SHARE", (org,))
            else:
                c.execute("SELECT gate_open, authorization_revision FROM org_state WHERE org_id=%s", (org,))
            g1, r1 = c.fetchone()
            if not g1:
                raise NotReady()
            c.execute("SELECT head_seq, chain_hash, seq_base FROM conversation_heads WHERE conv_id=%s FOR UPDATE", (conv,))
            head, chain, base = c.fetchone()
            if variant == "proposed":  # verify-after: re-read the gate after taking the conversation lock
                c.execute("SELECT gate_open, authorization_revision FROM org_state WHERE org_id=%s", (org,))
                g2, r2 = c.fetchone()
                if not g2:
                    raise NotReady()
            c.execute("SELECT 1 FROM tombstones WHERE conv_id=%s AND message_id=%s", (conv, mid))
            if c.fetchone():
                raise Aborted()
            c.execute("SELECT seq, envelope_digest FROM leaves WHERE conv_id=%s AND message_id=%s", (conv, mid))
            row = c.fetchone()
            if row:
                if bytes(row[1]) != digest:
                    raise Conflict()
                conn.rollback()
                return row[0], True
            c.execute("SELECT removed_after_sequence FROM participants WHERE conv_id=%s AND user_id=%s", (conv, sender))
            p = c.fetchone()
            if p is None or p[0] is not None:
                raise Refused("not a participant")
            c.execute("SELECT binding_enabled FROM bindings WHERE org_id=%s AND user_id=%s" + (" FOR SHARE" if binding_lock else ""), (org, sender))
            b = c.fetchone()
            if not b or not b[0]:
                raise Refused("binding disabled")
            if inject_sleep:
                time.sleep(inject_sleep)
            seq = max(head, base) + 1
            lh = leaf_hash(bytes(chain), conv, seq, mid, sender, digest)
            c.execute("INSERT INTO leaves(conv_id,seq,message_id,sender,envelope_digest,prev_leaf_hash,leaf_hash) VALUES (%s,%s,%s,%s,%s,%s,%s)",
                      (conv, seq, mid, sender, digest, bytes(chain), lh))
            c.execute("UPDATE conversation_heads SET head_seq=%s, chain_hash=%s WHERE conv_id=%s", (seq, lh, conv))
            conn.commit()
            return seq, False
        except Exception:
            conn.rollback()
            raise


def abort_message(conn, conv, mid):
    """Emulated AbortMessage: tombstone iff no leaf (under the conversation lock); else return the leaf seq."""
    with conn.cursor() as c:
        try:
            c.execute("SELECT 1 FROM conversation_heads WHERE conv_id=%s FOR UPDATE", (conv,))
            c.execute("SELECT seq FROM leaves WHERE conv_id=%s AND message_id=%s", (conv, mid))
            r = c.fetchone()
            if r:
                conn.rollback(); return ("Leaf", r[0])
            c.execute("INSERT INTO tombstones VALUES (%s,%s) ON CONFLICT DO NOTHING", (conv, mid))
            conn.commit(); return ("Tombstoned", None)
        except Exception:
            conn.rollback(); raise


def verify_chain(conn, conv):
    with conn.cursor() as c:
        c.execute("SELECT seq,message_id,sender,envelope_digest,prev_leaf_hash,leaf_hash FROM leaves WHERE conv_id=%s ORDER BY seq", (conv,))
        rows = c.fetchall()
        c.execute("SELECT head_seq, chain_hash, seq_base FROM conversation_heads WHERE conv_id=%s", (conv,))
        head, chain, base = c.fetchone()
    prev = b"\x00"; dup = 0; gaps = 0; bad = 0; expected = None
    seen = set()
    for seq, mid, sender, dg, ph, lh in rows:
        if seq in seen: dup += 1
        seen.add(seq)
        if expected is not None and seq != expected: gaps += 1
        expected = seq + 1
        if bytes(ph) != prev or leaf_hash(prev, conv, seq, mid, sender, bytes(dg)) != bytes(lh): bad += 1
        prev = bytes(lh)
    head_ok = (not rows and head == 0) or (rows and rows[-1][0] == head and bytes(chain) == prev)
    return {"leaves": len(rows), "duplicates": dup, "gaps": gaps, "chain_breaks": bad, "head_matches": bool(head_ok),
            "first_seq": rows[0][0] if rows else None}
