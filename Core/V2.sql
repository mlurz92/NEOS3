CREATE TABLE IF NOT EXISTS applied_operations(
    actor TEXT NOT NULL, operation_id TEXT NOT NULL, request_hash TEXT NOT NULL,
    outcome INTEGER NOT NULL, committed_at TEXT NOT NULL,
    PRIMARY KEY(actor,operation_id)
) WITHOUT ROWID;
PRAGMA user_version=2;
