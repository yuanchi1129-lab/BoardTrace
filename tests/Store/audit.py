"""Cross-check only BoardTrace's own synthetic Store fixtures with Python's SQLite."""
import datetime as dt
import hashlib
import json
import re
import sqlite3
import sys
from contextlib import closing
from pathlib import Path

if sys.flags.optimize:
    raise SystemExit("Run without -O so checks remain active")
project = Path(__file__).resolve().parents[2]
qa = project / "qa" / "store"
log = (qa / "latest.txt").read_text(encoding="utf-8").splitlines()
run = re.fullmatch(r"Synthetic run folder (run-[0-9a-f]{12})", log[0]).group(1)
assert log[-1].startswith("RESULT PASS ")
directory = project / "tmp" / "store" / run
assert directory.resolve().parent == (project / "tmp" / "store").resolve()
report = dict(run=run, recorded=dt.datetime.now().astimezone().isoformat(), sqlite=sqlite3.sqlite_version,
              test=log[-1], checks=[], sources={})
sources = [project / "src/Model.cs", Path(__file__).resolve(), project / "tests/Store/StoreTests.cs",
           project / "build.ps1", *sorted((project / "src/Store").glob("*.cs"))]
for src in sources:
    report["sources"][src.relative_to(project).as_posix()] = hashlib.sha256(src.read_bytes()).hexdigest()


def check_db(name, expected):
    target = directory / name
    assert target.resolve().parent == directory.resolve()
    with closing(sqlite3.connect(target.as_uri() + "?mode=ro&immutable=1", uri=True)) as db:
        db.execute("pragma trusted_schema=off")
        assert db.execute("pragma application_id").fetchone() == (0x42545243,)
        assert db.execute("pragma user_version").fetchone() == (1,)
        assert db.execute("pragma integrity_check").fetchall() == [("ok",)]
        assert not db.execute("pragma foreign_key_check").fetchall()
        counts = db.execute("""select (select count(*) from events), (select count(*) from batches),
                            (select count(*) from repairs),(select count(*) from steps)""").fetchone()
        assert counts == expected, (name, counts, expected)
        assert not db.execute("""select b.id from batches b where b.accepted!=
                              (select count(*) from events e where e.import_id=b.id)""").fetchall()
        assert not db.execute("""select r.id from repairs r
                              join events f on f.id=r.trigger_id
                              left join events p on p.id=r.verify_id
                              where f.result!='FAIL' or f.sn!=r.sn or f.at>r.opened
                              or (r.status='CLOSED' and (p.result!='PASS' or p.sn!=f.sn or p.kind!=f.kind
                              or p.station!=f.station or p.at<=r.fixed or p.at>r.closed))""").fetchall()
        if name == "large.sqlite":
            assert db.execute("select accepted,duplicates from batches order by id").fetchall() == [(10000, 0), (0, 10000)]
            start = dt.datetime(2026, 6, 16, 8) - dt.datetime.min
            ticks = (start.days * 86400 + start.seconds) * 10_000_000
            rows = db.execute("select sn,kind,station,result,at,source_row,source from events order by id")
            for i, item in enumerate(rows):
                assert item == (f"{i//2:010}", "TEST" if i%2 else "FLASH", "FT1" if i%2 else "FLASH1",
                                "FAIL" if i%21==0 else "PASS", ticks + (i%2)*600_000_000, i+2, "合成.csv"), i
        if name in {"repairs.sqlite", "jobs-backup.sqlite"}:
            accepted = [x[0] for x in db.execute("select accepted from batches order by id")]
            # Initial nine rows, A/B follow-ups, new A failure. The two ZX rows
            # were added after taking the backup and reopening the source.
            assert accepted == ([9, 2, 1, 2] if name == "repairs.sqlite" else [9, 2, 1])
        if name.startswith("repairs"):
            assert db.execute("select trigger_id,verify_id from repairs where status='CLOSED' order by id").fetchall() == [(1,10),(13,14)]
            assert [x[0] for x in db.execute("select status from steps where repair_id=1 order by id")] == [
                "OPEN","FIXED","OPEN","FIXED","CLOSED"]
        report["checks"].append(dict(file=name, events=counts[0], batches=counts[1], repairs=counts[2], steps=counts[3]))
        print("PASS", name, counts)


check_db("large.sqlite", (10000, 2, 0, 0))
check_db("repairs.sqlite", (14, 4, 4, 11))
check_db("jobs-backup.sqlite", (12, 3, 3, 7))
check_db("rollback.sqlite", (1, 1, 0, 0))
check_db("备份.db", (1, 2, 0, 0))
report["result"] = "PASS"
(qa / "sqlite-readback.json").write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
print("PASS", len(report["checks"]), "synthetic DBs and 10000 event-by-event comparisons on SQLite", sqlite3.sqlite_version)
