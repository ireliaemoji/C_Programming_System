CREATE TABLE IF NOT EXISTS account_recovery_credentials (
    user_id BIGINT NOT NULL PRIMARY KEY,
    school_id BIGINT NOT NULL,
    token_hash BINARY(32) NOT NULL UNIQUE,
    expires_at DATETIME(6) NOT NULL,
    FOREIGN KEY (user_id) REFERENCES app_users(id),
    FOREIGN KEY (school_id) REFERENCES schools(id)
);
