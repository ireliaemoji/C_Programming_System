CREATE TABLE IF NOT EXISTS teacher_school_grants (
    user_id BIGINT NOT NULL PRIMARY KEY,
    school_id BIGINT NOT NULL,
    invite_hash BINARY(32) NOT NULL UNIQUE,
    expires_at DATETIME(6) NOT NULL,
    redeemed_at DATETIME(6) NULL,
    FOREIGN KEY (user_id) REFERENCES app_users(id) ON DELETE CASCADE,
    FOREIGN KEY (school_id) REFERENCES schools(id)
);
