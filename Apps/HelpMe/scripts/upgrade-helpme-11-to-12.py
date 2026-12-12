"""One-time upgrade. Run with Python 3 and the path to an existing helpme.db."""

import sqlite3
import sys
from contextlib import closing
from pathlib import Path


def check_integrity(db):
    if db.execute("PRAGMA integrity_check").fetchall() != [("ok",)]:
        raise SystemExit("SQLite integrity check failed.")
    if db.execute("PRAGMA foreign_key_check").fetchone():
        raise SystemExit("Foreign key check failed.")


def upgrade(path):
    uri = path.as_uri()
    backup = path.with_name(path.name + ".v11.bak")
    with closing(sqlite3.connect(uri + "?mode=rw", uri=True)) as db, db:
        db.execute("BEGIN IMMEDIATE")
        version = db.execute("PRAGMA user_version").fetchone()[0]
        tables = {row[0] for row in db.execute("SELECT name FROM sqlite_schema WHERE type='table'")}
        if version != 11 or not {"app_settings", "ai_session_events", "skills_and_memory_settings"} <= tables:
            raise SystemExit("Expected a HelpMe database at schema 11. No changes made.")

        # Hold the write lock while a separate reader copies the committed state, including WAL.
        backup.touch(mode=0o600, exist_ok=False)
        with closing(sqlite3.connect(uri + "?mode=ro", uri=True)) as source, closing(sqlite3.connect(backup)) as copy:
            source.backup(copy)
            check_integrity(copy)
        print(f"Verified backup: {backup}")

        db.execute("""CREATE TABLE chat_checkpoints (
            id TEXT NOT NULL PRIMARY KEY,
            session_id TEXT NOT NULL,
            occurred_unix INTEGER NOT NULL,
            goal TEXT NULL,
            shell INTEGER NOT NULL,
            working_directory TEXT NOT NULL,
            messages_json TEXT NOT NULL CHECK (json_type(messages_json) = 'array'),
            results_json TEXT NOT NULL CHECK (json_type(results_json) = 'array')
        )""")
        db.execute("CREATE INDEX ix_chat_checkpoints_occurred ON chat_checkpoints (occurred_unix)")
        db.execute("""CREATE TABLE chat_command_results (
            id TEXT NOT NULL PRIMARY KEY,
            session_id TEXT NOT NULL,
            occurred_unix INTEGER NOT NULL,
            command TEXT NOT NULL,
            shell INTEGER NOT NULL,
            exit_code INTEGER NULL,
            standard_output TEXT NOT NULL,
            standard_error TEXT NOT NULL,
            timed_out INTEGER NOT NULL CHECK (timed_out IN (0, 1)),
            cancelled INTEGER NOT NULL CHECK (cancelled IN (0, 1)),
            output_truncated INTEGER NOT NULL CHECK (output_truncated IN (0, 1)),
            elapsed_ms INTEGER NOT NULL,
            output_was_streamed INTEGER NOT NULL CHECK (output_was_streamed IN (0, 1))
        )""")
        db.execute("CREATE INDEX ix_chat_command_results_session ON chat_command_results (session_id, occurred_unix)")
        check_integrity(db)
        db.execute("PRAGMA user_version = 12")
    print(f"Upgraded {path} to schema 12.")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("Usage: python upgrade-helpme-11-to-12.py <path-to-helpme.db>")
    upgrade(Path(sys.argv[1]).resolve(strict=True))
