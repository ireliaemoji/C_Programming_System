CREATE TABLE IF NOT EXISTS practice_history (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    user_id BIGINT NOT NULL,
    submission_id CHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    question_id BIGINT NOT NULL,
    stem TEXT NOT NULL,
    selected_option TINYINT NOT NULL,
    correct_option TINYINT NOT NULL,
    explanation VARCHAR(500) NULL,
    recorded_at DATETIME(6) NOT NULL,
    UNIQUE KEY uq_practice_history_submission (user_id, submission_id),
    KEY ix_practice_history_user_id (user_id, id),
    CONSTRAINT fk_practice_history_user FOREIGN KEY (user_id) REFERENCES app_users(id)
);
