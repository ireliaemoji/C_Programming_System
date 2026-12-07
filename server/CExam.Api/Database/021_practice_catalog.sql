CREATE TABLE IF NOT EXISTS practice_favorites (
    user_id BIGINT NOT NULL,
    question_id BIGINT NOT NULL,
    PRIMARY KEY (user_id,question_id),
    FOREIGN KEY (user_id) REFERENCES app_users(id),
    FOREIGN KEY (question_id) REFERENCES questions(id)
);
