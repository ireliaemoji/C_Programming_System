CREATE TABLE IF NOT EXISTS school_roster_history (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    school_id BIGINT NOT NULL,
    teacher_id BIGINT NULL,
    operation VARCHAR(16) NOT NULL,
    file_hash BINARY(32) NULL,
    affected_count INT NOT NULL,
    roster_id BIGINT NULL,
    operator_name VARCHAR(255) NULL,
    reason VARCHAR(500) NULL,
    created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6)
);
