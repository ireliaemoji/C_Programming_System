CREATE TABLE IF NOT EXISTS question_shares (
    question_id BIGINT NOT NULL PRIMARY KEY,
    school_id BIGINT NOT NULL,
    class_id BIGINT NULL,
    student_practice BOOLEAN NOT NULL DEFAULT FALSE,
    offline_download BOOLEAN NOT NULL DEFAULT FALSE,
    FOREIGN KEY (question_id) REFERENCES questions(id) ON DELETE CASCADE,
    FOREIGN KEY (school_id) REFERENCES schools(id),
    FOREIGN KEY (class_id) REFERENCES classes(id)
);
