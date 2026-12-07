CREATE TABLE IF NOT EXISTS exam_class_assignments (
    exam_id BIGINT NOT NULL,
    class_id BIGINT NOT NULL,
    user_id BIGINT NOT NULL,
    PRIMARY KEY (exam_id,class_id,user_id),
    FOREIGN KEY (exam_id,class_id) REFERENCES exam_class_targets(exam_id,class_id),
    FOREIGN KEY (exam_id,user_id) REFERENCES exam_assignments(exam_id,user_id) ON DELETE CASCADE
);
