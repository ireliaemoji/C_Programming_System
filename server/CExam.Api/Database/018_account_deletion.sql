CREATE TABLE IF NOT EXISTS account_deletion_receipts (
    account_fingerprint BINARY(32) NOT NULL PRIMARY KEY,
    completed_at DATETIME(6) NOT NULL
);
