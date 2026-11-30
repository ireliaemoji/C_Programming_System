CREATE TABLE IF NOT EXISTS account_emails (
    user_id BIGINT NOT NULL PRIMARY KEY,
    email VARCHAR(254) NOT NULL UNIQUE,
    confirmed BOOLEAN NOT NULL DEFAULT FALSE,
    CONSTRAINT fk_account_email_user FOREIGN KEY (user_id) REFERENCES app_users(id)
);

CREATE TABLE IF NOT EXISTS account_sessions (
    token_hash BINARY(32) NOT NULL PRIMARY KEY,
    user_id BIGINT NOT NULL,
    expires_at DATETIME(6) NOT NULL,
    INDEX ix_session_expiry (expires_at),
    INDEX ix_session_user (user_id),
    CONSTRAINT fk_account_session_user FOREIGN KEY (user_id) REFERENCES app_users(id)
);

CREATE TABLE IF NOT EXISTS account_email_codes (
    user_id BIGINT NOT NULL,
    purpose VARCHAR(16) NOT NULL,
    code_digest VARBINARY(512) NOT NULL,
    sent_at DATETIME(6) NOT NULL,
    expires_at DATETIME(6) NOT NULL,
    failures INT NOT NULL DEFAULT 0,
    consumed BOOLEAN NOT NULL DEFAULT FALSE,
    PRIMARY KEY (user_id, purpose),
    CONSTRAINT fk_email_code_user FOREIGN KEY (user_id) REFERENCES account_emails(user_id)
);
