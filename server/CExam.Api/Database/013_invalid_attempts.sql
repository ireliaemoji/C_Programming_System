CREATE TABLE IF NOT EXISTS exam_attempt_validity_history (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    attempt_id BIGINT NOT NULL,
    teacher_id BIGINT NOT NULL,
    is_invalid BOOLEAN NOT NULL,
    reason VARCHAR(1000) NOT NULL,
    changed_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    INDEX ix_attempt_validity_history (attempt_id, id),
    CONSTRAINT fk_validity_history_attempt FOREIGN KEY (attempt_id) REFERENCES exam_attempts(id),
    CONSTRAINT fk_validity_history_teacher FOREIGN KEY (teacher_id) REFERENCES app_users(id)
);
