CREATE TABLE IF NOT EXISTS exam_attempt_events (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    attempt_id BIGINT NOT NULL,
    event_id CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    client_session CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    sequence_number BIGINT NOT NULL,
    kind VARCHAR(24) CHARACTER SET ascii NOT NULL,
    occurred_at DATETIME(6) NOT NULL,
    received_at DATETIME(6) NOT NULL,
    received_after_close BOOLEAN NOT NULL,
    UNIQUE KEY uq_exam_event (attempt_id,event_id),
    INDEX ix_exam_event_timeline (attempt_id,id),
    FOREIGN KEY (attempt_id) REFERENCES exam_attempts(id)
);
