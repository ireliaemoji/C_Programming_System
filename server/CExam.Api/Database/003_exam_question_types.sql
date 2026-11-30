-- Version 003 adds typed definitions, text answers, judge leases/results and feedback columns
-- through ExamStore's resumable column migrations before applying this table.
CREATE TABLE IF NOT EXISTS exam_grade_history (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    attempt_id BIGINT NOT NULL,
    question_id BIGINT NOT NULL,
    teacher_id BIGINT NOT NULL,
    points INT NOT NULL,
    feedback VARCHAR(1000) NOT NULL,
    graded_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    CONSTRAINT fk_grade_history_attempt FOREIGN KEY (attempt_id) REFERENCES exam_attempts(id),
    CONSTRAINT fk_grade_history_question FOREIGN KEY (question_id) REFERENCES questions(id),
    CONSTRAINT fk_grade_history_teacher FOREIGN KEY (teacher_id) REFERENCES app_users(id)
);
