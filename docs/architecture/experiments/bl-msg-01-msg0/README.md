# MSG-0 feasibility experiments (BL-MSG-01) — reproduction

Synthetic data only. Emulates the proposed Authority/BusinessDb **protocol shape** with plain SQL tables. It does NOT run the real
Authority service, EF Core, HTTP, SpiceDB, HSM, ledger or KMS. See RESULTS.md for limitations.

## Environment used
- Windows 11 host, Docker Desktop (WSL2), host reports 16 CPUs / ~15.2 GiB to Docker; the host was concurrently running ~30 other containers
  belonging to other assignments (not touched).
- Two containers, image `postgres:18.0`, each `--cpus 2 --memory 2g`, `max_connections=700`, `shared_buffers=256MB`, `deadlock_timeout=200ms`
  (PostgreSQL default is 1 s; lowered only to speed up deadlock detection), msg0-authdb additionally `track_commit_timestamp=on` (used by C4).
- Python 3.14 venv with `psycopg[binary]` 3.3.9; one client process per experiment, threads + one connection per thread.

## Reproduce
```sh
cd <this directory>
/c/Python314/python -m venv venv && ./venv/Scripts/pip install "psycopg[binary]"
docker network create msg0-net
export MSG0_PG_PASSWORD=$(python -c "import secrets;print(secrets.token_hex(8))")   # synthetic, per run
docker run -d --name msg0-authdb --network msg0-net --cpus 2 --memory 2g -e POSTGRES_PASSWORD=$MSG0_PG_PASSWORD -e POSTGRES_DB=msg0 \
  -p 127.0.0.1::5432 postgres:18.0 -c max_connections=700 -c shared_buffers=256MB -c track_commit_timestamp=on -c deadlock_timeout=200ms
docker run -d --name msg0-busdb --network msg0-net --cpus 2 --memory 2g -e POSTGRES_PASSWORD=$MSG0_PG_PASSWORD -e POSTGRES_DB=msg0 \
  -p 127.0.0.1::5432 postgres:18.0 -c max_connections=700 -c shared_buffers=256MB -c deadlock_timeout=200ms
./run_c1.sh                                   # C1 matrix (results/c1_*.json), ~6 min
./venv/Scripts/python c9_c10_notify.py        # C9, C10 (results/c9.json, c10.json), busdb only
./venv/Scripts/python c2_c7_correctness.py    # C2..C7 (results/c2_c7.json), authdb only; reseeds authdb
./venv/Scripts/python c11_gate_coupling.py    # C11 model + measured (results/c11.json); reseeds authdb
./venv/Scripts/python c8_partial_failure.py   # C8 (results/c8.json); docker kill/start of msg0-* containers only
./venv/Scripts/python c10_storm_rerun.py      # corrected C10 storm (results/c10_storm_rerun.json); needs the busdb tables from c9_c10_notify.py
./venv/Scripts/python c4_c6_rerun.py          # corrected C4/C6 races (results/c4_c6_rerun.json); run before c11 (needs C2..C7 seed)
docker rm -f -v msg0-authdb msg0-busdb && docker network rm msg0-net   # -v also removes the anonymous PGDATA volumes
```
Ports are discovered at runtime with `docker port` (random free ports on 127.0.0.1). Scripts that reseed authdb must not run concurrently.

## Files
- `CRITERIA.md` — criteria and thresholds, written before running.
- `common.py` — connection helpers, synthetic Authority schema, emulated `CommitConversationMessage` (variants proposed / naive / share),
  `AbortMessage`, leaf hash chain and chain verifier.
- `c1_throughput.py`, `run_c1.sh` — C1.
- `c2_c7_correctness.py` — C2..C7.
- `c8_partial_failure.py` — C8.
- `c9_c10_notify.py` — C9, C10.
- `c11_gate_coupling.py` — C11.
- `c4_c6_rerun.py`, `c10_storm_rerun.py` — corrected re-runs (harness defects documented in RESULTS.md).
- `results/` — raw JSON outputs and logs.
- `RESULTS.md` — verdicts, numbers, limitations, design implications.
