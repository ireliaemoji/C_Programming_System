CREATE TABLE IF NOT EXISTS exam_program_rejudges (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    attempt_id BIGINT NOT NULL,
    question_id BIGINT NOT NULL,
    teacher_id BIGINT NOT NULL,
    reason VARCHAR(500) NOT NULL,
    previous_status VARCHAR(32) NOT NULL,
    previous_points INT NOT NULL,
    previous_results JSON NULL,
    queued_at DATETIME(6) NOT NULL,
    completed_at DATETIME(6) NULL,
    next_status VARCHAR(32) NULL,
    next_points INT NULL,
    next_results JSON NULL,
    KEY ix_rejudge_answer (attempt_id,question_id,id),
    FOREIGN KEY (attempt_id,question_id) REFERENCES exam_answers(attempt_id,question_id) ON DELETE CASCADE
);
