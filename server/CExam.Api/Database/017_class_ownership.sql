UPDATE exams e
SET e.responsible_teacher_id=e.created_by,
    e.created_by=COALESCE((SELECT h.previous_owner FROM exam_ownership_history h
        WHERE h.exam_id=e.id ORDER BY h.id LIMIT 1),e.created_by)
WHERE e.responsible_teacher_id IS NULL;

CREATE TABLE IF NOT EXISTS exam_class_targets (
    exam_id BIGINT NOT NULL,
    class_id BIGINT NOT NULL,
    PRIMARY KEY (exam_id,class_id),
    KEY ix_exam_class_target (class_id,exam_id),
    FOREIGN KEY (exam_id) REFERENCES exams(id),
    FOREIGN KEY (class_id) REFERENCES classes(id)
);

CREATE TABLE IF NOT EXISTS class_ownership_history (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    class_id BIGINT NOT NULL,
    previous_owner BIGINT NOT NULL,
    next_owner BIGINT NOT NULL,
    operator_name VARCHAR(128) NOT NULL,
    reason VARCHAR(1000) NOT NULL,
    changed_at DATETIME(6) NOT NULL,
    FOREIGN KEY (class_id) REFERENCES classes(id)
);
